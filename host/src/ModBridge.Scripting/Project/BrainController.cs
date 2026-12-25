namespace ModBridge.Scripting;

/// <summary>
/// Controla os cérebros do projeto (<c>ctx.Brains</c>): listar, iniciar, parar, acordar e ligar o "só registrar".
/// Uma instância por versão carregada do projeto, compartilhada por todos os componentes dela. No modo antigo (um
/// arquivo = um script) fica vazio.
/// <code>
/// ctx.Brains.Wake("guarda", "o jogador chamou");
/// if (!ctx.Brains.IsRunning("guarda")) ctx.Brains.Start("guarda");
/// </code>
/// </summary>
public sealed class BrainController
{
    private readonly object _lock = new();
    private readonly Dictionary<string, BrainRunner> _brains = new(StringComparer.Ordinal);
    private readonly IScriptLog? _log;
    private readonly bool _projectMode;
    private bool _closed;

    internal BrainController(IScriptLog? log, bool projectMode)
    {
        _log = log;
        _projectMode = projectMode;
    }

    /// <summary>Controlador sem cérebros (modo antigo e contextos avulsos).</summary>
    internal static BrainController Empty { get; } = new(null, projectMode: false);

    /// <summary>Quantidade de cérebros.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _brains.Count;
            }
        }
    }

    /// <summary>Cérebros do projeto, por nome.</summary>
    public IReadOnlyList<BrainInfo> List()
    {
        BrainRunner[] runners;
        lock (_lock)
        {
            runners = [.. _brains.Values];
        }

        return runners
            .Select(r => r.GetInfo())
            .OrderBy(i => i.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Inicia o cérebro (nada acontece se já está rodando). O primeiro ciclo é o <c>start</c>.</summary>
    /// <exception cref="KeyNotFoundException">Não existe cérebro com esse nome.</exception>
    public void Start(string name) => Find(name)?.Start();

    /// <summary>Para o cérebro: cancela o ciclo em andamento e chama <c>OnStopAsync</c>.</summary>
    /// <exception cref="KeyNotFoundException">Não existe cérebro com esse nome.</exception>
    public void Stop(string name) => Find(name)?.Stop();

    /// <summary>
    /// Dispara um ciclo agora (gatilho <c>manual</c>). Se um ciclo estiver rodando, este fica pendente e roda logo
    /// depois (sem fila: só o mais recente). Cérebro parado: ignorado.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Não existe cérebro com esse nome.</exception>
    public void Wake(string name, string? reason = null) => Find(name)?.Wake(reason);

    /// <summary>Liga/desliga o "só registrar": decide, mas não chama <c>ActAsync</c> (ferramentas viram simulação).</summary>
    /// <exception cref="KeyNotFoundException">Não existe cérebro com esse nome.</exception>
    public void SetDryRun(string name, bool on) => Find(name)?.SetDryRun(on);

    /// <summary>O cérebro está ligado? Nome desconhecido: falso.</summary>
    public bool IsRunning(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            return _brains.TryGetValue(name, out var runner) && runner.IsRunning;
        }
    }

    // ------------------------------------------------------------------ interno (ProjectHost)

    /// <summary>Registra um cérebro da versão (antes de <see cref="StartAll"/>).</summary>
    internal void Register(BrainRunner runner)
    {
        lock (_lock)
        {
            _brains[runner.Name] = runner;
        }
    }

    /// <summary>
    /// Liga os cérebros com <c>StartEnabled</c>. Os ciclos só começam quando <paramref name="ready"/> terminar
    /// (OnStart/OnConnected dos outros componentes), com um teto de espera.
    /// </summary>
    internal void StartAll(Task ready)
    {
        BrainRunner[] runners;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            runners = [.. _brains.Values];
        }

        foreach (var runner in runners)
        {
            runner.SetReady(ready);
            if (runner.StartEnabled)
            {
                runner.Start();
            }
        }
    }

    /// <summary>
    /// Fecha o controlador: novas chamadas são ignoradas, os cérebros param (cancelados, esperados até
    /// <paramref name="timeout"/>, <c>OnStopAsync</c>). Depois disso não referencia mais nada do script.
    /// </summary>
    internal async Task CloseAsync(TimeSpan timeout)
    {
        BrainRunner[] runners;
        lock (_lock)
        {
            _closed = true;
            runners = [.. _brains.Values];
        }

        if (runners.Length > 0)
        {
            await Task.WhenAll(runners.Select(r => r.CloseAsync(timeout))).ConfigureAwait(false);
        }

        lock (_lock)
        {
            _brains.Clear();
        }
    }

    private BrainRunner? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            if (_closed)
            {
                _log?.Debug($"cérebro '{name}' ignorado: esta versão do projeto está parando.");
                return null;
            }

            if (_brains.TryGetValue(name, out var runner))
            {
                return runner;
            }

            if (!_projectMode)
            {
                throw new KeyNotFoundException(
                    $"Cérebro '{name}' não encontrado: cérebros ([Brain]) só existem no modo projeto (pasta com {ScriptProject.ManifestFileName}).");
            }

            var known = _brains.Count == 0 ? "nenhum" : string.Join(", ", _brains.Keys.OrderBy(k => k, StringComparer.Ordinal));
            throw new KeyNotFoundException($"Cérebro '{name}' não encontrado no projeto. Cérebros: {known}.");
        }
    }
}
