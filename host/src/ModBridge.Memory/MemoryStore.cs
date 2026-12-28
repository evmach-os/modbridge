using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;

namespace ModBridge.Memory;

/// <summary>
/// As memórias de personagem de um projeto em execução (um por projeto; vive no host e sobrevive ao hot reload).
/// Guarda em cache as memórias abertas (a mesma <see cref="CharacterMemory"/> para o mesmo mundo e nome) e grava sozinho
/// alguns segundos depois de cada mudança (<see cref="MemoryOptions.AutosaveDelay"/>, um temporizador por store que agrupa
/// as mudanças), em <see cref="FlushAsync"/> e ao ser descartado. Formatos: JSON (um arquivo por memória) ou SQLite
/// (<c>memoria.db</c>). Thread-safe.
/// </summary>
public sealed class MemoryStore : IAsyncDisposable
{
    /// <summary>Mundo das memórias globais (valem para todos os mundos).</summary>
    public const string GlobalWorld = "_global";

    private static readonly TimeSpan s_backgroundWait = TimeSpan.FromSeconds(5);

    /// <summary>Por quanto tempo insistir na última gravação.</summary>
    private static readonly TimeSpan s_closingWait = TimeSpan.FromSeconds(5);

    private readonly object _lock = new();
    private readonly Dictionary<string, CharacterMemory> _cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly IMemoryBackend _backend;
    private readonly ITimer? _timer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _backgroundLock = new();
    private readonly HashSet<Task> _background = [];
    private readonly TimeSpan _autosaveDelay;
    private int _saveScheduled;
    private int _disposed;

