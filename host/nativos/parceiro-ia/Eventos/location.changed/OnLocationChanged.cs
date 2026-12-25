// OnLocationChanged — ação de evento "location.changed" (protocolo 1.9): o JOGADOR entrou num lugar com nome (cidade,
// masmorra, interior...). Não sai no Minecraft por enquanto (depois: bioma/dimensão).
//
// data "location" (id), "name", "kind" (city, town, dungeon, interior, wilderness, other), "discovered" (primeira vez no
// jogo) e "previous". Vai para a memória DO PERSONAGEM (fato "locais" + lembrança na primeira vez —
// Compartilhado/PartnerChronicle.cs). Num lugar novo ela comenta curto (no máximo a cada 30 s, e depois da briga).

[OnEvent("location.changed")]
public sealed class OnLocationChanged : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var location = e.GetString("location");
        if (string.IsNullOrWhiteSpace(location))
        {
            return;
        }

        var (place, first) = PartnerChronicle.Entered(ctx, location, e.GetString("name"), e.GetString("kind"), e.GetBool("discovered") ?? false);
        ctx.Log.Info($"lugar: {place.Name} ({PartnerChronicle.KindWords(place.Kind)}; {(first ? "primeira vez" : $"{place.Visits}ª visita")}).");
        if (Partner.CompanionId is null || !ctx.Time.Every("comentario-lugar", TimeSpan.FromSeconds(30)))
        {
            return;
        }

        var comment = (first, place.Kind) switch
        {
            (true, "dungeon") => $"{place.Name}... fica atrás de mim e olho aberto.",
            (true, "city" or "town") => $"{place.Name}... Nunca tinha vindo aqui.",
            (true, _) => $"Então isto é {place.Name}.",
            (false, "city" or "town") when place.Visits % 5 == 0 => $"{place.Name} de novo. Já é quase casa.",
            _ => null,
        };
        if (comment is not null)
        {
            await PartnerControl.CommentAsync(ctx, comment, ctx.CancellationToken);
        }
    }
}
