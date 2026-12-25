using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using ModBridge.Llm;
using ModBridge.Runtime.Listening;
using ModBridge.Runtime.Speaking;
using ModBridge.Scripting;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>A voz da companheira (CONTRACTS §24) com o motor-llm falso e uma saída de mentira: nenhum teste toca som.</summary>
public sealed class CompanionVoiceTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly FakeDevice _device = new();
    private CompanionVoiceSettings _settings = new() { Enabled = true };
    private FakeMotor _motor = null!;
    private MotorLlmClient _llm = null!;
    private CompanionVoice _voice = null!;

    public async ValueTask InitializeAsync()
    {
        _motor = await FakeMotor.StartAsync();
        _llm = MotorLlmClient.Create(_motor.Address);
        _voice = NewVoice();
    }

    public async ValueTask DisposeAsync()
    {
        await _voice.DisposeAsync();
        await _llm.DisposeAsync();
        await _motor.DisposeAsync();
    }

    private CompanionVoice NewVoice(TimeSpan? tooLate = null, TimeSpan? firstSound = null) =>
        new(() => _settings, new MotorTextToSpeech(() => _llm), _device, TimeSpan.FromMilliseconds(50))
        {
            TooLate = tooLate ?? TimeSpan.FromSeconds(6),
            FirstSound = firstSound ?? TimeSpan.FromSeconds(10),
        };

    private Task Until(Func<bool> done, string what) =>
        TestUtil.WaitUntilAsync(done, Wait, what, () => $"{_voice.Status}; ditas: {string.Join(" | ", _motor.Spoken.Select(s => s.Texto))}");

    private Task ReadyAsync() => Until(() => _voice.Available, "a voz ficar pronta");

    private Task SpeakingAsync(string text) => Until(() => _voice.Status.State == CompanionVoiceState.Speaking && _motor.Spoken.Last().Texto == text, $"falar \"{text}\"");

    private async Task RestartAsync(TimeSpan? tooLate = null, TimeSpan? firstSound = null)
    {
        await _voice.DisposeAsync();
        _voice = NewVoice(tooLate, firstSound);
        await ReadyAsync();
    }

    private static AudioLevel Mic(string state) => new(AudioSource.Microphone, -20, -10, state, 0.9f, false);

    // 7 leituras (~0,7 s): o que a interrupção suave exige para calar de vez (CompanionVoice.CutTicks).
    private void OwnerTalks(int readings = 7)
    {
        for (var i = 0; i < readings; i++)
        {
            _voice.Hear(Mic("speech"));
        }
    }

    [Fact]
    public async Task Off_IsTheDefault_AndNothingIsAsked()
    {
        Assert.False(new AudioSettings().Companion.Enabled);
        _settings = new CompanionVoiceSettings();
        _voice.Refresh(); // a tela abriu: mostra o que o motor tem, sem ligar
        await Until(() => _voice.Status.Voice == "Lucy", "ler o motor");
        Assert.Equal(CompanionVoiceState.Off, _voice.Status.State);
        Assert.False(_voice.Speak(new VoiceLine("oi")));
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Empty(_motor.Spoken);
        Assert.Empty(_device.Opened);

        _voice.Test("Oi, sou eu."); // só o botão da tela
        await Until(() => _device.Opened.Any(p => p.Finished), "tocar o teste");
    }

    [Fact]
    public async Task Speaks_WithEmotion_Volume_AndDevice()
    {
        _settings = _settings with { Volume = 30, DeviceId = "fone" };
        await ReadyAsync();
        Assert.True(_voice.Speak(new VoiceLine("Achei *ferro*! 😀", VoiceEmotion.Happy)));
        await Until(() => _device.Opened.Any(p => p.Finished), "tocar até o fim");
        var asked = Assert.Single(_motor.Spoken);
        Assert.Equal(("Achei ferro!", "alegre", 0.4f), (asked.Texto, asked.Emocao, asked.Intensidade));
        var played = Assert.Single(_device.Opened);
        Assert.Equal(("fone", 24_000, 14_400, 0.3f), (played.Device, played.Rate, played.Bytes, played.Gain().Left));
        Assert.Equal(("Lucy", "voz-local", false, true), (_voice.Status.Voice, _voice.Status.Model, _voice.Status.Online, _voice.Status.Emotions));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("kael", "v2")]
    [InlineData("v2", "v2")]
    [InlineData("masculino", "v2")] // o motor antigo ainda diz "homem"
    [InlineData("Homem adulto", "v2")]
    [InlineData("feminino", "v1")]
    public async Task Speaks_WithTheChosenVoice(string wanted, string id)
    {
        await ReadyAsync();
        _voice.Speak(new VoiceLine("Oi.") { Voice = wanted });
        await Until(() => _device.Opened.Any(p => p.Finished), "tocar");
        Assert.Equal(id, Assert.Single(_motor.Spoken).Voz);
        Assert.Equal("", _voice.Status.Reason);
    }

    [Theory]
    [InlineData("outros")]
    [InlineData("feminino idosa")]
    [InlineData("Fulana")]
    public async Task AVoiceThatDoesNotExist_SpeaksWithTheDefault_AndSaysSo(string wanted)
    {
        await ReadyAsync();
        _voice.Speak(new VoiceLine("Oi.") { Voice = wanted });
        await Until(() => _voice.Status.Reason.Contains($"\"{wanted}\"", StringComparison.Ordinal), "avisar");
        Assert.Equal("", Assert.Single(_motor.Spoken).Voz);
    }

    [Fact]
    public async Task Queue_IsShort_AndUrgentCutsIt()
    {
        _motor.VoiceLength = TimeSpan.FromSeconds(1);
        await ReadyAsync();
        _voice.Speak(new VoiceLine("um"));
        await SpeakingAsync("um");
        _voice.Speak(new VoiceLine("dois"));
        _voice.Speak(new VoiceLine("três"));
        _voice.Speak(new VoiceLine("quatro")); // só duas esperam: "dois" sai
        await SpeakingAsync("quatro");
        Assert.Equal(["um", "três", "quatro"], _motor.Spoken.Select(s => s.Texto));

        _voice.Speak(new VoiceLine("cinco"));
        _voice.Speak(new VoiceLine("Cuidado!", VoiceEmotion.Afraid, 0.7, Urgent: true));
        await SpeakingAsync("Cuidado!");
        Assert.True(_device.Opened.ElementAt(2).Cut);
        Assert.DoesNotContain(_motor.Spoken, s => s.Texto == "cinco");
    }

    [Fact]
    public async Task OldLines_AndSlowVoices_AreDropped()
    {
        await RestartAsync(tooLate: TimeSpan.FromMilliseconds(400));
        _motor.VoiceLength = TimeSpan.FromSeconds(1);
        _voice.Speak(new VoiceLine("primeira"));
        await SpeakingAsync("primeira");
        _voice.Speak(new VoiceLine("velha"));
        await Until(() => _voice.Status.State == CompanionVoiceState.Ready, "terminar");
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Single(_motor.Spoken);

        await RestartAsync(firstSound: TimeSpan.FromMilliseconds(300));
        _motor.VoiceDelay = TimeSpan.FromSeconds(30);
        _voice.Speak(new VoiceLine("lenta"));
        await Until(() => _voice.Status.Reason.Contains("demorou demais"), "desistir");
        await Until(() => _motor.VoiceCancels > 0, "cancelar no motor");
    }

    [Fact]
    public async Task Mute_Stop_AndTurningOff_SilenceAtOnce()
    {
        _motor.VoiceLength = TimeSpan.FromSeconds(20);
        await ReadyAsync();
        foreach (var silence in new Action[]
        {
            () => _voice.Stop(),
            () => { _settings = _settings with { Muted = true }; _voice.Refresh(); },
            () => { _settings = _settings with { Enabled = false }; _voice.Refresh(); },
        })
        {
            _settings = _settings with { Enabled = true, Muted = false };
            _voice.Refresh();
            await ReadyAsync();
            var count = _device.Opened.Count;
            _voice.Speak(new VoiceLine($"fala da vez {(char)(97 + count)}"));
            await SpeakingAsync($"fala da vez {(char)(97 + count)}");
            silence();
            await Until(() => _device.Opened.Last().Cut && _voice.Status.State != CompanionVoiceState.Speaking, "calar");
        }

        Assert.False(_voice.Speak(new VoiceLine("oi")));
    }

    [Fact]
    public async Task TheOwnersVoice_CutsHer_ExceptWhenItIsHerOwnOnLoudspeakers()
    {
        _motor.VoiceLength = TimeSpan.FromSeconds(20);
        await ReadyAsync();
        _voice.Speak(new VoiceLine("vamos por ali depois da ponte"));
        await SpeakingAsync("vamos por ali depois da ponte");
        OwnerTalks(2); // um estalo
        _voice.Hear(Mic("idle"));
        Assert.Equal(CompanionVoiceState.Speaking, _voice.Status.State);
        OwnerTalks();
        await Until(() => _device.Opened.Last().Cut, "o corte");

        // Enquanto o dono fala, uma fala comum espera; uma urgente, não.
        OwnerTalks();
        _voice.Speak(new VoiceLine("comum"));
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(_motor.Spoken, s => s.Texto == "comum");
        _voice.Speak(new VoiceLine("Cuidado com o urso ali", Urgent: true));
        await SpeakingAsync("Cuidado com o urso ali");

        // Caixa de som: o microfone ouviu a própria companheira. O medidor deixa de cortar; a transcrição do dono corta.
        var now = DateTime.UtcNow;
        Assert.True(_voice.IsEcho(AudioSource.Microphone, "cuidado com o urso ali", now.AddSeconds(-0.5), now));
        OwnerTalks();
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(CompanionVoiceState.Speaking, _voice.Status.State);
        _voice.OwnerSpoke("espera um pouco", DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
        await Until(() => _device.Opened.Last().Cut, "o corte pela transcrição");
    }

    [Fact]
    public async Task Echo_IsHerTextInHerTime()
    {
        _motor.VoiceLength = TimeSpan.FromSeconds(1);
        await ReadyAsync();
        var before = DateTime.UtcNow;
        _voice.Speak(new VoiceLine("vem comigo até a ponte"));
        await SpeakingAsync("vem comigo até a ponte");
        await Until(() => _voice.Status.State == CompanionVoiceState.Ready, "terminar");
        var after = DateTime.UtcNow;
        Assert.True(_voice.IsEcho(AudioSource.Microphone, "Vem comigo até a ponte.", before, after));
        Assert.False(_voice.IsEcho(AudioSource.Microphone, "abre o baú", before, after));                                    // outra coisa, por cima dela
        Assert.False(_voice.IsEcho(AudioSource.Microphone, "vem comigo até a ponte", after.AddSeconds(2), after.AddSeconds(3))); // o dono repetiu depois
        Assert.False(_voice.IsEcho(AudioSource.Microphone, "vem", after.AddMilliseconds(200), after.AddSeconds(2)));           // ordem curta que só encosta nela
    }

    [Fact]
    public async Task ThroughTheGame_TheOwnerHearsItThere_AndTheRestStillWorks()
    {
        _motor.VoiceLength = TimeSpan.FromSeconds(1);
        await ReadyAsync();
        var her = new FakeSource();
        var before = DateTime.UtcNow;
        _voice.Speak(new VoiceLine("vem comigo até a ponte") { Source = her });
        await Until(() => her.Chunks.Any(c => c.End), "mandar tudo ao jogo");
        await Until(() => _voice.Status.State == CompanionVoiceState.Ready, "terminar");
        Assert.InRange(DateTime.UtcNow - before, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)); // "falando" enquanto o jogo toca
        Assert.Empty(_device.Opened);
        Assert.True(_voice.IsEcho(AudioSource.Game, "Vem comigo até a ponte.", before, DateTime.UtcNow)); // o som do jogo traz a voz dela

        // O dono fala: o jogo cala na hora.
        _motor.VoiceLength = TimeSpan.FromSeconds(20);
        _voice.Speak(new VoiceLine("uma fala bem comprida") { Source = her });
        await SpeakingAsync("uma fala bem comprida");
        await Until(() => her.Chunks.Count(c => !c.Cancel) > 7, "começar");
        OwnerTalks();
        await Until(() => her.Chunks.Last().Cancel, "o corte no jogo");
        Assert.Empty(_device.Opened);

        // O botão da tela toca sempre aqui.
        _motor.VoiceLength = TimeSpan.FromMilliseconds(200);
        _voice.Test("teste");
        await Until(() => _device.Opened.Any(p => p.Finished), "tocar o teste");
    }

    [Fact]
    public async Task WithoutVoice_SaysWhy_AndNeverThrows()
    {
        _motor.VoiceSupported = false; // motor-llm de protocolo 5
        await RestartUnavailableAsync("Atualize o motor-llm");
        Assert.Empty(await _llm.GetDefaultsAsync(TestContext.Current.CancellationToken));

        _motor.VoiceSupported = true;
        _motor.VoiceReady = false;
        await RestartUnavailableAsync("Nenhuma voz criada");

        _motor.VoiceReady = true;
        _motor.VoiceModel = "elevenlabs:v3";
        _motor.VoiceNeedsConsent = true;
        await Until(() => _voice.Available && _voice.Status.Online, "a voz online");
        _voice.Speak(new VoiceLine("oi"));
        await Until(() => _voice.Status.Reason.Contains("Aceite"), "o motivo do aceite");
        _device.Fail = true;
        _motor.VoiceNeedsConsent = false;
        _voice.Speak(new VoiceLine("oi de novo"));
        await Until(() => _voice.Status.Reason == "sem saída", "o motivo da saída");

        await _motor.DisposeAsync();
        await Until(() => _voice.Status is { State: CompanionVoiceState.Unavailable, Reason: var r } && r.Contains("motor-llm"), "o motor fechado");
        Assert.False(_voice.Speak(new VoiceLine("oi")));
    }

    private async Task RestartUnavailableAsync(string reason)
    {
        await _voice.DisposeAsync();
        _voice = NewVoice();
        await Until(() => _voice.Status is { State: CompanionVoiceState.Unavailable, Reason: var r } && r.Contains(reason), reason);
        Assert.False(_voice.Speak(new VoiceLine("oi")));
    }

    [Theory]
    [InlineData("...", "")]
    [InlineData("Vou construir uma picareta de pedra (já tinha pedra no inventário).", "Vou construir uma picareta de pedra.")]
    [InlineData("Achei (a 5 m (perto)), vem! [pensando]", "Achei, vem!")]
    [InlineData("(só um pensamento)", "")]
    [InlineData("Que pena :( vamos embora", "Que pena:( vamos embora")]
    [InlineData("  Oi,\n tudo   bem? 😀", "Oi, tudo bem?")]
    public void Clean_KeepsWhatIsRead(string text, string expected) => Assert.Equal(expected, CompanionVoice.Clean(text));

    [Theory]
    [InlineData("Achei 3 de ferro a 12 m daqui.", "Achei três de ferro a doze metros daqui.")]
    [InlineData("Fiz 2 tochas e 1 mapa.", "Fiz duas tochas e um mapa.")]
    [InlineData("pedregulho x20, faz 2 dias", "pedregulho vinte, faz dois dias")]
    [InlineData("Já juntei 1.121 itens, 200 pedras.", "Já juntei mil cento e vinte e um itens, duzentas pedras.")]
    [InlineData("Vida em 4,5 (50%).", "Vida em quatro vírgula cinco (cinquenta por cento).")]
    [InlineData("São 18:30, te vejo em 1 h", "São dezoito e trinta, te vejo em uma hora")]
    [InlineData("A IA viu um NPC com TNT.", "A i á viu um ene pê cê com tê ene tê.")]
    [InlineData("NÃO vai, é a LAN do R2D2", "NÃO vai, é a LAN do R2D2")]
    public void Numbers_AndAcronyms_AreSpelledOut(string text, string spoken) => Assert.Equal(spoken, SpokenText.Portuguese(text));

    [Fact]
    public async Task OnlyAPortugueseVoice_GetsThemSpelledOut()
    {
        await ReadyAsync();
        _voice.Speak(new VoiceLine("Faltam 3."));
        await Until(() => _motor.Spoken.Count == 1, "falar");
        Assert.Equal("Faltam três.", _motor.Spoken.Last().Texto);

        _motor.VoiceLanguage = "en-US";
        await RestartAsync();
        _voice.Speak(new VoiceLine("Only 3 left."));
        await Until(() => _motor.Spoken.Count == 2, "falar em inglês");
        Assert.Equal("Only 3 left.", _motor.Spoken.Last().Texto);
    }

    [Theory]
    [InlineData(true, "", "me traz madeira", 0.91f, "entendi: \"me traz madeira\" (certeza 91%)")]
    [InlineData(false, "confianca_baixa", "me trás mar", 0.32f, "não entendi com certeza: \"me trás mar\" (certeza 32%)")]
    [InlineData(false, "own_voice", "Achei!", 0f, "ignorei, era a companheira falando: \"Achei!\"")]
    [InlineData(false, "vazia", "", 0f, "não entendi com certeza")]
    [InlineData(false, "noise", "", 0f, null)]
    public void WhatTheMicrophoneHeard_GoesToTheConsole(bool heard, string reason, string text, float confidence, string? line) =>
        Assert.Equal(line, new AudioHistoryItem(1, DateTimeOffset.Now, AudioSource.Microphone, heard, text, reason, 900, -20, 0.9f, confidence, 300, false).ConsoleLine);

    [Fact]
    public void Clean_CutsAtTheEndOfASentence()
    {
        var text = string.Join(' ', Enumerable.Repeat("Uma frase de tamanho comum aqui.", 40));
        var cut = CompanionVoice.Clean(text);
        Assert.InRange(cut.Length, 500, CompanionVoice.MaxText);
        Assert.EndsWith("aqui.", cut);
    }

    [Fact]
    public void Stereo_GlidesFromOneVolumeToTheNext()
    {
        var mono = new byte[200];
        MemoryMarshal.Cast<byte, short>(mono.AsSpan()).Fill(10_000);
        var bytes = new byte[400];
        VoicePcm.ToStereo(mono, bytes, new VoiceGain(1, 0), new VoiceGain(0.5f, 1));
        var stereo = MemoryMarshal.Cast<byte, short>(bytes).ToArray();
        Assert.Equal((5_000, 10_000), (stereo[^2], stereo[^1]));
        for (var i = 2; i < stereo.Length; i++)
        {
            Assert.InRange(Math.Abs(stereo[i] - stereo[i - 2]), 0, 101); // nenhum degrau
        }
    }

    /// <summary>Só pergunta ao Windows o que está conectado: não abre nem toca nada.</summary>
    [Fact]
    public void WindowsOutputs_AreListedWithStableIds()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "só no Windows");
        var list = new WindowsVoiceDevice().List();
        Assert.SkipWhen(list.Count == 0, "sem saída de som");
        Assert.All(list, d => Assert.True(d.Name.Length > 0 && d.Id.Contains("}.{", StringComparison.Ordinal), $"{d.Name}: {d.Id}"));
        Assert.Equal(list.Count, list.Select(d => d.Id).Distinct().Count());
    }

    /// <summary>"Toca" no tempo real do áudio, sem som.</summary>
    internal sealed class FakeDevice : IVoiceDevice
    {
        public ConcurrentQueue<FakePlayback> Opened { get; } = new();

        public bool Fail { get; set; }

        public IReadOnlyList<VoiceDeviceInfo> List() => [new("fone", "Fone de teste")];

        public IVoicePlayback Open(string deviceId, int sampleRate, Func<VoiceGain> gain)
        {
            if (Fail)
            {
                throw new VoiceDeviceException("sem saída");
            }

            var playback = new FakePlayback(deviceId, sampleRate, gain);
            Opened.Enqueue(playback);
            return playback;
        }
    }

    internal sealed class FakePlayback(string device, int rate, Func<VoiceGain> gain) : IVoicePlayback
    {
        public string Device => device;

        public int Rate => rate;

        public Func<VoiceGain> Gain => gain;

        public int Bytes { get; private set; }

        public bool Finished { get; private set; }

        public bool Cut { get; private set; }

        public void Write(ReadOnlySpan<byte> pcm) => Bytes += pcm.Length;

        public async Task FinishAsync(CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(Bytes / 2.0 / rate), ct);
            Finished = true;
        }

        public void Dispose() => Cut = !Finished;
    }
}
