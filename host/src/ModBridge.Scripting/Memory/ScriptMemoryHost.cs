using System.Text;
using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// A memória de personagem de um host de scripts (<see cref="ProjectHost"/>, <see cref="ScriptHost"/> ou um contexto
/// avulso): o <see cref="MemoryStore"/> (criado ao iniciar, gravado a cada recarga e ao parar, descartado no fim) e o
/// mundo atual (<c>WorldState.save_id</c> da sessão; sem ele, <c>&lt;jogo&gt;-padrao</c>). Fica no contexto padrão: não
/// guarda nada do script.
/// </summary>
internal sealed class ScriptMemoryHost : IAsyncDisposable
{
    /// <summary>Tempo máximo para o jogo responder qual é o mundo.</summary>
    private static readonly TimeSpan s_worldQueryTimeout = TimeSpan.FromSeconds(3);

    private readonly string _directory;
    private readonly IScriptLog _log;
    private readonly Func<AiEnvironment> _ai;
    private readonly object _lock = new();
    private MemoryStore? _store;
    private LearningMemory? _reflexes;
    private ProjectMemorySettings? _settings;
    private GameSession? _worldSession;
    private string? _world;
    private int _fallbackWarned;
    private int _disposed;

    /// <param name="directory">Pasta das memórias (<c>&lt;estado&gt;/memoria</c>).</param>
    /// <param name="log">Log da categoria da memória.</param>
    /// <param name="ai">Ambiente de IA atual do host (para o resumo dos episódios antigos).</param>
    public ScriptMemoryHost(string directory, IScriptLog log, Func<AiEnvironment> ai)
    {
        _directory = Path.GetFullPath(directory);
        _log = log;
        _ai = ai;
    }

    /// <summary>Pasta das memórias.</summary>
    public string MemoryDirectory => _directory;

    /// <summary>O store (nulo antes de <see cref="Configure"/> e depois do descarte).</summary>
    public MemoryStore? Store => Volatile.Read(ref _store);

    /// <summary>
    /// Aprendizado dos reflexos (<c>&lt;estado&gt;/aprendizado</c>; mesmo formato e gravação automática da memória). Nulo
    /// antes de <see cref="Configure"/> e depois do descarte.
    /// </summary>
    public LearningMemory? Learning => Volatile.Read(ref _reflexes);

    /// <summary>Manifesto do projeto (ajustes do aprendizado na seção <c>"learning"</c>); nulo = sem ajustes.</summary>
    public string? ManifestPath { get; init; }

    /// <summary>Mundo das memórias "por mundo" agora (o último resolvido; antes disso, <c>&lt;jogo&gt;-padrao</c>).</summary>
    public string CurrentWorld(GameSession session) => Volatile.Read(ref _world) ?? FallbackWorld(session);

    /// <summary>
    /// Cria o store (primeira vez) ou o recria se a seção <c>"memory"</c> mudou (grava e fecha o anterior antes). Chame
    /// com nenhum script rodando (no início ou na troca de versão).
    /// </summary>
    public async Task ConfigureAsync(ProjectMemorySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        MemoryStore? previous;
        LearningMemory? previousReflexes;
        lock (_lock)
        {
            if (_store is not null && Equals(_settings, settings))
            {
                return;
            }

            previous = _store;
            _store = null;
            previousReflexes = _reflexes;
            _reflexes = null;
        }

        if (previous is not null)
        {
            _log.Info("a seção \"memory\" do manifesto mudou; reabrindo a memória.");
            await DisposeStoreAsync(previous).ConfigureAwait(false);
        }

        if (previousReflexes is not null)
        {
            await DisposeReflexesAsync(previousReflexes).ConfigureAwait(false);
        }

        Configure(settings);
    }

    /// <summary>Cria o store se ainda não existe (versão síncrona, para o contexto avulso).</summary>
    public MemoryStore Configure(ProjectMemorySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        lock (_lock)
        {
            if (_store is { } existing)
            {
                return existing;
            }

            var store = new MemoryStore(settings.ToOptions(_directory, SummarizeAsync, message => _log.Warn(message)));
            _settings = settings;
            Volatile.Write(ref _store, store);

            // Aprendizado dos reflexos: <estado>/aprendizado, no mesmo formato e com o mesmo atraso de gravação da memória.
            var stateDirectory = Path.GetDirectoryName(_directory) ?? _directory;
            Volatile.Write(ref _reflexes, new LearningMemory(
                LearningStores.Root(stateDirectory),
                settings.Storage,
                settings.ToOptions(_directory).AutosaveDelay,
                ManifestPath,
                _log.ForCategory("aprendizado"),
                () => Store));
            _log.Debug($"memória em {store.Location} ({(settings.Storage == MemoryStorage.Sqlite ? "SQLite" : "JSON")}).");
            return store;
        }
    }

