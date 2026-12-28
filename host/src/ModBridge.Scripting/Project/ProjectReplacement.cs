using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Scripting;

/// <summary>Resultado de <see cref="ProjectReplacement.WithNative"/>.</summary>
/// <param name="BackupDirectory">A cópia do projeto como era (um projeto completo, que abre no Studio).</param>
/// <param name="StateBrought">A memória do projeto passou para o nativo.</param>
/// <param name="StateLeftBehind">O projeto tinha memória e ela ficou só na cópia.</param>
public sealed record ProjectReplacementResult(string BackupDirectory, bool StateBrought, bool StateLeftBehind);

/// <summary>
/// "Substituir o atual": troca o conteúdo de um projeto por um nativo (ou um exemplo) SEM perder o que havia. Primeiro copia
/// tudo para uma pasta ao lado e confere a cópia; só então esvazia o projeto. Pare a execução do projeto antes.
/// </summary>
public static class ProjectReplacement
{
    // Não são do ModBridge (controle de versão, editores) ou se refazem sozinhas: ficam onde estão, sem cópia.
    private static readonly string[] s_kept = [".git", ".vs", ".vscode", ".idea", "bin", "obj"];

    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// O projeto passa a USAR o nativo <paramref name="id"/>. Ficam o nome e a sessão; se o projeto veio desse mesmo nativo
    /// ("tornar seu"), também os valores das opções e a memória (esta, só se o nativo ainda não tiver uma nos dados).
    /// Com <paramref name="take"/>, quem decide o que vai é a pessoa: as partes escolhidas somam ao que o nativo já tiver.
    /// </summary>
    /// <exception cref="ArgumentException">Id inválido.</exception>
    /// <exception cref="InvalidOperationException">Nativo não encontrado.</exception>
    /// <exception cref="IOException">Falha ao copiar (nada mudou) ou ao esvaziar (a mensagem diz onde está a cópia).</exception>
    public static ProjectReplacementResult WithNative(ScriptProject project, string id, ProjectStateParts? take = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!NativeProjects.IsValidId(id))
        {
            throw new ArgumentException($"Id de nativo inválido: \"{id}\".", nameof(id));
        }

        var native = NativeProjects.Find(id, project.NativesDirectory)
            ?? throw new InvalidOperationException($"Nativo não encontrado: \"{id}\".");
        var sameOrigin = string.Equals(project.NativeOrigin?.Id, native.Info.Id, StringComparison.OrdinalIgnoreCase);
        using var luggage = Luggage.Pack(project, take);
        var backup = Backup(project.Directory);
        var old = JsonNode.Parse(File.ReadAllText(project.ManifestPath), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        Clear(project.Directory, backup);

        var fresh = new JsonObject();
        foreach (var name in new[] { "formatVersion", "name", "sdkVersion", "session" }.Concat(sameOrigin && take is null ? [ScriptProject.OptionValuesProperty] : []))
        {
            if (old.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value is { } value)
            {
                fresh[name] = value.DeepClone();
            }
        }

        File.WriteAllText(project.ManifestPath, fresh.ToJsonString(s_json));
        if (!project.ReloadManifest())
        {
            throw new IOException($"O manifesto novo não pôde ser lido. O projeto anterior está em {backup}.");
        }

        NativeProjects.Link(project, native.Info.Id);

        var state = Path.Combine(backup, NativeProjects.StateFolderName);
        var hadState = HasFiles(state);
        var brought = false;
        if (take is not null)
        {
            brought = luggage.Unpack(project, backup);
        }
        else if (hadState && sameOrigin && !HasFiles(project.StateDirectory))
        {
            CopyAll(state, project.StateDirectory, keep: false);
            brought = true;
        }

        return new ProjectReplacementResult(backup, brought, hadState && !brought);
    }

    /// <summary>
    /// O projeto vira uma cópia da pasta <paramref name="source"/> (um exemplo), com o nome que já tinha. Devolve a pasta da
    /// cópia do projeto anterior.
    /// </summary>
    /// <param name="project">O projeto (parado).</param>
    /// <param name="source">A pasta a copiar.</param>
    /// <param name="take">O que levar da memória, do aprendizado e das opções (nulo = nada).</param>
    public static string WithCopyOf(ScriptProject project, string source, ProjectStateParts? take = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!ScriptProject.IsProject(source))
        {
            throw new InvalidOperationException($"Não é um projeto: {source}");
        }

