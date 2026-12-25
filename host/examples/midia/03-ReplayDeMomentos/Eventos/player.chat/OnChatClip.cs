// OnChatClip — ação de evento "player.chat": alguém escreveu "clip" no chat (vale "clipe", "CLIP"...).
//
// e.SourceId = quem escreveu; data["message"] = o texto.

[OnEvent("player.chat")]
public sealed class OnChatClip : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var message = e.GetString("message") ?? string.Empty;
        if (message.Contains("clip", StringComparison.OrdinalIgnoreCase))
        {
            var text = message.Length > 40 ? message[..40] + "..." : message;
            Moments.Trigger(ctx, $"pedido no chat: \"{text}\"");
        }

        return Task.CompletedTask;
    }
}
