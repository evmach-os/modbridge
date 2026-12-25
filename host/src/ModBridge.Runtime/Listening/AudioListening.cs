using System.Security.Cryptography;
using System.Threading.Channels;
using Grpc.Core;
using ModBridge.Llm;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Runtime.Listening;

/// <summary>Quem está usando o que é ouvido: a sessão do projeto rodando e o que ele trata.</summary>
/// <param name="SessionId">Sessão do jogo.</param>
/// <param name="Voice">Tem ação ou cérebro para <c>player.voice</c>.</param>
/// <param name="GameSpeech">Tem ação ou cérebro para <c>hearing.speech</c>.</param>
public sealed record AudioConsumer(string SessionId, bool Voice, bool GameSpeech);

/// <summary>Estado de uma fonte para a tela.</summary>
public enum AudioState
{
    /// <summary>Desligada pelo usuário (o padrão).</summary>
    Off,

    /// <summary>Ligada, esperando algo; <see cref="AudioSourceStatus.Reason"/> diz o quê. Dispositivo fechado.</summary>
    Waiting,

    /// <summary>Mudo: dispositivo fechado.</summary>
    Muted,

    /// <summary>O DISPOSITIVO ESTÁ ABERTO e ouvindo.</summary>
    Listening,
}

/// <summary>Uma fonte agora.</summary>
/// <param name="State">Estado.</param>
/// <param name="Reason">Por que espera, ou o último problema (pt-BR; vazio = nada).</param>
/// <param name="Device">Nome do dispositivo aberto.</param>
/// <param name="Testing">Aberta pelo teste da tela (nada vai para o jogo nem para a IA).</param>
public sealed record AudioSourceStatus(AudioState State, string Reason, string Device, bool Testing);

/// <summary>Uma leitura do medidor.</summary>
/// <param name="Source">Fonte.</param>
/// <param name="RmsDb">Nível (dBFS), já com o volume de captação.</param>
/// <param name="PeakDb">Pico.</param>
/// <param name="State"><c>silence</c>, <c>noise</c>, <c>speech</c>, <c>muted</c> ou <c>waiting</c>.</param>
/// <param name="Speech">Probabilidade de fala, 0 a 1.</param>
/// <param name="Limited">O limitador atuou: volume de captação alto demais.</param>
public sealed record AudioLevel(AudioSource Source, float RmsDb, float PeakDb, string State, float Speech, bool Limited);

/// <summary>Uma linha do histórico (só em memória): o que foi ouvido, ou descartado e por quê.</summary>
/// <param name="Id">Número crescente.</param>
/// <param name="At">Quando.</param>
/// <param name="Source">Fonte.</param>
/// <param name="Heard">Virou fala para a IA (ou, no teste, viraria).</param>
/// <param name="Text">A transcrição, se houve.</param>
/// <param name="Reason">Por que foi descartado: <c>noise</c>, <c>too_short</c>, <c>no_speech</c>, <c>vazia</c>, <c>sem_fala</c>,
/// <c>inventada</c>, <c>confianca_baixa</c>, <c>echo</c>, <c>own_voice</c>, <c>aside</c>, <c>late</c> ou <c>error</c>.</param>
/// <param name="DurationMs">Duração.</param>
/// <param name="Db">Nível.</param>
/// <param name="Speech">Probabilidade de fala do detector.</param>
/// <param name="Confidence">Confiança da transcrição.</param>
/// <param name="ElapsedMs">Quanto a transcrição levou.</param>
/// <param name="Testing">Veio do teste da tela.</param>
public sealed record AudioHistoryItem(
    long Id, DateTimeOffset At, AudioSource Source, bool Heard, string Text, string Reason, int DurationMs, float Db, float Speech, float Confidence, int ElapsedMs, bool Testing)
{
    /// <summary>O que dizer no Console; nulo = barulho, nada a dizer.</summary>
    public string? ConsoleLine
    {
        get
        {
            var sure = Confidence > 0 ? $" (certeza {Math.Round(Confidence * 100)}%)" : "";
            var text = Text.Length > 0 ? $": \"{Text}\"{sure}" : "";
            return Heard ? $"{(Testing ? "teste, entendi" : "entendi")}{text}" : Reason switch
            {
                "noise" or "too_short" or "no_speech" => null,
                "error" => $"não deu para usar a fala{text}",
                "own_voice" => $"ignorei, era a companheira falando{text}",
                "echo" => $"ignorei, era o som do jogo{text}",
                "aside" => $"ignorei, você só mostrou que está ouvindo{text}",
                "late" => "ignorei uma fala: a transcrição atrasou demais",
                _ => $"não entendi com certeza{text}",
            };
        }
    }
}

