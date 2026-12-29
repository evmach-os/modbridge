using System.IO;
using ModBridge.Runtime;
using ModBridge.Runtime.Updates;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary><c>updates/state</c> e <c>updates/changed</c>.</summary>
/// <param name="Unavailable">Por que esta cópia não se atualiza sozinha; nulo = pode.</param>
/// <param name="Newer">A versão mais nova; nulo = em dia ou ainda não se sabe.</param>
/// <param name="Changes">O que mudou até ela (texto de fora: só como texto).</param>
/// <param name="Tell">Mostrar o aviso agora.</param>
/// <param name="Phase"><c>idle</c> | <c>checking</c> | <c>downloading</c> | <c>testing</c> | <c>ready</c> | <c>closing</c>.</param>
/// <param name="Target">A versão que está sendo baixada ou espera a troca.</param>
/// <param name="Blocked">O que precisa terminar antes de trocar.</param>
/// <param name="Previous">A versão guardada, para voltar.</param>
internal sealed record UpdateStateDto(
    string Current, string? Unavailable, long? CheckedAtMs, KnownRelease? Newer, IReadOnlyList<KnownRelease> Changes, bool Tell, string Phase, string? Target,
    long Done, long Total, string? Blocked, string? Error, string? Previous, UpdateOutcome? Outcome, bool OfferMods, UpdateOptions Options);

/// <summary><c>updates/start</c>: a versão (vazia = a mais nova) e, vindo de um convite, o link para abrir depois.</summary>
internal sealed record UpdateStartParams(string? Version = null, string? Invite = null);

/// <summary><c>updates/find</c>: uma versão publicada, antes de ir para ela.</summary>
/// <param name="Older">É mais antiga que a atual.</param>
internal sealed record UpdateFoundDto(string Version, long Size, bool Older);

/// <summary>Um jogo em que o mod é de outra versão do ModBridge.</summary>
internal sealed record UpdateModDto(string GameId, string Name, bool Open);

/// <summary>
/// Ver se há versão nova do ModBridge, avisar e trocar (<c>updates/*</c>). A troca acontece com a janela já fechada, em
/// <see cref="FinishAsync"/>: o programa sai do ar, muda e volta.
/// </summary>
internal sealed class UpdateStudioService : IDisposable
{
    private const string InvitePrefix = "modbridge://convite/";

    private readonly JsonRpcHost _rpc;
    private readonly RuntimeService _runtime;
    private readonly SwapHold _hold;
    private readonly Action _close;
    private readonly Action<string, string> _notify;
    private readonly Updater _updater;
    private readonly bool _packaged;
    private readonly CancellationTokenSource _closing = new();
    private readonly System.Threading.Timer _waiting;
    private readonly object _lock = new();

    private CancellationTokenSource? _job;
    private string _phase = "idle";
    private ReleaseVersion? _target;
    private (long Done, long Total) _progress;
    private long _shown;
    private string? _error;
    private string? _blocked;
    private string? _invite;
    private string? _told;
    private Plan _plan;

    private enum Plan
    {
        None,
        Swap,
        Back,
        Quiet,
    }

