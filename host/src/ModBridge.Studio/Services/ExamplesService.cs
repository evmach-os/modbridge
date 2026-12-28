using System.IO;
using ModBridge.Authoring.Coding;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Galeria de exemplos (<c>&lt;saída&gt;/examples</c>, copiados de <c>host/examples</c> no build). Um exemplo é sempre
/// aberto como CÓPIA numa pasta escolhida: o original nunca é alterado.
/// </summary>
internal sealed class ExamplesService
{
    private readonly string _root;

    public ExamplesService(string root)
    {
        _root = Path.GetFullPath(root);
    }

    public bool Available => Directory.Exists(_root) && List().Count > 0;

    /// <summary>
    /// Cartões da galeria (<see cref="ExampleCatalog"/>): exemplos em <c>examples/&lt;grupo&gt;/&lt;exemplo&gt;</c> (grupos:
    /// <c>geral</c>, <c>midia</c>, <c>ia</c> e um por jogo, ex.: <c>minecraft</c>, <c>vrchat</c>); id =
    /// <c>"&lt;grupo&gt;/&lt;exemplo&gt;"</c>. Versões do mesmo exemplo (mesmo número na mesma categoria, ex.:
    /// <c>06-MemoriaDoParceiro</c> e <c>06-MemoriaDoParceiroIA</c>) viram um cartão só, com as versões em
    /// <see cref="ExampleDto.Versions"/>; os campos do cartão são os da versão padrão (a primeira, sem IA).
    /// </summary>
    public IReadOnlyList<ExampleDto> List() => ExampleCatalog.Load(_root).Select(ToDto).ToList();

    /// <summary>O exemplo usa a IA local (categoria <c>ia</c> ou <c>"requiresAi": true</c> no manifesto)?</summary>
    /// <exception cref="StudioException">Id inválido ou exemplo não encontrado.</exception>
    public bool RequiresAi(string id)
    {
        var source = ResolveSource(id, out var group);
        return ExampleCatalog.RequiresAi(group, source);
    }

    /// <summary>Mensagem de recusa para um exemplo que usa a IA local com a IA desligada ou o motor-llm fechado.</summary>
    public static string AiRequiredMessage(string id) =>
        $"O exemplo \"{id}\" usa a IA local: ela precisa estar ativa (IA ligada e motor-llm aberto, em \"IA e modelos…\") para abrir a cópia.";

    private static ExampleDto ToDto(ExampleCard card)
    {
        var main = card.Default.Project;
        var versions = card.Versions
            .Select(v => new ExampleVersionDto(
                v.Project.Id,
                v.Label,
                v.Project.Name,
                v.Project.Description,
                v.Project.Summary,
                v.Project.FileCount,
                v.Project.RequiresAi,
                v.Project.Language))
            .ToList();
        return new ExampleDto(
            main.Id,
            main.Name,
            main.Description,
            main.Summary,
            card.Level,
            main.FileCount,
            card.Group,
            card.GroupName,
            card.GroupOrder,
            main.RequiresAi,
            versions,
            card.Games);
    }

    /// <summary>Pasta do exemplo <paramref name="id"/> (dentro da raiz) e a categoria dele (<c>geral</c> no layout antigo).</summary>
    private string ResolveSource(string id, out string group)
    {
        var segments = (id ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length is < 1 or > 2
            || segments.Any(seg => seg is "." or ".." || seg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            throw new StudioException("Exemplo inválido.");
        }

        var source = Path.GetFullPath(Path.Combine(new[] { _root }.Concat(segments).ToArray()));
        if (!PathUtil.IsInside(_root, source) || !ScriptProject.IsProject(source))
        {
            throw new StudioException($"Exemplo não encontrado: {id}");
        }

        group = segments.Length == 2 ? segments[0] : "geral";
        return source;
    }

    /// <summary>
    /// Copia o exemplo para <paramref name="targetParent"/>\&lt;pasta do exemplo&gt; (ou "... (2)"). Devolve a pasta da cópia.
    /// Exemplo que usa a IA local com <paramref name="aiActive"/> falso = recusado (<see cref="AiRequiredMessage"/>).
    /// </summary>
    public string CopyTo(string id, string targetParent, bool aiActive)
    {
        var source = ResolveSource(id, out var group);
        if (!aiActive && ExampleCatalog.RequiresAi(group, source))
        {
            throw new StudioException(AiRequiredMessage(id));
        }

        if (string.IsNullOrWhiteSpace(targetParent) || !Directory.Exists(targetParent))
        {
            throw new StudioException("Escolha uma pasta existente para a cópia.");
        }

        var parent = Path.GetFullPath(targetParent);
        if (PathUtil.SamePath(parent, _root) || PathUtil.IsInside(_root, parent) || PathUtil.IsInside(source, parent))
        {
            throw new StudioException("Escolha uma pasta fora da pasta de exemplos do Studio (o original não pode ser alterado).");
        }

        var folderName = Path.GetFileName(source);
        var target = Path.Combine(parent, folderName);
        for (var n = 2; Directory.Exists(target) || File.Exists(target); n++)
        {
            target = Path.Combine(parent, $"{folderName} ({n})");
        }

        try
        {
            CopyDirectory(source, target, source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível copiar o exemplo: {ex.Message}");
        }

        return target;
    }

    /// <summary>Os exemplos de onde o painel "Criar mod" pode partir.</summary>
    public IReadOnlyList<ModExample> ModExamples() => ExampleCatalog.Scan(_root)
        .Where(e => e.Group != ExampleCatalog.LanguagesGroup) // o mod em Lua ou TypeScript começa vazio, e o em C# não pode nascer noutra linguagem
        .Select(e => new ModExample(e.Id, e.Group, e.Name, string.IsNullOrWhiteSpace(e.Description) ? e.Summary : e.Description, e.Directory))
        .ToList();

    /// <summary>A pasta escolhida, se não for a dos exemplos do Studio.</summary>
    public string EnsureOutside(string? parent)
    {
        if (string.IsNullOrWhiteSpace(parent))
        {
            throw new StudioException("Escolha uma pasta existente para criar o mod.");
        }

        var full = Path.GetFullPath(parent);
        return PathUtil.SamePath(full, _root) || PathUtil.IsInside(_root, full)
            ? throw new StudioException("Escolha uma pasta fora da pasta de exemplos do Studio (o original não pode ser alterado).")
            : full;
    }

    /// <summary>Pasta do exemplo para "Substituir o atual" (a mesma regra da IA de <see cref="CopyTo"/>).</summary>
    public string SourceFor(string id, bool aiActive)
    {
        var source = ResolveSource(id, out var group);
        return aiActive || !ExampleCatalog.RequiresAi(group, source) ? source : throw new StudioException(AiRequiredMessage(id));
    }

    private static void CopyDirectory(string source, string target, string projectRoot)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        }

        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (ScriptProject.ExcludedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            CopyDirectory(dir, Path.Combine(target, name), projectRoot);
        }
    }
}
