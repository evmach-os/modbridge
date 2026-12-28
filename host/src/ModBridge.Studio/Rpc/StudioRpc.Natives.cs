using System.IO;
using System.Text.Json;
using ModBridge.Scripting;
using ModBridge.Studio.Services;

namespace ModBridge.Studio.Rpc;

/// <summary>
/// Métodos dos nativos (projetos prontos do app) e das opções sem código: <c>natives/list</c>, <c>natives/link</c>,
/// <c>natives/unlink</c>, <c>natives/fork</c>, <c>project/options</c>, <c>project/saveOptions</c> (formatos no README).
/// </summary>
internal sealed partial class StudioRpc
{
    private NativesService? _natives;

    /// <summary>A galeria lê a mesma pasta que o <see cref="ScriptProject"/> usa para resolver o <c>"nativeRef"</c>.</summary>
    private NativesService Natives => _natives ??= new NativesService(NativeProjects.DefaultDirectory);

    private void RegisterNatives()
    {
        _rpc.Handle<IReadOnlyList<NativeDto>>("natives/list", _ => Task.Run(() => Natives.List()));
        _rpc.Handle<NativeIdParams, ProjectInfoDto>("natives/link", LinkNativeAsync);
        _rpc.Handle<ReplaceParams, ProjectReplaceResultDto>("natives/replace", ReplaceWithNativeAsync);
        _rpc.Handle<ReplaceParams, ProjectReplaceResultDto>("examples/replace", ReplaceWithExampleAsync);
        _rpc.Handle<ProjectInfoDto>("natives/unlink", UnlinkNativeAsync);
        _rpc.Handle<NativeForkResultDto>("natives/fork", ForkNativeAsync);
        _rpc.Handle<ProjectOptionsDto>("project/options", _ => Task.Run(() => GetProjectOptions()));
        _rpc.Handle<SaveOptionsParams, ProjectOptionsDto>("project/saveOptions", (p, _) => Task.Run(() => SaveProjectOptions(p)));
        _rpc.Handle<ProjectAiDto>("project/ai", _ => Task.Run(() => GetProjectAi()));
        _rpc.Handle<SaveProjectAiParams, ProjectAiDto>("project/saveAi", (p, _) => Task.Run(() => SaveProjectAi(p)));
    }

    /// <summary>
    /// Projeto vazio aberto passa a USAR o nativo (<c>"nativeRef"</c>). Nativo que usa a IA = só com a IA ativa (a mesma regra
    /// da galeria de exemplos). Reabre o projeto (explorador com os arquivos do nativo, só leitura).
    /// </summary>
    private async Task<ProjectInfoDto> LinkNativeAsync(NativeIdParams p, CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra (ou crie) um projeto vazio primeiro: o nativo passa a rodar nele.");
        var native = await Task.Run(() => Natives.Get(p.Id), ct);
        await EnsureAiForNativeAsync(native, ct);

        await StopRunIfProjectAsync(root, "projeto passou a usar um nativo");
        return await _runtime.WithAgentStoppedForAsync(root, async () =>
        {
            await Task.Run(() => ChangeManifest(project, () => NativeProjects.Link(project, native.Info.Id)), ct);
            return await _projects.OpenAsync(root, ct);
        });
    }

    /// <summary>"Substituir o atual" por um nativo: guarda o projeto como era numa pasta ao lado e passa a usar o nativo.</summary>
    private async Task<ProjectReplaceResultDto> ReplaceWithNativeAsync(ReplaceParams p, CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro.");
        var native = await Task.Run(() => Natives.Get(p.Id), ct);
        await EnsureAiForNativeAsync(native, ct);
        return await ReplaceAsync(project, root, () => ProjectReplacement.WithNative(project, native.Info.Id, p.ToParts()), ct);
    }

