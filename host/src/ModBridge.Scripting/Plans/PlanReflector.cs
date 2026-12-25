namespace ModBridge.Scripting;

/// <summary>
/// Ponto de extensão do nível 4 (refletir, NIVEL-4-E-PLANOS §9.2) no runner dos planos: chamado ANTES de o runner
/// desistir de um passo que falhou (com as alternativas). Ligado em <see cref="PlanController.Reflector"/> (um por versão
/// do projeto; recebe a execução, com o agente). Nulo = o runner segue sozinho (o plano falha).
/// </summary>
/// <remarks>
/// O reflector pode aplicar a mudança sozinho (<see cref="PlanRun.Revise"/>, <see cref="PlanRun.Adjust"/>,
/// <see cref="PlanRun.Ask"/>) e devolver qualquer decisão (o runner vê que o plano mudou e recomeça do passo atual), ou
/// devolver a decisão para o runner aplicar (<see cref="ReflectionDecision"/>). Só é chamado em planos com
/// <see cref="PlanStartOptions.Reflect"/>; até 3 vezes por passo; com prazo de 90 s (passou = nulo).
/// <para>
/// <b>Pensar enquanto age</b> (<see cref="ThinkWhileActing"/>, o padrão): o runner não espera a decisão parado. Ele chama
/// o reflector em segundo plano e tenta o passo de novo na hora (a ação provisória); a decisão, quando chega, é aplicada
/// por cima da tentativa só se mudar algo e se o plano ainda estiver onde estava (<see cref="PlanCursor"/>) — senão é
/// descartada. A tentativa provisória que falhar antes da decisão faz o plano falhar (o padrão sem IA).
/// </para>
/// </remarks>
internal interface IPlanReflector
{
    /// <summary>
    /// Pensar enquanto age (<see cref="ReflectionOptions.ThinkWhileActing"/>)? Falso = o modo antigo: o runner espera a
    /// decisão sem rodar nada.
    /// </summary>
    bool ThinkWhileActing { get; }

    /// <summary>Um passo falhou: o que fazer? Nulo = o padrão do runner (o plano falha).</summary>
    /// <param name="run">A execução (plano atual, histórico, revisões, pedido).</param>
    /// <param name="failed">O registro do passo que falhou (motivo, alternativas tentadas).</param>
    /// <param name="ct">Cancelado se o plano for cancelado ou o prazo acabar.</param>
    Task<ReflectionDecision?> OnFailedAsync(PlanRun run, PlanStepRecord failed, CancellationToken ct);
}

/// <summary>
/// Onde o plano estava (os passos e o índice do atual) quando o nível 4 começou a pensar. Uma decisão tomada sobre um
/// cursor que já não vale (o plano foi revisado, ajustado, andou ou terminou) é velha: é revalidada ou descartada, nunca
/// aplicada num passo que não está mais rodando.
/// </summary>
/// <param name="Plan">O plano naquela hora (cada revisão ou ajuste cria outro).</param>
/// <param name="Index">O índice do passo atual naquela hora.</param>
internal readonly record struct PlanCursor(Plan Plan, int Index);

/// <summary>Valores de <see cref="ReflectionDecision.Verdict"/> (os mesmos do JSON do nível 4).</summary>
public static class ReflectionVerdicts
{
    /// <summary>Seguir como está: depois de uma falha, é o padrão do runner (o plano falha).</summary>
    public const string Continue = "seguir";

    /// <summary>Tentar o passo que falhou de novo, como está.</summary>
    public const string Reinforce = "reforcar";

    /// <summary>Mudar os argumentos de um passo (<see cref="ReflectionDecision.AdjustStep"/>; padrão: o que falhou) e tentar de novo.</summary>
    public const string Adjust = "ajustar";

    /// <summary>Trocar os passos que faltam (<see cref="ReflectionDecision.Plan"/>), a partir do que falhou.</summary>
    public const string Replan = "replanejar";

    /// <summary>Desistir: o plano falha com o motivo.</summary>
    public const string GiveUp = "desistir";

    /// <summary>
    /// Perguntar ao dono (<see cref="ReflectionDecision.Said"/> é a pergunta): o plano fica em
    /// <see cref="PlanStatus.WaitingAnswer"/> até <see cref="PlanRun.Answer"/>. Sim = aplica
    /// <see cref="ReflectionDecision.Plan"/> (se veio) ou tenta o passo de novo; não = o plano falha.
    /// </summary>
    public const string Ask = "perguntar";

    /// <summary>Os seis vereditos, na ordem do contrato.</summary>
    public static IReadOnlyList<string> All { get; } = [Continue, Reinforce, Adjust, Replan, GiveUp, Ask];
}

/// <summary>A decisão do nível 4 sobre um passo que falhou (<see cref="IPlanReflector.OnFailedAsync"/>).</summary>
/// <param name="Verdict"><c>seguir</c> | <c>reforcar</c> | <c>ajustar</c> | <c>replanejar</c> | <c>desistir</c> | <c>perguntar</c> (<see cref="ReflectionVerdicts"/>; outro = <c>seguir</c>).</param>
/// <param name="Reason">Motivo curto (vai para as revisões do plano).</param>
/// <param name="Said">Frase para o jogador (a pergunta, em <c>perguntar</c>).</param>
/// <param name="AdjustStep">Em <c>ajustar</c>: o passo (nulo = o que falhou).</param>
/// <param name="AdjustArgs">Em <c>ajustar</c>: os argumentos novos (juntados aos do passo).</param>
/// <param name="Plan">Em <c>replanejar</c> (obrigatório) e <c>perguntar</c> (opcional): os passos novos, a partir do que falhou.</param>
/// <param name="Lesson">Lição aprendida (quem grava na memória é o nível 4; o runner ignora).</param>
public sealed record ReflectionDecision(
    string Verdict,
    string Reason,
    string? Said = null,
    string? AdjustStep = null,
    IReadOnlyDictionary<string, object?>? AdjustArgs = null,
    Plan? Plan = null,
    string? Lesson = null)
{
    /// <summary>
    /// Pensar enquanto age: o runner chama depois de aplicar (ou descartar) a decisão — aplicada?, e por que não. É aí
    /// que o nível 4 fala e grava o registro (uma decisão descartada não é dita). Nulo = ninguém precisa saber.
    /// </summary>
    internal Action<bool, string?>? Settle { get; init; }
}
