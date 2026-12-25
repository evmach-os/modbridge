using System.Collections.Concurrent;
using System.Reflection;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Protocolo 1.7 (CONTRACTS §20) sem bridge: versão, nomes, a capacidade de cada ação, o catálogo de eventos, a
/// leitura das respostas e a validação dos argumentos do piloto automático (antes de chamar o bridge).
/// </summary>
public sealed class PlayerTasksUnitTests
{
    [Fact]
    public void ProtocolInfo_IsProtocol17()
    {
        Assert.Equal(1u, ProtocolInfo.Major);
        Assert.True(ProtocolInfo.Minor >= 7, $"o SDK deveria falar o protocolo 1.7 ou mais novo (fala 1.{ProtocolInfo.Minor})");
    }

    [Fact]
    public void Names_KnowTheAutopilotCapabilitiesAndEvents()
    {
        Assert.Equal("player.autopilot", CapabilityNames.PlayerAutopilot);
        Assert.Equal("player.tasks", CapabilityNames.PlayerTasks);
        foreach (var cap in new[] { CapabilityNames.PlayerAutopilot, CapabilityNames.PlayerTasks })
        {
            Assert.Contains(cap, CapabilityNames.Game);
            Assert.Contains(cap, CapabilityNames.All);
            Assert.DoesNotContain(cap, CapabilityNames.Bridge);
        }

        Assert.Equal("player.task_progress", EventTypes.PlayerTaskProgress);
        Assert.Equal("player.task_finished", EventTypes.PlayerTaskFinished);
        Assert.Equal(
            new[] { "path", "walk", "mine_block", "place", "eat", "collect", "craft", "smelt", "scan", "stop" },
            new[]
            {
                PlayerTaskActions.Path, PlayerTaskActions.Walk, PlayerTaskActions.MineBlock, PlayerTaskActions.Place,
                PlayerTaskActions.Eat, PlayerTaskActions.Collect, PlayerTaskActions.Craft, PlayerTaskActions.Smelt,
                PlayerTaskActions.Scan, PlayerTaskActions.Stop,
            });
        Assert.Equal(new[] { "walk", "mine_block", "collect", "eat" }, PlayerTaskActions.Long.ToArray());
        Assert.Equal(new[] { "up", "down", "north", "south", "east", "west" }, PlaceFaces.All.ToArray());
    }

    [Fact]
    public void CapabilityFor_PicksTheSideOfEachAction()
    {
        static PlayerTaskRequest Req(Action<PlayerTaskRequest> set)
        {
            var r = new PlayerTaskRequest();
            set(r);
            return r;
        }

        foreach (var r in new[]
                 {
                     Req(r => r.Walk = new PlayerWalk()), Req(r => r.MineBlock = new PlayerMineBlock()),
                     Req(r => r.Place = new PlayerPlace()), Req(r => r.Eat = new PlayerEat()),
                     Req(r => r.Collect = new PlayerCollect()),
                 })
        {
            Assert.Equal("player.autopilot", PlayerApi.CapabilityFor(r));
        }

        foreach (var r in new[]
                 {
                     Req(r => r.Path = new PlayerPath()), Req(r => r.Craft = new CompanionCraft()),
                     Req(r => r.Smelt = new PlayerSmelt()),
                 })
        {
            Assert.Equal("player.tasks", PlayerApi.CapabilityFor(r));
        }

        // Protocolo 1.8: scan saiu do jogo (o host lê os blocos e procura: ModBridge.Voxels.VoxelScanner).
        Assert.Equal(CapabilityNames.Retired, PlayerApi.CapabilityFor(Req(r => r.Scan = new PlayerScan())));

        // stop aceita qualquer uma das duas; o rótulo é player.autopilot.
        Assert.Equal("player.autopilot", PlayerApi.CapabilityFor(Req(r => r.Stop = new PlayerStop())));
        Assert.Equal("player.autopilot", PlayerApi.CapabilityFor(Req(_ => { })));
        Assert.Throws<ArgumentNullException>(() => PlayerApi.CapabilityFor(null!));
    }

