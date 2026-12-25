using ModBridge.Memory;

namespace ModBridge.Scripting;

/// <summary>
/// O aprendizado dos reflexos de um host (APRENDIZADO-3-NIVEIS §4.8): um <see cref="ReflexLearning"/> por nome, o mesmo
/// durante os hot reloads, gravado em <c>&lt;estado&gt;/aprendizado/&lt;nome&gt;/</c> (JSON ou SQLite, como a memória do
/// projeto) com a gravação automática da memória (mesmo atraso; mudanças só de contadores esperam pelo menos 30 s), na
/// recarga, ao parar e no descarte. A cada gravação, a ponte com a IA (§4.9) põe até 5 frases do que foi aprendido na
/// memória global do personagem (tipo <c>aprendizado</c>, trocadas a cada vez). Fica no contexto padrão.
/// </summary>
internal sealed class LearningMemory : IAsyncDisposable
{
    /// <summary>Tipo dos episódios da ponte com a IA.</summary>
    public const string MemoryKind = "aprendizado";

    private static readonly TimeSpan s_minorDelay = TimeSpan.FromSeconds(30);

    private readonly object _lock = new();
    private readonly Dictionary<string, ReflexLearning> _reflexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _phrases = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly MemoryStorage _storage;
    private readonly IScriptLog _log;
    private readonly TimeSpan _delay;
    private readonly ITimer? _timer;
    private readonly Func<MemoryStore?>? _characterMemory;
    private readonly object _backgroundLock = new();
    private readonly HashSet<Task> _background = [];
    private long _scheduledDue = long.MaxValue;
    private int _disposed;

    /// <param name="root">Pasta do aprendizado (<c>&lt;estado&gt;/aprendizado</c>); nulo = não grava.</param>
    /// <param name="storage">Formato (o da memória do projeto).</param>
    /// <param name="autosaveDelay">Atraso da gravação automática (zero = só na recarga/parada).</param>
    /// <param name="manifestPath">Manifesto do projeto (ajustes do Studio na seção <c>"learning"</c>).</param>
    /// <param name="log">Log da categoria do aprendizado.</param>
    /// <param name="characterMemory">Memórias de personagem do host (ponte com a IA); nulo = sem ponte.</param>
    public LearningMemory(string? root, MemoryStorage storage, TimeSpan autosaveDelay, string? manifestPath, IScriptLog log, Func<MemoryStore?>? characterMemory)
    {
        Root = root is null ? null : Path.GetFullPath(root);
        _storage = storage;
        _delay = autosaveDelay;
        ManifestPath = manifestPath;
        _log = log;
        _characterMemory = characterMemory;
        if (Root is not null && autosaveDelay > TimeSpan.Zero && autosaveDelay != Timeout.InfiniteTimeSpan)
        {
            _timer = TimeProvider.System.CreateTimer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Pasta do aprendizado (nula = não grava).</summary>
    public string? Root { get; }

    /// <summary>Manifesto do projeto (ajustes).</summary>
    public string? ManifestPath { get; }

    /// <summary>Formato em disco.</summary>
    public MemoryStorage Storage => _storage;

    /// <summary>O aprendizado de um reflexo (lido do disco na primeira vez; depois, o mesmo objeto).</summary>
    public ReflexLearning Acquire(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        lock (_lock)
        {
            if (_reflexes.TryGetValue(name, out var existing))
            {
                return existing;
            }
        }

        var store = Root is null ? null : LearningStores.Open(Root, name, _storage);
        var learning = new ReflexLearning(name, store, ManifestPath, _log);
        learning.Load();
        lock (_lock)
        {
            if (_reflexes.TryGetValue(name, out var existing))
            {
                return existing;
            }

            _reflexes[name] = learning;
        }

        learning.Changed = OnChanged;
        return learning;
    }

    /// <summary>O aprendizado de um reflexo, se já foi aberto neste host.</summary>
    public ReflexLearning? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            return _reflexes.TryGetValue(name.Trim(), out var learning) ? learning : null;
        }
    }

