using System.Globalization;
using System.Text.Json;
using ModBridge.Llm;

namespace ModBridge.Ai;

/// <summary>
/// Configuração de IA do projeto (seção <c>ai</c> do <c>modbridge.project.json</c>): perfis com nome, o perfil
/// padrão, o endereço do motor-llm e se o rastro das chamadas fica ligado. Sempre há o perfil <c>padrao</c> (o modelo
/// padrão do ModBridge — <see cref="AiMotors.DefaultModel"/> —, senão o do motor). Além dos perfis do manifesto,
/// <see cref="Resolve"/> aceita os perfis por modelo <c>modelo:&lt;nome&gt;</c> (<see cref="ProfileForModel"/>).
/// </summary>
/// <remarks>Igualdade por valor (perfis comparados um a um).</remarks>
public sealed record AiSettings
{
    /// <summary>Nome do perfil que sempre existe (usa o modelo padrão do ModBridge, senão o do motor).</summary>
    public const string DefaultProfileName = "padrao";

    /// <summary>
    /// Prefixo dos perfis por modelo, criados na hora por <see cref="Resolve"/>: <c>modelo:gemma-4-E4B-it</c> = os limites
    /// do perfil padrão do projeto com esse modelo (<see cref="ProfileForModel"/> devolve esses nomes).
    /// </summary>
    public const string ModelProfilePrefix = "modelo:";

    /// <summary>
    /// Perfil por modelo que segue o modelo padrão do ModBridge (<see cref="AiMotors.DefaultModel"/>, senão o do motor)
    /// com os limites do perfil padrão do projeto: o de <c>ProfileForModel("")</c> quando o perfil padrão fixa um modelo.
    /// </summary>
    public const string DefaultModelProfileName = ModelProfilePrefix + DefaultProfileName;

    private static readonly IReadOnlyDictionary<string, AiProfile> DefaultProfiles =
        new Dictionary<string, AiProfile>(StringComparer.Ordinal) { [DefaultProfileName] = new AiProfile() };

    private static readonly AiProfile ImplicitDefault = new();

    /// <summary>Perfil usado quando ninguém diz qual.</summary>
    public string DefaultProfile { get; init; } = DefaultProfileName;

    /// <summary>Perfis pelo nome (sempre contém <c>padrao</c> quando vem de <see cref="Parse"/>).</summary>
    public IReadOnlyDictionary<string, AiProfile> Profiles { get; init; } = DefaultProfiles;

    /// <summary>Endereço do motor: <c>pipe://nome</c> ou <c>tcp://host:porta</c>; nulo = a resolução padrão.</summary>
    public string? Address { get; init; }

    /// <summary>Registrar as chamadas no rastro (<see cref="AiTrace"/>).</summary>
    public bool Trace { get; init; } = true;

    /// <summary>Configuração padrão: só o perfil <c>padrao</c>, endereço padrão, rastro ligado.</summary>
    public static AiSettings Default { get; } = new();

    /// <summary>Nomes dos perfis (os configurados e, se faltar, <c>padrao</c>).</summary>
    internal IReadOnlyList<string> ProfileNames
    {
        get
        {
            var names = (Profiles ?? DefaultProfiles).Keys.ToList();
            if (!names.Contains(DefaultProfileName, StringComparer.Ordinal))
            {
                names.Add(DefaultProfileName);
            }

            return names;
        }
    }

