using ModBridge.Scripting;
using ModBridge.Testing;
using MotorLlm.Protocolo.V1;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>
/// O nível 2 dos reflexos sobre o motor falso: <see cref="MotorReflexChooser"/> (capacidades, records ↔ contrato, sessão do
/// cérebro, atraso, resultado e gestão da tarefa).
/// </summary>
public sealed class MotorReflexChooserTests
{
    private const string Gemma = "gemma-4-E4B-it";
    private const string Qwen = "Qwen3.5-0.8B";
    private const string Combate = "minecraft/parceiro/combate";

    private static readonly ReflexOption[] Options =
    [
        new("recuar", "afasta-se 3 blocos da ameaça"),
        new("atacar", "golpeia a ameaça"),
        new("nada", "fica parado"),
    ];

    /// <summary>O E4B (padrão) com o Escolher e o aprendizado; o Qwen sem; um só com o Escolher.</summary>
    private static FakeMotorOptions ChooseMotor() => new()
    {
        Models =
        [
            new FakeModel(Gemma, IsDefault: true) { Choose = true, Learning = true },
            new FakeModel(Qwen, Image: false),
            new FakeModel("so-escolhe") { Choose = true },
        ],
    };

    /// <summary>Ambiente com o perfil padrão no E4B.</summary>
    private static AiEnvironment Environment(FakeMotor motor, CapturingAiLog? log = null) =>
        NewEnvironment(Settings(motor.AddressText, new AiProfile { Model = Gemma }), log);

    private static ReflexChoiceRequest Request(TimeSpan? deadline = null, string? sessionId = null, string? model = null,
        ReflexExploration exploration = ReflexExploration.Auto) =>
        new(Combate, "ameaça: creeper (hostil) a 2–4 blocos, atrás, chiando", Options, exploration,
            deadline ?? TimeSpan.FromSeconds(5), model, sessionId, "Você é o parceiro do jogador.");

    [Fact]
    public async Task IsAvailable_FollowsTheModelCapabilities()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var chooser = new MotorReflexChooser(Environment(motor));

