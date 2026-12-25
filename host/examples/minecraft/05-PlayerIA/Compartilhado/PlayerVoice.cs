// PlayerVoice — a NARRAÇÃO no chat (opção "narrar"): o que ele decidiu e por quê, o que o nível 4 mudou, achados e o
// progresso — sem encher.
//
// - Tudo vai para o log ("narração: ..."); só vai para o chat com a opção "narrar" ligada e com player.chat.
// - No máximo uma fala a cada 10 s; as IMPORTANTES (troca de plano por perigo, reflexão, achado, morte, objetivo
//   cumprido) passam com 3 s de intervalo. A mesma frase não se repete em 90 s.
// - O chat do jogador é PÚBLICO num servidor: a narração é curta e nunca começa com "/" (viraria comando) nem "!".
// A fala sai em segundo plano (ctx.Fire): quem narra nunca espera o jogo — dá para narrar de dentro de um evento de plano.

public static class PlayerVoice
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ImportantEvery = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RepeatAfter = TimeSpan.FromSeconds(90);
    private const int MaxLength = 180;

    private static readonly object Sync = new();
    private static readonly Dictionary<string, DateTimeOffset> Said = new(StringComparer.Ordinal);
    private static DateTimeOffset _lastAt = DateTimeOffset.MinValue;

    /// <summary>Narra (log sempre; chat com "narrar" ligado e respeitando o ritmo).</summary>
    public static void Say(ScriptContext ctx, string? text, bool important = false)
    {
        var line = Clean(text);
        if (line.Length == 0)
        {
            return;
        }

        ctx.Log.Info($"narração: {line}");
        if (!PlayerOptions.Narrate(ctx) || !ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            return;
        }

        lock (Sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - _lastAt < (important ? ImportantEvery : Every))
            {
                return;
            }

            if (Said.TryGetValue(line, out var at) && now - at < RepeatAfter)
            {
                return;
            }

            _lastAt = now;
            Said[line] = now;
            if (Said.Count > 64)
            {
                foreach (var old in Said.Where(p => now - p.Value > RepeatAfter).Select(p => p.Key).ToList())
                {
                    Said.Remove(old);
                }
            }
        }

        var ct = ctx.CancellationToken;
        ctx.Fire(() => SendAsync(ctx, line, ct), "narrar no chat");
    }

    /// <summary>Texto limpo para o chat: uma linha, sem "/" ou "!" na frente, no máximo 180 caracteres.</summary>
    public static string Clean(string? text)
    {
        var line = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim().Trim('"');
        while (line.Length > 0 && line[0] is '/' or '!')
        {
            line = line[1..].TrimStart();
        }

        if (line.Length <= 1 || !line.Any(char.IsLetterOrDigit))
        {
            return string.Empty; // "-", "...": silêncio
        }

        return line.Length <= MaxLength ? line : line[..(MaxLength - 1)].TrimEnd() + "…";
    }

    private static async Task SendAsync(ScriptContext ctx, string line, CancellationToken ct)
    {
        try
        {
            await ctx.Session.Player.ChatAsync(line, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            Hero.WarnOnce(ctx, "narrar", $"não deu para narrar no chat ({ex.Message}); a narração fica só no log.");
        }
    }
}
