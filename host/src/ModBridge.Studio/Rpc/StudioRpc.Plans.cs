using System.IO;
using System.Text.Json;
using ModBridge.Memory;
using ModBridge.Scripting;
using ModBridge.Studio.Services;

namespace ModBridge.Studio.Rpc;

/// <summary>
/// Aba "Planos" (RPCs <c>plans/*</c>, NIVEL-4-E-PLANOS §9.4), pelo mesmo caminho do Aprendizado e da Memória: projeto
/// aberto rodando no Studio (F5 ou segundo plano, mesmo processo) → o <see cref="PlanCenter"/> ao vivo do
/// <see cref="ProjectHost"/> (planos ativos, cancelar, receitas em código e JSON); parado → o que está gravado em
/// <c>.state/planos</c> e as receitas JSON de <c>Planos/</c> (do projeto ou do nativo vinculado); sem projeto → listas
/// vazias. Lições: episódios de tipo <c>licao</c> na memória global dos personagens (ao vivo ou do disco).
/// </summary>
internal sealed partial class StudioRpc
{
    private const int DefaultPlanHistory = 50;
    private const int DefaultPlanReflections = 100;

    /// <summary>Tipo de episódio das lições do nível 4 na memória global.</summary>
    private const string LessonKind = "licao";

    private void RegisterPlans()
    {
        _rpc.Handle<IReadOnlyList<PlanRunInfo>>("plans/active", ct => PlansAsync(c => c.Active(), ct));
        _rpc.Handle<PlansLimitParams, IReadOnlyList<PlanRunInfo>>("plans/history", (p, ct) =>
            PlansAsync(c => c.History(p?.Limit is > 0 ? p.Limit.Value : DefaultPlanHistory), ct));
        _rpc.Handle<PlansLimitParams, IReadOnlyList<JsonElement>>("plans/reflections", (p, ct) =>
            PlansAsync(c => c.Reflections(p?.Limit is > 0 ? p.Limit.Value : DefaultPlanReflections), ct));
        _rpc.Handle<IReadOnlyList<PlanLessonDto>>("plans/lessons", LessonsAsync);
        _rpc.Handle<IReadOnlyList<RecipeInfo>>("plans/recipes", ct => PlansAsync(c => c.Recipes(), ct));
        _rpc.Handle<PlansCancelParams, PlansCancelResultDto>("plans/cancel", CancelPlanAsync);
        _rpc.Handle<ProjectNow?>("plans/now", _ => Task.FromResult(OpenProjectHost()?.Now));
        _rpc.Handle<PlansControlParams, PlansCancelResultDto>("plans/control", ControlNowAsync);
    }

    /// <summary>Roda <paramref name="work"/> fora da thread da UI com os planos do projeto aberto (sem projeto = vazio).</summary>
    private Task<IReadOnlyList<T>> PlansAsync<T>(Func<PlanCenter, IReadOnlyList<T>> work, CancellationToken ct) =>
        Task.Run(
            () =>
            {
                try
                {
                    return OpenPlanCenter() is { } center ? work(center) : Array.Empty<T>();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
                                               or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    throw new StudioException(ex.Message);
                }
            },
            ct);

    /// <summary><c>plans/cancel</c>: só com o projeto rodando.</summary>
    private Task<PlansCancelResultDto> CancelPlanAsync(PlansCancelParams p, CancellationToken ct)
    {
        var runId = p?.RunId?.Trim();
        if (string.IsNullOrEmpty(runId))
        {
            throw new StudioException("Informe o plano a cancelar (runId).");
        }

        return Task.Run(
            () =>
            {
                var center = OpenPlanCenter();
                if (center is null || !center.IsLive)
                {
                    return new PlansCancelResultDto(false, "O projeto não está rodando: não há plano para cancelar.");
                }

                return center.Cancel(runId, "cancelado no Studio")
                    ? new PlansCancelResultDto(true, null)
                    : new PlansCancelResultDto(false, "Esse plano já terminou (ou não existe mais).");
            },
            ct);
    }

