using System.Text;
using System.Text.Json;
using ModBridge.Scripting;

namespace ModBridge.Authoring.Coding;

/// <summary>Cria a pasta do mod a partir do exemplo do cartão, ou de um projeto vazio com a ação principal do modelo.</summary>
public static class ModProjectFactory
{
    private const string GameProperty = "game";

    /// <summary>Monta o projeto e devolve a pasta. Falha no meio não deixa sobra.</summary>
    /// <param name="card">O cartão aprovado.</param>
    /// <param name="parent">Pasta onde o projeto nasce.</param>
    /// <param name="folderName">Nome da pasta (repetido vira "... (2)").</param>
    /// <param name="exampleDirectory">O exemplo a copiar (nulo = projeto vazio).</param>
    /// <param name="language">Linguagem do projeto vazio (nulo = C#).</param>
    /// <exception cref="AuthoringException">Pasta inexistente, dentro do exemplo, ou falha ao gravar.</exception>
    public static string Create(ModCard card, string parent, string folderName, string? exampleDirectory, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
        {
            throw new AuthoringException("Escolha uma pasta existente para criar o mod.");
        }

        var root = Path.GetFullPath(parent);
        if (exampleDirectory is not null
            && (root + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(exampleDirectory)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthoringException("Escolha uma pasta fora do exemplo.");
        }

        var target = Path.Combine(root, folderName);
        for (var n = 2; Directory.Exists(target) || File.Exists(target); n++)
        {
            target = Path.Combine(root, $"{folderName} ({n})");
        }

        try
        {
            if (exampleDirectory is null)
            {
                var code = ScriptProject.Create(target, card.Name, card.Summary, language).Language;
                var main = Path.Combine(target, ProjectTemplates.FolderFor(ProjectTemplates.Main), "Main" + ProjectLanguages.DefaultExtension(code));
                Directory.CreateDirectory(Path.GetDirectoryName(main)!);
                File.WriteAllText(main, ProjectTemplates.Create(ProjectTemplates.Main, "Main", null, code), new UTF8Encoding(false));
            }
            else
            {
                Copy(exampleDirectory, target);
            }

            var project = ScriptProject.Load(target);
            project.Manifest = project.Manifest with { Name = card.Name, Description = card.Summary };
            project.SetManifestProperty(GameProperty, JsonSerializer.SerializeToElement(card.Game));
            project.SaveManifest();
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException)
        {
            try
            {
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: true); // a pasta é nossa: o nome não existia
                }
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
            }

            throw new AuthoringException($"Não foi possível criar o mod: {ex.Message}", ex);
        }
    }

    /// <summary>O primeiro pedido para a IA de programação, com o cartão aprovado.</summary>
    public static string BuildPrompt(ModCard card, string request, string? language = null)
    {
        var text = new StringBuilder();
        text.Append("Transforme este projeto no mod \"").Append(card.Name).Append("\" para o jogo ").Append(card.GameTitle).AppendLine(".");
        text.Append("Pedido do usuário: ").AppendLine(request.Trim());
        text.Append("Resumo aprovado: ").AppendLine(card.Summary);
        text.AppendLine("O mod faz:");
        foreach (var item in card.Does)
        {
            text.Append("- ").AppendLine(item);
        }

        if (card.CannotDo.Count > 0)
        {
            text.AppendLine("Fica de fora, porque o jogo não permite (não tente fazer):");
            foreach (var limit in card.CannotDo)
            {
                text.Append("- ").Append(limit.What).Append(": ").AppendLine(limit.Why);
            }
        }

        if (card.Capabilities.Count > 0)
        {
            text.Append("Use só estas capacidades do jogo: ").AppendJoin(", ", card.Capabilities).AppendLine(".");
        }

        text.AppendLine(card.ExampleId is null
            ? $"O projeto está vazio, só com Principal/Main{ProjectLanguages.DefaultExtension(ProjectLanguages.Normalize(language) ?? ProjectLanguages.CSharp)}."
            : $"O projeto é uma cópia do exemplo {card.ExampleId}: aproveite o que serve e mude o resto. O que sobrar do exemplo não pode continuar agindo no jogo: deixe o arquivo só com um comentário.");
        text.AppendLine("Reescreva o LEIAME.md em poucas linhas: o que o mod faz e como testar.");
        text.Append("Registre com ctx.Log o que o mod decide: é por aí que os erros são achados depois. ");
        text.Append("Não use arquivos, rede, processos nem o registro do Windows, a não ser que o pedido exija.");
        return text.ToString();
    }

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (!ScriptProject.ExcludedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                Copy(directory, Path.Combine(target, name));
            }
        }
    }
}
