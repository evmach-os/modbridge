using System.Globalization;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Memory;

namespace ModBridge.Scripting;

/// <summary>O que levar de um projeto para outro.</summary>
/// <param name="Memory">Fatos, relações, resumo, acontecimentos e o que os scripts guardam em <c>ctx.State</c>.</param>
/// <param name="Conversations">O que foi dito: lembranças de conversa, o resumo delas e os pedidos que viraram planos.</param>
/// <param name="Learning">O aprendizado dos reflexos e os ajustes dele.</param>
/// <param name="Options">Os valores das opções do mod.</param>
public sealed record ProjectStateParts(bool Memory = true, bool Conversations = true, bool Learning = true, bool Options = true)
{
    /// <summary>Alguma parte escolhida?</summary>
    public bool Any => Memory || Conversations || Learning || Options;
}

/// <summary>O que há guardado num projeto ou num arquivo exportado (contagens).</summary>
/// <param name="Project">Nome do projeto.</param>
/// <param name="Origin">Id do projeto pronto de que ele veio (nulo = nenhum).</param>
/// <param name="CreatedAt">Quando foi exportado (projeto: agora).</param>
/// <param name="Facts">Fatos.</param>
/// <param name="Relationships">Relações.</param>
/// <param name="Episodes">Acontecimentos lembrados (sem as conversas).</param>
/// <param name="Conversations">Conversas lembradas.</param>
/// <param name="Decisions">Decisões aprendidas pelos reflexos.</param>
/// <param name="Options">Opções mudadas pela pessoa.</param>
public sealed record ProjectStateSummary(
    string Project,
    string? Origin,
    DateTimeOffset CreatedAt,
    int Facts,
    int Relationships,
    int Episodes,
    int Conversations,
    long Decisions,
    int Options)
{
    /// <summary>Não há nada guardado?</summary>
    public bool IsEmpty => Facts + Relationships + Episodes + Conversations + Options == 0 && Decisions == 0;
}

/// <summary>Uma cópia feita antes de importar, substituir ou desfazer.</summary>
public sealed record ProjectStateCopy(string File, string Reason, DateTimeOffset At);

/// <summary>
/// Memória, conversas, aprendizado e opções de um projeto num arquivo só (<c>.modbridge-memoria</c>, um zip em formato neutro:
/// vale entre projetos e entre JSON e SQLite). Toda troca guarda antes uma cópia da situação atual, e <see cref="Undo"/> volta a
/// ela. Só com o projeto PARADO: rodando, ele gravaria a própria memória por cima.
/// </summary>
public static class ProjectStateArchive
{
    /// <summary>Extensão do arquivo exportado.</summary>
    public const string Extension = ".modbridge-memoria";

    private const string Format = "modbridge-memoria/1";
    private const string IndexFile = "pacote.json";
    private const string MemoryFile = "memoria.json";
    private const string OptionsFile = "opcoes.json";
    private const string LearningSettingsFile = "ajustes-do-aprendizado.json";
    private const string ScriptStateFolder = "estado";
    private const string CopiesFolder = "copias";
    private const int KeepCopies = 5;
    private const long MaxExpandedBytes = 1L << 30;

    private static readonly ProjectStateParts s_all = new();
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>O que o projeto tem guardado.</summary>
    /// <exception cref="IOException">Não deu para ler.</exception>
    public static ProjectStateSummary Summarize(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var memories = MemoryArchive.Read(project.CreateMemoryOptions());
        var decisions = LearningOf(project).Sum(l => DecisionsOf(l.Store));
        return Summary(project.Manifest.Name, OriginOf(project), DateTimeOffset.Now, memories, decisions, project.OptionValues.Count);
    }

    /// <summary>O que há num arquivo exportado.</summary>
    /// <exception cref="InvalidDataException">O arquivo não é uma memória exportada pelo ModBridge.</exception>
    /// <exception cref="IOException">Não deu para ler.</exception>
    public static ProjectStateSummary Inspect(string file)
    {
        using var package = Package.Open(file);
        return package.Summary;
    }

