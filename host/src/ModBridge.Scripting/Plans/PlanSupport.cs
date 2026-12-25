using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ModBridge.Scripting;

/// <summary>
/// Condições dos planos (<see cref="PlanStep.SkipIf"/>, <see cref="PlanStep.DoneWhen"/>): <c>nome:arg</c>, <c>nome</c> ou
/// <c>nome&lt;op&gt;valor</c> (ex.: <c>tem:raw_iron&gt;=3</c>, <c>noite</c>, <c>vida&gt;=50</c>); <c>!</c> na frente nega.
/// </summary>
internal static class PlanConditions
{
    /// <summary>
    /// Separa o nome (letras, dígitos e <c>_</c>) do argumento: depois de <c>:</c>, ou o resto do texto (<c>"&gt;=50"</c>).
    /// Nulo = condição vazia.
    /// </summary>
    public static (string Name, string? Arg, bool Negated)? Parse(string? condition)
    {
        var text = condition?.Trim() ?? string.Empty;
        var negated = false;
        while (text.StartsWith('!'))
        {
            negated = !negated;
            text = text[1..].TrimStart();
        }

        if (text.Length == 0)
        {
            return null;
        }

        var end = 0;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }

        if (end == 0)
        {
            // Sem nome reconhecível: o texto inteiro vira o nome (desconhecido = falso).
            return (text, null, negated);
        }

        var name = text[..end];
        var rest = text[end..].Trim();
        if (rest.StartsWith(':'))
        {
            rest = rest[1..].Trim();
        }

        return (name, rest.Length == 0 ? null : rest, negated);
    }
}

/// <summary>Conversões dos planos para JSON (Studio, histórico em disco) sem segurar tipos dos scripts.</summary>
internal static class PlanJson
{
    /// <summary>Opções do histórico em disco e da leitura (só tipos do host; camelCase).</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonElement s_null = JsonSerializer.SerializeToElement<object?>(null);

    /// <summary>Nome de um estado do plano: <c>running</c> | <c>succeeded</c> | <c>failed</c> | <c>cancelled</c> | <c>waitingAnswer</c>.</summary>
    public static string StatusName(PlanStatus status) => status switch
    {
        PlanStatus.Running => "running",
        PlanStatus.Succeeded => "succeeded",
        PlanStatus.Failed => "failed",
        PlanStatus.Cancelled => "cancelled",
        PlanStatus.WaitingAnswer => "waitingAnswer",
        _ => "running",
    };

    /// <summary>
    /// Nome de um estado de passo para o Studio: <c>done</c> | <c>skipped</c> | <c>failed</c> (interrompido também vira
    /// <c>failed</c>, com o motivo); <c>running</c> é o passo atual.
    /// </summary>
    public static string StepStatusName(PlanStepStatus status) => status switch
    {
        PlanStepStatus.Succeeded => "done",
        PlanStepStatus.Skipped => "skipped",
        _ => "failed",
    };

    /// <summary>Milissegundos Unix.</summary>
    public static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();

    /// <summary>Argumentos como JSON (cópias independentes).</summary>
    public static IReadOnlyDictionary<string, JsonElement> Args(IReadOnlyDictionary<string, object?>? args)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (args is null)
        {
            return result;
        }

        foreach (var (key, value) in args)
        {
            result[key] = ToElement(value);
        }

        return result;
    }

    /// <summary>
    /// Um valor qualquer como JSON. Tipos que não são do framework passam por opções novas a cada vez (o cache de metadados
    /// não segura tipos de um script descarregado, a mesma regra do <see cref="ActionArgs"/>). Não serializável = o texto.
    /// </summary>
    public static JsonElement ToElement(object? value)
    {
        switch (value)
        {
            case null:
                return s_null;
            case JsonElement element:
                return element.ValueKind == JsonValueKind.Undefined ? s_null : element.Clone();
            case string text:
                return JsonSerializer.SerializeToElement(text);
            case bool flag:
                return JsonSerializer.SerializeToElement(flag);
            case int or long or short or byte or sbyte or ushort or uint or ulong:
                return JsonSerializer.SerializeToElement(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
            case double d:
                return double.IsFinite(d) ? JsonSerializer.SerializeToElement(d) : JsonSerializer.SerializeToElement(d.ToString(CultureInfo.InvariantCulture));
            case float f:
                return float.IsFinite(f) ? JsonSerializer.SerializeToElement((double)f) : JsonSerializer.SerializeToElement(f.ToString(CultureInfo.InvariantCulture));
            case decimal m:
                return JsonSerializer.SerializeToElement(m);
            case TimeSpan span:
                return JsonSerializer.SerializeToElement(span.TotalSeconds);
            case Enum e:
                return JsonSerializer.SerializeToElement(e.ToString());
        }

        try
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
                IncludeFields = true,
                MaxDepth = 32,
                ReferenceHandler = ReferenceHandler.IgnoreCycles,
            };
            return JsonSerializer.SerializeToElement(value, value.GetType(), options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return JsonSerializer.SerializeToElement(value.ToString() ?? string.Empty);
        }
    }

    /// <summary>Texto de um valor de argumento (para <c>{arg}</c> nas receitas e para logs).</summary>
    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } e => e.GetString() ?? string.Empty,
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => string.Empty,
        JsonElement e => e.GetRawText(),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    // ------------------------------------------------------------------ DTOs

    /// <summary>Um plano como o Studio o vê.</summary>
    public static PlanInfo ToInfo(Plan plan) => new(
        plan.Id,
        plan.Goal,
        plan.Origin,
        plan.Recipe,
        (plan.Steps ?? []).Select(s => ToInfo(s)).ToList());

    /// <summary>Um passo como o Studio o vê.</summary>
    public static PlanStepInfo ToInfo(PlanStep step) => new(
        step.Id,
        step.Skill,
        Args(step.Args),
        step.Description,
        step.SkipIf is { Count: > 0 } skip ? skip.ToList() : null,
        step.DoneWhen is { Count: > 0 } done ? done.ToList() : null,
        step.Timeout?.TotalSeconds,
        step.Alternatives is { Count: > 0 } alternatives ? alternatives.Select(a => ToInfo(a)).ToList() : null);

    /// <summary>Um passo feito como o Studio o vê.</summary>
    public static PlanStepRecordInfo ToInfo(PlanStepRecord record) => new(
        record.Index,
        record.StepId,
        record.Skill,
        record.Description,
        StepStatusName(record.Status),
        Ms(record.StartedAt),
        Ms(record.EndedAt),
        (long)Math.Round(record.Duration.TotalMilliseconds),
        record.Reason,
        record.Alternative,
        record.Detail,
        record.Progress);

    /// <summary>Uma revisão como o Studio a vê.</summary>
    public static PlanRevisionInfo ToInfo(PlanRevision revision) => new(
        Ms(revision.At),
        revision.Verdict,
        revision.Reason,
        revision.Said,
        revision.StepId,
        revision.Args is { Count: > 0 } args ? Args(args) : null,
        revision.Plan is { } plan ? ToInfo(plan) : null);
}