/// <summary>A voz da companheira, para a escuta não confundir com a do usuário.</summary>
public interface IOwnVoice
{
    /// <summary>O que foi ouvido entre os dois instantes (UTC) era ela falando?</summary>
    bool IsEcho(AudioSource source, string text, DateTime from, DateTime to);

    /// <summary>O usuário falou de verdade entre os dois instantes (UTC). Falso = só um "aham" por cima da voz dela: não é conversa.</summary>
    bool OwnerSpoke(string text, DateTime from, DateTime to);
}

/// <summary>Fala → texto (o motor-llm; nos testes, um de mentira).</summary>
public interface ISpeechToText
{
    /// <summary>Estado dos modelos. Nulo = o motor em uso não tem fala → texto; lança <see cref="LlmException"/> com o motor fechado.</summary>
    Task<LlmSpeechStatus?> GetStatusAsync(CancellationToken ct);

    /// <summary>Transcreve PCM s16le de 16 kHz mono.</summary>
    Task<LlmTranscription> TranscribeAsync(ReadOnlyMemory<byte> pcm, string model, string language, string vocabulary, CancellationToken ct);

    /// <summary>Tira o modelo da memória.</summary>
    Task UnloadAsync(CancellationToken ct);
}

/// <summary>O motor-llm em uso pelo ModBridge.</summary>
public sealed class MotorSpeechToText(Func<MotorLlmClient> motor) : ISpeechToText
{
    public Task<LlmSpeechStatus?> GetStatusAsync(CancellationToken ct) => motor().GetSpeechAsync(ct);

    public Task<LlmTranscription> TranscribeAsync(ReadOnlyMemory<byte> pcm, string model, string language, string vocabulary, CancellationToken ct) =>
        motor().TranscribeAsync(pcm, model, language, vocabulary, ct);

    public Task UnloadAsync(CancellationToken ct) => motor().UnloadSpeechModelAsync(ct);
}

/// <summary>
/// Ouve o microfone e o som do jogo e entrega as falas à IA (CONTRACTS §23): abre a escuta no bridge, manda cada trecho
/// ao motor-llm e publica <c>player.voice</c> ou <c>hearing.speech</c>.
/// </summary>
/// <remarks>
/// Uma fonte só abre o dispositivo quando está LIGADA pelo usuário, sem mudo, com um jogo conectado, um projeto rodando que
/// usa aquele evento e o modelo de fala baixado — ou durante o teste da tela Áudio. Faltou qualquer uma: fecha na hora.
/// O áudio e o histórico só existem em memória.
/// </remarks>
public sealed class AudioListening : IAsyncDisposable
{
    /// <summary>Variável de ambiente do processo do bridge com a chave.</summary>
    public const string KeyVariable = "MODBRIDGE_AUDIO_KEY";

    private const string KeyMetadata = "x-modbridge-audio-key";
    private const int HistorySize = 60;

    /// <summary>Um trecho que esperou mais que isto já não é conversa.</summary>
    private static readonly TimeSpan TooLate = TimeSpan.FromSeconds(12);

    /// <summary>Quanto o fim da fala do jogo pode chegar depois do eco dela no microfone.</summary>
    private static readonly TimeSpan EchoSlack = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(60);

    private readonly AudioSettingsStore _store;
    private readonly string _key;
    private readonly Func<string?> _bridgeAddress;
    private readonly Func<AudioConsumer?> _consumer;
    private readonly ISpeechToText _speech;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly object _lock = new();
    private readonly List<AudioHistoryItem> _history = [];
    private readonly Dictionary<AudioSource, Source> _sources = new()
    {
        [AudioSource.Microphone] = new(AudioSource.Microphone),
        [AudioSource.Game] = new(AudioSource.Game),
    };

    private readonly Task _supervisor;
    private readonly Task _transcriber;
    private ModBridgeClient? _client;
    private string? _clientAddress;
    private long _nextId;
    private AudioSource? _test;
    private DateTime _testUntil;
    private LlmSpeechStatus? _models;
    private string _modelProblem = "";
    private DateTime _modelsAt;
    private bool _transcribed;
    private (string Session, string Player) _player;

