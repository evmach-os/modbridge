using System.IO;
using ModBridge.Scripting;
using ModBridge.Studio.Services;

namespace ModBridge.Studio.Rpc;

/// <summary>
/// Memória e aprendizado do projeto aberto num arquivo (<c>state/*</c>, <see cref="ProjectStateArchive"/>) e a atualização da
/// cópia de um projeto pronto (<c>natives/updatePlan</c>, <c>natives/compareFile</c>, <c>natives/update</c>).
/// </summary>
internal sealed partial class StudioRpc
{
    private void RegisterState()
    {
        _rpc.Handle<StateSummaryDto?>("state/summary", GetStateSummaryAsync);
        _rpc.Handle<StatePartsParams, StateSummaryDto>("state/export", ExportStateAsync);
        _rpc.Handle<StateFileParams, StateSummaryDto>("state/inspect", (p, _) =>
            Task.Run(() => Guarded(() => ToDto(ProjectStateArchive.Inspect(Required(p.Path))))));
        _rpc.Handle<StateImportParams, StateSummaryDto?>("state/import", ImportStateAsync);
        _rpc.Handle<StateSummaryDto?>("state/undo", UndoStateAsync);
        _rpc.Handle<NativeUpdatePlan>("natives/updatePlan", _ => Task.Run(() => Guarded(() => NativeUpdate.Compare(RequireProject("Abra um projeto primeiro.").Project))));
        _rpc.Handle<NativeFileParams, NativeFilePairDto>("natives/compareFile", (p, _) => Task.Run(() => Guarded(() =>
        {
            var (mine, original) = NativeUpdate.ReadBoth(RequireProject("Abra um projeto primeiro.").Project, Required(p.Path));
            return new NativeFilePairDto(mine, original);
        })));
        _rpc.Handle<NativeUpdateParams, NativeUpdateResultDto>("natives/update", UpdateNativeCopyAsync);
    }

    private static string Required(string? path) =>
        string.IsNullOrWhiteSpace(path) ? throw new StudioException("Escolha o arquivo.") : path;

    /// <summary>O projeto aberto, com o que ele tem em memória já gravado no disco.</summary>
    private async Task<ScriptProject?> FlushedProjectAsync()
    {
        if (_projects.Current is not { } project)
        {
            return null;
        }

        foreach (var host in new[] { _run.Host, _runtime.AgentHost })
        {
            if (host is null || !PathUtil.SamePath(host.Project.Directory, project.Directory))
            {
                continue;
            }

            try
            {
                await (host.Memory?.FlushAsync() ?? Task.CompletedTask);
                await (host.Learning?.FlushAsync() ?? Task.CompletedTask);
            }
            catch (ObjectDisposedException)
            {
                // parou agora: ele mesmo gravou
            }
            catch (IOException ex)
            {
                throw new StudioException("Não deu para gravar a memória do projeto agora: " + ex.Message);
            }
        }

        project.ReloadManifest();
        return project;
    }

    private async Task<StateSummaryDto?> GetStateSummaryAsync(CancellationToken ct) =>
        await FlushedProjectAsync() is { } project ? await Task.Run(() => Guarded(() => Describe(project)), ct) : null;

    private async Task<StateSummaryDto> ExportStateAsync(StatePartsParams p, CancellationToken ct)
    {
        var project = await FlushedProjectAsync() ?? throw new StudioException("Abra um projeto primeiro.");
        return await Task.Run(() => Guarded(() => ToDto(ProjectStateArchive.Export(project, Required(p.Path), p.ToParts()))), ct);
    }

    private Task<StateSummaryDto?> ImportStateAsync(StateImportParams p, CancellationToken ct) =>
        ChangeStateAsync("memória importada", project => ProjectStateArchive.Import(project, Required(p.Path), p.ToParts(), p.Merge));

    private Task<StateSummaryDto?> UndoStateAsync(CancellationToken ct) =>
        ChangeStateAsync("memória de antes", project =>
        {
            if (!ProjectStateArchive.Undo(project))
            {
                throw new StudioException("Não há nada para desfazer.");
            }
        });

    /// <summary>Para o projeto (ele gravaria a própria memória por cima), troca e volta a ligá-lo, se estava ligado.</summary>
    private async Task<StateSummaryDto?> ChangeStateAsync(string reason, Action<ScriptProject> change)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro.");
        await StopRunIfProjectAsync(root, reason);
        await _runtime.WithAgentStoppedForAsync(root, async () =>
        {
            await Task.Run(() => ChangeManifest(project, () => change(project)));
            return true;
        });
        return await GetStateSummaryAsync(CancellationToken.None);
    }

    private async Task<NativeUpdateResultDto> UpdateNativeCopyAsync(NativeUpdateParams p, CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro.");
        await StopRunIfProjectAsync(root, "cópia atualizada");
        return await _runtime.WithAgentStoppedForAsync(root, async () =>
        {
            NativeUpdateResult? result = null;
            await Task.Run(() => ChangeManifest(project, () => result = NativeUpdate.Apply(project, p.Paths ?? [])), CancellationToken.None);
            _projects.AiFiles.RequestRegeneration(root);
            return new NativeUpdateResultDto(await _projects.OpenAsync(root, CancellationToken.None), result!.BackupDirectory, result.Updated.Count, result.KeptAside);
        });
    }

    private static T Guarded<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            throw new StudioException(ex.Message);
        }
    }

    private static StateSummaryDto Describe(ScriptProject project)
    {
        var last = ProjectStateArchive.Copies(project).FirstOrDefault();
        return ToDto(ProjectStateArchive.Summarize(project)) with { UndoReason = last?.Reason, UndoAtMs = last?.At.ToUnixTimeMilliseconds() };
    }

    private static StateSummaryDto ToDto(ProjectStateSummary s) => new(
        s.Project,
        s.Origin is { } id ? NativeProjects.Find(id)?.Info.Title : null,
        s.CreatedAt.ToUnixTimeMilliseconds(),
        s.Facts + s.Relationships + s.Episodes,
        s.Conversations,
        s.Decisions,
        s.Options);
}

/// <summary>Quanto há guardado. <c>Memories</c> = fatos, relações e acontecimentos.</summary>
internal sealed record StateSummaryDto(
    string Project, string? Origin, long CreatedAtMs, int Memories, int Conversations, long Decisions, int Options, string? UndoReason = null, long? UndoAtMs = null);

internal sealed record StateFileParams(string? Path);

internal record StatePartsParams(string? Path, bool Memory = true, bool Conversations = true, bool Learning = true, bool Options = true)
{
    public ProjectStateParts ToParts() => new(Memory, Conversations, Learning, Options);
}

internal sealed record StateImportParams(string? Path, bool Memory = true, bool Conversations = true, bool Learning = true, bool Options = true, bool Merge = true)
    : StatePartsParams(Path, Memory, Conversations, Learning, Options);

/// <summary>"Substituir o atual": o pronto ou o exemplo, e o que levar.</summary>
internal sealed record ReplaceParams(string Id, bool Memory = true, bool Learning = true, bool Options = true)
{
    public ProjectStateParts ToParts() => new(Memory, Memory, Learning, Options);
}

internal sealed record NativeFileParams(string? Path);

internal sealed record NativeFilePairDto(string? Mine, string? Original);

internal sealed record NativeUpdateParams(IReadOnlyList<string>? Paths);

internal sealed record NativeUpdateResultDto(ProjectInfoDto Project, string BackupDirectory, int Updated, IReadOnlyList<string> KeptAside);
