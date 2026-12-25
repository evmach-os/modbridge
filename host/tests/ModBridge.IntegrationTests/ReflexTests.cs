using System.Collections.Concurrent;
using System.Text.Json;
using ModBridge.Memory;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Núcleo do aprendizado (APRENDIZADO-3-NIVEIS §4.6–§4.8, §6 "modbridge (sem motor)"): bom senso, recompensas, crédito
/// causal, exploração, perigo crítico, reprocessar, pontos de restauração, persistência e ajustes do manifesto.
/// </summary>
public sealed class ReflexLearningCoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
    private static readonly string[] Actions = ["atacar", "recuar", "nada"];

    private readonly string _root = TestUtil.NewTempDirectory("aprendizado");
    private readonly CapturingLog _log = new("aprendizado", echo: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => TestUtil.TryDelete(_root);

    [Fact]
    public void Folder_Attribute_Kinds_AndTemplate()
    {
        var kinds = ScriptProject.StandardFolders.Select(f => f.Kind).ToList();
        Assert.Contains(ScriptProject.StandardFolders, f => f is { RelativePath: "Reflexos", Kind: "reflexes", DisplayName: "Reflexos" });
        Assert.Equal(kinds.IndexOf("brains") + 1, kinds.IndexOf("reflexes"));

        var attribute = new ReflexAttribute("parceiro-combate");
        Assert.Equal(150, attribute.TickMs);
        Assert.Null(attribute.Task);
        Assert.Equal("reflex", ProjectComponentKinds.Reflex);
        Assert.Contains(ProjectTemplates.Reflex, ProjectTemplates.Kinds);
        Assert.Equal("Reflexos", ProjectTemplates.FolderFor(ProjectTemplates.Reflex));
        Assert.Contains(": ReflexBrain<Guarda.Sentido>", ProjectTemplates.Create(ProjectTemplates.Reflex, "Guarda"), StringComparison.Ordinal);
    }

    [Fact]
    public void Prior_WinsAtTheStart()
    {
        var learning = NewLearning();

        var choice = learning.Decide(Query(critical: true));

        Assert.Equal("recuar", choice.Action);
        Assert.Equal(2, choice.Scores["recuar"], 6);
        Assert.Equal(0, choice.Scores["atacar"], 6);
        Assert.False(choice.Explored);
    }

    [Fact]
    public void Rewards_ChangeTheChoice()
    {
        var learning = NewLearning();
        var at = T0;
        var changed = false;
        for (var i = 0; i < 15 && !changed; i++)
        {
            learning.Record(Decision("recuar", at));
            Assert.True(learning.Occur("levei_dano", 6, null, "zumbi", at.AddMilliseconds(200)));
            learning.CloseDue(at.AddSeconds(11));
            at = at.AddSeconds(20);
            changed = learning.Decide(Query(critical: true)).Action != "recuar";
        }

        Assert.True(changed, "recompensas negativas não mudaram a escolha");
        Assert.True(Cell(learning, "recuar").Count > 0);
        Assert.True(Cell(learning, "recuar").Weight < 2);
    }

    [Fact]
    public void CausalCredit_GoesToTheDecisionThatTargetedTheEntity()
    {
        var learning = NewLearning();
        learning.Record(Decision("atacar", T0, target: "enderman-812"));
        learning.Record(Decision("recuar", T0.AddSeconds(4)));

        // 8 s depois, o enderman #812 bate (Source = eu, Target = #812).
        Assert.True(learning.Occur("levei_dano", 6, ["parceiro-1", "enderman-812"], "enderman", T0.AddSeconds(8)));

        var decisions = learning.Decisions(10, null);
        var attack = decisions.Single(d => d.Action == "atacar").Total;
        var retreat = decisions.Single(d => d.Action == "recuar").Total;
        Assert.True(attack < 0 && retreat < 0, $"atacar {attack}, recuar {retreat}");
        Assert.True(Math.Abs(attack) > Math.Abs(retreat), $"o crédito foi para a decisão errada (atacar {attack}, recuar {retreat})");
        Assert.Equal(-6, attack + retreat, 6);
    }

    [Fact]
    public void Epsilon_FallsWithExperience_AndTrainingExploresMore()
    {
        Assert.Equal(0.2, LinearLearningModel.Epsilon(0, training: false), 6);
        Assert.Equal(0.1, LinearLearningModel.Epsilon(3, training: false), 6);
        Assert.Equal(0.02, LinearLearningModel.Epsilon(10_000, training: false), 6);
        Assert.True(LinearLearningModel.Epsilon(10, false) > LinearLearningModel.Epsilon(100, false));
        Assert.Equal(0.6, LinearLearningModel.Epsilon(0, training: true), 6);
        Assert.Equal(0.1, LinearLearningModel.Epsilon(10_000, training: true), 6);
        Assert.Equal(0.2, LinearLearningModel.Alpha(0), 6);
        Assert.Equal(0.02, LinearLearningModel.Alpha(100_000), 6);
    }

    [Fact]
    public void CriticalDanger_NeverExplores_OtherwiseExploresAmongPlausible()
    {
        var model = new LinearLearningModel
        {
            Config = new LearningConfig { Priors = new Dictionary<string, double> { ["ameaca=creeper|recuar"] = 1 } },
        };
        var random = new Random(7);
        var critical = new LearningQuery(["ameaca=creeper"], "k", Actions, Critical: true, Training: true, AllowExplore: true);
        for (var i = 0; i < 500; i++)
        {
            Assert.False(model.Decide(critical, random).Explored);
        }

        var calm = critical with { Critical = false };
        var explored = Enumerable.Range(0, 500).Select(_ => model.Decide(calm, random)).Where(c => c.Explored).ToList();
        Assert.NotEmpty(explored);
        Assert.All(explored, c => Assert.NotEqual("recuar", c.Action));
    }

    [Fact]
    public async Task Reprocess_RecomputesRewards_AndRelearnsTheWeights()
    {
        var learning = NewLearning();
        var at = T0;
        for (var i = 0; i < 5; i++)
        {
            learning.Record(Decision("recuar", at));
            learning.Occur("levei_dano", 4, null, null, at.AddMilliseconds(100));
            learning.CloseDue(at.AddSeconds(11));
            at = at.AddSeconds(20);
        }

        var before = Cell(learning, "recuar").Weight!.Value;
        Assert.True(before < 2);

        // O "dano" passa a valer +1 por ponto: reprocessar troca o sinal das recompensas e reaprende do bom senso.
        learning.SetImpact("levei_dano", value: 1, windowS: null, halfLifeS: null, enabled: null, reset: false);
        var result = await learning.ReprocessAsync(Ct);

        Assert.Equal(5, result.Decisions);
        Assert.Equal(0, result.MotorSent);
        Assert.True(Cell(learning, "recuar").Weight > 2, $"antes {before}, depois {Cell(learning, "recuar").Weight}");
        Assert.All(learning.Decisions(10, null), d => Assert.True(d.Total > 0));
    }

    [Fact]
    public async Task Snapshot_Restore_BringsTheWeightsBack()
    {
        var learning = NewLearning(LearningStores.Open(_root, "combate", MemoryStorage.Json));
        Learn(learning, "recuar", amount: 3, times: 3);
        var saved = Cell(learning, "recuar").Weight;
        var id = await learning.CreateSnapshotAsync("antes do treino", Ct);

        Learn(learning, "recuar", amount: 10, times: 5, start: T0.AddMinutes(10));
        Assert.NotEqual(saved, Cell(learning, "recuar").Weight);

        await learning.RestoreSnapshotAsync(id, Ct);

        Assert.Equal(saved!.Value, Cell(learning, "recuar").Weight!.Value, 6);
        var snapshot = Assert.Single(learning.Snapshots());
        Assert.Equal("antes do treino", snapshot.Label);
        Assert.False(snapshot.IncludesMotor);
        Assert.True(learning.DeleteSnapshot(id));
        Assert.Empty(learning.Snapshots());
    }

    [Theory]
    [InlineData(MemoryStorage.Json)]
    [InlineData(MemoryStorage.Sqlite)]
    public async Task Persistence_SurvivesReopening(MemoryStorage storage)
    {
        var first = NewLearning(LearningStores.Open(_root, "combate", storage));
        Learn(first, "recuar", amount: 3, times: 4);
        var weight = Cell(first, "recuar").Weight;
        first.Save();
        var exported = Path.Combine(_root, "combate.aprendizado");
        await first.ExportAsync(exported, Ct);

        var again = new ReflexLearning("combate", LearningStores.Open(_root, "combate", storage), null, _log);
        again.Load();

        Assert.Equal(weight!.Value, Cell(again, "recuar").Weight!.Value, 6);
        Assert.Equal(4, again.Decisions(100, null).Count);
        Assert.Contains("combate", LearningStores.ListNames(_root));

        // Importar num reflexo vazio traz o modelo e o histórico.
        var fresh = NewLearning(LearningStores.Open(Path.Combine(_root, "outro"), "combate", storage));
        await fresh.ImportAsync(exported, Ct);
        Assert.Equal(weight.Value, Cell(fresh, "recuar").Weight!.Value, 6);
        Assert.Equal(4, fresh.Decisions(100, null).Count);
    }

    [Fact]
    public void ManifestSettings_KeepOtherKeys_AndForbiddenLocksBlockTheAction()
    {
        var manifest = Path.Combine(_root, ScriptProject.ManifestFileName);
        File.WriteAllText(manifest, """{ "formatVersion": 1, "name": "x", "nativeRef": "parceiro-ia", "optionValues": { "nome": "Nova" } }""");
        var learning = new ReflexLearning("combate", null, manifest, _log);
        learning.ApplyDefinition(Definition(Damage()));

        learning.SetWeight("ameaca", "creeper", "atacar", -1e6, lockIt: true, unlock: false, forbid: false);
        learning.SetPrior("ameaca", "creeper", "recuar", 3, reset: false);
        learning.SetImpact("levei_dano", value: -2, windowS: 5, halfLifeS: null, enabled: null, reset: false);
        learning.SetTraining(true);

        using (var doc = JsonDocument.Parse(File.ReadAllText(manifest)))
        {
            var root = doc.RootElement;
            Assert.Equal("parceiro-ia", root.GetProperty("nativeRef").GetString());
            Assert.Equal("Nova", root.GetProperty("optionValues").GetProperty("nome").GetString());
            var section = root.GetProperty("learning").GetProperty("combate");
            Assert.Equal("-inf", section.GetProperty("locks").GetProperty("ameaca=creeper|atacar").GetString());
            Assert.Equal(3, section.GetProperty("priors").GetProperty("ameaca=creeper|recuar").GetDouble());
            Assert.Equal(-2, section.GetProperty("impacts").GetProperty("levei_dano").GetProperty("value").GetDouble());
            Assert.True(section.GetProperty("training").GetBoolean());
        }

        var cell = Cell(learning, "atacar");
        Assert.True(cell.Forbidden);
        Assert.Equal(ReflexLearning.ForbiddenValue, cell.LockValue);
        var choice = learning.Decide(Query(critical: false, explore: true));
        Assert.True(double.IsNegativeInfinity(choice.Scores["atacar"]));
        Assert.NotEqual("atacar", choice.Action);
        Assert.True(learning.Training);
        Assert.Equal(-2, learning.Impacts().Single(i => i.Id == "levei_dano").Value);
        Assert.Equal(3, learning.Priors().Priors.Single(p => p.Action == "recuar").Weight);

        // Destravar volta ao normal; os ajustes valem para uma instância nova (lidos do manifesto).
        learning.SetWeight("ameaca", "creeper", "atacar", null, lockIt: false, unlock: true, forbid: false);
        Assert.False(Cell(learning, "atacar").Locked);
        var reopened = new ReflexLearning("combate", null, manifest, _log);
        reopened.ApplyDefinition(Definition(Damage()));
        Assert.True(reopened.Training);
    }

    // ------------------------------------------------------------------ ajudantes

    private ReflexLearning NewLearning(ILearningStore? store = null)
    {
        var learning = new ReflexLearning("combate", store, null, _log);
        learning.ApplyDefinition(Definition(Damage()));
        return learning;
    }

    private static LearningDefinitionInfo Definition(params LearningImpactData[] impacts) => new()
    {
        Task = "teste/projeto/combate",
        Actions = [new LearningActionData("atacar", "ataca"), new LearningActionData("recuar", "recua"), new LearningActionData("nada", "nada")],
        Features = [new LearningFeatureData("ameaca", "ameaça", LearningFeatureKinds.Category)],
        Impacts = [.. impacts],
        Priors = [new PriorDefinition("ameaca", "creeper", "recuar", 2)],
    };

    /// <summary>"eu levo dano": −1 por ponto, janela 10 s, meia-vida 3 s, causal.</summary>
    private static LearningImpactData Damage() =>
        new("levei_dano", "eu levo dano", LearningImpactKinds.Event, "teste", -1, PerAmount: true, Max: null, WindowS: 10, HalfLifeS: 3, Causal: true);

    private static LearningQuery Query(bool critical, bool explore = false) =>
        new(["ameaca=creeper"], "ameaca=creeper", Actions, critical, Training: false, AllowExplore: explore);

    private static LearningDecisionRecord Decision(string action, DateTimeOffset at, string? target = null) => new()
    {
        At = at,
        Level = 1,
        Action = action,
        Key = "ameaca=creeper",
        Features = [new LearningNamedValue("ameaca", "creeper")],
        Target = target,
    };

    private static void Learn(ReflexLearning learning, string action, double amount, int times, DateTimeOffset? start = null)
    {
        var at = start ?? T0;
        for (var i = 0; i < times; i++)
        {
            learning.Record(Decision(action, at));
            learning.Occur("levei_dano", amount, null, null, at.AddMilliseconds(100));
            learning.CloseDue(at.AddSeconds(11));
            at = at.AddSeconds(20);
        }
    }

    private static LearningWeightCell Cell(ReflexLearning learning, string action) =>
        learning.Weights().Rows.Single(r => r.Feature == "ameaca" && r.Value == "creeper").Cells.Single(c => c.Action == action);
}

