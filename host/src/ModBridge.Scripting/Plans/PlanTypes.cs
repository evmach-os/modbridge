namespace ModBridge.Scripting;

// ---------------------------------------------------------------------- planos (NIVEL-4-E-PLANOS §9.1)
// Habilidades simples ficam no projeto (ctx.Plans.RegisterSkill); a sequência (o plano) roda aqui, passo a passo, com
// condições, prazo, alternativas e o "parado"; o Studio mostra tudo na aba "Planos". Guia: docs/SCRIPTS.md §6.9.

/// <summary>
/// Um passo de um plano: chama uma habilidade registrada (<see cref="IPlans.RegisterSkill"/>) com argumentos.
/// </summary>
/// <param name="Id">Identificador único no plano (ex.: <c>"picareta_madeira"</c>); vazio = <c>passoN</c>.</param>
/// <param name="Skill">Habilidade registrada (ex.: <c>"obter"</c>, <c>"fabricar"</c>, <c>"minerar"</c>).</param>
/// <param name="Args">Argumentos da habilidade (nomes pt-BR, como as ferramentas da IA).</param>
/// <param name="Description">Texto curto em pt-BR (ex.: <c>"Fazer uma picareta de madeira"</c>).</param>
/// <param name="SkipIf">Condições (E): todas verdadeiras → o passo é pulado (ex.: <c>"tem:stone_pickaxe"</c>).</param>
/// <param name="DoneWhen">Sucesso extra além do resultado da habilidade (ex.: <c>"tem:raw_iron&gt;=3"</c>), conferido depois dela.</param>
/// <param name="Timeout">Prazo do passo (nulo = <see cref="PlanRun.DefaultStepTimeout"/>, 5 min).</param>
/// <param name="Alternatives">Se o passo falhar: estas, em ordem (a primeira que der certo vale).</param>
public sealed record PlanStep(
    string Id,
    string Skill,
    IReadOnlyDictionary<string, object?> Args,
    string Description,
    IReadOnlyList<string>? SkipIf = null,
    IReadOnlyList<string>? DoneWhen = null,
    TimeSpan? Timeout = null,
    IReadOnlyList<PlanStep>? Alternatives = null);

/// <summary>Um plano: objetivo e passos, em ordem.</summary>
/// <param name="Id">Identificador (ex.: <c>"obter_ferro#3"</c>); vazio = gerado.</param>
/// <param name="Goal">Objetivo em pt-BR (ex.: <c>"Conseguir 3 de ferro"</c>).</param>
/// <param name="Steps">Passos, em ordem.</param>
/// <param name="Origin">De onde veio: <c>receita</c> | <c>ia</c> | <c>reflexao</c> (<see cref="PlanOrigins"/>).</param>
/// <param name="Recipe">Nome da receita de origem, se veio de uma.</param>
public sealed record Plan(
    string Id,
    string Goal,
    IReadOnlyList<PlanStep> Steps,
    string Origin,
    string? Recipe = null);

/// <summary>Valores de <see cref="Plan.Origin"/>.</summary>
public static class PlanOrigins
{
    /// <summary>Montado por uma receita (em código ou em JSON).</summary>
    public const string Recipe = "receita";

    /// <summary>Composto pela IA (nível 3) com as habilidades registradas.</summary>
    public const string Ai = "ia";

    /// <summary>Trocado pelo nível 4 (refletir).</summary>
    public const string Reflection = "reflexao";
}

/// <summary>Resultado de uma habilidade.</summary>
/// <param name="Success">Deu certo?</param>
/// <param name="Reason">Por quê (principalmente quando falha; vai para o histórico e para o nível 4).</param>
/// <param name="Data">Dados livres (ex.: quantos itens conseguiu), guardados no histórico do passo.</param>
public sealed record SkillResult(bool Success, string? Reason = null, IReadOnlyDictionary<string, object?>? Data = null)
{
    /// <summary>Deu certo.</summary>
    public static SkillResult Ok(string? reason = null, IReadOnlyDictionary<string, object?>? data = null) => new(true, reason, data);

    /// <summary>Falhou, com o motivo.</summary>
    public static SkillResult Fail(string reason, IReadOnlyDictionary<string, object?>? data = null) => new(false, reason, data);
}

/// <summary>O que uma habilidade recebe enquanto roda um passo.</summary>
public interface ISkillContext
{
    /// <summary>O contexto de quem registrou a habilidade.</summary>
    ScriptContext Ctx { get; }

    /// <summary>A execução do plano.</summary>
    PlanRun Run { get; }

    /// <summary>O passo (ou a alternativa) que está rodando.</summary>
    PlanStep Step { get; }

