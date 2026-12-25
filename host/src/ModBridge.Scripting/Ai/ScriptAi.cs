using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Log dos scripts (<see cref="IScriptLog"/>) visto pela camada de IA (<see cref="IAiLog"/>).</summary>
internal sealed class ScriptAiLog(IScriptLog log) : IAiLog
{
    /// <inheritdoc />
    public void Debug(string message) => log.Debug(message);

    /// <inheritdoc />
    public void Info(string message) => log.Info(message);

    /// <inheritdoc />
    public void Warning(string message) => log.Warn(message);

    /// <inheritdoc />
    public void Error(string message, Exception? ex = null)
    {
        if (ex is null)
        {
            log.Error(message);
        }
        else
        {
            log.Error(message, ex);
        }
    }
}

/// <summary>
/// O <see cref="AiEnvironment"/> de um host de scripts (<see cref="ProjectHost"/>, <see cref="ScriptHost"/> ou um
/// contexto avulso). Criado sob demanda e recriado se a sessão mudar (o jogo reconectou), mantendo a mesma
/// <see cref="EventMemory"/> e as mesmas configurações. Fica no contexto padrão: não guarda nada do script.
/// </summary>
internal sealed class ScriptAi
{
    private readonly object _lock = new();
    private readonly ModBridgeClient _client;
    private readonly IAiLog _log;
    private AiSettings _settings;
    private string _settingsJson;
    private AiEnvironment? _environment;

    public ScriptAi(ModBridgeClient client, AiSettings? settings, IScriptLog log)
    {
        _client = client;
        _log = new ScriptAiLog(log);
        _settings = settings ?? AiSettings.Default;
        _settingsJson = AiSettingsJson.ToText(_settings);
        Memory = new EventMemory();
    }

    /// <summary>Memória de eventos (a mesma em todas as sessões deste host).</summary>
    public EventMemory Memory { get; }

    /// <summary>Configurações atuais (do manifesto, ou <see cref="AiSettings.Default"/>).</summary>
    public AiSettings Settings
    {
        get
        {
            lock (_lock)
            {
                return _settings;
            }
        }
    }

    /// <summary>O ambiente da sessão (cria na primeira vez e de novo quando a sessão muda).</summary>
    public AiEnvironment Get(GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_lock)
        {
            if (_environment is { } current && ReferenceEquals(current.Session, session))
            {
                return current;
            }

            _environment = new AiEnvironment(_client, session, _settings, _log, Memory);
            return _environment;
        }
    }

    /// <summary>Troca as configurações (manifesto mudou no hot reload). Devolve falso se nada mudou.</summary>
    public bool UpdateSettings(AiSettings? settings)
    {
        settings ??= AiSettings.Default;
        var json = AiSettingsJson.ToText(settings);
        lock (_lock)
        {
            if (string.Equals(json, _settingsJson, StringComparison.Ordinal))
            {
                return false;
            }

            _settings = settings;
            _settingsJson = json;
            if (_environment is { } current)
            {
                current.Settings = settings;
            }

            return true;
        }
    }

    /// <summary>Guarda o evento na memória (o host chama para cada evento despachado). Nunca lança.</summary>
    public void Record(GameEvent e)
    {
        try
        {
            Memory.Record(e);
        }
        catch (Exception ex)
        {
            _log.Debug($"memória de eventos ignorou {e.Type}: {ex.Message}");
        }
    }

    /// <summary>Carrega em segundo plano os modelos dos perfis com <c>preload</c> (não bloqueia; nunca lança).</summary>
    public void Preload(GameSession session, CancellationToken ct)
    {
        AiEnvironment environment;
        try
        {
            environment = Get(session);
        }
        catch (Exception ex)
        {
            _log.Warning($"IA: não foi possível preparar o ambiente ({ex.Message}).");
            return;
        }

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await environment.PreloadAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _log.Debug($"IA: pré-carga dos perfis falhou: {ex.Message}");
                }
            },
            CancellationToken.None);
    }
}

/// <summary>Seção <c>ai</c> do manifesto como JSON (para salvar e comparar configurações).</summary>
internal static class AiSettingsJson
{
    /// <summary>
    /// JSON compacto das configurações (mesma forma da seção <c>ai</c>), para comparar. Nunca lança: se não der para
    /// escrever, devolve um texto único (conta como "mudou").
    /// </summary>
    public static string ToText(AiSettings settings)
    {
        try
        {
            return ToElement(settings).GetRawText();
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or NotSupportedException)
        {
            return "?" + Guid.NewGuid().ToString("N");
        }
    }

    /// <summary>
    /// As configurações como <see cref="JsonElement"/> (o objeto da seção <c>ai</c>). Aceita tanto um
    /// <see cref="AiSettings.WriteTo"/> que escreve só o objeto quanto um que escreve a propriedade <c>"ai"</c> junto.
    /// </summary>
    public static JsonElement ToElement(AiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // 1) Só o objeto (o esperado).
        try
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                settings.WriteTo(writer);
            }

            using var doc = JsonDocument.Parse(buffer.ToArray());
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                return doc.RootElement.Clone();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            // Escreveu "ai": {...} (propriedade): tenta dentro de um objeto.
        }

        // 2) Propriedade "ai" + objeto.
        using (var buffer = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                settings.WriteTo(writer);
                writer.WriteEndObject();
            }

            using var doc = JsonDocument.Parse(buffer.ToArray());
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Object)
                {
                    return property.Value.Clone();
                }
            }
        }

        throw new InvalidOperationException("AiSettings.WriteTo não escreveu um objeto JSON.");
    }
}