/// <summary>
/// Reflexos no <see cref="ProjectHost"/> contra o bridge com o mock (§6): descoberta, aprender com eventos de dano,
/// hot reload, persistência e o árbitro com um nível 2 falso (prazo, atraso → <c>executada=false</c>, tática,
/// <c>Force</c>, <c>Resultado</c> com as partes, nível 1 aprendendo ao observar o 2, motor indisponível → só o 1).
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class ReflexHostTests
{
    private readonly BridgeFixture _bridge;

    public ReflexHostTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reflex_LearnsFromDamageEvents_KeepsItOnReload_AndPersists()
    {
        var bridge = Bridge;
        var dir = NewProject("aprende");
        var log = new CapturingLog("reflexo-aprende", echo: false);
        try
        {
            TestUtil.WriteFile(dir, "Reflexos/Teste.cs", ReflexScript("aprende"));
            await using (var host = NewHost(bridge, dir, log))
            {
                var build = await host.StartAsync(Ct);
                Assert.True(build.Success, Describe(build));
                Assert.Contains(build.Components, c => c.Kind == ProjectComponentKinds.Reflex && c.Name == "aprende");
                Assert.Equal(new[] { "aprende" }, host.ListReflexes());
                Assert.True(await TestUtil.PollAsync(() => log.Contains("acao:atacar"), TimeSpan.FromSeconds(10), Ct), Summary(log));

                // Leva dano enquanto ataca: aprende a fugir.
                var learned = await TestUtil.PollAsync(
                    async () =>
                    {
                        host.DispatchEvent(Damage(bridge.Session.Id));
                        await Task.Delay(100, Ct);
                        return log.Contains("acao:fugir");
                    },
                    TimeSpan.FromSeconds(20),
                    Ct,
                    TimeSpan.FromMilliseconds(100));
                Assert.True(learned, Summary(log));

                var center = host.Learning!;
                Assert.True(Weight(center, "aprende", "atacar") < Weight(center, "aprende", "fugir"));
                Assert.Contains(center.Decisions("aprende", 500), d => d.Rewards.Any(r => r.Impact == "levei_dano"));
                var summary = Assert.Single(center.List());
                Assert.Equal("aprende", summary.Name);
                Assert.True(summary.Running);
                Assert.Null(summary.Level2);

                // Hot reload: o aprendizado continua.
                Assert.True((await host.ReloadAsync(Ct)).Success);
                Assert.True(Weight(host.Learning!, "aprende", "atacar") < Weight(host.Learning!, "aprende", "fugir"));
                await host.StopAsync(Ct);
            }

            Assert.True(File.Exists(Path.Combine(dir, ".state", "aprendizado", "aprende", "modelo.json")));
            Assert.True(File.Exists(Path.Combine(dir, ".state", "aprendizado", "aprende", "historico.jsonl")));

            // Parado: o Studio lê o que está gravado.
            await using (var offline = LearningCenter.OpenOffline(dir))
            {
                Assert.Equal("nenhum", offline.Now("aprende").DecidedBy);
                Assert.True(Weight(offline, "aprende", "atacar") < Weight(offline, "aprende", "fugir"));
            }

            // De novo: já começa fugindo.
            var again = new CapturingLog("reflexo-aprende-2", echo: false);
            await using (var host = NewHost(bridge, dir, again))
            {
                Assert.True((await host.StartAsync(Ct)).Success);
                Assert.True(await TestUtil.PollAsync(() => again.Contains("acao:"), TimeSpan.FromSeconds(10), Ct), Summary(again));
                await Task.Delay(500, Ct);
                Assert.True(again.Contains("acao:fugir"), Summary(again));
                Assert.False(again.Contains("acao:atacar"), Summary(again));
            }
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task Level2_TacticInTime_ReportsTheResult_AndLevel1LearnsByWatching()
    {
        var bridge = Bridge;
        var dir = NewProject("tatica");
        var log = new CapturingLog("reflexo-tatica", echo: false);
        var chooser = new FakeChooser { Answer = "fugir" };
        try
        {
            TestUtil.WriteFile(dir, "Reflexos/Teste.cs", ReflexScript("tatica",
                "r.Choose(c => c.Motor().Deadline(TimeSpan.FromMilliseconds(400)).Tactic(TimeSpan.FromSeconds(30)));"));
            await using var host = NewHost(bridge, dir, log, chooser);
            Assert.True((await host.StartAsync(Ct)).Success);

            // O bom senso escolheria atacar; a tática do motor (fugir) vale.
            Assert.True(await TestUtil.PollAsync(() => log.Contains("acao:fugir"), TimeSpan.FromSeconds(10), Ct), Summary(log));
            var request = Assert.Single(chooser.Requests);
            Assert.EndsWith("/tatica", request.Task, StringComparison.Ordinal);
            Assert.Equal(ReflexExploration.Off, request.Exploration);
            Assert.Contains("ameaça: zumbi", request.Situation, StringComparison.Ordinal);
            Assert.Equal(new[] { "atacar", "fugir", "nada" }, request.Options.Select(o => o.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
            Assert.Equal("motor", host.Learning!.Now("tatica").DecidedBy);

            // A decisão fecha (janela de 1 s): Resultado final executado, e o nível 1 aprende com ela.
            Assert.True(await TestUtil.PollAsync(() => chooser.Reports.Any(r => r is { Id: "d-1", Final: true, Executed: true }), TimeSpan.FromSeconds(10), Ct));
            Assert.True(await TestUtil.PollAsync(() => Count(host.Learning!, "tatica", "fugir") > 0, TimeSpan.FromSeconds(10), Ct));
            Assert.Contains(host.Learning!.Decisions("tatica", 100), d => d is { Level: 2, Action: "fugir", Executed: true });

            var level2 = Assert.Single(host.Learning!.List()).Level2;
            Assert.NotNull(level2);
            Assert.True(level2.Available);
            Assert.Equal(1, level2.Calls);
            Assert.Equal(100, level2.OnTimePct);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task Level2_LateChoice_IsIgnored_AndReportedAsNotExecuted()
    {
        var bridge = Bridge;
        var dir = NewProject("atrasado");
        var log = new CapturingLog("reflexo-atrasado", echo: false);
        var chooser = new FakeChooser { Answer = "fugir", Delay = TimeSpan.FromMilliseconds(700) };
        try
        {
            TestUtil.WriteFile(dir, "Reflexos/Teste.cs", ReflexScript("atrasado",
                "r.Choose(c => c.Motor().Deadline(TimeSpan.FromMilliseconds(100)));"));
            await using var host = NewHost(bridge, dir, log, chooser);
            Assert.True((await host.StartAsync(Ct)).Success);

            Assert.True(await TestUtil.PollAsync(() => chooser.Reports.Any(r => r is { Executed: false, Final: true }), TimeSpan.FromSeconds(10), Ct));
            Assert.True(log.Contains("acao:atacar"));
            Assert.False(log.Contains("acao:fugir"), Summary(log));
            Assert.Contains(host.Learning!.Decisions("atrasado", 100), d => d is { Level: 2, Executed: false });
            Assert.Equal(0, Assert.Single(host.Learning!.List()).Level2!.OnTimePct);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task Force_GoesOverTheTactic()
    {
        var bridge = Bridge;
        var dir = NewProject("emergencia");
        var flag = Path.Combine(dir, "perigo.txt");
        var log = new CapturingLog("reflexo-emergencia", echo: false);
        var chooser = new FakeChooser { Answer = "atacar" };
        try
        {
            TestUtil.WriteFile(dir, "Reflexos/Teste.cs", ReflexScript(
                "emergencia",
                "r.Choose(c => c.Motor().Tactic(TimeSpan.FromSeconds(30)));\n        r.Force(\"fugir\").When(s => s.Perigo).Because(\"teste\");",
                "new Sentido { Perigo = System.IO.File.Exists(@\"" + flag + "\") }"));
            await using var host = NewHost(bridge, dir, log, chooser);
            Assert.True((await host.StartAsync(Ct)).Success);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("acao:atacar") && chooser.Requests.Count > 0, TimeSpan.FromSeconds(10), Ct));

            File.WriteAllText(flag, "!");
            Assert.True(await TestUtil.PollAsync(() => log.Contains("acao:fugir"), TimeSpan.FromSeconds(10), Ct), Summary(log));
            Assert.Equal("emergencia", host.Learning!.Now("emergencia").DecidedBy);
            Assert.Contains(host.Learning!.Decisions("emergencia", 100), d => d is { Level: 0, Action: "fugir" });
            Assert.Contains(host.Learning!.Priors("emergencia").Rules, r => r is { Kind: "emergencia", Action: "fugir", Description: "teste" });
            Assert.True(host.ListReflexes().Count == 1);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    [Fact]
    public async Task MotorUnavailable_OnlyLevel1()
    {
        var bridge = Bridge;
        var dir = NewProject("sem-motor");
        var log = new CapturingLog("reflexo-sem-motor", echo: false);
        var chooser = new FakeChooser { Available = false, Answer = "fugir" };
        try
        {
            TestUtil.WriteFile(dir, "Reflexos/Teste.cs", ReflexScript("sem-motor", "r.Choose(c => c.Motor());"));
            await using var host = NewHost(bridge, dir, log, chooser);
            Assert.True((await host.StartAsync(Ct)).Success);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("acao:atacar"), TimeSpan.FromSeconds(10), Ct));
            await Task.Delay(500, Ct);

            Assert.Empty(chooser.Requests);
            Assert.False(log.Contains("acao:fugir"));
            var level2 = Assert.Single(host.Learning!.List()).Level2;
            Assert.NotNull(level2);
            Assert.False(level2.Available);
            Assert.Equal("reflexo", host.Learning!.Now("sem-motor").DecidedBy);
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    // ------------------------------------------------------------------ ajudantes

    /// <summary>
    /// Reflexo de teste: sempre percebe um zumbi; bom senso atacar 1 &gt; fugir 0,5; "eu levo dano" = −5 (janela 1 s);
    /// perigo crítico sempre (sem exploração: determinístico). Cada ação escreve <c>acao:&lt;nome&gt;</c> no log.
    /// </summary>
    private static string ReflexScript(string name, string extra = "", string sense = "new Sentido()") => $$"""
        public sealed class Sentido
        {
            public string Id { get; init; } = "eu";

            public string Ameaca { get; init; } = "zumbi";

            public bool Perigo { get; init; }
        }

        [Reflex("{{name}}", TickMs = 50)]
        public sealed class Teste : ReflexBrain<Sentido>
        {
            protected override void Configure(ReflexBuilder<Sentido> r, ScriptContext ctx)
            {
                r.Perception(Perception<Sentido>.Create((c, ct) => Task.FromResult<Sentido?>({{sense}})));
                r.Subject(s => s.Id);
                r.Category("ameaca", s => s.Ameaca, "ameaça");
                r.Critical(s => true);
                r.Action("atacar", "ataca a ameaça").Duration(TimeSpan.FromMilliseconds(100))
                    .Run((c, s, ct) => { c.Log.Info("acao:atacar"); return Task.CompletedTask; });
                r.Action("fugir", "foge da ameaça").Duration(TimeSpan.FromMilliseconds(100))
                    .Run((c, s, ct) => { c.Log.Info("acao:fugir"); return Task.CompletedTask; });
                r.Impact("levei_dano", "eu levo dano").On(EventTypes.EntityDamaged).Victim(Who.Self).Value(-5)
                    .Window(TimeSpan.FromSeconds(1)).HalfLife(TimeSpan.FromSeconds(1));
                r.Prior("ameaca=zumbi", "atacar", 1);
                r.Prior("ameaca=zumbi", "fugir", 0.5);
                {{extra}}
            }
        }
        """;

    private static string NewProject(string name)
    {
        var dir = TestUtil.NewTempDirectory("reflexo-" + name);
        ScriptProject.Create(dir, name);
        return dir;
    }

    private static ProjectHost NewHost(BridgeFixture bridge, string dir, CapturingLog log, IReflexChooser? chooser = null) =>
        new(bridge.Client, bridge.Session, new ProjectHostOptions
        {
            ProjectDirectory = dir,
            WatchForChanges = false,
            PersistState = false,
            Log = log,
            ReflexChooser = chooser,
        });

    private static GameEvent Damage(string session) =>
        new(new Event
        {
            Type = EventTypes.EntityDamaged,
            Session = session,
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Source = new EntityRef { Id = "eu" },
            Target = new EntityRef { Id = "zumbi-1" },
        });

    private static double Weight(LearningCenter center, string reflex, string action) =>
        center.Weights(reflex).Rows.Single(r => r.Feature == "ameaca" && r.Value == "zumbi").Cells.Single(c => c.Action == action).Weight ?? double.NaN;

    private static long Count(LearningCenter center, string reflex, string action) =>
        center.Weights(reflex).Rows.FirstOrDefault(r => r.Feature == "ameaca" && r.Value == "zumbi")?.Cells.Single(c => c.Action == action).Count ?? 0;

    private static string Describe(ProjectBuildResult build) =>
        $"v{build.Version} sucesso={build.Success}{Environment.NewLine}{string.Join(Environment.NewLine, build.Diagnostics)}";

    private static string Summary(CapturingLog log) => string.Join(Environment.NewLine, log.Messages.TakeLast(40));

    /// <summary>Nível 2 falso: responde a mesma opção (com atraso opcional) e guarda pedidos e resultados.</summary>
    private sealed class FakeChooser : IReflexChooser
    {
        private int _next;

        public bool Available { get; init; } = true;

        public string Answer { get; init; } = "nada";

        public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(20);

        public ConcurrentQueue<ReflexChoiceRequest> Requests { get; } = new();

        public ConcurrentQueue<(string Id, double Reward, bool Final, bool Executed, IReadOnlyList<ReflexRewardPart> Parts)> Reports { get; } = new();

        public bool IsAvailable(string? model) => Available;

        public async Task<ReflexChoice?> ChooseAsync(ReflexChoiceRequest request, CancellationToken ct)
        {
            Requests.Enqueue(request);
            var id = "d-" + Interlocked.Increment(ref _next);
            await Task.Delay(Delay, CancellationToken.None);
            var probabilities = request.Options.ToDictionary(o => o.Name, o => o.Name == Answer ? 0.8 : 0.1);
            return new ReflexChoice(id, Answer, false, probabilities, probabilities, 3, 1, 5, Late: false);
        }

        public void Report(string decisionId, double reward, bool final, bool executed, IReadOnlyList<ReflexRewardPart> parts, string? note) =>
            Reports.Enqueue((decisionId, reward, final, executed, parts));

        public Task ReprocessAsync(string? model, string task, IReadOnlyList<ReflexReprocessItem> items, CancellationToken ct) => Task.CompletedTask;

        public Task<byte[]?> ExportAsync(string? model, string task, CancellationToken ct) => Task.FromResult<byte[]?>([1, 2, 3]);

        public Task ImportAsync(string? model, string task, byte[] data, CancellationToken ct) => Task.CompletedTask;

        public Task ResetAsync(string? model, string task, CancellationToken ct) => Task.CompletedTask;
    }
}