    /// <summary>
    /// Lê a seção <c>ai</c> do manifesto. Campos ausentes ficam com o padrão; campos com tipo errado lançam
    /// <see cref="AiException"/> com o caminho do campo. <c>null</c>/ausente = <see cref="Default"/>.
    /// </summary>
    /// <exception cref="AiException">Campo com tipo ou valor inválido.</exception>
    public static AiSettings Parse(JsonElement aiSection)
    {
        if (aiSection.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return Default;
        }

        if (aiSection.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("ai", "um objeto");
        }

        var defaultProfile = ReadString(aiSection, "defaultProfile", "ai.defaultProfile");
        var address = ReadString(aiSection, "address", "ai.address");
        var trace = ReadBool(aiSection, "trace", "ai.trace") ?? true;

        if (!string.IsNullOrWhiteSpace(address) && !LlmAddress.TryParse(address, out _))
        {
            throw new AiException(
                $"Seção \"ai\" do manifesto: \"ai.address\" deve ser pipe://nome ou tcp://host:porta (veio \"{address}\").");
        }

        var profiles = new Dictionary<string, AiProfile>(StringComparer.Ordinal);
        if (TryGet(aiSection, "profiles", out var section) && section.ValueKind != JsonValueKind.Null)
        {
            if (section.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("ai.profiles", "um objeto (nome → perfil)");
            }

            foreach (var property in section.EnumerateObject())
            {
                var name = property.Name.Trim();
                if (name.Length == 0)
                {
                    throw new AiException("Seção \"ai\" do manifesto: há um perfil sem nome em \"ai.profiles\".");
                }

                profiles[name] = ParseProfile(name, property.Value);
            }
        }

        if (!profiles.ContainsKey(DefaultProfileName))
        {
            profiles[DefaultProfileName] = new AiProfile();
        }

        return new AiSettings
        {
            DefaultProfile = string.IsNullOrWhiteSpace(defaultProfile) ? DefaultProfileName : defaultProfile.Trim(),
            Profiles = profiles,
            Address = string.IsNullOrWhiteSpace(address) ? null : address.Trim(),
            Trace = trace,
        };
    }