    /// <summary>Abre o store (nada é lido até a primeira memória ser pedida).</summary>
    /// <exception cref="ArgumentException">Sem <see cref="MemoryOptions.Directory"/>.</exception>
    public MemoryStore(MemoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Directory))
        {
            throw new ArgumentException("MemoryOptions.Directory é obrigatório.", nameof(options));
        }

        Options = options;
        MaxEpisodes = Math.Max(1, options.MaxEpisodes);
        KeepAfterCompaction = Math.Clamp(options.KeepAfterCompaction, 0, MaxEpisodes);
        _backend = options.Storage == MemoryStorage.Sqlite
            ? new SqliteMemoryBackend(options.DatabasePath)
            : new JsonMemoryBackend(options.Directory, Warn);
        _autosaveDelay = options.AutosaveDelay;
        if (_autosaveDelay > TimeSpan.Zero && _autosaveDelay != Timeout.InfiniteTimeSpan)
        {
            _timer = (options.TimeProvider ?? TimeProvider.System)
                .CreateTimer(OnAutosaveTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Opções (o <see cref="MemoryOptions.Summarizer"/> pode ser trocado com o store aberto).</summary>
    public MemoryOptions Options { get; }

    /// <summary>Onde as memórias ficam: a pasta (JSON) ou o arquivo <c>memoria.db</c> (SQLite).</summary>
    public string Location => _backend.Location;

    /// <summary>
    /// Abre (ou cria) a memória de um personagem num mundo: a mesma instância para o mesmo (mundo, nome), sem diferenciar
    /// maiúsculas. Lê do disco na primeira vez; uma memória nova só vai para o disco quando mudar.
    /// </summary>
    /// <param name="name">Nome do personagem (ex.: <c>Lia</c>).</param>
    /// <param name="world">Mundo (ex.: o <c>save_id</c> do jogo) ou <see cref="GlobalWorld"/>.</param>
    /// <exception cref="ArgumentException">Nome ou mundo vazio.</exception>
    /// <exception cref="IOException">Não deu para ler a memória do disco (nada é sobrescrito; tente de novo).</exception>
    /// <exception cref="ObjectDisposedException">O store já foi descartado.</exception>
    public CharacterMemory Get(string name, string world)
    {
        var cleanName = MemoryNames.CleanName(name, nameof(name));
        var cleanWorld = MemoryNames.CleanWorld(world, nameof(world));
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        lock (_lock)
        {
            return GetOrLoadLocked(cleanWorld, cleanName, createIfMissing: true)!;
        }
    }

    /// <summary>
    /// Todas as memórias: as do disco (inclusive as ainda não abertas) e as abertas com conteúdo ou mudanças ainda não
    /// gravadas. Ordenadas por mundo e nome.
    /// </summary>
    public async Task<IReadOnlyList<MemoryInfo>> ListAsync(CancellationToken ct = default)
    {
        IReadOnlyList<MemoryInfo> stored;
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            stored = await Task.Run(() => _backend.List(), ct).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }

        var byKey = new Dictionary<string, MemoryInfo>(StringComparer.Ordinal);
        foreach (var info in stored)
        {
            byKey[MemoryNames.Key(info.World, info.Name)] = info;
        }

        CharacterMemory[] open;
        lock (_lock)
        {
            open = [.. _cache.Values];
        }

        // A aberta é mais nova que a do disco. Aberta e vazia só entra se estiver no disco ou tiver mudança por gravar
        // (ex.: depois de DeleteAsync ela fica vazia e some da lista).
        foreach (var memory in open)
        {
            var key = MemoryNames.Key(memory.World, memory.Name);
            var info = memory.Info();
            var hasContent = info.Facts + info.Episodes + info.Relationships > 0 || info.HasSummary;
            if (byKey.ContainsKey(key) || hasContent || memory.IsDirty)
            {
                byKey[key] = info;
            }
        }

        return byKey.Values
            .OrderBy(i => i.IsGlobal)
            .ThenBy(i => i.World, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Cópia completa de uma memória (aberta ou só no disco); nulo se não existe.</summary>
    /// <exception cref="IOException">Não deu para ler do disco.</exception>
    public async Task<MemorySnapshot?> GetSnapshotAsync(string world, string name, CancellationToken ct = default)
    {
        var cleanName = MemoryNames.CleanName(name, nameof(name));
        var cleanWorld = MemoryNames.CleanWorld(world, nameof(world));
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var memory = await Task.Run(
                () =>
                {
                    lock (_lock)
                    {
                        return GetOrLoadLocked(cleanWorld, cleanName, createIfMissing: false);
                    }
                },
                ct)
            .ConfigureAwait(false);
        return memory is not null && memory.Exists ? memory.Snapshot() : null;
    }

    /// <summary>
    /// Apaga a memória inteira (do disco e da aberta, que fica vazia: quem ainda a segura continua usando, do zero).
    /// Devolve falso se não havia nada.
    /// </summary>
    public async Task<bool> DeleteAsync(string world, string name, CancellationToken ct = default)
    {
        var cleanName = MemoryNames.CleanName(name, nameof(name));
        var cleanWorld = MemoryNames.CleanWorld(world, nameof(world));
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(
                    () =>
                    {
                        lock (_lock)
                        {
                            var existed = false;
                            if (_cache.TryGetValue(MemoryNames.Key(cleanWorld, cleanName), out var memory))
                            {
                                existed = memory.ResetAfterDelete();
                            }

                            return _backend.Delete(cleanWorld, cleanName) || existed;
                        }
                    },
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    /// <summary>Grava agora todas as memórias alteradas (tenta todas; se alguma falhar, lança no fim).</summary>
    /// <exception cref="IOException">Alguma memória não foi gravada (continua marcada como alterada).</exception>
    public Task FlushAsync(CancellationToken ct = default)
    {
        CharacterMemory[] memories;
        lock (_lock)
        {
            memories = [.. _cache.Values];
        }

        return SaveCoreAsync(memories, ct);
    }

    /// <summary>
    /// Para a gravação automática, cancela as compactações em andamento (espera até 5 s) e grava o que falta. Erros
    /// de gravação vão para <see cref="MemoryOptions.Log"/>.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _timer?.Dispose();
        _lifetime.Cancel();
        Task[] pending;
        lock (_backgroundLock)
        {
            pending = [.. _background];
        }

        if (pending.Length > 0)
        {
            try
            {
                await Task.WhenAll(pending).WaitAsync(s_backgroundWait).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                Warn("compactação da memória ainda em andamento ao fechar; segue sem esperar.");
            }
        }

        // Não haverá outra gravação: se outro programa segura o arquivo (antivírus, editor), insiste mais do que durante o jogo.
        var closing = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await FlushAsync(CancellationToken.None).ConfigureAwait(false);
                break;
            }
            catch (IOException) when (closing.Elapsed < s_closingWait)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Warn($"não foi possível gravar as memórias ao fechar: {ex.Message}");
                break;
            }
        }

        // _lifetime não é descartado: uma compactação que passou do tempo ainda pode olhar o token (já cancelado).
    }

    // ------------------------------------------------------------------ interno (CharacterMemory)

    internal int MaxEpisodes { get; }

    internal int KeepAfterCompaction { get; }

    internal DateTimeOffset Now => (Options.TimeProvider ?? TimeProvider.System).GetUtcNow();

    internal TimeZoneInfo LocalTimeZone => (Options.TimeProvider ?? TimeProvider.System).LocalTimeZone;

    /// <summary>Uma memória mudou: agenda a gravação automática (se não houver uma agendada).</summary>
    internal void OnChanged(CharacterMemory memory)
    {
        _ = memory;
        if (_timer is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _saveScheduled, 1) == 0)
        {
            try
            {
                _timer.Change(_autosaveDelay, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // Descartado no meio: o DisposeAsync grava.
            }
        }
    }

    /// <summary>Compactação automática em segundo plano (uma por memória por vez).</summary>
    internal void RequestCompaction(CharacterMemory memory)
    {
        if (Volatile.Read(ref _disposed) != 0 || !memory.TryQueueCompaction())
        {
            return;
        }

        CancellationToken token;
        try
        {
            token = _lifetime.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        Track(Task.Run(() => memory.RunQueuedCompactionAsync(token), CancellationToken.None));
    }

    /// <summary>Grava uma memória agora.</summary>
    internal Task SaveAsync(CharacterMemory memory, CancellationToken ct) => SaveCoreAsync([memory], ct);

    /// <summary>Repassa um aviso a <see cref="MemoryOptions.Log"/> (nunca lança).</summary>
    internal void Warn(string message)
    {
        try
        {
            Options.Log?.Invoke(message);
        }
        catch (Exception)
        {
            // O log não pode derrubar a memória.
        }
    }

    // ------------------------------------------------------------------ privado

    private CharacterMemory? GetOrLoadLocked(string world, string name, bool createIfMissing)
    {
        var key = MemoryNames.Key(world, name);
        if (_cache.TryGetValue(key, out var existing))
        {
            return existing;
        }

        MemoryData? data;
        try
        {
            data = _backend.Load(world, name);
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            throw new IOException($"não foi possível ler a memória de '{name}' ({world}) em {_backend.Location}: {ex.Message}", ex);
        }

        if (data is null && !createIfMissing)
        {
            return null;
        }

        // O disco guarda a grafia original (ex.: "Lia"); um pedido por "lia" usa a mesma memória.
        var storedName = data is not null && string.Equals(data.Name, name, StringComparison.OrdinalIgnoreCase) ? data.Name : name;
        var storedWorld = data is not null && string.Equals(data.World, world, StringComparison.OrdinalIgnoreCase) ? data.World : world;
        var memory = new CharacterMemory(this, storedWorld, storedName, data);
        _cache[key] = memory;

        // Arquivo que já veio acima do limite (ex.: limite menor no manifesto): compacta em segundo plano.
        if (data is not null && data.Episodes.Count > MaxEpisodes)
        {
            RequestCompaction(memory);
        }

        return memory;
    }

    private async Task SaveCoreAsync(IReadOnlyList<CharacterMemory> memories, CancellationToken ct)
    {
        List<Exception>? errors = null;
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(
                    () =>
                    {
                        foreach (var memory in memories)
                        {
                            if (!memory.TryCapture(out var data, out var version))
                            {
                                continue;
                            }

                            try
                            {
                                _backend.Save(data);
                                memory.MarkSaved(version);
                            }
                            catch (Exception ex) when (IsStorageError(ex))
                            {
                                (errors ??= []).Add(ex);
                                Warn($"não foi possível gravar a memória de '{memory.Name}' ({memory.World}): {ex.Message}");
                            }
                        }
                    },
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }

        if (errors is { Count: > 0 })
        {
            throw new IOException(
                errors.Count == 1
                    ? $"não foi possível gravar a memória: {errors[0].Message}"
                    : $"não foi possível gravar {errors.Count} memórias (primeira: {errors[0].Message})",
                errors[0]);
        }
    }

    private void OnAutosaveTimer(object? state)
    {
        Volatile.Write(ref _saveScheduled, 0);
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
            await FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Já avisado por memória em SaveCoreAsync; continua alterada e vai de novo na próxima mudança ou no Flush.
            _ = ex;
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

    private static bool IsStorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or DbException or JsonException or InvalidOperationException
            or NotSupportedException or InvalidDataException;
}
