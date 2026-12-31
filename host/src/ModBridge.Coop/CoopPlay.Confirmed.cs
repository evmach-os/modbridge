using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// O convidado só vê os inimigos que existem no jogo do host (§26.3.3). O host conta que lugares o jogo dele tem carregados e já lidos; o que
// sobra no convidado some até ele o anunciar. O que um gatilho do convidado faz nascer, nasce também no host, pelo mapa dele.
public sealed partial class CoopPlay
{
    /// <summary>Um lugar aberto há menos que isto ainda pode ter inimigos por nascer.</summary>
    private static readonly TimeSpan Settling = TimeSpan.FromSeconds(2);

    /// <summary>Host: quando cada lugar abriu, os que ainda chegam, e quando se leu isso.</summary>
    private readonly Dictionary<string, DateTimeOffset> _open = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _coming = [];
    private DateTimeOffset _placesAt;
    private bool _enemiesCut;
    private PlacesNote? _places;
    private readonly HashSet<(uint Peer, string Id)> _saidNo = [];

    /// <summary>Chamar de novo quem ainda não nasceu, e quantas vezes; depois, de longe em longe. O mesmo ritmo do pedido do convidado.</summary>
    private static readonly TimeSpan CallAgain = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CallLater = TimeSpan.FromSeconds(10);
    private const int Calls = 10;

    /// <summary>Convidado: o que o host disse por último, quem ele não faz nascer, e quem já se chamou aqui.</summary>
    private PlacesNote? _hostPlaces;
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, (int Tries, DateTimeOffset At)> _called = [];
    private CoopConfirmed? _confirmed;

    /// <summary>Convidado: quem caiu aqui antes de ser ligado ao do host, e quando se disse.</summary>
    private readonly Dictionary<string, DateTimeOffset> _fellHere = new(StringComparer.Ordinal);
    private static readonly TimeSpan FellPatience = TimeSpan.FromSeconds(6);

    /// <summary>O host ainda não o derrubou lá: não é hora de criar uma cópia viva ao lado do corpo.</summary>
    private bool JustFellHere(EnemyInfo e) => !e.Dead && _fellHere.TryGetValue(e.Id, out var at) && Now - at < FellPatience;

    /// <summary>Caiu no host ainda à espera, sem nunca ter entrado em mapa nenhum.</summary>
    private bool DiedWaiting(EnemyInfo e) => _game.About.Support.Confirmed && e is { Dead: true, Dynamic: false, World: "" };

    // ------------------------------------------------------------ host

    /// <summary>Antes da lista de inimigos: um lugar que abre entre as duas leituras não pode parecer vazio.</summary>
    private async Task ReadPlacesAsync(CancellationToken ct)
    {
        if (!_game.About.Support.Confirmed || !Due("lugares", 0.5))
        {
            return;
        }

        await TryAsync("lugares carregados", async () =>
        {
            var world = await _game.WorldAsync(ct).ConfigureAwait(false);
            if (!world.Extra.TryGetValue("places", out var places))
            {
                return; // uma tela de carregamento: o que se sabia vale por mais um pouco
            }

            var now = Now;
            var open = places.AsStringList();
            foreach (var closed in _open.Keys.Except(open).ToList())
            {
                _open.Remove(closed);
            }

            foreach (var place in open)
            {
                _open.TryAdd(place, now);
            }

            _coming = world.Extra.TryGetValue("coming", out var coming) ? [.. coming.AsStringList()] : [];
            _placesAt = now;
        }).ConfigureAwait(false);
    }

