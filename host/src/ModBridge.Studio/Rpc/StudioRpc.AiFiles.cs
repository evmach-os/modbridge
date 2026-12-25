using ModBridge.AiFiles;
using ModBridge.Scripting;
using ModBridge.Studio.Services;

namespace ModBridge.Studio.Rpc;

/// <summary>
/// Arquivos de IA dos projetos e "Abrir com IA" (proposta ARQUIVOS-IA §3 e §6; formatos no README):
/// <c>ai-files/update</c> (comando "Atualizar arquivos de IA"), <c>ai-tools/list</c>, <c>ai-tools/open</c>,
/// <c>ai-tools/autoOpen</c> (abrir sozinho logo depois de abrir um projeto) e <c>ai-tools/setAutoOpen</c> (a caixa "Abrir
/// automaticamente com este projeto", grava <c>"aiTools.autoOpen"</c> no manifesto).
/// </summary>
internal sealed partial class StudioRpc
{
    private readonly AiToolsService _aiTools = new();

    private void RegisterAiFiles()
    {
        _rpc.Handle<AiFilesResultDto>("ai-files/update", UpdateAiFilesAsync);
        _rpc.Handle<AiToolsListDto>("ai-tools/list", _ => Task.Run(() => ListAiTools()));
        _rpc.Handle<AiToolOpenParams, AiToolOpenResultDto>("ai-tools/open", OpenAiToolAsync);
        _rpc.Handle<AiAutoOpenResultDto>("ai-tools/autoOpen", ct => Task.Run(() => AutoOpenAiToolAsync(ct), ct)); // procura no PATH: fora da UI
        _rpc.Handle<AiAutoOpenParams, AiAutoOpenConfigDto>("ai-tools/setAutoOpen", (p, _) => Task.Run(() => SetAutoOpen(p)));
    }

    /// <summary>"Atualizar arquivos de IA": regera tudo no projeto aberto (ponteiros editados continuam protegidos).</summary>
    private async Task<AiFilesResultDto> UpdateAiFilesAsync(CancellationToken ct)
    {
        var (project, _) = RequireProject("Abra um projeto primeiro.");
        project.ReloadManifest(); // "aiFiles"/"game" como estão no disco
        var result = await Task.Run(() => _projects.AiFiles.Update(project), ct);
        return ToDto(result);
    }

    private AiToolsListDto ListAiTools()
    {
        var root = _projects.Root;
        var enabled = root is not null && AiFilesGenerator.IsEnabled(root);
        var project = _projects.Current;
        project?.ReloadManifest(); // "aiTools" como está no disco
        return _aiTools.List(root, enabled) with { AutoOpen = AutoOpenConfig(project) };
    }

    /// <summary>Garante os arquivos de IA em dia e abre a ferramenta na pasta do projeto.</summary>
    private Task<AiToolOpenResultDto> OpenAiToolAsync(AiToolOpenParams p, CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro: a ferramenta de IA abre na pasta dele.");
        return OpenToolAsync(project, root, p.Id ?? string.Empty, p.Prompt, ct);
    }

    /// <summary>
    /// Logo depois de abrir um projeto (o front-end chama depois de abrir, criar ou copiar um exemplo): abre sozinha a
    /// ferramenta configurada (<c>"aiTools.autoOpen"</c> do manifesto; senão a preferência global), se ela estiver no PATH.
    /// Uma vez por projeto e ferramenta nesta sessão do Studio: na reabertura devolve <c>ask</c> e o front-end pergunta.
    /// </summary>
    private async Task<AiAutoOpenResultDto> AutoOpenAiToolAsync(CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro.");
        var config = AutoOpenConfig(project); // o manifesto acabou de ser lido (projeto recém-aberto)
        if (config.Effective is not { } id)
        {
            return new AiAutoOpenResultDto("none", null, null, config.Source, string.Empty);
        }

        var where = config.Source == "project"
            ? $"\"{AiToolsService.ManifestKey}.{AiToolsService.AutoOpenKey}\" no {ScriptProject.ManifestFileName}"
            : "preferência global nas Configurações";
        var tool = _aiTools.Describe(id);
        if (tool is null)
        {
            return new AiAutoOpenResultDto("notFound", id, id, config.Source,
                $"Abrir com IA: ferramenta desconhecida \"{id}\" ({where}; conhecidas: {string.Join(", ", AiToolsService.KnownIds)}).");
        }

        if (!tool.Found)
        {
            return new AiAutoOpenResultDto("notFound", tool.Id, tool.Name, config.Source,
                $"Abrir com IA: {tool.Name} não foi encontrado no PATH, então não abriu sozinho ({where}). Instale ({tool.InstallUrl}) ou mude a opção.");
        }

        if (!_aiTools.TryMarkOpened(root, tool.Id))
        {
            return new AiAutoOpenResultDto("ask", tool.Id, tool.Name, config.Source, $"Abrir o {tool.Name} de novo?");
        }

        var opened = false;
        try
        {
            var result = await OpenToolAsync(project, root, tool.Id, null, ct);
            opened = true;
            return new AiAutoOpenResultDto("opened", tool.Id, tool.Name, config.Source, $"{result.Message} Abre sozinho com o projeto ({where}).")
            {
                Opened = result,
            };
        }
        finally
        {
            if (!opened)
            {
                _aiTools.UnmarkOpened(root, tool.Id);
            }
        }
    }

