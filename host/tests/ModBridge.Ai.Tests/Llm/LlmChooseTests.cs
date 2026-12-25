using System.Collections.Concurrent;
using System.Diagnostics;
using ModBridge.Llm;
using ModBridge.Testing;
using MotorLlm.Protocolo.V1;
using Xunit;
using static ModBridge.Ai.Tests.LlmClient.LlmTestHelpers;

namespace ModBridge.Ai.Tests.LlmClient;

/// <summary>
/// Nível 2 "Escolher" (proposta v2 do contrato) contra o <see cref="FakeMotor"/>: <see cref="MotorLlmClient.ChooseAsync"/>
/// no prazo e atrasada, capacidades, <see cref="MotorLlmClient.ReportOutcome"/> e a gestão das tarefas.
/// </summary>
public sealed class LlmChooseTests
{
    private const string Gemma = "gemma-4-E4B-it";
    private const string Qwen = "Qwen3.5-0.8B";
    private const string Combate = "minecraft/parceiro/combate";

    private static readonly LlmChoiceOption[] Options =
    [
        new("recuar", "afasta-se 3 blocos da ameaça"),
        new("atacar", "golpeia a ameaça"),
        new("nada", ""),
    ];

    /// <summary>O modelo padrão com o Escolher e o aprendizado; o outro sem.</summary>
    private static FakeMotorOptions ChooseMotor() => new()
    {
        Models =
        [
            new FakeModel(Gemma, IsDefault: true) { Choose = true, Learning = true },
            new FakeModel(Qwen, Image: false),
        ],
    };

    [Fact]
    public async Task ListModels_ReportsTheChooseAndLearningCapabilities()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();

        var models = await client.ListModelsAsync(Ct);

