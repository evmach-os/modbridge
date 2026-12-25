// Nível 2 "Escolher" (versão 2 do contrato, PROPOSTA do modbridge — docs/propostas/MOTOR-LLM-ESCOLHER.md §4): os tipos
// públicos do cliente. O motor escolhe uma opção numa lista já filtrada (uma leitura, sem gerar texto) e aprende, por
// (modelo, tarefa), com as recompensas que o modbridge manda depois (Resultado). Nada aqui guarda objeto de script.

using MotorLlm.Protocolo.V1;

namespace ModBridge.Llm;

/// <summary>Quanto o motor pode explorar numa escolha (o modbridge decide a cada pedido).</summary>
public enum LlmExploration
{
    /// <summary>Explora pouco, só entre as opções plausíveis (palpite do modelo ≥ 10%).</summary>
    Auto,

    /// <summary>Não explora: sempre a melhor (perigo crítico).</summary>
    Off,

    /// <summary>Explora mais (modo treino), ainda só entre as plausíveis.</summary>
    Training,
}

/// <summary>Uma opção do <see cref="MotorLlmClient.ChooseAsync"/>.</summary>
/// <param name="Name">Nome estável (ex.: <c>recuar</c>): a camada do motor aprende por este nome.</param>
/// <param name="Description">Descrição curta para o modelo (ex.: <c>afasta-se 3 blocos da ameaça</c>).</param>
public sealed record LlmChoiceOption(string Name, string Description = "");

/// <summary>
/// A resposta do <c>Escolher</c>. <see cref="Late"/> = não houve escolha (o prazo venceu na fila do motor, ou aqui no
/// cliente): <see cref="DecisionId"/> e <see cref="Chosen"/> ficam vazios e as probabilidades, vazias.
/// </summary>
/// <param name="RequestId">O <c>pedido_id</c> do pedido no canal.</param>
/// <param name="DecisionId">Identificador da decisão no motor (vai no <see cref="MotorLlmClient.ReportOutcome"/>); vazio quando atrasada.</param>
/// <param name="Chosen">O nome da opção escolhida (vazio quando atrasada).</param>
/// <param name="Explored">A escolhida não é a melhor: foi para aprender (exploração).</param>
/// <param name="Probabilities">Probabilidade final de cada opção (modelo + camada aprendida), da maior para a menor.</param>
/// <param name="LlmProbabilities">Só o palpite do modelo, por opção.</param>
/// <param name="Experiences">Quantas experiências parecidas pesaram na camada aprendida.</param>
/// <param name="QueueMs">Espera na fila do motor, em ms (na atrasada do cliente: o tempo que o cliente esperou).</param>
/// <param name="ComputeMs">Tempo de cálculo no motor, em ms.</param>
/// <param name="Late">Não calculou a tempo (prazo).</param>
public sealed record LlmChoice(
    string RequestId,
    string DecisionId,
    string Chosen,
    bool Explored,
    IReadOnlyDictionary<string, double> Probabilities,
    IReadOnlyDictionary<string, double> LlmProbabilities,
    int Experiences,
    int QueueMs,
    int ComputeMs,
    bool Late)
{
    /// <summary>O modelo que escolheu (o aprendizado é dele); vazio se o motor não informou.</summary>
    public string Model { get; init; } = "";

    /// <summary>
    /// A atrasada foi decidida aqui no cliente (o prazo venceu antes da resposta chegar), não pelo motor. Se a escolha
    /// chegar depois, o cliente fecha a decisão sozinho com <c>Resultado(executada = false)</c>: não há o que reportar.
    /// </summary>
    public bool LateOnClient { get; init; }

    internal static LlmChoice From(Escolha e) => new(
        e.PedidoId,
        e.DecisaoId,
        e.Escolhida,
        e.Explorou,
        LlmLearningConversion.Probabilities(e.Probabilidades),
        LlmLearningConversion.Probabilities(e.ProbabilidadesLlm),
        (int)e.Experiencias,
        (int)e.MsFila,
        (int)e.MsCalculo,
        e.Atrasada)
    {
        Model = e.Modelo,
    };

    internal static LlmChoice LateHere(string requestId, int waitedMs) => new(
        requestId,
        "",
        "",
        false,
        LlmLearningConversion.Empty,
        LlmLearningConversion.Empty,
        0,
        waitedMs,
        0,
        true)
    {
        LateOnClient = true,
    };
}