    /// <param name="look">O que está em andamento e não pode parar (sala, IA).</param>
    /// <param name="close">Fecha o ModBridge, perguntando pelos arquivos não salvos.</param>
    /// <param name="notify">Aviso pela bandeja, com a janela escondida.</param>
    public UpdateStudioService(JsonRpcHost rpc, RuntimeService runtime, Func<SwapFacts> look, Action close, Action<string, string> notify)
    {
        (_rpc, _runtime, _hold, _close, _notify) = (rpc, runtime, new SwapHold(look, runtime.OpenGame), close, notify);
        var program = Environment.ProcessPath ?? "";
        var here = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

        // No ModBridge.exe publicado, o .NET extrai tudo noutra pasta; compilado para desenvolver, roda de onde está.
        _packaged = program.Length > 0 && !PathUtil.SamePath(Path.GetDirectoryName(program), here);
        var test = RuntimeService.TestInstance is not null && Uri.TryCreate(Environment.GetEnvironmentVariable("MODBRIDGE_TEST_UPDATES"), UriKind.Absolute, out var server) ? server : null;
        _updater = new Updater(
            new ReleaseSource(test), new ProgramFolder(program.Length > 0 ? program : Path.Combine(here, PackageList.Program), ReleaseVersion.Current),
            new UpdateStore(ModBridgeHome.PathOf("atualizacao.json")), ReleaseVersion.Current);
        _waiting = new System.Threading.Timer(_ => Changed());
        if (_packaged)
        {
            Recover();
            _ = Task.Run(() => _updater.TidyExtracted(here));
        }

        rpc.Handle<UpdateStateDto>("updates/state", _ =>
        {
            _updater.Opened(); // a tela respondeu: a versão nova abriu
            return Task.FromResult(State());
        });
        rpc.Handle<UpdateStateDto>("updates/check", async ct =>
        {
            await CheckAsync(ct);
            return State();
        });
        rpc.Handle<UpdateStartParams, UpdateFoundDto>("updates/find", (p, ct) => FindAsync(p, ct));
        rpc.Handle<UpdateStartParams, UpdateStateDto>("updates/start", (p, _) => Then(() => Start(p, quiet: false)));
        rpc.Handle<UpdateStateDto>("updates/cancel", _ => Then(Cancel));
        rpc.Handle<UpdateStateDto>("updates/apply", _ => Then(() => Apply(Plan.Swap)));
        rpc.Handle<UpdateStateDto>("updates/back", _ => Then(() => Apply(Plan.Back)));
        rpc.Handle<UpdateStateDto>("updates/later", _ => Then(() => _updater.Store.Change(s => s with { LaterUntil = DateTimeOffset.UtcNow.AddDays(1) })));
        rpc.Handle<UpdateStateDto>("updates/ignore", _ => Then(() => _updater.Store.Change(s => s with { Ignored = _updater.Newer?.Version ?? s.Ignored })));
        rpc.Handle<UpdateStateDto>("updates/seen", _ => Then(() => _updater.Store.Change(s => s with { Outcome = null, OfferMods = false })));
        rpc.Handle<UpdateOptions, UpdateStateDto>("updates/options", (p, _) => Then(() => _updater.Store.Change(s => s with { Options = p })));
        rpc.Handle<IReadOnlyList<UpdateModDto>>("updates/mods", ct => _runtime.GetStaleModsAsync(ct));
        rpc.Handle<IReadOnlyList<InstallResultDto>>("updates/fixMods", ct => _runtime.UpdateStaleModsAsync(ct));
        _ = Task.Run(WatchAsync);
    }

    /// <summary>A pessoa desistiu de fechar (arquivos não salvos): a versão nova continua esperando.</summary>
    public void CancelClosing()
    {
        lock (_lock)
        {
            if (_plan is Plan.None)
            {
                return;
            }

            (_plan, _invite, _phase) = (Plan.None, null, _plan is Plan.Swap ? "ready" : "idle");
        }

        Changed();
    }

    /// <summary>O ModBridge está fechando: com "Atualizar sozinho", decide agora se dá para trocar.</summary>
    public void Closing()
    {
        _closing.Cancel();
        lock (_lock)
        {
            var state = _updater.Store.State;
            if (_plan is Plan.None && _packaged && state.Options.Auto && _job is null && _updater.Folder.NextVersion is { } next
                && next.CompareTo(_updater.Running) > 0 && next.ToString() != state.Ignored && _runtime.OpenGame() is null)
            {
                _plan = Plan.Quiet;
            }
        }
    }

