using System.Diagnostics;

namespace ModBridge.Scripting;

/// <summary>
/// Os reflexos de uma versão do projeto (<c>ctx.Reflexes</c>, <see cref="IReflexes"/>). Uma instância por versão,
/// compartilhada por todos os componentes dela; o aprendizado fica no host (<see cref="LearningMemory"/>). No modo
/// antigo (um arquivo = um script) fica vazio.
/// </summary>
public sealed class ReflexController : IReflexes
{
    /// <summary>Quanto um cérebro espera, no máximo, os reflexos soltarem a vez antes de seguir assim mesmo.</summary>
    public static readonly TimeSpan BrainWaitLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    private readonly object _lock = new();
    private readonly Dictionary<string, ReflexRunner> _reflexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly IScriptLog? _log;
    private readonly bool _projectMode;
    private readonly LearningMemory? _memory;
    private bool _closed;

    internal ReflexController(IScriptLog? log, bool projectMode, LearningMemory? memory)
    {
        _log = log;
        _projectMode = projectMode;
        _memory = memory;
    }

    /// <summary>Controlador sem reflexos (modo antigo e contextos avulsos).</summary>
    internal static ReflexController Empty { get; } = new(null, projectMode: false, memory: null);

    /// <summary>Quantidade de reflexos.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _reflexes.Count;
            }
        }
    }

    /// <summary>Nomes dos reflexos desta versão.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            lock (_lock)
            {
                return _reflexes.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    /// <inheritdoc />
    public void Reward(string reflex, double value, string reason, string? entityId = null) =>
        Find(reflex)?.Reward(value, reason ?? string.Empty, string.IsNullOrWhiteSpace(entityId) ? null : entityId.Trim());

    /// <inheritdoc />
    public bool IsActive(string? reflex = null)
    {
        if (reflex is null)
        {
            return Runners().Any(r => r.IsActive);
        }

        return TryGet(reflex)?.IsActive ?? false;
    }

    /// <inheritdoc />
    public void Start(string reflex) => Find(reflex)?.Start();

    /// <inheritdoc />
    public void Stop(string reflex) => Find(reflex)?.Stop();

    /// <inheritdoc />
    public void Training(string reflex, bool on)
    {
        var runner = Find(reflex);
        if (runner is null)
        {
            return;
        }

        try
        {
            runner.Learning.SetTraining(on);
        }
        catch (IOException ex)
        {
            _log?.Warn($"reflexo '{reflex}': não deu para gravar o modo treino no manifesto ({ex.Message}).");
        }
    }

    /// <inheritdoc />
    public void Reset(string reflex, bool includeMotor = false)
    {
        var runner = Find(reflex);
        if (runner is null)
        {
            return;
        }

        _ = ResetAsync(runner.Learning, includeMotor);
    }

    /// <inheritdoc />
    public Task<string> SnapshotAsync(string reflex, string label, CancellationToken ct = default)
    {
        var runner = Find(reflex) ?? throw new InvalidOperationException("Esta versão do projeto está parando.");
        return runner.Learning.CreateSnapshotAsync(label, ct);
    }

    /// <summary>
    /// Espera nenhum reflexo estar agindo (ex.: no <c>ActAsync</c> de um cérebro, entre um passo e outro). Verdadeiro =
    /// livre; falso = passou de <paramref name="max"/> (padrão <see cref="BrainWaitLimit"/>).
    /// </summary>
    public async Task<bool> WaitIdleAsync(TimeSpan? max = null, CancellationToken ct = default)
    {
        var limit = max ?? BrainWaitLimit;
        var start = Stopwatch.GetTimestamp();
        while (IsActive())
        {
            if (Stopwatch.GetElapsedTime(start) >= limit)
            {
                return false;
            }

            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }

        return true;
    }

    // ------------------------------------------------------------------ interno (ProjectHost, ProjectComponent, BrainRunner)

    /// <summary>Contém um reflexo com esse nome?</summary>
    internal bool Contains(string name)
    {
        lock (_lock)
        {
            return _reflexes.ContainsKey(name.Trim());
        }
    }

    /// <summary>O runner de um reflexo (nulo se não existe).</summary>
    internal ReflexRunner? TryGet(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            return _reflexes.TryGetValue(name.Trim(), out var runner) ? runner : null;
        }
    }

    /// <summary>O aprendizado de um reflexo: o mesmo do host durante as recargas.</summary>
    internal ReflexLearning AcquireSlot(ReflexSpec spec) =>
        _memory?.Acquire(spec.Name) ?? new ReflexLearning(spec.Name, null, null, _log ?? new ConsoleLog("reflexos"));

    /// <summary>Registra um reflexo da versão (antes de <see cref="StartAll"/>).</summary>
    internal void Register(ReflexRunner runner)
    {
        lock (_lock)
        {
            _reflexes[runner.Name] = runner;
        }
    }

    /// <summary>Liga os reflexos; os tiques começam quando <paramref name="ready"/> terminar.</summary>
    internal void StartAll(Task ready)
    {
        ReflexRunner[] runners;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            runners = [.. _reflexes.Values];
        }

        foreach (var runner in runners)
        {
            runner.SetReady(ready);
            runner.Start();
        }
    }

    /// <summary>
    /// Um cérebro vai pensar ou agir: espera os reflexos soltarem a vez (até <see cref="BrainWaitLimit"/>). Lança só o
    /// cancelamento de <paramref name="ct"/>.
    /// </summary>
    internal async Task WaitForBrainAsync(string brain, CancellationToken ct)
    {
        var active = ActiveName();
        if (active is null)
        {
            return;
        }

        _log?.Debug($"cérebro '{brain}' esperando o reflexo '{active}' soltar a vez.");
        var start = Stopwatch.GetTimestamp();
        while (ActiveName() is { } current)
        {
            if (Stopwatch.GetElapsedTime(start) >= BrainWaitLimit)
            {
                _log?.Warn($"cérebro '{brain}' esperou {BrainWaitLimit.TotalSeconds:0} s o reflexo '{current}' soltar a vez; seguindo assim mesmo.");
                return;
            }

            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Fecha: os reflexos param (o aprendizado continua no host).</summary>
    internal async Task CloseAsync(TimeSpan timeout)
    {
        ReflexRunner[] runners;
        lock (_lock)
        {
            if (ReferenceEquals(this, Empty))
            {
                return;
            }

            _closed = true;
            runners = [.. _reflexes.Values];
        }

        if (runners.Length > 0)
        {
            await Task.WhenAll(runners.Select(r => r.CloseAsync(timeout))).ConfigureAwait(false);
        }

        lock (_lock)
        {
            _reflexes.Clear();
        }
    }

    private async Task ResetAsync(ReflexLearning learning, bool includeMotor)
    {
        try
        {
            await learning.ResetAsync(includeMotor, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.Warn($"reflexo '{learning.Name}': não deu para zerar ({ex.Message}).");
        }
    }

    private string? ActiveName() => Runners().FirstOrDefault(r => r.IsActive)?.Name;

    private ReflexRunner[] Runners()
    {
        lock (_lock)
        {
            return _reflexes.Count == 0 ? [] : [.. _reflexes.Values];
        }
    }

    private ReflexRunner? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            if (_closed)
            {
                _log?.Debug($"reflexo '{name}' ignorado: esta versão do projeto está parando.");
                return null;
            }

            if (_reflexes.TryGetValue(name.Trim(), out var runner))
            {
                return runner;
            }

            if (!_projectMode)
            {
                throw new KeyNotFoundException(
                    $"Reflexo '{name}' não encontrado: reflexos ([Reflex]) só existem no modo projeto (pasta com {ScriptProject.ManifestFileName}).");
            }

            var known = _reflexes.Count == 0 ? "nenhum" : string.Join(", ", _reflexes.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            throw new KeyNotFoundException($"Reflexo '{name}' não encontrado no projeto. Reflexos: {known}.");
        }
    }
}
