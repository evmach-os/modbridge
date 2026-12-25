using System.Text.Json;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Receitas em JSON (<c>Planos/*.json</c>, NIVEL-4-E-PLANOS §9.1), receitas em código, a pasta-padrão, o histórico em
/// disco (<c>.state/planos/historico.jsonl</c>, últimas 50) e a API da aba "Planos" (<see cref="PlanCenter"/>).
/// </summary>
public sealed class PlanRecipesAndHistoryTests : IDisposable
{
    private const string TorchesRecipe = """
        {
          // comentários e vírgula sobrando são aceitos
          "receita": "fazer_tochas",
          "descricao": "Faz tochas com carvão e graveto",
          "objetivo": "Fazer {quantidade} tochas",
          "padroes": { "quantidade": 4 },
          "passos": [
            {
              "id": "carvao",
              "habilidade": "obter",
              "args": { "item": "coal", "quantidade": "{quantidade}", "nota": "para {quantidade} tochas" },
              "descricao": "Conseguir carvão para {quantidade}",
              "pular_se": ["tem:coal>={quantidade}"],
              "prazo_s": 30,
              "alternativas": [
                { "id": "carvao_mod", "habilidade": "obter_mod", "args": { "pedido": { "item": "coal", "n": "{quantidade}" } } }
              ]
            },
            { "id": "tochas", "habilidade": "fabricar", "args": { "item": "torch", "quantidade": "{quantidade}" }, "pronto_quando": "tem:torch>={quantidade}" },
          ]
        }
        """;

    private readonly string _root = TestUtil.NewTempDirectory("planos");
    private readonly CapturingLog _log = new("planos", echo: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => TestUtil.TryDelete(_root);

    [Fact]
    public void StandardFolder_Planos_IsThePlansGroup()
    {
        var kinds = ScriptProject.StandardFolders.Select(f => f.Kind).ToList();
        Assert.Contains(ScriptProject.StandardFolders, f => f is { RelativePath: "Planos", Kind: "plans", DisplayName: "Planos" });
        Assert.Equal(kinds.IndexOf("reflexes") + 1, kinds.IndexOf("plans"));
        Assert.Equal("Planos", PlanRecipeFolder.FolderName);

        var project = ScriptProject.Create(Path.Combine(_root, "novo"), "Novo");
        Assert.True(Directory.Exists(project.GetFolderPath("Planos")));
        Assert.Equal(Path.Combine(project.Directory, "Planos"), PlanRecipeFolder.For(project).FolderPath);
    }

    [Fact]
    public void JsonRecipe_SubstitutesArgs_KeepsTypes_AndUsesDefaults()
    {
        var folder = WriteRecipes(("fazer_tochas.json", TorchesRecipe));
        var recipe = Assert.Single(folder.All());
        Assert.Null(recipe.Error);
        Assert.Equal("fazer_tochas", recipe.Name);
        Assert.Equal("Faz tochas com carvão e graveto", recipe.Description);

        var plan = recipe.Build(ActionArgs.Of(("quantidade", 8)), "fazer_tochas#1");
        Assert.Equal("Fazer 8 tochas", plan.Goal);
        Assert.Equal(PlanOrigins.Recipe, plan.Origin);
        Assert.Equal("fazer_tochas", plan.Recipe);
        var coal = plan.Steps[0];
        Assert.Equal("carvao", coal.Id);
        Assert.Equal("obter", coal.Skill);
        Assert.Equal(8, coal.Args["quantidade"]); // "{quantidade}" sozinho = o valor, com o tipo
        Assert.Equal("para 8 tochas", coal.Args["nota"]);
        Assert.Equal("Conseguir carvão para 8", coal.Description);
        Assert.Equal(new[] { "tem:coal>=8" }, coal.SkipIf);
        Assert.Equal(TimeSpan.FromSeconds(30), coal.Timeout);
        var alternative = Assert.Single(coal.Alternatives!);
        var request = Assert.IsType<JsonElement>(alternative.Args["pedido"]);
        Assert.Equal(8, request.GetProperty("n").GetInt32());
        Assert.Equal(new[] { "tem:torch>=8" }, plan.Steps[1].DoneWhen);

        // Sem o argumento: o "padroes" da receita.
        var defaults = recipe.Build(null, "fazer_tochas#2");
        Assert.Equal("Fazer 4 tochas", defaults.Goal);
        Assert.Equal(4, ActionArgs.From(defaults.Steps[1].Args).Get("quantidade", 0));
    }

    [Fact]
    public void InvalidRecipes_ShowTheError_AndAreNotUsable()
    {
        var folder = WriteRecipes(
            ("lixo.json", "{ isto não é json"),
            ("sem_habilidade.json", """{ "receita": "quebrada", "passos": [ { "id": "x" } ] }"""),
            ("sem_passos.json", """{ "receita": "vazia" }"""),
            ("repetida.json", """{ "receita": "fazer_tochas", "passos": [ { "habilidade": "obter" } ] }"""),
            ("tochas.json", TorchesRecipe));

        var all = folder.All().ToDictionary(r => Path.GetFileName(r.Path));
        Assert.Contains("JSON inválido", all["lixo.json"].Error);
        Assert.Contains("falta \"habilidade\"", all["sem_habilidade.json"].Error);
        Assert.Contains("passos", all["sem_passos.json"].Error);
        Assert.Contains("outra receita já usa o nome", all["tochas.json"].Error ?? all["repetida.json"].Error);
        Assert.Throws<InvalidDataException>(() => all["sem_habilidade.json"].Build(null, "x#1"));

        var (controller, _, plans) = PlanTestKit.NewPlans(_log, recipes: folder);
        Assert.DoesNotContain(plans.Recipes, r => r.Name == "quebrada");
        var listed = controller.ListRecipes(forStudio: true).Single(r => r.Name == "quebrada");
        Assert.Equal(PlanRecipeSources.Json, listed.Source);
        Assert.NotNull(listed.Error);
        Assert.Throws<InvalidOperationException>(() => plans.BuildRecipe("quebrada"));
        Assert.Throws<KeyNotFoundException>(() => plans.BuildRecipe("nao_existe"));
    }

    [Fact]
    public async Task CodeAndJsonRecipes_JsonWins_AndRunEndToEnd()
    {
        var folder = WriteRecipes(("fazer_tochas.json", TorchesRecipe));
        var (controller, _, plans) = PlanTestKit.NewPlans(_log, recipes: folder);
        plans.RegisterRecipe("fazer_tochas", "versão em código", (_, _) => PlanTestKit.NewPlan(PlanTestKit.Step("codigo", "obter")));
        plans.RegisterRecipe("so_codigo", "só em código", (c, args) =>
            new Plan(string.Empty, $"Código {args.Get("n", 0)}", [PlanTestKit.Step("um", "obter")], string.Empty));
        plans.RegisterCondition("tem", (_, arg) => arg?.StartsWith("torch", StringComparison.Ordinal) == true);
        var calls = new List<string>();
        plans.RegisterSkill("obter", "obtém", (s, a, ct) =>
        {
            lock (calls)
            {
                calls.Add($"{s.Step.Id}:{a.Get("quantidade", 0)}");
            }

            return Task.FromResult(SkillResult.Ok());
        });
        plans.RegisterSkill("fabricar", "fabrica", PlanTestKit.Ok);

        // O Studio vê também a em código que a JSON substitui (a JSON antes).
        Assert.Equal(
            new[] { "fazer_tochas:json", "fazer_tochas:codigo", "so_codigo:codigo" },
            controller.ListRecipes(forStudio: true).Select(r => $"{r.Name}:{r.Source}"));

        var recipes = plans.Recipes;
        Assert.Equal(new[] { "fazer_tochas", "so_codigo" }, recipes.Select(r => r.Name));
        Assert.Equal(PlanRecipeSources.Json, recipes[0].Source);
        Assert.Equal(PlanRecipeSources.Code, recipes[1].Source);
        Assert.True(recipes[1].ReadOnly);

        var codePlan = plans.BuildRecipe("SO_CODIGO", ActionArgs.Of(("n", 2)));
        Assert.Equal("Código 2", codePlan.Goal);
        Assert.Equal("so_codigo", codePlan.Recipe);
        Assert.Equal(PlanOrigins.Recipe, codePlan.Origin);
        Assert.StartsWith("so_codigo#", codePlan.Id, StringComparison.Ordinal);

        var run = plans.StartRecipe("parceiro", "fazer_tochas", ActionArgs.Of(("quantidade", 6)), new PlanStartOptions(Order: "faz 6 tochas"));
        Assert.Equal(PlanStatus.Succeeded, await run.Completion.WaitAsync(PlanTestKit.Wait, Ct));
        Assert.Equal("Fazer 6 tochas", run.Plan.Goal);
        Assert.Equal(new[] { "carvao:6" }, calls); // a JSON venceu a de código
    }

    [Fact]
    public void JsonRecipes_ReloadWhenTheFileChanges()
    {
        var folder = WriteRecipes(("fazer_tochas.json", TorchesRecipe));
        Assert.Equal("Faz tochas com carvão e graveto", Assert.Single(folder.All()).Description);

        var path = Path.Combine(_root, "Planos", "fazer_tochas.json");
        File.WriteAllText(path, TorchesRecipe.Replace("Faz tochas com carvão e graveto", "Versão nova", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("Versão nova", Assert.Single(folder.All()).Description);

        TestUtil.WriteFile(_root, "Planos/sub/obter_madeira.json", """{ "receita": "obter_madeira", "passos": [ { "habilidade": "obter", "args": { "item": "log" } } ] }""");
        Assert.Equal(new[] { "fazer_tochas", "obter_madeira" }, folder.All().Select(r => r.Name).OrderBy(n => n));

        var readOnly = new PlanRecipeFolder(() => Path.Combine(_root, "Planos"), () => true);
        Assert.All(readOnly.All(), r => Assert.True(r.ToInfo().ReadOnly));
    }

    [Fact]
    public async Task History_KeepsTheLast50_InJsonLines()
    {
        var store = new PlanHistoryStore(Path.Combine(_root, ".state", PlanHistoryStore.FolderName), log: _log);
        var (_, _, plans) = PlanTestKit.NewPlans(_log, history: store);
        plans.RegisterSkill("ok", "ok", PlanTestKit.Ok);

        for (var i = 1; i <= PlanHistoryStore.DefaultLimit + 2; i++)
        {
            var run = plans.Start("parceiro", new Plan($"p{i}", $"Plano {i}", [PlanTestKit.Step("a", "ok")], PlanOrigins.Ai));
            await run.Completion.WaitAsync(PlanTestKit.Wait, Ct);
        }

        await store.FlushAsync().WaitAsync(PlanTestKit.Wait, Ct);
        Assert.Equal(Path.Combine(_root, ".state", "planos", "historico.jsonl"), store.HistoryPath);
        var lines = File.ReadAllLines(store.HistoryPath).Where(l => l.Length > 0).ToArray();
        Assert.Equal(50, lines.Length);

        var history = PlanHistoryStore.ReadHistory(store.HistoryPath, 100);
        Assert.Equal(50, history.Count);
        Assert.Equal("Plano 52", history[0].Plan.Goal); // mais nova primeiro
        Assert.Equal("Plano 3", history[^1].Plan.Goal);
        Assert.Equal("succeeded", history[0].Status);
        Assert.Equal("done", Assert.Single(history[0].History).Status);

        // Formato combinado com o front-end: camelCase e enums como texto.
        using var doc = JsonDocument.Parse(lines[^1]);
        var root = doc.RootElement;
        Assert.Equal("parceiro", root.GetProperty("agent").GetString());
        Assert.Equal("succeeded", root.GetProperty("status").GetString());
        Assert.Equal(1, root.GetProperty("currentIndex").GetInt32());
        Assert.Equal("Plano 52", root.GetProperty("plan").GetProperty("goal").GetString());
        Assert.Equal("ia", root.GetProperty("plan").GetProperty("origin").GetString());
        var step = root.GetProperty("history")[0];
        Assert.Equal("a", step.GetProperty("stepId").GetString());
        Assert.Equal("done", step.GetProperty("status").GetString());
        Assert.True(step.GetProperty("endedAt").GetInt64() >= step.GetProperty("startedAt").GetInt64());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("revisions").ValueKind);
    }

    [Fact]
    public async Task PlanCenter_Offline_ReadsTheDisk_AndLive_ShowsTheRunningStep()
    {
        var dir = Path.Combine(_root, "projeto");
        var project = ScriptProject.Create(dir, "Planos");
        TestUtil.WriteFile(dir, "Planos/fazer_tochas.json", TorchesRecipe);
        var store = new PlanHistoryStore(PlanHistoryStore.FolderFor(project.StateDirectory));
        var (controller, _, plans) = PlanTestKit.NewPlans(_log, store, PlanRecipeFolder.For(project));
        plans.RegisterSkill("ok", "ok", PlanTestKit.Ok);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        plans.RegisterSkill("segura", "espera o teste", async (s, a, ct) =>
        {
            s.Report("minerando 1/3", 1 / 3.0);
            await release.Task.WaitAsync(ct);
            return SkillResult.Ok();
        });

        var done = plans.Start("parceiro", PlanTestKit.NewPlan(PlanTestKit.Step("a", "ok")));
        await done.Completion.WaitAsync(PlanTestKit.Wait, Ct);
        await store.FlushAsync().WaitAsync(PlanTestKit.Wait, Ct);
        File.WriteAllText(
            Path.Combine(store.Folder, PlanHistoryStore.ReflectionsFileName),
            "{\"gatilho\":\"falha\",\"veredito\":\"seguir\"}\nlinha quebrada\n{\"gatilho\":\"parado\",\"veredito\":\"ajustar\"}\n");

        // Ao vivo: o passo rodando aparece no histórico como "running", com o andamento.
        var live = new PlanCenter(() => controller, store.Folder, PlanRecipeFolder.For(project));
        var running = plans.Start("jogador", PlanTestKit.NewPlan(PlanTestKit.Step("m", "segura"), PlanTestKit.Step("n", "ok")));
        Assert.True(await TestUtil.PollAsync(() => running.LastDetail is not null, PlanTestKit.Wait, Ct));
        var active = Assert.Single(live.Active());
        Assert.Equal("jogador", active.Agent);
        Assert.Equal("running", active.Status);
        var current = Assert.Single(active.History);
        Assert.Equal("running", current.Status);
        Assert.Equal("m", current.StepId);
        Assert.Equal("minerando 1/3", current.Detail);
        Assert.Null(current.EndedAt);
        Assert.True(live.IsLive);
        Assert.True(live.Cancel(active.RunId));
        Assert.Equal(PlanStatus.Cancelled, await running.Completion.WaitAsync(PlanTestKit.Wait, Ct));
        Assert.Equal("cancelado no Studio", running.EndReason);
        Assert.False(live.Cancel(active.RunId));

        // Parado: só o que está gravado.
        await store.FlushAsync().WaitAsync(PlanTestKit.Wait, Ct);
        var offline = PlanCenter.OpenOffline(dir);
        Assert.False(offline.IsLive);
        Assert.Empty(offline.Active());
        Assert.False(offline.Cancel(active.RunId));
        var history = offline.History(10);
        Assert.Equal(2, history.Count);
        Assert.Equal("cancelled", history[0].Status);
        Assert.Equal("succeeded", history[1].Status);
        var reflections = offline.Reflections(10);
        Assert.Equal(2, reflections.Count);
        Assert.Equal("parado", reflections[0].GetProperty("gatilho").GetString());
        var recipe = Assert.Single(offline.Recipes());
        Assert.Equal("fazer_tochas", recipe.Name);
        Assert.Equal(PlanRecipeSources.Json, recipe.Source);
        Assert.Equal(Path.GetFullPath(Path.Combine(dir, "Planos", "fazer_tochas.json")), recipe.Path);
        Assert.False(recipe.ReadOnly);
        release.TrySetResult();
    }

    private PlanRecipeFolder WriteRecipes(params (string Name, string Text)[] files)
    {
        foreach (var (name, text) in files)
        {
            TestUtil.WriteFile(_root, "Planos/" + name, text);
        }

        return new PlanRecipeFolder(() => Path.Combine(_root, "Planos"), () => false, _log);
    }
}