        var gemma = Assert.Single(models, m => m.Name == Gemma);
        Assert.True(gemma.Choose);
        Assert.True(gemma.Learning);
        var qwen = Assert.Single(models, m => m.Name == Qwen);
        Assert.False(qwen.Choose);
        Assert.False(qwen.Learning);
    }

    [Fact]
    public async Task ChooseAsync_WithinTheDeadline_ReturnsTheChoice_AndSendsTheContract()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        fake.Chooser = _ => new FakeChoice(
            "atacar",
            new Dictionary<string, double> { ["atacar"] = 0.6, ["recuar"] = 0.3, ["nada"] = 0.1 },
            new Dictionary<string, double> { ["recuar"] = 0.55, ["atacar"] = 0.35, ["nada"] = 0.1 },
            Explored: true,
            Experiences: 20);
        var client = fake.CreateClient();

        var choice = await client.ChooseAsync(Combate, "ameaça: creeper (hostil) a 2–4 blocos", Options, LlmExploration.Off,
            TimeSpan.FromSeconds(5), role: "Você é o parceiro do jogador.", ct: Ct);

        Assert.False(choice.Late);
        Assert.False(choice.LateOnClient);
        Assert.False(string.IsNullOrEmpty(choice.DecisionId));
        Assert.Equal("atacar", choice.Chosen);
        Assert.True(choice.Explored);
        Assert.Equal(20, choice.Experiences);
        Assert.Equal(Gemma, choice.Model);
        Assert.Equal(0.6, choice.Probabilities["atacar"], 3);
        Assert.Equal("atacar", choice.Probabilities.Keys.First()); // da maior para a menor
        Assert.Equal(0.55, choice.LlmProbabilities["recuar"], 3);

        var sent = Assert.Single(fake.ChooseRequests);
        Assert.Equal(choice.RequestId, sent.PedidoId);
        Assert.Equal(Combate, sent.Tarefa);
        Assert.Equal("ameaça: creeper (hostil) a 2–4 blocos", sent.Situacao);
        Assert.Equal(new[] { "recuar", "atacar", "nada" }, sent.Opcoes.Select(o => o.Nome));
        Assert.Equal("afasta-se 3 blocos da ameaça", sent.Opcoes[0].Descricao);
        Assert.Equal(Exploracao.Desligada, sent.Exploracao);
        Assert.InRange(sent.PrazoMs, 1u, 5000u);
        Assert.Equal("Você é o parceiro do jogador.", sent.Papel);
        Assert.Equal("", sent.Modelo);   // LlmOptions.Model vazio = o padrão do motor
        Assert.Equal("", sent.SessaoId);
    }

    [Fact]
    public async Task ChooseAsync_MotorTooSlow_ReturnsLate_WithoutDecision()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();
        await client.ChooseAsync(Combate, "aquecendo o canal", Options, LlmExploration.Auto, TimeSpan.FromSeconds(5), ct: Ct);
        fake.ChooseDelay = TimeSpan.FromMilliseconds(400);
        var watch = Stopwatch.StartNew();

        var choice = await client.ChooseAsync(Combate, "creeper atrás", Options, LlmExploration.Auto, TimeSpan.FromMilliseconds(100), ct: Ct);

        Assert.True(choice.Late);
        Assert.Equal("", choice.DecisionId);
        Assert.Equal("", choice.Chosen);
        Assert.Empty(choice.Probabilities);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"esperou {watch.Elapsed.TotalMilliseconds:0} ms");
    }

    [Fact]
    public async Task ChooseAsync_DeadlineOnTheClient_ReturnsLate_AndClosesTheLateDecisionWithoutLearning()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();
        await client.ChooseAsync(Combate, "aquecendo o canal", Options, LlmExploration.Auto, TimeSpan.FromSeconds(5), ct: Ct);
        fake.IgnoreChooseDeadline = true;   // o motor escolhe mesmo depois do prazo
        fake.ChooseDelay = TimeSpan.FromMilliseconds(400);

        var choice = await client.ChooseAsync(Combate, "creeper atrás", Options, LlmExploration.Auto, TimeSpan.FromMilliseconds(100), ct: Ct);

        Assert.True(choice.Late);
        Assert.True(choice.LateOnClient);
        Assert.Equal("", choice.DecisionId);
        await WaitUntilAsync(() => fake.CancelCount >= 1, "o Cancelar do pedido atrasado");
        // a escolha chegou depois: o cliente fecha a decisão sozinho, sem aprender
        await WaitUntilAsync(() => fake.Outcomes.Count == 1, "o Resultado(executada = false) da escolha atrasada");
        var outcome = fake.Outcomes[0];
        Assert.True(outcome.Final);
        Assert.False(outcome.Executada);
        var detail = await client.GetLearningTaskAsync(Combate, ct: Ct);
        Assert.Contains(detail.Recent, d => d.DecisionId == outcome.DecisaoId && d.State == "ignorada" && !d.Executed);
    }

    [Fact]
    public async Task ChooseAsync_ModelWithoutTheCapability_ThrowsLlmException()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();

        var e = await Assert.ThrowsAsync<LlmException>(() =>
            client.ChooseAsync(Combate, "creeper", Options, LlmExploration.Auto, TimeSpan.FromSeconds(5), model: Qwen, ct: Ct));

        Assert.Equal(CodigoErro.PedidoInvalido, e.Code);
        Assert.Contains("Escolher", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChooseAsync_InvalidOptions_ThrowArgumentException()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ChooseAsync(Combate, "creeper", [new LlmChoiceOption("recuar")], LlmExploration.Auto, TimeSpan.FromSeconds(5), ct: Ct));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ChooseAsync(Combate, "creeper", [new LlmChoiceOption("recuar"), new LlmChoiceOption("recuar")], LlmExploration.Auto,
                TimeSpan.FromSeconds(5), ct: Ct));
        Assert.Empty(fake.ChooseRequests);
    }

    [Fact]
    public async Task ChooseAsync_MotorClosed_ThrowsLlmUnavailableException()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o endereço de teste é um named pipe.");
        await using var client = MotorLlmClient.Create(LlmAddress.Pipe("mb-sem-motor-" + Guid.NewGuid().ToString("N")));

        await Assert.ThrowsAsync<LlmUnavailableException>(() =>
            client.ChooseAsync(Combate, "creeper", Options, LlmExploration.Auto, TimeSpan.FromSeconds(5), ct: Ct));
    }

    [Fact]
    public async Task ReportOutcome_PartialThenFinal_ArriveInOrder_WithTheParts()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();
        var choice = await client.ChooseAsync(Combate, "creeper atrás", Options, LlmExploration.Auto, TimeSpan.FromSeconds(5), ct: Ct);
        var logs = new ConcurrentQueue<string>();

        Assert.True(client.ReportOutcome(choice.DecisionId, 0.5, final: false, executed: true,
            [new LlmRewardPart("dei_dano_hostil", 0.5, "creeper #77")], "prévia", logs.Enqueue));
        Assert.True(client.ReportOutcome(choice.DecisionId, 2.25, final: true, executed: true,
            [new LlmRewardPart("matou_hostil", 2.25, "creeper #77"), new LlmRewardPart("dono_ferido", -1)], "fechou", logs.Enqueue));

        await WaitUntilAsync(() => fake.Outcomes.Count == 2, "os dois resultados");
        var (partial, final) = (fake.Outcomes[0], fake.Outcomes[1]);
        Assert.False(partial.Final);
        Assert.Equal(0.5f, partial.Recompensa);
        Assert.True(final.Final);
        Assert.True(final.Executada);
        Assert.Equal(choice.DecisionId, final.DecisaoId);
        Assert.Equal(2.25f, final.Recompensa);
        Assert.Equal("fechou", final.Nota);
        Assert.Equal(2, final.Partes.Count);
        Assert.Equal("matou_hostil", final.Partes[0].Impacto);
        Assert.Equal(2.25f, final.Partes[0].Valor);
        Assert.Equal("creeper #77", final.Partes[0].Detalhe);
        Assert.Equal("dono_ferido", final.Partes[1].Impacto);
        Assert.Equal("", final.Partes[1].Detalhe);
        Assert.Empty(logs);

        var detail = await client.GetLearningTaskAsync(Combate, ct: Ct);
        var decision = Assert.Single(detail.Recent);
        Assert.Equal("aprendida", decision.State);
        Assert.Equal(2.25, decision.Reward, 3);
        Assert.Equal(new[] { "matou_hostil", "dono_ferido" }, decision.Parts.Select(p => p.Impact));
    }

    [Fact]
    public async Task ReportOutcome_WithoutAChannel_ReturnsFalse_AndLogs()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();   // canal nunca aberto
        var logs = new ConcurrentQueue<string>();

        var sent = client.ReportOutcome("d-1", 1, final: true, executed: true, log: logs.Enqueue);

        Assert.False(sent);
        Assert.Contains(logs, l => l.Contains("canal está fechado", StringComparison.Ordinal));
        Assert.False(client.ReportOutcome("", 1, final: true, executed: true, log: logs.Enqueue));
        Assert.Empty(fake.Outcomes);
    }

    [Fact]
    public async Task ReportOutcome_AfterTheMotorCloses_NeverThrows_AndLogs()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();
        var choice = await client.ChooseAsync(Combate, "creeper atrás", Options, LlmExploration.Auto, TimeSpan.FromSeconds(5), ct: Ct);
        var logs = new ConcurrentQueue<string>();

        await fake.StopAsync();

        // canal ainda "vivo" (a queda não foi notada) = o envio falha em segundo plano; canal morto = descartado na hora
        for (var i = 0; i < 20 && logs.IsEmpty; i++)
        {
            client.ReportOutcome(choice.DecisionId, -1, final: true, executed: true, [new LlmRewardPart("eu_desliguei", -10)], null, logs.Enqueue);
            await Task.Delay(50, Ct);
        }

        await WaitUntilAsync(() => !logs.IsEmpty, "o aviso do resultado descartado");
        Assert.Contains(logs, l => l.Contains(choice.DecisionId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task LearningTasks_List_Export_Reset_Import_Reprocess()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();
        var first = await client.ChooseAsync(Combate, "creeper atrás", Options, LlmExploration.Auto, TimeSpan.FromSeconds(5), ct: Ct);
        await client.ChooseAsync(Combate, "zumbi na frente", Options, LlmExploration.Auto, TimeSpan.FromSeconds(5), ct: Ct);
        client.ReportOutcome(first.DecisionId, 3, final: true, executed: true, [new LlmRewardPart("matou_hostil", 3)]);
        await WaitUntilAsync(() => fake.Outcomes.Count == 1, "o resultado");

        // listar
        var task = Assert.Single(await client.ListLearningTasksAsync(Ct));
        Assert.Equal(Gemma, task.Model);
        Assert.Equal(Combate, task.Task);
        Assert.Equal(2, task.Decisions);
        Assert.Equal(1, task.Experiences);
        Assert.Equal(1, task.Open);
        Assert.Equal(3, task.RecentAverageReward, 3);
        Assert.NotNull(task.LastActivity);

        // detalhe
        var detail = await client.GetLearningTaskAsync(Combate, ct: Ct);
        Assert.Equal(2, detail.Recent.Count);
        Assert.Equal("zumbi na frente", detail.Recent[0].Situation);   // da mais nova para a mais antiga
        Assert.NotEmpty(detail.Curve);

        // exportar → zerar → importar
        var file = await client.ExportLearningTaskAsync(Combate, ct: Ct);
        Assert.Equal(Gemma, file.Model);
        Assert.Equal(Combate, file.Task);
        Assert.NotEmpty(file.Content);
        await client.ResetLearningTaskAsync(Combate, ct: Ct);
        Assert.Empty(await client.ListLearningTasksAsync(Ct));
        await Assert.ThrowsAsync<LlmException>(() => client.GetLearningTaskAsync(Combate, ct: Ct));
        await client.ImportLearningTaskAsync(Combate, file.Content, ct: Ct);
        Assert.Equal(2, Assert.Single(await client.ListLearningTasksAsync(Ct)).Decisions);

        // reprocessar
        await client.ReprocessAsync(Combate, [new LlmReprocessItem(first.DecisionId, -2, [new LlmRewardPart("dono_ferido", -2, "pedro")])], ct: Ct);
        var sent = Assert.Single(fake.Reprocessed);
        Assert.Equal(Combate, sent.Tarefa);
        var reward = Assert.Single(sent.Recompensas);
        Assert.Equal(first.DecisionId, reward.DecisaoId);
        Assert.Equal(-2f, reward.Recompensa);
        Assert.Equal("pedro", Assert.Single(reward.Partes).Detalhe);
        var after = await client.GetLearningTaskAsync(Combate, ct: Ct);
        Assert.Equal(-2, Assert.Single(after.Recent, d => d.DecisionId == first.DecisionId).Reward, 3);
    }

    [Fact]
    public async Task LearningRpcs_ModelWithoutLearning_ThrowLlmException()
    {
        await using var fake = await StartFakeAsync(ChooseMotor());
        var client = fake.CreateClient();

        var e = await Assert.ThrowsAsync<LlmException>(() => client.ResetLearningTaskAsync(Combate, model: Qwen, ct: Ct));

        Assert.Equal(CodigoErro.PedidoInvalido, e.Code);
        Assert.Empty(await client.ListLearningTasksAsync(Ct));
    }
}
