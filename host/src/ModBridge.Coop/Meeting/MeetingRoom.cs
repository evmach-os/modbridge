using Google.Protobuf;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop.Meeting;

/// <summary>O que o encontro usa do bridge.</summary>
public interface IMeetingBridge
{
    /// <summary>O certificado da próxima entrada.</summary>
    Task<string> IdentifyAsync(CancellationToken ct);

    /// <summary>Os servidores que ajudam os dois a se achar.</summary>
    Task ReachAsync(CoopReach reach, CancellationToken ct);

    /// <summary>Quem entra sem perguntar de novo (certificado vazio = ninguém).</summary>
    Task ExpectAsync(uint slot, string fingerprint, CancellationToken ct);

    /// <summary>Entrega um sinal.</summary>
    Task SignalAsync(uint slot, ReadOnlyMemory<byte> data, CancellationToken ct);

    /// <summary>As novidades: sinais que saem, relé perdido e quem está ligado.</summary>
    IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct);
}

/// <summary>O bridge de verdade.</summary>
public sealed class BridgeMeeting(ModBridgeClient client) : IMeetingBridge
{
    /// <inheritdoc/>
    public Task<string> IdentifyAsync(CancellationToken ct) => client.Coop.IdentifyAsync(ct);

    /// <inheritdoc/>
    public Task ReachAsync(CoopReach reach, CancellationToken ct) => client.Coop.ReachAsync(reach, ct);

    /// <inheritdoc/>
    public Task ExpectAsync(uint slot, string fingerprint, CancellationToken ct) => client.Coop.ExpectAsync(slot, fingerprint, ct);

    /// <inheritdoc/>
    public Task SignalAsync(uint slot, ReadOnlyMemory<byte> data, CancellationToken ct) => client.Coop.SignalAsync(slot, data, ct);

    /// <inheritdoc/>
    public IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct) => client.Coop.WatchAsync(ct);
}

/// <summary>
/// A sala deste computador no serviço: leva os sinais, conta quem pediu para entrar e pede o relé. O jogo não passa por aqui, e perder o
/// serviço não derruba quem já está ligado.
/// </summary>
public sealed class MeetingRoom : IAsyncDisposable
{
    private const uint HostSlot = 1;
    private const int Hold = 25;

    /// <summary>O serviço reiniciou: por quanto tempo o convidado insiste.</summary>
    private static readonly TimeSpan GuestPatience = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan KeyPatience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RelayAgain = TimeSpan.FromSeconds(60);

    // O primeiro byte de cada sinal.
    private const byte Key = 1;
    private const byte Sealed = 2;
    private const byte AskKey = 3;

    private readonly MeetingClient _client;
    private readonly IMeetingBridge _bridge;
    private readonly TimeProvider _clock;
    private readonly string _id;
    private readonly string _access;
    private readonly bool _isHost;
    private readonly bool _relayOnly;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _relayGate = new(1, 1);
    private readonly Dictionary<uint, string> _expected = [];
    private readonly HashSet<string> _removed = [];
    private readonly TaskCompletionSource _admitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<byte[]> _key = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile MeetingRoomDto _room;
    private volatile uint[] _connected = [];
    private string? _resume;
    private MeetingRelayDto? _relay;
    private DateTimeOffset _relayAt;
    private long _since;
    private Task _running = Task.CompletedTask;
    private int _closed;

    private MeetingRoom(MeetingClient client, IMeetingBridge bridge, MeetingEntryDto entry, bool isHost, byte[]? key, bool relayOnly, TimeProvider? clock)
    {
        (_client, _bridge, _isHost, _relayOnly, _clock) = (client, bridge, isHost, relayOnly, clock ?? TimeProvider.System);
        (_id, _access, _room) = (entry.Sala.Id, entry.Acesso, entry.Sala);
        if (key is not null)
        {
            _key.SetResult(key);
        }
    }

    /// <summary>Alguém pediu para entrar, entrou ou saiu.</summary>
    public event Action? Changed;

    /// <summary>Para o log: em que passo está. Nunca nomes, endereços ou credenciais.</summary>
    public event Action<string>? Log;

    /// <summary>Por que a sala do serviço acabou; nulo = está viva.</summary>
    public string? Ended { get; private set; }

    /// <summary>Foi o host que tirou a pessoa daqui, e não o serviço que falhou.</summary>
    public bool Removed { get; private set; }

    /// <summary>O serviço disse que não há relé: só a ligação direta serve.</summary>
    public bool NoRelay { get; private set; }

    /// <summary>Quantos o host já aceitou por esta sala.</summary>
    public int Admitted => (_room.Pessoas ?? []).Count(p => p is { Estado: "aprovado", Vaga: > HostSlot });

