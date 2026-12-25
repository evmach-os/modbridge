// RaiseAlarm — ação síncrona "soar-alarme".
//
// Roda dentro do tick do handler que viu o jogador (Eventos/perception.changed/GuardSight.cs): liga o alarme no
// estado compartilhado, cancela a ronda e dispara (ctx.Fire, sem esperar) as reações do guarda — olhar para o
// jogador, falar e tocar uma animação. Com o argumento "ligado" = false, desliga o alarme e retoma a ronda.

[Action("soar-alarme", Description = "Liga o alarme do guarda (ou desliga, com ligado = false).")]
public sealed class RaiseAlarm : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var guardId = Guard.Id;
        if (guardId is null)
        {
            ctx.Log.Warn("não há guarda em serviço.");
            return;
        }

        var on = args.Get("ligado", true);
        if (!Guard.SetAlarm(on))
        {
            return; // já estava assim
        }

        var caps = ctx.Session.Capabilities;
        var ct = ctx.CancellationToken;
        if (!on)
        {
            ctx.Log.Info("alarme desligado: o guarda volta à ronda.");
            if (caps.Has(CapabilityNames.NpcSay))
            {
                ctx.Fire(() => ctx.Session.Npcs.SayAsync(guardId, "Deve ter sido o vento...", ct: ct), "falar");
            }

            ctx.Actions.Run("patrulhar");
            return;
        }

        var count = ctx.State.Increment("alarmes");
        ctx.Log.Warn($"ALARME! O guarda viu o jogador ({count}º alarme).");
        ctx.Actions.Cancel("patrulhar");

        var playerId = Guard.PlayerId;
        if (playerId is not null && caps.Has(CapabilityNames.NpcLookAt))
        {
            ctx.Fire(() => ctx.Session.Npcs.LookAtEntityAsync(guardId, playerId, ct), "olhar para o jogador");
        }

        if (caps.Has(CapabilityNames.NpcSay))
        {
            ctx.Fire(() => ctx.Session.Npcs.SayAsync(guardId, "Alto lá! Quem vem aí?", ct: ct), "falar");
        }

        if (caps.Has(CapabilityNames.NpcAnimation))
        {
            ctx.Fire(
                () => ctx.Session.Npcs.PlayAnimationAsync(guardId, "alert", duration: TimeSpan.FromSeconds(2), ct: ct),
                "animação de alerta");
        }
    }
}
