using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ModBridge.Ai;
using ModBridge.Scripting;
using ModBridge.Testing;
using ModBridge.Voxels;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Como o parceiro diz cada fala em voz alta (Compartilhado/PartnerMood.cs), sem som: quem "toca" é uma lista.</summary>
public sealed class PartnerMoodTests
{
    private static readonly Lazy<Assembly> Native = new(() => PartnerMultiGameUnitTests.CompileNative("parceiro-ia"));

    [Theory]
    [InlineData("[alegre] Achei!", "Achei!", "Happy", 0.4)]
    [InlineData("[Medo forte] Corre!", "Corre!", "Afraid", 0.7)]
    [InlineData("\"(sussurro) Quieto.\"", "Quieto.\"", "Whisper", 0.4)]
    [InlineData("*triste*: Que pena.", "Que pena.", "Sad", 0.4)]
    [InlineData("[raiva]", "", "Angry", 0.4)]
    [InlineData("Achei!", "Achei!", null, 0)]
    [InlineData("[baú] Está trancado.", "[baú] Está trancado.", null, 0)]
    [InlineData("Estou alegre [medo]", "Estou alegre [medo]", null, 0)]
    public void Read_TakesOnlyAKnownMarkOffTheStart(string said, string text, string? emotion, double intensity)
    {
        var result = (ITuple)Call("Read", said)!;
        Assert.Equal(text, result[0]);
        Assert.Equal(emotion, result[1] is { } mood ? Get(mood, "Emotion")!.ToString() : null);
        if (result[1] is { } m)
        {
            Assert.Equal(intensity, (double)Get(m, "Intensity")!);
        }
    }

    [Theory]
    [InlineData("Cheguei! Eu sou Nova. Escreva !ajuda no chat para ver o que eu sei fazer.", "Cheguei! Eu sou Nova.")]
    [InlineData("Minha mochila encheu! Me peça com !me-da para eu esvaziar.", "Minha mochila encheu!")]
    [InlineData("Deixa comigo!", "Deixa comigo!")]
    [InlineData("Diga !parar", "")]
    public void Spoken_LeavesTheCommandsOnlyInTheText(string text, string spoken) => Assert.Equal(spoken, Call("Spoken", text));

    [Theory]
    // interjeição solta
    [InlineData("Ah! Tem uma caverna ali.", "Tem uma caverna ali.")]
    [InlineData("Ah, oh! tá bom.", "Tá bom.")]
    [InlineData("Haha, essa foi boa.", "Essa foi boa.")]
    [InlineData("Uau!", "")]
    [InlineData("Ah tá, entendi.", "Ah tá, entendi.")]
    [InlineData("Humano é que nem lobo.", "Humano é que nem lobo.")]
    // vocativo
    [InlineData("Bora minerar, amigo!", "Bora minerar!")]
    [InlineData("Meu amigo, peraí.", "Peraí.")]
    [InlineData("Oi parceira! Tudo certo?", "Oi! Tudo certo?")]
    [InlineData("Tá bom, Pedro. Vou contigo.", "Tá bom. Vou contigo.")]
    [InlineData("Pedro, olha ali.", "Olha ali.")]
    [InlineData("Ele é meu amigo.", "Ele é meu amigo.")]
    [InlineData("Vi a Ana, o João, Pedro.", "Vi a Ana, o João, Pedro.")]
    [InlineData("O Pedro tá ali.", "O Pedro tá ali.")]
    // gesto narrado, marcação, emoji
    [InlineData("*sorri* Achei *ferro* aqui.", "Achei ferro aqui.")]
    [InlineData("Fica quieto. (sussurrando baixinho)", "Fica quieto.")]
    [InlineData("O baú (a 12 m) tá trancado.", "O baú (a 12 m) tá trancado.")]
    [InlineData("Achei iron_ingot no baú 😀", "Achei iron_ingot no baú")]
    // um "!" só; comandos e perguntas não mudam
    [InlineData("Achei!! Vem ver! Corre!", "Achei! Vem ver. Corre.")]
    [InlineData("Peraí! Diz !parar se quiser outra.", "Peraí! Diz !parar se quiser outra.")]
    [InlineData("Sério?! Não abre a porta.", "Sério? Não abre a porta.")]
    [InlineData("Não, eu não fecho a porta.", "Não, eu não fecho a porta.")]
    public void Natural_TakesOffOnlyTheOrnaments(string said, string expected)
    {
        var natural = Native.Value.GetType("PartnerSpeech", throwOnError: true)!.GetMethod("Natural")!;
        Assert.Equal(expected, natural.Invoke(null, [said, "Pedro"]));
        Assert.Equal(expected, natural.Invoke(null, [expected, "Pedro"])); // passar de novo não muda
    }

