using System.Text.Json;
using System.Text.RegularExpressions;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Exemplos de IA local (<c>host/examples/ia/</c>, IA-CONTRACTS §9) sem bridge: a lista, a compilação, o manifesto
/// (seção <c>ai</c>) e as regras do grupo (cérebros em <c>Cerebros/</c>, perfis e eventos conhecidos, LEIAME).
/// </summary>
public sealed class ExamplesAiUnitTests
{
    /// <summary>Os exemplos do grupo <c>ia</c>, em ordem.</summary>
    public static IReadOnlyList<string> IaExamples { get; } =
    [
        "01-OQueEstouVendo",
        "02-NpcQueConversa",
        "03-ReacaoAoPerigo",
        "04-CompanheiroComCerebro",
        "05-ConselhoDeIAs",
    ];

    /// <summary>Os exemplos com cérebro (<c>Cerebros/</c>).</summary>
    public static IReadOnlyList<string> BrainExamples { get; } = ["04-CompanheiroComCerebro", "05-ConselhoDeIAs"];

    /// <summary>Pasta <c>examples/ia</c> na saída do teste.</summary>
    public static string IaExamplesDirectory => Path.Combine(TestUtil.ExamplesDirectory, "ia");

    public static TheoryData<string> IaExampleNames
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in IaExamples)
            {
                data.Add(name);
            }

            return data;
        }
    }

    [Fact]
    public void IaExamples_AreAllListed_AndTestedSeparately()
    {
        Assert.True(Directory.Exists(IaExamplesDirectory), $"exemplos de IA não copiados para {IaExamplesDirectory}");
        var discovered = TestUtil.DiscoverExampleProjects(["ia"]);
        Assert.Equal(IaExamples.Select(n => "ia/" + n).ToArray(), discovered.ToArray());

        // ia/ tem esta suíte (com e sem motor); as teorias genéricas não rodam esses exemplos.
        Assert.Contains("ia", TestUtil.SeparatelyTestedExampleGroups);
        Assert.DoesNotContain("ia", TestUtil.ExampleGroups);
        Assert.DoesNotContain(TestUtil.AllExampleProjects(), e => e.StartsWith("ia/", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(IaExampleNames))]
    public void IaExample_CompilesWithoutErrorsOrWarnings(string name)
    {
        var dir = Path.Combine(IaExamplesDirectory, name);
        Assert.True(ScriptProject.IsProject(dir), $"{name} não é um projeto (não foi copiado para {dir}?)");
        var project = ScriptProject.Load(dir);
        Assert.False(string.IsNullOrWhiteSpace(project.Manifest.Name));
        var sources = project.GetSourceFiles().Select(p => new ScriptSourceFile(p, File.ReadAllText(p))).ToList();
        Assert.NotEmpty(sources);

        var result = new ScriptCompiler().CompileFiles(sources);
        var diagnostics = $"{name}:{Environment.NewLine}{string.Join(Environment.NewLine, result.Diagnostics)}";
        Assert.True(result.Success, diagnostics);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error);

        // Material de ensino: nem aviso do compilador.
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Warning);
    }

    [Theory]
    [MemberData(nameof(IaExampleNames))]
    public void IaExample_ManifestHasTheTwoProfiles(string name)
    {
        var dir = Path.Combine(IaExamplesDirectory, name);

        // JSON cru: seção "ai" presente e SEM endereço fixo (os testes trocam o motor por AiMotors.DefaultAddress).
        using (var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, ScriptProject.ManifestFileName))))
        {
            Assert.True(json.RootElement.TryGetProperty("ai", out var ai), $"{name}: manifesto sem a seção \"ai\"");
            Assert.True(
                !ai.TryGetProperty("address", out var address) || address.ValueKind == JsonValueKind.Null,
                $"{name}: a seção \"ai\" não deve fixar \"address\"");
        }

        var settings = ScriptProject.Load(dir).Manifest.Ai;
        Assert.Null(settings.Address);
        Assert.True(settings.Profiles.ContainsKey(settings.DefaultProfile), $"{name}: perfil padrão \"{settings.DefaultProfile}\" não existe");

        Assert.True(settings.Profiles.TryGetValue("visao", out var vision), $"{name}: sem o perfil \"visao\"");
        Assert.Equal("gemma-4-E2B-it", vision.Model);
        Assert.Equal("gpu:0", vision.Device);
        Assert.True(vision.Preload, $"{name}: o perfil \"visao\" deve ter preload");

        Assert.True(settings.Profiles.TryGetValue("rapido", out var fast), $"{name}: sem o perfil \"rapido\"");
        Assert.Equal("Qwen3.5-0.8B", fast.Model);
        Assert.Equal("gpu:1", fast.Device);
        Assert.Equal(new[] { "visao" }, fast.Fallback.ToArray());
    }

    [Theory]
    [MemberData(nameof(IaExampleNames))]
    public void IaExample_FollowsTheGroupRules(string name)
    {
        var dir = Path.Combine(IaExamplesDirectory, name);
        var readme = File.ReadAllText(Path.Combine(dir, "LEIAME.md"));
        Assert.Contains("Compatível com outros jogos:", readme, StringComparison.Ordinal);
        Assert.Contains("Sem o motor-llm:", readme, StringComparison.Ordinal);
        Assert.Contains("Perfis:", readme, StringComparison.Ordinal);
        Assert.Contains("Capacidades:", readme, StringComparison.Ordinal);

        var project = ScriptProject.Load(dir);
        var profiles = project.Manifest.Ai.Profiles.Keys.Append("padrao").ToHashSet(StringComparer.Ordinal);
        var brains = 0;
        foreach (var file in project.GetSourceFiles())
        {
            var relative = Path.GetRelativePath(dir, file).Replace(Path.DirectorySeparatorChar, '/');
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("TODO" + "(", text, StringComparison.Ordinal); // separado: o lint do CI leria a tag aqui

            // MB0007/MB0006: cérebro só em Cerebros/ e sempre com [Brain].
            if (Regex.IsMatch(text, @"class\s+\w+\s*:\s*Brain\b"))
            {
                brains++;
                Assert.StartsWith("Cerebros/", relative, StringComparison.Ordinal);
                Assert.Contains("[Brain(", text, StringComparison.Ordinal);
            }

            // MB0008: todo perfil citado com literal existe no manifesto.
            foreach (var profile in ProfileLiterals(text))
            {
                Assert.True(profiles.Contains(profile), $"{name}/{relative}: perfil de IA desconhecido \"{profile}\"");
            }

            // MB0009: WakeOn só com eventos do catálogo.
            foreach (Match wake in Regex.Matches(text, @"WakeOn\s*=\s*\[([^\]]*)\]"))
            {
                foreach (Match type in Regex.Matches(wake.Groups[1].Value, "\"([^\"]+)\""))
                {
                    Assert.True(EventCatalog.IsKnown(type.Groups[1].Value), $"{name}/{relative}: WakeOn com evento desconhecido \"{type.Groups[1].Value}\"");
                }
            }
        }

        Assert.Equal(BrainExamples.Contains(name) ? 1 : 0, brains);
    }

    /// <summary>Perfis citados com literal: <c>ctx.Ai("x")</c>, <c>Profile = "x"</c>, <c>.Profile("x")</c>, votações.</summary>
    private static IEnumerable<string> ProfileLiterals(string text)
    {
        foreach (var pattern in new[] { @"\.Ai\(\s*""([^""]+)""\s*\)", @"\bProfile\s*=\s*""([^""]+)""", @"\.Profile\(\s*""([^""]+)""\s*\)" })
        {
            foreach (Match m in Regex.Matches(text, pattern))
            {
                yield return m.Groups[1].Value;
            }
        }

        foreach (var pattern in new[] { @"\.Vote\(([^)]*)\)", @"VoteAsync<[^>]+>\(\s*\[([^\]]*)\]" })
        {
            foreach (Match m in Regex.Matches(text, pattern))
            {
                foreach (Match literal in Regex.Matches(m.Groups[1].Value, "\"([^\"]+)\""))
                {
                    yield return literal.Groups[1].Value;
                }
            }
        }
    }
}

