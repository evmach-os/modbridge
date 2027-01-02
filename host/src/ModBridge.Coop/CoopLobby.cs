using System.Threading.Channels;
using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>O jogo daqui, visto pela sala.</summary>
/// <param name="Stage">Onde ele está.</param>
/// <param name="Session">A sessão no bridge (vazia = fechado).</param>
/// <param name="Save">O save carregado (vazio = o jogo não diz).</param>
/// <param name="Needs">O que precisa ser igual nos dois lados (<see cref="CoopRequirements"/>).</param>
/// <param name="About">O jogo, para quem olha o convite.</param>
public sealed record CoopHere(CoopStage Stage, string Session, string Save, IReadOnlyDictionary<string, string> Needs, CoopAbout About);

/// <summary>O que a sala usa do jogo deste computador, aberto ou não.</summary>
public interface ICoopSeat
{
    /// <summary>Como ele está agora.</summary>
    Task<CoopHere> LookAsync(CancellationToken ct);

    /// <summary>Prepara a partida (a cópia dos saves vem antes). Não deu = uma exceção com o motivo em português.</summary>
    Task<CoopPlay> OpenAsync(ICoopLink link, CoopRoom room, CoopOptions options, CancellationToken ct);

    /// <summary>Mostra um aviso no jogo, se ele estiver aberto.</summary>
    Task SayAsync(string text, CancellationToken ct);
}

/// <summary>
/// A sala, do começo ao fim (CONTRACTS §26.11). Existe com ou sem jogo: cada <see cref="CoopPlay"/> é só uma partida dentro dela, que
/// começa quando o personagem daqui e o do host estão no mundo, e acaba quando um dos dois sai dele. Fechar o jogo, voltar ao menu ou
/// trocar de save não derruba a sala.
/// <para>Tudo passa por uma fila só, uma coisa de cada vez.</para>
/// </summary>
public sealed class CoopLobby : IAsyncDisposable
{
    private const int MaxChat = 300;
    private static readonly TimeSpan TryAgain = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AskLasts = TimeSpan.FromSeconds(60);

    /// <summary>Sem saber o que o jogo do host pede, o convidado se apresenta de novo a cada tanto.</summary>
    private static readonly TimeSpan AskAgain = TimeSpan.FromSeconds(3);
    private static readonly string s_chat = CoopWire.TopicOf(typeof(ChatNote));

    private sealed record Friend(CoopStage Stage, uint Run)
    {
        public IReadOnlyDictionary<string, string>? Needs { get; init; }
    }

    private readonly ICoopSeat _seat;
    private readonly ICoopLink _link;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _every;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<Func<CancellationToken, Task>> _work = Channel.CreateUnbounded<Func<CancellationToken, Task>>(new() { SingleReader = true });
    private readonly Dictionary<uint, Friend> _friends = [];          // só no host
    private readonly Dictionary<uint, string> _told = [];             // o que cada um já sabe
    private readonly HashSet<uint> _needsTold = [];
    private readonly Dictionary<uint, (CoopAskView Ask, DateTimeOffset Until)> _asks = [];
    private readonly LinkedList<CoopLineView> _lines = [];
    private CoopRoom _room;
    private CoopHere _here;
    private CoopOptions _options;
    private LobbyNote? _host;                                         // só no convidado
    private IReadOnlyDictionary<string, string>? _hostNeeds;
    private DateTimeOffset? _hostAway;
    private string? _toldHost;
    private DateTimeOffset _toldHostAt;
    private bool _attachDue = true;
    private uint _runs;
    private uint _run;
    private volatile CoopPlay? _play;
    private RunLink? _runLink;
    private string? _problem;
    private DateTimeOffset _tryAt;
    private bool _waiting;
    private int _refreshing;
    private Task _running = Task.CompletedTask;
    private volatile CoopView _view;
    private int _closed;

