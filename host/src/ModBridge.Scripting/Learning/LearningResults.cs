namespace ModBridge.Scripting;

// Resultados do painel "Aprendizado" (APRENDIZADO-3-NIVEIS §9.3). Os nomes das propriedades, em camelCase no JSON, são
// os da tabela de RPCs. Datas em ms desde 1970 (UTC). Números não finitos (ex.: −∞ de uma trava) viram nulo.

/// <summary>Estado do nível 2 (motor) de um reflexo.</summary>
/// <param name="Available">Motor vivo com as capacidades <c>escolher</c>/<c>aprendizado</c>?</param>
/// <param name="Model">Modelo pedido (nulo = o do perfil de IA).</param>
/// <param name="Calls">Pedidos de escolha ao motor no último minuto.</param>
/// <param name="LatencyMsAvg">Latência média (ms).</param>
/// <param name="OnTimePct">Respostas no prazo (%).</param>
/// <param name="LastError">Último erro.</param>
public sealed record LearningLevel2Info(bool Available, string? Model, long Calls, double? LatencyMsAvg, double? OnTimePct, string? LastError);

/// <summary>Um reflexo na lista (<c>learning/list</c>).</summary>
/// <param name="AvgRewardRecent">Recompensa média das decisões fechadas nos últimos 10 min.</param>
/// <param name="ExplorationRecent">Fração (0 a 1) das decisões dos últimos 10 min que exploraram.</param>
/// <param name="Level2">Nível 2 (nulo = o reflexo não usa o motor).</param>
/// <param name="Name">Nome do reflexo.</param>
/// <param name="Task">Tarefa no motor.</param>
/// <param name="Running">Rodando agora.</param>
/// <param name="Enabled">Ligado.</param>
/// <param name="Training">Modo treino.</param>
/// <param name="Decisions">Quantidade de decisões.</param>
public sealed record LearningReflexSummary(
    string Name,
    string Task,
    bool Running,
    bool Enabled,
    bool Training,
    long Decisions,
    double? AvgRewardRecent,
    double? ExplorationRecent,
    LearningLevel2Info? Level2);

/// <summary>Uma característica com o valor (e o rótulo, quando conhecido).</summary>
public sealed record LearningFeatureValue(string Name, string? Label, string Value);

/// <summary>A nota de uma ação agora (<c>learning/now</c>).</summary>
/// <param name="BlockedBy"><c>condição</c> | <c>intervalo</c> | <c>proibido</c> | <c>trava</c> (nulo = permitida).</param>
/// <param name="Action">A ação.</param>
/// <param name="Score">Nota do nível 1.</param>
/// <param name="Allowed">Pode agir agora (não bloqueada).</param>
/// <param name="Prob">Probabilidade final do nível 2 (0 a 1).</param>
/// <param name="ProbLlm">Probabilidade só do LLM (0 a 1).</param>
public sealed record LearningActionScore(string Action, double? Score, bool Allowed, string? BlockedBy, double? Prob, double? ProbLlm);

/// <summary>A situação ao vivo (<c>learning/now</c>).</summary>
/// <param name="DecidedBy"><c>reflexo</c> | <c>motor</c> | <c>emergencia</c> | <c>nenhum</c>.</param>
/// <param name="At">Quando (ms Unix).</param>
/// <param name="CurrentAction">A ação atual.</param>
/// <param name="TacticUntil">Até quando vale a tática do nível 2 (ms Unix).</param>
/// <param name="Critical">Perigo crítico (sem exploração).</param>
/// <param name="Key">A chave da situação.</param>
/// <param name="Features">As características.</param>
/// <param name="Scores">A nota de cada ação.</param>
public sealed record LearningNowInfo(
    long? At,
    string DecidedBy,
    string? CurrentAction,
    long? TacticUntil,
    bool Critical,
    string? Key,
    IReadOnlyList<LearningFeatureValue> Features,
    IReadOnlyList<LearningActionScore> Scores)
{
    /// <summary>Nada decidido (projeto parado ou nada percebido).</summary>
    public static LearningNowInfo None { get; } = new(null, LearningDecidedBy.None, null, null, false, null, [], []);
}

/// <summary>Valores de <see cref="LearningNowInfo.DecidedBy"/>.</summary>
public static class LearningDecidedBy
{
    public const string Reflex = "reflexo";
    public const string Motor = "motor";
    public const string Emergency = "emergencia";
    public const string None = "nenhum";
}

/// <summary>Uma alternativa de uma decisão (nota do nível 1; probabilidades do nível 2).</summary>
public sealed record LearningAlternative(string Action, double? Score, double? Prob, double? ProbLlm);

/// <summary>Uma recompensa que chegou depois da decisão (já com a fração de crédito dela).</summary>
public sealed record LearningRewardInfo(string Impact, double Value, string? Detail, long At);

/// <summary>Uma característica que pesou na escolha.</summary>
public sealed record LearningWhy(string Feature, double? Weight);

