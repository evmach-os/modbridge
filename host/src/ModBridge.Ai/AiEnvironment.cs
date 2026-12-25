using System.Collections.Concurrent;
using ModBridge.Llm;
using ModBridge.Sdk;

namespace ModBridge.Ai;

/// <summary>
/// O ambiente de IA de um host de scripts (um por sessão de jogo; criado pelo ModBridge.Scripting): configurações,
/// memória de eventos, log, cache da lista de modelos, limites por perfil e avisos com freio. Mora no contexto padrão
/// e não guarda nada do script — os pedidos (<see cref="AiRequest"/>) são de uso único.
/// </summary>
public sealed class AiEnvironment
{
    private static readonly TimeSpan ModelCacheFor = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTime>> _calls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _warnedAt = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _conversationSessions = new(StringComparer.Ordinal);
    private AiSettings _settings;
    private ModelCache? _models;

    /// <summary>Cria o ambiente.</summary>
    /// <param name="client">Cliente do bridge (prints da tela).</param>
    /// <param name="session">Sessão de jogo (contexto, ferramentas, nome das conversas).</param>
    /// <param name="settings">Seção <c>ai</c> do projeto (nulo = <see cref="AiSettings.Default"/>).</param>
    /// <param name="log">Log (nulo = descarta).</param>
    /// <param name="memory">Memória de eventos (nula = uma nova).</param>
    public AiEnvironment(ModBridgeClient client, GameSession session, AiSettings? settings = null, IAiLog? log = null, EventMemory? memory = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(session);
        Client = client;
        Session = session;
        _settings = settings ?? AiSettings.Default;
        Log = log ?? NullAiLog.Instance;
        Memory = memory ?? new EventMemory();
    }

    /// <summary>Cliente do bridge.</summary>
    public ModBridgeClient Client { get; }

    /// <summary>Sessão de jogo.</summary>
    public GameSession Session { get; }

    /// <summary>Configurações de IA (trocadas quando o manifesto muda na recarga a quente).</summary>
    public AiSettings Settings
    {
        get => Volatile.Read(ref _settings);
        set
        {
            var previous = Volatile.Read(ref _settings);
            Volatile.Write(ref _settings, value ?? AiSettings.Default);
            if (!string.Equals(previous.Address, Volatile.Read(ref _settings).Address, StringComparison.OrdinalIgnoreCase))
            {
                InvalidateModels();
            }
        }
    }

    /// <summary>Memória de eventos e notas (contexto "Últimos 30 s" e "Notas").</summary>
    public EventMemory Memory { get; }

    /// <summary>Log da camada de IA.</summary>
    public IAiLog Log { get; }

    /// <summary>O cliente do motor-llm do endereço configurado (<see cref="AiMotors.Get"/>).</summary>
    /// <exception cref="AiException">Endereço inválido.</exception>
    public MotorLlmClient Motor => AiMotors.Get(Settings.Address);

    /// <summary>
    /// Um cliente de IA para o perfil (nulo = o padrão do projeto). <paramref name="source"/> = quem chama (nome do script
    /// ou <c>cérebro:&lt;nome&gt;</c>), para o rastro e o freio dos avisos. Leve: crie um por uso.
    /// </summary>
    public AiClient For(string? profile = null, string? source = null) => new(this, profile, source);