    /// <param name="store">Ajustes (tela Áudio).</param>
    /// <param name="key">A chave dada ao bridge em <see cref="KeyVariable"/> (<see cref="NewKey"/>).</param>
    /// <param name="bridgeAddress">Endereço do Control API do bridge iniciado por este processo.</param>
    /// <param name="consumer">O projeto rodando agora (nulo = nenhum).</param>
    /// <param name="speech">Fala → texto.</param>
    /// <param name="interval">De quanto em quanto tempo confere as condições.</param>
    public AudioListening(
        AudioSettingsStore store, string key, Func<string?> bridgeAddress, Func<AudioConsumer?> consumer, ISpeechToText speech, TimeSpan? interval = null)
    {
        _store = store;
        _key = key;
        _bridgeAddress = bridgeAddress;
        _consumer = consumer;
        _speech = speech;
        _interval = interval ?? TimeSpan.FromMilliseconds(500);
        _supervisor = Task.Run(SuperviseAsync);
        _transcriber = Task.Run(TranscribeLoopAsync);
    }

    /// <summary>Uma chave nova (por execução do Studio; nunca gravada).</summary>
    public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>Algo mudou (estado, ajustes, modelos). Sai de uma thread do pool.</summary>
    public event Action? Changed;

    /// <summary>Leitura do medidor (~10 por segundo por fonte aberta).</summary>
    public event Action<AudioLevel>? Level;

    /// <summary>Entrou uma linha no histórico.</summary>
    public event Action<AudioHistoryItem>? HistoryAdded;

    public AudioSettings Settings => _store.Current;

    /// <summary>A voz da companheira (nulo = ela não fala).</summary>
    public IOwnVoice? OwnVoice { get; set; }

    /// <summary>Estado dos modelos de fala (nulo = desconhecido) e o problema com eles, se houver.</summary>
    public (LlmSpeechStatus? Status, string Problem) Models
    {
        get
        {
            lock (_lock)
            {
                return (_models, _modelProblem);
            }
        }
    }

    /// <summary>O microfone está aberto agora (o indicador da tela)?</summary>
    public bool MicrophoneOpen => Status(AudioSource.Microphone).State == AudioState.Listening;

    public AudioSourceStatus Status(AudioSource source)
    {
        lock (_lock)
        {
            return _sources[source].Status;
        }
    }

    /// <summary>O histórico, do mais novo para o mais antigo.</summary>
    public IReadOnlyList<AudioHistoryItem> History
    {
        get
        {
            lock (_lock)
            {
                return Enumerable.Reverse(_history).ToList();
            }
        }
    }

    public void ClearHistory()
    {
        lock (_lock)
        {
            _history.Clear();
        }
    }

    /// <summary>Grava os ajustes e aplica na hora. Só a tela Áudio chama.</summary>
    public AudioSettings Update(AudioSettings settings)
    {
        var saved = _store.Save(settings);
        // Desligar e o mudo não esperam a próxima conferência.
        foreach (var source in _sources.Values)
        {
            if ((!saved[source.Kind].Enabled || saved[source.Kind].Muted) && _test != source.Kind)
            {
                source.Close();
            }
        }

        Wake();
        return saved;
    }

    /// <summary>Abre a fonte para o teste da tela (até 60 s), sem jogo nem projeto. Nulo = termina o teste.</summary>
    public void Test(AudioSource? source)
    {
        lock (_lock)
        {
            if (_test is { } old && old != source)
            {
                _sources[old].Close();
            }

            _test = source;
            _testUntil = DateTime.UtcNow + TestLimit;
        }

        Wake();
    }

    /// <summary>Lê de novo o estado dos modelos (a tela pediu, ou um download começou).</summary>
    public void RefreshModels()
    {
        _modelsAt = default;
        Wake();
    }

    /// <summary>Os microfones conectados (não abre nenhum).</summary>
    public async Task<IReadOnlyList<AudioDevice>> ListMicrophonesAsync(CancellationToken ct)
    {
        var client = Client() ?? throw new ModBridgeUnavailableException("O bridge do ModBridge não está pronto.");
        var response = await client.InvokeAsync(
            o => new Protocol.V1.Listening.ListeningClient(client.Raw.CallInvoker).ListAudioDevicesAsync(new ListAudioDevicesRequest(), o.WithHeaders(Headers())), null, ct).ConfigureAwait(false);
        return response.Microphones;
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        foreach (var source in _sources.Values)
        {
            source.Close();
        }

        await Task.WhenAll(_supervisor, _transcriber).ConfigureAwait(false);
        if (_client is not null)
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ quem abre e quem fecha

    private async Task SuperviseAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                await ReconcileAsync(_stopping.Token).ConfigureAwait(false);
                await _wake.WaitAsync(_interval, _stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // já vai acordar
        }
    }