        Assert.True(await chooser.IsAvailableAsync(null, Ct));          // o do perfil padrão (E4B)
        Assert.True(await chooser.IsAvailableAsync(Gemma, Ct));
        Assert.False(await chooser.IsAvailableAsync(Qwen, Ct));         // sem as capacidades
        Assert.False(await chooser.IsAvailableAsync("so-escolhe", Ct)); // sem o aprendizado
        Assert.False(await chooser.IsAvailableAsync("nao-existe", Ct));
        Assert.True(chooser.IsAvailable(null));                          // síncrono: a última consulta
    }

    [Fact]
    public async Task IsAvailable_DefaultModelOfTheMotor_WhenTheProfileHasNone()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var chooser = new MotorReflexChooser(NewEnvironment(Settings(motor.AddressText)));

        Assert.True(await chooser.IsAvailableAsync(null, Ct));
    }

    [Fact]
    public async Task IsAvailable_MotorWithoutTheCapability_IsFalse()
    {
        await using var motor = await StartMotorAsync();   // os modelos padrão do falso: sem escolher/aprendizado
        var chooser = new MotorReflexChooser(NewEnvironment(Settings(motor.AddressText)));

        Assert.False(await chooser.IsAvailableAsync(null, Ct));
        Assert.False(chooser.IsAvailable(null));
    }

    [Fact]
    public async Task IsAvailable_MotorClosed_IsFalse_AndNeverBlocks()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o endereço de teste é um named pipe.");
        var chooser = new MotorReflexChooser(NewEnvironment(Settings(MissingMotorAddress())));

        Assert.False(chooser.IsAvailable(null));   // 1ª chamada: dispara a consulta em segundo plano
        Assert.False(await chooser.IsAvailableAsync(null, Ct));
        Assert.Null(await chooser.ChooseAsync(Request(), Ct));
    }

    [Fact]
    public async Task ChooseAsync_MapsTheRecordsToTheContract_AndBack()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        motor.Chooser = _ => new FakeChoice(
            "recuar",
            new Dictionary<string, double> { ["recuar"] = 0.7, ["atacar"] = 0.2, ["nada"] = 0.1 },
            new Dictionary<string, double> { ["atacar"] = 0.5, ["recuar"] = 0.4, ["nada"] = 0.1 },
            Explored: true,
            Experiences: 7);
        var chooser = new MotorReflexChooser(Environment(motor));

        var choice = await chooser.ChooseAsync(Request(exploration: ReflexExploration.Training), Ct);

        Assert.NotNull(choice);
        Assert.False(choice.Late);
        Assert.False(string.IsNullOrEmpty(choice.DecisionId));
        Assert.Equal("recuar", choice.Chosen);
        Assert.True(choice.Explored);
        Assert.Equal(7, choice.Experiences);
        Assert.Equal(0.7, choice.Probabilities["recuar"], 3);
        Assert.Equal(0.5, choice.LlmProbabilities["atacar"], 3);
        Assert.Equal(3, choice.Probabilities.Count);

        var sent = Assert.Single(motor.ChooseRequests);
        Assert.Equal(Combate, sent.Tarefa);
        Assert.Equal("ameaça: creeper (hostil) a 2–4 blocos, atrás, chiando", sent.Situacao);
        Assert.Equal(new[] { "recuar", "atacar", "nada" }, sent.Opcoes.Select(o => o.Nome));
        Assert.Equal(new[] { "afasta-se 3 blocos da ameaça", "golpeia a ameaça", "fica parado" }, sent.Opcoes.Select(o => o.Descricao));
        Assert.Equal(Exploracao.Treino, sent.Exploracao);
        Assert.Equal(Gemma, sent.Modelo);   // o do perfil padrão do projeto
        Assert.Equal("Você é o parceiro do jogador.", sent.Papel);
        Assert.Equal("", sent.SessaoId);
        Assert.InRange(sent.PrazoMs, 1u, 5000u);
    }

    [Theory]
    [InlineData(ReflexExploration.Auto, Exploracao.Auto)]
    [InlineData(ReflexExploration.Off, Exploracao.Desligada)]
    [InlineData(ReflexExploration.Training, Exploracao.Treino)]
    public async Task ChooseAsync_MapsTheExploration(ReflexExploration exploration, Exploracao expected)
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var chooser = new MotorReflexChooser(Environment(motor));

        await chooser.ChooseAsync(Request(exploration: exploration), Ct);

        Assert.Equal(expected, Assert.Single(motor.ChooseRequests).Exploracao);
    }

    [Fact]
    public async Task ChooseAsync_SessionOfBrain_BecomesTheSessionOfTheBrainConversation()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var env = Environment(motor);
        var chooser = new MotorReflexChooser(env);
        await env.For(null, NewSource()).Conversation("parceiro").AskAsync("oi", Ct);   // o cérebro "parceiro" já conversou
        var expected = $"mb:{env.Session.Id}:parceiro";

        await chooser.ChooseAsync(Request(sessionId: "parceiro"), Ct);
        await chooser.ChooseAsync(Request(sessionId: "cerebro-que-nunca-falou"), Ct);

        Assert.Equal(expected, chooser.SessionOfBrain("parceiro"));
        Assert.Null(chooser.SessionOfBrain("cerebro-que-nunca-falou"));
        Assert.Equal(new[] { expected, "" }, motor.ChooseRequests.Select(r => r.SessaoId));
    }

    [Fact]
    public async Task ChooseAsync_SessionTheMotorNoLongerKnows_ChoosesWithoutIt()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var env = Environment(motor);
        var chooser = new MotorReflexChooser(env);
        var ghost = $"mb:{env.Session.Id}:fantasma";

        var choice = await chooser.ChooseAsync(Request(sessionId: ghost), Ct);

        Assert.NotNull(choice);
        Assert.False(choice.Late);
        Assert.Equal(new[] { ghost, "" }, motor.ChooseRequests.Select(r => r.SessaoId));
        Assert.Null(chooser.SessionOfBrain(ghost));   // fica de fora por um tempo
    }

    [Fact]
    public async Task ChooseAsync_MotorTooSlow_ReturnsALateChoice()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var chooser = new MotorReflexChooser(Environment(motor));
        await chooser.ChooseAsync(Request(), Ct);   // abre o canal
        motor.ChooseDelay = TimeSpan.FromMilliseconds(400);

        var choice = await chooser.ChooseAsync(Request(deadline: TimeSpan.FromMilliseconds(100)), Ct);

        Assert.NotNull(choice);
        Assert.True(choice.Late);
        Assert.Equal("", choice.DecisionId);
        Assert.Empty(choice.Probabilities);
    }

    [Fact]
    public async Task ChooseAsync_MotorWithoutChoose_ReturnsNull_WarnsAndPauses()
    {
        await using var motor = await StartMotorAsync();   // sem o Escolher
        var log = new CapturingAiLog();
        var chooser = new MotorReflexChooser(NewEnvironment(Settings(motor.AddressText), log));

        var choice = await chooser.ChooseAsync(Request(), Ct);

        Assert.Null(choice);
        Assert.Contains(log.Warnings, w => w.Contains("Escolher", StringComparison.Ordinal));
        Assert.False(chooser.IsAvailable(null));
    }

    [Fact]
    public async Task ChooseAsync_ChoiceOutsideTheOptions_IsIgnored_AndClosedWithoutLearning()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        motor.Chooser = _ => new FakeChoice("voar");
        var log = new CapturingAiLog();
        var chooser = new MotorReflexChooser(Environment(motor, log));

        var choice = await chooser.ChooseAsync(Request(), Ct);

        Assert.Null(choice);
        Assert.Contains(log.Warnings, w => w.Contains("voar", StringComparison.Ordinal));
        await WaitUntilAsync(() => motor.Outcomes.Count == 1, "o Resultado(executada = false) da escolha inválida");
        Assert.False(motor.Outcomes[0].Executada);
        Assert.True(motor.Outcomes[0].Final);
    }

    [Fact]
    public async Task ChooseAsync_FewerThanTwoOptions_ReturnsNull_WithoutCallingTheMotor()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var chooser = new MotorReflexChooser(Environment(motor));

        var choice = await chooser.ChooseAsync(Request() with { Options = [new ReflexOption("nada", "")] }, Ct);

        Assert.Null(choice);
        Assert.Empty(motor.ChooseRequests);
    }

    [Fact]
    public async Task Report_SendsTheRewardWithTheParts()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var chooser = new MotorReflexChooser(Environment(motor));
        var choice = await chooser.ChooseAsync(Request(), Ct);
        Assert.NotNull(choice);

        chooser.Report(choice.DecisionId, 2.25, final: true, executed: true,
            [new ReflexRewardPart("matou_hostil", 3, "creeper #77"), new ReflexRewardPart("dono_ferido", -0.75, null)], "fechou");

        await WaitUntilAsync(() => motor.Outcomes.Count == 1, "o resultado chegar ao motor");
        var outcome = motor.Outcomes[0];
        Assert.Equal(choice.DecisionId, outcome.DecisaoId);
        Assert.Equal(2.25f, outcome.Recompensa);
        Assert.True(outcome.Final);
        Assert.True(outcome.Executada);
        Assert.Equal("fechou", outcome.Nota);
        Assert.Equal(new[] { "matou_hostil", "dono_ferido" }, outcome.Partes.Select(p => p.Impacto));
        Assert.Equal(new[] { 3f, -0.75f }, outcome.Partes.Select(p => p.Valor));
        Assert.Equal(new[] { "creeper #77", "" }, outcome.Partes.Select(p => p.Detalhe));
    }

    [Fact]
    public async Task Report_WithTheMotorClosed_NeverThrows_AndLogs()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o endereço de teste é um named pipe.");
        var log = new CapturingAiLog();
        var chooser = new MotorReflexChooser(NewEnvironment(Settings(MissingMotorAddress()), log));

        chooser.Report("d-1", 1, final: true, executed: true, [], null);
        chooser.Report("d-2", 1, final: false, executed: false, [new ReflexRewardPart("x", 1, null)], "nota");

        Assert.Contains(log.Warnings, w => w.Contains("d-1", StringComparison.Ordinal) && w.Contains("descartado", StringComparison.Ordinal));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Management_Export_Reset_Import_Reprocess()
    {
        await using var motor = await StartMotorAsync(ChooseMotor());
        var chooser = new MotorReflexChooser(Environment(motor));
        var choice = await chooser.ChooseAsync(Request(), Ct);
        Assert.NotNull(choice);
        chooser.Report(choice.DecisionId, 3, final: true, executed: true, [new ReflexRewardPart("matou_hostil", 3, null)], null);
        await WaitUntilAsync(() => motor.Outcomes.Count == 1, "o resultado");

        var data = await chooser.ExportAsync(null, Combate, Ct);
        Assert.NotNull(data);
        Assert.NotEmpty(data);

        await chooser.ResetAsync(null, Combate, Ct);
        Assert.Empty(motor.LearningTasks);

        await chooser.ImportAsync(null, Combate, data, Ct);
        Assert.Equal((Gemma, Combate), Assert.Single(motor.LearningTasks));

        await chooser.ReprocessAsync(null, Combate, [new ReflexReprocessItem(choice.DecisionId, -2, [new ReflexRewardPart("dono_ferido", -2, null)])], Ct);
        var sent = Assert.Single(motor.Reprocessed);
        Assert.Equal(Gemma, sent.Modelo);
        Assert.Equal(Combate, sent.Tarefa);
        var reward = Assert.Single(sent.Recompensas);
        Assert.Equal(choice.DecisionId, reward.DecisaoId);
        Assert.Equal(-2f, reward.Recompensa);
        Assert.Equal("dono_ferido", Assert.Single(reward.Partes).Impacto);

        Assert.Null(await chooser.ExportAsync(null, "tarefa/que-nao-existe", Ct));   // nada a guardar: nulo, sem lançar
    }

    [Fact]
    public async Task Management_MotorClosed_ExportIsNull_TheOthersThrow()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o endereço de teste é um named pipe.");
        var chooser = new MotorReflexChooser(NewEnvironment(Settings(MissingMotorAddress())));

        Assert.Null(await chooser.ExportAsync(null, Combate, Ct));
        await Assert.ThrowsAsync<ModBridge.Llm.LlmUnavailableException>(() => chooser.ResetAsync(null, Combate, Ct));
    }

    [Fact]
    public void Create_GivesAChooserForAnEnvironment_AndNullWithoutOne()
    {
        var env = NewEnvironment(Settings(MissingMotorAddress()));

        Assert.IsType<MotorReflexChooser>(MotorReflexChooser.Create(env));
        Assert.Null(MotorReflexChooser.Create(null));
    }
}
