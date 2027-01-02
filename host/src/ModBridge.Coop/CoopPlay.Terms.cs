using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>As condições da luta com mais gente (§26.13): a vida dos inimigos e a dificuldade do host. Cada jogo as cumpre no seu mundo.</summary>
public sealed partial class CoopPlay
{
    /// <summary>A dificuldade do host, no nome que o jogo dele deu; vazia = ainda não se sabe.</summary>
    private string _difficulty = "";

    /// <summary>A que a pessoa daqui escolheu.</summary>
    private string _ownDifficulty = "";
    private CoopTerms? _terms;

    /// <summary>Diz ao jogo daqui o que mudou.</summary>
    private async Task TermsAsync(CancellationToken ct)
    {
        var support = _game.About.Support;
        if (!support.FoeHealth && !support.Difficulty && !support.Target)
        {
            return;
        }

        // As regras do convidado são as do host: antes de chegarem, nada muda.
        var known = IsHost || _rulesKnown;
        var players = Math.Max(1, Players.Count());
        var life = support.FoeHealth && known ? players : 1;
        var terms = new CoopTerms
        {
            Target = !known ? CoopTarget.Balanced : _options.Mechanics switch
            {
                FoeMechanics.Simple => CoopTarget.Nearest,
                FoeMechanics.Native => CoopTarget.Game,
                _ => CoopTarget.Balanced,
            },
            Hard = known && _options.Level == FightLevel.Hard,
            Players = (uint)players,
            Difficulty = IsHost || !support.Difficulty ? "" : _difficulty,
        };
        terms.RankHealth.Add(Enum.GetValues<FoeRank>().Select(r => _options.Life(life, r)));
        terms.RankDamage.Add(Enum.GetValues<FoeRank>().Select(r => _options.Damage(known ? players : 1, r)));
        if (!terms.Equals(_terms))
        {
            await DoAsync(new CoopRequest { Terms = terms }, ct).ConfigureAwait(false);
            _terms = terms;
        }
    }

    /// <summary>O jogo daqui contou a dificuldade em que a pessoa escolheu jogar.</summary>
    private async Task OwnDifficultyAsync(string name, CancellationToken ct)
    {
        _ownDifficulty = name = Clean(name);
        if (IsHost && name.Length > 0 && name != _difficulty)
        {
            _difficulty = name;
            await ToAllAsync(new DifficultyNote(name), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Convidado: a do host.</summary>
    private async Task TakeDifficultyAsync(DifficultyNote note, CancellationToken ct)
    {
        var name = Clean(note.Name);
        if (name == _difficulty)
        {
            return;
        }

        _difficulty = name;
        if (_game.About.Support.Difficulty && name.Length > 0 && name != _ownDifficulty)
        {
            await InformAsync("Na sala vale a dificuldade do host. A sua volta quando você sair, e o seu save não muda.", ct).ConfigureAwait(false);
        }
    }
}
