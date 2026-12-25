// OnLocation — ação de evento "location.changed": o jogador entrou num lugar (data "location", "name", "kind",
// "discovered"). Conta a visita (fato "locais") e, num lugar novo, comenta — depois da luta.

[OnEvent("location.changed")]
public sealed class OnLocation : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.GetString("location") is not { Length: > 0 } id)
        {
            return;
        }

        var (place, first) = Chronicle.Enter(ctx, id, e.GetString("name"), e.GetString("kind"));
        ctx.Log.Info($"lugar: {place.Name} ({Chronicle.Words(place.Kind)}, {place.Visits}ª visita).");
        if (first)
        {
            await Companion.CommentAsync(ctx, place.Kind == "dungeon" ? $"{place.Name}... cuidado aqui dentro." : $"Então isto é {place.Name}.");
        }
    }
}
