namespace ModBridge.Scripting;

/// <summary>
/// Nível 2 do aprendizado ("Escolher", APRENDIZADO-3-NIVEIS §9.2): o motor-llm escolhe a tática dos próximos segundos
/// numa lista de ações já válidas, sem gerar texto, e aprende com a recompensa que o modbridge manda depois. Implementado
/// por <c>MotorReflexChooser</c>. O runner dos reflexos obtém o chooser pelo mesmo caminho por onde os cérebros obtêm o
/// ambiente de IA (<see cref="ReflexChoosers"/>); sem IA ativa = nulo = só o nível 1.
/// </summary>
public interface IReflexChooser
{
    /// <summary>Motor vivo e com as capacidades <c>escolher</c>/<c>aprendizado</c> no modelo?</summary>
    bool IsAvailable(string? model);

    /// <summary>Escolhe entre as opções (nulo = sem resposta).</summary>
    Task<ReflexChoice?> ChooseAsync(ReflexChoiceRequest request, CancellationToken ct);

    /// <summary>Recompensa de uma decisão (parcial ou final; <paramref name="executed"/> falso = ignorada, não aprende).</summary>
    void Report(string decisionId, double reward, bool final, bool executed, IReadOnlyList<ReflexRewardPart> parts, string? note);

    /// <summary>Reaprende a camada da tarefa com recompensas novas por decisão (o usuário mudou um impacto).</summary>
    Task ReprocessAsync(string? model, string task, IReadOnlyList<ReflexReprocessItem> items, CancellationToken ct);

    /// <summary>O arquivo da tarefa (para pontos de restauração e exportar); nulo = nada.</summary>
    Task<byte[]?> ExportAsync(string? model, string task, CancellationToken ct);

    /// <summary>Volta o arquivo da tarefa.</summary>
    Task ImportAsync(string? model, string task, byte[] data, CancellationToken ct);

    /// <summary>Zera a tarefa no motor.</summary>
    Task ResetAsync(string? model, string task, CancellationToken ct);
}

/// <summary>Pedido de escolha ao motor.</summary>
/// <param name="Task">Tarefa (aprendizado por modelo e tarefa), ex.: <c>minecraft/parceiro/parceiro-combate</c>.</param>
/// <param name="Situation">Frase canônica da situação (sempre no mesmo formato).</param>
/// <param name="Options">Ações válidas agora (já filtradas).</param>
/// <param name="Exploration">Exploração permitida.</param>
/// <param name="Deadline">Prazo: venceu na fila → resposta atrasada.</param>
/// <param name="Model">Modelo (nulo = o da sessão, senão o padrão).</param>
/// <param name="SessionId">Sessão do motor a aproveitar (contexto/KV), se houver.</param>
/// <param name="Role">Papel curto ("Você é o parceiro do jogador...").</param>
public sealed record ReflexChoiceRequest(string Task, string Situation, IReadOnlyList<ReflexOption> Options,
    ReflexExploration Exploration, TimeSpan Deadline, string? Model, string? SessionId, string? Role);

/// <summary>Uma opção (a camada do motor aprende pelo nome).</summary>
public sealed record ReflexOption(string Name, string Description);

/// <summary>Exploração no motor: automática (pouca, só entre as plausíveis), desligada (perigo crítico) ou treino.</summary>
public enum ReflexExploration
{
    /// <summary>Explora pouco, só entre as plausíveis.</summary>
    Auto,

    /// <summary>Perigo crítico: sempre a melhor.</summary>
    Off,

    /// <summary>Modo treino: explora mais (ainda só entre as plausíveis).</summary>
    Training,
}

/// <summary>A escolha do motor.</summary>
/// <param name="DecisionId">Id da decisão no motor (usado em <see cref="IReflexChooser.Report"/>).</param>
/// <param name="Chosen">A opção escolhida.</param>
/// <param name="Explored">Escolhida para explorar?</param>
/// <param name="Probabilities">Probabilidade final de cada opção (LLM + camada aprendida).</param>
/// <param name="LlmProbabilities">Só a do LLM.</param>
/// <param name="Experiences">Quantas experiências parecidas pesaram.</param>
/// <param name="QueueMs">Tempo na fila (ms).</param>
/// <param name="ComputeMs">Tempo de cálculo (ms).</param>
/// <param name="Late">Não calculou (venceu o prazo na fila).</param>
public sealed record ReflexChoice(string DecisionId, string Chosen, bool Explored, IReadOnlyDictionary<string, double> Probabilities,
    IReadOnlyDictionary<string, double> LlmProbabilities, int Experiences, int QueueMs, int ComputeMs, bool Late);

/// <summary>Uma parte da recompensa (qual impacto, quanto, detalhe).</summary>
public sealed record ReflexRewardPart(string Impact, double Value, string? Detail);

/// <summary>Recompensa recalculada de uma decisão (Reprocessar).</summary>
public sealed record ReflexReprocessItem(string DecisionId, double Reward, IReadOnlyList<ReflexRewardPart> Parts);