    /// <summary>Quem espera a resposta do host.</summary>
    public IReadOnlyList<MeetingPersonDto> Pending => [.. (_room.Pessoas ?? []).Where(p => p.Estado == "pendente")];

    /// <summary>Host: publica a sala que já está aberta no bridge.</summary>
    public static async Task<MeetingRoom> HostAsync(
        MeetingClient client, IMeetingBridge bridge, CoopRoom room, string game, string name, bool friendsEnter, bool relayOnly, CancellationToken ct, TimeProvider? clock = null)
    {
        var entry = await client.OpenAsync(game, room.MaxPlayers, name, room.Fingerprint, friendsEnter, ct).ConfigureAwait(false);
        var meeting = new MeetingRoom(client, bridge, entry, true, room.Key.ToByteArray(), relayOnly, clock);
        await bridge.ReachAsync(meeting.Reach(), ct).ConfigureAwait(false);
        meeting.Start();
        return meeting;
    }

    /// <summary>Convidado: pede para entrar. Depois, <see cref="AdmittedAsync"/>.</summary>
    public static async Task<MeetingRoom> AskAsync(
        MeetingClient client, IMeetingBridge bridge, InviteLink link, string name, bool relayOnly, CancellationToken ct, TimeProvider? clock = null)
    {
        var fingerprint = await bridge.IdentifyAsync(ct).ConfigureAwait(false);
        var entry = await client.AskAsync(link.Code, name, fingerprint, ct).ConfigureAwait(false);
        return new MeetingRoom(client, bridge, entry, false, link.Key.Length == 0 ? null : InviteLink.KeyBytes(link.Key), relayOnly, clock);
    }

    /// <summary>Convidado: espera o host aceitar e devolve o que o bridge precisa para achá-lo.</summary>
    public async Task<CoopMeeting> AdmittedAsync(CancellationToken ct)
    {
        Start();
        Log?.Invoke("pedido enviado; esperando quem hospeda aceitar");
        await _admitted.Task.WaitAsync(ct).ConfigureAwait(false);
        Log?.Invoke("o host aceitou; procurando o caminho até ele");
        if (!_key.Task.IsCompleted)
        {
            var until = _clock.GetUtcNow() + KeyPatience;
            while (!_key.Task.IsCompleted && _clock.GetUtcNow() < until)
            {
                await PostAsync(HostSlot, AskKey, default, ct).ConfigureAwait(false);
                await Task.WhenAny(_key.Task, Task.Delay(TimeSpan.FromSeconds(3), ct)).ConfigureAwait(false);
            }
        }

        if (!_key.Task.IsCompletedSuccessfully || _room.MinhaVaga is not { } slot)
        {
            throw new MeetingException("", "O host não respondeu.");
        }

        await FetchRelayAsync(ct).ConfigureAwait(false);
        return new CoopMeeting { Slot = slot, Key = ByteString.CopyFrom(await _key.Task.ConfigureAwait(false)), Reach = Reach() };
    }

    /// <summary>Host: um link novo para mandar.</summary>
    /// <param name="version">A versão deste ModBridge, para quem recebe baixar a mesma.</param>
    /// <param name="game">O jogo, no ModBridge.</param>
    /// <param name="gameVersion">A versão dele; vazia = ainda não se sabe.</param>
    /// <param name="ct">Cancela.</param>
    public async Task<string> LinkAsync(string version, string game, string gameVersion, CancellationToken ct)
    {
        var link = await _client.LinkAsync(_id, _access, ct).ConfigureAwait(false);
        return InviteLink.ToShare(link.Url, await _key.Task.ConfigureAwait(false), version, game, gameVersion);
    }