    /// <param name="seat">O jogo daqui.</param>
    /// <param name="link">A sala, já aberta ou já dentro dela.</param>
    /// <param name="room">O estado dela.</param>
    /// <param name="here">Como está o jogo.</param>
    /// <param name="options">As regras (só valem no host).</param>
    /// <param name="clock">O relógio.</param>
    /// <param name="every">De quanto em quanto tempo olhar o jogo.</param>
    public CoopLobby(ICoopSeat seat, ICoopLink link, CoopRoom room, CoopHere here, CoopOptions options, TimeProvider? clock = null, TimeSpan? every = null)
    {
        (_seat, _link, _room, _here, _options) = (seat, link, room, here, options.Clean());
        (_clock, _every) = (clock ?? TimeProvider.System, every ?? TimeSpan.FromSeconds(1));
        IsHost = room.Role == CoopRole.Host;
        Self = room.SelfPeer;
        _view = BuildView();
    }

    /// <summary>A tela precisa se redesenhar.</summary>
    public event Action? Changed;

    /// <summary>A sala acabou, com o motivo.</summary>
    public event Action<string>? Closed;

    /// <summary>Algo para o log (nunca conversa nem convite).</summary>
    public event Action<string>? Log;

    /// <summary>O que a partida fez, para o arquivo de registro (<see cref="CoopPlay.Trace"/>).</summary>
    public event Action<string>? Trace;

    /// <summary>Este computador manda nas regras.</summary>
    public bool IsHost { get; }

    /// <summary>O número deste computador na sala.</summary>
    public uint Self { get; }

    /// <summary>O estado para a tela.</summary>
    public CoopView View => _view;

    /// <summary>A partida de agora; nulo = nenhuma.</summary>
    public CoopPlay? Play => _play;

    private DateTimeOffset Now => _clock.GetUtcNow();

    private IEnumerable<uint> Others => _room.Peers.Where(p => p.Id != Self && p.Ready).Select(p => p.Id);

    /// <summary>Começa.</summary>
    public void Start()
    {
        Post(DescribeAsync);
        _running = Task.WhenAll(Task.Run(WorkAsync), Task.Run(WatchAsync), Task.Run(LookAsync));
    }

    /// <summary>Sai da sala (no host, encerra para todos) e devolve o jogo ao normal.</summary>
    public async Task LeaveAsync()
    {
        await GoAsync(IsHost ? "Você encerrou a sala." : "Você saiu da sala.").ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await EndAsync("").ConfigureAwait(false);
        await _running.ConfigureAwait(false);
        _stop.Dispose();
    }

    // ------------------------------------------------------------ pedidos da tela

    /// <summary>Fala com a sala.</summary>
    public void Chat(string text) => Post(async ct =>
    {
        var clean = new string([.. (text ?? "").Where(c => !char.IsControl(c)).Take(MaxChat)]).Trim();
        if (clean.Length > 0)
        {
            var (topic, data) = CoopWire.Write(new ChatNote(clean) { From = Self });
            await _link.SendAsync(IsHost ? 0 : CoopKeys.Host, topic, data, ct).ConfigureAwait(false);
            Line(NameOf(Self), clean);
        }
    });

    /// <summary>Responde a quem quer entrar.</summary>
    public Task ApproveAsync(uint peer, bool accept, CancellationToken ct)
    {
        Post(_ =>
        {
            _asks.Remove(peer);
            return Task.CompletedTask;
        });
        return _link.ApproveAsync(peer, accept, ct);
    }

    /// <summary>Tira alguém da sala.</summary>
    public Task KickAsync(uint peer, CancellationToken ct) => _link.KickAsync(peer, ct);

    /// <summary>Muda as regras (só o host).</summary>
    public void SetOptions(CoopOptions options) => Post(async ct =>
    {
        if (IsHost)
        {
            _options = options.Clean();
            _play?.SetOptions(_options);
            await DescribeAsync(ct).ConfigureAwait(false);
        }
    });

    // ------------------------------------------------------------ as filas

    private void Post(Func<CancellationToken, Task> work) => _work.Writer.TryWrite(work);

    private async Task WorkAsync()
    {
        try
        {
            await foreach (var work in _work.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                await TryAsync("sala", async () =>
                {
                    await work(_stop.Token).ConfigureAwait(false);
                    await SettleAsync(_stop.Token).ConfigureAwait(false);
                }).ConfigureAwait(false);
                Refresh();
            }
        }
        catch (OperationCanceledException)
        {
            // fim da sala
        }
    }

