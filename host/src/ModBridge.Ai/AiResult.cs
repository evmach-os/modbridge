using ModBridge.Llm;

namespace ModBridge.Ai;

/// <summary>O resultado de um pedido de IA (<see cref="AiRequest.SendAsync"/>).</summary>
/// <param name="Text">A resposta (sem o raciocínio).</param>
/// <param name="Thinking">O raciocínio, quando ligado.</param>
/// <param name="Profile">Perfil que respondeu.</param>
/// <param name="Model">Modelo que respondeu ("" = desconhecido).</param>
/// <param name="FinishReason">fim · limite · cancelado · parada · ferramenta.</param>
/// <param name="ToolCalls">Ferramentas de jogo usadas pela IA.</param>
/// <param name="Metrics">Tempos e tokens do motor (nulo quando o motor não informou).</param>
/// <param name="Elapsed">Duração total, preparo (contexto, print) incluído.</param>
/// <param name="Outcome"><c>ok</c> ou <c>fallback</c> (respondeu um perfil da reserva).</param>
/// <param name="FallbackFrom">Perfil pedido, quando respondeu outro (reserva).</param>
/// <param name="RouteLabel">Rota escolhida pelo roteador (<see cref="AiRequest.RouteAsync"/>).</param>
/// <param name="ContextText">Tudo o que foi antes do pedido: contexto do jogo e blocos com rótulo.</param>
/// <param name="TraceId">Número da chamada no rastro (<see cref="AiTrace"/>); 0 com o rastro desligado.</param>
public sealed record AiResult(
    string Text,
    string Thinking,
    string Profile,
    string Model,
    string FinishReason,
    IReadOnlyList<AiToolCallRecord> ToolCalls,
    LlmMetrics? Metrics,
    TimeSpan Elapsed,
    string Outcome,
    string? FallbackFrom,
    string? RouteLabel,
    string ContextText,
    long TraceId);

/// <summary>Resultado de uma votação entre perfis (<see cref="AiRequest.VoteAsync{T}"/>).</summary>
/// <param name="Winner">A decisão da maioria (empate: a que veio primeiro na lista de perfis).</param>
/// <param name="Ballots">Os votos, na ordem da lista (perfil que falhou conta como voto com erro).</param>
/// <param name="Agreement">Fração dos votos que ficou com o vencedor (0 a 1).</param>
public sealed record AiVote<T>(T Winner, IReadOnlyList<AiBallot<T>> Ballots, double Agreement);

/// <summary>Um voto de uma votação.</summary>
/// <param name="Profile">Perfil que votou.</param>
/// <param name="Value">A decisão (padrão de <typeparamref name="T"/> se falhou).</param>
/// <param name="Ok">O perfil respondeu?</param>
/// <param name="Error">Por que falhou.</param>
/// <param name="Elapsed">Duração do voto.</param>
public sealed record AiBallot<T>(string Profile, T? Value, bool Ok, string? Error, TimeSpan Elapsed);
