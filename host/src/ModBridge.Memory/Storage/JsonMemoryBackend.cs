using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ModBridge.Memory;

/// <summary>
/// Formato JSON: <c>&lt;pasta&gt;/&lt;mundo&gt;/&lt;nome&gt;.json</c>, um arquivo por memória, indentado e com acentos legíveis.
/// Nomes de pasta e arquivo saneados (<see cref="MemoryNames.SafeFileName"/>); o arquivo guarda o mundo e o nome originais.
/// Gravação atômica: escreve <c>&lt;arquivo&gt;.tmp</c> e troca pelo original.
/// </summary>
internal sealed class JsonMemoryBackend : IMemoryBackend
{
    /// <summary>Versão do formato do arquivo.</summary>
    public const int FormatVersion = 1;

    private const string Extension = ".json";

    private static readonly JsonWriterOptions s_writer = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonDocumentOptions s_document = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _root;
    private readonly Action<string> _warn;

    public JsonMemoryBackend(string root, Action<string> warn)
    {
        _root = Path.GetFullPath(root);
        _warn = warn;
    }

    public string Location => _root;

    /// <summary>Arquivo de uma memória.</summary>
    public string PathFor(string world, string name) =>
        Path.Combine(_root, MemoryNames.SafeFileName(world), MemoryNames.SafeFileName(name) + Extension);

    public MemoryData? Load(string world, string name)
    {
        var path = PathFor(world, name);
        if (!File.Exists(path))
        {
            return null;
        }

        var text = ReadText(path);
        try
        {
            return Parse(text, world, name);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            // Arquivo estragado (ex.: editado à mão com erro): guarda de lado para não sobrescrever e começa vazia.
            var aside = path + ".corrompido-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            File.Move(path, aside, overwrite: true);
            _warn($"memória '{name}' ({world}): {Path.GetFileName(path)} inválido ({ex.Message}); guardado como "
                  + $"{Path.GetFileName(aside)} e a memória começa vazia.");
            return null;
        }
    }