    /// <summary>Grava as partes escolhidas do projeto em <paramref name="file"/>.</summary>
    /// <exception cref="ArgumentException">Nenhuma parte escolhida.</exception>
    /// <exception cref="IOException">Não deu para ler o projeto ou gravar o arquivo (um arquivo anterior fica como estava).</exception>
    public static ProjectStateSummary Export(ScriptProject project, string file, ProjectStateParts? parts = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        parts ??= s_all;
        if (!parts.Any)
        {
            throw new ArgumentException("Escolha o que levar.", nameof(parts));
        }

        var full = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var folder = NewTemporaryFolder();
        try
        {
            var memories = Pick(MemoryArchive.Read(project.CreateMemoryOptions()), parts.Memory, parts.Conversations);
            Write(folder, MemoryFile, memories);
            if (parts.Memory)
            {
                foreach (var state in ScriptStateFiles(project.StateDirectory))
                {
                    CopyFile(state, Path.Combine(folder, ScriptStateFolder, Path.GetFileName(state)));
                }
            }

            if (parts.Conversations)
            {
                CopyFolder(PlanHistoryStore.FolderFor(project.StateDirectory), Path.Combine(folder, PlanHistoryStore.FolderName));
            }

            var decisions = 0L;
            if (parts.Learning)
            {
                foreach (var (name, store) in LearningOf(project))
                {
                    CopyLearning(store, LearningStores.Open(LearningStores.Root(folder), name, MemoryStorage.Json));
                    decisions += DecisionsOf(store);
                }

                if (project.GetManifestProperty(LearningSettings.SectionName) is { } settings)
                {
                    Write(folder, LearningSettingsFile, settings);
                }
            }

            var options = parts.Options ? project.OptionValues : new Dictionary<string, JsonElement>();
            if (parts.Options)
            {
                Write(folder, OptionsFile, options);
            }

            var summary = Summary(project.Manifest.Name, OriginOf(project), DateTimeOffset.Now, memories, decisions, options.Count);
            Write(folder, IndexFile, new PackageIndex(Format, parts, summary));

            var temporary = full + ".tmp";
            File.Delete(temporary);
            ZipFile.CreateFromDirectory(folder, temporary);
            File.Move(temporary, full, overwrite: true);
            return summary;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException(ex.Message, ex);
        }
        finally
        {
            TryDeleteFolder(folder);
        }
    }

    /// <summary>
    /// Traz as partes escolhidas (as que o arquivo tem). <paramref name="merge"/>: soma ao que há — no aprendizado, que não se
    /// soma, fica o de cada reflexo com mais decisões; nas opções, as do arquivo. Sem ele, cada parte escolhida é trocada pela
    /// do arquivo. A situação de antes fica guardada para <see cref="Undo"/>.
    /// </summary>
    /// <returns>A cópia feita antes (nula se não havia nada a guardar).</returns>
    /// <exception cref="InvalidDataException">O arquivo não é uma memória exportada pelo ModBridge (nada mudou).</exception>
    /// <exception cref="IOException">Falha de leitura ou gravação; o que havia volta.</exception>
    public static ProjectStateCopy? Import(ScriptProject project, string file, ProjectStateParts? parts = null, bool merge = true, string reason = "Antes de importar")
    {
        ArgumentNullException.ThrowIfNull(project);
        using var package = Package.Open(file); // lido e conferido antes de mexer em qualquer coisa
        parts ??= s_all;
        var chosen = new ProjectStateParts(
            parts.Memory && package.Parts.Memory,
            parts.Conversations && package.Parts.Conversations,
            parts.Learning && package.Parts.Learning,
            parts.Options && package.Parts.Options);
        if (!chosen.Any)
        {
            throw new ArgumentException("O arquivo não tem nada do que foi escolhido.", nameof(parts));
        }

        var copy = SaveCopy(project, reason);
        try
        {
            Apply(project, package, chosen, merge);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            // Ficou pela metade: volta tudo ao que era.
            if (copy is not null)
            {
                using var before = Package.Open(copy.File);
                Apply(project, before, s_all, merge: false);
            }

            throw new IOException("Não deu para trazer a memória, e tudo voltou ao que era: " + ex.Message, ex);
        }

        return copy;
    }

