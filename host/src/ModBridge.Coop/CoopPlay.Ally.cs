using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// O aliado que o próprio jogo dá a quem joga: na sala há um só, o do host. A vida e o lugar vão pelo caminho dos inimigos; aqui ficam o
// estado, as ordens e a ligação com o de cada jogo.
public sealed partial class CoopPlay
{
    private const string Near = "near";
    private const string Away = "away";

    /// <summary>No lugar de uma ordem: a pessoa daqui o socorreu.</summary>
    private const string Up = "up";

    /// <summary>O gesto com que o conector conta como o aliado está, e o de uma ordem.</summary>
    private const string AllyIs = "ally";
    private const string AllyOrder = "order";

    /// <summary>Como cada um está no jogo do host.</summary>
    private readonly Dictionary<uint, AllyNote> _allyStates = [];
    private uint _lastAlly;

    private bool IsNewAlly(EntityState n) =>
        _game.About.Support.Allies && n.HasTag(EntityTags.Ally) && n.Alive && !n.IsCompanion && !_keys.ContainsKey(n.Id);

    /// <summary>O jogo daqui falou do aliado: no host, como ele está; num convidado, a ordem que a pessoa deu.</summary>
    private Task AllyHappenedAsync(uint key, string action, string text, CancellationToken ct) => (action, IsHost) switch
    {
        (AllyIs, true) => ToAllAsync(new AllyNote(key, text), ct),
        (AllyOrder, false) when text is Near or Away or Up => ToHostAsync(new AllyOrderNote(key, text), ct),
        _ => Task.CompletedTask,
    };

    private Task OrderAllyAsync(AllyOrderNote n, CancellationToken ct) =>
        _enemies.Values.Any(e => e.Key == n.Key && !e.Info.Dead)
            ? DoAsync(new CoopRequest { PuppetAction = new CoopPuppetAction { Key = n.Key, Action = AllyOrder, Hand = n.Order } }, ct)
            : Task.CompletedTask;

    private async Task AllyAsync(AllyNote n, CancellationToken ct)
    {
        var before = StateOf(_allyStates.GetValueOrDefault(n.Key));
        _allyStates[n.Key] = n;
        if (!IsHost && _puppets.Contains(n.Key))
        {
            await TellAllyAsync(n, ct).ConfigureAwait(false);
        }

        var now = StateOf(n);
        var name = IsHost ? _enemies.Values.FirstOrDefault(e => e.Key == n.Key)?.Info.Name : _enemyInfo.GetValueOrDefault(n.Key)?.Name;
        if (now == before || name is not { Length: > 0 })
        {
            return;
        }

        var text = now switch
        {
            "carried" => $"Um inimigo está levando {name}: derrube-o!",
            "down" => $"{name} precisa de ajuda.",
            _ => before == "carried" ? $"{name} está a salvo." : null,
        };
        if (text is not null)
        {
            await SayAsync(text, ct).ConfigureAwait(false);
        }
    }

    private static string StateOf(AllyNote? n) => n?.State.Split(' ')[0] ?? "";

    private Task TellAllyAsync(AllyNote n, CancellationToken ct) => TryAsync(
        "estado do aliado", () => DoAsync(new CoopRequest { PuppetAction = new CoopPuppetAction { Key = n.Key, Action = AllyIs, Hand = n.State } }, ct));

    /// <summary>
    /// Liga o do host ao daqui: o mesmo id ou, se cada jogo dá o seu, o mesmo registro. Se aqui ele não existe (outra área, outro capítulo),
    /// não se cria outro: ele será ligado quando aparecer.
    /// </summary>
    private async Task LinkAllyAsync(EnemyInfo e, Dictionary<string, EntityState> here, CancellationToken ct)
    {
        if (!_game.About.Support.Allies)
        {
            return;
        }

        bool Fits(EntityState n) => n.Alive && n.HasTag(EntityTags.Ally) && !_keys.ContainsKey(n.Id);
        var local = here.TryGetValue(e.Id, out var same) && Fits(same) ? same : here.Values.FirstOrDefault(n => Fits(n) && InfoOf(e.Key, n).Base == e.Base);
        if (local is null)
        {
            return;
        }

        var linked = await TryAsync($"ligar {e.Name}", async () =>
        {
            await DoAsync(new CoopRequest { PuppetBind = new CoopPuppetBind { Key = e.Key, EntityId = local.Id } }, ct).ConfigureAwait(false);
            _puppets.Add(e.Key);
            Map(e.Key, local.Id);
        }).ConfigureAwait(false);
        if (linked)
        {
            await LinkedAsync(e.Key, ct).ConfigureAwait(false);
        }
    }
}
