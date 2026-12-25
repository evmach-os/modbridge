// Companion — a Brisa no jogo: o ID, a fala e o COMENTÁRIO por conta própria, que espera a luta acabar (alguém bateu
// em vocês há menos de 8 s) e o jogo soltar o corpo dela (cena, diálogo): combate antes de comentário.

public static class Companion
{
    private static readonly object Gate = new();
    private static readonly Queue<string> Later = new();
    private static DateTimeOffset _lastFight = DateTimeOffset.MinValue;

    public static string? Id { get; set; }

    public static void Fight()
    {
        lock (Gate)
        {
            _lastFight = DateTimeOffset.UtcNow;
        }
    }

    public static bool Calm
    {
        get
        {
            lock (Gate)
            {
                return DateTimeOffset.UtcNow - _lastFight > TimeSpan.FromSeconds(8);
            }
        }
    }

    public static async Task CommentAsync(ScriptContext ctx, string text, bool held = false)
    {
        if (!Calm || held)
        {
            lock (Gate)
            {
                Later.Enqueue(text);
            }

            return;
        }

        await SayAsync(ctx, text);
    }

    public static async Task FlushAsync(ScriptContext ctx)
    {
        string? next = null;
        lock (Gate)
        {
            if (Calm && Later.Count > 0)
            {
                next = Later.Dequeue();
            }
        }

        if (next is not null)
        {
            await SayAsync(ctx, next);
        }
    }

    public static async Task SayAsync(ScriptContext ctx, string text)
    {
        ctx.Log.Info($"{Chronicle.MemoryName}: {text}");
        if (Id is not { } id)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.SayAsync(id, text, ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para falar: {ex.Message}");
        }
    }
}