    /// <summary>
    /// A caixa "Abrir automaticamente com este projeto": grava <c>"aiTools": { "autoOpen": ... }</c> no manifesto (as outras
    /// chaves de <c>aiTools</c> e do manifesto ficam). Nulo/vazio tira a chave (vale a preferência global).
    /// </summary>
    private AiAutoOpenConfigDto SetAutoOpen(AiAutoOpenParams p)
    {
        var (project, _) = RequireProject("Abra um projeto primeiro.");
        var value = AiToolsService.NormalizeChoice(p.Tool);
        if (value is not null && value != AiToolsService.NoTool && !AiToolsService.IsKnown(value))
        {
            throw new StudioException($"Ferramenta de IA desconhecida: {p.Tool} (conhecidas: {string.Join(", ", AiToolsService.KnownIds)}).");
        }

        ChangeManifest(
            project,
            () =>
            {
                project.SetManifestProperty(
                    AiToolsService.ManifestKey,
                    AiToolsService.WithAutoOpen(project.GetManifestProperty(AiToolsService.ManifestKey), value));
                project.SaveManifest();
            },
            "Não foi possível salvar o manifesto: ");
        return AutoOpenConfig(project);
    }

    /// <summary>O que vale para o projeto: <c>"aiTools.autoOpen"</c> do manifesto; sem ele, a preferência global.</summary>
    private AiAutoOpenConfigDto AutoOpenConfig(ScriptProject? project)
    {
        var global = _settings.Current.AutoOpenAiTool ?? string.Empty;
        var fromProject = project is null ? null : AiToolsService.ReadAutoOpen(project);
        if (fromProject is not null)
        {
            return new AiAutoOpenConfigDto(fromProject, global, fromProject == AiToolsService.NoTool ? null : fromProject, "project");
        }

        return global.Length == 0
            ? new AiAutoOpenConfigDto(null, global, null, "none")
            : new AiAutoOpenConfigDto(null, global, global, "global");
    }

    /// <summary>Garante os arquivos de IA em dia, abre a ferramenta na pasta do projeto e anota a abertura nesta sessão.</summary>
    private async Task<AiToolOpenResultDto> OpenToolAsync(ScriptProject project, string root, string id, string? prompt, CancellationToken ct)
    {
        AiFilesResultDto? files = null;
        try
        {
            files = ToDto(await Task.Run(() => _projects.AiFiles.Ensure(project), ct));
        }
        catch (StudioException ex)
        {
            // Sem os arquivos a ferramenta ainda abre (o motivo fica no Console).
            StudioDiagnostics.Write("ai-tools/open: arquivos de IA", ex);
        }

        var name = project.Manifest.Name;
        var result = await Task.Run(() => _aiTools.Open(id, root, name, prompt), ct);
        _aiTools.TryMarkOpened(root, result.Tool); // reabrir o projeto depois disso pergunta antes de abrir de novo
        return result with { Files = files };
    }

    private static AiFilesResultDto ToDto(AiFilesResult result) => new(
        result.Status switch
        {
            AiFilesStatus.Disabled => "disabled",
            AiFilesStatus.UpToDate => "upToDate",
            _ => "generated",
        },
        result.Game,
        result.GameName,
        result.Reason,
        result.Written,
        result.Kept,
        result.Warnings);
}
