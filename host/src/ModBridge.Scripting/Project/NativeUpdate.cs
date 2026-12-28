using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ModBridge.Scripting;

/// <summary>Quem mexeu num arquivo desde que a cópia foi feita.</summary>
[JsonConverter(typeof(NativeFileChangeConverter))]
public enum NativeFileChange
{
    /// <summary>Só o original mudou: dá para trazer sem perder nada.</summary>
    Original,

    /// <summary>Você e o original mudaram.</summary>
    Both,

    /// <summary>Só você mudou: fica como está.</summary>
    Mine,

    /// <summary>São diferentes e não se sabe quem mudou (cópia antiga, sem os arquivos de origem).</summary>
    Unknown,
}

/// <summary>Em JSON: <c>original</c>, <c>both</c>, <c>mine</c>, <c>unknown</c>.</summary>
internal sealed class NativeFileChangeConverter() : JsonStringEnumConverter<NativeFileChange>(JsonNamingPolicy.CamelCase);

/// <summary>Um arquivo diferente entre a cópia e o original.</summary>
/// <param name="Path">Caminho relativo, com <c>/</c>.</param>
/// <param name="Change">Quem mudou.</param>
/// <param name="InMine">Existe na cópia.</param>
/// <param name="InOriginal">Existe no original de hoje.</param>
public sealed record NativeFileDifference(string Path, NativeFileChange Change, bool InMine, bool InOriginal);

/// <summary>O que uma atualização da cópia traria.</summary>
/// <param name="Id">Id do projeto pronto.</param>
/// <param name="Title">Nome dele.</param>
/// <param name="FromVersion">Versão de que a cópia partiu.</param>
/// <param name="ToVersion">Versão de hoje.</param>
/// <param name="HasBase">Os arquivos de origem são conhecidos (comparação de três lados).</param>
/// <param name="Files">As diferenças.</param>
public sealed record NativeUpdatePlan(
    string Id, string Title, string FromVersion, string ToVersion, bool HasBase, IReadOnlyList<NativeFileDifference> Files);

/// <summary>Resultado de <see cref="NativeUpdate.Apply"/>.</summary>
/// <param name="BackupDirectory">A cópia inteira do projeto como era.</param>
/// <param name="Updated">Arquivos trocados, criados ou tirados.</param>
/// <param name="KeptAside">Os seus, guardados ao lado do novo (<c>.meu</c>).</param>
public sealed record NativeUpdateResult(string BackupDirectory, IReadOnlyList<string> Updated, IReadOnlyList<string> KeptAside);

/// <summary>
/// Cópias de projetos prontos ("tornar seu") que ficaram para trás: compara com o original de hoje e traz o que mudou, arquivo
/// por arquivo. A origem de cada cópia fica em <c>.studio/origem.zip</c>; cópias antigas usam as versões guardadas com o app
/// (<c>nativos/.versoes/&lt;id&gt;-&lt;versão&gt;.zip</c>) ou, sem nenhuma, só apontam as diferenças. A memória nunca muda.
/// </summary>
public static class NativeUpdate
{
    /// <summary>Extensão da sua versão guardada ao lado da nova (não é compilada).</summary>
    public const string AsideExtension = ".meu";

    private const string BaseFile = ".studio/origem.zip";
    private const string VersionsFolder = ".versoes";