/// <summary>Uma decisão (<c>learning/decisions</c>).</summary>
/// <param name="Level">0 = emergência, 1 = reflexo, 2 = motor.</param>
/// <param name="Total">Retorno <c>G</c> (soma das recompensas creditadas).</param>
/// <param name="Closed">Fechada (já aprendeu)?</param>
/// <param name="Executed">Executada? (nível 2 atrasado = não.)</param>
/// <param name="Id">Identificador.</param>
/// <param name="At">Quando (ms Unix).</param>
/// <param name="Action">A ação.</param>
/// <param name="Explored">Foi exploração.</param>
/// <param name="Key">A chave da situação.</param>
/// <param name="Features">As características.</param>
/// <param name="Alternatives">As alternativas com nota/probabilidade.</param>
/// <param name="Rewards">As recompensas que chegaram depois.</param>
/// <param name="Why">As características que mais pesaram.</param>
public sealed record LearningDecisionInfo(
    long Id,
    long At,
    int Level,
    string Action,
    bool Explored,
    string? Key,
    IReadOnlyList<LearningFeatureValue> Features,
    IReadOnlyList<LearningAlternative> Alternatives,
    IReadOnlyList<LearningRewardInfo> Rewards,
    double Total,
    bool Closed,
    bool Executed,
    IReadOnlyList<LearningWhy> Why);

/// <summary>O viés de uma ação.</summary>
public sealed record LearningBias(string Action, double Weight);

/// <summary>Uma célula do mapa de pesos.</summary>
/// <param name="Weight">Peso em vigor (−1e9 = proibida pela trava).</param>
/// <param name="Count">Quantas vezes aprendeu.</param>
/// <param name="LockValue">Valor da trava (nulo = sem trava; −1e9 = "proibido", −∞).</param>
/// <param name="Forbidden">Travada em "proibido" (a ação sai da lista quando a característica está presente).</param>
/// <param name="Action">A ação.</param>
/// <param name="Locked">Travado no Studio.</param>
public sealed record LearningWeightCell(string Action, double? Weight, long Count, bool Locked, double? LockValue, bool Forbidden);

/// <summary>Uma linha do mapa de pesos (uma característica=valor).</summary>
public sealed record LearningWeightRow(string Feature, string Value, string? Label, long Count, IReadOnlyList<LearningWeightCell> Cells);

/// <summary>O mapa de pesos (<c>learning/weights</c>).</summary>
public sealed record LearningWeightsInfo(IReadOnlyList<string> Actions, IReadOnlyList<LearningBias> Bias, IReadOnlyList<LearningWeightRow> Rows);

/// <summary>Um impacto (<c>learning/impacts</c>).</summary>
/// <param name="Kind"><c>evento</c> | <c>continuo</c> | <c>manual</c>.</param>
/// <param name="Value">Valor em vigor (por unidade, por vez ou por segundo).</param>
/// <param name="PerAmount">O valor é por unidade de um dado do evento (ex.: por ponto de dano)?</param>
/// <param name="Id">Identificador.</param>
/// <param name="Label">Rótulo para mostrar.</param>
/// <param name="Description">Descrição curta.</param>
/// <param name="WindowS">Janela do crédito, em segundos.</param>
/// <param name="HalfLifeS">Meia-vida do crédito, em segundos.</param>
/// <param name="Causal">Crédito causal (pela entidade envolvida).</param>
/// <param name="Enabled">Ligado.</param>
/// <param name="DefaultValue">O valor declarado no código.</param>
/// <param name="Overridden">Alterado no Studio.</param>
public sealed record LearningImpactInfo(
    string Id,
    string Label,
    string Kind,
    string Description,
    double Value,
    bool PerAmount,
    double WindowS,
    double HalfLifeS,
    bool Causal,
    bool Enabled,
    double DefaultValue,
    bool Overridden);

/// <summary>Um peso de bom senso (<c>learning/priors</c>).</summary>
public sealed record LearningPriorInfo(string Feature, string Value, string Action, double Weight, double? DefaultWeight, bool Overridden);

/// <summary>Uma regra do código.</summary>
/// <param name="Kind"><c>proibir</c> | <c>emergencia</c>.</param>
/// <param name="Action">A ação.</param>
/// <param name="Description">Descrição curta.</param>
public sealed record LearningRuleInfo(string Kind, string Action, string Description);

/// <summary>Bom senso e regras (<c>learning/priors</c>).</summary>
public sealed record LearningPriorsInfo(IReadOnlyList<LearningPriorInfo> Priors, IReadOnlyList<LearningRuleInfo> Rules);

/// <summary>Um ponto da curva (<c>learning/curve</c>): um minuto.</summary>
public sealed record LearningCurvePoint(long At, double? AvgReward, int Decisions, double? Exploration);

/// <summary>Um ponto de restauração.</summary>
public sealed record LearningSnapshotInfo(string Id, string Label, long At, long Decisions, bool IncludesMotor);

/// <summary>Resposta simples.</summary>
public sealed record LearningOk(bool Ok, string? Id = null);

/// <summary>Resultado do Reprocessar.</summary>
/// <param name="Decisions">Decisões recalculadas.</param>
/// <param name="MotorSent">Recompensas novas mandadas ao motor.</param>
public sealed record LearningReprocessResult(int Decisions, int MotorSent);