    /// <summary>
    /// Andamento (ex.: <c>"minerando: 2/3"</c>, 0.66). Zera o relógio de "parado" (<see cref="PlanEventKind.Stalled"/>,
    /// 15 s sem andamento) e vira o evento <see cref="PlanEventKind.StepProgress"/>.
    /// </summary>
    /// <param name="detail">Texto curto em pt-BR.</param>
    /// <param name="progress">De 0 a 1, se souber.</param>
    void Report(string detail, double? progress = null);
}

/// <summary>
/// Os planos do projeto (<c>ctx.Plans</c>): habilidades, condições e receitas registradas pelos componentes, e as
/// execuções (um plano ativo por agente). Uma instância compartilhada por versão do projeto: a recarga (hot reload)
/// cancela os planos em andamento e as versões novas registram de novo. Guia: docs/SCRIPTS.md §6.9.
/// </summary>
public interface IPlans
{
    /// <summary>
    /// Registra (ou troca) uma habilidade. <paramref name="description"/> vai para a IA compor planos. A habilidade
    /// recebe os argumentos do passo e o token do passo (cancelado no prazo, ao cancelar o plano ou numa revisão).
    /// </summary>
    void RegisterSkill(string name, string description, Func<ISkillContext, ActionArgs, CancellationToken, Task<SkillResult>> run);

    /// <summary>
    /// Registra (ou troca) uma condição para <see cref="PlanStep.SkipIf"/>/<see cref="PlanStep.DoneWhen"/>: a condição
    /// <c>"tem:stone_pickaxe&gt;=1"</c> chama <c>test(ctx, "stone_pickaxe&gt;=1")</c>; <c>"noite"</c> chama <c>test(ctx, null)</c>;
    /// <c>"vida&gt;=50"</c> chama <c>test(ctx, "&gt;=50")</c>. Desconhecida ou com erro = falsa (e um aviso no log).
    /// </summary>
    void RegisterCondition(string name, Func<ScriptContext, string?, bool> test);

    /// <summary>
    /// Registra (ou troca) uma receita em código. Uma receita em JSON (<c>Planos/*.json</c>) com o mesmo nome vence.
    /// </summary>
    void RegisterRecipe(string name, string description, Func<ScriptContext, ActionArgs, Plan> build);

    /// <summary>Habilidades registradas (nome + descrição; vão para a IA compor planos).</summary>
    IReadOnlyList<SkillInfo> Skills { get; }

    /// <summary>Receitas válidas (as em código e as em JSON; a JSON vence no mesmo nome).</summary>
    IReadOnlyList<RecipeInfo> Recipes { get; }

    /// <summary>
    /// Começa um plano para o agente (ex.: <c>"parceiro"</c>). Um plano ativo por agente: o novo cancela o velho (e
    /// espera ele parar, até 5 s, antes do primeiro passo).
    /// </summary>
    /// <exception cref="InvalidOperationException">Esta versão do projeto está parando.</exception>
    PlanRun Start(string agent, Plan plan, PlanStartOptions? options = null);

    /// <summary>O plano ativo do agente (rodando ou esperando resposta), ou nulo.</summary>
    PlanRun? Active(string agent);

    /// <summary>Passo começou/progrediu/terminou/falhou/parado, revisão, pergunta, fim. Roda na thread do plano: seja rápido.</summary>
    event Action<PlanEvent>? Changed;

    /// <summary>
    /// Monta o plano de uma receita (JSON primeiro, depois código), com <c>{arg}</c> trocado pelos <paramref name="args"/>.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Receita desconhecida.</exception>
    /// <exception cref="InvalidOperationException">A receita é inválida ou falhou ao montar o plano.</exception>
    Plan BuildRecipe(string name, ActionArgs? args = null);

    /// <summary>Atalho: <see cref="BuildRecipe"/> + <see cref="Start"/>.</summary>
    PlanRun StartRecipe(string agent, string recipe, ActionArgs? args = null, PlanStartOptions? options = null);

    /// <summary>Os planos ativos de todos os agentes.</summary>
    IReadOnlyList<PlanRun> ActiveRuns { get; }
}

/// <summary>Opções de <see cref="IPlans.Start"/>.</summary>
/// <param name="Order">O pedido original, em texto (ex.: <c>"pega 3 de ferro pra mim"</c>).</param>
/// <param name="OrderFrom">De quem veio o pedido.</param>
/// <param name="Said">O que o personagem respondeu ao aceitar.</param>
/// <param name="Reflect">O nível 4 (refletir) pode mexer neste plano?</param>
public sealed record PlanStartOptions(string? Order = null, string? OrderFrom = null, string? Said = null, bool Reflect = true);