    /// <summary>Guarda a situação de agora para <see cref="Undo"/> (nulo = não havia nada a guardar).</summary>
    /// <exception cref="IOException">Não deu para gravar.</exception>
    public static ProjectStateCopy? Keep(ScriptProject project, string reason)
    {
        ArgumentNullException.ThrowIfNull(project);
        return SaveCopy(project, reason);
    }

    /// <summary>As cópias guardadas, da mais nova para a mais antiga.</summary>
    public static IReadOnlyList<ProjectStateCopy> Copies(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var folder = Path.Combine(project.StateDirectory, CopiesFolder);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        return Directory.EnumerateFiles(folder, "*" + Extension)
            .Select(f => (File: f, Parts: Path.GetFileNameWithoutExtension(f).Split(' ', 2)))
            .Where(c => c.Parts.Length == 2 && DateTimeOffset.TryParseExact(c.Parts[0], StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out _))
            .Select(c => new ProjectStateCopy(c.File, c.Parts[1], DateTimeOffset.ParseExact(c.Parts[0], StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal)))
            .OrderByDescending(c => c.At)
            .ToList();
    }

    /// <summary>
    /// Volta à última cópia. A situação de agora também é guardada: desfazer de novo refaz. Falso se não há cópia.
    /// </summary>
    /// <exception cref="IOException">Falha de leitura ou gravação.</exception>
    public static bool Undo(ScriptProject project)
    {
        if (Copies(project).FirstOrDefault() is not { } last)
        {
            return false;
        }

        using var package = Package.Open(last.File);
        SaveCopy(project, "Antes de desfazer", even: true);
        Apply(project, package, s_all, merge: false);
        File.Delete(last.File);
        return true;
    }

    // ------------------------------------------------------------------ aplicar

    private const string StampFormat = "yyyyMMdd-HHmmssfff";

    private static ProjectStateCopy? SaveCopy(ScriptProject project, string reason, bool even = false)
    {
        if (!even && Summarize(project).IsEmpty && !ScriptStateFiles(project.StateDirectory).Any())
        {
            return null;
        }

        var now = DateTimeOffset.Now;
        var folder = Path.Combine(project.StateDirectory, CopiesFolder);
        var file = Path.Combine(folder, $"{now.ToString(StampFormat, CultureInfo.InvariantCulture)} {reason}{Extension}");
        Export(project, file);
        foreach (var old in Copies(project).Skip(KeepCopies))
        {
            File.Delete(old.File);
        }

        return new ProjectStateCopy(file, reason, now);
    }

    private static void Apply(ScriptProject project, Package package, ProjectStateParts parts, bool merge)
    {
        var state = project.StateDirectory;
        if (parts.Memory || parts.Conversations)
        {
            var options = project.CreateMemoryOptions();
            var current = MemoryArchive.Read(options);
            var incoming = Pick(package.Memories, parts.Memory, parts.Conversations);
            if (!merge)
            {
                // O que não foi escolhido (ex.: só as conversas) continua sendo o do projeto.
                current = Pick(current, !parts.Memory, !parts.Conversations);
            }

            MemoryArchive.Replace(options, current.Count == 0 ? incoming : MemoryArchive.Merge(current, incoming));
        }

        if (parts.Memory)
        {
            if (!merge)
            {
                foreach (var file in ScriptStateFiles(state))
                {
                    File.Delete(file);
                }
            }

            // ctx.State de um script não se soma: juntando, o do projeto continua.
            foreach (var file in package.ScriptStateFiles().Where(f => !File.Exists(Path.Combine(state, Path.GetFileName(f)))))
            {
                CopyFile(file, Path.Combine(state, Path.GetFileName(file)));
            }
        }

        if (parts.Conversations)
        {
            var plans = PlanHistoryStore.FolderFor(state);
            if (!merge && Directory.Exists(plans))
            {
                Directory.Delete(plans, recursive: true);
            }

            if (!Directory.Exists(plans))
            {
                CopyFolder(Path.Combine(package.Folder, PlanHistoryStore.FolderName), plans);
            }
        }

        if (parts.Learning)
        {
            ApplyLearning(project, package, merge);
        }

        if (parts.Options)
        {
            var known = project.OptionDefinitions.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
            var changes = merge
                ? new Dictionary<string, JsonElement?>(StringComparer.OrdinalIgnoreCase)
                : known.Keys.ToDictionary(k => k, _ => (JsonElement?)null, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in package.Read<Dictionary<string, JsonElement>>(OptionsFile) ?? [])
            {
                // Opção que este projeto não tem, ou valor que ele não aceita: fica de fora.
                if (known.TryGetValue(key, out var definition) && definition.TryNormalize(value, out _, out _))
                {
                    changes[definition.Key] = value;
                }
            }

            if (changes.Count > 0)
            {
                project.SetOptionValues(changes);
            }
        }
    }

