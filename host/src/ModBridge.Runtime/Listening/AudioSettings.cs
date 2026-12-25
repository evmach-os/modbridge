using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Runtime.Listening;

/// <summary>O que é ouvido.</summary>
public enum AudioSource
{
    /// <summary>A voz do usuário.</summary>
    Microphone,

    /// <summary>O som do jogo conectado (só o processo dele).</summary>
    Game,
}

/// <summary>Ajustes de uma fonte. Tudo desligado por padrão: quem liga é o usuário, na tela Áudio.</summary>
public sealed record AudioSourceSettings
{
    /// <summary>A IA ouve esta fonte.</summary>
    public bool Enabled { get; init; }

    /// <summary>Mudo rápido: continua ligada, mas com o dispositivo solto.</summary>
    public bool Muted { get; init; }

    /// <summary>Volume de captação (dB, -30 a 30).</summary>
    public float GainDb { get; init; }

    /// <summary>Disparo: nível (dBFS, -80 a 0) a partir do qual o detector de fala é consultado.</summary>
    public float TriggerDb { get; init; } = -45;

    /// <summary>Sensibilidade da fala: <c>low</c>, <c>medium</c> ou <c>high</c>.</summary>
    public string Sensitivity { get; init; } = "medium";

    /// <summary>Silêncio de fala que encerra o trecho.</summary>
    public int EndSilenceMs { get; init; } = 700;

    /// <summary>Quanto do som anterior à fala entra no trecho.</summary>
    public int PreRollMs { get; init; } = 300;

    /// <summary>Voz mínima para valer (0 = pela sensibilidade).</summary>
    public int MinSpeechMs { get; init; }

    /// <summary>Duração máxima de um trecho.</summary>
    public int MaxSeconds { get; init; } = 15;

    /// <summary>Microfone: id do dispositivo (vazio = o padrão do Windows).</summary>
    public string DeviceId { get; init; } = "";

    /// <summary>Microfone: só capta com a tecla apertada.</summary>
    public bool PushToTalk { get; init; }

    /// <summary>Microfone: a tecla de falar (código virtual do Windows; padrão V).</summary>
    public int TalkKey { get; init; } = 0x56;

    /// <summary>Microfone: descontar o que sai pela caixa de som (o cancelamento de eco do Windows 11, onde existir).</summary>
    public bool CancelEcho { get; init; } = true;

    internal AudioSourceSettings Normalized() => this with
    {
        GainDb = float.IsFinite(GainDb) ? Math.Clamp(GainDb, -30, 30) : 0,
        TriggerDb = float.IsFinite(TriggerDb) ? Math.Clamp(TriggerDb, -80, 0) : -45,
        Sensitivity = Sensitivity is "low" or "high" ? Sensitivity : "medium",
        EndSilenceMs = Math.Clamp(EndSilenceMs, 200, 5_000),
        PreRollMs = Math.Clamp(PreRollMs, 0, 2_000),
        MinSpeechMs = Math.Clamp(MinSpeechMs, 0, 3_000),
        MaxSeconds = Math.Clamp(MaxSeconds, 1, 28),
        DeviceId = (DeviceId ?? "").Trim(),
        TalkKey = TalkKey is > 0 and < 0xFF ? TalkKey : 0x56,
    };
}

/// <summary>"A companheira fala": a voz dela pelo jogo ou na saída de som deste computador. Desligada por padrão.</summary>
public sealed record CompanionVoiceSettings
{
    /// <summary>Ela fala em voz alta (o texto no jogo aparece sempre).</summary>
    public bool Enabled { get; init; }

    /// <summary>Mudo rápido.</summary>
    public bool Muted { get; init; }

    /// <summary>Volume, 0 a 100.</summary>
    public int Volume { get; init; } = 80;

    /// <summary>Saída de som (vazio = a padrão do Windows).</summary>
    public string DeviceId { get; init; } = "";

    /// <summary>Ela se cala quando o usuário começa a falar (com o microfone ligado).</summary>
    public bool StopWhenISpeak { get; init; } = true;

    /// <summary>Ao ser interrompida, primeiro baixa o volume: "aham", tosse e risada não a calam. Desligado, cala com 0,3 s de voz.</summary>
    public bool SoftInterrupt { get; init; } = true;

    /// <summary>A voz vem de onde ela está.</summary>
    public bool Directional { get; init; } = true;

    /// <summary>De longe, a voz não fica mais baixa que isto (0 a 100, parte do volume). Só na saída deste computador.</summary>
    public int MinimumVolume { get; init; } = 35;

    /// <summary>Quem joga no mesmo mundo, perto dela e com o mod, também ouve (só nos jogos que tocam a voz).</summary>
    public bool OthersHear { get; init; } = true;

    internal CompanionVoiceSettings Normalized() => this with
    {
        Volume = Math.Clamp(Volume, 0, 100),
        MinimumVolume = Math.Clamp(MinimumVolume, 0, 100),
        DeviceId = (DeviceId ?? "").Trim(),
    };
}

/// <summary>Todos os ajustes da tela Áudio.</summary>
public sealed record AudioSettings
{
    public AudioSourceSettings Microphone { get; init; } = new();

