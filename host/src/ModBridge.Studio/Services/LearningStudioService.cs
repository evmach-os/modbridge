using System.IO;
using System.Text.Json;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Painel "Aprendizado" (RPCs <c>learning/*</c>, APRENDIZADO-3-NIVEIS §9.3), pelo mesmo caminho da aba Memória: projeto
/// aberto rodando no Studio (F5 ou segundo plano, mesmo processo) → o <see cref="LearningCenter"/> ao vivo do
/// <see cref="ProjectHost"/> (ajustes valem na hora); parado → o aprendizado gravado em <c>.state/aprendizado</c>
/// (<see cref="LearningCenter.OpenOffline"/>, <c>learning/now</c> = "nenhum"); sem projeto → lista vazia. Ajustes vão
/// para a seção <c>"learning"</c> do manifesto. Erros viram o erro de RPC de sempre (<see cref="StudioException"/>).
/// </summary>
internal sealed class LearningStudioService
{
    private const int DefaultDecisions = 100;

    private readonly ProjectService _projects;
    private readonly RunService _run;
    private readonly RuntimeService _runtime;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LearningStudioService(ProjectService projects, RunService run, RuntimeService runtime)
    {
        _projects = projects;
        _run = run;
        _runtime = runtime;
    }

    /// <summary>Registra todos os <c>learning/*</c>.</summary>
    public void Register(JsonRpcHost rpc)
    {
        rpc.Handle<IReadOnlyList<LearningReflexSummary>>("learning/list", ListAsync);
        rpc.Handle<LearningNameParams, LearningNowInfo>("learning/now", (p, ct) => RunAsync(c => Task.FromResult(c.Now(p.Name)), ct));
        rpc.Handle<LearningDecisionsParams, IReadOnlyList<LearningDecisionInfo>>("learning/decisions", (p, ct) =>
            RunAsync(c => Task.FromResult(c.Decisions(p.Name, p.Limit is > 0 ? p.Limit.Value : DefaultDecisions, p.BeforeId)), ct));
        rpc.Handle<LearningNameParams, LearningWeightsInfo>("learning/weights", (p, ct) => RunAsync(c => Task.FromResult(c.Weights(p.Name)), ct));
        rpc.Handle<LearningWeightSetParams, LearningOk>("learning/weights/set", (p, ct) =>
            RunAsync(c => c.SetWeightAsync(p.Name, p.Feature, p.Value ?? string.Empty, p.Action, p.Weight, p.Lock == true, p.Unlock == true), ct));
        rpc.Handle<LearningNameParams, IReadOnlyList<LearningImpactInfo>>("learning/impacts", (p, ct) => RunAsync(c => Task.FromResult(c.Impacts(p.Name)), ct));
        rpc.Handle<LearningImpactSetParams, LearningOk>("learning/impacts/set", (p, ct) =>
            RunAsync(c => c.SetImpactAsync(p.Name, p.Id, p.Value, p.WindowS, p.HalfLifeS, p.Enabled, p.Reset == true), ct));
        rpc.Handle<LearningNameParams, LearningPriorsInfo>("learning/priors", (p, ct) => RunAsync(c => Task.FromResult(c.Priors(p.Name)), ct));
        rpc.Handle<LearningPriorSetParams, LearningOk>("learning/priors/set", (p, ct) =>
            RunAsync(c => c.SetPriorAsync(p.Name, p.Feature, p.Value ?? string.Empty, p.Action, p.Weight, p.Reset == true), ct));
        rpc.Handle<LearningCurveParams, IReadOnlyList<LearningCurvePoint>>("learning/curve", (p, ct) =>
            RunAsync(c => Task.FromResult(c.Curve(p.Name, p.Minutes is > 0 ? p.Minutes.Value : 60)), ct));
        rpc.Handle<LearningTrainingParams, LearningOk>("learning/training/set", (p, ct) => RunAsync(c => c.SetTrainingAsync(p.Name, p.On), ct));
        rpc.Handle<LearningNameParams, IReadOnlyList<LearningSnapshotInfo>>("learning/snapshots", (p, ct) => RunAsync(c => Task.FromResult(c.Snapshots(p.Name)), ct));
        rpc.Handle<LearningSnapshotParams, LearningOk>("learning/snapshots/create", (p, ct) => RunAsync(c => c.CreateSnapshotAsync(p.Name, p.Label, ct), ct));
        rpc.Handle<LearningSnapshotParams, LearningOk>("learning/snapshots/restore", (p, ct) => RunAsync(c => c.RestoreSnapshotAsync(p.Name, p.Id ?? string.Empty, ct), ct));
        rpc.Handle<LearningSnapshotParams, LearningOk>("learning/snapshots/delete", (p, ct) => RunAsync(c => Task.FromResult(c.DeleteSnapshot(p.Name, p.Id ?? string.Empty)), ct));
        rpc.Handle<LearningPathParams, LearningOk>("learning/export", (p, ct) => RunAsync(c => c.ExportAsync(p.Name, WithExtension(p.Path), ct), ct));
        rpc.Handle<LearningPathParams, LearningOk>("learning/import", (p, ct) => RunAsync(c => c.ImportAsync(p.Name, p.Path, ct), ct));
        rpc.Handle<LearningNameParams, LearningReprocessResult>("learning/reprocess", (p, ct) => RunAsync(c => c.ReprocessAsync(p.Name, ct), ct));
        rpc.Handle<LearningResetParams, LearningOk>("learning/reset", (p, ct) => RunAsync(c => c.ResetAsync(p.Name, p.IncludeMotor == true, ct), ct));

        // sugestões de peso do nível 4 (NIVEL-4-E-PLANOS §9.3): pendentes; só o Studio aplica (aceitar = impacts/set ou priors/set)
        rpc.Handle<LearningNameParams, IReadOnlyList<LearningSuggestionInfo>>("learning/suggestions", (p, ct) => RunAsync(c => Task.FromResult(c.Suggestions(p.Name)), ct));
        rpc.Handle<LearningSuggestionParams, LearningOk>("learning/suggestions/accept", (p, ct) => RunAsync(c => c.AcceptSuggestionAsync(p.Name, p.Id), ct));
        rpc.Handle<LearningSuggestionParams, LearningOk>("learning/suggestions/reject", (p, ct) => RunAsync(c => Task.FromResult(c.RejectSuggestion(p.Name, p.Id)), ct));
    }

    /// <summary><c>learning/list</c>: sem projeto aberto = lista vazia.</summary>
    public async Task<IReadOnlyList<LearningReflexSummary>> ListAsync(CancellationToken ct)
    {
        if (_projects.Current?.Directory is null)
        {
            return [];
        }

        return await RunAsync(c => Task.FromResult(c.List()), ct);
    }

    // ------------------------------------------------------------------ acesso

    /// <summary>Roda <paramref name="work"/> fora da thread da UI com o aprendizado do projeto aberto (ao vivo ou do disco).</summary>
    private async Task<T> RunAsync<T>(Func<LearningCenter, Task<T>> work, CancellationToken ct)
    {
        var directory = _projects.Current?.Directory
                        ?? throw new StudioException("Nenhum projeto aberto: abra um projeto para ver o aprendizado dos reflexos.");
        await _gate.WaitAsync(ct);
        try
        {
            return await Task.Run(async () =>
            {
                try
                {
                    if (LiveCenter(directory) is { } live)
                    {
                        return await work(live);
                    }

                    await using var offline = LearningCenter.OpenOffline(directory);
                    return await work(offline);
                }
                catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or InvalidOperationException or IOException
                                               or InvalidDataException or JsonException or FormatException or UnauthorizedAccessException)
                {
                    throw new StudioException(ex.Message);
                }
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>O painel ao vivo do projeto aberto, se ele estiver rodando neste processo (F5 primeiro; depois o segundo plano).</summary>
    private LearningCenter? LiveCenter(string directory)
    {
        foreach (var host in new[] { _run.Host, _runtime.AgentHost })
        {
            if (host is not null && PathUtil.SamePath(host.Project.Directory, directory) && host.Learning is { } center)
            {
                return center;
            }
        }

        return null;
    }

    /// <summary>Exportar sem extensão ganha <c>.aprendizado</c>.</summary>
    private static string WithExtension(string path)
    {
        var clean = path?.Trim() ?? string.Empty;
        return clean.Length > 0 && Path.GetExtension(clean).Length == 0 ? clean + "." + FileFilters.LearningExtension : clean;
    }
}
