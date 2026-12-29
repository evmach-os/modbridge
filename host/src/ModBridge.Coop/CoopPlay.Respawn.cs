using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;

namespace ModBridge.Coop;

/// <summary>
/// Quem morre espera e assiste os amigos (§26.9). O jogo daqui segura a volta e move a câmera; o host diz quando e onde cada um volta.
/// </summary>
public sealed partial class CoopPlay
{
    private const int MaxPlace = 64;

    private readonly RespawnRules _respawn = new();   // host
    private IReadOnlyList<uint> _dead = [];
    private string? _home;                            // morto aqui, esperando: onde o jogo daqui o faria nascer
    private DateTimeOffset _hostSeen;

    private static string Place(string? place) => place is { Length: <= MaxPlace } && place.All(c => char.IsAsciiLetterOrDigit(c) || "-_:.".Contains(c, StringComparison.Ordinal)) ? place : "";

    private async Task RespawnCycleAsync(CancellationToken ct)
    {
        if (!_game.About.Support.Respawn)
        {
            return;
        }

        // De novo de vez em quando: o jogo pode ter sido fechado e aberto.
        if (Due("espera", 5))
        {
            await WaitAsync(ct).ConfigureAwait(false);
            if (_home is not null)
            {
                await ToHostAsync(new DiedNote(_home), ct).ConfigureAwait(false);
            }
        }

        if (IsHost)
        {
            foreach (var peer in _room.Peers)
            {
                _respawn.See(peer.Id, peer.Ready || peer.Id == Self, _where.GetValueOrDefault(peer.Id)?.Ready == true, Now);
            }

            await LetBackAsync(_respawn.Tick(CoopKeys.Host, Now), ct).ConfigureAwait(false);
            return;
        }

        // Sem o host ninguém decide: volta como no jogo.
        if (_home is null || Players.Contains(CoopKeys.Host))
        {
            _hostSeen = Now;
        }
        else if (Now - _hostSeen >= RespawnRules.DropTime)
        {
            await BackAsync("", ct).ConfigureAwait(false);
        }
    }

    private Task WaitAsync(CancellationToken ct) => DoAsync(new CoopRequest { Respawn = Waiting() }, ct);

    private CoopRespawn Waiting()
    {
        var request = new CoopRespawn { Hold = true };
        request.Fallen.AddRange(_dead.Where(p => p != Self).Select(CoopKeys.Player));
        return request;
    }

    /// <summary>O jogo daqui soltou quem esperava.</summary>
    private async Task BackAsync(string place, CancellationToken ct)
    {
        var respawn = Waiting();
        (respawn.Release, respawn.Place) = (true, Place(place));
        await DoAsync(new CoopRequest { Respawn = respawn }, ct).ConfigureAwait(false);
        _home = null;
    }

    /// <summary>O jogo daqui: morri.</summary>
    private async Task DiedAsync(string home, CancellationToken ct)
    {
        _home = Place(home);
        await ToHostAsync(new DiedNote(_home), ct).ConfigureAwait(false);
    }

    /// <summary>O jogo daqui: estou vivo de novo.</summary>
    private async Task ReturnedAsync(CancellationToken ct)
    {
        _home = null;
        await ToHostAsync(new ReturnedNote(), ct).ConfigureAwait(false);
    }

    /// <summary>Host: o que cada um contou.</summary>
    private async Task HostRespawnAsync(CoopNote note, CancellationToken ct)
    {
        switch (note)
        {
            case DiedNote n when _respawn.Died(n.From, Place(n.Home)):
                await TellDeadAsync(ct).ConfigureAwait(false);
                break;
            case ReturnedNote n when _respawn.Returned(n.From):
                await TellDeadAsync(ct).ConfigureAwait(false);
                break;
            case RestedNote n:
                await LetBackAsync(_respawn.Rested(n.From, Place(n.Place)), ct).ConfigureAwait(false);
                break;
        }
    }

    private Task TellDeadAsync(CancellationToken ct) => ToAllAsync(new DeadNote([.. _respawn.Fallen]), ct);

    private async Task LetBackAsync(Respawn? back, CancellationToken ct)
    {
        if (back is null)
        {
            return;
        }

        await TellDeadAsync(ct).ConfigureAwait(false);
        foreach (var peer in back.Peers)
        {
            // Um que caiu agora não segura os outros.
            await TryAsync("voltar", () => ToPeerAsync(peer, new BackNote(back.Place), ct)).ConfigureAwait(false);
        }
    }

    /// <summary>Quem está morto agora, do host para todos.</summary>
    private async Task DeadAsync(DeadNote note, CancellationToken ct)
    {
        var before = _dead;
        _dead = [.. (note.Peers ?? []).Take(16)];
        if (!_game.About.Support.Respawn)
        {
            return;
        }

        await WaitAsync(ct).ConfigureAwait(false);
        foreach (var peer in _dead.Where(p => p != Self && !before.Contains(p)))
        {
            await SayAsync(_dead.Contains(Self) ? $"{NameOf(peer)} morreu." : $"{NameOf(peer)} morreu e volta quando um de vocês descansar.", ct).ConfigureAwait(false);
        }
    }
}