    private async Task ReconcileAsync(CancellationToken ct)
    {
        var settings = _store.Current;
        var consumer = Safe(_consumer);
        AudioSource? test;
        lock (_lock)
        {
            if (_test is not null && DateTime.UtcNow > _testUntil)
            {
                _test = null;
            }

            test = _test;
        }

        var enabled = settings.Microphone.Enabled || settings.Game.Enabled;
        if (enabled || test is not null)
        {
            await ReadModelsAsync(settings.Model, ct).ConfigureAwait(false);
        }
        else if (_transcribed)
        {
            // Tudo desligado: o modelo de fala sai da memória.
            _transcribed = false;
            await IgnoreAsync(() => _speech.UnloadAsync(ct)).ConfigureAwait(false);
        }

        var alive = consumer is not null && await SessionAliveAsync(consumer.SessionId, ct).ConfigureAwait(false);
        foreach (var source in _sources.Values)
        {
            var s = settings[source.Kind];
            var testing = test == source.Kind;
            var uses = source.Kind == AudioSource.Microphone ? consumer?.Voice : consumer?.GameSpeech;
            var (state, reason) = testing ? (AudioState.Listening, "")
                : !s.Enabled ? (AudioState.Off, "")
                : s.Muted ? (AudioState.Muted, "")
                : consumer is null || !alive ? (AudioState.Waiting, "Esperando um jogo conectado com um projeto rodando.")
                : uses != true ? (AudioState.Waiting, source.Kind == AudioSource.Microphone
                    ? "O projeto rodando não usa a voz (nenhuma ação para player.voice)."
                    : "O projeto rodando não usa as falas do jogo (nenhuma ação para hearing.speech).")
                : (AudioState.Listening, "");
            if (state == AudioState.Listening && ModelProblem(settings.Model) is { } problem && !testing)
            {
                (state, reason) = (AudioState.Waiting, problem);
            }

            if (state != AudioState.Listening)
            {
                source.Close();
                Set(source, new AudioSourceStatus(state, reason, "", false));
                continue;
            }

            var config = Config(source.Kind, s, consumer?.SessionId ?? "", testing);
            if (source.Running && source.Testing == testing && source.Consumer == consumer?.SessionId)
            {
                source.Configure(config);
                continue;
            }

            source.Close();
            if (DateTime.UtcNow >= source.RetryAt)
            {
                Start(source, config, testing, consumer?.SessionId);
            }
        }
    }

    private static ListenConfig Config(AudioSource source, AudioSourceSettings s, string session, bool testing)
    {
        var config = new ListenConfig
        {
            Source = source == AudioSource.Microphone ? ListenSource.Microphone : ListenSource.Game,
            DeviceId = s.DeviceId,
            Session = source == AudioSource.Game ? session : "",
            GainDb = s.GainDb,
            TriggerDb = s.TriggerDb,
            Sensitivity = s.Sensitivity switch
            {
                "low" => SpeechSensitivity.Low,
                "high" => SpeechSensitivity.High,
                _ => SpeechSensitivity.Medium,
            },
            EndSilenceMs = (uint)s.EndSilenceMs,
            PreRollMs = (uint)s.PreRollMs,
            MaxMs = (uint)s.MaxSeconds * 1000,
            PushToTalk = s.PushToTalk && !testing,
            TalkKey = (uint)s.TalkKey,
            CancelEcho = source == AudioSource.Microphone && s.CancelEcho,
        };
        if (s.MinSpeechMs > 0)
        {
            config.MinSpeechMs = (uint)s.MinSpeechMs;
        }

        return config;
    }

