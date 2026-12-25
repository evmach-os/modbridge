using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Protocolo 1.2 (CONTRACTS §14): parâmetros de entidade no SDK (conversões, <see cref="EntityState"/>,
/// <see cref="GameEvent"/>), no catálogo de eventos e nos exemplos do VRChat — sem bridge.
/// </summary>
public sealed class EntityParametersUnitTests
{
    /// <summary>
    /// Os projetos de exemplo do VRChat (<c>host/examples/vrchat</c>): 3 simples, 3 complexos — o 05 (assistente → Player
    /// IA, o anfitrião social) e o 06 (memória persistente) em duas versões, sem IA e com IA (sufixo <c>IA</c>,
    /// <c>"requiresAi": true</c>).
    /// </summary>
    internal static IReadOnlyList<string> VRChatExamples { get; } =
    [
        "01-Movimentacao",
        "02-Chatbox",
        "03-ReacoesDoAvatar",
        "04-GuiaVirtual",
        "05-AssistenteDeAvatar",
        "05-PlayerIA",
        "06-MemoriaDoAvatar",
        "06-MemoriaDoAvatarIA",
    ];

    /// <summary>Pasta dos exemplos do VRChat copiados para a saída do teste.</summary>
    internal static string VRChatExamplesDirectory => Path.Combine(AppContext.BaseDirectory, "examples", "vrchat");

    [Fact]
    public void Names_And_Catalog_KnowEntityParameters()
    {
        Assert.Equal("entity.parameters", CapabilityNames.EntityParameters);
        Assert.Contains(CapabilityNames.EntityParameters, CapabilityNames.Game);
        Assert.Contains(CapabilityNames.EntityParameters, CapabilityNames.All);
        Assert.Equal("entity.parameters_changed", EventTypes.EntityParametersChanged);
        Assert.Equal(1u, ProtocolInfo.Major);
        Assert.True(ProtocolInfo.Minor >= 2, $"o SDK deveria falar o protocolo 1.2 ou mais novo (fala 1.{ProtocolInfo.Minor})");

        var info = EventCatalog.Find(EventTypes.EntityParametersChanged);
        Assert.NotNull(info);
        Assert.Equal(CapabilityNames.EntityParameters, info.Capability);
        Assert.Equal(new[] { "changed", "avatar_id" }, info.DataKeys.ToArray());
        Assert.Null(info.Payload);
        Assert.True(EventCatalog.IsKnown("entity.parameters_changed"));
        Assert.True(EventCatalog.Matches("entity.*", EventTypes.EntityParametersChanged));

        Assert.Contains(
            EventCatalog.ForCapabilities([CapabilityNames.EntityParameters]),
            i => i.Type == EventTypes.EntityParametersChanged);
        Assert.DoesNotContain(
            EventCatalog.ForCapabilities([CapabilityNames.EventsEntity]),
            i => i.Type == EventTypes.EntityParametersChanged);
    }

    [Fact]
    public void Value_TryAs_ConvertsCommonTypes()
    {
        Assert.True(Value.From(true).TryAs<bool>(out var flag));
        Assert.True(flag);
        Assert.Equal(3, Value.From(3L).As(0));
        Assert.Equal(3L, Value.From(3).As(0L));
        Assert.Equal(2.5f, Value.From(2.5).As(0f));
        Assert.Equal(2.5, Value.From(2.5f).As(0.0));
        Assert.Equal("x", Value.From("x").As<string?>(null));
        Assert.True(Value.From(1L).As(false));
        Assert.Equal((int?)5, Value.From(5L).As<int?>(null));
        Assert.Equal(new Vec3(1, 2, 3), Value.From(new Vec3(1, 2, 3)).As<Vec3?>(null));
        Assert.Equal(DayOfWeek.Friday, Value.From("friday").As(DayOfWeek.Monday));
        Assert.Equal(DayOfWeek.Friday, Value.From(5L).As(DayOfWeek.Monday));

        // Não conversível ou vazio: padrão.
        Assert.Null(Value.From(true).As<Vec3?>(null));
        Assert.Equal(7, Value.From("abc").As(7));
        Assert.False(new Value().TryAs<int>(out _));
        Assert.Equal(int.MaxValue, Value.From(long.MaxValue).As(0));
    }

    [Fact]
    public void EntityState_ReadsParameters()
    {
        var entity = new EntityState { Ref = new EntityRef { Id = "jogador-1" } };
        entity.Parameters["VRCEmote"] = Value.From(3);
        entity.Parameters["Wave"] = Value.From(true);
        entity.Parameters["Altura"] = Value.From(1.75);
        entity.Extra["VelocityX"] = Value.From(0.5);

        Assert.True(entity.HasParameter("Wave"));
        Assert.False(entity.HasParameter("VelocityX")); // extra não é parâmetro ajustável
        Assert.False(entity.HasParameter(string.Empty));
        Assert.Equal(3, entity.GetParameter("VRCEmote", 0));
        Assert.True(entity.GetParameter("Wave", false));
        Assert.Equal(1.75, entity.GetParameter("Altura", 0.0));
        Assert.Equal(-1, entity.GetParameter("Nada", -1));
        Assert.True(entity.TryGetParameter<long>("VRCEmote", out var emote));
        Assert.Equal(3L, emote);
        Assert.False(entity.TryGetParameter<long>("Nada", out _));
        Assert.Null(entity.GetParameterValue("Nada"));
        Assert.Equal(Value.KindOneofCase.BoolValue, entity.GetParameterValue("Wave")!.KindCase);

        var clr = entity.GetParameters();
        Assert.Equal(3, clr.Count);
        Assert.Equal(3L, Assert.IsType<long>(clr["VRCEmote"]));
        Assert.True(Assert.IsType<bool>(clr["Wave"]));
        Assert.Equal(1.75, Assert.IsType<double>(clr["Altura"]));

        // Cópia: mexer no dicionário não muda a entidade (e vice-versa).
        entity.Parameters["Wave"] = Value.From(false);
        Assert.True((bool)clr["Wave"]!);
    }

    [Fact]
    public void GameEvent_ChangedParameters()
    {
        var changed = new ValueMap();
        changed.Fields["AFK"] = Value.From(true);
        changed.Fields["VRCEmote"] = Value.From(2);
        var raw = new Event
        {
            Type = EventTypes.EntityParametersChanged,
            Session = "vrchat-1",
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Source = new EntityRef { Id = "local" },
        };
        raw.Data["changed"] = new Value { MapValue = changed };
        raw.Data["avatar_id"] = Value.From("avtr_teste");
        var e = new GameEvent(raw);

        Assert.Equal(2, e.ChangedParameters.Count);
        Assert.True(e.HasChangedParameter("AFK"));
        Assert.False(e.HasChangedParameter("Wave"));
        Assert.True(e.TryGetChangedParameter<bool>("AFK", out var afk));
        Assert.True(afk);
        Assert.Equal(2, e.GetChangedParameter("VRCEmote", 0));
        Assert.Equal(0, e.GetChangedParameter("Wave", 0));
        Assert.Equal("avtr_teste", e.GetString("avatar_id"));
        Assert.Equal("local", e.SourceId);

        var other = new GameEvent(new Event { Type = EventTypes.EntityDied });
        Assert.Empty(other.ChangedParameters);
        Assert.False(other.HasChangedParameter("AFK"));
        Assert.False(other.TryGetChangedParameter<bool>("AFK", out _));

        // "changed" que não é mapa: ignorado.
        var odd = new Event { Type = EventTypes.EntityParametersChanged };
        odd.Data["changed"] = Value.From("AFK");
        Assert.Empty(new GameEvent(odd).ChangedParameters);
    }

    [Fact]
    public void EventTemplate_ForParametersChanged_MentionsHelpers_AndCompiles()
    {
        var source = ProjectTemplates.Create(ProjectTemplates.Event, "AoMudarParametros", EventTypes.EntityParametersChanged);

        Assert.Contains("[OnEvent(\"entity.parameters_changed\")]", source);
        Assert.Contains("e.ChangedParameters", source);
        Assert.Contains("entity.parameters", source);

        var result = new ScriptCompiler().CompileFiles([new ScriptSourceFile("AoMudarParametros.cs", source)]);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }

    [Fact]
    public void VRChatExamples_AllCompile_WithReadme()
    {
        var root = VRChatExamplesDirectory;
        Assert.True(Directory.Exists(root), $"exemplos do VRChat não copiados para {root}");
        Assert.Equal(
            VRChatExamples.OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            Directory.GetDirectories(root)
                .Where(ScriptProject.IsProject)
                .Select(d => Path.GetFileName(d))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray());

        var compiler = new ScriptCompiler();
        foreach (var name in VRChatExamples)
        {
            var dir = Path.Combine(root, name);
            Assert.True(ScriptProject.IsProject(dir), $"{name} não é um projeto");

            var readme = Path.Combine(dir, "LEIAME.md");
            Assert.True(File.Exists(readme), $"{name} sem LEIAME.md");
            var text = File.ReadAllText(readme);
            Assert.Contains("Compatível com outros jogos:", text);
            Assert.Contains("OSC", text);
            Assert.Contains("Capacidades", text);

            var project = ScriptProject.Load(dir);
            Assert.StartsWith("VRChat", project.Manifest.Name, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(project.Manifest.Description));

            var sources = project.GetSourceFiles().Select(p => new ScriptSourceFile(p, File.ReadAllText(p))).ToList();
            Assert.NotEmpty(sources);
            var result = compiler.CompileFiles(sources);
            Assert.True(result.Success, $"{name}:{Environment.NewLine}{string.Join(Environment.NewLine, result.Diagnostics)}");
        }
    }
}

/// <summary>Protocolo 1.2 contra o bridge real com o mock (sessão <c>mock-1</c>).</summary>
[Collection(BridgeCollection.Name)]
public sealed class EntityParametersTests
{
    private readonly BridgeFixture _bridge;

    public EntityParametersTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    public static TheoryData<string> VRChatExampleNames
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in EntityParametersUnitTests.VRChatExamples)
            {
                data.Add(name);
            }

            return data;
        }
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
    public async Task SetEntityParameters_UpdatesGetPlayers_AndRaisesParametersChanged()
    {
        var bridge = Bridge;
        var session = bridge.Session;
        Assert.SkipUnless(
            session.Capabilities.Has(CapabilityNames.EntityParameters),
            "a sessão do mock não declara entity.parameters (bridge sem o protocolo 1.2?).");

        var player = await session.Player.GetLocalAsync(Ct);
        var before = player.GetParameters();

        // Usa parâmetros que o mock já tenha (int e bool); sem eles, os nomes do exemplo do CONTRACTS §14.1.
        var intName = before.Where(kv => kv.Value is long).Select(kv => kv.Key).FirstOrDefault() ?? "VRCEmote";
        var boolName = before.Where(kv => kv.Value is bool).Select(kv => kv.Key).FirstOrDefault() ?? "Wave";
        var newInt = player.GetParameter(intName, 0L) == 3 ? 4L : 3L;
        var newBool = !player.GetParameter(boolName, false);

        var filter = new EventFilter { Session = session.Id, Types = [EventTypes.EntityParametersChanged] };
        await using var subscription = await bridge.Client.Events.OpenAsync(filter, Ct);
        try
        {
            var reply = await session.World.SetEntityParametersAsync(
                null,
                new Dictionary<string, object?> { [intName] = newInt, [boolName] = newBool },
                Ct);
            Assert.Equal(ResultCode.Ok, reply.Code);

            // GetPlayers mostra os valores novos em EntityState.parameters.
            EntityState? updated = null;
            var applied = await TestUtil.PollAsync(
                async () =>
                {
                    updated = await session.Player.GetAsync(player.Id, Ct);
                    return updated.GetParameter(intName, -1L) == newInt
                           && updated.GetParameter(boolName, !newBool) == newBool;
                },
                TimeSpan.FromSeconds(5),
                Ct);
            Assert.True(applied, $"GetPlayers não refletiu os parâmetros: {DescribeParameters(updated)}");

            // E o evento entity.parameters_changed traz o que mudou (source = o jogador).
            var seen = await ReadChangesAsync(subscription, [intName, boolName], TimeSpan.FromSeconds(5));
            Assert.True(seen.ContainsKey(intName), $"evento sem '{intName}' (vieram: {string.Join(", ", seen.Keys)})");
            Assert.True(seen.ContainsKey(boolName), $"evento sem '{boolName}' (vieram: {string.Join(", ", seen.Keys)})");
            Assert.Equal(newInt, seen[intName].Value.As(-1L));
            Assert.Equal(newBool, seen[boolName].Value.As(!newBool));
            Assert.Equal(player.Id, seen[intName].Source);
        }
        finally
        {
            // A fixture é compartilhada: devolve os valores de antes.
            var restore = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (before.TryGetValue(intName, out var oldInt) && oldInt is not null)
            {
                restore[intName] = oldInt;
            }

            if (before.TryGetValue(boolName, out var oldBool) && oldBool is not null)
            {
                restore[boolName] = oldBool;
            }

            if (restore.Count > 0)
            {
                try
                {
                    await session.World.SetEntityParametersAsync(null, restore, Ct);
                }
                catch (ModBridgeException)
                {
                }
            }
        }
    }

    [Fact]
    public async Task SetEntityParameter_TypedOverload_ReachesTheGame()
    {
        var session = Bridge.Session;
        Assert.SkipUnless(
            session.Capabilities.Has(CapabilityNames.EntityParameters),
            "a sessão do mock não declara entity.parameters (bridge sem o protocolo 1.2?).");

        var player = await session.Player.GetLocalAsync(Ct);
        var name = player.GetParameters().Where(kv => kv.Value is long).Select(kv => kv.Key).FirstOrDefault() ?? "VRCEmote";
        var old = player.GetParameter(name, 0L);
        var value = old == 5 ? 6 : 5;

        try
        {
            await session.World.SetEntityParameterAsync(name, value, ct: Ct);
            var applied = await TestUtil.PollAsync(
                async () => (await session.Player.GetAsync(player.Id, Ct)).GetParameter(name, -1) == value,
                TimeSpan.FromSeconds(5),
                Ct);
            Assert.True(applied, $"'{name}' não virou {value}");
        }
        finally
        {
            try
            {
                await session.World.SetEntityParametersAsync(player.Id, name, old, Ct);
            }
            catch (ModBridgeException)
            {
            }
        }
    }

    [Fact]
    public async Task SetEntityParameters_BadArguments_FailBeforeReachingTheBridge()
    {
        var world = Bridge.Session.World;

        await Assert.ThrowsAsync<ArgumentException>(
            () => world.SetEntityParametersAsync(null, new Dictionary<string, object?>(), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => world.SetEntityParametersAsync(null, " ", 1, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => world.SetEntityParametersAsync(null, "VRCEmote", null, Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => world.SetEntityParametersAsync(null, (IReadOnlyDictionary<string, object?>)null!, Ct));
    }

    [Theory]
    [MemberData(nameof(VRChatExampleNames))]
    public async Task VRChatExample_BuildsAndRunsAgainstMock_WithoutErrors(string name)
    {
        var bridge = Bridge;
        var source = Path.Combine(EntityParametersUnitTests.VRChatExamplesDirectory, name);
        Assert.True(ScriptProject.IsProject(source), $"exemplo não copiado para {source}");
        var dir = TestUtil.NewTempDirectory("vrchat-" + name);
        TestUtil.CopyDirectory(source, dir);
        var log = new CapturingLog("vrchat-" + name);
        var errors = new List<string>();

        // A versão "com IA" roda sem o motor-llm (endereço num pipe que não existe): o cérebro cai nas frases prontas,
        // como nos exemplos de ia/ (ExamplesAiTests). A coleção do bridge roda em série, então trocar o global é seguro.
        var usesAi = name.EndsWith("IA", StringComparison.Ordinal);
        var previousMotor = ModBridge.Ai.AiMotors.DefaultAddress;
        if (usesAi)
        {
            ModBridge.Ai.AiMotors.DefaultAddress = "pipe://mb-sem-motor-" + Guid.NewGuid().ToString("N");
        }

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

            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            var kinds = build.Components.Select(c => c.Kind).ToHashSet(StringComparer.Ordinal);
            foreach (var expected in ExpectedKinds(name))
            {
                Assert.Contains(expected, kinds);
            }

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);

            // "Executar ação" sem argumentos em todas as ações síncronas (precisam funcionar só com os padrões).
            await Task.Delay(1500, Ct);
            foreach (var action in host.ListActions().Where(a => a.Kind == "sync"))
            {
                await host.RunActionAsync(action.Name, null, Ct);
            }

            await Task.Delay(2500, Ct);
            run.Cancel();
            await ticks;
            await pump;
            await host.StopAsync(Ct);

            Assert.True(
                host.ErrorCount == 0,
                $"{name}: {host.ErrorCount} erro(s) de script{Environment.NewLine}{string.Join(Environment.NewLine, errors)}"
                + $"{Environment.NewLine}{string.Join(Environment.NewLine, log.Errors)}");

            // 06 (memória): a pasta é nova, então a memória começa vazia e esta é a sessão nº 1 (SessionKeeper).
            if (name.StartsWith("06-", StringComparison.Ordinal))
            {
                Assert.True(
                    log.Contains("sessão nº 1 começou"),
                    $"{name}: a sessão do diário não abriu{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}");
            }
        }
        finally
        {
            if (usesAi)
            {
                ModBridge.Ai.AiMotors.DefaultAddress = previousMotor;
            }

            TestUtil.TryDelete(dir);
        }
    }

    // ------------------------------------------------------------------ ajudantes

    private static string[] ExpectedKinds(string example) => example switch
    {
        "01-Movimentacao" => ["main"],
        "02-Chatbox" => ["main", "sync-action"],
        "03-ReacoesDoAvatar" => ["event", "connection"],
        "04-GuiaVirtual" => ["connection", "async-action", "sync-action", "event"],
        "05-AssistenteDeAvatar" => ["main", "event", "async-action", "connection"],
        "05-PlayerIA" => ["main", "connection", "event", "sync-action", "async-action", "brain"],
        "06-MemoriaDoAvatar" => ["main", "connection", "event", "sync-action", "async-action"],
        "06-MemoriaDoAvatarIA" => ["main", "connection", "event", "sync-action", "async-action", "brain"],
        _ => [],
    };

    private static string DescribeParameters(EntityState? entity) =>
        entity is null
            ? "(sem jogador)"
            : string.Join(", ", entity.Parameters.Select(kv => $"{kv.Key}={kv.Value.Describe()}"));

    /// <summary>Lê eventos <c>entity.parameters_changed</c> até ver todos os nomes ou o tempo acabar.</summary>
    private static async Task<Dictionary<string, (Value Value, string Source)>> ReadChangesAsync(
        EventSubscription subscription,
        IReadOnlyCollection<string> names,
        TimeSpan timeout)
    {
        var seen = new Dictionary<string, (Value Value, string Source)>(StringComparer.Ordinal);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(timeout);
        try
        {
            await foreach (var e in subscription.ReadAllAsync(cts.Token))
            {
                if (!e.Is(EventTypes.EntityParametersChanged))
                {
                    continue;
                }

                foreach (var kv in e.ChangedParameters)
                {
                    seen[kv.Key] = (kv.Value, e.SourceId);
                }

                if (names.All(seen.ContainsKey))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            // Tempo esgotado: devolve o que viu.
        }

        return seen;
    }
}