    [Theory]
    // o caso real: a fala, e depois as regras do pedido até o limite de tamanho
    [InlineData("Lucy: Sou Lucy. E você é hiperpe, né?\n\nAgora o usuário está perguntando o nome. Não é um pedido de ação. Responda só com a fala, curto.\n\nRegras de fala:\n- Máximo duas frases curtas.\n- Não inventar.\n\nDado: Eu me chamo Lucy. O dono é hiperpe.\n\nVou falar algo como:\n\"Me", "Sou Lucy. E você é hiperpe, né?", true)]
    [InlineData("Sou Lucy. Agora o usuário está perguntando o nome.", "Sou Lucy.", true)]
    [InlineData("O usuário quer saber meu nome.\nRegras:\n- Sem emojis.\nVou falar algo como:\n\"Me chamo Lucy.\"", "\"Me chamo Lucy.\"", true)]
    [InlineData("O usuário quer saber meu nome.\nVou falar algo como:\n\"Me", "", true)] // cortado: não fala o pedaço
    [InlineData("<think>o usuário perguntou o nome</think>Sou Lucy.", "Sou Lucy.", false)]
    // conversa de jogo não muda
    [InlineData("Vou falar com o ferreiro.", "Vou falar com o ferreiro.", false)]
    [InlineData("Preciso de no máximo duas tochas. Bora?", "Preciso de no máximo duas tochas. Bora?", false)]
    [InlineData("As regras daqui são simples: não morrer.", "As regras daqui são simples: não morrer.", false)]
    [InlineData("Achei ferro.\nTá a 12 m daqui.", "Achei ferro.\nTá a 12 m daqui.", false)]
    public void OnlySpeech_DropsWhatTheModelSaysToItself(string said, string expected, bool leak)
    {
        object?[] args = [said, "Lucy", null];
        Assert.Equal(expected, Native.Value.GetType("PartnerSpeech", throwOnError: true)!.GetMethod("OnlySpeech")!.Invoke(null, args));
        Assert.Equal(leak, args[2]);
    }

    [Fact]
    public void Natural_KeepsTheNameWithMorePlayersAround() =>
        Assert.Equal("Tá bom, Pedro.", Native.Value.GetType("PartnerSpeech", throwOnError: true)!.GetMethod("Natural")!.Invoke(null, ["Tá bom, Pedro.", null]));

    /// <summary>As frases prontas já saem no jeito certo: o filtro não muda nenhuma.</summary>
    [Theory]
    [InlineData("DefendLines")]
    [InlineData("VictoryLines")]
    [InlineData("UnarmedLines")]
    [InlineData("RebootLines")]
    public void ReadyLines_AreAlreadyNatural(string field)
    {
        var lines = (string[])Native.Value.GetType("PartnerTalk", throwOnError: true)!.GetField(field)!.GetValue(null)!;
        var natural = Native.Value.GetType("PartnerSpeech", throwOnError: true)!.GetMethod("Natural")!;
        Assert.All(lines, l => Assert.Equal(l, natural.Invoke(null, [l, "Pedro"])));
    }

    [Fact]
    public void Pick_DoesNotRepeatTheLastOnes()
    {
        var pick = Native.Value.GetType("PartnerTalk", throwOnError: true)!.GetMethod("Pick")!;
        string[] lines = ["um", "dois", "três", "quatro", "cinco"];
        var said = Enumerable.Range(0, 20).Select(_ => (string)pick.Invoke(null, [lines])!).ToList();
        Assert.All(said.Zip(said.Skip(1)), p => Assert.NotEqual(p.First, p.Second));
    }

    private static object? Call(string method, string text) =>
        Native.Value.GetType("PartnerMood", throwOnError: true)!.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [text]);

    private static object? Get(object target, string property) => target.GetType().GetProperty(property)!.GetValue(target);
}

/// <summary>O nativo "Parceiro com IA" contra o bridge real com o mock e o motor falso: a marca da IA vira voz, nunca texto.</summary>
[Collection(BridgeCollection.Name)]
public sealed class PartnerVoiceTests(BridgeFixture bridge)
{
    private sealed class FakeVoice : IVoiceOutput
    {
        public ConcurrentQueue<VoiceLine> Lines { get; } = new();

        public bool Available { get; set; } = true;

        public bool Speak(VoiceLine line)
        {
            Lines.Enqueue(line);
            return true;
        }