    [Fact]
    public void EventCatalog_KnowsThePlayerTaskEvents()
    {
        var expected = new (string Type, string[] Keys)[]
        {
            (EventTypes.PlayerTaskProgress, new[] { "action", "step", "detail", "progress" }),
            (EventTypes.PlayerTaskFinished, new[] { "action", "success", "reason" }),
        };
        foreach (var (type, keys) in expected)
        {
            var info = EventCatalog.Find(type);
            Assert.NotNull(info);
            Assert.Equal(CapabilityNames.PlayerAutopilot, info.Capability);
            foreach (var key in keys)
            {
                Assert.Contains(key, info.DataKeys);
            }

            Assert.Equal("o jogador", info.Source);
            Assert.Null(info.Payload);
            Assert.False(string.IsNullOrWhiteSpace(info.Description));
            Assert.True(EventCatalog.Matches("player.*", type));
            Assert.False(EventCatalog.Matches("entity.*", type));
            Assert.Contains(EventCatalog.ForCapabilities([CapabilityNames.PlayerAutopilot]), i => i.Type == type);
            Assert.DoesNotContain(EventCatalog.ForCapabilities([CapabilityNames.EventsEntity]), i => i.Type == type);
        }
    }

    [Fact]
    public void Replies_AreReadIntoResults()
    {
        var path = new CommandReply();
        path.Data["points"] = Value.From(new object[] { new Vec3(1, 64, 2), new Vec3(3, 64, 2), new Vec3(3, 64, 5) });
        path.Data["reachable"] = Value.From(true);
        path.Data["length"] = Value.From(7.5);
        path.Data["needs_build"] = Value.From(false);
        path.Data["dig"] = Value.From(new object[] { new Vec3(10, 64, 0) });
        var p = path.ToPathResult();
        Assert.Equal(3, p.Points.Count); // três pontos, nunca a lista lida como um vetor de 3 números
        Assert.Equal(new Vec3(3, 64, 5), p.Points[2]);
        Assert.True(p.Reachable);
        Assert.Equal(7.5, p.Length);
        Assert.False(p.NeedsBuild);
        Assert.Single(p.Dig);
        Assert.Empty(p.Build);
        Assert.Equal("", p.Reason);

        var unreachable = new CommandReply();
        unreachable.Data["reachable"] = Value.From(false);
        unreachable.Data["reason"] = Value.From("no_path");
        var u = unreachable.ToPathResult();
        Assert.False(u.Reachable);
        Assert.Empty(u.Points);
        Assert.Equal(PlayerTaskReasons.NoPath, u.Reason);

        var craft = new CommandReply();
        craft.Data["success"] = Value.From(false);
        craft.Data["crafted"] = Value.From("");
        craft.Data["missing"] = Value.From(new[] { "minecraft:crafting_table x1" });
        craft.Data["reason"] = Value.From("missing_materials");
        var c = craft.ToCraftResult();
        Assert.False(c.Success);
        Assert.Equal(new[] { "minecraft:crafting_table x1" }, c.Missing.ToArray());
        Assert.Equal(PlayerTaskReasons.MissingMaterials, c.Reason);

        var made = new CommandReply();
        made.Data["crafted"] = Value.From("minecraft:iron_ingot x3");
        made.Data["count"] = Value.From(3);
        var m = made.ToCraftResult();
        Assert.True(m.Success); // sem "success": deu se veio crafted
        Assert.Equal(3, m.Count);
    }

