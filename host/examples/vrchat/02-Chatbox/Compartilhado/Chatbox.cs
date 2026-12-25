// Chatbox — mensagens no chatbox do VRChat (Player.ChatAsync) respeitando o limite do jogo.
//
// O VRChat descarta (e pode bloquear por um tempo) mensagens de chatbox mandadas rápido demais. Aqui sai no máximo
// uma a cada 1,5 s: quem quer escrever chama Chatbox.Post(texto) — de qualquer componente, sem await — e a
// mensagem fica pendente; a mais nova substitui a que ainda não saiu (num chatbox de status, só a última importa).
// O script principal chama Chatbox.Flush(ctx) a cada tick e é ele quem envia de fato.
//
// Limites do chatbox: 144 caracteres e até 9 linhas (o texto é cortado aqui). Em outros jogos, Player.ChatAsync
// manda no chat normal; como "/" no começo vira comando em alguns deles (ex.: Minecraft), a barra é removida.
//
// Os componentes rodam em filas diferentes, por isso tudo aqui usa lock.

public static class Chatbox
{
    /// <summary>Intervalo mínimo entre duas mensagens (limite do VRChat, com folga).</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1.5);

    /// <summary>Tamanho máximo de uma mensagem do chatbox.</summary>
    public const int MaxLength = 144;

    private const int MaxLines = 9;

    private static readonly object Sync = new();
    private static DateTimeOffset _lastSent = DateTimeOffset.MinValue;
    private static string? _pending;
    private static long _sent;
    private static long _replaced;

    /// <summary>Mensagens enviadas desde que esta versão do projeto carregou.</summary>
    public static long SentCount
    {
        get
        {
            lock (Sync)
            {
                return _sent;
            }
        }
    }

    /// <summary>Mensagens que nem chegaram a sair (uma mais nova entrou no lugar).</summary>
    public static long ReplacedCount
    {
        get
        {
            lock (Sync)
            {
                return _replaced;
            }
        }
    }

    /// <summary>Agenda uma mensagem (sai no próximo Flush permitido pelo limite).</summary>
    public static void Post(string text)
    {
        var clean = Clean(text);
        if (clean.Length == 0)
        {
            return;
        }

        lock (Sync)
        {
            if (_pending is not null)
            {
                _replaced++;
            }

            _pending = clean;
        }
    }

    /// <summary>Envia a mensagem pendente, se houver e se o intervalo mínimo já passou. Chame a cada tick.</summary>
    public static void Flush(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            return;
        }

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
            _sent++;
        }

        // Dispara sem esperar: o tick não fica preso aguardando o jogo.
        ctx.Fire(() => SendAsync(ctx, text), "chatbox");
    }

    /// <summary>Texto pronto para o chatbox: sem "/" no começo, até 9 linhas e 144 caracteres.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var lines = text.Replace("\r", string.Empty).Split('\n');
        var clean = string.Join("\n", lines.Take(MaxLines)).Trim().TrimStart('/').Trim();
        return clean.Length <= MaxLength ? clean : clean[..(MaxLength - 1)] + "…";
    }

    private static async Task SendAsync(ScriptContext ctx, string text)
    {
        try
        {
            await ctx.Session.Player.ChatAsync(text, ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o chatbox recusou a mensagem: {ex.Message}");
        }
    }
}