    /// <summary><c>plans/control</c>: um dos botões da linha "Agora" (só as ações que o próprio projeto ofereceu nela).</summary>
    private async Task<PlansCancelResultDto> ControlNowAsync(PlansControlParams p, CancellationToken ct)
    {
        if (OpenProjectHost() is not { } host || host.Now?.Controls is not { } controls || !controls.Values.Contains(p?.Action, StringComparer.Ordinal))
        {
            return new PlansCancelResultDto(false, "Isso não está mais disponível.");
        }

        await Task.Run(() => host.RunActionAsync(p!.Action!, ActionArgs.Empty, ct), ct);
        return new PlansCancelResultDto(true, null);
    }

    /// <summary>
    /// <c>plans/lessons</c>: os episódios <c>licao</c> das memórias globais (mais novos primeiro), do store do projeto
    /// rodando ou de um temporário no disco (o mesmo caminho da aba Memória).
    /// </summary>
    private async Task<IReadOnlyList<PlanLessonDto>> LessonsAsync(CancellationToken ct)
    {
        var directory = _projects.Current?.Directory;
        if (directory is null)
        {
            return [];
        }

        return await Task.Run(
            async () =>
            {
                try
                {
                    if (LivePlanMemory(directory) is { } live)
                    {
                        try
                        {
                            await using var running = MemoryAccess.ForLive(live, directory);
                            return await ReadLessonsAsync(running.Store, ct);
                        }
                        catch (ObjectDisposedException)
                        {
                            // O projeto parou no meio: segue pelo disco.
                        }
                    }

                    await using var temporary = MemoryAccess.OpenTemporary(directory);
                    return await ReadLessonsAsync(temporary.Store, ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
                                               or ArgumentException or InvalidOperationException)
                {
                    throw new StudioException("Não foi possível ler as lições: " + ex.Message);
                }
            },
            ct);
    }

    private static async Task<IReadOnlyList<PlanLessonDto>> ReadLessonsAsync(MemoryStore? store, CancellationToken ct)
    {
        if (store is null)
        {
            return [];
        }

        var lessons = new List<PlanLessonDto>();
        foreach (var info in await MemoryBrowser.ListAsync(store, ct))
        {
            if (!info.IsGlobal)
            {
                continue;
            }

            var snapshot = await store.GetSnapshotAsync(info.World, info.Name, ct);
            if (snapshot?.Episodes is not { } episodes)
            {
                continue;
            }

            foreach (var episode in episodes)
            {
                if (string.Equals(episode.Kind, LessonKind, StringComparison.OrdinalIgnoreCase))
                {
                    lessons.Add(new PlanLessonDto(
                        snapshot.Name,
                        episode.Id,
                        episode.Time.ToUnixTimeMilliseconds(),
                        episode.Text ?? string.Empty,
                        episode.Importance,
                        string.IsNullOrWhiteSpace(episode.Source) ? null : episode.Source));
                }
            }
        }

        return lessons.OrderByDescending(l => l.At).ThenBy(l => l.Character, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Os planos do projeto aberto: ao vivo (F5 primeiro; depois o segundo plano) ou do disco; nulo sem projeto.</summary>
    private PlanCenter? OpenPlanCenter()
    {
        var project = _projects.Current;
        if (project is null)
        {
            return null;
        }

        if (OpenProjectHost() is { } host)
        {
            return host.Plans;
        }

        return PlanCenter.OpenOffline(project);
    }

    /// <summary>O projeto aberto rodando neste processo (F5 ou segundo plano), ou nulo.</summary>
    private ProjectHost? OpenProjectHost() =>
        _projects.Current?.Directory is { } directory
            ? new[] { _run.Host, _runtime.AgentHost }.FirstOrDefault(h => h is not null && PathUtil.SamePath(h.Project.Directory, directory))
            : null;

    /// <summary>O store de memória do projeto aberto, se ele estiver rodando neste processo.</summary>
    private MemoryStore? LivePlanMemory(string directory)
    {
        foreach (var host in new[] { _run.Host, _runtime.AgentHost })
        {
            if (host is not null && PathUtil.SamePath(host.Project.Directory, directory) && host.Memory is { } store)
            {
                return store;
            }
        }

        return null;
    }
}
