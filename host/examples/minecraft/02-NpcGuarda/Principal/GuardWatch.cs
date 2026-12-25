// GuardWatch — ação principal: o "olho" do guarda.
//
// A cada 0,5 s mede a distância entre o guarda e o jogador:
// - o jogador chegou perto (até 5 m) e, se a sessão tiver perception.vision, o guarda o VÊ (campo de visão +
//   linha de visada — pelas costas ele passa despercebido): o guarda para a ronda, olha para o jogador e roda a
//   ação síncrona "saudar" (fala + animação, com tempo de espera entre saudações);
// - enquanto o jogador está perto, o guarda volta a olhar para ele a cada 2 s (no Minecraft, npc.look_at dura 3 s);
// - o jogador se afastou (mais de 7 m — a diferença entre 5 e 7 evita liga-desliga na borda): despedida e a ronda
//   continua.
// Sem perception.vision, o guarda nota o jogador só pela distância.

public sealed class GuardWatch : ModScript
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);

    public override Task OnStart(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PerceptionVision))
        {
            ctx.Log.Info("sem perception.vision: o guarda nota o jogador só pela distância.");
        }

        if (!caps.Has(CapabilityNames.NpcLookAt))
        {
            ctx.Log.Info("sem npc.look_at: o guarda não vira para o jogador.");
        }

        if (!caps.Has(CapabilityNames.NpcSay))
        {
            ctx.Log.Info("sem npc.say: as falas do guarda ficam só no log.");
        }

        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        var guardId = GuardDuty.GuardId;
        if (guardId is null || !ctx.Time.Every("vigiar", CheckEvery))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        EntityState guard;
        try
        {
            guard = await ctx.Session.Npcs.GetAsync(guardId, ct);
        }
        catch (ModBridgeNotFoundException)
        {
            GuardDuty.WarnOnce(ctx, "sumiu", "o guarda não está mais no mundo (morreu ou foi removido). Recarregue o projeto para chamar outro.");
            GuardDuty.Clear();
            return;
        }
        catch (ModBridgeException ex)
        {
            ReportTrouble(ctx, ex);
            return;
        }

        try
        {
            await WatchAsync(ctx, guardId, guard, ct);
        }
        catch (ModBridgeException ex)
        {
            ReportTrouble(ctx, ex);
        }
    }

    private static async Task WatchAsync(ScriptContext ctx, string guardId, EntityState guard, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        var player = await ctx.Session.Player.GetLocalAsync(ct);
        var distance = guard.DistanceTo(player);
        var wasClose = GuardDuty.PlayerClose;
        var close = wasClose ? distance <= GuardDuty.LeaveDistance : distance <= GuardDuty.NoticeDistance;

        if (close && !wasClose && caps.Has(CapabilityNames.PerceptionVision))
        {
            // Só nota quem ele VÊ agora. Se não viu, tenta de novo na próxima checagem.
            close = await ctx.Session.Perception.CanSeeAsync(guardId, player.Id, ct);
        }

        if (close && !wasClose)
        {
            GuardDuty.PlayerClose = true; // a ronda espera
            var meetings = ctx.State.Increment("encontros");
            ctx.Log.Info($"o guarda notou o jogador a {distance:0.0} m ({meetings}º encontro).");
            if (caps.Has(CapabilityNames.NpcMoveTo) && guard.Position is not null)
            {
                // Ir até onde já está = parar a navegação no meio do caminho.
                await ctx.Session.Npcs.MoveToAsync(guardId, guard.Position, ct: ct);
            }

            if (caps.Has(CapabilityNames.NpcLookAt))
            {
                await ctx.Session.Npcs.LookAtEntityAsync(guardId, player.Id, ct);
            }

            ctx.Actions.Run(GuardDuty.GreetAction);
            return;
        }

        if (!close && wasClose)
        {
            GuardDuty.PlayerClose = false;
            ctx.Log.Info("o jogador se afastou: o guarda volta à ronda.");
            ctx.Actions.Run(GuardDuty.GreetAction, ActionArgs.Of(("despedida", true)));
            return;
        }

        if (close && caps.Has(CapabilityNames.NpcLookAt) && ctx.Time.Every("olhar", LookEvery))
        {
            await ctx.Session.Npcs.LookAtEntityAsync(guardId, player.Id, ct);
        }
    }

    private static void ReportTrouble(ScriptContext ctx, ModBridgeException ex)
    {
        if (GuardDuty.IsDegraded(ex))
        {
            GuardDuty.WarnOnce(ctx, "vigia:" + ex.GetType().Name, $"o vigia não consegue ler o guarda ou o jogador ({ex.Message}).");
        }
        else if (ctx.Time.Every("erroVigia", TimeSpan.FromSeconds(30)))
        {
            ctx.Log.Warn($"vigia: {ex.Message}");
        }
    }
}
