using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// Quem hospeda leva a sala de volta a um capítulo. O jogo daqui diz a quais dá para voltar e volta primeiro; quando ele chega lá, o capítulo
// é uma marca nova da história, e os amigos vão atrás por ela, como quando a sala avança.
public sealed partial class CoopPlay
{
    private IReadOnlyList<CoopReturn> _returns = [];

    /// <summary>Volta a sala inteira a este capítulo (só o host). O que não der certo aparece nos avisos.</summary>
    /// <param name="key">Ver <see cref="CoopReturn.Key"/>.</param>
    public void GoBack(string key) => Post(ct => GoBackAsync(key, ct));

    private async Task GoBackAsync(string key, CancellationToken ct)
    {
        if (!IsHost || _returns.FirstOrDefault(r => r.Key == key) is not { } to)
        {
            return;
        }

        if (!_shareMilestones)
        {
            await SayAsync("Para a sala voltar com você, ligue antes a opção de dividir a história.", ct).ConfigureAwait(false);
            return;
        }

        // Voltar muda o save: antes, a mesma cópia que se faz para o progresso dos amigos.
        if (!await SameSaveAsync(ct).ConfigureAwait(false) || !await CopySaveAsync(ct).ConfigureAwait(false))
        {
            await SayAsync($"Não voltei ao {to.Name}: {_progressProblem ?? "a cópia do seu save ainda não foi feita. Tente de novo daqui a pouco."}", ct).ConfigureAwait(false);
            return;
        }

        var apply = new CoopProgressApply();
        apply.Marks.Add(new CoopProgressMark { Key = to.Key, State = 1 });
        var result = CoopProgressResult.Read(await DoAsync(new CoopRequest { ProgressApply = apply }, ct).ConfigureAwait(false));
        await SayAsync(result.Applied.Contains(to.Key)
            ? $"A sala vai voltar ao {to.Name}. Cada um leva o que tem."
            : $"O jogo não pôde voltar ao {to.Name} agora. Tente de novo com a partida aberta, fora de uma cena.", ct).ConfigureAwait(false);
    }
}
