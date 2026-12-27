using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Scripting;

namespace ModBridge.Studio.Services;

/// <summary>Um perfil de IA que o código do projeto usa pelo nome (além do padrão).</summary>
/// <param name="Name">Nome do perfil.</param>
/// <param name="Model">O modelo dele (<c>""</c> = o padrão do ModBridge).</param>
internal sealed record ProjectAiProfileDto(string Name, string Model);

/// <summary><c>project/ai</c> e <c>project/saveAi</c>: a IA do projeto aberto.</summary>
/// <param name="Model">O modelo escolhido no projeto (<c>""</c> = o padrão do ModBridge).</param>
/// <param name="Source">Onde fica: <c>option</c> (a opção <c>ai-model</c>), <c>profile</c> (o perfil padrão) ou <c>none</c> (sem projeto).</param>
/// <param name="OptionKey">A chave da opção, quando <c>option</c>.</param>
/// <param name="Others">Os outros perfis, usados pelo código.</param>
internal sealed record ProjectAiDto(string Model, string Source, string? OptionKey, IReadOnlyList<ProjectAiProfileDto> Others);

/// <summary><c>project/saveAi</c>: o modelo (<c>""</c> ou nulo = o padrão do ModBridge).</summary>
internal sealed record SaveProjectAiParams(string? Model);

/// <summary>
/// A IA de um projeto no manifesto. A escolha do projeto é uma só: a opção <c>ai-model</c>, se ele declara uma; senão, o modelo do
/// perfil padrão da seção <c>ai</c>. Os outros perfis continuam como estão, para o código que os cita.
/// </summary>
internal static class AiManifest
{
    /// <summary>A cópia do manifesto de antes da primeira gravação da seção <c>ai</c>, em <c>&lt;projeto&gt;/.studio/</c>.</summary>
    internal const string BackupFileName = "modbridge.project.antes-ia.json";

