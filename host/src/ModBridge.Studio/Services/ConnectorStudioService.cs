using System.IO;
using ModBridge.Installers;
using ModBridge.Runtime;
using ModBridge.Runtime.Updates;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary><c>connectors/state</c> e <c>connectors/changed</c>.</summary>
/// <param name="CheckedAtMs">A última vez que a lista de mods chegou.</param>
/// <param name="Checking">Está buscando a lista agora.</param>
/// <param name="Offline">A última busca falhou, e por quê; nulo = deu certo.</param>
internal sealed record ConnectorsStateDto(long? CheckedAtMs, bool Checking, string? Offline, IReadOnlyList<ConnectorStateDto> Games);

/// <summary>O conector de um jogo.</summary>
/// <param name="Id">Nome completo.</param>
/// <param name="GameId">Nome curto, o dos cartões.</param>
/// <param name="Installed">A versão neste computador; nula = nenhuma.</param>
/// <param name="Development">Vem do repositório, e não de uma versão publicada.</param>
/// <param name="Needed">Falta baixar para instalar o mod (um jogo sem mod não precisa).</param>
/// <param name="Offer">A versão a oferecer; nula = nada mais novo.</param>
/// <param name="Size">O tamanho dela, em bytes.</param>
/// <param name="Notes">O que mudou nela (texto de fora: só como texto).</param>
/// <param name="WhyNot">Por que nenhuma versão serve a este ModBridge.</param>
/// <param name="Previous">A versão guardada, para voltar.</param>
/// <param name="Phase"><c>idle</c> | <c>downloading</c> | <c>installing</c>.</param>
/// <param name="Error">Por que a última tentativa falhou.</param>
internal sealed record ConnectorStateDto(
    string Id, string GameId, string Name, string? Installed, bool Development, bool Needed, string? Offer, long Size, string Notes, string? WhyNot, string? Previous,
    string Phase, long Done, long Total, string? Error);

/// <summary><c>connectors/prepare</c>, <c>connectors/cancel</c> e <c>connectors/back</c>: o jogo, pelo nome curto.</summary>
internal sealed record ConnectorParams(string GameId);

/// <summary>Resultado de preparar ou voltar.</summary>
internal sealed record ConnectorResultDto(bool Success, string Message);

/// <summary>Os mods que o ModBridge baixa sozinho (<c>connectors/*</c>): ver o que há, preparar, atualizar e voltar.</summary>
internal sealed class ConnectorStudioService : IDisposable
{
    private readonly JsonRpcHost _rpc;
    private readonly RuntimeService _runtime;
    private readonly ConnectorUpdater _updater;
    private readonly CancellationTokenSource _closing = new();
    private readonly Dictionary<string, Job> _jobs = [];
    private readonly Dictionary<string, string> _errors = [];
    private readonly Lock _lock = new();
    private bool _checking;
    private string? _offline;

    public ConnectorStudioService(JsonRpcHost rpc, RuntimeService runtime)
    {
        (_rpc, _runtime) = (rpc, runtime);
        var test = RuntimeService.TestInstance is not null && Uri.TryCreate(Environment.GetEnvironmentVariable(Connectors.TestVariable), UriKind.Absolute, out var server) ? server : null;
        _updater = new ConnectorUpdater(new ConnectorSource(test), new ConnectorStore(Connectors.StoreDirectory), Connectors.Running, Connectors.Betas, Connectors.KnownCatalog());
        rpc.Handle<ConnectorsStateDto>("connectors/state", _ => Task.FromResult(State()));
        rpc.Handle<ConnectorsStateDto>("connectors/check", async ct =>
        {
            await CheckAsync(ct);
            return State();
        });
        rpc.Handle<ConnectorParams, ConnectorResultDto>("connectors/prepare", (p, _) => PrepareAsync(p.GameId));
        rpc.Handle<ConnectorParams, ConnectorsStateDto>("connectors/cancel", (p, _) =>
        {
            lock (_lock)
            {
                _jobs.GetValueOrDefault(p.GameId)?.Cancel.Cancel();
            }

            return Task.FromResult(State());
        });
        rpc.Handle<ConnectorParams, ConnectorResultDto>("connectors/back", (p, _) => BackAsync(p.GameId));
        _runtime.PrepareConnectorAsync = PrepareAsync;
        _runtime.ConnectorOf = gameId => State().Games.FirstOrDefault(g => g.GameId == gameId);
        _ = Task.Run(WatchAsync);
    }

    public void Dispose() => _closing.Cancel();

