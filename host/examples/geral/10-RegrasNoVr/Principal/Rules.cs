// Rules — manda ao jogo os gestos deste projeto. Uma vez basta: o jogo os reconhece sozinho, e ao parar voltam os padrões.
//
// Sem Action, o gesto vira o evento vr.rule (Eventos/vr.rule). Com Action, o jogo a faz na hora.

public sealed class Rules : ModScript
{
    public override async Task OnStart(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.VrRules))
        {
            ctx.Log.Info("este jogo não aceita regras de gestos no VR.");
            return;
        }

        var state = await ctx.Session.Vr.SetRulesAsync(
            [
                // Mão nas costas e botão lateral.
                new VrRule { Name = "chamar", Place = VrPlaces.Back },
                // Segurar o lateral no peito, com qualquer mão.
                new VrRule { Name = "esperar", Place = VrPlaces.Chest, When = VrWhen.Hold },
            ],
            ctx.CancellationToken);
        ctx.Log.Info($"gestos prontos. Ações deste jogo: {string.Join(", ", state.Actions)}");
    }
}