    // Do projeto da pessoa, ou com regra própria: a atualização não toca.
    private static readonly HashSet<string> s_ownProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "formatVersion", "name", "description", "sdkVersion", "session", "ai", "memory",
        NativeProjects.NativeSection, NativeProjects.NativeRefProperty, NativeProjects.NativeOriginProperty,
        ScriptProject.OptionValuesProperty, LearningSettings.SectionName,
    };

    private static readonly JsonDocumentOptions s_read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions s_write = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A versão nova do original, se a cópia ficou para trás (nulo = em dia, ou não é cópia de um pronto).</summary>
    public static string? NewerVersion(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return !project.IsLinked
               && project.NativeOrigin is { } origin
               && NativeProjects.Find(origin.Id, project.NativesDirectory) is { } native
               && IsNewer(native.Info.Version, origin.Version)
            ? native.Info.Version
            : null;
    }

    /// <summary>Compara a cópia com o original de hoje.</summary>
    /// <exception cref="InvalidOperationException">O projeto não é cópia de um pronto, ou o pronto não existe mais.</exception>
    /// <exception cref="IOException">Não deu para ler.</exception>
    public static NativeUpdatePlan Compare(ScriptProject project)
    {
        var (origin, native) = Require(project);
        var theirs = ReadFolder(native.Directory);
        var origins = ReadBase(project, origin);
        var files = new List<NativeFileDifference>();
        foreach (var path in theirs.Keys.Union(origins?.Keys ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase)
                     .Where(p => !IsManifest(p)).Order(StringComparer.OrdinalIgnoreCase))
        {
            var mine = ReadMine(project, path);
            var original = theirs.GetValueOrDefault(path);
            if (Same(mine, original))
            {
                continue;
            }

            NativeFileChange change;
            if (origins is null)
            {
                change = NativeFileChange.Unknown;
            }
            else
            {
                var before = origins.GetValueOrDefault(path);
                change = Same(mine, before) ? NativeFileChange.Original
                    : Same(original, before) ? NativeFileChange.Mine
                    : NativeFileChange.Both;
            }

            files.Add(new NativeFileDifference(path, change, mine is not null, original is not null));
        }

        return new NativeUpdatePlan(native.Info.Id, native.Info.Title, origin.Version, native.Info.Version, origins is not null, files);
    }

    /// <summary>Os dois textos de um arquivo, para comparar (nulo = não existe daquele lado).</summary>
    /// <exception cref="ArgumentException">Caminho de fora do original.</exception>
    public static (string? Mine, string? Original) ReadBoth(ScriptProject project, string path)
    {
        var (origin, native) = Require(project);
        var theirs = ReadFolder(native.Directory);
        if (!theirs.ContainsKey(path) && ReadBase(project, origin)?.ContainsKey(path) != true)
        {
            throw new ArgumentException($"Este arquivo não veio do projeto pronto: {path}", nameof(path));
        }

        static string? Text(byte[]? bytes) => bytes is null ? null : new StreamReader(new MemoryStream(bytes)).ReadToEnd();
        return (Text(ReadMine(project, path)), Text(theirs.GetValueOrDefault(path)));
    }

    /// <summary>
    /// Traz do original os arquivos de <paramref name="paths"/> (o que você também mudou fica guardado ao lado, <c>.meu</c>) e as
    /// opções novas. Antes, copia o projeto inteiro para uma pasta ao lado.
    /// </summary>
    /// <exception cref="InvalidOperationException">O projeto não é cópia de um pronto, ou o pronto não existe mais.</exception>
    /// <exception cref="IOException">Falha ao copiar (nada mudou) ou ao gravar (a mensagem diz onde está a cópia).</exception>
    public static NativeUpdateResult Apply(ScriptProject project, IReadOnlyCollection<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var (origin, native) = Require(project);
        var plan = Compare(project);
        var chosen = plan.Files.Where(f => f.Change != NativeFileChange.Mine && paths.Contains(f.Path, StringComparer.OrdinalIgnoreCase)).ToList();
        var theirs = ReadFolder(native.Directory);
        var origins = ReadBase(project, origin);
        var backup = ProjectReplacement.Backup(project.Directory);
        var aside = new List<string>();
        try
        {
            foreach (var file in chosen)
            {
                var target = PathOf(project, file.Path);
                if (file.InMine && file.Change != NativeFileChange.Original)
                {
                    var kept = target + AsideExtension;
                    for (var n = 2; File.Exists(kept); n++)
                    {
                        kept = $"{target}{AsideExtension}{n}";
                    }

                    File.Copy(target, kept);
                    aside.Add(Path.GetRelativePath(project.Directory, kept).Replace(Path.DirectorySeparatorChar, '/'));
                }

                if (theirs.GetValueOrDefault(file.Path) is { } bytes)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, bytes);
                }
                else
                {
                    File.Delete(target);
                }
            }

            UpdateManifest(project, theirs, origins, native.Info);
            SaveBase(project.Directory, native.Directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new IOException($"A atualização parou no meio ({ex.Message}). O projeto como era está em {backup}.", ex);
        }

        return new NativeUpdateResult(backup, chosen.Select(f => f.Path).ToList(), aside);
    }

    /// <summary>Guarda os arquivos de origem de uma cópia (melhor esforço: sem eles, a comparação só tem dois lados).</summary>
    internal static void SaveBase(string projectDirectory, string nativeDirectory)
    {
        var target = Path.Combine(projectDirectory, BaseFile.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (path, bytes) in ReadFolder(nativeDirectory))
                {
                    using var entry = zip.CreateEntry(path).Open();
                    entry.Write(bytes);
                }
            }

            LearningStores.WriteAtomic(target, stream.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Uma origem antiga enganaria a próxima comparação: melhor nenhuma.
            try
            {
                File.Delete(target);
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
                // nada a fazer
            }
        }
    }

    internal static bool IsNewer(string candidate, string than) =>
        Version.TryParse(candidate, out var a) && Version.TryParse(than, out var b)
            ? a > b
            : !string.Equals(candidate, than, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ manifesto

    /// <summary>
    /// As opções e outras propriedades novas do original. O que a pessoa mudou fica; o que ela não mudou acompanha o original.
    /// </summary>
    private static void UpdateManifest(ScriptProject project, Dictionary<string, byte[]> theirs, Dictionary<string, byte[]>? origins, NativeInfo info)
    {
        var mine = JsonNode.Parse(File.ReadAllText(project.ManifestPath), null, s_read)!.AsObject();
        var original = ParseManifest(theirs) ?? [];
        var before = origins is null ? null : ParseManifest(origins);
        foreach (var (name, value) in original)
        {
            if (s_ownProperties.Contains(name))
            {
                continue;
            }

            if (string.Equals(name, ScriptProject.OptionsProperty, StringComparison.OrdinalIgnoreCase) && value is JsonArray options)
            {
                mine[name] = MergeOptions(mine[name] as JsonArray, options, before?[name] as JsonArray);
            }
            else if (!mine.ContainsKey(name) || (before is not null && JsonNode.DeepEquals(mine[name], before[name])))
            {
                mine[name] = value?.DeepClone();
            }
        }

        mine[NativeProjects.NativeOriginProperty] = new JsonObject { ["id"] = info.Id, ["version"] = info.Version };
        LearningStores.WriteAtomic(project.ManifestPath, LearningStores.Utf8(mine.ToJsonString(s_write)));
        project.ReloadManifest();
    }

    private static JsonArray MergeOptions(JsonArray? mine, JsonArray original, JsonArray? before)
    {
        static string? Key(JsonNode? option) => (option as JsonObject)?["key"]?.ToString();
        static JsonNode? Find(JsonArray? list, string? key) =>
            list?.FirstOrDefault(o => string.Equals(Key(o), key, StringComparison.OrdinalIgnoreCase));

        // Na ordem do original; depois as que a pessoa criou (ou mudou, e o original tirou).
        var result = new JsonArray();
        foreach (var option in original)
        {
            var (own, old) = (Find(mine, Key(option)), Find(before, Key(option)));
            var changedByMe = own is not null && old is not null && !JsonNode.DeepEquals(own, old);
            result.Add((own is not null && (changedByMe || before is null) ? own : option)?.DeepClone());
        }

        foreach (var option in mine ?? [])
        {
            if (Find(original, Key(option)) is null && (Find(before, Key(option)) is not { } old || !JsonNode.DeepEquals(option, old)))
            {
                result.Add(option?.DeepClone());
            }
        }

        return result;
    }

    private static JsonObject? ParseManifest(Dictionary<string, byte[]> files) =>
        files.GetValueOrDefault(ScriptProject.ManifestFileName) is { } bytes
            ? JsonNode.Parse(new MemoryStream(bytes), null, s_read) as JsonObject
            : null;

    // ------------------------------------------------------------------ arquivos

    private static (NativeOrigin Origin, NativeProject Native) Require(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var origin = project.IsLinked ? null : project.NativeOrigin;
        if (origin is null)
        {
            throw new InvalidOperationException("Este projeto não é uma cópia de um projeto pronto.");
        }

        return (origin, NativeProjects.Find(origin.Id, project.NativesDirectory)
                        ?? throw new InvalidOperationException($"O projeto pronto \"{origin.Id}\" não vem mais com o ModBridge."));
    }

    private static bool IsManifest(string path) => string.Equals(path, ScriptProject.ManifestFileName, StringComparison.OrdinalIgnoreCase);

    private static string PathOf(ScriptProject project, string path) =>
        Path.Combine(project.Directory, path.Replace('/', Path.DirectorySeparatorChar));

    private static byte[]? ReadMine(ScriptProject project, string path)
    {
        var full = PathOf(project, path);
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    /// <summary>Iguais, sem contar o jeito de quebrar linha (o Git e os editores trocam).</summary>
    private static bool Same(byte[]? a, byte[]? b) =>
        a is null || b is null ? a is null && b is null : a.AsSpan().SequenceEqual(b) || a.Where(x => x != '\r').SequenceEqual(b.Where(x => x != '\r'));

    private static Dictionary<string, byte[]>? ReadBase(ScriptProject project, NativeOrigin origin)
    {
        var versions = Path.Combine(
            string.IsNullOrWhiteSpace(project.NativesDirectory) ? NativeProjects.DefaultDirectory : project.NativesDirectory,
            VersionsFolder);
        return ReadZip(PathOf(project, BaseFile), origin)
               ?? ReadZip(Path.Combine(versions, $"{Path.GetFileName(origin.Id)}-{Path.GetFileName(origin.Version)}.zip"), origin);
    }

    /// <summary>Os arquivos de uma origem guardada; nulo se não existe, está estragada ou é de outra versão.</summary>
    private static Dictionary<string, byte[]>? ReadZip(string file, NativeOrigin origin)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using var zip = ZipFile.OpenRead(file);
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                using var stream = entry.Open();
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                files[entry.FullName.Replace('\\', '/')] = memory.ToArray();
            }

            var native = ParseManifest(files)?[NativeProjects.NativeSection];
            return string.Equals(native?["version"]?.ToString(), origin.Version, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(native?["id"]?.ToString(), origin.Id, StringComparison.OrdinalIgnoreCase)
                ? files
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, byte[]> ReadFolder(string root)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        void Read(string folder)
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                files[Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/')] = File.ReadAllBytes(file);
            }

            foreach (var child in Directory.EnumerateDirectories(folder))
            {
                var name = Path.GetFileName(child);
                if (!name.StartsWith('.') && !ScriptProject.ExcludedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    Read(child);
                }
            }
        }

        Read(root);
        return files;
    }
}