/// <summary>Estado de uma execução (<see cref="PlanRun.Status"/>).</summary>
public enum PlanStatus
{
    /// <summary>Rodando.</summary>
    Running = 0,

    /// <summary>Todos os passos feitos (ou pulados).</summary>
    Succeeded = 1,

    /// <summary>Um passo falhou (com as alternativas) e ninguém salvou.</summary>
    Failed = 2,

    /// <summary>Cancelado (pelo projeto, pelo Studio, por um plano novo do mesmo agente ou pela recarga).</summary>
    Cancelled = 3,

    /// <summary>Esperando o dono responder sim/não (<see cref="PlanRun.Answer"/>).</summary>
    WaitingAnswer = 4,
}

/// <summary>Como um passo terminou (<see cref="PlanStepRecord.Status"/>).</summary>
public enum PlanStepStatus
{
    /// <summary>Deu certo (pela habilidade ou por uma alternativa).</summary>
    Succeeded = 0,

    /// <summary>Pulado (<see cref="PlanStep.SkipIf"/> verdadeiro).</summary>
    Skipped = 1,

    /// <summary>Falhou (habilidade, prazo, <see cref="PlanStep.DoneWhen"/> ou as alternativas).</summary>
    Failed = 2,

    /// <summary>Interrompido (plano cancelado, ou revisão/ajuste no meio do passo).</summary>
    Cancelled = 3,
}

/// <summary>Um passo feito (histórico da execução).</summary>
/// <param name="Index">Posição no plano.</param>
/// <param name="StepId">Id do passo.</param>
/// <param name="Skill">Habilidade.</param>
/// <param name="Description">Descrição do passo.</param>
/// <param name="Status">Como terminou.</param>
/// <param name="StartedAt">Quando começou (UTC).</param>
/// <param name="Duration">Quanto durou (com as alternativas).</param>
/// <param name="Reason">Motivo (falha, pulo, interrupção; as falhas das alternativas vêm juntas, separadas por "; ").</param>
/// <param name="Alternative">Id da alternativa que deu certo, se foi uma.</param>
/// <param name="Data">Dados que a habilidade devolveu.</param>
/// <param name="Detail">Último andamento informado (<see cref="ISkillContext.Report"/>) durante o passo.</param>
/// <param name="Progress">Último andamento de 0 a 1, se veio.</param>
public sealed record PlanStepRecord(
    int Index,
    string StepId,
    string Skill,
    string Description,
    PlanStepStatus Status,
    DateTimeOffset StartedAt,
    TimeSpan Duration,
    string? Reason = null,
    string? Alternative = null,
    IReadOnlyDictionary<string, object?>? Data = null,
    string? Detail = null,
    double? Progress = null)
{
    /// <summary>Quando terminou (UTC).</summary>
    public DateTimeOffset EndedAt => StartedAt + Duration;
}

/// <summary>Uma mudança no plano em andamento (o que o nível 4 mudou e por quê).</summary>
/// <param name="At">Quando (UTC).</param>
/// <param name="Verdict"><c>replanejar</c> | <c>ajustar</c> | <c>reforcar</c> | <c>desistir</c> | <c>perguntar</c> | <c>resposta</c> (<see cref="PlanRevisionKinds"/>).</param>
/// <param name="Reason">Motivo (em <c>resposta</c>: <c>sim</c> ou <c>não</c>).</param>
/// <param name="Said">O que foi dito ao jogador (ou a pergunta).</param>
/// <param name="StepId">Passo ajustado ou tentado de novo (em <c>ajustar</c>/<c>reforcar</c>).</param>
/// <param name="Args">Argumentos novos (em <c>ajustar</c>).</param>
/// <param name="Plan">O plano depois da mudança (em <c>replanejar</c>) ou o proposto (em <c>perguntar</c>).</param>
public sealed record PlanRevision(
    DateTimeOffset At,
    string Verdict,
    string Reason,
    string? Said = null,
    string? StepId = null,
    IReadOnlyDictionary<string, object?>? Args = null,
    Plan? Plan = null);

/// <summary>Valores de <see cref="PlanRevision.Verdict"/> (os vereditos do nível 4, mais a resposta do dono).</summary>
public static class PlanRevisionKinds
{
    /// <summary>Os passos que faltam foram trocados (<see cref="PlanRun.Revise"/>).</summary>
    public const string Replan = "replanejar";

    /// <summary>Os argumentos de um passo mudaram (<see cref="PlanRun.Adjust"/>).</summary>
    public const string Adjust = "ajustar";