    public void Save(MemoryData data)
    {
        var path = PathFor(data.World, data.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = Serialize(data);
        var temp = path + ".tmp";
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 4)
            {
                // Antivírus ou um editor com o arquivo aberto: tenta de novo em seguida.
                Thread.Sleep(40 * (attempt + 1));
            }
        }
    }

    public bool Delete(string world, string name)
    {
        var path = PathFor(world, name);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        TryDeleteEmptyDirectory(Path.GetDirectoryName(path));
        return true;
    }

    public IReadOnlyList<MemoryInfo> List()
    {
        var result = new List<MemoryInfo>();
        if (!Directory.Exists(_root))
        {
            return result;
        }

        foreach (var worldDirectory in Directory.EnumerateDirectories(_root))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(worldDirectory, "*" + Extension).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (!file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var fallbackName = Path.GetFileNameWithoutExtension(file);
                    var fallbackWorld = Path.GetFileName(worldDirectory);
                    result.Add(Parse(ReadText(file), fallbackWorld, fallbackName).ToInfo());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    _warn($"memória ignorada na lista ({Path.GetFileName(worldDirectory)}/{Path.GetFileName(file)}): {ex.Message}");
                }
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ formato

    /// <summary>Bytes UTF-8 (sem BOM) do arquivo de uma memória.</summary>
    internal static byte[] Serialize(MemoryData data)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, s_writer))
        {
            w.WriteStartObject();
            w.WriteNumber("formatVersion", FormatVersion);
            w.WriteString("world", data.World);
            w.WriteString("name", data.Name);
            if (data.UpdatedAt is { } updated)
            {
                w.WriteString("updatedAt", updated);
            }
            else
            {
                w.WriteNull("updatedAt");
            }

            if (data.Summary is { } summary)
            {
                w.WriteString("summary", summary);
            }
            else
            {
                w.WriteNull("summary");
            }

            w.WriteStartObject("facts");
            foreach (var (key, value) in data.Facts)
            {
                w.WritePropertyName(key);
                value.WriteTo(w);
            }

            w.WriteEndObject();

            w.WriteStartArray("relationships");
            foreach (var r in data.Relationships)
            {
                w.WriteStartObject();
                w.WriteString("who", r.Who);
                w.WriteNumber("affinity", Math.Round(r.Affinity, 4));
                w.WriteNumber("meetings", r.Meetings);
                WriteOptionalTime(w, "firstSeen", r.FirstSeen);
                WriteOptionalTime(w, "lastSeen", r.LastSeen);
                w.WriteStartArray("notes");
                foreach (var note in r.Notes)
                {
                    w.WriteStringValue(note);
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();

            w.WriteStartArray("episodes");
            foreach (var e in data.Episodes)
            {
                w.WriteStartObject();
                w.WriteNumber("id", e.Id);
                w.WriteString("time", e.Time);
                w.WriteString("text", e.Text);
                if (e.Kind is not null)
                {
                    w.WriteString("kind", e.Kind);
                }

                if (e.About.Count > 0)
                {
                    w.WriteStartArray("about");
                    foreach (var about in e.About)
                    {
                        w.WriteStringValue(about);
                    }

                    w.WriteEndArray();
                }

                w.WriteNumber("importance", Math.Round(e.Importance, 4));
                if (e.Source is not null)
                {
                    w.WriteString("source", e.Source);
                }

                if (e.GameDay is { } day)
                {
                    w.WriteNumber("gameDay", day);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteNumber("nextEpisodeId", data.NextEpisodeId);
            w.WriteEndObject();
        }

        // Fim de linha no fim do arquivo (fica bonito no editor e no git).
        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    /// <summary>Lê o arquivo de uma memória (tolerante: campos ausentes ficam no padrão; episódios sem texto são ignorados).</summary>
    /// <exception cref="JsonException">JSON inválido.</exception>
    /// <exception cref="InvalidDataException">Não é um objeto de memória.</exception>
    internal static MemoryData Parse(string text, string fallbackWorld, string fallbackName)
    {
        using var document = JsonDocument.Parse(text, s_document);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("o arquivo não é um objeto JSON");
        }

        var world = GetString(root, "world")?.Trim();
        var name = GetString(root, "name")?.Trim();
        var data = new MemoryData
        {
            World = string.IsNullOrEmpty(world) || world.Length > MemoryNames.MaxLength
                ? fallbackWorld
                : MemoryNames.IsGlobal(world) ? MemoryStore.GlobalWorld : world,
            Name = string.IsNullOrEmpty(name) || name.Length > MemoryNames.MaxLength ? fallbackName : name,
            Summary = string.IsNullOrWhiteSpace(GetString(root, "summary")) ? null : GetString(root, "summary"),
            UpdatedAt = GetTime(root, "updatedAt"),
            NextEpisodeId = GetLong(root, "nextEpisodeId") ?? 1,
        };

        if (TryGet(root, "facts", out var facts) && facts.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in facts.EnumerateObject())
            {
                var key = property.Name.Trim();
                if (key.Length > 0 && seen.Add(key))
                {
                    data.Facts.Add(new KeyValuePair<string, JsonElement>(key, property.Value.Clone()));
                }
            }
        }

        if (TryGet(root, "episodes", out var episodes) && episodes.ValueKind == JsonValueKind.Array)
        {
            var ids = new HashSet<long>();
            foreach (var item in episodes.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || GetString(item, "text") is not { } episodeText
                    || string.IsNullOrWhiteSpace(episodeText))
                {
                    continue;
                }

                var id = GetLong(item, "id") ?? 0;
                if (id <= 0 || !ids.Add(id))
                {
                    // Sem ID (escrito à mão) ou repetido: ganha o próximo depois do maior até aqui.
                    id = (ids.Count == 0 ? 0 : ids.Max()) + 1;
                    ids.Add(id);
                }

                var importance = GetDouble(item, "importance") ?? 0.5;
                data.Episodes.Add(new MemoryEpisode(
                    id,
                    GetTime(item, "time") ?? data.UpdatedAt ?? DateTimeOffset.UnixEpoch,
                    episodeText.Trim(),
                    MemoryText.CleanOptional(GetString(item, "kind")),
                    MemoryText.CleanList(GetStrings(item, "about")),
                    double.IsFinite(importance) ? Math.Clamp(importance, 0, 1) : 0.5,
                    MemoryText.CleanOptional(GetString(item, "source")),
                    GetLong(item, "gameDay")));
            }
        }

        if (TryGet(root, "relationships", out var relationships) && relationships.ValueKind == JsonValueKind.Array)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in relationships.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || MemoryText.CleanOptional(GetString(item, "who"), MemoryNames.MaxLength) is not { } who
                    || !seen.Add(who))
                {
                    continue;
                }

                var affinity = GetDouble(item, "affinity") ?? 0;
                var notes = GetStrings(item, "notes")
                    .Select(n => n.Trim())
                    .Where(n => n.Length > 0)
                    .TakeLast(CharacterMemory.MaxRelationshipNotes)
                    .ToArray();
                data.Relationships.Add(new Relationship(
                    who,
                    double.IsFinite(affinity) ? Math.Clamp(affinity, -1, 1) : 0,
                    (int)Math.Clamp(GetLong(item, "meetings") ?? 0, 0, int.MaxValue),
                    GetTime(item, "firstSeen"),
                    GetTime(item, "lastSeen"),
                    notes));
            }
        }

        data.Normalize();
        return data;
    }

    private static void WriteOptionalTime(Utf8JsonWriter w, string name, DateTimeOffset? value)
    {
        if (value is { } time)
        {
            w.WriteString(name, time);
        }
        else
        {
            w.WriteNull(name);
        }
    }

    private static string ReadText(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return File.ReadAllText(path, Encoding.UTF8);
            }
            catch (IOException) when (attempt < 4 && File.Exists(path))
            {
                Thread.Sleep(40 * (attempt + 1));
            }
        }
    }

    private static void TryDeleteEmptyDirectory(string? directory)
    {
        try
        {
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Pasta vazia que ficou: sem problema.
        }
    }

    /// <summary>Propriedade sem diferenciar maiúsculas (o arquivo pode ter sido editado à mão).</summary>
    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement obj, string name) =>
        TryGet(obj, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? GetLong(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out var number))
            {
                return number;
            }

            return value.TryGetDouble(out var real) && double.IsFinite(real) ? (long)Math.Round(real) : null;
        }

        return value.ValueKind == JsonValueKind.String
               && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static double? GetDouble(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String
               && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset? GetTime(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        if (value.TryGetDateTimeOffset(out var time))
        {
            return time;
        }

        return DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }

    private static IEnumerable<string> GetStrings(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var value))
        {
            yield break;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            if (value.GetString() is { } single)
            {
                yield return single;
            }

            yield break;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
            {
                yield return text;
            }
        }
    }
}
