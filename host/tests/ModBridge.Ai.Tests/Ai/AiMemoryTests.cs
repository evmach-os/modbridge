using ModBridge.Memory;
using ModBridge.Testing;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>
/// A memória persistente do personagem com a IA: o bloco <c>[Memória de …]</c> no pedido, as ferramentas da memória
/// (<c>lembrar</c>, <c>anotar</c>, <c>guardar_fato</c>, <c>opiniao</c>) e o resumo pelo motor (<see cref="AiMemory"/>).
/// A memória é JSON numa pasta temporária.
/// </summary>
public sealed class AiMemoryTests
{
    private const string World = "mundo-teste";

    private static readonly AiProfile Npc = new() { Name = "npc", SystemPrompt = "Você é um NPC." };

    /// <summary>Relógio fixo da memória: o texto de <c>Describe</c> não muda entre duas chamadas.</summary>
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    // ─── WithMemory ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithMemory_PutsDescribeInTheContext_WithAboutAndThePromptAsQuery_AfterTheGameContext()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        lia.SetFact("casa", "vila do rio");
        lia.Adjust("Alice", 0.5, "ajudou na mina");
        lia.Remember("Alice prometeu trazer madeira de carvalho", about: ["Alice"], importance: 0.8);
        lia.Remember("Choveu o dia inteiro", importance: 0.1);
        var events = new EventMemory();
        events.Note("O jogador pediu madeira.");
        var env = NewEnvironment(Settings(null, Npc), memory: events);
        const string prompt = "Você lembra da madeira?";

        var preview = await env.For("npc").Prompt(prompt)
            .WithContext("Missão", "Achar madeira")
            .WithMemory(lia, about: "Alice")
            .WithContext(GameContext.Notes)
            .PreviewAsync(Ct);