    // Só busca a lista (um arquivo de dados). Nenhum mod é baixado sem a pessoa pedir.
    private async Task WatchAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), _closing.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
            do
            {
                if (_updater.IsDue || _updater.Catalog.Games.Count == 0)
                {
                    await CheckAsync(_closing.Token);
                }
            }
            while (await timer.WaitForNextTickAsync(_closing.Token));
        }
        catch (OperationCanceledException)
        {
            // fechando
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("ver os mods publicados", ex);
        }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_checking)
            {
                return;
            }

            _checking = true;
        }

        Changed();
        try
        {
            await _updater.CheckAsync(ct);
            _offline = null;
            Connectors.Reload();
        }
        catch (UpdateException ex)
        {
            _offline = ex.Message;
        }
        finally
        {
            _checking = false;
            Changed();
        }
    }

    private Task<ConnectorResultDto> PrepareAsync(string gameId) => RunAsync(gameId, async (game, job) =>
    {
        var manifest = await _updater.PrepareAsync(game, () => _runtime.IsOpen(gameId), new Progress(this, job), job.Cancel.Token);
        return $"{manifest.Name}: mod {manifest.Version} pronto.";
    });

    private Task<ConnectorResultDto> BackAsync(string gameId) => RunAsync(gameId, async (game, job) =>
    {
        await _updater.BackAsync(game, () => _runtime.IsOpen(gameId), job.Cancel.Token);
        return $"De volta à versão {_updater.Store.VersionOf(game)}.";
    });

    private async Task<ConnectorResultDto> RunAsync(string gameId, Func<string, Job, Task<string>> action)
    {
        var id = Connectors.Find(gameId)?.Id ?? _updater.Find(gameId)?.Id ?? throw new StudioException("Este jogo não está na lista de mods.");
        var job = new Job(CancellationTokenSource.CreateLinkedTokenSource(_closing.Token));
        lock (_lock)
        {
            if (!_jobs.TryAdd(gameId, job))
            {
                job.Cancel.Dispose();
                throw new StudioException("O mod deste jogo já está sendo preparado.");
            }

            _errors.Remove(gameId);
        }

        Changed();
        try
        {
            var message = await Task.Run(() => action(id, job));
            job.Phase = "installing";
            Connectors.Reload();
            Changed();
            var changed = await _runtime.RefreshModAsync(gameId, _closing.Token);
            return new ConnectorResultDto(true, changed is null ? message : $"{message} {changed}");
        }
        catch (OperationCanceledException)
        {
            return new ConnectorResultDto(false, "Download cancelado.");
        }
        catch (Exception ex) when (ex is UpdateException or StudioException)
        {
            lock (_lock)
            {
                _errors[gameId] = ex.Message;
            }

            return new ConnectorResultDto(false, ex.Message);
        }
        finally
        {
            lock (_lock)
            {
                _jobs.Remove(gameId);
                job.Cancel.Dispose();
            }

            Changed();
        }
    }

    private void Changed() => _rpc.Notify("connectors/changed", State());

    private ConnectorsStateDto State()
    {
        lock (_lock)
        {
            var here = Connectors.All;
            var games = here.Select(m => Describe(m.Id, m.Game, m.Name, m)).Concat(
                _updater.Catalog.Games.Where(g => here.All(m => m.Id != g.Id)).Select(g => Describe(g.Id, g.Game, g.Name, null)));
            return new(_updater.State.CheckedAt?.ToUnixTimeMilliseconds(), _checking, _offline, [.. games]);
        }
    }

    private ConnectorStateDto Describe(string id, string gameId, string name, ConnectorManifest? manifest)
    {
        var game = _updater.Find(id);
        var installed = _updater.Store.VersionOf(id)?.ToString();
        var development = manifest is { Source.Length: > 0 } && !PathUtil.SamePath(manifest.Source, _updater.Store.Current(id));
        var offer = development || game is null || manifest is { Kind: "none" } or { NoPackage: not null } ? null : _updater.Offer(game);
        var job = _jobs.GetValueOrDefault(gameId);
        return new(
            id, gameId, name, installed, development, manifest is not { Kind: "none" } and not { Source.Length: > 0 }, offer?.Version, offer?.Size ?? 0, offer?.Notes ?? string.Empty,
            manifest?.NoPackage is { } never && !development ? never : offer is null && installed is null && !development && game is not null ? _updater.Newest(game).WhyNot : null,
            development ? null : _updater.Store.PreviousOf(id)?.ToString(), job?.Phase ?? "idle", job?.Done ?? 0, job?.Total ?? 0, _errors.GetValueOrDefault(gameId));
    }

    private sealed class Job(CancellationTokenSource cancel)
    {
        public CancellationTokenSource Cancel { get; } = cancel;

        public string Phase { get; set; } = "downloading";

        public long Done { get; set; }

        public long Total { get; set; }

        public long Shown { get; set; }
    }

    private sealed class Progress(ConnectorStudioService owner, Job job) : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value)
        {
            (job.Done, job.Total) = value;
            if (value.Done < value.Total && Environment.TickCount64 - job.Shown < 250)
            {
                return;
            }

            job.Shown = Environment.TickCount64;
            owner.Changed();
        }
    }
}