    private void Start(Source source, ListenConfig config, bool testing, string? consumer)
    {
        if (Client() is not { } client)
        {
            Set(source, new AudioSourceStatus(AudioState.Waiting, "Esperando o bridge do ModBridge.", "", testing));
            return;
        }

        var run = source.Open(config, testing, consumer);
        Set(source, new AudioSourceStatus(AudioState.Waiting, "Abrindo…", "", testing));
        _ = Task.Run(async () =>
        {
            var problem = "";
            try
            {
                await ListenAsync(client, source, run).ConfigureAwait(false);
            }
            catch (RpcException e) when (e.StatusCode == StatusCode.PermissionDenied)
            {
                problem = "O bridge em uso não foi aberto por este ModBridge, por isso não aceita ouvir. Feche o outro bridge e reabra o ModBridge.";
            }
            catch (RpcException e) when (e.StatusCode == StatusCode.Unimplemented)
            {
                problem = "Esta versão do bridge não sabe ouvir. Atualize o ModBridge.";
            }
            catch (RpcException e)
            {
                problem = e.Status.Detail;
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or HttpRequestException or ObjectDisposedException)
            {
            }

            if (source.Ended(run) && !_stopping.IsCancellationRequested)
            {
                Set(source, new AudioSourceStatus(AudioState.Waiting, problem, "", testing));
                Wake();
            }
        });
    }

    private async Task ListenAsync(ModBridgeClient client, Source source, Run run)
    {
        using var call = new Protocol.V1.Listening.ListeningClient(client.Raw.CallInvoker).Listen(Headers(), cancellationToken: run.Token);
        await call.RequestStream.WriteAsync(run.Config, run.Token).ConfigureAwait(false);
        var writing = Task.Run(async () =>
        {
            await foreach (var config in run.Changes.Reader.ReadAllAsync(run.Token).ConfigureAwait(false))
            {
                await call.RequestStream.WriteAsync(config, run.Token).ConfigureAwait(false);
            }
        });
        try
        {
            while (await call.ResponseStream.MoveNext(run.Token).ConfigureAwait(false))
            {
                Received(source, run, call.ResponseStream.Current);
            }
        }
        finally
        {
            run.Changes.Writer.TryComplete();
            await IgnoreAsync(() => writing).ConfigureAwait(false);
        }
    }

    private void Received(Source source, Run run, ListenUpdate update)
    {
        switch (update.KindCase)
        {
            case ListenUpdate.KindOneofCase.Opened:
                Set(source, new AudioSourceStatus(AudioState.Listening, "", update.Opened.DeviceName, run.Testing), run);
                break;

            case ListenUpdate.KindOneofCase.Problem:
                Set(source, new AudioSourceStatus(AudioState.Waiting, update.Problem, "", run.Testing), run);
                break;

            case ListenUpdate.KindOneofCase.Level:
                var l = update.Level;
                Level?.Invoke(new AudioLevel(source.Kind, l.RmsDb, l.PeakDb, l.State switch
                {
                    ListenState.Noise => "noise",
                    ListenState.Speech => "speech",
                    ListenState.Muted => "muted",
                    ListenState.WaitingDevice => "waiting",
                    _ => "silence",
                }, l.SpeechProbability, l.Limited));
                break;

            case ListenUpdate.KindOneofCase.Discarded:
                var d = update.Discarded;
                Add(source.Kind, false, "", d.Reason, (int)d.DurationMs, d.RmsDb, d.SpeechProbability, 0, 0, run.Testing);
                break;

            case ListenUpdate.KindOneofCase.Segment:
                var pending = new Pending(source.Kind, update.Segment, run, DateTime.UtcNow, run.Config.PushToTalk);
                if (!source.Queue.Writer.TryWrite(pending))
                {
                    Discard(pending, "late");
                }

                _segments.Release();
                break;
        }
    }

    // ------------------------------------------------------------------ fala → texto → evento

    private sealed record Pending(AudioSource Source, ListenSegment Segment, Run Run, DateTime At, bool PushToTalk);

    private readonly SemaphoreSlim _segments = new(0);
    private readonly Queue<(DateTime From, DateTime To, string Text)> _gameLines = new();