        var section = MemorySection(preview, "Lia", next: "[Missão]");
        Assert.Equal(Described(lia, "Alice", prompt), section);
        Assert.Contains("vila do rio", section);
        Assert.Contains("madeira de carvalho", section);
        var game = preview.IndexOf("[Contexto do jogo]", StringComparison.Ordinal);
        var memory = preview.IndexOf("[Memória de Lia]", StringComparison.Ordinal);
        var mission = preview.IndexOf("[Missão]", StringComparison.Ordinal);
        var request = preview.IndexOf("[Pedido]", StringComparison.Ordinal);
        Assert.True(game >= 0 && game < memory && memory < mission && mission < request, preview);
    }

    [Fact]
    public async Task WithMemory_FitsTheProfileContextTokens()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        lia.SetFact("casa", "vila do rio");
        for (var i = 0; i < 20; i++)
        {
            lia.Remember($"Episódio {i}: " + new string('x', 150), importance: 0.5);
        }

        var curto = Npc with { ContextTokens = 50 };   // ≈ 200 caracteres
        var env = NewEnvironment(Settings(null, curto));

        var preview = await env.For("npc").Prompt("Oi").WithMemory(lia).PreviewAsync(Ct);

        var section = MemorySection(preview, "Lia", next: "[Pedido]");
        Assert.NotEmpty(section);
        Assert.True(section.Length <= 200, $"{section.Length} caracteres: {section}");
    }

    [Fact]
    public async Task WithMemory_SameMemoryTwice_IsOneBlock_WithTheLastAbout()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        lia.Adjust("Alice", 0.5, "ajudou na mina");
        lia.Adjust("Bob", -0.5, "roubou o pão");
        lia.Remember("Alice e Bob discutiram na praça", about: ["Alice", "Bob"]);
        var env = NewEnvironment(Settings(null, Npc));
        const string prompt = "O que acha deles?";

        var preview = await env.For("npc").Prompt(prompt).WithMemory(lia, "Bob").WithMemory(lia, "Alice").PreviewAsync(Ct);

        Assert.Equal(2, preview.Split("[Memória de Lia]").Length);
        Assert.Equal(Described(lia, "Alice", prompt), MemorySection(preview, "Lia", next: "[Pedido]"));
    }

    [Fact]
    public async Task WithMemory_NewMemory_StillGoes_SoTheAiKnowsItIsTheFirstMeeting()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var nova = store.Get("Nova", World);
        var env = NewEnvironment(Settings(null, Npc));

        var preview = await env.For("npc").Prompt("Oi").WithMemory(nova, "Alice").PreviewAsync(Ct);

        Assert.Equal(Described(nova, "Alice", "Oi"), MemorySection(preview, "Nova", next: "[Pedido]"));
        Assert.EndsWith("[Pedido]\nOi", preview);
    }

    [Fact]
    public async Task WithMemory_GoesToTheMotor_InAConversation_AndToTheTrace()
    {
        await using var motor = await StartMotorAsync();
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        lia.SetFact("casa", "vila do rio");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var source = NewSource();

        var result = await env.For("visao", source).Prompt("Onde você mora?").WithMemory(lia).InConversation("lia").SendAsync(Ct);

        var request = motor.Requests[^1];
        Assert.Equal("session", request.Kind);
        Assert.Contains("[Memória de Lia]", request.Text);
        Assert.Contains("vila do rio", request.Text);
        Assert.Contains("vila do rio", result.ContextText);
        var record = Assert.Single(TraceOf(source));
        Assert.Contains("[Memória de Lia]", record.Context);
        Assert.Equal("Onde você mora?", record.Prompt);
    }

    // ─── ferramentas ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Tools_Names_AndTheSystemHint_FollowOnlyAndExcept()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        var env = NewEnvironment(Settings(null, Npc));

        var tools = GameToolset.Empty(env.Session).WithMemory(lia);
        var withAll = await env.For("npc").Prompt("Oi").WithGameTools(tools).PreviewAsync(Ct);
        var withoutOpinion = await env.For("npc").Prompt("Oi")
            .WithGameTools(GameToolset.Empty(env.Session).WithMemory(lia).Except("opiniao")).PreviewAsync(Ct);
        var withoutMemory = await env.For("npc").Prompt("Oi").WithGameTools(GameToolset.Empty(env.Session)).PreviewAsync(Ct);

        Assert.Equal(new[] { "lembrar", "anotar", "guardar_fato", "opiniao" }, tools.Names.ToArray());
        Assert.Contains(AiRequest.ToolsHint, withAll);
        Assert.Contains("use anotar para guardar o que for importante", withAll);
        Assert.Contains("opiniao quando", withAll);
        Assert.Contains("use anotar", withoutOpinion);
        Assert.DoesNotContain("opiniao quando", withoutOpinion);
        Assert.Contains(AiRequest.ToolsHint, withoutMemory);
        Assert.DoesNotContain("Você tem memória", withoutMemory);
    }

    [Fact]
    public async Task Tools_Anotar_RemembersWithSourceIa_TheImportance_AndWho()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        var tools = GameToolset.Empty(FakeSession()).WithMemory(lia);

        var full = await tools.InvokeAsync("anotar", """{"texto":"Alice gosta de girassóis","importancia":0.9,"sobre":"Alice #p1"}""", null, Ct);
        var plain = await tools.InvokeAsync("anotar", """{"texto":"Bob mora no moinho"}""", null, Ct);
        var tooMuch = await tools.InvokeAsync("anotar", """{"texto":"O dragão voltou","importancia":7}""", null, Ct);
        var empty = await tools.InvokeAsync("anotar", """{"texto":"  "}""", null, Ct);

        Assert.StartsWith("ok", full);
        Assert.StartsWith("ok", plain);
        Assert.StartsWith("ok", tooMuch);
        Assert.StartsWith("erro", empty);
        Assert.Equal(3, lia.EpisodeCount);
        var episodes = lia.Recent(10);
        var sunflowers = Assert.Single(episodes, e => e.Text.Contains("girassóis", StringComparison.Ordinal));
        Assert.Equal("ia", sunflowers.Source);
        Assert.Equal(0.9, sunflowers.Importance, 3);
        Assert.Equal("Alice", Assert.Single(sunflowers.About));
        Assert.Equal(0.5, Assert.Single(episodes, e => e.Text.Contains("moinho", StringComparison.Ordinal)).Importance, 3);
        Assert.Equal(1.0, Assert.Single(episodes, e => e.Text.Contains("dragão", StringComparison.Ordinal)).Importance, 3);
    }

    [Fact]
    public async Task Tools_Lembrar_FindsTheEpisode_AndTheRelationship_EvenInDryRun()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        lia.Remember("Alice prometeu trazer madeira de carvalho", about: ["Alice"], importance: 0.8);
        lia.Adjust("Alice", 0.4, "ajudou na mina");
        var tools = GameToolset.Empty(FakeSession()).WithMemory(lia);
        tools.DryRun = true;
        var calls = new List<AiToolCallRecord>();

        var found = await tools.InvokeAsync("lembrar", """{"consulta":"madeira","sobre":"Alice"}""", calls.Add, Ct);

        Assert.Contains("madeira de carvalho", found);
        Assert.Contains("alice: gosta", found, StringComparison.OrdinalIgnoreCase);
        Assert.True(Assert.Single(calls).Executed);

        var blank = store.Get("Vazia", World);
        var nothing = await GameToolset.Empty(FakeSession()).WithMemory(blank)
            .InvokeAsync("lembrar", """{"consulta":"dragão","sobre":null}""", null, Ct);
        Assert.Equal("nada encontrado na memória", nothing);
    }

    [Fact]
    public async Task Tools_GuardarFato_SavesTextNumberAndBool()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        var tools = GameToolset.Empty(FakeSession()).WithMemory(lia);

        var text = await tools.InvokeAsync("guardar_fato", """{"chave":"cor_favorita","valor":"azul"}""", null, Ct);
        var number = await tools.InvokeAsync("guardar_fato", """{"chave":"idade","valor":12}""", null, Ct);
        var flag = await tools.InvokeAsync("guardar_fato", """{"chave":"tem_cavalo","valor":true}""", null, Ct);
        var empty = await tools.InvokeAsync("guardar_fato", """{"chave":"nada","valor":""}""", null, Ct);
        var noKey = await tools.InvokeAsync("guardar_fato", """{"chave":" ","valor":"x"}""", null, Ct);

        Assert.StartsWith("ok", text);
        Assert.StartsWith("ok", number);
        Assert.StartsWith("ok", flag);
        Assert.StartsWith("erro", empty);
        Assert.StartsWith("erro", noKey);
        Assert.Equal("azul", lia.GetFact<string>("cor_favorita"));
        Assert.Equal("azul", lia.GetFact<string>("COR_FAVORITA"));
        Assert.Equal(12, lia.GetFact<int>("idade"));
        Assert.True(lia.GetFact<bool>("tem_cavalo"));
        Assert.False(lia.HasFact("nada"));
    }

    [Fact]
    public async Task Tools_Opiniao_AdjustsTheAffinity_LimitedTo03_AndKeepsTheReason()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        var tools = GameToolset.Empty(FakeSession()).WithMemory(lia);

        var strong = await tools.InvokeAsync("opiniao", """{"quem":"Alice","mudanca":0.9,"motivo":"salvou a Lia"}""", null, Ct);
        var copied = await tools.InvokeAsync("opiniao", """{"quem":"villager \"Bob\" #v2","mudanca":-0.1,"motivo":"cobrou caro"}""", null, Ct);
        var nobody = await tools.InvokeAsync("opiniao", """{"quem":"","mudanca":0.1,"motivo":"x"}""", null, Ct);

        Assert.StartsWith("ok", strong);
        Assert.Contains("limitada", strong);
        Assert.StartsWith("ok", copied);
        Assert.StartsWith("erro", nobody);
        var alice = lia.About("Alice");
        Assert.Equal(0.3, alice.Affinity, 3);
        Assert.Contains(alice.Notes, n => n.Contains("salvou a Lia", StringComparison.Ordinal));
        Assert.Equal(-0.1, lia.About("Bob").Affinity, 3);
    }

    [Fact]
    public async Task Tools_DryRun_SimulatesTheEffects_AndLeavesTheMemoryAlone()
    {
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        var tools = GameToolset.Empty(FakeSession()).WithMemory(lia);
        tools.DryRun = true;
        var calls = new List<AiToolCallRecord>();

        var note = await tools.InvokeAsync("anotar", """{"texto":"Alice gosta de girassóis"}""", calls.Add, Ct);
        var fact = await tools.InvokeAsync("guardar_fato", """{"chave":"cor","valor":"azul"}""", calls.Add, Ct);
        var opinion = await tools.InvokeAsync("opiniao", """{"quem":"Alice","mudanca":0.2,"motivo":"ajudou"}""", calls.Add, Ct);

        Assert.StartsWith("simulado: anotar", note);
        Assert.StartsWith("simulado: guardar_fato", fact);
        Assert.StartsWith("simulado: opiniao", opinion);
        Assert.Equal(3, calls.Count);
        Assert.All(calls, c => Assert.False(c.Executed));
        Assert.Equal(0, lia.EpisodeCount);
        Assert.False(lia.HasFact("cor"));
        Assert.Equal(0, lia.About("Alice").Affinity, 3);
    }

    [Fact]
    public async Task Tools_ThroughTheMotor_ChangeTheMemory_AndGoToTheResultAndTrace()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = r => r.ToolResults.Count == 0
            ? new FakeReply("", [("anotar", """{"texto":"Alice adora girassóis","importancia":0.8,"sobre":"Alice"}""")])
            : new FakeReply("Vou lembrar disso!");
        using var folder = new TempFolder();
        await using var store = NewStore(folder);
        var lia = store.Get("Lia", World);
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var source = NewSource();
        var tools = GameToolset.Empty(env.Session).WithMemory(lia);

        var result = await env.For("visao", source).Prompt("Alice: eu adoro girassóis!")
            .WithMemory(lia, "Alice").WithGameTools(tools).SendAsync(Ct);

        Assert.Equal("Vou lembrar disso!", result.Text);
        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("anotar", call.Name);
        Assert.True(call.Executed);
        Assert.Contains(lia.Recent(5), e => e.Text.Contains("girassóis", StringComparison.Ordinal) && e.Source == "ia");
        Assert.Contains("anotar", motor.Requests[0].ToolNames);
        Assert.Contains("use anotar", motor.Requests[0].System);
        Assert.Single(Assert.Single(TraceOf(source)).ToolCalls);
    }

    [Theory]
    [InlineData("Alice", "Alice")]
    [InlineData("Alice #p1", "Alice")]
    [InlineData("villager \"Bob\" #v2", "Bob")]
    [InlineData("#p1", "p1")]
    [InlineData("  ", null)]
    public void CleanWho_KeepsTheName(string input, string? expected) => Assert.Equal(expected, GameToolset.CleanWho(input));

    // ─── resumo ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Summarizer_AsksTheMotor_WithThePreviousSummaryAndTheEpisodes_AndTraces()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("Resumo: Lia conheceu Alice na vila do rio e combinou trazer madeira.");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        var name = "Lia-" + Guid.NewGuid().ToString("N")[..8];
        var summarize = AiMemory.CreateSummarizer(env, "visao");
        var episodes = new[]
        {
            Episode(1, "Lia conheceu Alice na vila do rio.", importance: 0.6, about: "Alice", gameDay: 3),
            Episode(2, "Alice prometeu trazer madeira de carvalho.", importance: 0.9, about: "Alice", gameDay: 4),
        };

        var summary = await summarize(name, "Lia mora na vila do rio.", episodes, Ct);

        Assert.Equal("Lia conheceu Alice na vila do rio e combinou trazer madeira.", summary);
        var request = motor.Requests[^1];
        Assert.Equal("oneshot", request.Kind);
        Assert.Equal("gemma-4-E2B-it", request.Model);
        Assert.Contains("[Resumo anterior]\nLia mora na vila do rio.", request.Text);
        Assert.Contains("madeira de carvalho", request.Text);
        Assert.Contains("dia 4 do jogo", request.Text);
        Assert.Contains("terceira pessoa", request.System);
        Assert.Equal(AiMemory.SummarySystem, request.System);
        var record = Assert.Single(TraceOf(AiMemory.TraceSource), r => r.Tag == "resumo de " + name);
        Assert.Equal("ok", record.Outcome);
    }

    [Fact]
    public async Task Summarizer_WithoutMotor_OrWithAnUnknownProfile_ReturnsNull_AndWarns()
    {
        var log = new CapturingAiLog();
        var env = NewEnvironment(Settings(MissingMotorAddress(), Visao), log);

        var closed = await AiMemory.CreateSummarizer(env)("Lia", "antes", [Episode(1, "Alice chegou.")], Ct);
        var unknown = await AiMemory.CreateSummarizer(env, "nao-existe")("Lia", "antes", [Episode(1, "Alice chegou.")], Ct);
        var nothingNew = await AiMemory.CreateSummarizer(env)("Lia", "antes", [], Ct);

        Assert.Null(closed);
        Assert.Null(unknown);
        Assert.Equal("antes", nothingNew);
        Assert.Contains(log.Lines, l => l.Message.Contains("não resumiu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Summarizer_InTheStore_TurnsOldEpisodesIntoTheSummary()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("Lia passou dias na vila do rio com Alice e Bob.");
        var env = NewEnvironment(Settings(motor.AddressText, Visao));
        using var folder = new TempFolder();
        await using var store = new MemoryStore(new MemoryOptions
        {
            Directory = folder.FullPath,
            MaxEpisodes = 5,
            KeepAfterCompaction = 2,
            Summarizer = AiMemory.CreateSummarizer(env, "visao"),
        });
        var lia = store.Get("Lia", World);
        for (var i = 1; i <= 6; i++)
        {
            lia.Remember($"Episódio {i} na vila do rio.");
        }

        await lia.CompactAsync(Ct);

        await WaitUntilAsync(() => lia.Summary == "Lia passou dias na vila do rio com Alice e Bob.", "o resumo da IA chegar à memória");
        Assert.Contains(motor.Requests, r => r.Text.Contains("Episódio 1 na vila do rio.", StringComparison.Ordinal));
    }

    [Fact]
    public void Summary_IsCleaned_AndCutAtTheEndOfASentence()
    {
        var longText = "Resumo: " + string.Concat(Enumerable.Repeat("Lia lembra de mais uma coisa importante sobre Alice. ", 60));

        var cut = AiMemory.Clean(longText);

        Assert.True(cut.Length <= AiMemory.MaxSummaryChars, $"{cut.Length} caracteres");
        Assert.StartsWith("Lia lembra", cut);
        Assert.EndsWith(".", cut);
        Assert.Equal("Lia gosta de Alice.", AiMemory.Clean("  \"Lia gosta de Alice.\"  "));
        Assert.Equal("", AiMemory.Clean(null));
    }

    // ─── apoio ────────────────────────────────────────────────────────────────────────────────

    private static MemoryStore NewStore(TempFolder folder) =>
        new(new MemoryOptions { Directory = folder.FullPath, TimeProvider = new ManualTime(Start) });

    /// <summary>O que o bloco deve trazer: <c>Describe</c> com as quebras de linha em <c>\n</c> (como no pedido).</summary>
    private static string Described(CharacterMemory memory, string? about, string prompt) =>
        memory.Describe(about, prompt).ReplaceLineEndings("\n").Trim();

    private static MemoryEpisode Episode(long id, string text, double importance = 0.5, string? about = null, long? gameDay = null) =>
        new(id, Start.AddHours(id), text, null, about is null ? Array.Empty<string>() : new[] { about }, importance, "script", gameDay);

    /// <summary>O texto do bloco <c>[Memória de nome]</c> da prévia, até o bloco <paramref name="next"/>.</summary>
    private static string MemorySection(string preview, string name, string next)
    {
        var label = $"[Memória de {name}]\n";
        var start = preview.IndexOf(label, StringComparison.Ordinal);
        Assert.True(start >= 0, $"sem o bloco {label.Trim()}:\n{preview}");
        start += label.Length;
        var end = preview.IndexOf("\n\n" + next, start, StringComparison.Ordinal);
        Assert.True(end >= 0, $"sem o bloco {next} depois da memória:\n{preview}");
        return preview[start..end].Trim();
    }

    /// <summary>Uma pasta temporária, apagada no fim.</summary>
    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            FullPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mb-memoria-testes-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(FullPath);
        }

        public string FullPath { get; }

        public void Dispose()
        {
            try
            {
                System.IO.Directory.Delete(FullPath, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a pasta temporária fica para a limpeza do sistema
            }
        }
    }
}