    private static void ApplyLearning(ScriptProject project, Package package, bool merge)
    {
        var root = LearningStores.Root(project.StateDirectory);
        var storage = project.Manifest.Memory.Storage;
        if (!merge && Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        var source = LearningStores.Root(package.Folder);
        foreach (var name in LearningStores.ListNames(source))
        {
            var from = LearningStores.Open(source, name, MemoryStorage.Json);
            var folder = LearningStores.FolderFor(root, name);
            if (Directory.Exists(folder))
            {
                if (DecisionsOf(LearningStores.Open(root, name, storage)) >= DecisionsOf(from))
                {
                    continue;
                }

                Directory.Delete(folder, recursive: true);
            }

            CopyLearning(from, LearningStores.Open(root, name, storage));
        }

        var settings = package.Read<JsonElement?>(LearningSettingsFile);
        if (!merge || (settings is not null && project.GetManifestProperty(LearningSettings.SectionName) is null))
        {
            LearningSettings.ReplaceSection(project.ManifestPath, settings);
            project.ReloadManifest();
        }
    }

    // ------------------------------------------------------------------ partes

    private static bool IsConversation(MemoryEpisode episode) => episode.Kind?.Contains("conversa", StringComparison.OrdinalIgnoreCase) == true;

    private static IReadOnlyList<MemorySnapshot> Pick(IReadOnlyList<MemorySnapshot> memories, bool memory, bool conversations)
    {
        if (memory && conversations)
        {
            return memories;
        }

        return memories
            .Select(m => m with
            {
                Summary = conversations ? m.Summary : null,
                Facts = memory ? m.Facts : new Dictionary<string, JsonElement>(),
                Relationships = memory ? m.Relationships : [],
                Episodes = m.Episodes.Where(e => IsConversation(e) ? conversations : memory).ToList(),
            })
            .Where(m => m.Summary is not null || m.Facts.Count + m.Relationships.Count + m.Episodes.Count > 0)
            .ToList();
    }

    private static ProjectStateSummary Summary(
        string project, string? origin, DateTimeOffset at, IReadOnlyList<MemorySnapshot> memories, long decisions, int options) => new(
        project,
        origin,
        at,
        memories.Sum(m => m.Facts.Count),
        memories.Sum(m => m.Relationships.Count),
        memories.Sum(m => m.Episodes.Count(e => !IsConversation(e))),
        memories.Sum(m => m.Episodes.Count(IsConversation)),
        decisions,
        options);

    private static string? OriginOf(ScriptProject project) => project.NativeRef ?? project.NativeOrigin?.Id;

    private static List<(string Name, ILearningStore Store)> LearningOf(ScriptProject project)
    {
        var root = LearningStores.Root(project.StateDirectory);
        return LearningStores.ListNames(root).Select(n => (n, LearningStores.Open(root, n, project.Manifest.Memory.Storage))).ToList();
    }

    private static long DecisionsOf(ILearningStore store)
    {
        try
        {
            if (store.ReadDocument(LearningDocuments.Model) is { } text
                && JsonNode.Parse(text) is JsonObject model
                && model["counters"]?["decisions"] is JsonValue value
                && value.TryGetValue<long>(out var decisions))
            {
                return decisions;
            }
        }
        catch (JsonException)
        {
            // modelo estragado: conta pelo histórico
        }

        return store.ReadHistory().Count;
    }

    private static void CopyLearning(ILearningStore from, ILearningStore to)
    {
        foreach (var name in new[] { LearningDocuments.Definition, LearningDocuments.Model, LearningDocuments.Stats })
        {
            if (from.ReadDocument(name) is { } json)
            {
                to.WriteDocument(name, json);
            }
        }

        if (from.ReadHistory() is { Count: > 0 } history)
        {
            to.ReplaceHistory(history);
        }

        foreach (var snapshot in from.ListSnapshots())
        {
            if (from.ReadSnapshot(snapshot.Id) is { } content)
            {
                to.WriteSnapshot(snapshot, content.Json, content.Motor);
            }
        }
    }

    /// <summary>Os <c>ctx.State</c> dos scripts: os <c>.json</c> soltos na pasta de estado, menos a marca de execução.</summary>
    private static IEnumerable<string> ScriptStateFiles(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.json")
                .Where(f => !string.Equals(Path.GetFileName(f), ProjectRunMarker.MarkerFileName, StringComparison.OrdinalIgnoreCase))
                .ToList()
            : [];

    // ------------------------------------------------------------------ arquivos

    internal static string NewTemporaryFolder() => Directory.CreateTempSubdirectory("modbridge-memoria-").FullName;

    internal static void TryDeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // pasta temporária: o Windows limpa
        }
    }