    private static readonly JsonDocumentOptions s_manifestRead = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly JsonWriterOptions s_manifestWrite = new()
    {
        Indented = true,
        // Mantém acentos legíveis no manifesto (system prompts em pt-BR).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A IA do projeto como está no manifesto.</summary>
    public static ProjectAiDto Read(ScriptProject project)
    {
        var ai = project.Manifest.Ai;
        var option = ModelOption(project);
        var defaultName = DefaultProfileOf(ai);
        var model = ModelOf(ai, defaultName);
        if (option is not null)
        {
            // Opções antigas guardavam o nome de um perfil: vale o modelo dele.
            var value = OptionText(project, option);
            model = value.Length > 0 && ai.Profiles.ContainsKey(value) ? ModelOf(ai, value) : value;
        }

        var others = ai.Profiles
            .Where(p => p.Key != defaultName && !(p.Key == AiSettings.DefaultProfileName && ModelOf(ai, p.Key).Length == 0))
            .Select(p => new ProjectAiProfileDto(p.Key, ModelOf(ai, p.Key)))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ProjectAiDto(model, option is null ? "profile" : "option", option?.Key, others);
    }

    /// <summary>Grava a escolha do projeto no lugar dela. O resto do manifesto e dos perfis fica igual.</summary>
    public static void Save(ScriptProject project, string? model)
    {
        var value = (model ?? string.Empty).Trim();
        if (value.Length > 200)
        {
            throw new InvalidDataException("O nome do modelo é longo demais (máximo 200 caracteres).");
        }

        if (ModelOption(project) is { } option)
        {
            BackupOnce(project.ManifestPath);
            var isDefault = value == DefaultText(option);
            project.SetOptionValues([new(option.Key, isDefault ? null : JsonSerializer.SerializeToElement(value))]);
            return;
        }

        var ai = project.Manifest.Ai;
        var name = DefaultProfileOf(ai);
        if (string.Equals(ModelOf(ai, name), value, StringComparison.Ordinal))
        {
            return;
        }

        var profile = ai.Profiles.TryGetValue(name, out var current) ? current : new AiProfile();
        var profiles = new Dictionary<string, AiProfile>(ai.Profiles, StringComparer.Ordinal) { [name] = profile with { Model = value } };
        WriteAiSection(project.ManifestPath, ai with { Profiles = profiles });
        project.ReloadManifest();
    }

    /// <summary>Guarda o manifesto como era, uma vez só: a primeira cópia nunca é trocada.</summary>
    internal static void BackupOnce(string manifestPath)
    {
        var directory = Path.Combine(Path.GetDirectoryName(manifestPath)!, ".studio");
        var backup = Path.Combine(directory, BackupFileName);
        if (File.Exists(backup))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        File.Copy(manifestPath, backup);
    }

    private static ProjectOption? ModelOption(ScriptProject project) =>
        project.OptionDefinitions.FirstOrDefault(o => o.Type == ProjectOptionTypes.AiModel);

    private static string OptionText(ScriptProject project, ProjectOption option) =>
        (project.OptionValues.TryGetValue(option.Key, out var saved) && saved.ValueKind == JsonValueKind.String
            ? saved.GetString()
            : DefaultText(option))?.Trim() ?? string.Empty;

    private static string DefaultText(ProjectOption option) =>
        option.Default is { ValueKind: JsonValueKind.String } value ? value.GetString()!.Trim() : string.Empty;

    private static string DefaultProfileOf(AiSettings ai) =>
        string.IsNullOrWhiteSpace(ai.DefaultProfile) ? AiSettings.DefaultProfileName : ai.DefaultProfile.Trim();

    private static string ModelOf(AiSettings ai, string profile) =>
        ai.Profiles.TryGetValue(profile, out var p) ? (p.Model ?? string.Empty).Trim() : string.Empty;

    /// <summary>
    /// Troca (ou acrescenta) a propriedade <c>ai</c> do manifesto, mantendo as outras propriedades na ordem em que
    /// estavam (inclusive as que o Studio não conhece). Comentários do JSON se perdem.
    /// </summary>
    internal static void WriteAiSection(string manifestPath, AiSettings settings)
    {
        BackupOnce(manifestPath);
        var original = File.ReadAllBytes(manifestPath);
        var bom = original.Length >= 3 && original[0] == 0xEF && original[1] == 0xBB && original[2] == 0xBF;
        var json = bom ? new ReadOnlyMemory<byte>(original, 3, original.Length - 3) : new ReadOnlyMemory<byte>(original);
        using var manifest = JsonDocument.Parse(json, s_manifestRead);
        if (manifest.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"O {ScriptProject.ManifestFileName} não é um objeto JSON.");
        }

        using var ai = JsonDocument.Parse(SerializeAiSection(settings));
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, s_manifestWrite))
        {
            w.WriteStartObject();
            var written = false;
            foreach (var property in manifest.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "ai", StringComparison.OrdinalIgnoreCase))
                {
                    if (!written)
                    {
                        w.WritePropertyName("ai");
                        ai.RootElement.WriteTo(w);
                        written = true;
                    }

                    continue;
                }

                property.WriteTo(w);
            }

            if (!written)
            {
                w.WritePropertyName("ai");
                ai.RootElement.WriteTo(w);
            }

            w.WriteEndObject();
        }

        var text = Encoding.UTF8.GetString(buffer.WrittenSpan) + Environment.NewLine;
        var temp = manifestPath + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(bom));
        File.Move(temp, manifestPath, overwrite: true);
    }

    /// <summary>
    /// O objeto <c>ai</c> escrito por <see cref="AiSettings.WriteTo"/>. Aceita as duas leituras do contrato: o
    /// <c>WriteTo</c> escreve só o valor (objeto) ou a propriedade inteira (<c>"ai": {...}</c>).
    /// </summary>
    private static ReadOnlyMemory<byte> SerializeAiSection(AiSettings settings)
    {
        var buffer = new ArrayBufferWriter<byte>();
        try
        {
            using var w = new Utf8JsonWriter(buffer);
            settings.WriteTo(w);
            w.Flush();
        }
        catch (InvalidOperationException)
        {
            // Escreveu o nome da propriedade na raiz: embrulha num objeto e tira o valor de "ai".
            var wrapped = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(wrapped))
            {
                w.WriteStartObject();
                settings.WriteTo(w);
                w.WriteEndObject();
            }

            using var doc = JsonDocument.Parse(wrapped.WrittenMemory);
            return Encoding.UTF8.GetBytes(doc.RootElement.GetProperty("ai").GetRawText());
        }

        using (var doc = JsonDocument.Parse(buffer.WrittenMemory))
        {
            // Escreveu {"ai": {...}} inteiro: usa só o valor.
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && !root.TryGetProperty("profiles", out _)
                && root.TryGetProperty("ai", out var inner)
                && inner.ValueKind == JsonValueKind.Object)
            {
                return Encoding.UTF8.GetBytes(inner.GetRawText());
            }
        }

        return buffer.WrittenMemory.ToArray();
    }
}
