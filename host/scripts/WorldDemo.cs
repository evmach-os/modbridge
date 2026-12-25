// WorldDemo — ambiente e NPCs.
//
// - Ciclo de dia/noite e clima: a cada 10 s avança um quarto do dia e alterna clear → rain → thunder.
// - Patrulha: o NPC mais próximo do jogador vira "guarda" e patrulha entre a posição dele e o meio do caminho
//   até o jogador.
// - Percepção: quando o guarda passa a ver o jogador, para a patrulha, olha para ele e fala; quando perde de
//   vista, volta a patrulhar.

using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;

public sealed class WorldDemo : IModScript
{
    private static readonly string[] WeatherCycle = [WeatherKinds.Clear, WeatherKinds.Rain, WeatherKinds.Thunder];
    private const string PatrolSlot = "patrulha";

    private string? _guardId;
    private string? _playerId;

    public async Task OnStart(ScriptContext ctx)
    {
        var session = ctx.Session;
        var caps = session.Capabilities;
        var ct = ctx.CancellationToken;
        ctx.Log.Info($"WorldDemo v{ctx.Version}; passo do ciclo: {ctx.State.Get("cycle_step", 0L)}.");

        if (caps.Has(CapabilityNames.WorldQuery))
        {
            var world = await session.World.GetAsync(ct: ct);
            ctx.Log.Info($"mundo '{world.World}': hora {world.TimeOfDayMs}/{world.DayLengthMs} ms, clima {world.Weather}.");
        }

        if (!caps.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.NpcQuery, CapabilityNames.NpcMoveTo))
        {
            ctx.Log.Warn("sem player.query/npc.query/npc.move_to: sem patrulha.");
            return;
        }

        var me = await session.Player.GetLocalAsync(ct);
        _playerId = me.Id;
        var saved = ctx.State.Get<string?>("guard_id", null);
        var npcs = await session.Npcs.ListAsync(near: me.Position, radius: 32, limit: 32, ct: ct);
        var guard = npcs.FirstOrDefault(n => n.Id == saved)
                    ?? npcs.Where(n => n.Alive).OrderBy(n => n.DistanceTo(me)).FirstOrDefault();
        if (guard is null)
        {
            ctx.Log.Info("nenhum NPC num raio de 32 m para patrulhar.");
            return;
        }

        // Mesmo guarda da versão anterior: mantém a "casa" dele; guarda novo: a casa é onde ele está.
        var home = guard.Id == saved ? ctx.State.Get<Vec3?>("guard_home", null) ?? guard.Position : guard.Position;
        _guardId = guard.Id;
        ctx.State.Set("guard_id", guard.Id);
        ctx.State.Set("guard_home", home);
        ctx.State.Set("patrol_end", Vec3.Lerp(home, me.Position, 0.5));
        ctx.Log.Info($"guarda: {guard.Describe()}");
        StartPatrol(ctx);
    }

    public async Task OnTick(ScriptContext ctx)
    {
        if (ctx.Time.TickCount > 1 && ctx.Time.Every("ciclo", TimeSpan.FromSeconds(10)))
        {
            try
            {
                await AdvanceCycleAsync(ctx);
            }
            catch (ModBridgeException ex)
            {
                // Ex.: um clima que este jogo não tem. Não derruba o resto do script.
                ctx.Log.Warn($"ciclo de dia/clima falhou: {ex.Message}");
            }
        }

        if (_guardId is not null
            && _playerId is not null
            && ctx.Session.Capabilities.Has(CapabilityNames.PerceptionVision)
            && ctx.Time.Every("visao", TimeSpan.FromMilliseconds(500)))
        {
            await CheckVisionAsync(ctx, _guardId, _playerId);
        }
    }

    public Task OnEvent(ScriptContext ctx, GameEvent e)
    {
        if (_guardId is not null && e.Is(EventTypes.EntityDied) && e.SourceId == _guardId)
        {
            ctx.Log.Info("o guarda morreu; patrulha encerrada.");
            ctx.Commands.Cancel(PatrolSlot);
            ctx.State.Remove("guard_id");
            ctx.State.Remove("guard_home");
            _guardId = null;
        }

        return Task.CompletedTask;
    }

    private static void StartPatrol(ScriptContext ctx)
    {
        var id = ctx.State.Get<string?>("guard_id", null);
        var home = ctx.State.Get<Vec3?>("guard_home", null);
        var end = ctx.State.Get<Vec3?>("patrol_end", null);
        if (id is null || home is null || end is null)
        {
            return;
        }

        ctx.Commands.Run(
            ctx.Commands.Patrol(id, [home, end], tolerance: 1.5, speed: 1.0, pause: TimeSpan.FromSeconds(1)),
            PatrolSlot);
    }

    private static async Task AdvanceCycleAsync(ScriptContext ctx)
    {
        var session = ctx.Session;
        var caps = session.Capabilities;
        var ct = ctx.CancellationToken;
        var step = ctx.State.Increment("cycle_step");

        if (caps.HasAll(CapabilityNames.WorldQuery, CapabilityNames.WorldTime))
        {
            var world = await session.World.GetAsync(ct: ct);
            if (world.DayLengthMs > 0)
            {
                var next = (world.TimeOfDayMs + (world.DayLengthMs / 4)) % world.DayLengthMs;
                await session.World.SetTimeAsync(next, ct: ct);
                ctx.Log.Info($"hora → {next}/{world.DayLengthMs} ms");
            }
        }

        if (caps.Has(CapabilityNames.WorldWeather))
        {
            var weather = WeatherCycle[(int)(step % WeatherCycle.Length)];
            await session.World.SetWeatherAsync(weather, TimeSpan.FromMinutes(1), ct: ct);
            ctx.Log.Info($"clima → {weather}");
        }
    }

    private async Task CheckVisionAsync(ScriptContext ctx, string guardId, string playerId)
    {
        var session = ctx.Session;
        var caps = session.Capabilities;
        var ct = ctx.CancellationToken;
        PerceptionReport report;
        try
        {
            report = await session.Perception.GetAsync(guardId, ct);
        }
        catch (ModBridgeNotFoundException)
        {
            ctx.Log.Info("o guarda sumiu; patrulha encerrada.");
            ctx.Commands.Cancel(PatrolSlot);
            _guardId = null;
            return;
        }

        var sees = report.Seen.Any(s => s.Entity?.Id == playerId && s.LineOfSight);
        var saw = ctx.State.Get("guard_sees_player", false);
        try
        {
            if (sees && !saw)
            {
                ctx.Log.Info("o guarda viu o jogador!");
                ctx.Commands.Cancel(PatrolSlot);
                if (caps.Has(CapabilityNames.NpcLookAt))
                {
                    await session.Npcs.LookAtEntityAsync(guardId, playerId, ct);
                }

                if (caps.Has(CapabilityNames.NpcSay))
                {
                    await session.Npcs.SayAsync(guardId, "Estou de olho em você.", ct: ct);
                }
            }
            else if (sees && caps.Has(CapabilityNames.NpcLookAt) && ctx.Time.Every("olhar", TimeSpan.FromSeconds(1)))
            {
                // Continua acompanhando o jogador com o olhar.
                await session.Npcs.LookAtEntityAsync(guardId, playerId, ct);
            }
            else if (!sees && saw)
            {
                ctx.Log.Info("o guarda perdeu o jogador de vista; voltando à patrulha.");
                StartPatrol(ctx);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o guarda não conseguiu reagir: {ex.Message}");
        }

        ctx.State.Set("guard_sees_player", sees);
    }
}