    /// <summary>Reflexos conhecidos: os abertos, os com aprendizado gravado e os com ajustes no manifesto.</summary>
    public IReadOnlyList<string> KnownNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            names.UnionWith(_reflexes.Keys);
        }

        if (Root is not null)
        {
            names.UnionWith(LearningStores.ListNames(Root));
        }

        try
        {
            names.UnionWith(LearningSettings.Read(ManifestPath).Keys);
        }
        catch (Exception)
        {
            // Manifesto ilegível: segue sem os ajustes.
        }

        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Grava o que mudou e atualiza a ponte com a IA. Erros só vão para o log.</summary>
    public async Task FlushAsync()
    {
        ReflexLearning[] all;
        lock (_lock)
        {
            all = [.. _reflexes.Values];
        }

        if (all.Length == 0)
        {
            return;
        }

        await _io.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
                {
                    foreach (var learning in all)
                    {
                        try
                        {
                            learning.Save();
                        }
                        catch (Exception ex)
                        {
                            _log.Warn($"reflexo '{learning.Name}': não foi possível gravar o aprendizado ({ex.Message}).");
                        }

                        UpdateCharacterMemory(learning);
                    }
                })
                .ConfigureAwait(false);
        }
        finally
        {
            _io.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _timer?.Dispose();
        Task[] pending;
        lock (_backgroundLock)
        {
            pending = [.. _background];
        }

        if (pending.Length > 0)
        {
            try
            {
                await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
            }
        }

        await FlushAsync().ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ privado

    /// <summary>Ponte com a IA (§4.9): troca as frases de aprendizado na memória global do personagem, se mudaram.</summary>
    private void UpdateCharacterMemory(ReflexLearning learning)
    {
        if (_characterMemory?.Invoke() is not { } store)
        {
            return;
        }

        try
        {
            var phrases = learning.LearnedPhrases();
            var signature = string.Join("\n", phrases);
            lock (_lock)
            {
                if (_phrases.TryGetValue(learning.Name, out var previous) && previous == signature)
                {
                    return;
                }

                _phrases[learning.Name] = signature;
            }

            var memory = store.Get(learning.Character, MemoryStore.GlobalWorld);
            var source = "reflexo:" + learning.Name;
            foreach (var episode in memory.Snapshot().Episodes ?? [])
            {
                if (string.Equals(episode.Kind, MemoryKind, StringComparison.Ordinal) && string.Equals(episode.Source, source, StringComparison.Ordinal))
                {
                    memory.Forget(episode.Id);
                }
            }

            foreach (var phrase in phrases)
            {
                memory.Remember(phrase, kind: MemoryKind, importance: 0.6, source: source);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Debug($"reflexo '{learning.Name}': não foi possível atualizar a memória do personagem ({ex.Message}).");
        }
    }

    private void OnChanged(ReflexLearning learning, bool important)
    {
        _ = learning;
        var timer = _timer;
        if (timer is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var delay = important ? _delay : (_delay > s_minorDelay ? _delay : s_minorDelay);
        var due = Environment.TickCount64 + (long)delay.TotalMilliseconds;
        lock (_lock)
        {
            if (_scheduledDue <= due)
            {
                return;
            }

            _scheduledDue = due;
        }

        try
        {
            timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnTimer(object? state)
    {
        lock (_lock)
        {
            _scheduledDue = long.MaxValue;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Track(AutosaveAsync());
    }

    private async Task AutosaveAsync()
    {
        try
        {
            await FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Debug($"aprendizado: gravação automática falhou ({ex.Message}).");
        }
    }

    private void Track(Task task)
    {
        lock (_backgroundLock)
        {
            _background.Add(task);
        }

        _ = task.ContinueWith(
            t =>
            {
                lock (_backgroundLock)
                {
                    _background.Remove(t);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