    [Fact]
    public async Task Sdk_ValidatesArguments_BeforeCallingTheBridge()
    {
        // Sessão sem bridge (o pipe não existe): os erros de argumento saem antes de qualquer chamada.
        var player = OfflinePlayerSessions.Create(CapabilityNames.PlayerAutopilot, CapabilityNames.PlayerTasks).Player;
        var ct = TestContext.Current.CancellationToken;
        var nan = new Vec3(double.NaN, 64, 0);

        await Assert.ThrowsAsync<ArgumentNullException>(() => player.PathAsync(null!, ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => player.PathAsync(nan, ct: ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => player.WalkAsync(null!, ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => player.WalkAsync([], ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => player.WalkAsync([new Vec3(1, 64, 1), nan], ct: ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => player.WalkAsync([new Vec3(1, 64, 1), null!], ct: ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => player.MineBlockAsync(null!, ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => player.PlaceAsync(new Vec3(1, 64, 1), " ", ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => player.PlaceAsync(new Vec3(1, 64, 1), "minecraft:dirt", "diagonal", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => player.CraftAsync("", ct: ct));
        await Assert.ThrowsAsync<ArgumentException>(() => player.SmeltAsync("  ", ct: ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => player.TaskAsync(null!, ct));
        Assert.True(player.CanStopTasks);
        Assert.False(OfflinePlayerSessions.Create(CapabilityNames.PlayerMovement).Player.CanStopTasks);
    }
}

/// <summary>
/// Protocolo 1.7 contra um bridge PRÓPRIO com o mock (fixture de classe): <c>path</c> → <c>walk</c> com
/// <c>player.task_progress</c>/<c>player.task_finished</c>, <c>scan</c>, <c>craft</c> sem material e <c>stop</c>. O mock
/// simula de forma simples (grade plana, poucas receitas): os testes conferem o contrato (formato das respostas e dos
/// eventos), não o resultado exato. Pulam se o mock não declarar as capacidades do 1.7.
/// </summary>
public sealed class PlayerTasksTests : IClassFixture<BridgeFixture>
{
    private readonly BridgeFixture _bridge;

    public PlayerTasksTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sessão do mock; pula sem bridge ou sem as capacidades do protocolo 1.7.</summary>
    private GameSession TaskSession
    {
        get
        {
            _bridge.SkipIfUnavailable();
            var session = _bridge.Session;
            Assert.SkipUnless(
                session.Capabilities.HasAll(
                    CapabilityNames.PlayerAutopilot,
                    CapabilityNames.PlayerTasks,
                    CapabilityNames.PlayerQuery),
                "a sessão do mock não declara player.autopilot/player.tasks (bridge sem o protocolo 1.7?).");
            return session;
        }
    }

    [Fact]
    public async Task PathThenWalk_ReportsProgress_ThenFinishes()
    {
        var session = TaskSession;
        var player = session.Player;
        await using var events = await PlayerTaskEvents.OpenAsync(_bridge, session);
        try
        {
            var me = await player.GetLocalAsync(Ct);
            var from = me.Position ?? Vec3.Zero;
            // Um ponto livre perto, longe do paredão do mock (x = 10).
            var target = new Vec3(Math.Floor(from.X) - 3.5, from.Y, Math.Floor(from.Z) - 2.5);

            var path = (await player.PathAsync(target, ct: Ct)).ToPathResult();
            Assert.True(path.Reachable, $"o mock deveria achar caminho até {target.Format(1)} (reason: {path.Reason})");
            Assert.NotEmpty(path.Points);
            Assert.True(path.Length > 0);

            var started = await player.WalkAsync(path.Points, sprint: true, ct: Ct);
            Assert.Equal(ResultCode.Ok, started.Code);

            var progress = await events.NextAsync(
                e => e.Is(EventTypes.PlayerTaskProgress) && e.GetString("action") == PlayerTaskActions.Walk,
                "o walk deveria informar o andamento (player.task_progress)");
            Assert.False(string.IsNullOrEmpty(progress.GetString("step")), "task_progress traz step");
            if (progress.GetDouble("progress") is { } value)
            {
                Assert.InRange(value, 0, 1);
            }

            var finished = await events.NextAsync(
                e => IsFinished(e, PlayerTaskActions.Walk),
                "o walk deveria terminar (player.task_finished)");
            Assert.NotNull(finished.GetBool("success"));
            if (finished.GetBool("success") == true)
            {
                var at = finished.GetVec3("position");
                Assert.NotNull(at);
                Assert.True(Math.Abs(at.X - target.X) < 1.5 && Math.Abs(at.Z - target.Z) < 1.5, $"chegou em {at.Format(1)}");
            }
            else
            {
                Assert.False(string.IsNullOrEmpty(finished.GetString("reason")), "falha traz reason");
            }
        }
        finally
        {
            await QuietlyAsync(() => player.StopTasksAsync(CancellationToken.None));
        }
    }

    [Fact]
    public async Task Craft_WithoutMaterials_SaysWhatIsMissing()
    {
        var player = TaskSession.Player;
        // O jogador do mock começa sem madeira: a resposta é OK, com success = false e o que falta.
        var reply = await player.CraftAsync("minecraft:stone_pickaxe", ct: Ct);
        Assert.Equal(ResultCode.Ok, reply.Code);
        var craft = reply.ToCraftResult();
        Assert.False(craft.Success);
        Assert.Equal(PlayerTaskReasons.MissingMaterials, craft.Reason);
        Assert.NotEmpty(craft.Missing);

        var unknown = (await player.CraftAsync("minecraft:receita_que_nao_existe", ct: Ct)).ToCraftResult();
        Assert.Equal(PlayerTaskReasons.UnknownRecipe, unknown.Reason);
    }

    [Fact]
    public async Task Stop_EndsTheCurrentAction()
    {
        var session = TaskSession;
        var player = session.Player;
        await using var events = await PlayerTaskEvents.OpenAsync(_bridge, session);
        var me = await player.GetLocalAsync(Ct);
        var from = me.Position ?? Vec3.Zero;
        await player.WalkAsync([new Vec3(from.X - 20, from.Y, from.Z + 20)], ct: Ct);

        var stop = await player.StopTasksAsync(Ct);
        Assert.Equal(PlayerTaskActions.Walk, stop.Data["stopped"].AsString());
        var finished = await events.NextAsync(e => IsFinished(e, PlayerTaskActions.Walk), "o stop deveria terminar o walk");
        Assert.Equal(PlayerTaskReasons.Stopped, finished.GetString("reason"));

        var again = await player.StopTasksAsync(Ct);
        Assert.Equal("", again.Data["stopped"].AsString() ?? "");
    }

    // ------------------------------------------------------------------ ajudantes

    private static bool IsFinished(GameEvent e, string action) =>
        e.Is(EventTypes.PlayerTaskFinished) && e.GetString("action") == action;

    private static async Task QuietlyAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception)
        {
            // limpeza: ignora
        }
    }

    /// <summary>Assina os eventos do piloto automático e guarda os que chegam, para esperar por eles.</summary>
    private sealed class PlayerTaskEvents : IAsyncDisposable
    {
        private readonly ConcurrentQueue<GameEvent> _received = new();
        private readonly CancellationTokenSource _cts;
        private readonly EventSubscription _subscription;
        private readonly Task _reader;

        private PlayerTaskEvents(EventSubscription subscription, CancellationTokenSource cts)
        {
            _subscription = subscription;
            _cts = cts;
            _reader = Task.Run(ReadAsync, CancellationToken.None);
        }

        public static async Task<PlayerTaskEvents> OpenAsync(BridgeFixture bridge, GameSession session)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var subscription = await bridge.Client.Events.OpenAsync(
                new EventFilter
                {
                    Session = session.Id,
                    Types = [EventTypes.PlayerTaskProgress, EventTypes.PlayerTaskFinished],
                },
                cts.Token);
            var events = new PlayerTaskEvents(subscription, cts);
            await Task.Delay(200, Ct); // a assinatura entra em vigor no bridge
            return events;
        }

        /// <summary>O próximo evento (na ordem de chegada) que casa com <paramref name="match"/>; descarta os outros.</summary>
        public async Task<GameEvent> NextAsync(Func<GameEvent, bool> match, string because, TimeSpan? timeout = null)
        {
            var limit = timeout ?? TimeSpan.FromSeconds(20);
            GameEvent? found = null;
            var seen = new List<string>();
            var ok = await TestUtil.PollAsync(
                () =>
                {
                    while (found is null && _received.TryDequeue(out var e))
                    {
                        if (match(e))
                        {
                            found = e;
                        }
                        else
                        {
                            seen.Add($"{e.Type} {e.GetString("action")} {e.GetString("step")}".TrimEnd());
                        }
                    }

                    return found is not null;
                },
                limit,
                Ct);
            Assert.True(ok, $"{because} ({limit.TotalSeconds:0} s sem o evento; descartados: [{string.Join(", ", seen)}])");
            return found!;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            await _reader;
            await _subscription.DisposeAsync();
            _cts.Dispose();
        }

        private async Task ReadAsync()
        {
            try
            {
                await foreach (var e in _subscription.ReadAllAsync(_cts.Token))
                {
                    _received.Enqueue(e);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                // o stream caiu: os testes vão acusar a falta do evento
            }
        }
    }
}

/// <summary>Uma sessão sem bridge (o construtor da sessão é interno ao SDK): só para erros de argumento.</summary>
file static class OfflinePlayerSessions
{
    public static GameSession Create(params string[] capabilities)
    {
        var client = ModBridgeClient.Create(ControlAddress.Pipe("mb-tests-sem-bridge-" + Guid.NewGuid().ToString("N")));
        var info = new SessionInfo { Id = "offline-1", Game = "teste", GameVersion = "1.0" };
        var caps = new CapabilitySet(capabilities.Select(c => new Capability { Name = c, Version = 1 }));
        var ctor = typeof(GameSession).GetConstructor(
                       BindingFlags.Instance | BindingFlags.NonPublic,
                       binder: null,
                       [typeof(ModBridgeClient), typeof(SessionInfo), typeof(CapabilitySet)],
                       modifiers: null)
                   ?? throw new InvalidOperationException("GameSession mudou: o construtor interno (client, info, capabilities) não existe mais.");
        return (GameSession)ctor.Invoke([client, info, caps]);
    }
}