        public void Stop()
        {
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheAiChoosesTheEmotion_AndTheMarkNeverReachesTheGame(bool voiceOn)
    {
        bridge.SkipIfUnavailable();
        var ct = TestContext.Current.CancellationToken;
        var session = bridge.Session;
        await using var motor = await FakeMotor.StartAsync();
        var systems = new ConcurrentQueue<string>();
        motor.Responder = r =>
        {
            systems.Enqueue(r.System);
            return r.JsonSchema.Length > 0 ? new FakeReply("{}") : new FakeReply("[alegre] Ah! Que dia bonito por aqui, amigo.");
        };

        var dir = TestUtil.NewTempDirectory("nativo-voz");
        TestUtil.CopyDirectory(Path.Combine(BuiltInNativesTests.NativesDirectory, "parceiro-ia"), dir);
        var manifestPath = Path.Combine(dir, ScriptProject.ManifestFileName);
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["optionValues"] = new JsonObject { ["jogo"] = "skyrim", ["nome"] = "Lucy", ["autonomia"] = false, ["vozPersonagem"] = "feminino", ["voz"] = "sempre" };
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        var before = (await session.Companions.ListAsync(ct)).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var voice = new FakeVoice { Available = voiceOn };
        var log = new CapturingLog("voz");
        var address = AiMotors.DefaultAddress;
        AiMotors.DefaultAddress = motor.AddressText;
        try
        {
            await using var host = new ProjectHost(bridge.Client, session, new ProjectHostOptions
            {
                ProjectDirectory = dir, WatchForChanges = false, PersistState = false, Log = log, Voice = voice,
            });
            var build = await host.StartAsync(ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);
            await WaitAsync(() => TestUtil.CountMessages(log, "chegou") + TestUtil.CountMessages(log, "reencontrad") > 0, log, ct);
            await session.Player.ChatAsync("Lucy, o que achou do dia?", ct: ct);
            await WaitAsync(() => log.Messages.Any(m => m.Contains("Lucy: Que dia bonito por aqui.", StringComparison.Ordinal)), log, ct);

            Assert.DoesNotContain(log.Messages, m => m.Contains("Lucy: [", StringComparison.Ordinal));
            Assert.Equal(voiceOn, systems.Any(s => s.Contains("[medo forte]", StringComparison.Ordinal)));
            Assert.Contains(systems, s => s.Contains("Fale como gente jogando junto", StringComparison.Ordinal));
            if (voiceOn)
            {
                await WaitAsync(() => voice.Lines.Any(l => l.Text == "Que dia bonito por aqui."), log, ct);
                Assert.Equal((VoiceEmotion.Happy, 0.4, false), voice.Lines.Where(l => l.Text == "Que dia bonito por aqui.").Select(l => (l.Emotion, l.Intensity, l.Urgent)).Last());
                Assert.All(voice.Lines, l => Assert.True(l.Source?.PlaysInGame)); // a voz sabe de onde vem
                Assert.All(voice.Lines, l => Assert.Equal("feminino", l.Voice)); // a opção "vozPersonagem" do projeto
                Assert.DoesNotContain(voice.Lines, l => l.Text.Contains('[') || l.Text.Contains("!ajuda", StringComparison.Ordinal));
            }
            else
            {
                Assert.Empty(voice.Lines);
            }

            // O andamento automático vai para o chat, nunca para a voz.
            var body = (await session.Companions.ListAsync(ct)).Single(c => !before.Contains(c.Id)).Id;
            var (shown, spoken) = (TestUtil.CountMessages(log, "terminou say: ok"), voice.Lines.Count);
            host.DispatchEvent(VoxelJobs.ToEvent(session, new VoxelJobProgress(body, "obtain", "procurando madeira até 16 blocos...", null) { Kind = "thought" }));
            await WaitAsync(() => TestUtil.CountMessages(log, "terminou say: ok") > shown, log, ct);
            await Task.Delay(300, ct);
            Assert.Equal(spoken, voice.Lines.Count);

            await run.CancelAsync();
            await ticks;
            await pump;
            await host.StopAsync(ct);
            Assert.True(host.ErrorCount == 0, string.Join(Environment.NewLine, log.Errors));
        }
        finally
        {
            AiMotors.DefaultAddress = address;
            foreach (var companion in (await session.Companions.ListAsync(ct)).Where(c => !before.Contains(c.Id)))
            {
                await session.Companions.DespawnAsync(companion.Id, ct);
            }
        }
    }

    private static async Task WaitAsync(Func<bool> done, CapturingLog log, CancellationToken ct) =>
        Assert.True(await TestUtil.PollAsync(done, TimeSpan.FromSeconds(20), ct), string.Join(Environment.NewLine, log.Messages.TakeLast(25)));
}
