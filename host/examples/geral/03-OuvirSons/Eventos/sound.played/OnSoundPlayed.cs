// OnSoundPlayed — ação de evento "sound.played".
//
// Cada som que toca no mundo chega aqui (a sessão precisa de perception.hearing). Para cada um:
// - calcula a distância até o jogador (se a sessão tiver player.query);
// - conta os sons por categoria em ctx.State (o placar sobrevive ao hot reload);
// - se for um som "hostile" a menos de 12 m, vira a câmera do jogador para ele (player.look).
// A cada 10 sons, mostra o resumo.
//
// O host entrega os eventos um de cada vez para esta classe (fila própria), então não há corrida no placar.

[OnEvent("sound.played")]
public sealed class OnSoundPlayed : IEventHandler
{
    private const double AlertDistance = 12;

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var caps = ctx.Session.Capabilities;
        var ct = ctx.CancellationToken;

        Vec3? listener = null;
        if (caps.Has(CapabilityNames.PlayerQuery))
        {
            try
            {
                listener = (await ctx.Session.Player.GetLocalAsync(ct)).Position;
            }
            catch (ModBridgeException)
            {
                // Sem jogador no mundo agora: segue sem distância.
            }
        }

        // ToHeardSound junta os dados do evento (som, categoria, volume, posição) e calcula a distância.
        var sound = e.ToHeardSound(listener);
        if (sound is null)
        {
            return;
        }

        var category = string.IsNullOrEmpty(sound.Category) ? "sem categoria" : sound.Category;
        var byCategory = ctx.State.Get("porCategoria", new Dictionary<string, long>());
        byCategory[category] = byCategory.GetValueOrDefault(category) + 1;
        ctx.State.Set("porCategoria", byCategory);
        var total = ctx.State.Increment("total");

        var distance = listener is null ? string.Empty : $" a {sound.Distance:0.0} m";
        ctx.Log.Info($"som {sound.Sound} ({category}, volume {sound.Volume:0.00}){distance}");

        if (category == "hostile"
            && listener is not null
            && sound.Position is not null
            && sound.Distance <= AlertDistance
            && caps.Has(CapabilityNames.PlayerLook))
        {
            try
            {
                await ctx.Session.Player.LookAtAsync(sound.Position, ct: ct);
                ctx.Log.Info("perigo por perto: o jogador virou para o som.");
            }
            catch (ModBridgeException ex)
            {
                ctx.Log.Warn($"não deu para virar a câmera: {ex.Message}");
            }
        }

        if (total % 10 == 0)
        {
            var summary = string.Join(", ", byCategory.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}: {kv.Value}"));
            ctx.Log.Info($"{total} sons até agora — {summary}");
        }
    }
}