    /// <summary>Depois da lista: quem ouve o nome de um lugar já ouviu os inimigos dele.</summary>
    private async Task TellPlacesAsync(CancellationToken ct)
    {
        if (!_game.About.Support.Confirmed)
        {
            return;
        }

        var now = Now;
        if (now - _placesAt > EnemyPatience)
        {
            _open.Clear();
            _coming = [];
        }

        // Com inimigos fora da lista, nenhum lugar foi contado por inteiro.
        var known = _enemiesCut ? [] : _open.Where(p => now - p.Value >= Settling).Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
        var coming = _enemiesCut ? [] : _open.Keys.Concat(_coming).Except(known).Order(StringComparer.Ordinal).ToList();
        if (_places is null || !_places.Places.SequenceEqual(known) || !_places.Coming.SequenceEqual(coming))
        {
            _places = new PlacesNote(known, coming) { From = Self };
            await ToAllAsync(_places, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Um gatilho de um convidado fez nascer este inimigo.</summary>
    private async Task StrayAsync(StrayNote n, CancellationToken ct)
    {
        if (!_game.About.Support.Confirmed || n.Id is not { Length: > 0 and <= 128 } || (_enemies.TryGetValue(n.Id, out var known) && (!n.Fell || known.Info.Dead)) || !WithHost(n.From))
        {
            return;
        }

        var summon = Summon(n.Id, n.Birth);
        summon.Fell = n.Fell;
        var reply = await DoAsync(new CoopRequest { Summon = summon }, ct).ConfigureAwait(false);
        var no = Flag(reply.Data, "refused") == true;
        // O convidado segue pedindo de longe em longe: carregado um save em que ele vive, o "não" de antes é retirado.
        if (no)
        {
            _saidNo.Add((n.From, n.Id));
        }

        if (no || _saidNo.Remove((n.From, n.Id)))
        {
            await ToPeerAsync(n.From, new RefusedNote(n.Id, !no), ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ os dois

    /// <summary>Como a ficha estava, na leitura do jogo daqui: x, y, z, giro, lugar e o resto. Nulo = não veio, ou veio estragada.</summary>
    private static BirthInfo? BirthOf(Value value)
    {
        var all = value.KindCase == Value.KindOneofCase.ListValue ? value.ListValue.Values : null;
        return all is { Count: >= 6 } && Enumerable.Range(0, 4).All(i => all[i].KindCase == Value.KindOneofCase.DoubleValue)
            ? Sound(new(all[0].DoubleValue, all[1].DoubleValue, all[2].DoubleValue, all[3].DoubleValue, all[4].StringValue, all[5].StringValue))
            : null;
    }

    private static BirthInfo? Sound(BirthInfo? b) =>
        b is not null && double.IsFinite(b.X + b.Y + b.Z + b.Yaw) && (b.Place?.Length ?? 0) <= 64 && (b.Sheet?.Length ?? 0) <= 256 ? b : null;

    private static CoopSummon Summon(string id, BirthInfo? birth) => new()
    {
        EntityId = id,
        Birth = Sound(birth) is { } b
            ? new CoopBirth { Position = new Vec3(b.X, b.Y, b.Z), Yaw = (float)b.Yaw, Place = b.Place ?? "", Sheet = b.Sheet ?? "" }
            : null,
    };

    // ------------------------------------------------------------ convidado

    private async Task HostSaidAsync(CoopNote note, CancellationToken ct)
    {
        switch (note)
        {
            case PlacesNote { Places: not null, Coming: not null } n:
                _hostPlaces = n;
                break;
            case RefusedNote { Id.Length: > 0 } n:
                _ = n.Lifted ? _refused.Remove(n.Id) : _refused.Add(n.Id);
                break;
        }

        await ConfirmAsync(ct).ConfigureAwait(false);
    }

    /// <summary>O host caiu: o que ele disse não vale mais, e tudo volta na hora.</summary>
    private Task HostLostAsync(CancellationToken ct)
    {
        _hostPlaces = null;
        _refused.Clear();
        _called.Clear();
        _fellHere.Clear();
        return ConfirmAsync(ct);
    }

    /// <summary>Diz ao jogo daqui quem existe no do host. Vai antes de ligar cada um, e a cada segundo: sem notícia, todos voltam.</summary>
    private async Task ConfirmAsync(CancellationToken ct)
    {
        if (IsHost || !_game.About.Support.Confirmed)
        {
            return;
        }

        var word = new CoopConfirmed();
        if (_near && _hostPlaces is { } said)
        {
            // Quem nasceu na partida tem um número que só vale no jogo dele.
            var ids = _enemyInfo.Values.Where(e => !e.Dynamic && !CoopKeys.IsAlly(e.Key)).Select(e => e.Id).ToList();
            _refused.ExceptWith(_enemyInfo.Values.Where(e => !e.Dead).Select(e => e.Id));
            word.Enabled = true;
            word.Leads = _dead.Contains(CoopKeys.Host); // o jogo dele pode ter parado: a fase é de quem segue vivo
            word.Places.AddRange(said.Places);
            word.Coming.AddRange(said.Coming);
            word.EntityIds.AddRange(ids);
            word.Refused.AddRange(_refused);
        }

        var same = word.Equals(_confirmed);
        if ((same && !word.Enabled) || (_confirmed is null && !word.Enabled) || (same && !Due("confirmar", 1)))
        {
            return;
        }

        if (await TryAsync("inimigos do host", () => DoAsync(new CoopRequest { Confirmed = word }, ct)).ConfigureAwait(false))
        {
            _confirmed = word;
        }
    }

    /// <summary>O inimigo do host ainda não nasceu aqui: o mapa daqui o faz nascer, com o mesmo número e no mesmo lugar. A área ou a cena dele pode
    /// ainda não estar pronta: o pedido se repete, cada vez mais espaçado.</summary>
    private async Task CallAsync(EnemyInfo e, CancellationToken ct)
    {
        if (!_game.About.Support.Confirmed || e.Dynamic || e.Dead)
        {
            return;
        }

        var (tries, at) = _called.GetValueOrDefault(e.Key);
        if (tries > 0 && Now - at < (tries < Calls ? CallAgain : CallLater))
        {
            return;
        }

        _called[e.Key] = (tries + 1, Now);
        await TryAsync($"chamar {e.Name}", async () =>
        {
            var reply = await DoAsync(new CoopRequest { Summon = Summon(e.Id, e.Birth) }, ct).ConfigureAwait(false);
            if (Flag(reply.Data, "refused") == true)
            {
                // Já derrotado aqui: só um save carregado muda isso.
                _called[e.Key] = (Calls, Now);
            }
        }).ConfigureAwait(false);
    }
}