    /// <summary>"Substituir o atual" por uma cópia de um exemplo (o projeto como era fica numa pasta ao lado).</summary>
    private async Task<ProjectReplaceResultDto> ReplaceWithExampleAsync(ReplaceParams p, CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro.");
        var aiActive = await IsAiActiveForExampleAsync(p.Id, ct);
        var source = await Task.Run(() => _examples.SourceFor(p.Id, aiActive), ct);
        return await ReplaceAsync(
            project,
            root,
            () =>
            {
                var hadState = Directory.Exists(Path.Combine(root, NativeProjects.StateFolderName));
                var backup = ProjectReplacement.WithCopyOf(project, source, p.ToParts());
                _projects.AiFiles.NoteExampleCopy(root, p.Id);
                return new ProjectReplacementResult(backup, hadState && p.Memory, hadState && !p.Memory);
            },
            ct);
    }

    private async Task<ProjectReplaceResultDto> ReplaceAsync(
        ScriptProject project, string root, Func<ProjectReplacementResult> replace, CancellationToken ct)
    {
        await StopRunIfProjectAsync(root, "projeto substituído");
        return await _runtime.WithAgentStoppedForAsync(root, async () =>
        {
            ProjectReplacementResult? result = null;
            await Task.Run(() => ChangeManifest(project, () => result = replace()), CancellationToken.None); // começou, termina
            _projects.AiFiles.RequestRegeneration(root);
            var info = await _projects.OpenAsync(root, ct);
            return new ProjectReplaceResultDto(info, result!.BackupDirectory, result.StateBrought, result.StateLeftBehind);
        });
    }

    /// <summary>Deixa de usar o nativo (o projeto volta a ser vazio; o estado do vinculado continua nos dados do ModBridge).</summary>
    private async Task<ProjectInfoDto> UnlinkNativeAsync(CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro.");
        if (!project.IsLinked)
        {
            return _projects.GetInfo() ?? throw new StudioException("Abra um projeto primeiro.");
        }

        await StopRunIfProjectAsync(root, "projeto deixou de usar o nativo");
        return await _runtime.WithAgentStoppedForAsync(root, async () =>
        {
            await Task.Run(() => ChangeManifest(project, () => NativeProjects.Unlink(project)), ct);
            return await _projects.OpenAsync(root, ct);
        });
    }

