// Chatbox — fila curta de mensagens para o chatbox do VRChat, com o limite do jogo.
//
// Chatbox.Say(texto) só põe na fila (de qualquer componente, sem await); o script principal chama Chatbox.Flush(ctx)
// a cada tick e é ele quem envia. Diferente do exemplo 05 (onde a mensagem mais nova substitui a anterior), aqui as
// mensagens saem EM ORDEM — as boas-vindas têm duas ou três linhas — com tempo para ler entre uma e outra (2,5 a 6 s,
// nunca menos que o limite de 1,5 s do VRChat). Texto longo ou com várias linhas vira vários pedaços de até 144
// caracteres; "/" no começo é removida. Cabem 6 mensagens na fila (passou disso, a mais velha sai).

public static class Chatbox
{
    public const int MaxLength = 144;
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1.5);
    private const int MaxQueued = 6;

    private static readonly object Sync = new();
    private static readonly Queue<string> Pending = new();
    private static DateTimeOffset _nextAt = DateTimeOffset.MinValue;

    /// <summary>Põe o texto na fila (quebrado em pedaços de até 144 caracteres).</summary>
    public static void Say(string? text)
    {
        var parts = Split(text);
        lock (Sync)
        {
            foreach (var part in parts)
            {
                Pending.Enqueue(part);
            }

            while (Pending.Count > MaxQueued)
            {
                Pending.Dequeue();
            }
        }
    }

    /// <summary>Envia a próxima mensagem, se já deu o tempo. Chame a cada tick (script principal).</summary>
    public static void Flush(ScriptContext ctx)
    {
        string text;
        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (Pending.Count == 0 || now < _nextAt)
            {
                return;
            }

            text = Pending.Dequeue();
            var reading = TimeSpan.FromMilliseconds(Math.Clamp(text.Length * 50, 2500, 6000));
            _nextAt = now + (reading > MinInterval ? reading : MinInterval);
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info($"(sem player.chat) {text}");
            return;
        }

        ctx.Fire(() => SendAsync(ctx, text), "chatbox");
    }

    /// <summary>Quebra o texto em pedaços de até 144 caracteres: por linha e, se preciso, entre palavras.</summary>
    public static IReadOnlyList<string> Split(string? text)
    {
        var parts = new List<string>();
        foreach (var raw in (text ?? string.Empty).Replace("\r", string.Empty).Split('\n'))
        {
            var line = raw.Trim().TrimStart('/').Trim();
            while (line.Length > MaxLength)
            {
                var cut = line.LastIndexOf(' ', MaxLength - 1);
                if (cut < MaxLength / 2)
                {
                    cut = MaxLength - 1;
                }

                parts.Add(line[..cut].TrimEnd());
                line = line[cut..].Trim();
            }

            if (line.Length > 0)
            {
                parts.Add(line);
            }
        }

        return parts;
    }

    private static async Task SendAsync(ScriptContext ctx, string text)
    {
        try
        {
            await ctx.Session.Player.ChatAsync(text, ct: ctx.CancellationToken);
            ctx.Log.Info($"chatbox ← {text}");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o chatbox recusou a mensagem: {ex.Message}");
        }
    }
}