    /// <summary>Um trecho por vez. O microfone passa na frente; antes dele, só o que o jogo falou no mesmo momento.</summary>
    private async Task TranscribeLoopAsync()
    {
        var microphone = _sources[AudioSource.Microphone].Queue.Reader;
        var game = _sources[AudioSource.Game].Queue.Reader;
        while (true)
        {
            try
            {
                await _segments.WaitAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // O som do jogo que sai na caixa entra no microfone: para reconhecer esse eco, a fala do jogo do mesmo
            // instante precisa ser transcrita antes.
            var gameFirst = microphone.TryPeek(out var voice) && game.TryPeek(out var line) && Began(line) < voice.At;
            if ((gameFirst && game.TryRead(out var next)) || microphone.TryRead(out next) || game.TryRead(out next))
            {
                await TranscribeAsync(next).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// O jogo e o eco dele no microfone terminam quase juntos, em qualquer ordem. Antes de aceitar a fala do microfone,
    /// transcreve o que o jogo disse no mesmo momento. A folga conta do fim do trecho: costuma caber na transcrição.
    /// </summary>
    private async Task HearGameFirstAsync(Pending voice)
    {
        var source = _sources[AudioSource.Game];
        var game = source.Queue.Reader;
        var left = voice.At + EchoSlack - DateTime.UtcNow;
        if (source.Running && left > TimeSpan.Zero && !game.TryPeek(out _))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(voice.Run.Token);
            limit.CancelAfter(left);
            try
            {
                await game.WaitToReadAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        while (game.TryPeek(out var line) && Began(line) < voice.At && game.TryRead(out line))
        {
            await TranscribeAsync(line).ConfigureAwait(false);
        }
    }

    private static DateTime Began(Pending p) => p.At - TimeSpan.FromMilliseconds(p.Segment.DurationMs);

    private async Task TranscribeAsync(Pending p)
    {
        // Desligou, silenciou ou fechou enquanto esperava: apagado sem transcrever.
        if (p.Run.Token.IsCancellationRequested)
        {
            return;
        }

        if (DateTime.UtcNow - p.At > TooLate)
        {
            Discard(p, "late");
            return;
        }

        var settings = _store.Current;
        LlmTranscription t;
        try
        {
            _transcribed = true;
            t = await _speech.TranscribeAsync(p.Segment.Pcm.Memory, settings.Model, settings.Language, settings.Vocabulary, p.Run.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e) when (e is LlmException or RpcException or InvalidOperationException)
        {
            RefreshModels();
            Discard(p, "error", text: e.Message);
            return;
        }

        if (p.Run.Token.IsCancellationRequested)
        {
            return;
        }

        if (t.Rejected.Length > 0)
        {
            Discard(p, t.Rejected, t.Text, t);
            return;
        }

        if (p.Source == AudioSource.Microphone)
        {
            await HearGameFirstAsync(p).ConfigureAwait(false);
            if (p.Run.Token.IsCancellationRequested)
            {
                return;
            }
        }

        if (OwnVoice?.IsEcho(p.Source, t.Text, Began(p), p.At) == true)
        {
            Discard(p, "own_voice", t.Text, t);
            return;
        }

        if (p.Source == AudioSource.Game)
        {
            _gameLines.Enqueue((Began(p), p.At, t.Text));
            while (_gameLines.Count > 20)
            {
                _gameLines.Dequeue();
            }
        }
        else if (_gameLines.Any(g => g.From < p.At && g.To > Began(p) && AudioEcho.Same(t.Text, g.Text)))
        {
            Discard(p, "echo", t.Text, t);
            return;
        }
        else if (OwnVoice?.OwnerSpoke(t.Text, Began(p), p.At) == false)
        {
            Discard(p, "aside", t.Text, t);
            return;
        }

        if (!p.Run.Testing && !await PublishAsync(p, t).ConfigureAwait(false))
        {
            Discard(p, "error", t.Text, t);
            return;
        }

        Add(p.Source, true, t.Text, "", (int)p.Segment.DurationMs, p.Segment.RmsDb, p.Segment.SpeechProbability, t.Confidence, (int)t.Elapsed.TotalMilliseconds, p.Run.Testing);
    }

    private async Task<bool> PublishAsync(Pending p, LlmTranscription t)
    {
        try
        {
            if (Client() is not { } client || p.Run.Consumer is not { } session)
            {
                return false;
            }

            var heard = new HeardSpeech
            {
                Source = p.Run.Config.Source,
                Session = session,
                Text = t.Text,
                Confidence = t.Confidence,
                DurationMs = p.Segment.DurationMs,
                Language = t.Language,
                PushToTalk = p.PushToTalk,
                PlayerId = p.Source == AudioSource.Microphone ? await PlayerAsync(client, session, p.Run.Token).ConfigureAwait(false) : "",
            };
            await client.InvokeAsync(
                o => new Protocol.V1.Listening.ListeningClient(client.Raw.CallInvoker).PublishHeardAsync(heard, o.WithHeaders(Headers())), null, p.Run.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is ModBridgeException or OperationCanceledException or RpcException)
        {
            return false;
        }
    }

    /// <summary>O jogador deste computador (quem fala no microfone); vazio se o jogo não disser.</summary>
    private async Task<string> PlayerAsync(ModBridgeClient client, string session, CancellationToken ct)
    {
        if (_player.Session == session && _player.Player.Length > 0)
        {
            return _player.Player;
        }

        try
        {
            var game = await client.GetSessionAsync(session, ct).ConfigureAwait(false);
            _player = (session, (await game.Player.GetLocalAsync(ct).ConfigureAwait(false)).Id);
        }
        catch (ModBridgeException)
        {
            return "";
        }

        return _player.Player;
    }

    // ------------------------------------------------------------------ apoio

    private void Discard(Pending p, string reason, string text = "", LlmTranscription? t = null) =>
        Add(p.Source, false, text, reason, (int)p.Segment.DurationMs, p.Segment.RmsDb, p.Segment.SpeechProbability, t?.Confidence ?? 0,
            (int)(t?.Elapsed.TotalMilliseconds ?? 0), p.Run.Testing);

    private void Add(AudioSource source, bool heard, string text, string reason, int duration, float db, float speech, float confidence, int elapsed, bool testing)
    {
        var item = new AudioHistoryItem(Interlocked.Increment(ref _nextId), DateTimeOffset.Now, source, heard, text, reason, duration, db, speech, confidence, elapsed, testing);
        lock (_lock)
        {
            _history.Add(item);
            if (_history.Count > HistorySize)
            {
                _history.RemoveAt(0);
            }
        }

        HistoryAdded?.Invoke(item);
    }

    private void Set(Source source, AudioSourceStatus status, Run? run = null)
    {
        lock (_lock)
        {
            // Novidade atrasada de uma escuta que já fechou não muda a tela.
            if (source.Status == status || (run is not null && !source.Is(run)))
            {
                return;
            }

            source.Status = status;
        }

        Changed?.Invoke();
    }

    private async Task ReadModelsAsync(string model, CancellationToken ct)
    {
        var downloading = Models.Status?.Models.Any(m => m.Downloading) == true;
        if (DateTime.UtcNow - _modelsAt < TimeSpan.FromSeconds(downloading || ModelProblem(model) is not null ? 1 : 15))
        {
            return;
        }

        LlmSpeechStatus? status = null;
        var problem = "";
        try
        {
            status = await _speech.GetStatusAsync(ct).ConfigureAwait(false);
            problem = status is null ? "Esta versão do motor-llm não transcreve fala. Atualize o motor-llm."
                : !status.Supported ? "Este processador não tem AVX2, que a transcrição de fala exige."
                : "";
        }
        catch (Exception e) when (e is LlmException or RpcException)
        {
            problem = "O motor-llm está fechado: é ele que transforma a fala em texto.";
        }

        _modelsAt = DateTime.UtcNow;
        bool changed;
        lock (_lock)
        {
            changed = _modelProblem != problem || !SameModels(_models, status);
            (_models, _modelProblem) = (status, problem);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private static bool SameModels(LlmSpeechStatus? a, LlmSpeechStatus? b) =>
        a is null ? b is null : b is not null && a.Supported == b.Supported && a.Models.SequenceEqual(b.Models);

    /// <summary>Por que ainda não dá para transcrever (nulo = dá).</summary>
    private string? ModelProblem(string model)
    {
        var (status, problem) = Models;
        if (problem.Length > 0 || status is null)
        {
            return problem.Length > 0 ? problem : "Consultando o motor-llm…";
        }

        return status.Find(model) switch
        {
            null => "O modelo de fala escolhido não existe mais no motor-llm.",
            { Downloaded: true } => null,
            { Downloading: true } => "Baixando o modelo de fala…",
            _ => "Falta baixar o modelo de fala.",
        };
    }

    private DateTime _aliveAt;
    private (string Session, bool Alive) _alive;

    private async Task<bool> SessionAliveAsync(string session, CancellationToken ct)
    {
        if (_alive.Session == session && DateTime.UtcNow - _aliveAt < TimeSpan.FromSeconds(1))
        {
            return _alive.Alive;
        }

        var alive = false;
        try
        {
            alive = Client() is { } client && (await client.ListSessionsAsync(ct).ConfigureAwait(false)).Any(s => s.Id == session);
        }
        catch (Exception e) when (e is ModBridgeException or RpcException)
        {
        }

        (_alive, _aliveAt) = ((session, alive), DateTime.UtcNow);
        return alive;
    }

    /// <summary>O cliente do bridge atual (troca se o endereço mudou).</summary>
    private ModBridgeClient? Client()
    {
        var address = _bridgeAddress();
        lock (_lock)
        {
            if (address == _clientAddress)
            {
                return _client;
            }

            var old = _client;
            _clientAddress = address;
            _client = address is not null && ControlAddress.TryParse(address, out var parsed)
                ? ModBridgeClient.Create(parsed, new ModBridgeClientOptions { AutoRefreshCapabilities = false })
                : null;
            _ = old?.DisposeAsync().AsTask();
            return _client;
        }
    }

    private Metadata Headers() => new() { { KeyMetadata, _key } };

    private static T? Safe<T>(Func<T?> f)
        where T : class
    {
        try
        {
            return f();
        }
        catch (Exception e) when (e is InvalidOperationException or NullReferenceException or ObjectDisposedException)
        {
            return null; // o projeto estava parando
        }
    }

    private static async Task IgnoreAsync(Func<Task> f)
    {
        try
        {
            await f().ConfigureAwait(false);
        }
        catch (Exception e) when (e is LlmException or RpcException or OperationCanceledException or InvalidOperationException or IOException)
        {
        }
    }

    /// <summary>Uma abertura do dispositivo.</summary>
    private sealed class Run(ListenConfig config, bool testing, string? consumer)
    {
        private readonly CancellationTokenSource _cts = new();

        public ListenConfig Config { get; set; } = config;

        public bool Testing { get; } = testing;

        /// <summary>A sessão que recebe o evento.</summary>
        public string? Consumer { get; } = consumer;

        public CancellationToken Token => _cts.Token;

        public Channel<ListenConfig> Changes { get; } = Channel.CreateUnbounded<ListenConfig>();

        public void Cancel() => _cts.Cancel();
    }

    private sealed class Source(AudioSource kind)
    {
        private readonly object _gate = new();
        private Run? _run;

        public AudioSource Kind { get; } = kind;

        public AudioSourceStatus Status { get; set; } = new(AudioState.Off, "", "", false);

        /// <summary>Trechos esperando a transcrição: atrasou demais, os novos são descartados.</summary>
        public Channel<Pending> Queue { get; } = Channel.CreateBounded<Pending>(3);

        public DateTime RetryAt { get; private set; }

        public bool Running => _run is not null;

        public bool Testing => _run?.Testing == true;

        public string? Consumer => _run?.Consumer;

        public bool Is(Run run) => ReferenceEquals(_run, run);

        public Run Open(ListenConfig config, bool testing, string? consumer)
        {
            lock (_gate)
            {
                return _run = new Run(config, testing, consumer);
            }
        }

        public void Configure(ListenConfig config)
        {
            lock (_gate)
            {
                if (_run is not null && !_run.Config.Equals(config))
                {
                    _run.Config = config;
                    _run.Changes.Writer.TryWrite(config);
                }
            }
        }

        /// <summary>Fecha a chamada: o bridge solta o dispositivo.</summary>
        public void Close()
        {
            lock (_gate)
            {
                _run?.Cancel();
                _run = null;
                RetryAt = default;
            }
        }

        /// <summary>A escuta terminou sozinha (falso = já tinha sido fechada ou trocada).</summary>
        public bool Ended(Run run)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(_run, run))
                {
                    return false;
                }

                _run = null;
                run.Cancel();
                RetryAt = DateTime.UtcNow.AddSeconds(2);
                return true;
            }
        }
    }
}

/// <summary>O microfone ouviu a caixa de som: a mesma frase que o jogo acabou de dizer.</summary>
internal static class AudioEcho
{
    public static bool Same(string voice, string game)
    {
        var (v, g) = (Words(voice), Words(game));
        return v.Count > 0 && v.Count(g.Contains) >= Math.Ceiling(v.Count * 0.7);
    }

    internal static List<string> Words(string text) =>
        text.ToLowerInvariant().Split([' ', ',', '.', '!', '?', ';', ':', '-', '"', '…'], StringSplitOptions.RemoveEmptyEntries).ToList();
}
