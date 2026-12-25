// Aventura — o estado da companheira Brisa: o modo escolhido (seguir/esperar/acampar), o que ela fazia quando o jogo a
// pegou (para retomar), a fila de comentários guardados para depois da luta e as falas.
//
// A REGRA DE CONTROLE (CONTRACTS §22.5): o jogo pode tomar o corpo dela (cena, diálogo, carregamento, queda). Enquanto
// isso, toda ordem dá UNAVAILABLE — o script não briga: marca "o jogo segura" (Held) e, no control_restored, reaplica
// o modo e retoma a tarefa interrompida (a ordem anterior não volta sozinha).
// COMBATE ANTES DE COMENTÁRIO: um comentário por conta própria (ex.: "Que lugar bonito") não sai durante a luta (um
// inimigo bateu há menos de 8 s): fica guardado e sai quando a calma volta.

public static class Aventura
{
    public const string Name = "Brisa";

    private static readonly object Gate = new();
    private static readonly Queue<string> Comments = new();
    private static string? _id;
    private static string _mode = "seguir";
    private static string? _held;
    private static string? _resume;
    private static DateTimeOffset _lastHit = DateTimeOffset.MinValue;

    /// <summary>O ID dela (nulo = ainda não chegou).</summary>
    public static string? Id
    {
        get { lock (Gate) { return _id; } }
        set { lock (Gate) { _id = value; } }
    }

    /// <summary>O modo escolhido: seguir, esperar ou acampar.</summary>
    public static string Mode
    {
        get { lock (Gate) { return _mode; } }
        set { lock (Gate) { _mode = value; } }
    }

    /// <summary>Por que o jogo segura ela (nulo = o host manda).</summary>
    public static string? Held
    {
        get { lock (Gate) { return _held; } }
        set { lock (Gate) { _held = value; } }
    }

    /// <summary>O objeto que ela ia usar quando o jogo a pegou (retomado no control_restored).</summary>
    public static string? Resume
    {
        get { lock (Gate) { return _resume; } }
        set { lock (Gate) { _resume = value; } }
    }

    /// <summary>Está em luta (um inimigo bateu há menos de 8 s)?</summary>
    public static bool Fighting
    {
        get { lock (Gate) { return DateTimeOffset.UtcNow - _lastHit < TimeSpan.FromSeconds(8); } }
    }

    /// <summary>Alguém bateu (nela ou no dono): a luta está acontecendo.</summary>
    public static void Hit()
    {
        lock (Gate)
        {
            _lastHit = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Um comentário por conta própria: agora, se calma; senão, depois da luta.</summary>
    public static async Task CommentAsync(ScriptContext ctx, string text)
    {
        if (Fighting || Held is not null)
        {
            lock (Gate)
            {
                Comments.Enqueue(text);
            }

            ctx.Log.Debug($"comentário guardado para depois: {text}");
            return;
        }

        await SayAsync(ctx, text);
    }

    /// <summary>Solta o comentário guardado mais antigo, se a calma voltou.</summary>
    public static async Task FlushCommentAsync(ScriptContext ctx)
    {
        string? next = null;
        lock (Gate)
        {
            if (!Fighting && _held is null && Comments.Count > 0)
            {
                next = Comments.Dequeue();
            }
        }

        if (next is not null)
        {
            await SayAsync(ctx, next);
        }
    }

    /// <summary>Aplica o modo (seguir, esperar, acampar). UNAVAILABLE = o jogo está com ela: só o log.</summary>
    public static async Task ApplyModeAsync(ScriptContext ctx)
    {
        if (Id is not { } id || Held is not null)
        {
            return;
        }

        var companions = ctx.Session.Companions;
        var ct = ctx.CancellationToken;
        try
        {
            _ = Mode switch
            {
                "esperar" => await companions.WaitAsync(id, sandbox: false, ct: ct),
                "acampar" => await companions.WaitAsync(id, sandbox: true, radiusM: 6, ct: ct),
                _ => await companions.FollowAsync(id, minDistance: 3, ct: ct),
            };
        }
        catch (ModBridgeUnavailableException ex)
        {
            Held ??= "game";
            ctx.Log.Info($"o jogo está com a {Name} ({ex.Message}); o modo volta quando ele soltar.");
        }
    }

    /// <summary>Fala (ou só loga). Nunca lança.</summary>
    public static async Task SayAsync(ScriptContext ctx, string text)
    {
        ctx.Log.Info($"{Name}: {text}");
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
            ctx.Log.Debug($"a {Name} não conseguiu falar: {ex.Message}");
        }
    }
}
