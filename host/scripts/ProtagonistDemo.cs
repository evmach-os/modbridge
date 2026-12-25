// ProtagonistDemo — critério da v0.1: "um script C# move o protagonista, lê os NPCs próximos e reage a um som".
//
// - Anda em quadrado (2 s para frente, vira 90°), só com movimento relativo (funciona em qualquer jogo).
// - A cada 2 s lista os NPCs num raio de 16 m e loga o mais próximo quando muda.
// - Ao ouvir um som (percepção do jogo ou eventos sound.played), olha para ele, pula, avisa no chat, vai até lá
//   e volta a andar em quadrado.
//
// Edite e salve com o host rodando: a versão nova entra em menos de 1 s e o contador de sons continua.

using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;

public sealed class ProtagonistDemo : IModScript
{
    private const string MovementSlot = "movimento";
    private const double ScanRadius = 16;

    public async Task OnStart(ScriptContext ctx)
    {
        ctx.Log.Info($"ProtagonistDemo v{ctx.Version} em '{ctx.Session.Game}' ({ctx.Session.Id}); sons ouvidos até agora: {ctx.State.Get("sounds", 0L)}.");

        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerMovement))
        {
            ctx.Log.Warn("a sessão não tem player.query + player.movement; nada para fazer.");
            return;
        }

        var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
        ctx.Log.Info($"protagonista: {me.Describe()}");

        StartWalking(ctx);

        ctx.Commands.Run(
            ctx.Commands.ReactToSound(
                observerId: null,
                filter: sound => sound.Category is not ("ambient" or "music"),
                reaction: OnSoundAsync,
                cooldown: TimeSpan.FromSeconds(3)),
            slot: "ouvido");
    }

    public async Task OnTick(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.NpcQuery)
            || !ctx.Time.Every("npcs", TimeSpan.FromSeconds(2)))
        {
            return;
        }

        var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
        var npcs = await ctx.Session.Npcs.ListAsync(near: me.Position, radius: ScanRadius, limit: 16, ct: ctx.CancellationToken);
        var nearest = npcs.OrderBy(n => n.DistanceTo(me)).FirstOrDefault();
        var summary = nearest is null
            ? $"nenhum NPC a {ScanRadius:0} m"
            : $"{npcs.Count} NPC(s) a {ScanRadius:0} m; mais perto: {(string.IsNullOrEmpty(nearest.Name) ? nearest.Type : nearest.Name)} a {nearest.DistanceTo(me):0.0} m";

        if (summary != ctx.State.Get<string?>("npc_summary", null))
        {
            ctx.Log.Info(summary);
            ctx.State.Set("npc_summary", summary);
        }
    }

    public Task OnEvent(ScriptContext ctx, GameEvent e)
    {
        if (e.Is(EventTypes.EntityDied))
        {
            ctx.Log.Info($"{e.SourceId} morreu ({e.GetString("cause") ?? "?"}).");
        }

        return Task.CompletedTask;
    }

    public async Task OnStop(ScriptContext ctx)
    {
        if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            try
            {
                await ctx.Session.Player.StopAsync(ct: ctx.CancellationToken);
            }
            catch (ModBridgeException ex)
            {
                ctx.Log.Debug($"não deu para parar o movimento: {ex.Message}");
            }
        }

        ctx.Log.Info($"ProtagonistDemo v{ctx.Version} parado ({ctx.StopReason}).");
    }

    /// <summary>Quadrado infinito: 2 s para frente e vira 90° (sem câmera, só anda e para).</summary>
    private static void StartWalking(ScriptContext ctx)
    {
        var c = ctx.Commands;
        var canTurn = ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook);
        c.Run(
            c.Repeat(() => canTurn
                ? c.Sequence(c.Move(forward: 1, duration: TimeSpan.FromSeconds(2)), c.Turn(yawDelta: 90))
                : c.Sequence(c.Move(forward: 1, duration: TimeSpan.FromSeconds(2)), c.Wait(500))),
            MovementSlot);
    }

    private static Task OnSoundAsync(ScriptContext ctx, HeardSound sound)
    {
        var count = ctx.State.Increment("sounds");
        ctx.Log.Info($"ouvi '{sound.Sound}' ({sound.Category}) a {sound.Distance:0.0} m — som #{count}");

        var caps = ctx.Session.Capabilities;
        var c = ctx.Commands;
        var steps = new List<Behavior>();
        if (sound.Position is { } soundPos && caps.Has(CapabilityNames.PlayerLook))
        {
            steps.Add(c.Do(x => x.Session.Player.LookAtAsync(soundPos, ct: x.CancellationToken), "olhar"));
        }

        if (caps.Has(CapabilityNames.PlayerJump))
        {
            steps.Add(c.Do(x => x.Session.Player.JumpAsync(ct: x.CancellationToken), "pular"));
        }

        if (caps.Has(CapabilityNames.PlayerChat))
        {
            steps.Add(c.Do(x => x.Session.Player.ChatAsync($"Ouvi {sound.Sound}!", ct: x.CancellationToken), "avisar"));
        }

        if (sound.Position is { } target)
        {
            steps.Add(c.GoTo(null, target, tolerance: 2.5, timeout: TimeSpan.FromSeconds(4)));
        }

        steps.Add(c.Do(x => StartWalking(x), "voltar a andar"));

        // Ocupa o slot de movimento: o quadrado é cancelado (e para) antes da reação começar.
        c.Run(c.Sequence(steps, continueOnFailure: true), MovementSlot);
        return Task.CompletedTask;
    }
}