/// <summary>Uma parte da recompensa de uma decisão (o "porquê"), mostrada no menu Aprendizado do motor.</summary>
/// <param name="Impact">O impacto (ex.: <c>matou_hostil</c>).</param>
/// <param name="Value">O valor, já com a fração de crédito desta decisão (ex.: <c>2.25</c>).</param>
/// <param name="Detail">Detalhe livre (ex.: <c>creeper #77</c>).</param>
public sealed record LlmRewardPart(string Impact, double Value, string Detail = "");

/// <summary>A recompensa nova de uma decisão, para <see cref="MotorLlmClient.ReprocessAsync"/> (o usuário mudou um impacto).</summary>
/// <param name="DecisionId">A decisão (o <see cref="LlmChoice.DecisionId"/>).</param>
/// <param name="Reward">O total novo da decisão.</param>
/// <param name="Parts">As partes do total novo.</param>
public sealed record LlmReprocessItem(string DecisionId, double Reward, IReadOnlyList<LlmRewardPart> Parts);

/// <summary>Uma tarefa de aprendizado do motor (por modelo e tarefa): o resumo da lista.</summary>
/// <param name="Model">O modelo (o aprendizado é dele).</param>
/// <param name="Task">A tarefa (ex.: <c>minecraft/parceiro/combate</c>).</param>
/// <param name="Experiences">Decisões aprendidas (com final e executadas).</param>
/// <param name="RecentAverageReward">Recompensa média das experiências recentes.</param>
/// <param name="RecentExploration">Fração das decisões recentes que exploraram (0..1).</param>
/// <param name="LastActivity">Última atividade; nulo se o motor não informou.</param>
public sealed record LlmLearningTask(
    string Model,
    string Task,
    long Experiences,
    double RecentAverageReward,
    double RecentExploration,
    DateTimeOffset? LastActivity)
{
    /// <summary>Todas as decisões registradas (inclui ignoradas e expiradas).</summary>
    public long Decisions { get; init; }

    /// <summary>Decisões esperando o resultado final.</summary>
    public int Open { get; init; }

    internal static LlmLearningTask From(ResumoTarefa? r) => r is null
        ? new("", "", 0, 0, 0, null)
        : new(
            r.Modelo,
            r.Tarefa,
            (long)r.Experiencias,
            r.RecompensaMediaRecente,
            r.ExploracaoRecente,
            LlmLearningConversion.Instant(r.UltimaAtividadeUnixMs))
        {
            Decisions = (long)r.Decisoes,
            Open = (int)r.Abertas,
        };
}

/// <summary>Um ponto da curva de uma tarefa ("está melhorando?").</summary>
/// <param name="At">Início do intervalo (minuto).</param>
/// <param name="AverageReward">Recompensa média no intervalo.</param>
/// <param name="Decisions">Decisões no intervalo.</param>
public sealed record LlmLearningPoint(DateTimeOffset At, double AverageReward, int Decisions);

