// Hero — o que o script sabe do jogador e as regras dos reflexos (números fáceis de ajustar).
//
// Tudo pelo SDK genérico do jogador (player.*): olhar, atacar, andar pelo piloto automático, comer/beber e o activate
// do protocolo 1.9 ("apertar E" no Skyrim: porta, alavanca, baú, corpo). Não anda sozinho para ativar: chegue perto
// (no mock, até 4,5 m).

public static class Hero
{
    /// <summary>Abaixo disto (fração da vida), bebe uma poção.</summary>
    public const double DrinkBelow = 0.35;

    /// <summary>Entre duas poções, no mínimo.</summary>
    public static readonly TimeSpan DrinkEvery = TimeSpan.FromSeconds(10);

    /// <summary>Entre dois revides, no mínimo.</summary>
    public static readonly TimeSpan StrikeEvery = TimeSpan.FromSeconds(1.5);

    /// <summary>O item que ele bebe/come (vazio = o jogo escolhe; no Skyrim, uma poção de vida).</summary>
    public const string Potion = "";

    /// <summary>"!ativar" sem id: o que estiver na mira; com id, o objeto (no mock: mock:door, mock:chest).</summary>
    public static async Task ActivateAsync(ScriptContext ctx, string? target)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerAutopilot))
        {
            ctx.Log.Info("sem player.autopilot: o jogador não ativa objetos aqui.");
            return;
        }

        try
        {
            var reply = await ctx.Session.Player.ActivateAsync(string.IsNullOrWhiteSpace(target) ? null : target.Trim(), ct: ctx.CancellationToken);
            ctx.Log.Info($"ativar {(string.IsNullOrWhiteSpace(target) ? "o que está na mira" : target)}: "
                         + $"{(reply.Data.GetValueOrDefault("accepted")?.AsBool() == true ? "começou" : "o jogo não aceitou")}.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"não deu para ativar: {ex.Message}");
        }
    }
}