    /// <summary>O passo que falhou vai ser tentado de novo.</summary>
    public const string Reinforce = "reforcar";

    /// <summary>O nível 4 desistiu do plano.</summary>
    public const string GiveUp = "desistir";

    /// <summary>Pergunta ao dono (<see cref="PlanStatus.WaitingAnswer"/>).</summary>
    public const string Ask = "perguntar";

    /// <summary>O dono respondeu (motivo <c>sim</c> ou <c>não</c>).</summary>
    public const string Answer = "resposta";
}

/// <summary>Tipo de <see cref="PlanEvent"/>.</summary>
public enum PlanEventKind
{
    /// <summary>O plano começou.</summary>
    Started = 0,

    /// <summary>Um passo (ou uma alternativa dele) começou.</summary>
    StepStarted = 1,

    /// <summary>A habilidade informou andamento (<see cref="ISkillContext.Report"/>).</summary>
    StepProgress = 2,

    /// <summary>Um passo foi pulado (<see cref="PlanStep.SkipIf"/>).</summary>
    StepSkipped = 3,

    /// <summary>Um passo deu certo.</summary>
    StepSucceeded = 4,

    /// <summary>Um passo falhou (com as alternativas), antes de o runner decidir o que fazer.</summary>
    StepFailed = 5,

    /// <summary>O passo está "parado": 15 s sem andamento nem fim. Não cancela; o nível 4 decide.</summary>
    Stalled = 6,

    /// <summary>O plano foi revisado (<see cref="PlanRun.Revise"/>, ou o nível 4 mandou tentar de novo).</summary>
    Revised = 7,

    /// <summary>Um passo foi ajustado (<see cref="PlanRun.Adjust"/>).</summary>
    Adjusted = 8,

    /// <summary>O plano espera o dono responder (<see cref="PlanStatus.WaitingAnswer"/>; a pergunta em <see cref="PlanEvent.Detail"/>).</summary>
    WaitingAnswer = 9,

    /// <summary>O dono respondeu (<see cref="PlanEvent.Detail"/> = <c>sim</c> ou <c>não</c>).</summary>
    Answered = 10,

    /// <summary>O plano terminou (<see cref="PlanRun.Status"/>: deu certo, falhou ou cancelado).</summary>
    Finished = 11,
}

/// <summary>Algo aconteceu num plano (<see cref="IPlans.Changed"/>).</summary>
/// <param name="Kind">O que aconteceu.</param>
/// <param name="Run">A execução.</param>
/// <param name="At">Quando (UTC).</param>
/// <param name="Step">O passo (ou alternativa), quando o evento é de passo.</param>
/// <param name="Record">O registro do passo, quando ele terminou.</param>
/// <param name="Detail">Texto (andamento, motivo, pergunta, resposta).</param>
/// <param name="Progress">Andamento de 0 a 1, se veio.</param>
public sealed record PlanEvent(
    PlanEventKind Kind,
    PlanRun Run,
    DateTimeOffset At,
    PlanStep? Step = null,
    PlanStepRecord? Record = null,
    string? Detail = null,
    double? Progress = null)
{
    /// <summary>O agente do plano (<see cref="PlanRun.Agent"/>).</summary>
    public string Agent => Run.Agent;
}

/// <summary>Uma habilidade registrada.</summary>
/// <param name="Name">Nome.</param>
/// <param name="Description">Para que serve (vai para a IA).</param>
public sealed record SkillInfo(string Name, string Description);

/// <summary>Uma receita (RPC <c>plans/recipes</c>).</summary>
/// <param name="Name">Nome (ex.: <c>obter_ferro</c>).</param>
/// <param name="Description">Descrição.</param>
/// <param name="Source"><c>codigo</c> | <c>json</c> (<see cref="PlanRecipeSources"/>).</param>
/// <param name="Path">Arquivo: o <c>.json</c> da receita, ou o <c>.cs</c> do componente que registrou a receita em código.</param>
/// <param name="ReadOnly">Só leitura (em código, ou JSON de um nativo vinculado: editar = "tornar seu").</param>
/// <param name="Error">JSON inválido: o porquê (a receita não pode ser usada).</param>
public sealed record RecipeInfo(
    string Name,
    string Description,
    string Source,
    string? Path = null,
    bool ReadOnly = false,
    string? Error = null);

/// <summary>Valores de <see cref="RecipeInfo.Source"/>.</summary>
public static class PlanRecipeSources
{
    /// <summary>Registrada em código (<see cref="IPlans.RegisterRecipe"/>).</summary>
    public const string Code = "codigo";

    /// <summary>Arquivo <c>Planos/*.json</c>.</summary>
    public const string Json = "json";
}