    /// <summary>
    /// Descobre o mundo da sessão (<c>world.query</c> → <c>WorldState.SaveId</c>) se ela mudou desde a última vez (ou
    /// sempre, com <paramref name="force"/>). Sem a capacidade, sem resposta ou sem <c>save_id</c>: <c>&lt;jogo&gt;-padrao</c>,
    /// com um aviso (uma vez por host). Só lança cancelamento de <paramref name="ct"/>.
    /// </summary>
    public async Task EnsureWorldAsync(GameSession session, bool force, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_lock)
        {
            if (!force && ReferenceEquals(_worldSession, session) && _world is not null)
            {
                return;
            }
        }

        var world = await ResolveWorldAsync(session, ct).ConfigureAwait(false);
        string? previous;
        lock (_lock)
        {
            previous = _world;
            _worldSession = session;
            Volatile.Write(ref _world, world);
        }

        if (!string.Equals(previous, world, StringComparison.Ordinal))
        {
            _log.Debug($"memória: mundo atual \"{world}\".");
        }
    }

    /// <summary>A memória de um personagem no mundo atual (ou global).</summary>
    /// <exception cref="InvalidOperationException">O host ainda não foi iniciado (ou já foi descartado).</exception>
    public CharacterMemory Get(string name, bool global, GameSession session)
    {
        var store = Store ?? throw new InvalidOperationException(
            "A memória de personagem não está disponível agora (o host ainda não começou ou já parou).");
        return store.Get(name, global ? MemoryStore.GlobalWorld : CurrentWorld(session));
    }

    /// <summary>Grava as memórias (e o aprendizado dos reflexos) alteradas; erros só vão para o log.</summary>
    public async Task FlushAsync(string when)
    {
        if (Learning is { } reflexes)
        {
            try
            {
                await reflexes.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Warn($"não foi possível gravar o aprendizado dos reflexos ({when}): {ex.Message}");
            }
        }

        var store = Store;
        if (store is null)
        {
            return;
        }

        try
        {
            await store.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"não foi possível gravar a memória ({when}): {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        MemoryStore? store;
        LearningMemory? reflexes;
        lock (_lock)
        {
            store = _store;
            _store = null;
            reflexes = _reflexes;
            _reflexes = null;
        }

        if (reflexes is not null)
        {
            await DisposeReflexesAsync(reflexes).ConfigureAwait(false);
        }

        if (store is not null)
        {
            await DisposeStoreAsync(store).ConfigureAwait(false);
        }
    }

    /// <summary>Mundo padrão de uma sessão sem <c>save_id</c>: <c>&lt;jogo&gt;-padrao</c> (ex.: <c>vrchat-padrao</c>).</summary>
    internal static string FallbackWorld(GameSession session)
    {
        var game = session.Game ?? string.Empty;
        var sb = new StringBuilder(game.Length);
        foreach (var ch in game.Trim().ToLowerInvariant())
        {
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '-');
        }

        var slug = sb.ToString().Trim('-');
        return (slug.Length == 0 ? "jogo" : slug) + "-padrao";
    }

    private async Task<string> ResolveWorldAsync(GameSession session, CancellationToken ct)
    {
        string? problem;
        if (session.Capabilities.Has(CapabilityNames.WorldQuery))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(s_worldQueryTimeout);
            try
            {
                var state = await session.World.GetAsync(null, timeout.Token).ConfigureAwait(false);
                var saveId = state.SaveId?.Trim();
                if (!string.IsNullOrEmpty(saveId))
                {
                    return saveId;
                }

                problem = "o jogo não informou o save_id do mundo";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                problem = "o jogo não respondeu qual é o mundo a tempo";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problem = $"não deu para perguntar o mundo ao jogo ({ex.Message})";
            }
        }
        else
        {
            problem = "a sessão não tem world.query";
        }

        var fallback = FallbackWorld(session);
        if (Interlocked.Exchange(ref _fallbackWarned, 1) == 0)
        {
            _log.Warn($"memória por mundo: {problem}; usando \"{fallback}\" (ctx.Memory(nome, global: true) vale para todos os mundos).");
        }

        return fallback;
    }

    /// <summary>Resumo dos episódios antigos pelo motor-llm (ambiente de IA atual do host); nulo sem motor.</summary>
    private Task<string?> SummarizeAsync(
        string characterName,
        string? previousSummary,
        IReadOnlyList<MemoryEpisode> episodes,
        CancellationToken ct)
    {
        AiEnvironment environment;
        try
        {
            environment = _ai();
        }
        catch (Exception ex)
        {
            _log.Debug($"memória: sem ambiente de IA para resumir ({ex.Message}).");
            return Task.FromResult<string?>(null);
        }

        return global::ModBridge.Ai.AiMemory.CreateSummarizer(environment)(characterName, previousSummary, episodes, ct);
    }

    private async Task DisposeReflexesAsync(LearningMemory reflexes)
    {
        try
        {
            await reflexes.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"não foi possível gravar o aprendizado dos reflexos ao fechar: {ex.Message}");
        }
    }

    private async Task DisposeStoreAsync(MemoryStore store)
    {
        try
        {
            await store.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"não foi possível fechar a memória: {ex.Message}");
        }
    }
}
