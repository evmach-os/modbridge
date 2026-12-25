// Chatbox — a fala do Player IA no chatbox do VRChat, com os limites do jogo E um cuidado social contra spam.
//
// Limites do VRChat: até 144 caracteres por mensagem; mensagens rápidas demais são descartadas (no máximo uma a cada
// ~1,5 s). Cuidado social (por cima disso):
// - no máximo 5 mensagens por minuto, com tempo para ler entre uma e outra (2,5 a 6 s);
// - uma fala só vira UMA mensagem (o que passar de 144 caracteres é cortado com "…"): nada de paredes de texto;
// - a mesma frase não sai de novo em 3 min;
// - falas por iniciativa própria (Proactive: cumprimentar, puxar assunto, avisar) não saem se ele falou qualquer coisa
//   nos últimos 20 s — quem está conversando não é interrompido; respostas (Reply) a quem falou com ele saem;
// - cabem 3 na fila (passou disso, a mais velha sai).
// Say só põe na fila (de qualquer lugar, sem await); SayAsync espera a mensagem sair (ou ser descartada) e devolve se
// saiu — é o que a habilidade "falar" usa. Quem envia é Flush, chamado a cada tick pelo principal.
// Sem player.chat, a fala vai só para o log (e conta como dita).

public enum SpeechKind
{
    /// <summary>Resposta a quem falou com ele.</summary>
    Reply,

    /// <summary>Por iniciativa própria (cumprimento, assunto, aviso).</summary>
    Proactive,
}

public static class Chatbox
{
    public const int MaxLength = 144;
    public const int MaxPerMinute = 5;
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan ProactiveGap = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(3);
    private const int MaxQueued = 3;

    private sealed record Item(string Text, SpeechKind Kind, TaskCompletionSource<bool> Done);

    private static readonly object Sync = new();
    private static readonly Queue<Item> Pending = new();
    private static readonly Queue<DateTimeOffset> SentTimes = new();
    private static readonly Dictionary<string, DateTimeOffset> Recent = new(StringComparer.OrdinalIgnoreCase);
    private static DateTimeOffset _nextAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _lastSent = DateTimeOffset.MinValue;

    /// <summary>Ele falou alguma coisa nos últimos <paramref name="time"/>?</summary>
    public static bool SpokeWithin(TimeSpan time)
    {
        lock (Sync)
        {
            return DateTimeOffset.UtcNow - _lastSent < time;
        }
    }

    /// <summary>Esta frase saiu dele há pouco (3 min)? Serve para não responder ao próprio eco no chat do jogo.</summary>
    public static bool WasSent(string text)
    {
        var clean = Clean(text);
        lock (Sync)
        {
            return Recent.TryGetValue(clean, out var at) && DateTimeOffset.UtcNow - at < RepeatWindow;
        }
    }

    /// <summary>Põe na fila (sem esperar).</summary>
    public static void Say(string? text, SpeechKind kind) => _ = Enqueue(text, kind);

    /// <summary>Põe na fila e espera sair: verdadeiro = saiu; falso = descartada (anti-spam, repetida, fila cheia).</summary>
    public static Task<bool> SayAsync(string? text, SpeechKind kind, CancellationToken ct) => Enqueue(text, kind).WaitAsync(ct);

    /// <summary>Envia a próxima mensagem, se já deu o tempo. Chame a cada tick (script principal).</summary>
    public static void Flush(ScriptContext ctx)
    {
        Item? item = null;
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            while (SentTimes.Count > 0 && now - SentTimes.Peek() > TimeSpan.FromMinutes(1))
            {
                SentTimes.Dequeue();
            }

            if (Pending.Count == 0 || now < _nextAt || SentTimes.Count >= MaxPerMinute)
            {
                return;
            }

            item = Pending.Dequeue();
            if (Rejects(item.Text, item.Kind, now) is { } reason)
            {
                ctx.Log.Debug($"chatbox: não disse \"{item.Text}\" ({reason}).");
                item.Done.TrySetResult(false);
                return;
            }

            var reading = TimeSpan.FromMilliseconds(Math.Clamp(item.Text.Length * 50, 2500, 6000));
            _nextAt = now + (reading > MinInterval ? reading : MinInterval);
            _lastSent = now;
            SentTimes.Enqueue(now);
            Recent[item.Text] = now;
            foreach (var old in Recent.Where(kv => now - kv.Value > RepeatWindow).Select(kv => kv.Key).ToList())
            {
                Recent.Remove(old);
            }
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info($"(sem player.chat) {item.Text}");
            item.Done.TrySetResult(true);
            return;
        }

        var sending = item;
        ctx.Fire(() => SendAsync(ctx, sending), "chatbox");
    }

    /// <summary>Uma linha só, sem "/" no começo (seria comando em outros jogos), até 144 caracteres (corta entre palavras).</summary>
    public static string Clean(string? text)
    {
        var line = (text ?? string.Empty).ReplaceLineEndings(" ").Trim().TrimStart('/').Trim();
        while (line.Contains("  ", StringComparison.Ordinal))
        {
            line = line.Replace("  ", " ", StringComparison.Ordinal);
        }

        if (line.Length <= MaxLength)
        {
            return line;
        }

        var cut = line.LastIndexOf(' ', MaxLength - 2);
        return (cut < MaxLength / 2 ? line[..(MaxLength - 1)] : line[..cut]).TrimEnd(' ', ',', ';', ':') + "…";
    }

    private static Task<bool> Enqueue(string? text, SpeechKind kind)
    {
        var clean = Clean(text);
        if (clean.Length == 0)
        {
            return Task.FromResult(false);
        }

        var item = new Item(clean, kind, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (Sync)
        {
            if (Rejects(clean, kind, DateTimeOffset.UtcNow) is not null)
            {
                return Task.FromResult(false);
            }

            Pending.Enqueue(item);
            while (Pending.Count > MaxQueued)
            {
                Pending.Dequeue().Done.TrySetResult(false);
            }
        }

        return item.Done.Task;
    }

    // Dentro do lock.
    private static string? Rejects(string text, SpeechKind kind, DateTimeOffset now)
    {
        if (Recent.TryGetValue(text, out var at) && now - at < RepeatWindow)
        {
            return "repetida";
        }

        if (kind == SpeechKind.Proactive && now - _lastSent < ProactiveGap)
        {
            return "falou há menos de 20 s";
        }

        return null;
    }

    private static async Task SendAsync(ScriptContext ctx, Item item)
    {
        try
        {
            await ctx.Session.Player.ChatAsync(item.Text, ct: ctx.CancellationToken);
            ctx.Log.Info($"chatbox ← {item.Text}");
            item.Done.TrySetResult(true);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o chatbox recusou a mensagem: {ex.Message}");
            item.Done.TrySetResult(false);
        }
        catch (OperationCanceledException)
        {
            item.Done.TrySetResult(false);
        }
    }
}