/// <summary>
/// Os exemplos de IA local rodando contra o bridge com o mock (IA-CONTRACTS §7 e §9): sem o motor-llm (endereço
/// num pipe que não existe) e com o <see cref="FakeMotor"/>. Ficam na coleção do bridge — em série com os outros
/// testes dele — porque <see cref="ModBridge.Ai.AiMotors.DefaultAddress"/> é global do processo; cada teste restaura
/// o valor anterior.
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class ExamplesAiTests
{
    private const string FakeText = "Tudo calmo por aqui.";

    private readonly BridgeFixture _bridge;

    public ExamplesAiTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    public static TheoryData<string> IaExampleNames => ExamplesAiUnitTests.IaExampleNames;

    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(IaExampleNames))]
    public async Task IaExample_RunsAgainstMock_WithoutMotor(string name)
    {
        var bridge = Bridge;
        var previous = ModBridge.Ai.AiMotors.DefaultAddress;
        ModBridge.Ai.AiMotors.DefaultAddress = "pipe://mb-sem-motor-" + Guid.NewGuid().ToString("N");
        try
        {
            var run = await RunExampleAsync(bridge, name, withMotor: false);
            foreach (var text in ExpectedLogs(name, withMotor: false))
            {
                Assert.True(run.Logged(text), $"{name} (sem motor): log sem \"{text}\"{Environment.NewLine}{run.Messages}");
            }

            if (name == "02-NpcQueConversa")
            {
                // O NPC mais perto responde a 1ª frase pronta (ou ninguém está a até 12 m: no mock eles andam).
                Assert.True(
                    run.Logged(": Hm? Fala mais devagar, viajante.") || run.Logged("ninguém a até"),
                    $"{name} (sem motor): o NPC não respondeu{Environment.NewLine}{run.Messages}");
            }

            if (ExamplesAiUnitTests.BrainExamples.Contains(name))
            {
                // Sem motor os ciclos continuam (caem no Fallback); erro de ciclo já é conferido em RunExampleAsync.
                Assert.NotEmpty(run.Cycles);
            }
        }
        finally
        {
            ModBridge.Ai.AiMotors.DefaultAddress = previous;
        }
    }

    [Theory]
    [MemberData(nameof(IaExampleNames))]
    public async Task IaExample_RunsAgainstMock_WithFakeMotor(string name)
    {
        var bridge = Bridge;
        var previous = ModBridge.Ai.AiMotors.DefaultAddress;
        await using var motor = await FakeMotor.StartAsync();

        // Texto para as perguntas livres; "{}" para as decisões tipadas (campos ausentes = valores padrão).
        motor.Responder = request => new FakeReply(string.IsNullOrEmpty(request.JsonSchema) ? FakeText : "{}");
        ModBridge.Ai.AiMotors.DefaultAddress = motor.AddressText;
        try
        {
            var run = await RunExampleAsync(bridge, name, withMotor: true);
            foreach (var text in ExpectedLogs(name, withMotor: true))
            {
                Assert.True(run.Logged(text), $"{name} (FakeMotor): log sem \"{text}\"{Environment.NewLine}{run.Messages}");
            }

            if (name == "02-NpcQueConversa")
            {
                // No 02 o pedido depende de haver um NPC a até 12 m (no mock eles andam).
                Assert.True(
                    run.Logged(": " + FakeText) || run.Logged("ninguém a até"),
                    $"{name} (FakeMotor): o NPC não respondeu{Environment.NewLine}{run.Messages}");
            }
            else
            {
                Assert.NotEmpty(motor.Requests);
            }

            if (name == "05-ConselhoDeIAs")
            {
                Assert.Contains(motor.Requests, r => !string.IsNullOrEmpty(r.JsonSchema));
            }

            if (ExamplesAiUnitTests.BrainExamples.Contains(name))
            {
                Assert.Contains(run.Cycles, c => c.Outcome is "acted" or "dryRun");
            }
        }
        finally
        {
            ModBridge.Ai.AiMotors.DefaultAddress = previous;
        }
    }

    // ------------------------------------------------------------------ ajudantes

    /// <summary>
    /// Copia o exemplo, roda contra o mock, manda eventos sintéticos (chat, dano no jogador, interação com o
    /// companheiro), executa todas as ações sem argumentos e para. Falha se houver erro de script ou de ciclo.
    /// </summary>
    private static async Task<ExampleRun> RunExampleAsync(BridgeFixture bridge, string name, bool withMotor)
    {
        var source = Path.Combine(ExamplesAiUnitTests.IaExamplesDirectory, name);
        Assert.True(ScriptProject.IsProject(source), $"exemplo não copiado para {source}");
        var dir = TestUtil.NewTempDirectory("ia-" + name);
        TestUtil.CopyDirectory(source, dir);
        var log = new CapturingLog(name);
        var errors = new List<string>();
        var cycles = new List<BrainCycleInfo>();
        try
        {
            await using var host = new ProjectHost(bridge.Client, bridge.Session, new ProjectHostOptions
            {
                ProjectDirectory = dir,
                WatchForChanges = false,
                PersistState = false,
                Log = log,
            });
            host.ScriptError += (_, e) =>
            {
                lock (errors)
                {
                    errors.Add($"{e.Script} {e.Phase}: {e.ExceptionType}: {e.Message}");
                }
            };
            host.BrainCycleCompleted += (_, c) =>
            {
                lock (cycles)
                {
                    cycles.Add(c);
                }
            };

            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            Assert.DoesNotContain(build.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error);
            var kinds = build.Components.Select(c => c.Kind).Distinct().ToHashSet();
            foreach (var expected in ExpectedKinds(name))
            {
                Assert.Contains(expected, kinds);
            }

            if (ExamplesAiUnitTests.BrainExamples.Contains(name))
            {
                Assert.Single(host.ListBrains());
            }

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);
            await Task.Delay(1500, Ct);
            if (ExamplesAiUnitTests.BrainExamples.Contains(name))
            {
                // O cérebro só escuta eventos depois de ligado (ele espera o OnStart dos outros componentes): no CI, mais
                // lento, eventos mandados antes disso se perdiam. Espera o 1º ciclo (o de início).
                Assert.True(
                    await TestUtil.PollAsync(() => { lock (cycles) { return cycles.Count > 0; } }, TimeSpan.FromSeconds(20), Ct),
                    $"{name}: o cérebro não completou o ciclo de início");
            }

            // Eventos sintéticos: exercitam handlers e WakeOn dos cérebros mesmo sem nada acontecer no mock.
            foreach (var e in await SyntheticEventsAsync(bridge))
            {
                host.DispatchEvent(e);
            }

            // Todas as ações, sem argumentos (precisam funcionar só com os padrões, com e sem motor).
            foreach (var action in host.ListActions().OrderBy(a => a.Name, StringComparer.Ordinal))
            {
                await host.RunActionAsync(action.Name, null, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
            }

            // Tempo para os ciclos e as respostas (o motor ausente falha na hora; o FakeMotor responde na hora).
            await Task.Delay(2500, Ct);
            var result = new ExampleRun(log, cycles);
            foreach (var text in ExpectedLogs(name, withMotor))
            {
                await TestUtil.PollAsync(() => log.Contains(text), TimeSpan.FromSeconds(8), Ct);
            }

            run.Cancel();
            await ticks;
            await pump;
            await host.StopAsync(Ct);

            Assert.True(
                host.ErrorCount == 0,
                $"{name}: {host.ErrorCount} erro(s) de script{Environment.NewLine}{string.Join(Environment.NewLine, errors)}"
                + $"{Environment.NewLine}{string.Join(Environment.NewLine, log.Errors)}");
            lock (cycles)
            {
                Assert.DoesNotContain(cycles, c => c.Outcome == "error");
            }

            return result;
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    /// <summary>Chat do jogador, dano no jogador (o zumbi bateu) e interação com o companheiro (a Lia, se houver).</summary>
    private static async Task<IReadOnlyList<GameEvent>> SyntheticEventsAsync(BridgeFixture bridge)
    {
        var session = bridge.Session;
        var player = (await session.Player.GetLocalAsync(Ct)).Id;
        var companions = await session.Companions.ListAsync(Ct);
        var companion = companions.FirstOrDefault(c => c.Name == "Lia")?.Id ?? "mock-npc-1";
        return
        [
            NewEvent(EventTypes.PlayerChat, session.Id, player, null, ("message", "Oi! Tudo bem por aí?")),
            NewEvent(EventTypes.EntityDamaged, session.Id, player, "mock-npc-4", ("amount", 3.0), ("cause", "mob")),
            NewEvent(EventTypes.CompanionInteract, session.Id, player, companion, ("hand", "main"), ("item", ""), ("sneaking", false)),
        ];
    }

    private static GameEvent NewEvent(string type, string session, string source, string? target, params (string Key, object? Value)[] data)
    {
        var raw = new Event
        {
            Type = type,
            Session = session,
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Source = new EntityRef { Id = source },
        };
        if (target is not null)
        {
            raw.Target = new EntityRef { Id = target };
        }

        foreach (var (key, value) in data)
        {
            raw.Data[key] = Value.From(value);
        }

        return new GameEvent(raw);
    }

    private static string[] ExpectedKinds(string example) => example switch
    {
        "01-OQueEstouVendo" => ["main", "async-action"],
        "02-NpcQueConversa" => ["event", "sync-action"],
        "03-ReacaoAoPerigo" => ["event"],
        "04-CompanheiroComCerebro" => ["main", "brain", "sync-action"],
        "05-ConselhoDeIAs" => ["brain", "sync-action", "async-action"],
        _ => [],
    };

    /// <summary>O que cada exemplo escreve no log: a degradação sem motor e a resposta com o FakeMotor.</summary>
    private static string[] ExpectedLogs(string example, bool withMotor) => (example, withMotor) switch
    {
        ("01-OQueEstouVendo", false) => ["motor-llm fechado", "a IA local não respondeu"],
        ("01-OQueEstouVendo", true) => ["IA local pronta", "IA: " + FakeText],
        ("03-ReacaoAoPerigo", false) => ["reação nº 1", "regra:"],
        ("03-ReacaoAoPerigo", true) => ["reação nº 1", "Fugir"],
        ("04-CompanheiroComCerebro", false) => ["memória da Lia em", "Lia: Tô aqui com você!"],
        ("04-CompanheiroComCerebro", true) => ["memória da Lia em", "Lia: " + FakeText],
        ("05-ConselhoDeIAs", false) => ["piloto ligado só registrando", "o conselho não respondeu"],
        ("05-ConselhoDeIAs", true) => ["piloto ligado só registrando", "o conselho decidiu: Andar"],
        _ => [],
    };

    /// <summary>O que sobrou de uma execução: o log e os ciclos dos cérebros.</summary>
    private sealed class ExampleRun(CapturingLog log, List<BrainCycleInfo> cycles)
    {
        public IReadOnlyList<BrainCycleInfo> Cycles
        {
            get
            {
                lock (cycles)
                {
                    return [.. cycles];
                }
            }
        }

        public string Messages => string.Join(Environment.NewLine, log.Messages);

        public bool Logged(string text) => log.Contains(text);
    }
}
