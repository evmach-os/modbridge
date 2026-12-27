// MyGestures — a arma sai do cinto, na frente da barriga, e não mais dos quadris e ombros.
//
// Uma vez basta: o jogo reconhece os gestos sozinho. Quando o projeto para ou é apagado, voltam os de sempre.

public sealed class MyGestures : ModScript
{
    private static readonly VrRule[] s_rules =
    [
        // Desligar um gesto do jogo.
        new() { Gesture = "draw", Action = "none" },

        // Trocar a ação de um gesto: o punho fechado da outra mão, que abriria o lança-projéteis, mostra os punhos ou o implante.
        new() { Gesture = "other_fist", Action = "arms.toggle" },

        // Um lugar novo: direita, cima e frente, em metros, a partir dos olhos.
        new() { Name = "cinto", At = new Vec3(0, -0.55, 0.15), Radius = 0.12f, Action = "weapon.draw" },

        // Sem Action, quem faz é o projeto: Eventos/vr.rule.
        new() { Name = "costas", Place = VrPlaces.Back },
    ];

    public override async Task OnStart(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.VrRules))
        {
            ctx.Log.Info("este jogo não aceita regras de gestos no VR.");
            return;
        }

        var game = await ctx.Session.Vr.GetRulesAsync(ctx.CancellationToken);
        ctx.Log.Info($"gestos do jogo: {string.Join(", ", game.Gestures.Select(g => $"{g.Name} = {g.Action}"))}");
        ctx.Log.Info($"ações do jogo: {string.Join(", ", game.Actions)}");
        if (!game.Actions.Contains("arms.toggle"))
        {
            ctx.Log.Info("estes gestos são do Cyberpunk: troque os nomes pelos da lista acima.");
            return;
        }

        await ctx.Session.Vr.SetRulesAsync(s_rules, ctx.CancellationToken);
        ctx.Log.Info("meus gestos valem agora.");
    }
}