    /// <summary>
    /// "Tornar este projeto seu": para a execução do projeto (F5 e segundo plano: o estado é gravado), copia o estado e os
    /// arquivos do nativo para o projeto, troca <c>"nativeRef"</c> por <c>"nativeOrigin"</c> e reabre o projeto, editável.
    /// </summary>
    private async Task<NativeForkResultDto> ForkNativeAsync(CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro.");
        if (!project.IsLinked)
        {
            throw new StudioException("Este projeto não usa um nativo: ele já é seu.");
        }

        await StopRunIfProjectAsync(root, "projeto tornado seu");
        return await _runtime.WithAgentStoppedForAsync(root, async () =>
        {
            NativeForkResult? result = null;
            await Task.Run(() => ChangeManifest(project, () => result = NativeProjects.Fork(project), "Não foi possível tornar o projeto seu: "), ct);
            var fork = result ?? throw new StudioException("Não foi possível tornar o projeto seu.");
            foreach (var relative in fork.Copied)
            {
                _projects.NotifySelfWrite(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            }

            _projects.AiFiles.RequestRegeneration(root); // arquivos de IA: o código agora é do projeto
            var info = await _projects.OpenAsync(root, ct);
            return new NativeForkResultDto(info, fork.NativeDirectory, fork.Copied, fork.Skipped, fork.StateCopied);
        });
    }

    /// <summary>Painel "Opções" do projeto aberto (sem projeto: nenhuma opção).</summary>
    private ProjectOptionsDto GetProjectOptions()
    {
        var project = _projects.Current;
        if (project is null)
        {
            return new ProjectOptionsDto("none", null, null, [], new Dictionary<string, JsonElement>(), false);
        }

        project.ReloadManifest(); // o que estiver no disco (inválido = continua o anterior)
        return NativesService.GetOptions(project, IsProjectRunning(project.Directory));
    }

    /// <summary>Grava os valores (<c>"optionValues"</c>); com o projeto rodando, o ProjectHost recarrega sozinho.</summary>
    private ProjectOptionsDto SaveProjectOptions(SaveOptionsParams p)
    {
        var (project, _) = RequireProject("Abra um projeto primeiro.");
        ChangeManifest(
            project,
            () =>
            {
                if (project.OptionDefinitions.Count == 0)
                {
                    throw new StudioException(
                        $"Este projeto não tem opções (nem o nativo nem a lista \"options\" do {ScriptProject.ManifestFileName}).");
                }

                AiManifest.BackupOnce(project.ManifestPath);
                project.SetOptionValues(p.Values ?? new Dictionary<string, JsonElement?>());
            },
            "Opções não salvas: ");
        return NativesService.GetOptions(project, IsProjectRunning(project.Directory));
    }

    /// <summary>A IA do projeto aberto (sem projeto: o padrão do ModBridge).</summary>
    private ProjectAiDto GetProjectAi()
    {
        var project = _projects.Current;
        if (project is null)
        {
            return new ProjectAiDto(string.Empty, "none", null, []);
        }

        project.ReloadManifest();
        return AiManifest.Read(project);
    }

    /// <summary>Troca a IA do projeto aberto; com o projeto rodando, o ProjectHost recarrega sozinho.</summary>
    private ProjectAiDto SaveProjectAi(SaveProjectAiParams p)
    {
        var (project, _) = RequireProject("Abra um projeto primeiro.");
        ChangeManifest(project, () => AiManifest.Save(project, p.Model), "IA do projeto não salva: ");
        return AiManifest.Read(project);
    }

    private (ScriptProject Project, string Root) RequireProject(string message)
    {
        var project = _projects.Current;
        var root = _projects.Root;
        if (project is null || root is null)
        {
            throw new StudioException(message);
        }

        return (project, root);
    }

    /// <summary>
    /// Relê o manifesto, aplica a mudança e marca a gravação como do Studio (o watcher não a trata como mudança externa).
    /// Manifesto inválido no disco = recusa (gravar por cima perderia o que o usuário escreveu).
    /// </summary>
    private void ChangeManifest(ScriptProject project, Action change, string errorPrefix = "")
    {
        if (!project.ReloadManifest())
        {
            throw new StudioException(
                $"O {ScriptProject.ManifestFileName} não é um JSON válido: corrija-o (e salve) antes de continuar.");
        }

        _projects.NotifySelfWrite(project.ManifestPath);
        try
        {
            change();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException
                                       or InvalidDataException)
        {
            throw new StudioException(errorPrefix + ex.Message);
        }
        finally
        {
            _projects.NotifySelfWrite(project.ManifestPath);
        }
    }

    /// <summary>Nativo que usa a IA local só com a IA ativa (consulta o motor antes de recusar, como em <c>examples/copy</c>).</summary>
    private async Task EnsureAiForNativeAsync(NativeProject native, CancellationToken ct)
    {
        if (!native.Info.RequiresAi || IsAiActive())
        {
            return;
        }

        try
        {
            await _ai.RefreshAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StudioDiagnostics.Write("natives/link: ai/refresh", ex);
        }

        if (!IsAiActive())
        {
            throw new StudioException(NativesService.AiRequiredMessage(native));
        }
    }

    private async Task StopRunIfProjectAsync(string root, string reason)
    {
        if (PathUtil.SamePath(_run.RunningProjectDirectory, root))
        {
            await _run.StopAsync(reason);
        }
    }

    /// <summary>O projeto está rodando no Studio (F5) ou em segundo plano (agente)?</summary>
    private bool IsProjectRunning(string directory) =>
        PathUtil.SamePath(_run.Host?.Project.Directory, directory)
        || PathUtil.SamePath(_runtime.AgentHost?.Project.Directory, directory);
}
