using Grpc.Core;
using ModBridge.Llm;
using ModBridge.Protocol.V1;
using ModBridge.Runtime.Listening;
using ModBridge.Sdk;
using ModBridge.Testing;
using MotorLlm.Protocolo.V1;
using Xunit;
using ListeningClient = ModBridge.Protocol.V1.Listening.ListeningClient;

namespace ModBridge.Runtime.Tests;

/// <summary>
/// A escuta (CONTRACTS §23) com o bridge de verdade e um WAV no lugar do microfone e do jogo: nenhum teste abre um
/// dispositivo de áudio. O motor-llm é o falso.
/// </summary>
[Collection(SerialCollection.Name)]
public sealed class AudioListeningTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly string _home = TestUtil.NewTempDirectory("audio");
    private readonly string _key = AudioListening.NewKey();
    private BridgeSupervisor? _bridge;
    private FakeMotor? _motor;
    private MotorLlmClient? _llm;
    private AudioConsumer? _consumer;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string SettingsPath => Path.Combine(_home, "audio.json");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_bridge is not null)
        {
            await _bridge.DisposeAsync();
        }

        if (_llm is not null)
        {
            await _llm.DisposeAsync();
        }

        if (_motor is not null)
        {
            await _motor.DisposeAsync();
        }

        TestUtil.TryDelete(_home);
    }

    // Selo de mentira: "soma 1" em cada byte.
    private AudioSettingsStore NewStore() =>
        new(SettingsPath, d => d.Select(b => (byte)(b + 1)).ToArray(), s => s.Select(b => (byte)(b - 1)).ToArray());

    private static string SpeechWav()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "bridge", "crates", "mb-media", "assets", "teste-fala", "fala-pt.wav");
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException("fala-pt.wav");
    }

    private async Task<string> StartBridgeAsync(string? key)
    {
        var exe = BridgeLocator.FindBridgeExe();
        if (exe is null)
        {
            Assert.Skip("binário do bridge não encontrado: compile bridge/ (cargo build) ou defina MODBRIDGE_BRIDGE_EXE.");
        }

        var pipe = $"modbridge-test-{Guid.NewGuid():N}";
        var options = new BridgeSupervisorOptions
        {
            ExecutablePath = exe,
            Arguments =
            [
                "--no-prompt", "--mock", "--no-vrchat", "--control-pipe", pipe,
                "--control-tcp", $"127.0.0.1:{TestUtil.FreeTcpPort()}", "--gamelink", $"127.0.0.1:{TestUtil.FreeTcpPort()}",
            ],
            ReadyTimeout = TimeSpan.FromSeconds(30),
        };
        options.EnvironmentVariables["MODBRIDGE_HOME"] = _home;
        options.EnvironmentVariables["MODBRIDGE_CONTROL"] = null;
        options.EnvironmentVariables[AudioListening.KeyVariable] = key;
        options.EnvironmentVariables["MODBRIDGE_AUDIO_FAKE_MIC"] = SpeechWav();
        options.EnvironmentVariables["MODBRIDGE_AUDIO_FAKE_GAME"] = SpeechWav();
        _bridge = new BridgeSupervisor(options);
        await _bridge.StartAsync(Ct);
        Assert.Equal(BridgeState.Running, _bridge.State);
        return $"pipe://{pipe}";
    }

    private async Task<AudioListening> StartAsync(AudioSettingsStore store, string address)
    {
        _motor = await FakeMotor.StartAsync();
        _llm = MotorLlmClient.Create(_motor.Address);
        return new AudioListening(store, _key, () => address, () => _consumer, new MotorSpeechToText(() => _llm), TimeSpan.FromMilliseconds(50));
    }

    private static AudioSettings On(AudioSource source, AudioSettings? from = null)
    {
        var s = from ?? new AudioSettings();
        return s.With(source, s[source] with { Enabled = true });
    }

    [Fact]
    public void Settings_StartOff_RememberTheChoice_AndTurnOffWhenEditedOutside()
    {
        var fresh = NewStore().Current;
        Assert.False(fresh.Microphone.Enabled || fresh.Game.Enabled);

        // A escolha feita na tela volta na próxima vez.
        NewStore().Save(On(AudioSource.Game));
        Assert.True(NewStore().Current.Game.Enabled);
        Assert.False(NewStore().Current.Microphone.Enabled);

        // Um script (ou uma IA com acesso aos arquivos) liga o microfone no arquivo: volta tudo desligado.
        var text = File.ReadAllText(SettingsPath);
        var at = text.IndexOf("\"enabled\": false", StringComparison.Ordinal);
        Assert.True(at > 0);
        File.WriteAllText(SettingsPath, text[..at] + "\"enabled\": true" + text[(at + 16)..]);
        var edited = NewStore().Current;
        Assert.False(edited.Microphone.Enabled || edited.Game.Enabled);

        File.WriteAllText(SettingsPath, """{"settings":{"microphone":{"enabled":true}}}""");
        Assert.False(NewStore().Current.Microphone.Enabled);
        File.WriteAllText(SettingsPath, "nada");
        Assert.False(NewStore().Current.Microphone.Enabled);
    }

    [Fact]
    public void CompanionVoice_IsSealedToo_AndA050FileKeepsItsSeal()
    {
        var store = NewStore();
        store.Save(new AudioSettings { Companion = new CompanionVoiceSettings { Enabled = true, Volume = 40 } });
        Assert.Equal((true, 40), (NewStore().Current.Companion.Enabled, NewStore().Current.Companion.Volume));

        // Um arquivo de antes da voz direcional não tem os ajustes novos: continua valendo, com o padrão deles.
        var older = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        Assert.True(older["settings"]!["companion"]!.AsObject().Remove("othersHear") && older["settings"]!["companion"]!.AsObject().Remove("directional")
            && older["settings"]!["companion"]!.AsObject().Remove("minimumVolume"));
        File.WriteAllText(SettingsPath, older.ToJsonString());
        Assert.Equal((true, true, true, 35), (NewStore().Current.Companion.Enabled, NewStore().Current.Companion.OthersHear,
            NewStore().Current.Companion.Directional, NewStore().Current.Companion.MinimumVolume));

        // Quem escolheu que os outros não ouvem não tem isso trocado por fora.
        store.Save(new AudioSettings { Companion = new CompanionVoiceSettings { Enabled = true, OthersHear = false } });
        Assert.True(NewStore().Current.Companion is { Enabled: true, OthersHear: false });
        File.WriteAllText(SettingsPath, File.ReadAllText(SettingsPath).Replace("\"othersHear\": false", "\"othersHear\": true", StringComparison.Ordinal));
        Assert.False(NewStore().Current.Companion.Enabled);
        store.Save(new AudioSettings { Companion = new CompanionVoiceSettings { Enabled = true, Volume = 40 } });

        // Editado por fora: a voz também desliga.
        File.WriteAllText(SettingsPath, File.ReadAllText(SettingsPath).Replace("\"volume\": 40", "\"volume\": 100", StringComparison.Ordinal));
        Assert.False(NewStore().Current.Companion.Enabled);

        // Um arquivo da 0.5.0 (sem a parte da voz) continua valendo: o microfone que a pessoa ligou não desliga na atualização.
        store.Save(On(AudioSource.Microphone));
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        Assert.True(node["settings"]!.AsObject().Remove("companion"));
        File.WriteAllText(SettingsPath, node.ToJsonString());
        Assert.True(NewStore().Current.Microphone.Enabled);
        Assert.False(NewStore().Current.Companion.Enabled);
    }

    private sealed class HerVoice : IOwnVoice
    {
        public bool Speaking { get; set; } = true;

        public int OwnerTurns { get; private set; }

        public bool IsEcho(AudioSource source, string text, DateTime from, DateTime to) => Speaking && to > from;

        public bool OwnerSpoke(string text, DateTime from, DateTime to) => ++OwnerTurns > 0;
    }

    [Fact]
    public async Task HerOwnVoice_NeverReachesTheProject()
    {
        var address = await StartBridgeAsync(_key);
        await using var audio = await StartAsync(NewStore(), address);
        var voice = new HerVoice();
        audio.OwnVoice = voice;
        _consumer = new AudioConsumer("mock-1", Voice: true, GameSpeech: true);
        audio.Update(On(AudioSource.Game, On(AudioSource.Microphone)));
        await TestUtil.WaitUntilAsync(
            () => audio.History.Where(h => h.Reason == "own_voice").Select(h => h.Source).Distinct().Count() == 2,
            Wait, "a voz dela descartada nas duas fontes", () => string.Join('\n', audio.History));
        // Num computador lento, o detector pode separar pedaços de ruído antes da fala: também não chegam ao projeto.
        Assert.All(audio.History, h => Assert.True(!h.Heard && h.Reason is ("own_voice" or "noise" or "too_short"), h.ToString()));
        Assert.Equal(0, voice.OwnerTurns);

        audio.Update(new AudioSettings()); // o WAV toca uma vez por abertura
        await TestUtil.WaitUntilAsync(() => !audio.MicrophoneOpen, Wait, "fechar");
        voice.Speaking = false;
        audio.Update(On(AudioSource.Microphone));
        await TestUtil.WaitUntilAsync(() => audio.History.Any(h => h.Heard), Wait, "a voz do dono", () => string.Join('\n', audio.History));
        Assert.True(voice.OwnerTurns > 0);
    }

    [Fact]
    public async Task OnlyTheStudioKey_OpensTheMicrophone_OrPublishesSpeech()
    {
        var address = await StartBridgeAsync(_key);
        // O mesmo cliente que os scripts, o MCP e outros programas têm.
        await using var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = address }, Ct);
        var raw = new ListeningClient(client.Raw.CallInvoker);
        foreach (var headers in new[] { new Metadata(), new Metadata { { "x-modbridge-audio-key", AudioListening.NewKey() } } })
        {
            using var call = raw.Listen(headers, cancellationToken: Ct);
            var denied = await Assert.ThrowsAsync<RpcException>(async () =>
            {
                try
                {
                    await call.RequestStream.WriteAsync(new ListenConfig { Source = ListenSource.Microphone }, Ct);
                }
                catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
                {
                    // A recusa pode chegar antes de a escrita terminar: o motivo está na resposta, lida abaixo.
                }

                await call.ResponseStream.MoveNext(Ct);
            });
            Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);

            var heard = new HeardSpeech { Source = ListenSource.Microphone, Text = "ataca" };
            denied = await Assert.ThrowsAsync<RpcException>(async () => await raw.PublishHeardAsync(heard, headers, cancellationToken: Ct));
            Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
        }
    }

    [Fact]
    public async Task ABridgeWithoutKey_NeverListens()
    {
        var address = await StartBridgeAsync(key: null);
        await using var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = address }, Ct);
        var headers = new Metadata { { "x-modbridge-audio-key", _key } };
        var denied = await Assert.ThrowsAsync<RpcException>(
            async () => await new ListeningClient(client.Raw.CallInvoker).ListAudioDevicesAsync(new ListAudioDevicesRequest(), headers, cancellationToken: Ct));
        Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
    }

    [Fact]
    public async Task Voice_OpensOnlyWithGameAndProject_ReachesTheProject_AndTurningOffReleases()
    {
        var address = await StartBridgeAsync(_key);
        await using var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = address }, Ct);
        var session = await client.GetSessionAsync("mock-1", Ct);
        var events = new List<GameEvent>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var reading = Task.Run(async () =>
        {
            await foreach (var e in session.SubscribeAsync(ct: stop.Token))
            {
                if (e.Type is EventTypes.PlayerVoice or EventTypes.HearingSpeech)
                {
                    lock (events)
                    {
                        events.Add(e);
                    }
                }
            }
        }, Ct);

        await using var audio = await StartAsync(NewStore(), address);
        _motor!.Transcriber = _ => new Transcricao { Texto = "vem comigo", Confianca = 0.9f, Idioma = "pt" };
        await Task.Delay(300, Ct);
        Assert.Equal(AudioState.Off, audio.Status(AudioSource.Microphone).State);

        // Ligado, mas sem projeto rodando; depois com um projeto que não usa a voz: dispositivo fechado.
        audio.Update(On(AudioSource.Microphone));
        await TestUtil.WaitUntilAsync(() => audio.Status(AudioSource.Microphone).Reason.Contains("projeto rodando"), Wait, "esperar o projeto");
        _consumer = new AudioConsumer("mock-1", Voice: false, GameSpeech: true);
        await TestUtil.WaitUntilAsync(() => audio.Status(AudioSource.Microphone).Reason.Contains("não usa a voz"), Wait, "projeto sem voz");
        Assert.False(audio.MicrophoneOpen);
        Assert.Empty(_motor.Transcriptions);

        _consumer = new AudioConsumer("mock-1", Voice: true, GameSpeech: true);
        await TestUtil.WaitUntilAsync(() => audio.MicrophoneOpen, Wait, "abrir o microfone");
        Assert.Contains("Áudio de teste", audio.Status(AudioSource.Microphone).Device);
        await TestUtil.WaitUntilAsync(() => { lock (events) { return events.Count > 0; } }, Wait, "evento", () => string.Join('\n', audio.History));
        GameEvent heard;
        lock (events)
        {
            heard = events[0];
        }

        Assert.Equal(EventTypes.PlayerVoice, heard.Type);
        Assert.Equal("vem comigo", heard.GetString("text"));
        Assert.Equal((await session.Player.GetLocalAsync(Ct)).Id, heard.SourceId);
        Assert.True(_motor.Transcriptions.TryPeek(out var sent));
        Assert.Equal((16_000u, 1u), (sent.Audio.Pcm.Taxa, sent.Audio.Pcm.Canais));
        Assert.True(sent.Audio.Pcm.Dados.Length > 32_000);
        Assert.Contains(audio.History, h => h is { Heard: true, Text: "vem comigo" });

        Assert.False(heard.GetBool("push_to_talk")); // captado sozinho

        // Com a tecla de falar, o projeto fica sabendo: a fala é com o companheiro.
        var pressed = new HeardSpeech { Source = ListenSource.Microphone, Session = "mock-1", Text = "me traz madeira", PushToTalk = true };
        await new ListeningClient(client.Raw.CallInvoker).PublishHeardAsync(pressed, new Metadata { { "x-modbridge-audio-key", _key } }, cancellationToken: Ct);
        await TestUtil.WaitUntilAsync(() => { lock (events) { return events.Any(e => e.GetString("text") == "me traz madeira" && e.GetBool("push_to_talk") == true); } }, Wait, "a tecla no evento");

        // Mudo e desligar fecham; tudo desligado tira o modelo da memória.
        audio.Update(On(AudioSource.Microphone) with { Microphone = audio.Settings.Microphone with { Muted = true } });
        await TestUtil.WaitUntilAsync(() => audio.Status(AudioSource.Microphone).State == AudioState.Muted, Wait, "mudo");
        audio.Update(new AudioSettings());
        await TestUtil.WaitUntilAsync(() => audio.Status(AudioSource.Microphone).State == AudioState.Off && _motor.SpeechUnloads > 0, Wait, "desligar");

        // O dispositivo foi solto: outra escuta consegue abrir (o bridge solta logo depois de a chamada cair).
        for (var until = DateTime.UtcNow + Wait; ;)
        {
            using var again = new ListeningClient(client.Raw.CallInvoker).Listen(new Metadata { { "x-modbridge-audio-key", _key } }, cancellationToken: Ct);
            try
            {
                await again.RequestStream.WriteAsync(new ListenConfig { Source = ListenSource.Microphone }, Ct);
                Assert.True(await again.ResponseStream.MoveNext(Ct));
                break;
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Unavailable && DateTime.UtcNow < until)
            {
                await Task.Delay(100, Ct);
            }
        }

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => reading);
    }

    [Fact]
    public async Task GameSound_IsHearingSpeech_AndItsEchoInTheMicrophoneIsNotVoice()
    {
        var address = await StartBridgeAsync(_key);
        await using var audio = await StartAsync(NewStore(), address);
        _consumer = new AudioConsumer("mock-1", Voice: true, GameSpeech: true);
        _motor!.Transcriber = _ => new Transcricao { Texto = "parem esse criminoso", Confianca = 0.9f, Idioma = "pt" };
        // As duas fontes tocam o mesmo WAV: o microfone "ouve a caixa de som".
        audio.Update(On(AudioSource.Game, On(AudioSource.Microphone)));
        await TestUtil.WaitUntilAsync(() => audio.History.Count >= 2, Wait, "as duas fontes", () => string.Join('\n', audio.History));
        Assert.Contains(audio.History, h => h is { Source: AudioSource.Game, Heard: true });
        Assert.DoesNotContain(audio.History, h => h is { Source: AudioSource.Microphone, Heard: true });
        Assert.Contains(audio.History, h => h is { Source: AudioSource.Microphone, Reason: "echo" });
    }

    [Fact]
    public async Task WithoutTheSpeechModel_NothingOpens_AndTheTestNeverReachesTheProject()
    {
        var address = await StartBridgeAsync(_key);
        await using var audio = await StartAsync(NewStore(), address);
        _motor!.SpeechDownloaded = false;
        _consumer = new AudioConsumer("mock-1", Voice: true, GameSpeech: true);
        audio.Update(On(AudioSource.Microphone));
        await TestUtil.WaitUntilAsync(() => audio.Status(AudioSource.Microphone).Reason.Contains("Falta baixar"), Wait, "falta o modelo");
        Assert.Equal(190_085_487, audio.Models.Status!.Find("")!.Bytes);

        // Teste da tela com a função desligada e sem projeto: ouve, mostra e não publica.
        audio.Update(new AudioSettings());
        _consumer = null;
        _motor.SpeechDownloaded = true;
        audio.Test(AudioSource.Microphone);
        await TestUtil.WaitUntilAsync(() => audio.History.Any(h => h is { Heard: true, Testing: true }), Wait, "teste", () => string.Join('\n', audio.History));
        audio.Test(null);
        await TestUtil.WaitUntilAsync(() => audio.Status(AudioSource.Microphone).State == AudioState.Off, Wait, "fim do teste");
    }

    /// <summary>
    /// Bridge, Studio e motor-llm de verdade: a frase humana do WAV vira texto. <c>MODBRIDGE_TEST_MOTOR</c> =
    /// <c>pipe://…</c> de um motor com o modelo de fala baixado (<c>MODBRIDGE_TEST_SPEECH_MODEL</c>; vazio = o recomendado).
    /// </summary>
    [Fact]
    public async Task RealMotor_TranscribesHumanSpeech()
    {
        if (Environment.GetEnvironmentVariable("MODBRIDGE_TEST_MOTOR") is not { Length: > 0 } motor || !LlmAddress.TryParse(motor, out var parsed))
        {
            Assert.Skip("defina MODBRIDGE_TEST_MOTOR com o endereço de um motor-llm de teste.");
            return;
        }

        var address = await StartBridgeAsync(_key);
        _llm = MotorLlmClient.Create(parsed);
        await using var audio = new AudioListening(NewStore(), _key, () => address, () => _consumer, new MotorSpeechToText(() => _llm));
        _consumer = new AudioConsumer("mock-1", Voice: true, GameSpeech: false);
        audio.Update(On(AudioSource.Microphone) with { Model = Environment.GetEnvironmentVariable("MODBRIDGE_TEST_SPEECH_MODEL") ?? "" });
        await TestUtil.WaitUntilAsync(() => audio.History.Any(h => h.Heard), TimeSpan.FromSeconds(60), "transcrição", () => string.Join('\n', audio.History));
        var line = audio.History.First(h => h.Heard);
        TestContext.Current.SendDiagnosticMessage($"\"{line.Text}\" ({line.DurationMs} ms de fala em {line.ElapsedMs} ms, certeza {line.Confidence:0.00})");
        Assert.Contains("análise do gráfico", line.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Parem esse criminoso!", "parem esse criminoso", true)]
    [InlineData("vem comigo", "parem esse criminoso", false)]
    [InlineData("vem", "você vem de longe, viajante", true)]
    public void Echo_ComparesWords(string voice, string game, bool same) => Assert.Equal(same, AudioEcho.Same(voice, game));
}
