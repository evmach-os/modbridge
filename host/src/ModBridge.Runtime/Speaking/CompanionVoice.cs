using System.Text.RegularExpressions;
using ModBridge.Llm;
using ModBridge.Runtime.Listening;
using ModBridge.Scripting;
using ModBridge.Sdk;

namespace ModBridge.Runtime.Speaking;

/// <summary>Texto → voz (o motor-llm; nos testes, um de mentira).</summary>
public interface ITextToSpeech
{
    /// <summary>O que o motor tem para falar.</summary>
    Task<LlmVoiceStatus> GetStatusAsync(CancellationToken ct);

    /// <summary>O modelo que falaria agora (vazio = não se sabe).</summary>
    Task<string> GetModelInUseAsync(CancellationToken ct);

    /// <summary>Gera uma fala.</summary>
    IAsyncEnumerable<LlmVoiceChunk> SpeakAsync(LlmSpeakRequest request, CancellationToken ct);
}

/// <summary>O motor-llm em uso pelo ModBridge.</summary>
public sealed class MotorTextToSpeech(Func<MotorLlmClient> motor) : ITextToSpeech
{
    public Task<LlmVoiceStatus> GetStatusAsync(CancellationToken ct) => motor().GetVoiceAsync(ct);

    public async Task<string> GetModelInUseAsync(CancellationToken ct) =>
        (await motor().GetDefaultsAsync(ct).ConfigureAwait(false)).FirstOrDefault(d => d.Function == "voz")?.InUse ?? "";

    public IAsyncEnumerable<LlmVoiceChunk> SpeakAsync(LlmSpeakRequest request, CancellationToken ct) => motor().SpeakAsync(request, ct);
}

/// <summary>Estado da voz para a tela.</summary>
public enum CompanionVoiceState
{
    /// <summary>Desligada pelo usuário (o padrão).</summary>
    Off,

    /// <summary>Muda.</summary>
    Muted,

    /// <summary>Ligada, mas sem como falar; <see cref="CompanionVoiceStatus.Reason"/> diz por quê.</summary>
    Unavailable,

    /// <summary>Pronta.</summary>
    Ready,

    /// <summary>Falando agora.</summary>
    Speaking,
}

/// <summary>A voz agora.</summary>
/// <param name="State">Estado.</param>
/// <param name="Reason">Por que não fala, ou o último problema (pt-BR; vazio = nada).</param>
/// <param name="Voice">A voz padrão do motor.</param>
/// <param name="Model">O modelo que fala.</param>
/// <param name="Online">O texto das falas sai do computador.</param>
/// <param name="Emotions">O modelo interpreta emoções.</param>
public sealed record CompanionVoiceStatus(CompanionVoiceState State, string Reason, string Voice, string Model, bool Online, bool Emotions);

/// <summary>
/// A companheira em voz alta (CONTRACTS §24): recebe as falas dos scripts (<c>ctx.Voice</c>), pede o áudio ao motor-llm e
/// toca. Uma por vez, com fila curta. Quem pede nunca espera.
/// </summary>
/// <remarks>
/// Só fala com a função LIGADA pelo usuário na tela Áudio. Guarda em memória as últimas falas (texto e horário) para a
/// escuta reconhecer a própria voz (<see cref="IsEcho"/>).
/// </remarks>
public sealed partial class CompanionVoice : IVoiceOutput, IOwnVoice, IAsyncDisposable
{
    /// <summary>Falas esperando: passou disso, a mais velha sai.</summary>
    internal const int QueueSize = 2;

    internal const int MaxText = 600;

