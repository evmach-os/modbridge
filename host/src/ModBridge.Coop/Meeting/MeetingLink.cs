using System.Threading.Channels;
using ModBridge.Protocol.V1;

namespace ModBridge.Coop.Meeting;

/// <summary>
/// A sala do bridge mais a do serviço, para o resto do programa ver uma só: quem pede pelo link aparece como qualquer outro pedido, e tirar
/// alguém o tira das duas.
/// </summary>
public sealed class MeetingLink(ICoopLink inner) : ICoopLink, IAsyncDisposable
{
    /// <summary>O adeus vai pelo caminho que o serviço fecha: espera ele chegar.</summary>
    private static readonly TimeSpan Goodbye = TimeSpan.FromSeconds(1);

    // Longe dos números do bridge, que vão até 8.
    private const uint First = 1000;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, uint> _asks = [];
    private readonly HashSet<string> _answered = [];
    private Channel<CoopUpdate>? _out;
    private CoopRoom _room = new();
    private MeetingRoom? _meeting;

    /// <summary>A sala no serviço; nula = nenhuma.</summary>
    public MeetingRoom? Meeting => _meeting;

    /// <summary>Junta (ou troca) a sala do serviço.</summary>
    public async Task UseAsync(MeetingRoom? meeting)
    {
        if (Interlocked.Exchange(ref _meeting, meeting) is { } old)
        {
            old.Changed -= Ask;
            await old.DisposeAsync().ConfigureAwait(false);
        }

        if (meeting is not null)
        {
            meeting.Changed += Ask;
            Ask();
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<CoopUpdate> WatchAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var channel = Channel.CreateUnbounded<CoopUpdate>();
        _out = channel;
        var pump = Task.Run(
            async () =>
            {
                try
                {
                    await foreach (var update in inner.WatchAsync(stop.Token).ConfigureAwait(false))
                    {
                        channel.Writer.TryWrite(update);
                    }

                    channel.Writer.TryComplete();
                }
                catch (Exception ex)
                {
                    channel.Writer.TryComplete(ex); // quem lê decide se recomeça
                }
            },
            CancellationToken.None);
        Ask();
        try
        {
            await foreach (var update in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (update.UpdateCase == CoopUpdate.UpdateOneofCase.Room)
                {
                    _room = update.Room;
                }

                yield return update;
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await pump.ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async Task ApproveAsync(uint peer, bool accept, CancellationToken ct)
    {
        string? person;
        lock (_lock)
        {
            person = _asks.FirstOrDefault(a => a.Value == peer).Key;
            if (person is not null)
            {
                _answered.Add(person); // o pedido não volta à tela enquanto a resposta viaja
            }
        }

        if (person is null)
        {
            await inner.ApproveAsync(peer, accept, ct).ConfigureAwait(false);
            return;
        }

        try
        {
            await (_meeting?.ApproveAsync(person, accept, ct) ?? Task.CompletedTask).ConfigureAwait(false);
        }
        catch (MeetingException)
        {
            lock (_lock)
            {
                _answered.Remove(person);
            }

            Ask();
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task KickAsync(uint peer, CancellationToken ct)
    {
        var slot = _room.Peers.FirstOrDefault(p => p.Id == peer)?.Slot ?? 0;
        await inner.KickAsync(peer, ct).ConfigureAwait(false);
        if (slot != 0 && _meeting is { } meeting)
        {
            await Task.Delay(Goodbye, ct).ConfigureAwait(false);
            await meeting.RemoveAsync(slot, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async Task LeaveAsync(CancellationToken ct)
    {
        await inner.LeaveAsync(ct).ConfigureAwait(false);
        await UseAsync(null).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct) => inner.SendAsync(peer, topic, data, ct);

    /// <inheritdoc/>
    public Task DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct) => inner.DescribeAsync(rules, ct);

    /// <inheritdoc/>
    public Task AttachAsync(string session, IReadOnlyDictionary<string, string> needs, CancellationToken ct) => inner.AttachAsync(session, needs, ct);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await UseAsync(null).ConfigureAwait(false);

    // Repetido a cada novidade: a sala esquece um pedido que ninguém renova.
    private void Ask()
    {
        if (_out is not { } channel || _meeting is not { } meeting)
        {
            return;
        }

        if (meeting.Removed)
        {
            channel.Writer.TryWrite(new CoopUpdate { Closed = new CoopClosed { Reason = meeting.Ended } });
            return;
        }

        lock (_lock)
        {
            foreach (var person in meeting.Pending.Where(p => !_answered.Contains(p.PessoaId)))
            {
                if (!_asks.TryGetValue(person.PessoaId, out var peer))
                {
                    _asks[person.PessoaId] = peer = First + (uint)_asks.Count;
                }

                var who = person.Conta is { } account ? $"com conta: {account.Nome}" : "convidado sem conta";
                channel.Writer.TryWrite(new CoopUpdate { JoinAsked = new CoopJoinAsked { Peer = peer, Name = person.Nome, Address = who } });
            }
        }
    }
}
