// OnCommand — ação de evento "player.chat": "!abrir [id]" (vazio = a porta do mock), "!bau [id]" (vazio = o baú do mock),
// "!revistar <id>" (o corpo) e "!usar" (o que estiver à frente dela). Tudo vira a ação "usar-objeto".

[OnEvent("player.chat")]
public sealed class OnCommand : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var parts = (e.GetString("message") ?? string.Empty).Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return Task.CompletedTask;
        }

        var rest = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        string? target = parts[0].ToLowerInvariant() switch
        {
            "!abrir" or "!porta" => rest.Length == 0 ? Objects.MockDoor : rest,
            "!bau" or "!baú" => rest.Length == 0 ? Objects.MockChest : rest,
            "!revistar" or "!saquear" => rest,
            "!usar" => string.Empty,
            _ => null,
        };
        if (target is not null)
        {
            ctx.Actions.Run("usar-objeto", ActionArgs.Of(("alvo", target)));
        }

        return Task.CompletedTask;
    }
}
