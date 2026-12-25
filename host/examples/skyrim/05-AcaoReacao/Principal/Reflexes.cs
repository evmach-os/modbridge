// Reflexes — ação principal: a cada 0,5 s confere a vida do jogador; abaixo de 35 % (e no máximo a cada 10 s) bebe uma
// poção (EatAsync: no Skyrim, o shim escolhe uma poção de vida; no mock, come). O revide fica em
// Eventos/entity.damaged; os comandos, em Eventos/player.chat; o resultado das tarefas, em Eventos/player.task_finished.

public sealed class Reflexes : ModScript
{
    public override Task OnStart(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        ctx.Log.Info($"reflexos do jogador: poção {(caps.Has(CapabilityNames.PlayerAutopilot) ? "sim" : "não")}, "
                     + $"revide {(caps.Has(CapabilityNames.PlayerAttack) ? "sim" : "não")}. !ativar [id] e !ir x y z no chat.");
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (!ctx.Time.Every("vida", TimeSpan.FromMilliseconds(500))
            || !ctx.Session.Capabilities.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerAutopilot))
        {
            return;
        }

        var me = await ctx.Session.Player.GetAsync(ct: ctx.CancellationToken);
        if (me.MaxHealth <= 0 || me.HealthFraction >= Hero.DrinkBelow || !ctx.Time.Every("pocao", Hero.DrinkEvery))
        {
            return;
        }

        try
        {
            await ctx.Session.Player.EatAsync(string.IsNullOrEmpty(Hero.Potion) ? null : Hero.Potion, ctx.CancellationToken);
            ctx.Log.Info($"vida em {me.HealthFraction:P0}: bebendo uma poção.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"sem poção agora: {ex.Message}");
        }
    }
}
