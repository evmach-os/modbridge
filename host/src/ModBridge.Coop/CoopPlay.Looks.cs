using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;

namespace ModBridge.Coop;

/// <summary>A aparência de cada um (§26.6): o host distribui, sem repetir, e cada jogo mostra. Só em jogo que oferece aparências.</summary>
public sealed partial class CoopPlay
{
    private readonly Dictionary<uint, string> _shown = []; // a do boneco que está no jogo
    private IReadOnlyDictionary<uint, string> _looks = new Dictionary<uint, string>();
    private volatile string _avatar;
    private string? _worn;
    private volatile string _body = "";
    private volatile string _skin = "";

    /// <summary>O corpo que a pessoa criou no jogo daqui, como os amigos o recebem; vazio = o jogo não conta.</summary>
    public string Body => _body;

    /// <summary>Aparece para os amigos com este corpo em vez do seu. Vazio = o seu.</summary>
    /// <param name="body">Um texto de <see cref="Body"/>, deste jogo.</param>
    public void UseSkin(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        _skin = Fine(body);
    }

    private string BodyToShow => _skin.Length > 0 ? _skin : _body;

    /// <summary>O corpo do boneco de um jogador (o de uma companheira vem na forma dela).</summary>
    private string BodyOf(uint key) => key == CoopKeys.Player(CoopKeys.PeerOf(key)) ? Fine(_profiles.GetValueOrDefault(CoopKeys.PeerOf(key))?.Body) : "";

    /// <summary>Só letras, algarismos e uns sinais, até 4096: o resto é do jogo, que confere de novo.</summary>
    private static string Fine(string? body) =>
        body is { Length: > 0 and <= 4096 } && body.All(c => char.IsAsciiLetterOrDigit(c) || "+/=-_.:,".Contains(c, StringComparison.Ordinal)) ? body : "";

    /// <summary>O amigo trocou de roupa: o mesmo boneco, com o corpo novo.</summary>
    private async Task DressAsync(uint peer, CancellationToken ct)
    {
        var key = CoopKeys.Player(peer);
        if (_puppets.Contains(key) && BodyOf(key) is { Length: > 0 } body)
        {
            await TryAsync("roupa do amigo", () => DoAsync(new CoopRequest { PuppetEquip = new CoopPuppetEquip { Key = key, Body = body } }, ct)).ConfigureAwait(false);
        }
    }

    /// <summary>As que este jogo oferece; vazio = ele não troca aparência.</summary>
    public IReadOnlyList<CoopLook> Looks => _game.Looks;

    /// <summary>Pede outra aparência. Se alguém já está com ela, o host dá uma livre.</summary>
    /// <param name="look">O id; vazio = tanto faz.</param>
    public void Wear(string look)
    {
        ArgumentNullException.ThrowIfNull(look);
        _avatar = look; // o próximo perfil a leva
    }

    /// <summary>A aparência de um jogador agora; nulo = o host ainda não disse.</summary>
    private string? LookOf(uint peer, string avatar) => _game.Looks.Count == 0 ? avatar : _looks.GetValueOrDefault(peer);

    /// <summary>Host: quem fica com qual. Conta a todos só o que mudou.</summary>
    private async Task ShareLooksAsync(CancellationToken ct)
    {
        if (!IsHost || _game.Looks.Count == 0)
        {
            return;
        }

        var given = LookRules.Share(_game.Looks, _profiles.ToDictionary(p => p.Key, p => p.Value.Avatar));
        if (given.Count != _looks.Count || given.Any(g => _looks.GetValueOrDefault(g.Key) != g.Value))
        {
            _looks = given;
            await ToAllAsync(new LooksNote(given), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Convidado: o que o host decidiu.</summary>
    private void TakeLooks(LooksNote note) =>
        _looks = (note.Looks ?? new Dictionary<uint, string>()).Where(l => l.Value is { Length: <= 64 }).Take(16).ToDictionary(l => l.Key, l => l.Value);

    /// <summary>A de quem joga aqui, no próprio jogo: cada um se vê como os amigos o veem.</summary>
    private async Task WearAsync(CancellationToken ct)
    {
        if (_game.Looks.Count > 0 && _looks.GetValueOrDefault(Self) is { } look && look != _worn)
        {
            await DoAsync(new CoopRequest { Share = new CoopShare { Key = CoopKeys.Player(Self), Every = 1, Appearance = look } }, ct).ConfigureAwait(false);
            _worn = look;
        }
    }

    /// <summary>O boneco com a aparência antiga sai: o próximo passo cria outro.</summary>
    private async Task RefreshLookAsync(uint peer, string? look, CancellationToken ct)
    {
        var key = CoopKeys.Player(peer);
        if ((_puppets.Contains(key) || _birth == key) && _shown.GetValueOrDefault(peer) != look)
        {
            await RemovePuppetAsync(key, ct).ConfigureAwait(false);
        }

        if (look is not null)
        {
            _shown[peer] = look;
        }
    }
}