    /// <summary>Os modelos que o motor conhece (guardados por 10 s; <paramref name="refresh"/> força a consulta).</summary>
    /// <exception cref="AiUnavailableException">O motor-llm está fechado.</exception>
    /// <exception cref="AiException">Outro erro do motor ou endereço inválido.</exception>
    public async Task<IReadOnlyList<LlmModel>> GetModelsAsync(bool refresh = false, CancellationToken ct = default)
    {
        var motor = Motor;
        return await GetModelsAsync(motor, refresh, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// O motor-llm gera sempre na placa configurada nele para o modelo (tela Modelos do motor); o pedido não escolhe
    /// a placa. Se o perfil pede outra (<see cref="AiProfile.Device"/>), avisa onde mudar.
    /// </summary>
    private void WarnIfDeviceDiffers(AiProfile profile, LlmModel model)
    {
        if (model.IsOnline)
        {
            return; // modelo online: roda no provedor, não numa placa daqui
        }

        if (profile.Device is { } wanted && !string.IsNullOrWhiteSpace(model.Device)
            && !string.Equals(wanted, model.Device, StringComparison.OrdinalIgnoreCase))
        {
            Log.Warning($"IA: o perfil \"{profile.Name}\" pede {model.Name} em {wanted}, mas o motor-llm gera com ele em "
                + $"{model.Device}. A placa de cada modelo é configurada no motor (tela Modelos → dispositivo).");
        }
    }

    /// <summary>
    /// Carrega em segundo plano os modelos dos perfis com <see cref="AiProfile.Preload"/> (um de cada vez). Nunca lança:
    /// motor fechado, modelo desconhecido ou erro de carga viram log.
    /// </summary>
    public async Task PreloadAsync(CancellationToken ct = default)
    {
        try
        {
            // Resolvidos: um perfil sem "model" pré-carrega o modelo padrão do ModBridge (AiMotors.DefaultModel), se houver.
            var settings = Settings;
            var wanted = settings.Profiles.Keys
                .Select(settings.Resolve)
                .Where(p => p.Preload && !string.IsNullOrWhiteSpace(p.Model))
                .GroupBy(p => p.Model.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (wanted.Count == 0)
            {
                return;
            }

            var motor = Motor;
            if (!await motor.CheckAsync(ct).ConfigureAwait(false))
            {
                Log.Info("IA: o motor-llm está fechado; a pré-carga dos modelos foi ignorada.");
                return;
            }

            var models = await GetModelsAsync(motor, refresh: true, ct).ConfigureAwait(false);
            foreach (var profile in wanted)
            {
                var model = FindModel(models, profile.Model);
                if (model is null)
                {
                    Log.Warning(AiMotors.IsOnlineModel(profile.Model)
                        ? $"IA: o perfil \"{profile.Name}\" usa o modelo online \"{profile.Model}\", que o motor-llm não lista (o uso de "
                          + "modelos online não foi aceito, ou o modelo não foi adicionado no motor); sem o aceite, a reserva do perfil responde."
                        : $"IA: o perfil \"{profile.Name}\" usa o modelo \"{profile.Model}\", que o motor-llm não conhece.");
                    continue;
                }

                WarnIfDeviceDiffers(profile, model);
                if (model.IsReady || model.IsLoading)
                {
                    Log.Debug($"IA: {model.Name} já está {(model.IsReady ? "pronto" : "carregando")} ({model.Device}).");
                    continue;
                }

                Log.Info($"IA: carregando {model.Name} (perfil \"{profile.Name}\")…");
                try
                {
                    // Na placa configurada no motor: é nela que ele gera (o pedido não escolhe a placa). Carregar em outra
                    // criaria uma segunda cópia do modelo que nenhum pedido usaria.
                    var loaded = await motor.LoadModelAsync(model.Name, device: null, ct: ct).ConfigureAwait(false);
                    Log.Info($"IA: {loaded.Name} pronto ({loaded.Device}).");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    Log.Warning($"IA: não foi possível carregar {model.Name}: {e.Message}");
                }
            }

            InvalidateModels();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // parada do projeto durante a pré-carga
        }
        catch (Exception e)
        {
            Log.Warning($"IA: a pré-carga dos modelos falhou: {e.Message}");
        }
    }

    // ─── uso interno (pedidos) ──────────────────────────────────────────────────────────────────

    /// <summary>A lista de modelos para conferir o perfil antes de enviar; nula se não deu para saber (a chamada decide).</summary>
    /// <exception cref="AiUnavailableException">O motor-llm está fechado (a reserva não ajuda).</exception>
    internal async Task<IReadOnlyList<LlmModel>?> GetModelsForCheckAsync(MotorLlmClient motor, CancellationToken ct)
    {
        try
        {
            var models = await GetModelsAsync(motor, refresh: false, ct).ConfigureAwait(false);
            // Algum modelo "carregando" no cache: confere de novo (ele pode ter ficado pronto há pouco), para não recusar à toa.
            return models.Any(m => m.IsLoading) ? await GetModelsAsync(motor, refresh: true, ct).ConfigureAwait(false) : models;
        }
        catch (AiUnavailableException)
        {
            throw;
        }
        catch (AiException e)
        {
            Log.Debug($"IA: não deu para conferir os modelos antes de enviar ({e.Message}).");
            return null;
        }
    }

    /// <summary>O nome do modelo padrão do motor, se a lista já foi consultada.</summary>
    internal string? CachedDefaultModel => _models?.Models.FirstOrDefault(m => m.IsDefault)?.Name;

    /// <summary>Esquece a lista de modelos (um modelo mudou de situação).</summary>
    internal void InvalidateModels() => _models = null;

    /// <summary>Registra uma chamada do perfil; falso se passou do limite por minuto.</summary>
    internal bool TryAcquireCall(AiProfile profile)
    {
        if (profile.MaxCallsPerMinute <= 0)
        {
            return true;
        }

        var now = DateTime.UtcNow;
        lock (_gate)
        {
            if (!_calls.TryGetValue(profile.Name, out var window))
            {
                window = new Queue<DateTime>();
                _calls[profile.Name] = window;
            }

            while (window.Count > 0 && now - window.Peek() >= RateWindow)
            {
                window.Dequeue();
            }

            if (window.Count >= profile.MaxCallsPerMinute)
            {
                return false;
            }

            window.Enqueue(now);
            return true;
        }
    }

    /// <summary>Aviso no máximo uma vez por minuto por fonte e assunto; os repetidos vão para o debug.</summary>
    internal void WarnThrottled(string source, string topic, string message)
    {
        var key = topic + "|" + source;
        var now = DateTime.UtcNow;
        bool warn;
        lock (_gate)
        {
            warn = !_warnedAt.TryGetValue(key, out var at) || now - at >= WarnEvery;
            if (warn)
            {
                _warnedAt[key] = now;
            }
        }

        if (warn)
        {
            Log.Warning(message);
        }
        else
        {
            Log.Debug(message);
        }
    }

    /// <summary>
    /// Nome da sessão do motor de uma conversa: <c>mb:&lt;sessão&gt;:&lt;nome&gt;</c>; um perfil da reserva usa
    /// <c>mb:&lt;sessão&gt;:&lt;nome&gt;#&lt;perfil&gt;</c> (outro modelo, outro histórico).
    /// </summary>
    /// <summary>Diário local da conversa (trocas recentes + resumo da compactação).</summary>
    internal AiConversationJournal Journal(string conversation) =>
        _journals.GetOrAdd(conversation, static _ => new AiConversationJournal());

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, AiConversationJournal> _journals =
        new(StringComparer.Ordinal);

    internal string ConversationSessionName(string conversation, string? fallbackProfile = null)
    {
        var name = $"mb:{Session.Id}:{conversation}";
        if (!string.IsNullOrEmpty(fallbackProfile))
        {
            name += "#" + fallbackProfile;
        }

        _conversationSessions.TryAdd(name, 0);
        return name;
    }

    /// <summary>
    /// A sessão do motor de uma conversa já usada neste ambiente (a do perfil principal: <c>mb:&lt;sessão&gt;:&lt;conversa&gt;</c>);
    /// nulo se a conversa ainda não falou com o motor (ou foi encerrada). Um cérebro com <c>Conversation()</c> conversa
    /// com o próprio nome: é assim que o nível 2 dos reflexos (Escolher, <c>sessionOfBrain</c>) aproveita o contexto do
    /// cérebro principal.
    /// </summary>
    /// <param name="conversation">O nome da conversa (o do cérebro, por padrão).</param>
    public string? FindConversationSession(string? conversation)
    {
        if (string.IsNullOrWhiteSpace(conversation))
        {
            return null;
        }

        var name = $"mb:{Session.Id}:{conversation.Trim()}";
        return _conversationSessions.ContainsKey(name) ? name : null;
    }

    /// <summary>As sessões do motor já usadas pela conversa (a principal sempre entra) e as esquece.</summary>
    internal IReadOnlyList<string> TakeConversationSessions(string conversation)
    {
        var main = $"mb:{Session.Id}:{conversation}";
        var list = new List<string> { main };
        foreach (var name in _conversationSessions.Keys)
        {
            if (name.StartsWith(main + "#", StringComparison.Ordinal))
            {
                list.Add(name);
            }
        }

        foreach (var name in list)
        {
            _conversationSessions.TryRemove(name, out _);
        }

        return list;
    }

    internal static LlmModel? FindModel(IReadOnlyList<LlmModel>? models, string name) =>
        models?.FirstOrDefault(m => string.Equals(m.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    private async Task<IReadOnlyList<LlmModel>> GetModelsAsync(MotorLlmClient motor, bool refresh, CancellationToken ct)
    {
        var cache = _models;
        if (!refresh && cache is not null && ReferenceEquals(cache.Motor, motor) && DateTime.UtcNow - cache.At < ModelCacheFor)
        {
            return cache.Models;
        }

        try
        {
            var models = await motor.ListModelsAsync(ct).ConfigureAwait(false);
            _models = new ModelCache(motor, DateTime.UtcNow, models);
            return models;
        }
        catch (LlmUnavailableException e)
        {
            _models = null;
            throw new AiUnavailableException(e.Message, null, e);
        }
        catch (LlmException e)
        {
            throw new AiException($"O motor-llm não listou os modelos: {e.Message}", "error", null, e);
        }
    }

    private sealed record ModelCache(MotorLlmClient Motor, DateTime At, IReadOnlyList<LlmModel> Models);
}
