using System.Text.Json;
using ModBridge.Installers;

namespace ModBridge.Runtime.Updates;

/// <summary>O que fica em <c>conectores.json</c>, na pasta dos conectores.</summary>
/// <param name="CheckedAt">A última vez que o catálogo chegou.</param>
/// <param name="NextCheck">Antes disto, não confere sozinho.</param>
/// <param name="Number">O maior número de catálogo já aceito.</param>
public sealed record ConnectorState(DateTimeOffset? CheckedAt = null, DateTimeOffset NextCheck = default, long Number = 0);

/// <summary>
/// Que conectores existem, qual versão serve a este ModBridge, e pôr uma no lugar. Não sabe de telas: quem chama diz se o jogo está aberto.
/// </summary>
public sealed class ConnectorUpdater : IDisposable
{
    private const string StateFile = "conectores.json";
    private static readonly TimeSpan s_every = TimeSpan.FromHours(6);
    private static readonly TimeSpan s_retry = TimeSpan.FromMinutes(30);

    private readonly ConnectorSource _source;
    private readonly string _running;
    private readonly bool _betas;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <param name="running">Versão deste ModBridge, em três números.</param>
    /// <param name="betas">Ver também as versões de teste.</param>
    /// <param name="known">O catálogo que já se conhece.</param>
    public ConnectorUpdater(ConnectorSource source, ConnectorStore store, string running, bool betas, ConnectorCatalog known, TimeProvider? clock = null)
    {
        (_source, Store, _running, _betas, Catalog, _clock) = (source, store, running, betas, known, clock ?? TimeProvider.System);
        State = Load();
    }

    /// <summary>O disco.</summary>
    public ConnectorStore Store { get; }

    /// <summary>O último catálogo que se conhece.</summary>
    public ConnectorCatalog Catalog { get; private set; }

    /// <summary>Quando conferiu.</summary>
    public ConnectorState State { get; private set; }

    /// <summary>Está na hora de conferir sozinho?</summary>
    public bool IsDue => _clock.GetUtcNow() >= State.NextCheck;

    /// <summary>Um jogo do catálogo, pelo nome completo ou pelo curto.</summary>
    public CatalogGame? Find(string id) => Catalog.Games.FirstOrDefault(g => g.Id == id) ?? Catalog.Games.FirstOrDefault(g => g.Game == id);

    /// <inheritdoc cref="CatalogGame.Newest" />
    public (CatalogVersion? Version, string? WhyNot) Newest(CatalogGame game) => game.Newest(_running, _betas);

    /// <summary>Uma versão diferente da instalada a oferecer: mais nova ou, se a instalada não serve a este ModBridge, a que serve.</summary>
    public CatalogVersion? Offer(CatalogGame game)
    {
        if (Newest(game).Version is not { } newest || Store.VersionOf(game.Id) is not { } installed)
        {
            return Newest(game).Version;
        }

        var order = ReleaseVersion.Parse(newest.Version).CompareTo(installed);
        return order > 0 || (order < 0 && ConnectorReader.Read(Store.Current(game.Id), _running).Manifest is null) ? newest : null;
    }

    /// <summary>Busca o catálogo. Se falhar, o que já se sabia continua valendo, e lança <see cref="UpdateException"/>.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var fresh = await _source.CatalogAsync(_betas, ct).ConfigureAwait(false);
            var number = Math.Max(State.Number, Catalog.Number);
            if (fresh.Number > 0 && fresh.Number < number)
            {
                throw new UpdateException("O catálogo que chegou é mais antigo que o já visto e foi recusado.");
            }

            // A reserva não tem número e traz só a mais nova de cada jogo: completa o que já se sabia, sem apagar nada.
            Catalog = fresh.Number > 0 ? fresh : Join(Catalog, fresh);
            Save(State with { CheckedAt = _clock.GetUtcNow(), NextCheck = _clock.GetUtcNow() + s_every, Number = Math.Max(number, fresh.Number) });
            Write(ConnectorCatalog.FileName, Catalog.Write());
        }
        catch (UpdateException ex)
        {
            var next = _clock.GetUtcNow() + s_retry;
            Save(State with { NextCheck = ex.RetryAt is { } at && at > next && at < next + s_every ? at : next });
            throw;
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Baixa e põe no lugar a versão mais nova que serve. A atual fica guardada.</summary>
    /// <param name="id">O jogo.</param>
    /// <param name="open">O jogo está aberto? Pergunta antes de baixar e de novo antes de trocar.</param>
    public async Task<ConnectorManifest> PrepareAsync(string id, Func<bool> open, IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        var game = Find(id) ?? throw new UpdateException("Este jogo não está no catálogo.");
        var (version, why) = Newest(game);
        if (version is null)
        {
            throw new UpdateException(why!);
        }

        Closed(game, open);
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var manifest = await _source.FetchAsync(game.Id, version, Store.Next(game.Id), _running, progress is null ? null : new Bytes(progress, version.Size), ct).ConfigureAwait(false);
            if (manifest.Game != game.Game)
            {
                ReleaseSource.Remove(Store.Next(game.Id));
                throw new UpdateException("O manifesto do pacote é de outro jogo. Ele foi descartado.");
            }

            Closed(game, open);
            Change(() => Store.Swap(game.Id));
            return manifest;
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Volta para a versão guardada.</summary>
    public async Task BackAsync(string id, Func<bool> open, CancellationToken ct)
    {
        var game = Find(id);
        if (open())
        {
            throw new UpdateException($"Feche {game?.Name ?? "o jogo"} antes de trocar o mod.");
        }

        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Change(() => Store.Back(game?.Id ?? id));
        }
        finally
        {
            _one.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _source.Dispose();
        _one.Dispose();
    }

    private static void Closed(CatalogGame game, Func<bool> open)
    {
        if (open())
        {
            throw new UpdateException($"Feche {game.Name} antes de trocar o mod.");
        }
    }

    private void Change(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Store.Recover();
            throw new UpdateException("Não foi possível trocar os arquivos do mod: " + ex.Message, ex);
        }
    }

    private static ConnectorCatalog Join(ConnectorCatalog known, ConnectorCatalog found) => known with
    {
        Games =
        [
            .. known.Games.Select(g => found.Games.FirstOrDefault(f => f.Id == g.Id) is { } fresh
                ? fresh with { Versions = [.. fresh.Versions, .. g.Versions.Where(v => fresh.Versions.All(f => f.Version != v.Version))] } : g),
            .. found.Games.Where(f => known.Games.All(g => g.Id != f.Id && g.Game != f.Game)),
        ],
    };

    private ConnectorState Load()
    {
        try
        {
            var file = Path.Combine(Store.Root, StateFile);
            return File.Exists(file) ? JsonSerializer.Deserialize<ConnectorState>(File.ReadAllText(file)) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    private void Save(ConnectorState state)
    {
        State = state;
        Write(StateFile, JsonSerializer.Serialize(state));
    }

    private void Write(string name, string text)
    {
        try
        {
            Directory.CreateDirectory(Store.Root);
            SafeFile.Write(Path.Combine(Store.Root, name), text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // pasta de dados fora do ar: vale até fechar
        }
    }

    private sealed class Bytes(IProgress<(long, long)> progress, long total) : IProgress<long>
    {
        public void Report(long value) => progress.Report((value, total));
    }
}
