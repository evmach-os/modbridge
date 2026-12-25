using System.Globalization;
using System.Text.Json;
using ModBridge.Memory;

namespace ModBridge.Scripting;

/// <summary>
/// Memória de personagem do projeto: seção opcional <c>"memory"</c> do manifesto
/// (<c>{ "storage": "json" | "sqlite", "autosaveSeconds": 3, "maxEpisodes": 300 }</c>). Sem a seção:
/// <see cref="Default"/> (JSON, 3 s, 300 episódios).
/// </summary>
public sealed record ProjectMemorySettings
{
    /// <summary>Gravação automática padrão (segundos depois da primeira mudança).</summary>
    public const double DefaultAutosaveSeconds = 3;

    /// <summary>Episódios por memória antes de compactar, padrão.</summary>
    public const int DefaultMaxEpisodes = 300;

    /// <summary>Maior <see cref="AutosaveSeconds"/> aceito (1 hora).</summary>
    public const double MaxAutosaveSeconds = 3600;

    /// <summary>Maior <see cref="MaxEpisodes"/> aceito.</summary>
    public const int MaxEpisodesLimit = 100_000;

    /// <summary>Sem a seção <c>"memory"</c>: JSON, 3 s, 300 episódios.</summary>
    public static ProjectMemorySettings Default { get; } = new();

    /// <summary>Formato em disco (<c>"json"</c> = um arquivo por memória; <c>"sqlite"</c> = <c>.state/memoria.db</c>).</summary>
    public MemoryStorage Storage { get; init; } = MemoryStorage.Json;

    /// <summary>Segundos entre a primeira mudança e a gravação automática (0 = só ao parar/recarregar e no <c>SaveAsync</c>).</summary>
    public double AutosaveSeconds { get; init; } = DefaultAutosaveSeconds;

    /// <summary>Episódios por memória antes de compactar (resumo pela IA ou corte dos mais velhos).</summary>
    public int MaxEpisodes { get; init; } = DefaultMaxEpisodes;

    /// <summary>Episódios mais novos mantidos inteiros na compactação (metade de <see cref="MaxEpisodes"/>).</summary>
    public int KeepAfterCompaction => Math.Max(1, MaxEpisodes / 2);

    /// <summary>Opções do <see cref="MemoryStore"/> para estas configurações.</summary>
    /// <param name="directory">Pasta das memórias (<c>&lt;projeto&gt;/.state/memoria</c>).</param>
    /// <param name="summarizer">Resumo dos episódios antigos (IA); nulo = corta os mais velhos.</param>
    /// <param name="log">Avisos do store.</param>
    /// <param name="timeProvider">Relógio (nulo = do sistema).</param>
    public MemoryOptions ToOptions(
        string directory,
        MemorySummarizer? summarizer = null,
        Action<string>? log = null,
        TimeProvider? timeProvider = null) => new()
    {
        Directory = directory,
        Storage = Storage,
        AutosaveDelay = AutosaveSeconds > 0 ? TimeSpan.FromSeconds(AutosaveSeconds) : TimeSpan.Zero,
        MaxEpisodes = MaxEpisodes,
        KeepAfterCompaction = KeepAfterCompaction,
        TimeProvider = timeProvider ?? TimeProvider.System,
        Summarizer = summarizer,
        Log = log,
    };

    /// <summary>Lê a seção <c>"memory"</c> (nomes sem diferença de maiúsculas; campos ausentes ficam no padrão).</summary>
    /// <exception cref="InvalidDataException">Valor inválido (mensagem em pt-BR).</exception>
    internal static ProjectMemorySettings Parse(JsonElement section)
    {
        if (section.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("a seção \"memory\" precisa ser um objeto.");
        }

        var result = Default;
        foreach (var property in section.EnumerateObject())
        {
            var value = property.Value;
            if (value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (Is(property, "storage"))
            {
                var text = value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim().ToLowerInvariant() : null;
                result = result with
                {
                    Storage = text switch
                    {
                        "json" => MemoryStorage.Json,
                        "sqlite" => MemoryStorage.Sqlite,
                        _ => throw new InvalidDataException(
                            $"\"memory.storage\" precisa ser \"json\" ou \"sqlite\" (veio {value.GetRawText()})."),
                    },
                };
            }
            else if (Is(property, "autosaveSeconds"))
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var seconds) || !double.IsFinite(seconds)
                    || seconds < 0 || seconds > MaxAutosaveSeconds)
                {
                    throw new InvalidDataException(
                        $"\"memory.autosaveSeconds\" precisa ser um número de 0 a {MaxAutosaveSeconds.ToString(CultureInfo.InvariantCulture)} (veio {value.GetRawText()}).");
                }

                result = result with { AutosaveSeconds = seconds };
            }
            else if (Is(property, "maxEpisodes"))
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var max) || max < 1 || max > MaxEpisodesLimit)
                {
                    throw new InvalidDataException(
                        $"\"memory.maxEpisodes\" precisa ser um inteiro de 1 a {MaxEpisodesLimit.ToString(CultureInfo.InvariantCulture)} (veio {value.GetRawText()}).");
                }

                result = result with { MaxEpisodes = max };
            }
        }

        return result;
    }

    /// <summary>Escreve o objeto da seção (só o objeto, sem o nome da propriedade).</summary>
    internal void WriteTo(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteString("storage", Storage == MemoryStorage.Sqlite ? "sqlite" : "json");
        writer.WriteNumber("autosaveSeconds", AutosaveSeconds);
        writer.WriteNumber("maxEpisodes", MaxEpisodes);
        writer.WriteEndObject();
    }

    private static bool Is(JsonProperty property, string name) =>
        string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase);
}
