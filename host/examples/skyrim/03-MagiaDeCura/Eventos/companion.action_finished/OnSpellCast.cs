// OnSpellCast — ação de evento "companion.action_finished" com action = "use_ability": o fim de uma habilidade. Dados:
// "ability", "target", "magicka" (a que sobrou) e, na falha, "reason" (unknown_ability, no_magicka, cooldown,
// no_target, interrupted). Conta as curas no ctx.State e avisa as falhas.

[OnEvent("companion.action_finished")]
public sealed class OnSpellCast : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.SourceId != Brisa.Id || e.GetString("action") != "use_ability")
        {
            return;
        }

        var ability = e.GetString("ability") ?? "?";
        var left = e.GetDouble("magicka");
        if (e.GetBool("success") ?? false)
        {
            var heals = ability == Spells.Find(ctx, "heal") ? ctx.State.Increment("curas") : 0;
            ctx.Log.Info($"{ability} ok{(left is { } m ? $" (magia {m:0})" : string.Empty)}{(heals > 0 ? $"; {heals}ª cura" : string.Empty)}.");
            return;
        }

        var reason = e.GetString("reason");
        await Brisa.SayAsync(ctx, reason switch
        {
            "no_magicka" => "Acabou a minha magia.",
            "no_target" => "Não tenho em quem usar isso.",
            "unknown_ability" => "Não conheço essa magia.",
            _ => $"Não deu para usar {ability}.",
        });
    }
}