        var name = project.Manifest.Name;
        using var luggage = Luggage.Pack(project, take);
        var backup = Backup(project.Directory);
        Clear(project.Directory, backup);
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(project.Directory, entry.Name);
            if (entry is FileInfo file)
            {
                file.CopyTo(target, overwrite: true);
            }
            else if (!ScriptProject.ExcludedDirectoryNames.Contains(entry.Name, StringComparer.OrdinalIgnoreCase))
            {
                CopyAll(entry.FullName, target, keep: false);
            }
        }

        var manifest = JsonNode.Parse(File.ReadAllText(project.ManifestPath), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        manifest["name"] = name;
        File.WriteAllText(project.ManifestPath, manifest.ToJsonString(s_json));
        if (!project.ReloadManifest())
        {
            throw new IOException($"O manifesto novo não pôde ser lido. O projeto anterior está em {backup}.");
        }

        luggage.Unpack(project, backup);
        return backup;
    }

    /// <summary>O que vai de um projeto para o que entra no lugar dele: guardado antes de esvaziar, trazido depois.</summary>
    private sealed class Luggage : IDisposable
    {
        private readonly string? _folder;

        private Luggage(string? folder) => _folder = folder;

        private string File => Path.Combine(_folder!, "bagagem" + ProjectStateArchive.Extension);

        public static Luggage Pack(ScriptProject project, ProjectStateParts? take)
        {
            if (take is not { Any: true })
            {
                return new Luggage(null);
            }

            var luggage = new Luggage(ProjectStateArchive.NewTemporaryFolder());
            try
            {
                ProjectStateArchive.Export(project, luggage.File, take);
                return luggage;
            }
            catch (IOException ex)
            {
                luggage.Dispose();
                throw new IOException($"Não deu para ler a memória do projeto, então nada foi trocado: {ex.Message}", ex);
            }
        }

        public bool Unpack(ScriptProject project, string backup)
        {
            if (_folder is null || ProjectStateArchive.Inspect(File).IsEmpty)
            {
                return false;
            }

            try
            {
                ProjectStateArchive.Import(project, File, merge: true, reason: "Antes de substituir");
                return true;
            }
            catch (IOException ex)
            {
                throw new IOException($"O projeto foi trocado, mas a memória não veio ({ex.Message}). Ela está em {backup}.", ex);
            }
        }

        public void Dispose()
        {
            if (_folder is not null)
            {
                ProjectStateArchive.TryDeleteFolder(_folder);
            }
        }
    }

    internal static string Backup(string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var parent = Path.GetDirectoryName(root)
            ?? throw new IOException("O projeto está na raiz do disco: não há onde guardar a cópia dele.");
        var stem = Path.Combine(parent, $"{Path.GetFileName(root)} (antes de {DateTime.Now:yyyy-MM-dd HH'h'mm})");
        var backup = stem;
        for (var n = 2; Path.Exists(backup); n++)
        {
            backup = $"{stem} {n}";
        }

        try
        {
            CopyAll(root, backup, keep: true);
            var before = Files(root).ToDictionary(f => Path.GetRelativePath(root, f.FullName), f => f.Length, StringComparer.OrdinalIgnoreCase);
            var after = Files(backup).ToDictionary(f => Path.GetRelativePath(backup, f.FullName), f => f.Length, StringComparer.OrdinalIgnoreCase);
            if (before.Any(f => !after.TryGetValue(f.Key, out var length) || length != f.Value))
            {
                throw new IOException("a cópia ficou incompleta (algum arquivo mudou no meio).");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Não deu para guardar uma cópia do projeto, então nada foi trocado: {ex.Message}", ex);
        }

        return backup;
    }

    // Só apaga o que está na cópia; o manifesto fica (é regravado).
    private static void Clear(string directory, string backup)
    {
        try
        {
            foreach (var file in Files(directory).ToList())
            {
                var relative = Path.GetRelativePath(directory, file.FullName);
                if (string.Equals(relative, ScriptProject.ManifestFileName, StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(Path.Combine(backup, relative)))
                {
                    continue;
                }

                file.IsReadOnly = false;
                file.Delete();
            }

            foreach (var dir in Folders(new DirectoryInfo(directory)))
            {
                RemoveIfEmpty(dir);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Não deu para esvaziar o projeto ({ex.Message}). Nada se perdeu: ele está inteiro em {backup}.", ex);
        }
    }

    private static void RemoveIfEmpty(DirectoryInfo directory)
    {
        foreach (var child in Folders(directory))
        {
            RemoveIfEmpty(child);
        }

        if (!directory.EnumerateFileSystemInfos().Any())
        {
            directory.Delete();
        }
    }

    // Atalhos de pasta (junções, links) não são seguidos: o que está do outro lado não é do projeto.
    private static IEnumerable<DirectoryInfo> Folders(DirectoryInfo directory) =>
        directory.EnumerateDirectories().Where(d =>
            !d.Attributes.HasFlag(FileAttributes.ReparsePoint) && !s_kept.Contains(d.Name, StringComparer.OrdinalIgnoreCase)).ToList();

    private static IEnumerable<FileInfo> Files(string directory)
    {
        var root = new DirectoryInfo(directory);
        return root.EnumerateFiles().Concat(Folders(root).SelectMany(d => Files(d.FullName)));
    }

    private static bool HasFiles(string directory) =>
        Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any();

    private static void CopyAll(string source, string target, bool keep)
    {
        var files = keep ? Files(source) : new DirectoryInfo(source).EnumerateFiles("*", SearchOption.AllDirectories);
        Directory.CreateDirectory(target);
        foreach (var file in files)
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            file.CopyTo(destination, overwrite: false);
        }
    }
}
