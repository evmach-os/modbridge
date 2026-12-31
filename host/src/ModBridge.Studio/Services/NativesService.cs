using System.IO;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Nativos no Studio: a galeria (<c>&lt;saída&gt;/nativos</c>, copiados de <c>host/nativos</c> no build e levados dentro do
/// <c>ModBridge.exe</c>), o vínculo de um projeto vazio (<c>"nativeRef"</c>), o "tornar seu" (cópia) e o painel "Opções"
/// (<c>"options"</c>/<c>"optionValues"</c>). A lógica de arquivos fica em <see cref="NativeProjects"/> (Scripting); aqui só
/// a ponte com os DTOs e as mensagens.
/// </summary>
internal sealed class NativesService
{
    private readonly string _root;

    /// <param name="root">Pasta dos nativos (normalmente <see cref="NativeProjects.DefaultDirectory"/>, a mesma que o
    /// <see cref="ScriptProject.Load(string)"/> usa para resolver o <c>"nativeRef"</c>).</param>
    public NativesService(string root)
    {
        _root = Path.GetFullPath(root);
    }

    /// <summary>A pasta dos nativos.</summary>
    public string Root => _root;

    /// <summary>Cartões da galeria "Nativos" (por título).</summary>
    public IReadOnlyList<NativeDto> List() => NativeProjects.List(_root).Select(ToNativeDto).ToList();

    /// <summary>O nativo <paramref name="id"/>.</summary>
    /// <exception cref="StudioException">Id inválido ou nativo não encontrado.</exception>
    public NativeProject Get(string id)
    {
        if (!NativeProjects.IsValidId(id))
        {
            throw new StudioException("Nativo inválido.");
        }

        return NativeProjects.Find(id, _root)
               ?? throw new StudioException($"Nativo não encontrado: {id}. Recompile o ModBridge.Studio para copiá-los de host/nativos.");
    }

    /// <summary>Mensagem de recusa para um nativo que usa a IA local com a IA desligada ou o motor-llm fechado.</summary>
    public static string AiRequiredMessage(NativeProject native) =>
        $"O nativo \"{native.Info.Title}\" usa a IA local: ela precisa estar ativa (IA ligada e motor-llm aberto, em \"IA e modelos…\") para usá-lo.";

    /// <summary><c>ProjectInfo.native</c> do projeto (nulo se não usa um nativo).</summary>
    public static ProjectNativeDto? Describe(ScriptProject project)
    {
        var id = project.NativeRef;
        if (id is null)
        {
            return null;
        }

        if (project.Native is { } native)
        {
            return new ProjectNativeDto(
                native.Info.Id,
                native.Info.Title,
                native.Info.Description,
                native.Info.Version,
                native.Info.RequiresAi,
                native.Directory,
                null,
                native.Info.Titles);
        }

        return new ProjectNativeDto(id, id, string.Empty, string.Empty, false, null, project.NativeError ?? $"Nativo não encontrado: {id}.", new Dictionary<string, string>());
    }

    /// <summary>O painel "Opções" do projeto (declarações + valores salvos).</summary>
    public static ProjectOptionsDto GetOptions(ScriptProject project, bool running)
    {
        var definitions = project.OptionDefinitions;
        var native = project.Native;
        var source = definitions.Count == 0
            ? "none"
            : native is not null && native.Options.Count > 0 ? "native" : "project";
        return new ProjectOptionsDto(
            source,
            native?.Info.Id ?? project.NativeRef,
            native?.Info.Title,
            definitions.Select(ToOptionDto).ToList(),
            project.OptionValues,
            running,
            project.Character);
    }

    private static NativeDto ToNativeDto(NativeProject native) => new(
        native.Info.Id,
        native.Info.Title,
        native.Info.Description,
        native.Info.Version,
        native.Info.RequiresAi,
        native.Name,
        native.FileCount,
        native.Options.Count,
        native.Directory,
        native.Info.Titles);

    private static ProjectOptionDto ToOptionDto(ProjectOption option) => new(
        option.Key,
        option.Label,
        option.Type,
        option.Default,
        option.Choices.Select(c => new ProjectOptionChoiceDto(c.Value, c.Label)).ToList(),
        option.Help,
        option.Min,
        option.Max);
}