    private async Task<bool> TryAsync(string what, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (_stop.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"{what}: {ex.Message}");
            return false;
        }
    }

    private async Task WatchAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await foreach (var update in _link.WatchAsync(_stop.Token).ConfigureAwait(false))
                {
                    if (update.UpdateCase == CoopUpdate.UpdateOneofCase.Closed)
                    {
                        _ = Task.Run(() => EndAsync(update.Closed.Reason));
                        return;
                    }

                    Post(ct => UpdateAsync(update, ct));
                }
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not ModBridgeUnavailableException)
            {
                // Novidades perdidas: recomeça e diz tudo de novo, para os jogos não se desencontrarem.
                Log?.Invoke($"novidades da sala: {ex.Message}");
                Post(_ =>
                {
                    Forget();
                    _runLink?.Restart(ex);
                    return Task.CompletedTask;
                });
                await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
                continue;
            }
            catch (ModBridgeUnavailableException)
            {
                // cai no fim da sala, abaixo
            }

            _ = Task.Run(() => EndAsync("a ligação com o ModBridge caiu"));
            return;
        }
    }

    private async Task LookAsync()
    {
        using var timer = new PeriodicTimer(_every);
        try
        {
            do
            {
                CoopHere? here = null;
                await TryAsync("olhar o jogo", async () => here = await _seat.LookAsync(_stop.Token).ConfigureAwait(false)).ConfigureAwait(false);
                if (here is not null)
                {
                    var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    Post(async ct =>
                    {
                        try
                        {
                            await HereAsync(here, ct).ConfigureAwait(false);
                        }
                        finally
                        {
                            done.TrySetResult();
                        }
                    });
                    await done.Task.WaitAsync(_stop.Token).ConfigureAwait(false);
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // fim da sala
        }
    }

    private async Task GoAsync(string reason)
    {
        await TryAsync("sair da sala", async () =>
        {
            using var late = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _link.LeaveAsync(late.Token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        await EndAsync(reason).ConfigureAwait(false);
    }

    private async Task EndAsync(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _running.ConfigureAwait(false); // o que estava no meio termina antes, e a fila para
        if (Interlocked.Exchange(ref _play, null) is { } play)
        {
            await play.DisposeAsync().ConfigureAwait(false);
        }

        Closed?.Invoke(reason);
    }

    // ------------------------------------------------------------ o que chega

    private async Task UpdateAsync(CoopUpdate update, CancellationToken ct)
    {
        switch (update.UpdateCase)
        {
            case CoopUpdate.UpdateOneofCase.Room when update.Room.Role != CoopRole.None:
                Room(update.Room);
                break;
            case CoopUpdate.UpdateOneofCase.JoinAsked:
                var asked = update.JoinAsked;
                if (!_asks.ContainsKey(asked.Peer))
                {
                    // Quem hospeda pode estar dentro do jogo, sem ver a janela.
                    await TryAsync("aviso no jogo", () => _seat.SayAsync($"{asked.Name} quer entrar na sala. Responda no ModBridge.", ct)).ConfigureAwait(false);
                }

                _asks[asked.Peer] = (new CoopAskView(asked.Peer, asked.Name, asked.Address), Now + AskLasts);
                break;
            case CoopUpdate.UpdateOneofCase.Message:
                await MessageAsync(update, ct).ConfigureAwait(false);
                break;
        }
    }

    private void Room(CoopRoom room)
    {
        var before = _room;
        _room = room;
        if (_play is null)
        {
            // Com uma partida aberta, é ela que conta.
            var (was, now) = (before.Peers.ToDictionary(p => p.Id, p => p.Name), room.Peers.Select(p => p.Id).ToHashSet());
            foreach (var peer in room.Peers.Where(p => p.Id != Self && !was.ContainsKey(p.Id)))
            {
                Line("", $"{peer.Name} está na sala.");
            }

            foreach (var gone in was.Where(p => !now.Contains(p.Key)))
            {
                Line("", $"{gone.Value} saiu da sala.");
            }
        }

        // Quem caiu e voltou pode ter perdido o que se disse.
        var here = Others.ToHashSet();
        if (!IsHost && !here.Contains(CoopKeys.Host))
        {
            Forget();
        }

        foreach (var peer in _told.Keys.Where(p => !here.Contains(p)).ToList())
        {
            _told.Remove(peer);
            _needsTold.Remove(peer);
        }

        foreach (var peer in _friends.Keys.Where(f => room.Peers.All(p => p.Id != f)).ToList())
        {
            _friends.Remove(peer);
        }
    }

    private void Forget()
    {
        _toldHost = null;
        _told.Clear();
        _needsTold.Clear();
    }

    private async Task MessageAsync(CoopUpdate update, CancellationToken ct)
    {
        var m = update.Message;
        var note = m.Topic == CoopWire.Voice ? null : CoopWire.Read(m.Topic, m.Data.Span, IsHost ? m.Peer : null);
        switch (note)
        {
            case ChatNote n:
                await ChatAsync(n, ct).ConfigureAwait(false);
                break;
            case StageNote n when IsHost:
                var known = _friends.GetValueOrDefault(n.From)?.Needs;
                _friends[n.From] = new Friend(Enum.IsDefined(n.Stage) ? n.Stage : CoopStage.Closed, n.Run) { Needs = n.Needs ?? known };
                if (n.Needs is not null)
                {
                    // Quem se apresenta começou a escutar agora: o que se disse antes pode ter se perdido no caminho.
                    _told.Remove(n.From);
                    _needsTold.Remove(n.From);
                }

                break;
            case LobbyNote n when !IsHost && n.Peers is not null:
                _hostNeeds = n.Needs ?? _hostNeeds;
                if (_host is { Run: not 0 } && n.Run == 0)
                {
                    await SayAsync($"{NameOf(CoopKeys.Host)} saiu do jogo. A sala continua: jogue normalmente, e você volta ao mundo dele sozinho.", ct).ConfigureAwait(false);
                    _hostAway = Now;
                }

                _hostAway = n.Run == 0 ? _hostAway : null;
                (_host, _options) = (n, (n.Options ?? new CoopOptions()).Clean());
                break;
            case StageNote or LobbyNote:
                break;
            default:
                if (!IsHost || InRun(m.Peer))
                {
                    _runLink?.Push(update);
                }

                break;
        }
    }

    private async Task ChatAsync(ChatNote n, CancellationToken ct)
    {
        var text = new string([.. (n.Text ?? "").Where(c => !char.IsControl(c)).Take(MaxChat)]).Trim();
        if (text.Length == 0)
        {
            return;
        }

        Line(NameOf(n.From), text);
        if (IsHost)
        {
            var (topic, data) = CoopWire.Write(n with { Text = text });
            foreach (var peer in Others.Where(p => p != n.From).ToList())
            {
                await TryAsync("conversa", () => _link.SendAsync(peer, topic, data, ct)).ConfigureAwait(false);
            }
        }

        await TryAsync("conversa no jogo", () => _seat.SayAsync($"{NameOf(n.From)}: {text}", ct)).ConfigureAwait(false);
    }

    private async Task HereAsync(CoopHere here, CancellationToken ct)
    {
        var before = _here;
        _here = here;
        if (before.Session != here.Session || !Same(before.Needs, here.Needs))
        {
            _attachDue = true;
            _toldHost = null;
            _needsTold.Clear();
            _told.Clear();
        }

        // O bridge também solta a sessão sozinho, quando o jogo fecha.
        if (_attachDue || _room.Session != here.Session)
        {
            _attachDue = !await TryAsync("ligar o jogo à sala", () => _link.AttachAsync(here.Session, here.Needs, ct)).ConfigureAwait(false);
        }

        if (before.About != here.About)
        {
            await DescribeAsync(ct).ConfigureAwait(false);
        }

        if (_play is not null && (before.Session != here.Session || (before.Save.Length > 0 && here.Save.Length > 0 && before.Save != here.Save)))
        {
            await StopAsync(ct).ConfigureAwait(false); // outro save: outra partida
        }

        foreach (var old in _asks.Where(a => a.Value.Until < Now).Select(a => a.Key).ToList())
        {
            _asks.Remove(old);
        }

        if (_hostAway is { } since && Now - since > StageRules.HostPatience)
        {
            _ = Task.Run(() => GoAsync($"{NameOf(CoopKeys.Host)} ficou muito tempo fora do jogo."), CancellationToken.None);
        }
    }

    private static bool Same(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var v) && v == x.Value);

    // ------------------------------------------------------------ a partida

    /// <summary>O jogo de quem hospeda, como ele disse; nulo = é este computador, ou ainda não se sabe.</summary>
    public string? HostGame => IsHost ? null : _hostNeeds?.GetValueOrDefault(CoopRequirements.Game);

    private uint RunNow => IsHost ? _run : _host?.Run ?? 0;

    /// <summary>Por que este amigo (ou, no convidado, você) não pode entrar na partida; nulo = pode.</summary>
    private string? Conflict(IReadOnlyDictionary<string, string>? host, IReadOnlyDictionary<string, string>? guest) =>
        host is null || guest is null || CoopRequirements.Differences(host, guest) is not { Count: > 0 } list ? null : $"Os dois jogos precisam estar iguais. Diferente: {string.Join("; ", list)}";

    // Um convidado só conta depois de dizer que entrou nesta partida: o que ele mandou na anterior não serve.
    private bool InRun(uint peer) => _run != 0 && _friends.GetValueOrDefault(peer) is { } f && f.Run == _run && StageRules.Plays(f.Stage) && Conflict(_here.Needs, f.Needs) is null;

    /// <summary>Depois de cada novidade: começa ou acaba a partida e conta aos outros.</summary>
    private async Task SettleAsync(CancellationToken ct)
    {
        var fits = IsHost || (RunNow != 0 && _hostNeeds is not null && Conflict(_hostNeeds, _here.Needs) is null);
        if (_play is not null && (!StageRules.Plays(_here.Stage) || !fits || (!IsHost && _run != RunNow)))
        {
            await StopAsync(ct).ConfigureAwait(false);
        }

        if (_play is null && fits && _here.Stage == CoopStage.World && Now >= _tryAt)
        {
            await BeginAsync(ct).ConfigureAwait(false);
        }

        var alone = !IsHost && _play is null && _here.Stage == CoopStage.World && RunNow == 0 && _host is not null;
        if (alone && !_waiting && _hostAway is null)
        {
            await SayAsync(StageRules.Missing(false, _here.Stage, HostStage, NameOf(CoopKeys.Host)) ?? "Esperando o host.", ct).ConfigureAwait(false);
        }

        _waiting = alone;
        await TellAsync(ct).ConfigureAwait(false);
        _runLink?.Room(RunRoom());
    }

    private async Task BeginAsync(CancellationToken ct)
    {
        var run = IsHost ? ++_runs : RunNow;
        var link = new RunLink(this);
        CoopPlay? play = null;
        try
        {
            _run = run;
            play = await _seat.OpenAsync(link, RunRoom(), _options, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            (_run, _problem, _tryAt) = (0, ex.Message, Now + TryAgain);
            Log?.Invoke($"entrar na partida: {ex.Message}");
            return;
        }

        play.Changed += PlayChanged;
        play.Log += text => Log?.Invoke(text);
        play.Trace += text => Trace?.Invoke(text);
        (_problem, _runLink) = (null, link);
        _play = play;
        await TellAsync(ct).ConfigureAwait(false); // antes do primeiro pedido da partida
        link.Room(RunRoom());
        play.Start();
    }

    private async Task StopAsync(CancellationToken ct)
    {
        var play = _play;
        (_run, _play, _runLink) = (0, null, null);
        await TellAsync(ct).ConfigureAwait(false);
        if (play is not null)
        {
            foreach (var line in play.View.Lines.Where(l => l.Who.Length == 0))
            {
                Keep(line);
            }

            await play.DisposeAsync().ConfigureAwait(false);
        }
    }

    // A sala como a partida a vê: só quem está nela.
    private CoopRoom RunRoom()
    {
        var room = _room.Clone();
        foreach (var peer in _room.Peers.Where(p => p.Id != Self && !(IsHost ? InRun(p.Id) : _host?.Peers.GetValueOrDefault(p.Id)?.Playing == true)))
        {
            room.Peers.Remove(peer);
        }

        return room;
    }

    // ------------------------------------------------------------ contar aos outros

    private CoopStage HostStage => _host?.Peers.GetValueOrDefault(CoopKeys.Host)?.Stage ?? CoopStage.Closed;

    private Dictionary<uint, LobbyPeer> Everyone() => _room.Peers.ToDictionary(p => p.Id, p => p.Id == Self
        ? new LobbyPeer(_here.Stage, _run != 0)
        : _friends.GetValueOrDefault(p.Id) is { } f ? new LobbyPeer(f.Stage, InRun(p.Id), Conflict(_here.Needs, f.Needs)) : new LobbyPeer(CoopStage.Closed, false));

    private async Task TellAsync(CancellationToken ct)
    {
        if (!IsHost)
        {
            if (_hostNeeds is null && Now - _toldHostAt >= AskAgain)
            {
                _toldHost = null;
            }

            var stage = new StageNote(_here.Stage, _run) { From = Self };
            var text = stage.ToString();
            if (text != _toldHost && Others.Contains(CoopKeys.Host))
            {
                _toldHostAt = Now;
                var (topic, data) = CoopWire.Write(_toldHost is null ? stage with { Needs = _here.Needs } : stage);
                _toldHost = await TryAsync("avisar o host", () => _link.SendAsync(CoopKeys.Host, topic, data, ct)).ConfigureAwait(false) ? text : null;
            }

            return;
        }

        var note = new LobbyNote(_run, Everyone(), _options) { From = Self };
        var plain = CoopWire.Write(note);
        var signature = Convert.ToBase64String(plain.Data);
        foreach (var peer in Others.Where(p => _told.GetValueOrDefault(p) != signature).ToList())
        {
            var (topic, data) = _needsTold.Contains(peer) ? plain : CoopWire.Write(note with { Needs = _here.Needs });
            if (await TryAsync("avisar a sala", () => _link.SendAsync(peer, topic, data, ct)).ConfigureAwait(false))
            {
                _told[peer] = signature;
                _needsTold.Add(peer);
            }
        }
    }

    // Quem ainda não entrou vê as regras pelo convite. Com a partida aberta, é ela que as conta.
    private Task DescribeAsync(CancellationToken ct) => IsHost && _play is null
        ? TryAsync("regras no convite", () => _link.DescribeAsync(CoopRoomCard.Write(_options, _here.About), ct))
        : Task.CompletedTask;

    // ------------------------------------------------------------ a tela

    private string NameOf(uint peer) => _room.Peers.FirstOrDefault(p => p.Id == peer)?.Name is { Length: > 0 } name ? name : $"Jogador {peer}";

    private Task SayAsync(string text, CancellationToken ct)
    {
        Line("", text);
        return TryAsync("aviso no jogo", () => _seat.SayAsync(text, ct));
    }

    private void Line(string who, string text) => Keep(new CoopLineView(who, text, Now));

    private void Keep(CoopLineView line)
    {
        _lines.AddLast(line);
        while (_lines.Count > 100)
        {
            _lines.RemoveFirst();
        }
    }

    private void PlayChanged()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 0)
        {
            Post(_ =>
            {
                Interlocked.Exchange(ref _refreshing, 0);
                return Task.CompletedTask; // a fila redesenha depois de cada coisa
            });
        }
    }

    private void Refresh()
    {
        _view = BuildView();
        Changed?.Invoke();
    }

    private CoopView BuildView()
    {
        var play = _play?.View;
        var peers = IsHost ? Everyone() : _host?.Peers;
        var players = _room.Peers.Select(p =>
        {
            var state = peers?.GetValueOrDefault(p.Id) ?? new LobbyPeer(CoopStage.Closed, false);
            var stage = p.Id == Self ? _here.Stage : state.Stage;
            var view = play?.Players.FirstOrDefault(x => x.Id == p.Id)
                ?? new CoopPlayerView(p.Id, p.Name, p.Self, p.Id == CoopKeys.Host, p.Ready, p.RttMs, p.Loss, 1, false, true, "", "", false);
            return view with { Connected = p.Ready, RttMs = p.RttMs, Loss = p.Loss, Stage = stage, Playing = p.Id == Self ? _run != 0 : state.Playing, Problem = state.Problem, Path = p.Self || p.Path == CoopPath.Unspecified ? "" : p.Path.ToString(), Ipv6 = p.Ipv6 };
        }).ToList();
        var lines = _lines.Concat(play?.Lines.Where(l => l.Who.Length == 0) ?? []).OrderBy(l => l.At).TakeLast(100).ToList();
        var asks = _asks.Values.Select(a => a.Ask).ToList();
        var missing = (IsHost ? null : Conflict(_hostNeeds, _here.Needs)) ?? StageRules.Missing(IsHost, _here.Stage, IsHost ? _here.Stage : HostStage, NameOf(CoopKeys.Host));
        var view = play ?? new CoopView(IsHost, "", 0, players, _options, [], [], [], [], false, IsHost ? "Você é o host." : "O jogo ainda não está ligado ao do host.", null, 0);
        return view with
        {
            Invite = _room.Invite, Port = _room.Port, Players = players, JoinAsks = asks, Lines = lines, MaxPlayers = _room.MaxPlayers,
            Problem = _problem ?? view.Problem, Playing = play is not null, Missing = missing,
        };
    }

    /// <summary>A sala, do jeito que uma partida a vê: só quem está nela, e sair dela não é sair da sala.</summary>
    private sealed class RunLink(CoopLobby lobby) : ICoopLink
    {
        private Channel<CoopUpdate> _in = Channel.CreateUnbounded<CoopUpdate>();
        private CoopRoom _room = new();
        private volatile uint[] _others = [];
        private volatile bool _all;

        public void Push(CoopUpdate update) => Volatile.Read(ref _in).Writer.TryWrite(update);

        public void Room(CoopRoom room)
        {
            _others = [.. room.Peers.Where(p => p.Id != lobby.Self && p.Ready).Select(p => p.Id)];
            _all = lobby.Others.All(_others.Contains);
            if (!room.Equals(_room))
            {
                _room = room;
                Push(new CoopUpdate { Room = room });
            }
        }

        // A partida pede tudo de novo quando a leitura falha.
        public void Restart(Exception why)
        {
            var old = Interlocked.Exchange(ref _in, Channel.CreateUnbounded<CoopUpdate>());
            old.Writer.TryComplete(why);
            Push(new CoopUpdate { Room = _room });
        }

        public IAsyncEnumerable<CoopUpdate> WatchAsync(CancellationToken ct) => Volatile.Read(ref _in).Reader.ReadAllAsync(ct);

        public async Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            if (topic == s_chat)
            {
                // Escrito dentro do jogo: a conversa é da sala inteira.
                if (CoopWire.Read(topic, data.Span) is ChatNote chat)
                {
                    lobby.Chat(chat.Text);
                }

                return;
            }

            if (peer != 0 || _all)
            {
                await lobby._link.SendAsync(peer, topic, data, ct).ConfigureAwait(false);
                return;
            }

            foreach (var other in _others)
            {
                await lobby.TryAsync("mandar", () => lobby._link.SendAsync(other, topic, data, ct)).ConfigureAwait(false);
            }
        }

        public Task ApproveAsync(uint peer, bool accept, CancellationToken ct) => lobby.ApproveAsync(peer, accept, ct);

        public Task KickAsync(uint peer, CancellationToken ct) => lobby.KickAsync(peer, ct);

        public Task DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct) => lobby._link.DescribeAsync(rules, ct);

        public Task LeaveAsync(CancellationToken ct) => Task.CompletedTask;

        public string Gone(uint peer, string name) =>
            lobby._room.Peers.Any(p => p.Id == peer) ? $"{name} saiu do jogo, mas continua na sala." : $"{name} saiu da sala.";
    }
}
