// OnCommand — ação de evento "player.chat": "!missoes", "!locais", "!lembra [palavra]" e "!luta" (simula uma luta de
// 8 s: os comentários esperam — combate antes de comentário).

[OnEvent("player.chat")]
public sealed class OnCommand : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var parts = (e.GetString("message") ?? string.Empty).Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return;
        }

        switch (parts[0].ToLowerInvariant())
        {
            case "!missoes" or "!missões":
                var quests = Chronicle.Quests(ctx);
                await Companion.SayAsync(ctx, quests.Count == 0 ? "Nenhuma missão em andamento." : $"Missões: {string.Join("; ", quests)}.");
                break;

            case "!locais":
                var places = Chronicle.Places(ctx);
                await Companion.SayAsync(ctx, places.Count == 0 ? "Ainda não fomos a lugar nenhum." : $"Por onde passamos: {string.Join(", ", places.Take(6))}.");
                break;

            case "!lembra":
                ctx.Actions.Run("lembrar", ActionArgs.Of(("sobre", parts.Length > 1 ? parts[1] : string.Empty)));
                break;

            case "!luta":
                Companion.Fight();
                await Companion.SayAsync(ctx, "Em guarda!");
                break;
        }
    }
}