// ---------------------------------------------------------------------- formato do Studio (plans/*) e do histórico

/// <summary>
/// Uma execução de plano como o Studio a vê (<c>plans/active</c>, <c>plans/history</c>; uma linha de
/// <c>.state/planos/historico.jsonl</c>). Tempos em ms Unix; os argumentos já como JSON.
/// </summary>
/// <param name="Agent">Agente (ex.: <c>parceiro</c>, <c>jogador</c>).</param>
/// <param name="RunId">Id da execução.</param>
/// <param name="Plan">O plano (o atual, com as revisões aplicadas).</param>
/// <param name="CurrentIndex">Passo atual (ou o número de passos, no fim).</param>
/// <param name="Status"><c>running</c> | <c>succeeded</c> | <c>failed</c> | <c>cancelled</c> | <c>waitingAnswer</c>.</param>
/// <param name="Order">O pedido original (texto).</param>
/// <param name="OrderFrom">De quem veio o pedido.</param>
/// <param name="Said">O que foi respondido ao aceitar.</param>
/// <param name="History">Passos feitos; com o plano rodando, o último é o atual (<c>status: "running"</c>).</param>
/// <param name="Revisions">Mudanças (nível 4, respostas do dono).</param>
/// <param name="StartedAt">Quando começou.</param>
/// <param name="EndedAt">Quando terminou (nulo rodando).</param>
/// <param name="Reason">Motivo do fim (falha, cancelamento).</param>
/// <param name="Question">Pergunta pendente (em <c>waitingAnswer</c>).</param>
/// <param name="Reflect">O nível 4 pode mexer neste plano?</param>
public sealed record PlanRunInfo(
    string Agent,
    string RunId,
    PlanInfo Plan,
    int CurrentIndex,
    string Status,
    string? Order,
    string? OrderFrom,
    string? Said,
    IReadOnlyList<PlanStepRecordInfo> History,
    IReadOnlyList<PlanRevisionInfo> Revisions,
    long StartedAt,
    long? EndedAt,
    string? Reason,
    string? Question,
    bool Reflect);

/// <summary>Um plano (<see cref="Plan"/>) como o Studio o vê.</summary>
public sealed record PlanInfo(string Id, string Goal, string Origin, string? Recipe, IReadOnlyList<PlanStepInfo> Steps);

/// <summary>Um passo (<see cref="PlanStep"/>) como o Studio o vê (<c>timeoutS</c> em segundos).</summary>
public sealed record PlanStepInfo(
    string Id,
    string Skill,
    IReadOnlyDictionary<string, JsonElement> Args,
    string Description,
    IReadOnlyList<string>? SkipIf,
    IReadOnlyList<string>? DoneWhen,
    double? TimeoutS,
    IReadOnlyList<PlanStepInfo>? Alternatives);

/// <summary>
/// Um passo feito (<see cref="PlanStepRecord"/>) como o Studio o vê: <c>status</c> = <c>done</c> | <c>skipped</c> |
/// <c>failed</c> | <c>running</c> (o atual).
/// </summary>
public sealed record PlanStepRecordInfo(
    int Index,
    string StepId,
    string Skill,
    string Description,
    string Status,
    long StartedAt,
    long? EndedAt,
    long DurationMs,
    string? Reason,
    string? Alternative,
    string? Detail,
    double? Progress);

/// <summary>Uma revisão (<see cref="PlanRevision"/>) como o Studio a vê.</summary>
public sealed record PlanRevisionInfo(
    long At,
    string Verdict,
    string Reason,
    string? Said,
    string? StepId,
    IReadOnlyDictionary<string, JsonElement>? Args,
    PlanInfo? Plan);