    /// <summary>
    /// Escreve o <b>objeto</b> da seção <c>ai</c> (sem o nome da propriedade): quem salva o manifesto escreve
    /// <c>"ai"</c> antes. O perfil <c>padrao</c> implícito (sem nada configurado) não é escrito.
    /// </summary>
    public void WriteTo(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteString("defaultProfile", string.IsNullOrWhiteSpace(DefaultProfile) ? DefaultProfileName : DefaultProfile);
        if (Address is null)
        {
            writer.WriteNull("address");
        }
        else
        {
            writer.WriteString("address", Address);
        }

        writer.WriteBoolean("trace", Trace);
        writer.WriteStartObject("profiles");
        foreach (var (name, profile) in Profiles ?? DefaultProfiles)
        {
            if (name == DefaultProfileName && (profile with { Name = DefaultProfileName }).Equals(ImplicitDefault))
            {
                continue;
            }

            writer.WriteStartObject(name);
            WriteProfile(writer, profile);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    /// <summary>
    /// O perfil pelo nome (nulo/vazio = <see cref="DefaultProfile"/>). <c>padrao</c> sempre existe; <c>modelo:&lt;nome&gt;</c>
    /// (<see cref="ModelProfilePrefix"/>) que não está no manifesto é um perfil por modelo, criado na hora com os limites
    /// do perfil padrão (<see cref="ProfileForModel"/>). Perfil sem <c>model</c> sai com o modelo padrão do ModBridge
    /// (<see cref="AiMotors.DefaultModel"/>) quando ele está definido; senão continua vazio (= o padrão do motor).
    /// </summary>
    /// <exception cref="AiException">Perfil desconhecido (a mensagem lista os perfis que existem).</exception>
    public AiProfile Resolve(string? name)
    {
        var wanted = string.IsNullOrWhiteSpace(name) ? DefaultProfileNameOrPadrao : name.Trim();
        return WithDefaultModel(ResolveConfigured(wanted));
    }

    /// <summary>
    /// O nome de um perfil que usa <paramref name="model"/> — para transformar o valor de uma opção <c>ai-model</c> (ou de
    /// um <c>choice</c> antigo de modelo) num perfil de <c>ctx.Ai(perfil)</c>, <c>.Profile(perfil)</c>... Nunca lança;
    /// nunca devolve nulo. Na ordem:
    /// <list type="number">
    /// <item><description>nulo/vazio = o modelo padrão do ModBridge: o perfil padrão do projeto se ele não fixa modelo
    /// (com a seção <c>ai</c> padrão, <c>padrao</c>); senão <see cref="DefaultModelProfileName"/> (os limites do perfil
    /// padrão, com o modelo padrão do ModBridge);</description></item>
    /// <item><description>um perfil do manifesto com esse <b>nome</b>, <c>padrao</c> ou um nome <c>modelo:...</c>
    /// (compatibilidade: opções antigas guardavam o nome do perfil);</description></item>
    /// <item><description>o perfil padrão do projeto, se o <c>model</c> dele é esse (sem diferença de maiúsculas);</description></item>
    /// <item><description>o primeiro perfil do manifesto com esse <c>model</c>;</description></item>
    /// <item><description>senão <c>modelo:&lt;nome&gt;</c>, um perfil criado na hora por <see cref="Resolve"/>: os mesmos
    /// limites do perfil padrão (system, tokens, temperatura, prazo, reserva...), com esse modelo, sem placa esperada e
    /// sem pré-carga.</description></item>
    /// </list>
    /// </summary>
    /// <param name="model">O nome do modelo no motor-llm (ex.: <c>gemma-4-E4B-it</c>); nulo/vazio = o padrão.</param>
    public string ProfileForModel(string? model)
    {
        var profiles = Profiles ?? DefaultProfiles;
        var defaultName = DefaultProfileNameOrPadrao;
        var wanted = model?.Trim();
        if (string.IsNullOrEmpty(wanted))
        {
            return ConfiguredModelOf(defaultName) is { Length: 0 } ? defaultName : DefaultModelProfileName;
        }

        if ((profiles.TryGetValue(wanted, out var named) && named is not null)
            || wanted == DefaultProfileName
            || IsModelProfileName(wanted))
        {
            return wanted;
        }

        if (ConfiguredModelOf(defaultName) is { Length: > 0 } defaultModel && SameModel(defaultModel, wanted))
        {
            return defaultName;
        }

        foreach (var (name, profile) in profiles)
        {
            if (profile is not null && SameModel(profile.Model, wanted))
            {
                return name;
            }
        }

        return ModelProfilePrefix + wanted;
    }

    /// <summary>O nome é de um perfil por modelo (<c>modelo:&lt;nome&gt;</c>, com o nome do modelo)?</summary>
    public static bool IsModelProfileName(string? name) =>
        name is not null
        && name.Trim() is var trimmed
        && trimmed.StartsWith(ModelProfilePrefix, StringComparison.Ordinal)
        && trimmed.Length > ModelProfilePrefix.Length
        && !string.IsNullOrWhiteSpace(trimmed[ModelProfilePrefix.Length..]);

    /// <summary><see cref="DefaultProfile"/> sem espaços (vazio = <c>padrao</c>).</summary>
    private string DefaultProfileNameOrPadrao =>
        string.IsNullOrWhiteSpace(DefaultProfile) ? DefaultProfileName : DefaultProfile.Trim();

    /// <summary>O perfil como está no manifesto (ou o perfil por modelo), sem o modelo padrão do ModBridge.</summary>
    private AiProfile ResolveConfigured(string wanted)
    {
        if ((Profiles ?? DefaultProfiles).TryGetValue(wanted, out var profile) && profile is not null)
        {
            return string.Equals(profile.Name, wanted, StringComparison.Ordinal) ? profile : profile with { Name = wanted };
        }

        if (wanted == DefaultProfileName)
        {
            return ImplicitDefault;
        }

        if (IsModelProfileName(wanted))
        {
            var model = wanted[ModelProfilePrefix.Length..].Trim();
            return ModelProfileBasis() with
            {
                Name = wanted,
                Model = wanted == DefaultModelProfileName ? "" : model,
                Device = null,
                Preload = false,
            };
        }

        throw new AiException(
            $"O perfil de IA \"{wanted}\" não existe. Perfis do projeto: {string.Join(", ", ProfileNames)}.",
            "error",
            wanted);
    }

    /// <summary>
    /// A base dos perfis por modelo: o perfil padrão do projeto, senão <c>padrao</c> (um perfil padrão que também é por
    /// modelo não serve de base: não há recursão).
    /// </summary>
    private AiProfile ModelProfileBasis()
    {
        var profiles = Profiles ?? DefaultProfiles;
        if (profiles.TryGetValue(DefaultProfileNameOrPadrao, out var basis) && basis is not null)
        {
            return basis;
        }

        return profiles.TryGetValue(DefaultProfileName, out var padrao) && padrao is not null ? padrao : ImplicitDefault;
    }

    /// <summary>O <c>model</c> do perfil no manifesto (sem espaços; <c>padrao</c> implícito = vazio); nulo se não existe.</summary>
    private string? ConfiguredModelOf(string name)
    {
        if ((Profiles ?? DefaultProfiles).TryGetValue(name, out var profile) && profile is not null)
        {
            return (profile.Model ?? "").Trim();
        }

        return name == DefaultProfileName ? "" : null;
    }

    private static bool SameModel(string? a, string b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Perfil sem modelo → o modelo padrão do ModBridge, se definido (lido a cada pedido: trocar vale na hora).</summary>
    private static AiProfile WithDefaultModel(AiProfile profile) =>
        string.IsNullOrWhiteSpace(profile.Model) && AiMotors.DefaultModel is { } model ? profile with { Model = model } : profile;

    /// <summary>Igualdade por valor (endereço, rastro, perfil padrão e cada perfil).</summary>
    public bool Equals(AiSettings? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (!string.Equals(DefaultProfile, other.DefaultProfile, StringComparison.Ordinal)
            || !string.Equals(Address, other.Address, StringComparison.Ordinal)
            || Trace != other.Trace)
        {
            return false;
        }

        var mine = Profiles ?? DefaultProfiles;
        var theirs = other.Profiles ?? DefaultProfiles;
        if (mine.Count != theirs.Count)
        {
            return false;
        }

        foreach (var (name, profile) in mine)
        {
            if (!theirs.TryGetValue(name, out var o) || !Equals(profile, o))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Código de dispersão coerente com <see cref="Equals(AiSettings?)"/>.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(DefaultProfile, StringComparer.Ordinal);
        hash.Add(Address, StringComparer.Ordinal);
        hash.Add(Trace);
        foreach (var name in (Profiles ?? DefaultProfiles).Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            hash.Add(name, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    private static AiProfile ParseProfile(string name, JsonElement e)
    {
        var path = $"ai.profiles.{name}";
        if (e.ValueKind == JsonValueKind.Null)
        {
            return new AiProfile { Name = name };
        }

        if (e.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(path, "um objeto");
        }

        var defaults = new AiProfile();
        var timeoutMs = ReadLong(e, "timeoutMs", path + ".timeoutMs");
        var maxCalls = ReadInt(e, "maxCallsPerMinute", path + ".maxCallsPerMinute") ?? 0;
        if (maxCalls < 0)
        {
            throw Invalid(path + ".maxCallsPerMinute", "um número inteiro maior ou igual a 0");
        }

        var maxTokens = ReadInt(e, "maxTokens", path + ".maxTokens");
        if (maxTokens is <= 0)
        {
            throw Invalid(path + ".maxTokens", "um número inteiro maior que 0");
        }

        var imageTokens = ReadInt(e, "imageTokens", path + ".imageTokens") ?? defaults.ImageTokens;
        if (imageTokens < 0)
        {
            throw Invalid(path + ".imageTokens", "um número inteiro maior ou igual a 0");
        }

        var contextTokens = ReadInt(e, "contextTokens", path + ".contextTokens") ?? defaults.ContextTokens;
        if (contextTokens < 0)
        {
            throw Invalid(path + ".contextTokens", "um número inteiro maior ou igual a 0");
        }

        var conversationTokens = ReadInt(e, "conversationTokens", path + ".conversationTokens") ?? defaults.ConversationTokens;
        if (conversationTokens < 0)
        {
            throw Invalid(path + ".conversationTokens", "um número inteiro maior ou igual a 0");
        }

        var device = ReadString(e, "device", path + ".device");
        return new AiProfile
        {
            Name = name,
            Model = ReadString(e, "model", path + ".model")?.Trim() ?? "",
            Device = string.IsNullOrWhiteSpace(device) ? null : device.Trim(),
            Preload = ReadBool(e, "preload", path + ".preload") ?? false,
            SystemPrompt = ReadString(e, "system", path + ".system") ?? "",
            MaxTokens = maxTokens,
            Temperature = ReadFloat(e, "temperature", path + ".temperature"),
            Think = ReadBool(e, "think", path + ".think"),
            Priority = ReadInt(e, "priority", path + ".priority") ?? 0,
            ImageTokens = imageTokens,
            ContextTokens = contextTokens,
            ConversationTokens = conversationTokens,
            Fallback = ReadStringList(e, "fallback", path + ".fallback"),
            Timeout = timeoutMs is null
                ? defaults.Timeout
                : timeoutMs.Value <= 0 ? System.Threading.Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(timeoutMs.Value),
            MaxCallsPerMinute = maxCalls,
        };
    }

    private static void WriteProfile(Utf8JsonWriter writer, AiProfile p)
    {
        var defaults = new AiProfile();
        writer.WriteString("model", p.Model ?? "");
        if (p.Device is not null)
        {
            writer.WriteString("device", p.Device);
        }

        if (p.Preload)
        {
            writer.WriteBoolean("preload", true);
        }

        if (!string.IsNullOrEmpty(p.SystemPrompt))
        {
            writer.WriteString("system", p.SystemPrompt);
        }

        if (p.MaxTokens is { } maxTokens)
        {
            writer.WriteNumber("maxTokens", maxTokens);
        }

        if (p.Temperature is { } temperature)
        {
            writer.WriteNumber("temperature", temperature);
        }

        if (p.Think is { } think)
        {
            writer.WriteBoolean("think", think);
        }

        if (p.Priority != 0)
        {
            writer.WriteNumber("priority", p.Priority);
        }

        if (p.ImageTokens != defaults.ImageTokens)
        {
            writer.WriteNumber("imageTokens", p.ImageTokens);
        }

        if (p.ContextTokens != defaults.ContextTokens)
        {
            writer.WriteNumber("contextTokens", p.ContextTokens);
        }

        if (p.ConversationTokens != defaults.ConversationTokens)
        {
            writer.WriteNumber("conversationTokens", p.ConversationTokens);
        }

        if (p.Fallback is { Count: > 0 } fallback)
        {
            writer.WriteStartArray("fallback");
            foreach (var name in fallback)
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
        }

        if (p.Timeout != defaults.Timeout)
        {
            var ms = p.Timeout <= TimeSpan.Zero || p.Timeout == System.Threading.Timeout.InfiniteTimeSpan
                ? 0
                : (long)Math.Ceiling(p.Timeout.TotalMilliseconds);
            writer.WriteNumber("timeoutMs", ms);
        }

        if (p.MaxCallsPerMinute != 0)
        {
            writer.WriteNumber("maxCallsPerMinute", p.MaxCallsPerMinute);
        }
    }

    private static AiException Invalid(string path, string expected) =>
        new($"Seção \"ai\" do manifesto: \"{path}\" deve ser {expected}.");

    /// <summary>Propriedade pelo nome, sem diferenciar maiúsculas (o manifesto é escrito à mão).</summary>
    private static bool TryGet(JsonElement e, string name, out JsonElement value)
    {
        if (e.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in e.EnumerateObject())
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

    private static string? ReadString(JsonElement e, string name, string path)
    {
        if (!TryGet(e, name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return v.ValueKind == JsonValueKind.String ? v.GetString() : throw Invalid(path, "um texto");
    }

    private static bool? ReadBool(JsonElement e, string name, string path)
    {
        if (!TryGet(e, name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(path, "true ou false"),
        };
    }

    private static long? ReadLong(JsonElement e, string name, string path)
    {
        if (!TryGet(e, name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l))
        {
            return l;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && Math.Abs(d % 1) < 1e-9
            && d is >= long.MinValue and <= long.MaxValue)
        {
            return (long)d;
        }

        throw Invalid(path, "um número inteiro");
    }

    private static int? ReadInt(JsonElement e, string name, string path)
    {
        var l = ReadLong(e, name, path);
        if (l is null)
        {
            return null;
        }

        return l.Value is >= int.MinValue and <= int.MaxValue
            ? (int)l.Value
            : throw Invalid(path, "um número inteiro (" + int.MaxValue.ToString(CultureInfo.InvariantCulture) + " no máximo)");
    }

    private static float? ReadFloat(JsonElement e, string name, string path)
    {
        if (!TryGet(e, name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)
            ? (float)d
            : throw Invalid(path, "um número");
    }

    private static IReadOnlyList<string> ReadStringList(JsonElement e, string name, string path)
    {
        if (!TryGet(e, name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (v.ValueKind == JsonValueKind.String)
        {
            var single = v.GetString()?.Trim();
            return string.IsNullOrEmpty(single) ? [] : [single];
        }

        if (v.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(path, "uma lista de nomes de perfil");
        }

        var list = new List<string>();
        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw Invalid(path, "uma lista de nomes de perfil (textos)");
            }

            var text = item.GetString()?.Trim();
            if (!string.IsNullOrEmpty(text) && !list.Contains(text, StringComparer.Ordinal))
            {
                list.Add(text);
            }
        }

        return list;
    }
}
