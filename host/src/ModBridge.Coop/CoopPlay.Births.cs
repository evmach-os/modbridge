using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

// Os corpos que nascem aqui. O jogo leva de décimos a vários segundos para criar um, e a fila não pode esperar por ele: nesse tempo, os golpes
// da pessoa não chegariam ao host, nem a vida dos inimigos chegaria aqui. Um de cada vez.
public sealed partial class CoopPlay
{
    /// <summary>O que o jogo não conseguiu criar só é pedido de novo depois disto: os outros têm a vez deles.</summary>
    private static readonly TimeSpan BirthRest = TimeSpan.FromSeconds(3);

    private readonly Dictionary<uint, DateTimeOffset> _stillborn = [];
    private uint _birth;                                          // o que está nascendo; 0 = nenhum
    private bool _unwanted;                                       // deixou de servir antes de nascer

    /// <summary>Pede um corpo. Com outro nascendo, nada: o próximo ciclo pede de novo.</summary>
    /// <param name="what">O que é, para o log.</param>
    /// <param name="spawn">O pedido.</param>
    /// <param name="born">O que fazer quando ele existir.</param>
    private void Spawn(string what, CoopPuppetSpawn spawn, Func<CancellationToken, Task> born)
    {
        if (_birth != 0 || _stillborn.GetValueOrDefault(spawn.Key) > Now)
        {
            return;
        }

        (_birth, _unwanted) = (spawn.Key, false);
        _ = WaitBirthAsync(what, spawn, born);
    }

    private async Task WaitBirthAsync(string what, CoopPuppetSpawn spawn, Func<CancellationToken, Task> born)
    {
        var reply = Task.Run(() => DoAsync(new CoopRequest { PuppetSpawn = spawn }, _stop.Token), CancellationToken.None);
        await Task.WhenAny(reply).ConfigureAwait(false);
        try
        {
            await _work.Writer.WriteAsync(ct => BornAsync(what, spawn.Key, reply, born, ct), _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Threading.Channels.ChannelClosedException)
        {
            // fim da partida: o jogo volta ao normal inteiro
        }
    }

    private async Task BornAsync(string what, uint key, Task<CommandReply> reply, Func<CancellationToken, Task> born, CancellationToken ct)
    {
        _birth = 0;
        var made = await TryAsync(what, async () =>
        {
            var id = Text((await reply.ConfigureAwait(false)).Data, "entity_id");
            if (id.Length == 0)
            {
                throw new ModBridgeException("o jogo criou o boneco sem dizer qual é");
            }

            _puppets.Add(key);
            Map(key, id);
        }).ConfigureAwait(false);
        if (!made)
        {
            _stillborn[key] = Now + BirthRest;
        }
        else if (_unwanted)
        {
            await RemovePuppetAsync(key, ct).ConfigureAwait(false);
        }
        else
        {
            _stillborn.Remove(key);
            await TryAsync(what, () => born(ct)).ConfigureAwait(false);
        }

        // O próximo não espera o ciclo.
        await PuppetsAsync(ct).ConfigureAwait(false);
        if (!IsHost)
        {
            await LinkEnemiesAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Já não se quer este corpo: se ele está nascendo, some assim que nascer.</summary>
    private void Forgo(uint key) => _unwanted |= key != 0 && _birth == key;
}
