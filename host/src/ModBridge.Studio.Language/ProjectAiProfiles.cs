using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Scripting;

namespace ModBridge.Studio.Language;

/// <summary>
/// Perfis de IA do projeto aberto (<c>ai.profiles</c> do <c>modbridge.project.json</c>, mais <c>padrao</c>), para a
/// MB0008. Lê do disco e relê quando o arquivo muda (data de gravação); o texto do editor
/// (<see cref="SetText"/>) vale até o arquivo mudar no disco. Manifesto ausente ou inválido = perfis desconhecidos
/// (a regra não dispara). Thread-safe.
/// </summary>
internal sealed class ProjectAiProfiles
{
    private static readonly JsonDocumentOptions s_options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly object _lock = new();
    private string? _manifestPath;
    private DateTime _stamp;
    private bool _loaded;
    private IReadOnlySet<string>? _profiles;

    /// <summary>Troca de projeto (nulo = nenhum).</summary>
    public void Reset(string? projectRoot)
    {
        lock (_lock)
        {
            _manifestPath = projectRoot is null ? null : Path.Combine(projectRoot, ScriptProject.ManifestFileName);
            _stamp = default;
            _loaded = false;
            _profiles = null;
        }
    }

    /// <summary>O caminho é o manifesto do projeto aberto?</summary>
    public bool IsManifest(string fullPath)
    {
        lock (_lock)
        {
            return _manifestPath is not null && string.Equals(fullPath, _manifestPath, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Texto do manifesto no editor (ainda não salvo).</summary>
    public void SetText(string text)
    {
        lock (_lock)
        {
            if (_manifestPath is null)
            {
                return;
            }

            _profiles = Parse(text);
            _stamp = GetStamp(_manifestPath);
            _loaded = true;
        }
    }

    /// <summary>Perfis conhecidos (sem diferença de maiúsculas), ou nulo se não há manifesto legível.</summary>
    public IReadOnlySet<string>? Get()
    {
        lock (_lock)
        {
            if (_manifestPath is null)
            {
                return null;
            }

            var stamp = GetStamp(_manifestPath);
            if (_loaded && stamp == _stamp)
            {
                return _profiles;
            }

            _stamp = stamp;
            _loaded = true;
            try
            {
                _profiles = stamp == DateTime.MinValue ? null : Parse(File.ReadAllText(_manifestPath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _profiles = null;
                _loaded = false;
            }

            return _profiles;
        }
    }

    /// <summary>Nomes dos perfis de um manifesto (sempre com <c>padrao</c>); nulo se o JSON é inválido.</summary>
    internal static IReadOnlySet<string>? Parse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, s_options);
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AiSettings.DefaultProfileName };
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                Find(doc.RootElement, "ai") is not { ValueKind: JsonValueKind.Object } ai ||
                Find(ai, "profiles") is not { ValueKind: JsonValueKind.Object } profiles)
            {
                return result;
            }

            foreach (var profile in profiles.EnumerateObject())
            {
                if (!string.IsNullOrWhiteSpace(profile.Name))
                {
                    result.Add(profile.Name.Trim());
                }
            }

            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Find(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static DateTime GetStamp(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DateTime.MinValue;
        }
    }
}
