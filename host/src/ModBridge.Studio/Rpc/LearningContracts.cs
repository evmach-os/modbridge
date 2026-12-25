using System.Text;

namespace ModBridge.Studio.Rpc;

// ---------------------------------------------------------------------- painel "Aprendizado" (APRENDIZADO-3-NIVEIS §9.3)
// Parâmetros dos RPCs learning/*. Os retornos são os registros públicos do ModBridge.Scripting (LearningReflexSummary,
// LearningNowInfo, LearningDecisionInfo...), já no formato da tabela de RPCs (camelCase; tempos em ms Unix).

/// <summary><c>learning/now</c>, <c>/weights</c>, <c>/impacts</c>, <c>/priors</c>, <c>/snapshots</c>, <c>/reprocess</c>.</summary>
internal sealed record LearningNameParams(string Name);

/// <summary><c>learning/decisions</c>: as <c>limit</c> (100) mais recentes, antes de <c>beforeId</c> se vier.</summary>
internal sealed record LearningDecisionsParams(string Name, int? Limit, long? BeforeId);

/// <summary><c>learning/weights/set</c>: peso aprendido, ou trava (<c>lock</c>; ≤ −1e6 = proibido) / destrava.</summary>
internal sealed record LearningWeightSetParams(string Name, string Feature, string? Value, string Action, double? Weight, bool? Lock, bool? Unlock);

/// <summary><c>learning/impacts/set</c>.</summary>
internal sealed record LearningImpactSetParams(string Name, string Id, double? Value, double? WindowS, double? HalfLifeS, bool? Enabled, bool? Reset);

/// <summary><c>learning/priors/set</c>.</summary>
internal sealed record LearningPriorSetParams(string Name, string Feature, string? Value, string Action, double? Weight, bool? Reset);

/// <summary><c>learning/curve</c>: últimos <c>minutes</c> (60).</summary>
internal sealed record LearningCurveParams(string Name, int? Minutes);

/// <summary><c>learning/training/set</c>.</summary>
internal sealed record LearningTrainingParams(string Name, bool On);

/// <summary><c>learning/snapshots/create</c> (<c>label</c>), <c>/restore</c> e <c>/delete</c> (<c>id</c>).</summary>
internal sealed record LearningSnapshotParams(string Name, string? Label, string? Id);

/// <summary><c>learning/export</c> e <c>learning/import</c> (arquivo <c>.aprendizado</c>).</summary>
internal sealed record LearningPathParams(string Name, string Path);

/// <summary><c>learning/reset</c>.</summary>
internal sealed record LearningResetParams(string Name, bool? IncludeMotor);

// ---------------------------------------------------------------------- diálogos de arquivo

/// <summary>Um filtro de arquivo: nome e extensões (sem o ponto ou com, tanto faz).</summary>
internal sealed record FileFilterDto(string? Name, IReadOnlyList<string>? Extensions);

/// <summary><c>dialog/pickFile</c>.</summary>
internal sealed record PickFileParams(string? Title, IReadOnlyList<FileFilterDto>? Filters);

/// <summary><c>dialog/saveFile</c>.</summary>
internal sealed record SaveFileParams(string? Title, string? DefaultName, IReadOnlyList<FileFilterDto>? Filters);

/// <summary>Resposta de <c>dialog/pickFile</c> e <c>dialog/saveFile</c>: o caminho, ou nulo se cancelado.</summary>
internal sealed record PathResultDto(string? Path);

/// <summary>Filtros do front-end → formato do WPF (<c>"Aprendizado (*.aprendizado)|*.aprendizado|..."</c>).</summary>
internal static class FileFilters
{
    /// <summary>Extensão dos arquivos de aprendizado exportados.</summary>
    public const string LearningExtension = "aprendizado";

    public static string? ToWpf(IReadOnlyList<FileFilterDto>? filters)
    {
        if (filters is not { Count: > 0 })
        {
            return null;
        }

        var sb = new StringBuilder();
        foreach (var filter in filters)
        {
            var patterns = (filter.Extensions ?? [])
                .Select(e => e?.Trim().TrimStart('*').TrimStart('.') ?? string.Empty)
                .Where(e => e.Length > 0 && e.IndexOfAny(['|', ';', '*']) < 0)
                .Select(e => "*." + e)
                .ToList();
            if (patterns.Count == 0)
            {
                patterns.Add("*.*");
            }

            var joined = string.Join(";", patterns);
            var name = string.IsNullOrWhiteSpace(filter.Name) ? joined : filter.Name.Replace('|', '/').Trim();
            if (sb.Length > 0)
            {
                sb.Append('|');
            }

            sb.Append(name).Append(" (").Append(joined).Append(")|").Append(joined);
        }

        return sb.ToString();
    }
}