/// <summary>Uma decisão registrada no motor, com o retorno que o modbridge mandou.</summary>
/// <param name="DecisionId">A decisão.</param>
/// <param name="At">Quando foi tomada.</param>
/// <param name="Situation">A frase da situação.</param>
/// <param name="Probabilities">Probabilidade final de cada opção.</param>
/// <param name="LlmProbabilities">Só o palpite do modelo.</param>
/// <param name="Chosen">A opção escolhida.</param>
/// <param name="Explored">Foi exploração.</param>
/// <param name="Executed">A escolha foi executada (falso = ignorada: não aprende).</param>
/// <param name="Reward">A recompensa recebida.</param>
/// <param name="Parts">As partes da recompensa.</param>
/// <param name="Note">A nota do resultado.</param>
public sealed record LlmLearningDecision(
    string DecisionId,
    DateTimeOffset? At,
    string Situation,
    IReadOnlyDictionary<string, double> Probabilities,
    IReadOnlyDictionary<string, double> LlmProbabilities,
    string Chosen,
    bool Explored,
    bool Executed,
    double Reward,
    IReadOnlyList<LlmRewardPart> Parts,
    string Note)
{
    /// <summary><c>aberta</c> | <c>aprendida</c> | <c>ignorada</c> | <c>expirada</c> (vazio se o motor não informou).</summary>
    public string State { get; init; } = "";

    /// <summary>Quantas experiências parecidas pesaram na escolha.</summary>
    public int Experiences { get; init; }

    /// <summary>Tempo de cálculo da escolha, em ms.</summary>
    public int ComputeMs { get; init; }

    internal static LlmLearningDecision From(DecisaoRegistrada d) => new(
        d.DecisaoId,
        LlmLearningConversion.Instant(d.InstanteUnixMs),
        d.Situacao,
        LlmLearningConversion.Probabilities(d.Probabilidades),
        LlmLearningConversion.Probabilities(d.ProbabilidadesLlm),
        d.Escolhida,
        d.Explorou,
        d.Executada,
        d.Recompensa,
        d.Partes.Select(LlmLearningConversion.PartFromProto).ToList(),
        d.Nota)
    {
        State = d.Estado,
        Experiences = (int)d.Experiencias,
        ComputeMs = (int)d.MsCalculo,
    };
}

/// <summary>O detalhe de uma tarefa: resumo, curva e últimas decisões (da mais nova para a mais antiga).</summary>
/// <param name="Summary">O resumo.</param>
/// <param name="Curve">A curva da recompensa média.</param>
/// <param name="Recent">As últimas decisões, com o retorno do modbridge.</param>
public sealed record LlmLearningTaskDetail(LlmLearningTask Summary, IReadOnlyList<LlmLearningPoint> Curve, IReadOnlyList<LlmLearningDecision> Recent)
{
    internal static LlmLearningTaskDetail From(DetalheTarefa d) => new(
        LlmLearningTask.From(d.Resumo),
        d.Curva.Select(p => new LlmLearningPoint(LlmLearningConversion.Instant(p.InstanteUnixMs) ?? DateTimeOffset.UnixEpoch, p.RecompensaMedia, (int)p.Decisoes)).ToList(),
        d.Ultimas.Select(LlmLearningDecision.From).ToList());
}

/// <summary>
/// O arquivo de uma tarefa (<see cref="MotorLlmClient.ExportLearningTaskAsync"/> → <see cref="MotorLlmClient.ImportLearningTaskAsync"/>):
/// formato próprio do motor — guarde e devolva sem mexer.
/// </summary>
/// <param name="Model">O modelo da tarefa.</param>
/// <param name="Task">A tarefa.</param>
/// <param name="Content">O conteúdo (bytes opacos).</param>
public sealed record LlmLearningTaskFile(string Model, string Task, byte[] Content);

/// <summary>Conversões entre os tipos do nível 2 e o contrato.</summary>
internal static class LlmLearningConversion
{
    public static readonly IReadOnlyDictionary<string, double> Empty = new Dictionary<string, double>(StringComparer.Ordinal);

    /// <summary>As probabilidades na ordem do motor (o dicionário guarda a ordem de inserção); nome repetido: vale a 1ª.</summary>
    public static IReadOnlyDictionary<string, double> Probabilities(IEnumerable<ProbOpcao> list)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var p in list)
        {
            map.TryAdd(p.Nome, p.P);
        }

        return map;
    }

    public static LlmRewardPart PartFromProto(ParteRecompensa p) => new(p.Impacto, p.Valor, p.Detalhe);

    public static ParteRecompensa PartToProto(LlmRewardPart p) => new()
    {
        Impacto = p.Impact ?? "",
        Valor = (float)p.Value,
        Detalhe = p.Detail ?? "",
    };

    public static Exploracao Exploration(LlmExploration e) => e switch
    {
        LlmExploration.Off => Exploracao.Desligada,
        LlmExploration.Training => Exploracao.Treino,
        _ => Exploracao.Auto,
    };

    public static DateTimeOffset? Instant(long unixMs) => unixMs <= 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
}