    /// <summary>Host: responde a quem pediu.</summary>
    public async Task ApproveAsync(string person, bool accept, CancellationToken ct) =>
        await SyncAsync(await _client.ApproveAsync(_id, _access, person, accept, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    /// <summary>Host: tira quem está numa vaga (o bridge já o desligou).</summary>
    public async Task RemoveAsync(uint slot, CancellationToken ct)
    {
        if (_room.Pessoas?.FirstOrDefault(p => p.Vaga == slot) is { } person && slot != HostSlot)
        {
            lock (_removed)
            {
                _removed.Add(person.PessoaId);
            }

            await _client.RemoveAsync(_id, _access, person.PessoaId, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Sai; no host, a sala do serviço acaba e os links deixam de valer.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _running.ConfigureAwait(false);
        if (Ended is null)
        {
            try
            {
                using var late = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await (_isHost ? _client.CloseAsync(_id, _access, late.Token) : _client.RemoveAsync(_id, _access, _room.MinhaPessoaId, late.Token)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is MeetingException or OperationCanceledException)
            {
                // ela vence sozinha em um minuto
            }
        }

        _stop.Dispose();
    }

    private void Start() => _running = Task.WhenAll(Task.Run(HearAsync), Task.Run(TellAsync));

    // ------------------------------------------------------------ o que vem do serviço

    private async Task HearAsync()
    {
        var ct = _stop.Token;
        var fails = 0;
        DateTimeOffset? missing = null;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                var news = await _client.NewsAsync(_id, _access, _since, Hold, ct).ConfigureAwait(false);
                (_resume, fails) = (news.Retomada ?? _resume, 0);
                if (missing is not null)
                {
                    (missing, _relay) = (null, null); // o serviço reiniciou: o bilhete de antes morreu
                    Log?.Invoke("a sala voltou no serviço");
                }

                if (news.Sala is { } room)
                {
                    await SyncAsync(room, ct).ConfigureAwait(false);
                }

                foreach (var signal in news.Sinais ?? [])
                {
                    await SignalAsync(signal, ct).ConfigureAwait(false);
                }

                _since = news.Versao;
                if (news.Fim is { Length: > 0 } end)
                {
                    Removed = end == "removido";
                    End(MeetingErrors.End(end));
                    return;
                }

                await RelayDueAsync(ct).ConfigureAwait(false);
                Changed?.Invoke();
                continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (MeetingException ex) when (ex.Code == MeetingErrors.NotFound)
            {
                missing ??= _clock.GetUtcNow();
                var back = _isHost ? await ResumeAsync(ct).ConfigureAwait(false) : _clock.GetUtcNow() - missing < GuestPatience;
                if (!back)
                {
                    End("A sala não existe mais no serviço de convites.");
                    return;
                }

                wait = TimeSpan.FromSeconds(2);
            }
            catch (MeetingException ex)
            {
                Log?.Invoke($"o serviço de convites falhou ({(ex.Code.Length == 0 ? "sem resposta" : ex.Code)}); tentando de novo");
                wait = ex.Wait ?? Backoff(++fails);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"serviço de convites: {ex.GetType().Name}");
                wait = Backoff(++fails);
            }

            if (!await PauseAsync(wait, ct).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    private static TimeSpan Backoff(int fails) => TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(fails, 5)));

    private static async Task<bool> PauseAsync(TimeSpan wait, CancellationToken ct)
    {
        try
        {
            await Task.Delay(wait, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    // Falso = não volta mais.
    private async Task<bool> ResumeAsync(CancellationToken ct)
    {
        if (_resume is not { } resume)
        {
            return false;
        }

        try
        {
            await _client.ResumeAsync(_access, resume, ct).ConfigureAwait(false);
            return true;
        }
        catch (MeetingException ex)
        {
            return ex.Code != MeetingErrors.NotFound;
        }
        catch (OperationCanceledException)
        {
            return true; // saindo
        }
    }

    private void End(string why)
    {
        Ended = why;
        Log?.Invoke($"a sala acabou no serviço: {why}");
        var over = new MeetingException(MeetingErrors.NotFound, why);
        _admitted.TrySetException(over);
        _ = _admitted.Task.Exception; // pode não haver ninguém esperando
        Changed?.Invoke();
    }

    private async Task SyncAsync(MeetingRoomDto room, CancellationToken ct)
    {
        _room = room;
        if (!_isHost)
        {
            if (room is { MeuEstado: "aprovado", MinhaVaga: not null })
            {
                _admitted.TrySetResult();
            }

            return;
        }

        List<(uint Slot, string Print)> todo = [];
        lock (_removed)
        {
            var approved = (room.Pessoas ?? []).Where(p => p is { Estado: "aprovado", Vaga: > HostSlot, Impressao.Length: > 0 } && !_removed.Contains(p.PessoaId))
                .ToDictionary(p => p.Vaga!.Value, p => p.Impressao!);
            todo.AddRange(approved.Where(a => _expected.GetValueOrDefault(a.Key) != a.Value).Select(a => (a.Key, a.Value)));

            // Sumiu do serviço mas continua ligado: é o serviço que falhou para ele, e o jogo segue.
            todo.AddRange(_expected.Keys.Where(s => !approved.ContainsKey(s) && !_connected.Contains(s)).Select(s => (s, "")));
            foreach (var (slot, print) in todo)
            {
                _ = print.Length == 0 ? _expected.Remove(slot) : (_expected[slot] = print) == print;
            }
        }

        foreach (var (slot, print) in todo)
        {
            await _bridge.ExpectAsync(slot, print, ct).ConfigureAwait(false);
        }
    }

    private async Task SignalAsync(MeetingSignalDto signal, CancellationToken ct)
    {
        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(signal.Dados);
        }
        catch (FormatException)
        {
            return;
        }

        switch (raw)
        {
            case [Sealed, ..]:
                await _bridge.SignalAsync(signal.De, raw.AsMemory(1), ct).ConfigureAwait(false);
                break;
            case [Key, ..] when !_isHost && signal.De == HostSlot && raw.Length == 17:
                _key.TrySetResult(raw[1..]);
                break;
            case [AskKey] when _isHost:
                // Convite direto: ela passa pelo serviço, que então teria como abrir os sinais. Pelo link, nunca passa.
                await PostAsync(signal.De, Key, await _key.Task.ConfigureAwait(false), ct).ConfigureAwait(false);
                break;
        }
    }

    // ------------------------------------------------------------ o que vem do bridge

    private async Task TellAsync()
    {
        var ct = _stop.Token;
        do
        {
            try
            {
                await foreach (var update in _bridge.WatchAsync(ct).ConfigureAwait(false))
                {
                    switch (update.UpdateCase)
                    {
                        case CoopUpdate.UpdateOneofCase.Signal:
                            await PostAsync(update.Signal.Slot, Sealed, update.Signal.Data.Memory, ct).ConfigureAwait(false);
                            break;
                        case CoopUpdate.UpdateOneofCase.RelayLost:
                            _relay = null;
                            await RelayDueAsync(ct).ConfigureAwait(false);
                            break;
                        case CoopUpdate.UpdateOneofCase.Room:
                            _connected = [.. update.Room.Peers.Where(p => p.Slot != 0 && p.Ready).Select(p => p.Slot)];
                            break;
                    }
                }
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (ModBridgeException ex)
            {
                Log?.Invoke($"novidades do bridge: {ex.GetType().Name}");
            }
        }
        while (await PauseAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false));
    }

    // Perdeu-se: o bridge repete até o outro lado confirmar.
    private async Task PostAsync(uint slot, byte kind, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        try
        {
            await _client.SignalAsync(_id, _access, slot, Convert.ToBase64String([kind, .. data.Span]), ct).ConfigureAwait(false);
        }
        catch (MeetingException ex)
        {
            Log?.Invoke($"sinal não saiu ({(ex.Code.Length == 0 ? "sem resposta" : ex.Code)})");
        }
    }

    // ------------------------------------------------------------ o relé

    private CoopReach Reach()
    {
        var reach = new CoopReach { RelayOnly = _relayOnly };
        reach.Stun.AddRange(_room.Stun ?? []);
        if (_relay is { } relay)
        {
            reach.Relay = new CoopRelay { Ticket = ByteString.FromBase64(relay.Bilhete), Key = ByteString.FromBase64(relay.Chave) };
            reach.Relay.Addresses.AddRange(relay.Enderecos);
        }

        return reach;
    }

    // Só com alguém aprovado: antes disso o serviço não dá bilhete.
    private async Task RelayDueAsync(CancellationToken ct)
    {
        var ready = _isHost ? (_room.Pessoas ?? []).Any(p => p is { Estado: "aprovado", Vaga: > HostSlot }) : _admitted.Task.IsCompletedSuccessfully;
        if (ready && _relay is null && await FetchRelayAsync(ct).ConfigureAwait(false))
        {
            try
            {
                await _bridge.ReachAsync(Reach(), ct).ConfigureAwait(false);
            }
            catch (ModBridgeException)
            {
                // o convidado ainda não começou a entrar: o bilhete vai junto com o pedido
            }
        }
    }

    // Verdadeiro = há um bilhete novo.
    private async Task<bool> FetchRelayAsync(CancellationToken ct)
    {
        await _relayGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_relay is not null || _clock.GetUtcNow() < _relayAt)
            {
                return false;
            }

            _relayAt = _clock.GetUtcNow() + TimeSpan.FromSeconds(5);
            _relay = await _client.RelayAsync(_id, _access, ct).ConfigureAwait(false);
            NoRelay = false;
            Log?.Invoke("o servidor de passagem está pronto");
            return true;
        }
        catch (MeetingException ex)
        {
            NoRelay = ex.Code == MeetingErrors.NoRelay;
            _relayAt = _clock.GetUtcNow() + (NoRelay ? RelayAgain : TimeSpan.FromSeconds(5));
            Log?.Invoke(NoRelay ? "sem servidor de passagem: só a ligação direta serve" : "o servidor de passagem não respondeu");
            return false;
        }
        finally
        {
            _relayGate.Release();
        }
    }
}