    /// <summary>Uma fala que esperou mais que isto já não combina com a cena.</summary>
    internal TimeSpan TooLate { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>Espera máxima pelo primeiro som.</summary>
    internal TimeSpan FirstSound { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>O som ainda chega ao microfone um pouco depois.</summary>
    private static readonly TimeSpan Tail = TimeSpan.FromMilliseconds(400);

    private static readonly TimeSpan OwnerPause = TimeSpan.FromMilliseconds(600);

    private readonly Func<CompanionVoiceSettings> _settings;
    private readonly ITextToSpeech _motor;
    private readonly IVoiceDevice _device;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly object _lock = new();
    private readonly LinkedList<Pending> _queue = new();
    private readonly Queue<Said> _said = new();
    private readonly Task _worker;
    private Pending? _current;
    private LlmVoiceStatus? _voice;
    private string _model = "";
    private string _problem = "";
    private string _playProblem = "";
    private DateTime _statusAt;
    private bool _wanted;
    private int _speechTicks;
    private DateTime _ownerAt;
    private bool _hearsItself;
    private string _hearsItselfOn = "";
    private volatile float _duck = 1;
    private DateTime _duckedAt;
    private VoiceCut? _lastCut;

    /// <summary>O volume enquanto não se sabe se o usuário está falando com ela ou só tossiu.</summary>
    private const float Ducked = 0.15f;

    /// <summary>Leituras seguidas de fala (~0,1 s cada) para parar de vez, com e sem baixar o volume antes.</summary>
    private const int CutTicks = 7;
    private const int HardCutTicks = 3;

    /// <summary>Depois do último som do usuário, quanto espera a transcrição antes de voltar ao volume normal.</summary>
    private static readonly TimeSpan DuckHold = TimeSpan.FromSeconds(1.5);

    /// <param name="settings">Os ajustes da tela Áudio.</param>
    /// <param name="motor">Texto → voz.</param>
    /// <param name="device">Onde toca.</param>
    /// <param name="interval">De quanto em quanto tempo consulta o motor.</param>
    public CompanionVoice(Func<CompanionVoiceSettings> settings, ITextToSpeech motor, IVoiceDevice device, TimeSpan? interval = null)
    {
        _settings = settings;
        _motor = motor;
        _device = device;
        _interval = interval ?? TimeSpan.FromSeconds(15);
        _worker = Task.Run(WorkAsync);
    }

    /// <summary>Algo mudou para a tela. Sai de uma thread do pool.</summary>
    public event Action? Changed;

    /// <summary>As saídas de som.</summary>
    public IReadOnlyList<VoiceDeviceInfo> Devices => _device.List();

    public CompanionVoiceStatus Status
    {
        get
        {
            var s = _settings();
            lock (_lock)
            {
                var model = _voice?.Models.FirstOrDefault(m => m.Name == _model);
                var (state, reason) =
                    _current is { Playing: true } ? (CompanionVoiceState.Speaking, "")
                    : !s.Enabled ? (CompanionVoiceState.Off, _voice is { Available: true } ? _playProblem : Problem())
                    : s.Muted ? (CompanionVoiceState.Muted, "")
                    : _voice is not { Available: true } ? (CompanionVoiceState.Unavailable, Problem())
                    : (CompanionVoiceState.Ready, _playProblem);
                return new CompanionVoiceStatus(state, reason, _voice?.DefaultVoice?.Name ?? "", _model, model?.Online ?? _model.Contains(':'), model?.Emotions ?? false);
            }
        }
    }

    public bool Available
    {
        get
        {
            var s = _settings();
            lock (_lock)
            {
                return s is { Enabled: true, Muted: false } && _voice is { Available: true };
            }
        }
    }

    public VoiceCut? LastCut
    {
        get
        {
            lock (_lock)
            {
                return _lastCut;
            }
        }
    }

    // ------------------------------------------------------------------ pedir e calar

    public bool Speak(VoiceLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Available && Enqueue(line, test: false);
    }

    /// <summary>O botão "Testar" da tela: fala mesmo com a função desligada (foi a pessoa quem clicou).</summary>
    public void Test(string text)
    {
        lock (_lock)
        {
            _wanted = true;
            _playProblem = "";
        }

        Enqueue(new VoiceLine(text, Urgent: true), test: true);
    }

    public void Stop()
    {
        lock (_lock)
        {
            _queue.Clear();
            _current?.Cut.Cancel();
        }
    }

    /// <summary>A tela mudou os ajustes (ou abriu): aplica na hora e consulta o motor de novo.</summary>
    public void Refresh()
    {
        var s = _settings();
        lock (_lock)
        {
            _wanted = true;
            _statusAt = default;
            if (_hearsItselfOn != s.DeviceId)
            {
                (_hearsItself, _hearsItselfOn) = (false, s.DeviceId);
            }

            if (!s.Enabled || s.Muted)
            {
                for (var node = _queue.First; node is not null;)
                {
                    var next = node.Next;
                    if (!node.Value.IsTest)
                    {
                        _queue.Remove(node);
                    }

                    node = next;
                }

                if (_current is { IsTest: false } current)
                {
                    current.Cut.Cancel();
                }
            }
        }

        Wake();
        Changed?.Invoke();
    }

    private bool Enqueue(VoiceLine line, bool test)
    {
        var text = Clean(line.Text);
        if (text.Length == 0 || _stopping.IsCancellationRequested)
        {
            return false;
        }

        lock (_lock)
        {
            // A mesma frase já está saindo ou esperando: não repete.
            if (_queue.Any(p => p.Line.Text == text) || (_current is { } now && now.Line.Text == text && !line.Urgent))
            {
                return false;
            }

            if (line.Urgent)
            {
                _queue.Clear();
                _current?.Cut.Cancel();
            }

            while (_queue.Count >= QueueSize)
            {
                _queue.RemoveFirst();
            }

            _queue.AddLast(new Pending(line with { Text = text }, DateTime.UtcNow, test));
        }

        Wake();
        return true;
    }

    /// <summary>Tira o que não se lê em voz alta (emojis, marcas, o que está entre parênteses) e corta no fim de uma frase.</summary>
    internal static string Clean(string text)
    {
        var plain = Spaces().Replace(Unspeakable().Replace(Notes().Replace(text ?? "", " "), " "), m => m.Groups["p"].Success ? "" : " ").Trim();
        if (!plain.Any(char.IsLetterOrDigit))
        {
            return "";
        }

        if (plain.Length <= MaxText)
        {
            return plain;
        }

        var head = plain[..MaxText];
        var end = head.LastIndexOfAny(['.', '!', '?', '…']);
        return end > MaxText / 3 ? head[..(end + 1)] : head[..Math.Max(head.LastIndexOf(' '), 1)];
    }

    // ------------------------------------------------------------------ o usuário e o eco

    /// <summary>
    /// Uma leitura do medidor do microfone. A voz do usuário baixa a da companheira na hora; se continuar, ela para. Um
    /// "aham", uma tosse ou uma risada só baixam o volume por um instante.
    /// </summary>
    public void Hear(AudioLevel level)
    {
        if (level.Source != AudioSource.Microphone)
        {
            return;
        }

        var s = _settings();
        IVoicePlayback? changed = null;
        lock (_lock)
        {
            _speechTicks = level.State == "speech" ? _speechTicks + 1 : 0;
            if (_speechTicks > 0)
            {
                _duckedAt = DateTime.UtcNow;
            }
            else if (_duck < 1 && DateTime.UtcNow - _duckedAt > DuckHold)
            {
                _duck = 1;
                changed = _current?.Playback;
            }

            // Caixa de som sem cancelamento de eco: o microfone ouve a própria companheira. O corte fica para a
            // transcrição (OwnerSpoke).
            var over = _current is { Playing: true };
            if (over && s.StopWhenISpeak && !_hearsItself)
            {
                if (_speechTicks >= (s.SoftInterrupt ? CutTicks : HardCutTicks))
                {
                    CutByOwner();
                }
                else if (s.SoftInterrupt && _speechTicks == 2 && _duck >= 1)
                {
                    _duck = Ducked;
                    changed = _current?.Playback;
                }
            }

            if (_speechTicks >= 3 && (!over || (s.StopWhenISpeak && !_hearsItself)))
            {
                _ownerAt = DateTime.UtcNow;
            }
        }

        changed?.VolumeChanged();
    }

    public bool OwnerSpoke(string text, DateTime from, DateTime to)
    {
        var s = _settings();
        IVoicePlayback? changed = null;
        var aside = false;
        lock (_lock)
        {
            var over = _current is { Playing: true } || _said.Any(x => x.From < to && (x.To ?? DateTime.UtcNow) > from);
            aside = over && s.SoftInterrupt && Aside(text);
            if (aside)
            {
                _duck = 1;
                changed = _current?.Playback;
            }
            else if (s.StopWhenISpeak && _current is { Playing: true } current && current.Since < to)
            {
                CutByOwner();
            }
        }

        changed?.VolumeChanged();
        return !aside;
    }

    /// <summary>Só mostra que está ouvindo ("aham", risada): não é conversa nova.</summary>
    internal static bool Aside(string text) => Nodding().IsMatch(GameText.Fold(text));

    // Com _lock: cala e guarda até onde ela falou.
    private void CutByOwner()
    {
        if (_current is not { } current)
        {
            return;
        }

        if (!current.IsTest && !current.Cut.IsCancellationRequested)
        {
            var spoken = current.SpokenLetters(DateTime.UtcNow);
            var text = current.Line.Text;
            var left = string.Join(' ', _queue.Where(p => !p.IsTest).Select(p => p.Line.Text).Prepend(text[spoken..].Trim())).Trim();
            if (left.Length > 0)
            {
                _lastCut = new VoiceCut(text[..spoken].Trim(), left, DateTimeOffset.UtcNow);
            }
        }

        _queue.Clear();
        current.Cut.Cancel();
    }

    public bool IsEcho(AudioSource source, string text, DateTime from, DateTime to)
    {
        lock (_lock)
        {
            var overlap = TimeSpan.Zero;
            var heard = new List<string>();
            foreach (var said in _said)
            {
                var start = said.From > from ? said.From : from;
                var end = (said.To ?? DateTime.UtcNow) + Tail;
                end = end < to ? end : to;
                if (end > start)
                {
                    overlap += end - start;
                    heard.Add(said.Text);
                }
            }

            if (heard.Count == 0 || !AudioEcho.Same(text, string.Join(' ', heard)))
            {
                return false;
            }

            // "Vem" dito por cima de "vem comigo" é ordem do usuário; uma frase inteira igual, ou no meio da fala dela, é eco.
            var echo = AudioEcho.Words(text).Count >= 3 || overlap >= (to - from) * 0.5;
            _hearsItself |= echo && source == AudioSource.Microphone; // no som do jogo ela aparece sempre que fala por lá
            return echo;
        }
    }

    // ------------------------------------------------------------------ falar

    private async Task WorkAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                await ReadStatusAsync(_stopping.Token).ConfigureAwait(false);
                if (Next(out var wait) is { } line)
                {
                    await PlayAsync(line).ConfigureAwait(false);
                    continue;
                }

                await _wake.WaitAsync(wait, _stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private Pending? Next(out TimeSpan wait)
    {
        lock (_lock)
        {
            wait = _interval;
            while (_queue.First is { } first)
            {
                if (DateTime.UtcNow - first.Value.At > TooLate)
                {
                    _queue.RemoveFirst();
                    continue;
                }

                // O usuário está falando: espera ele terminar (o que é urgente não espera).
                if (!first.Value.Line.Urgent && DateTime.UtcNow - _ownerAt < OwnerPause)
                {
                    wait = TimeSpan.FromMilliseconds(100);
                    return null;
                }

                _queue.RemoveFirst();
                return _current = first.Value;
            }

            return null;
        }
    }

    private async Task PlayAsync(Pending line)
    {
        using var ct = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, line.Cut.Token);
        using var late = new CancellationTokenSource(FirstSound);
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct.Token, late.Token);
        // Começa a localizar já: quando o som chegar, a posição é conhecida.
        using var direction = new VoiceDirection(line.Line.Source, _settings);
        IVoicePlayback? playback = null;
        Said? said = null;
        var problem = "";
        try
        {
            LlmSavedVoice? voice;
            lock (_lock)
            {
                voice = _voice?.Find(line.Line.Voice);
            }

            var missing = voice is null && line.Line.Voice.Length > 0;
            var request = new LlmSpeakRequest(Aloud(line.Line.Text, voice), Name(line.Line.Emotion), (float)line.Line.Intensity, line.Line.Voice.Length > 0 ? voice?.Id ?? "" : "");
            await foreach (var chunk in _motor.SpeakAsync(request, first.Token).ConfigureAwait(false))
            {
                ct.Token.ThrowIfCancellationRequested();
                if (playback is null)
                {
                    late.CancelAfter(Timeout.InfiniteTimeSpan);
                    playback = Open(line, chunk.SampleRate, direction);
                    lock (_lock)
                    {
                        line.Playback = playback;
                    }

                    said = Started(line, chunk.Model);
                }

                playback.Write(chunk.Pcm.Span);
                line.Seconds += chunk.Pcm.Length / 2.0 / Math.Max(1, chunk.SampleRate);
            }

            if (playback is not null)
            {
                line.Complete = true;
                await playback.FinishAsync(ct.Token).ConfigureAwait(false);
            }

            if (missing)
            {
                problem = $"O motor-llm não tem a voz \"{line.Line.Voice}\": falei com a padrão. Crie uma na tela Voz do motor ou escolha outra nas opções do projeto.";
            }
        }
        catch (OperationCanceledException)
        {
            if (late.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                problem = "A voz demorou demais para começar; a fala foi descartada.";
            }
        }
        catch (Exception e)
        {
            problem = e.Message;
            _statusAt = default;
        }
        finally
        {
            playback?.Dispose();
            lock (_lock)
            {
                if (said is not null)
                {
                    said.To = DateTime.UtcNow;
                }

                line.Playback = null;
                _duck = 1;
                _current = null;
                _playProblem = problem;
            }

            line.Cut.Dispose();
            Changed?.Invoke();
        }
    }

    // Pelo jogo, se ele souber tocar a voz e isso servir a alguém; senão, na saída deste computador.
    private IVoicePlayback Open(Pending line, int rate, VoiceDirection direction)
    {
        IVoicePlayback Here() => _device.Open(_settings().DeviceId, rate, () => Duck(direction.Gain));
        var s = _settings();
        return line.Line.Source is { PlaysInGame: true } source && (s.Directional || s.OthersHear) ? new GamePlayback(source, _settings, rate, Here, () => _duck, Face(line.Line.Emotion)) : Here();
    }

    private VoiceGain Duck(VoiceGain gain) => new(gain.Left * _duck, gain.Right * _duck);

    // A emoção no contrato do jogo (CompanionVoiceChunk.emotion).
    private static string Face(VoiceEmotion emotion) => emotion == VoiceEmotion.Neutral ? "" : emotion.ToString().ToLowerInvariant();

    // Números e siglas por extenso, se a voz é de português.
    private string Aloud(string text, LlmSavedVoice? voice)
    {
        string language;
        lock (_lock)
        {
            language = (voice ?? _voice?.DefaultVoice)?.Language ?? "";
        }

        return language.StartsWith("pt", StringComparison.OrdinalIgnoreCase) ? Clean(SpokenText.Portuguese(text)) : text;
    }

    private Said Started(Pending line, string model)
    {
        var said = new Said(line.Line.Text, DateTime.UtcNow);
        lock (_lock)
        {
            line.Playing = true;
            line.Since = said.From;
            if (model.Length > 0)
            {
                _model = model;
            }

            _said.Enqueue(said);
            while (_said.Count > 12)
            {
                _said.Dequeue();
            }
        }

        Changed?.Invoke();
        return said;
    }

    /// <summary>Só consulta o motor com a função ligada (ou a tela aberta pediu).</summary>
    private async Task ReadStatusAsync(CancellationToken ct)
    {
        bool read;
        lock (_lock)
        {
            read = _wanted || (_settings().Enabled && DateTime.UtcNow - _statusAt >= _interval);
            _wanted = false;
        }

        if (!read)
        {
            return;
        }

        LlmVoiceStatus? voice = null;
        var (model, problem) = ("", "");
        try
        {
            voice = await _motor.GetStatusAsync(ct).ConfigureAwait(false);
            model = await _motor.GetModelInUseAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Qualquer falha vira motivo na tela: esta tarefa não pode morrer.
            problem = e is LlmUnavailableException ? "O motor-llm está fechado: é ele que gera a voz." : $"O motor-llm falhou: {e.Message}";
        }

        bool changed;
        lock (_lock)
        {
            changed = problem != _problem || model != _model || !Same(_voice, voice);
            (_voice, _model, _problem, _statusAt) = (voice, model, problem, DateTime.UtcNow);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private static bool Same(LlmVoiceStatus? a, LlmVoiceStatus? b) =>
        a is null || b is null
            ? a is null && b is null
            : a.Available == b.Available && a.Reason == b.Reason && a.Models.SequenceEqual(b.Models)
              && a.Voices.Select(v => (v.Id, v.Name, v.IsDefault, v.Gender, v.AgeGroup)).SequenceEqual(b.Voices.Select(v => (v.Id, v.Name, v.IsDefault, v.Gender, v.AgeGroup)));

    private string Problem() =>
        _problem.Length > 0 ? _problem
        : _voice is null ? "Consultando o motor-llm…"
        : _voice.Reason.Length > 0 ? _voice.Reason
        : "Nenhuma voz pronta no motor-llm.";

    /// <summary>O nome da emoção no contrato do motor.</summary>
    internal static string Name(VoiceEmotion emotion) => emotion switch
    {
        VoiceEmotion.Happy => "alegre",
        VoiceEmotion.Whisper => "sussurro",
        VoiceEmotion.Angry => "raiva",
        VoiceEmotion.Afraid => "medo",
        VoiceEmotion.Sad => "triste",
        VoiceEmotion.Surprised => "surpresa",
        _ => "neutra",
    };

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException)
        {
            // já vai acordar, ou já acabou
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        Stop();
        await _worker.ConfigureAwait(false);
    }

    // "(já tinha pedra)", "[pensando]": explicação para ler, não para falar.
    [GeneratedRegex(@"\((?:[^()]|\([^()]*\))*\)|\[[^\[\]]*\]")]
    private static partial Regex Notes();

    [GeneratedRegex(@"^(?:(?:a+ha+m+|u+hu+m+|h+u*m+|a+h+n*|e+h+|ta|sei|certo|ok|okay|entendi|legal|isso|pois e|aham|(?:h[aeiou]+)+h?|(?:k){2,}|rs+(?:rs)*)(?: |$))+$")]
    private static partial Regex Nodding();

    [GeneratedRegex(@"[\p{Cs}\p{So}\p{Cc}*_#`~|<>\[\]{}]+")]
    private static partial Regex Unspeakable();

    [GeneratedRegex(@"\s+(?<p>(?=[.,!?…;:]))?")]
    private static partial Regex Spaces();

    private sealed class Pending(VoiceLine line, DateTime at, bool test)
    {
        public VoiceLine Line { get; } = line;

        public DateTime At { get; } = at;

        public bool IsTest { get; } = test;

        /// <summary>Já saiu som.</summary>
        public bool Playing { get; set; }

        public DateTime Since { get; set; }

        public IVoicePlayback? Playback { get; set; }

        /// <summary>Quanto áudio já foi gerado, e se é a fala inteira.</summary>
        public double Seconds { get; set; }

        public bool Complete { get; set; }

        /// <summary>Quantas letras já saíram, pelo tempo tocado, até o fim de uma palavra.</summary>
        public int SpokenLetters(DateTime now)
        {
            const double LettersPerSecond = 14;
            var text = Line.Text;
            var total = Complete ? Seconds : Math.Max(Seconds, text.Length / LettersPerSecond);
            var at = total <= 0 ? 0 : (int)(text.Length * Math.Clamp(((now - Since).TotalSeconds - 0.3) / total, 0, 1));
            return at >= text.Length ? text.Length : Math.Max(0, text.LastIndexOf(' ', at));
        }

        public CancellationTokenSource Cut { get; } = new();
    }

    private sealed class Said(string text, DateTime from)
    {
        public string Text { get; } = text;

        public DateTime From { get; } = from;

        public DateTime? To { get; set; }
    }
}
