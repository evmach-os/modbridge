using ModBridge.Llm;

namespace ModBridge.Ai;

/// <summary>Uma chamada de IA registrada no rastro (<see cref="AiTrace"/>).</summary>
/// <param name="Id">Número da chamada (crescente no processo).</param>
/// <param name="Time">Quando terminou.</param>
/// <param name="Source">Quem chamou (script, ação, <c>cérebro:&lt;nome&gt;</c>).</param>
/// <param name="SessionId">Sessão de jogo.</param>
/// <param name="Profile">Perfil que respondeu (ou o pedido, na falha).</param>
/// <param name="Model">Modelo do motor ("" = desconhecido; <c>provedor:modelo</c> = online — ver <see cref="AiCallRecord.Provider"/>).</param>
/// <param name="Kind"><c>ask</c> · <c>decide</c> · <c>stream</c> · <c>vote</c> · <c>route</c> · <c>brain</c> · <c>tools</c>.</param>
/// <param name="System">System enviado.</param>
/// <param name="Context">Tudo o que foi antes do pedido: contexto do jogo e blocos com rótulo.</param>
/// <param name="Prompt">O pedido.</param>
/// <param name="ImageCount">Imagens enviadas.</param>
/// <param name="Image">A 1ª imagem codificada (JPEG/PNG) se tiver até 300 KB; só nas 20 chamadas mais recentes.</param>
/// <param name="Response">Resposta (nula na falha).</param>
/// <param name="Thinking">Raciocínio, quando ligado.</param>
/// <param name="ToolCalls">Ferramentas de jogo usadas.</param>
/// <param name="Metrics">Tempos e tokens do motor (nulo quando o motor não informou).</param>
/// <param name="Elapsed">Duração total, preparo incluído.</param>
/// <param name="Outcome"><c>ok</c> · <c>fallback</c> · <c>error</c> · <c>cancelled</c> · <c>timeout</c> · <c>unavailable</c> · <c>rateLimited</c>.</param>
/// <param name="Error">Mensagem de erro, se houve.</param>
/// <param name="Tag">Marca do pedido (<c>AiRequest.Tag</c>).</param>
public sealed record AiCallRecord(
    long Id,
    DateTimeOffset Time,
    string Source,
    string SessionId,
    string Profile,
    string Model,
    string Kind,
    string System,
    string Context,
    string Prompt,
    int ImageCount,
    byte[]? Image,
    string? Response,
    string? Thinking,
    IReadOnlyList<AiToolCallRecord> ToolCalls,
    LlmMetrics? Metrics,
    TimeSpan Elapsed,
    string Outcome,
    string? Error,
    string? Tag)
{
    /// <summary>
    /// O provedor online que respondeu (<c>anthropic</c>, <c>openai</c>…; o que o motor informou, senão o prefixo do
    /// <see cref="Model"/> <c>provedor:modelo</c>); vazio = modelo local.
    /// </summary>
    public string Provider =>
        Metrics is { Provider.Length: > 0 } m ? m.Provider : AiMotors.OnlineProviderOf(Model) ?? string.Empty;

    /// <summary>O modelo é online (os dados do pedido saíram do computador, se a chamada chegou ao provedor).</summary>
    public bool IsOnline => Provider.Length > 0;

    /// <summary>Custo estimado em US$ (modelo online; nulo = local ou o provedor/tabela não informou).</summary>
    public double? CostUsd => Metrics is { CostUsd: > 0 } m ? m.CostUsd : null;
}

/// <summary>
/// Rastro das chamadas de IA do processo (anel com as 200 últimas; imagem só nas 20 mais recentes). Para o Studio e o
/// runtime, que rodam no contexto padrão — scripts não assinam <see cref="Recorded"/> (recarga a quente).
/// </summary>
public static class AiTrace
{
    /// <summary>Maior imagem guardada no rastro.</summary>
    internal const int MaxImageBytes = 300 * 1024;

    private const int Capacity = 200;
    private const int ImageSlots = 20;

    private static readonly object Gate = new();
    private static readonly List<AiCallRecord> Records = new(Capacity);
    private static long _lastId;

    /// <summary>Liga o rastro no processo (além de <see cref="AiSettings.Trace"/> de cada projeto).</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// Uma chamada foi registrada. Disparado fora de travas, na thread de quem chamou a IA; exceções dos assinantes
    /// são ignoradas.
    /// </summary>
    public static event Action<AiCallRecord>? Recorded;

    /// <summary>As <paramref name="max"/> chamadas mais recentes, em ordem cronológica (a mais nova por último).</summary>
    public static IReadOnlyList<AiCallRecord> Recent(int max = 100)
    {
        if (max <= 0)
        {
            return [];
        }

        lock (Gate)
        {
            var skip = Math.Max(0, Records.Count - max);
            return Records.Skip(skip).ToList();
        }
    }

    /// <summary>Esquece todas as chamadas.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Records.Clear();
        }
    }

    /// <summary>Próximo número de chamada.</summary>
    internal static long NextId() => Interlocked.Increment(ref _lastId);

    /// <summary>Guarda a chamada (o <see cref="AiCallRecord.Id"/> vem de <see cref="NextId"/>) e avisa os assinantes.</summary>
    internal static void Add(AiCallRecord record)
    {
        if (record.Image is { Length: > MaxImageBytes })
        {
            record = record with { Image = null };
        }

        lock (Gate)
        {
            if (Records.Count >= Capacity)
            {
                Records.RemoveRange(0, Records.Count - Capacity + 1);
            }

            Records.Add(record);
            var withImage = 0;
            for (var i = Records.Count - 1; i >= 0; i--)
            {
                if (Records[i].Image is null)
                {
                    continue;
                }

                withImage++;
                if (withImage > ImageSlots)
                {
                    Records[i] = Records[i] with { Image = null };
                }
            }
        }

        var handlers = Recorded;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<AiCallRecord>)handler)(record);
            }
            catch (Exception)
            {
                // assinante com erro não derruba a chamada de IA
            }
        }
    }
}
