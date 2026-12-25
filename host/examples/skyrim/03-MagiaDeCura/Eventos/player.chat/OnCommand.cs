// OnCommand — ação de evento "player.chat": "!curar" (a cura em você agora), "!fogo <id>" (fogo no alvo) e "!magia"
// (quanto de magia ela tem e o que sabe usar).

[OnEvent("player.chat")]
public sealed class OnCommand : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var parts = (e.GetString("message") ?? string.Empty).Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || Brisa.Id is not { } id)
        {
            return;
        }

        var ct = ctx.CancellationToken;
        try
        {
            switch (parts[0].ToLowerInvariant())
            {
                case "!curar" or "!cura":
                    if (Spells.Find(ctx, "heal") is { } heal)
                    {
                        await ctx.Session.Companions.UseAbilityAsync(id, heal, e.SourceId, ct: ct);
                    }
                    else
                    {
                        await Brisa.SayAsync(ctx, "Não sei curar aqui.");
                    }

                    break;

                case "!fogo":
                    if (Spells.Find(ctx, "flames") is { } fire)
                    {
                        await ctx.Session.Companions.UseAbilityAsync(id, fire, parts.Length > 1 ? parts[1].Trim() : null, ct: ct);
                    }

                    break;

                case "!magia":
                    var me = await ctx.Session.Companions.TryGetAsync(id, ct);
                    var magicka = me is null ? null : Spells.Magicka(me);
                    await Brisa.SayAsync(ctx, $"Magia: {(magicka is { } m ? $"{m:0}" : "?")}. Sei usar: {string.Join(", ", Spells.Declared(ctx))}.");
                    break;
            }
        }
        catch (ModBridgeUnavailableException)
        {
            await Brisa.SayAsync(ctx, "Agora não dá.");
        }
    }
}
