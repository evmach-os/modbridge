// Chatbox — mensagens no chatbox do VRChat com o limite do jogo (no máximo uma a cada 1,5 s).
//
// Chatbox.Post(texto) só agenda (de qualquer componente, sem await); a mais nova substitui a que ainda não saiu.
// O script principal chama Chatbox.Flush(ctx) a cada tick e é ele quem envia. Texto cortado em 144 caracteres;
// "/" no começo é removida (em outros jogos viraria comando). Mesma ideia do exemplo VRChat 02.

public static class Chatbox
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1.5);
    public const int MaxLength = 144;

    private static readonly object Sync = new();
    private static DateTimeOffset _lastSent = DateTimeOffset.MinValue;
    private static string? _pending;

    public static void Post(string text)
    {
        var clean = (text ?? string.Empty).Replace("\r", string.Empty).Trim().TrimStart('/').Trim();
        if (clean.Length == 0)
        {
            return;
        }

        if (clean.Length > MaxLength)
        {
            clean = clean[..(MaxLength - 1)] + "…";
        }

        lock (Sync)
        {
            _pending = clean;
        }
    }

    public static void Flush(ScriptContext ctx)
    {
        string text;
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (_pending is null || now - _lastSent < MinInterval)
            {
                return;
            }

            text = _pending;
            _pending = null;
            _lastSent = now;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info($"(sem player.chat) {text}");
            return;
        }

        ctx.Fire(() => SendAsync(ctx, text), "chatbox");
    }

    private static async Task SendAsync(ScriptContext ctx, string text)
    {
        try
        {
            await ctx.Session.Player.ChatAsync(text, ct: ctx.CancellationToken);
            ctx.Log.Debug($"chatbox ← {text}");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o chatbox recusou a mensagem: {ex.Message}");
        }
    }
}