    /// <summary>O volume do jogo fica por baixo da música: dispara um pouco antes.</summary>
    public AudioSourceSettings Game { get; init; } = new() { TriggerDb = -50 };

    /// <summary>Idioma da fala (<c>pt</c>, <c>en</c>… ou <c>auto</c>).</summary>
    public string Language { get; init; } = "pt";

    /// <summary>Modelo de fala do motor (vazio = o recomendado).</summary>
    public string Model { get; init; } = "";

    /// <summary>Nomes e palavras que costumam aparecer (ajuda a transcrição).</summary>
    public string Vocabulary { get; init; } = "Nova, vem, para, fica, segue, ataca, pega, volta, cura, baú, poção, ferro";

    public AudioSourceSettings this[AudioSource source] => source == AudioSource.Microphone ? Microphone : Game;

    /// <summary>A voz da companheira.</summary>
    public CompanionVoiceSettings Companion { get; init; } = new();

    public AudioSettings With(AudioSource source, AudioSourceSettings value) =>
        source == AudioSource.Microphone ? this with { Microphone = value } : this with { Game = value };

    internal AudioSettings Normalized() => this with
    {
        Microphone = (Microphone ?? new()).Normalized(),
        Game = (Game ?? new()).Normalized() with { PushToTalk = false, DeviceId = "" },
        Companion = (Companion ?? new()).Normalized(),
        Language = string.IsNullOrWhiteSpace(Language) ? "pt" : Language.Trim().ToLowerInvariant(),
        Model = (Model ?? "").Trim(),
        Vocabulary = (Vocabulary ?? "").Trim() is { Length: > 400 } v ? v[..400] : (Vocabulary ?? "").Trim(),
    };
}

/// <summary>
/// <c>audio.json</c> na pasta de dados. O arquivo leva um selo (feito por <paramref name="seal"/>, no Studio a proteção de
/// dados do Windows): editado por fora — por um script, por uma IA com acesso aos arquivos — ele volta com tudo
/// DESLIGADO. Ligar o microfone é só pela tela.
/// </summary>
/// <param name="path">Caminho do arquivo.</param>
/// <param name="seal">Sela um resumo dos ajustes.</param>
/// <param name="unseal">Abre o selo (nulo = inválido).</param>
public sealed class AudioSettingsStore(string path, Func<byte[], byte[]> seal, Func<byte[], byte[]?> unseal)
{
    private sealed record Saved(AudioSettings Settings, string Seal);

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _lock = new();
    private AudioSettings? _current;

    /// <summary>Os ajustes atuais.</summary>
    public AudioSettings Current
    {
        get
        {
            lock (_lock)
            {
                return _current ??= Load();
            }
        }
    }

    /// <summary>Grava os ajustes novos (normalizados) e os devolve.</summary>
    public AudioSettings Save(AudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_lock)
        {
            _current = settings.Normalized();
            var text = JsonSerializer.Serialize(new Saved(_current, Convert.ToBase64String(seal(Digest(_current)))), s_json);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
            return _current;
        }
    }

    private AudioSettings Load()
    {
        try
        {
            if (!File.Exists(path) || JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), s_json) is not { Settings: { } settings } saved)
            {
                return new AudioSettings();
            }

            var known = unseal(Convert.FromBase64String(saved.Seal ?? ""));
            var genuine = known is not null && CryptographicOperations.FixedTimeEquals(known, Digest(settings));
            settings = settings.Normalized();
            return genuine
                ? settings
                : settings with
                {
                    Microphone = settings.Microphone with { Enabled = false },
                    Game = settings.Game with { Enabled = false },
                    Companion = settings.Companion with { Enabled = false },
                };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or FormatException or CryptographicException)
        {
            return new AudioSettings();
        }
    }

    private static byte[] Digest(AudioSettings settings)
    {
        var json = JsonSerializer.SerializeToNode(settings, JsonSerializerOptions.Web)!.AsObject();
        foreach (var source in (string[])["microphone", "game"])
        {
            // Ajuste da 0.7.0: no padrão, o selo de antes continua valendo.
            if (json[source] is JsonObject listen && listen["cancelEcho"]?.GetValue<bool>() == true)
            {
                listen.Remove("cancelEcho");
            }
        }

        if (settings.Companion is null || settings.Companion == new CompanionVoiceSettings())
        {
            // Um arquivo da 0.5.0 não tem esta parte: sem ela no resumo, o selo antigo continua valendo.
            json.Remove("companion");
        }
        else if (json["companion"] is JsonObject companion)
        {
            // O mesmo para os ajustes que vieram depois, enquanto estão no padrão.
            var standard = JsonSerializer.SerializeToNode(new CompanionVoiceSettings(), JsonSerializerOptions.Web)!.AsObject();
            foreach (var name in (string[])["directional", "minimumVolume", "othersHear", "softInterrupt"])
            {
                if (JsonNode.DeepEquals(companion[name], standard[name]))
                {
                    companion.Remove(name);
                }
            }
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(json.ToJsonString(JsonSerializerOptions.Web)));
    }
}