    /// <summary>Troca, se for a hora, e reabre. Chame por último, sem mais nada aberto e com a instância única já solta.</summary>
    /// <param name="mode">O modo em que a pessoa estava, para voltar nele.</param>
    public Task FinishAsync(string mode) => _plan is Plan.None ? Task.CompletedTask : Task.Run(async () =>
    {
        var folder = _updater.Folder;
        var from = _updater.Running;
        var to = _plan is Plan.Back ? folder.PreviousVersion : folder.NextVersion;
        string[] reopen = _invite is { } invite ? [invite] : ["--" + mode];
        try
        {
            if (_plan is Plan.Back)
            {
                folder.TakePrevious();
            }

            folder.Swap();
            _updater.Store.Change(s => s with
            {
                Outcome = new($"{from}", $"{to}"), OfferMods = true, LaterUntil = default,
                Ignored = to is not null && to.CompareTo(from) < 0 ? $"{_updater.Newer?.Version ?? from.ToString()}" : s.Ignored, // voltou por querer
            });
        }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException)
        {
            StudioDiagnostics.Write("trocar de versão", ex);
            _updater.Store.Change(s => s with { Outcome = new($"{from}", $"{to}", ex.Message) });
            reopen = ["--" + mode];
        }

        if (_plan is Plan.Quiet)
        {
            return;
        }

        try
        {
            await _updater.ReopenAsync(reopen, TimeSpan.FromMinutes(2));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("abrir depois de atualizar", ex);
        }
    });

    public void Dispose()
    {
        _closing.Cancel();
        _waiting.Dispose();
    }

    private void Recover()
    {
        try
        {
            if (_updater.Folder.Recover() is { } half)
            {
                _updater.Store.Change(s => s with
                {
                    Outcome = new(half.From, half.To, half.Done ? "" : $"A troca para a versão {half.To} parou no meio e foi desfeita. Você continua na {half.From}."),
                    OfferMods = half.Done,
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StudioDiagnostics.Write("terminar a atualização", ex);
        }
    }

    // Em segundo plano, sem atrasar a abertura e sem reclamar: sem internet, tenta depois.
    private async Task WatchAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), _closing.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
            do
            {
                if (_packaged && _updater.IsDue)
                {
                    try
                    {
                        await CheckAsync(_closing.Token);
                    }
                    catch (StudioException)
                    {
                        // fica quieto
                    }
                }

                Offer();
            }
            while (await timer.WaitForNextTickAsync(_closing.Token));
        }
        catch (OperationCanceledException)
        {
            // fechando
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("ver se há versão nova", ex);
        }
    }

    private void Offer()
    {
        if (!_packaged || !_updater.ShouldTell || _updater.Newer is not { } newer || _job is not null)
        {
            return;
        }

        var waiting = _updater.Folder.NextVersion?.ToString() == newer.Version;
        if (_updater.Store.State.Options.Auto && !waiting && _updater.Folder.WhyNot() is null && _runtime.OpenGame() is null)
        {
            Start(new UpdateStartParams(newer.Version), quiet: true);
        }
        else if (!_updater.Store.State.Options.Auto && _told != newer.Version)
        {
            _told = newer.Version;
            _notify($"ModBridge {newer.Version} disponível", "Abra o ModBridge para ver o que mudou e atualizar.");
        }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_phase != "idle")
            {
                return;
            }

            _phase = "checking";
        }

        Changed();
        try
        {
            await _updater.CheckAsync(ct);
            _error = null;
        }
        catch (UpdateException ex)
        {
            throw new StudioException(ex.Message);
        }
        finally
        {
            _phase = "idle";
            Changed();
        }
    }

    private async Task<UpdateFoundDto> FindAsync(UpdateStartParams p, CancellationToken ct)
    {
        var version = ReleaseVersion.TryParse(p.Version) is { IsPublished: true } v ? v : throw new StudioException("Esta versão não é uma das publicadas.");
        if (Unavailable() is { } why)
        {
            throw new StudioException(why);
        }

        if (_hold.Working() is { } busy)
        {
            throw new StudioException(busy);
        }

        try
        {
            var found = await _updater.FindAsync(version, ct) ?? throw new StudioException($"A versão {version} não está entre as publicadas.");
            return new UpdateFoundDto(version.ToString(), found.Size, version.CompareTo(_updater.Running) < 0);
        }
        catch (UpdateException ex)
        {
            throw new StudioException(ex.Message);
        }
    }

    private void Start(UpdateStartParams p, bool quiet)
    {
        var version = ReleaseVersion.TryParse(string.IsNullOrEmpty(p.Version) ? _updater.Newer?.Version : p.Version) ?? throw new StudioException("Não há versão nova.");
        if (Unavailable() is { } why)
        {
            throw new StudioException(why);
        }

        if (version == _updater.Running)
        {
            throw new StudioException($"Você já está na versão {version}.");
        }

        CancellationTokenSource job;
        lock (_lock)
        {
            if (_job is not null || _phase == "closing")
            {
                throw new StudioException("Já há uma versão sendo baixada.");
            }

            _job = job = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            (_phase, _target, _progress, _error, _blocked) = ("downloading", version, default, null, null);
            _invite = p.Invite is { Length: < 4096 } i && i.StartsWith(InvitePrefix, StringComparison.Ordinal) && !i.Any(c => char.IsWhiteSpace(c) || c == '"') ? i : null;
        }

        Changed();
        _ = Task.Run(() => PrepareAsync(version, quiet, job));
    }

    private async Task PrepareAsync(ReleaseVersion version, bool quiet, CancellationTokenSource job)
    {
        string? error = null;
        try
        {
            await _updater.PrepareAsync(version, new Progress(this), job.Token);
        }
        catch (OperationCanceledException)
        {
            error = "";
        }
        catch (UpdateException ex)
        {
            error = ex.Message;
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("baixar a versão nova", ex);
            error = JsonRpcHost.Describe(ex);
        }

        lock (_lock)
        {
            _job = null;
            job.Dispose();
            _phase = error is null && !quiet ? "ready" : "idle";
            if (error is not null)
            {
                (_error, _invite) = (error.Length > 0 && !quiet ? error : null, null);
            }
        }

        if (error is null && !quiet && !_closing.IsCancellationRequested)
        {
            try
            {
                Apply(Plan.Swap);
            }
            catch (StudioException)
            {
                // algo está aberto: a tela mostra o quê, e o botão troca quando acabar
            }
        }

        Changed();
    }

    private void Cancel()
    {
        lock (_lock)
        {
            _job?.Cancel();
            if (_phase == "ready")
            {
                (_phase, _invite) = ("idle", null);
            }
        }
    }

    private void Apply(Plan plan)
    {
        if (Unavailable() is { } why)
        {
            throw new StudioException(why);
        }

        try
        {
            _hold.Enter(() => Leave(plan));
        }
        catch (UpdateException ex)
        {
            throw new StudioException(ex.Message);
        }
    }

    private void Leave(Plan plan)
    {
        lock (_lock)
        {
            if (_job is not null || (plan is Plan.Back ? _updater.Folder.PreviousVersion : _updater.Folder.NextVersion) is null)
            {
                throw new StudioException(_job is null ? "Não há versão pronta para trocar." : "Espere o download terminar.");
            }

            (_plan, _phase) = (plan, "closing");
        }

        Changed();
        _close();
    }

    private string? Unavailable() => _packaged ? _updater.Folder.WhyNot() : "Esta cópia foi compilada neste computador e não se atualiza sozinha.";

    private Task<UpdateStateDto> Then(Action action)
    {
        action();
        Changed();
        return Task.FromResult(State());
    }

    private void Changed()
    {
        // Pronta e esperando: olha de novo até o jogo, a sala ou a IA terminar.
        var wait = _phase == "ready";
        _blocked = wait ? _hold.Why() : null;
        try
        {
            _waiting.Change(wait ? 3000 : Timeout.Infinite, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _rpc.Notify("updates/changed", State());
    }

    private UpdateStateDto State()
    {
        var state = _updater.Store.State;
        var newer = _packaged ? _updater.Newer : null;
        return new(
            _updater.Running.ToString(), Unavailable(), state.CheckedAt?.ToUnixTimeMilliseconds(), newer,
            newer is null ? [] : _updater.Changes(ReleaseVersion.Parse(newer.Version)), newer is not null && _updater.ShouldTell && !state.Options.Auto,
            _phase, _target?.ToString(), _progress.Done, _progress.Total, _blocked, _error, _updater.Folder.PreviousVersion?.ToString(), state.Outcome, state.OfferMods, state.Options);
    }

    private sealed class Progress(UpdateStudioService owner) : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value)
        {
            owner._progress = value;
            if (value.Done == value.Total)
            {
                owner._phase = "testing";
            }
            else if (Environment.TickCount64 - owner._shown < 250)
            {
                return;
            }

            owner._shown = Environment.TickCount64;
            owner.Changed();
        }
    }
}