    private static void Write<T>(string folder, string name, T value) =>
        File.WriteAllText(Path.Combine(folder, name), JsonSerializer.Serialize(value, s_json));

    private static void CopyFile(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
    }

    private static void CopyFolder(string source, string target)
    {
        if (!Directory.Exists(source))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            CopyFile(file, Path.Combine(target, Path.GetRelativePath(source, file)));
        }
    }

    private sealed record PackageIndex(string Format, ProjectStateParts Parts, ProjectStateSummary Summary);

    /// <summary>Um arquivo exportado, aberto numa pasta temporária e conferido.</summary>
    private sealed class Package : IDisposable
    {
        private Package(string folder, PackageIndex index, IReadOnlyList<MemorySnapshot> memories)
        {
            Folder = folder;
            Parts = index.Parts;
            Summary = index.Summary;
            Memories = memories;
        }

        public string Folder { get; }

        public ProjectStateParts Parts { get; }

        public ProjectStateSummary Summary { get; }

        public IReadOnlyList<MemorySnapshot> Memories { get; }

        public static Package Open(string file)
        {
            const string message = "Este arquivo não é uma memória exportada pelo ModBridge.";
            var folder = NewTemporaryFolder();
            try
            {
                using (var zip = ZipFile.OpenRead(Path.GetFullPath(file)))
                {
                    if (zip.Entries.Sum(e => e.Length) > MaxExpandedBytes)
                    {
                        throw new InvalidDataException(message);
                    }

                    zip.ExtractToDirectory(folder); // recusa caminhos para fora da pasta
                }

                var index = ReadFile<PackageIndex>(folder, IndexFile);
                if (index?.Format is null || index.Parts is null || index.Summary is null || !index.Format.StartsWith("modbridge-memoria/", StringComparison.Ordinal))
                {
                    throw new InvalidDataException(message);
                }

                if (index.Format != Format)
                {
                    throw new InvalidDataException("Este arquivo é de uma versão mais nova do ModBridge. Atualize e tente de novo.");
                }

                var memories = ReadFile<List<MemorySnapshot>>(folder, MemoryFile) ?? [];
                if (memories.Any(m => string.IsNullOrWhiteSpace(m.World) || string.IsNullOrWhiteSpace(m.Name) || m.Facts is null || m.Episodes is null || m.Relationships is null))
                {
                    throw new InvalidDataException(message);
                }

                return new Package(folder, index, memories);
            }
            catch (Exception ex)
            {
                TryDeleteFolder(folder);
                throw ex switch
                {
                    JsonException => new InvalidDataException(message, ex),
                    InvalidDataException when !ex.Message.Contains("ModBridge", StringComparison.Ordinal) => new InvalidDataException(message, ex),
                    UnauthorizedAccessException => new IOException(ex.Message, ex),
                    _ => ex,
                };
            }
        }

        public T? Read<T>(string name) => ReadFile<T>(Folder, name);

        public IEnumerable<string> ScriptStateFiles() => ProjectStateArchive.ScriptStateFiles(Path.Combine(Folder, ScriptStateFolder));

        public void Dispose() => TryDeleteFolder(Folder);

        private static T? ReadFile<T>(string folder, string name)
        {
            var path = Path.Combine(folder, name);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), s_json) : default;
        }
    }
}
