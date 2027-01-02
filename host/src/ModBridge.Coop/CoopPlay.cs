using System.Threading.Channels;
using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>
/// Uma partida co-op neste computador, do lado do host ou de um convidado (CONTRACTS §26). O host é o dono da verdade: os
/// convidados mandam pedidos (<see cref="ToHostAsync"/>), ele confere, decide e avisa. O host usa os mesmos pedidos consigo
/// mesmo, então vale a mesma regra para todos.
/// <para>
/// Tudo que mexe no estado passa por uma fila só, uma coisa de cada vez. Poses não passam por aqui (vão de bridge a bridge) nem
/// a voz (fila própria, para não esperar).
/// </para>
/// </summary>
public sealed partial class CoopPlay : IAsyncDisposable
{
    /// <summary>O ritmo das poses de jogadores e de inimigos perto deles.</summary>
    public const uint PoseMs = 20;

    /// <summary>Os outros inimigos: um quadro de pose a cada quatro (80 ms).</summary>
    private const uint FarEvery = 4;

    private static readonly TimeSpan TickTime = TimeSpan.FromMilliseconds(100);

    private readonly ICoopGame _game;
    private readonly ICoopLink _link;
    private readonly CoopSelf _me;
    private volatile bool _allNotices;
    private readonly string? _ledgerPath;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<Func<CancellationToken, Task>> _work = Channel.CreateBounded<Func<CancellationToken, Task>>(
        new BoundedChannelOptions(4096) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    private readonly Channel<(uint Key, byte[] Data, bool Mine)> _voice = Channel.CreateBounded<(uint, byte[], bool)>(
        new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });

    private readonly Dictionary<uint, WhereNote> _where = [];
    private readonly Dictionary<uint, ProfileNote> _profiles = [];
    private readonly Dictionary<uint, EquipNote> _equip = [];
    private readonly Dictionary<uint, string> _entities = [];    // chave → entidade neste jogo
    private readonly Dictionary<string, uint> _keys = [];        // e o contrário
    private readonly HashSet<uint> _puppets = [];                // chaves criadas ou ligadas aqui com puppet_*
    private readonly Dictionary<string, DateTimeOffset> _next = [];
    private readonly LinkedList<CoopLineView> _lines = [];
    private readonly HashSet<uint> _arrived = [];
    private IReadOnlyDictionary<uint, int> _down = new Dictionary<uint, int>();
    private CoopRoom _room;
    private CoopOptions _options;
    private string _playerId = "";
    private string? _companionId;
    private ProfileNote? _sentProfile;
    private WhereNote? _sentWhere;
    private string _place = "";
    private static readonly TimeSpan ProblemShown = TimeSpan.FromSeconds(30);
    // Da ordem de voltar até a tela de carregamento, em que tudo é ligado de novo.
    private static readonly TimeSpan WorldsMeetTime = TimeSpan.FromSeconds(8);

    private string? _problem;
    private string? _passing;                                   // o que o jogo só recusou por estar carregando
    private DateTimeOffset _problemAt;                         // a última vez: o que já passou sai da tela
    private bool _near;
    private HashSet<uint> _risen = [];                         // vivos aqui e mortos no jogo do host, na última olhada
    private readonly HashSet<uint> _fellToo = [];              // mortos no do host que também foram vistos mortos aqui
    private readonly Dictionary<uint, DateTimeOffset> _fallenHere = []; // mortos aqui e vivos no jogo do host, e desde quando
    private DateTimeOffset _worldsMeet;                        // até aqui o mundo do host pode estar recomeçando
    private bool _begun;
    private Task _running = Task.CompletedTask;
    private Task _worker = Task.CompletedTask;
    private volatile CoopView _view;
    private int _closed;

    /// <param name="game">O jogo daqui.</param>
    /// <param name="link">A sala, já aberta ou já dentro dela.</param>
    /// <param name="room">O estado dela.</param>
    /// <param name="me">Você.</param>
    /// <param name="options">As regras (só valem no host).</param>
    /// <param name="ledgerPath">Onde o host guarda o livro do loot deste save (nulo = só na memória).</param>
    /// <param name="clock">O relógio.</param>
    /// <param name="saves">Quem copia o save antes de o progresso dos amigos entrar nele (nulo = ele nunca entra).</param>
    /// <param name="campaignPath">Onde fica o registro das campanhas deste save (<see cref="CampaignFile.PathOf"/>); nulo = acaba com a sala.</param>
    public CoopPlay(
        ICoopGame game, ICoopLink link, CoopRoom room, CoopSelf me, CoopOptions options, string? ledgerPath = null, TimeProvider? clock = null, ICoopSaves? saves = null, string? campaignPath = null)
    {
        (_saves, _shareWorld, _shareMilestones) = (saves, me.ShareWorld, me.ShareMilestones);
        _allNotices = me.AllNotices;
        _avatar = me.Avatar;
        (_game, _link, _room, _me, _options, _ledgerPath, _clock) = (game, link, room, me, game.About.Support.Fit(options), ledgerPath, clock ?? TimeProvider.System);
        IsHost = room.Role == CoopRole.Host;
        Self = room.SelfPeer;
        (_progress, _values, _campaigns) = (new() { IsHost = IsHost }, new() { IsHost = IsHost }, new CampaignFile(campaignPath));
        _topicsOff = [.. me.TopicsOff];
        OpenCampaign();
        _ledger = LootLedger.Load(IsHost && ledgerPath is not null && File.Exists(ledgerPath) ? File.ReadAllText(ledgerPath) : null);
        _view = BuildView();
    }

    /// <summary>A tela precisa se redesenhar.</summary>
    public event Action? Changed;

    /// <summary>A partida acabou, com o motivo.</summary>
    public event Action<string>? Closed;

    /// <summary>Algo para o log (nunca conversa nem convite).</summary>
    public event Action<string>? Log;

    /// <summary>Este computador manda nas regras.</summary>
    public bool IsHost { get; }

    /// <summary>O número deste computador na sala.</summary>
    public uint Self { get; }

    /// <summary>O estado para a tela.</summary>
    public CoopView View => _view;

    private DateTimeOffset Now => _clock.GetUtcNow();

    private IEnumerable<uint> Players => _room.Peers.Where(p => p.Ready).Select(p => p.Id);

    /// <summary>Começa.</summary>
    public void Start()
    {
        if (IsHost)
        {
            Post(DescribeAsync);
        }

        _worker = Task.Run(WorkAsync);
        _running = Task.WhenAll(
            _worker, Task.Run(WatchRoomAsync), Task.Run(WatchGameAsync), Task.Run(TickAsync), Task.Run(VoiceAsync));
    }

    /// <summary>Sai da sala (no host, encerra para todos) e devolve o jogo ao normal.</summary>
    public async Task LeaveAsync()
    {
        try
        {
            using var late = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _link.LeaveAsync(late.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"sair da sala: {ex.Message}");
        }

        await EndAsync(IsHost ? "Você encerrou a sala." : "Você saiu da sala.").ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await EndAsync("").ConfigureAwait(false);
        try
        {
            await _running.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // esperado
        }

        _stop.Dispose();
    }

    // ------------------------------------------------------------ pedidos da tela

    /// <summary>Fala com a sala.</summary>
    public void Chat(string text) => Post(ct => SendChatAsync(text, ct));

    /// <summary>Responde a quem quer entrar.</summary>
    public Task ApproveAsync(uint peer, bool accept, CancellationToken ct)
    {
        Post(_ =>
        {
            _joinAsks.Remove(peer);
            Refresh();
            return Task.CompletedTask;
        });
        return _link.ApproveAsync(peer, accept, ct);
    }

    /// <summary>Tira alguém da sala.</summary>
    public Task KickAsync(uint peer, CancellationToken ct) => _link.KickAsync(peer, ct);

    /// <summary>Vai até o host. O motivo de não poder aparece nos avisos.</summary>
    public void Visit() => Post(AskVisitAsync);

    /// <summary>O host responde a um pedido de visita.</summary>
    public void AnswerVisit(uint peer, bool accept) => Post(ct => AnswerVisitAsync(peer, accept, ct));

    /// <summary>Pega itens de uma oferta (nulo = todos).</summary>
    public void Take(LootRef from, IReadOnlyList<LootItem>? items) => Post(ct => ToHostAsync(new TakeNote(from, items), ct));

    /// <summary>Muda as regras (só o host).</summary>
    public void SetOptions(CoopOptions options) => Post(async ct =>
    {
        if (IsHost)
        {
            _options = _game.About.Support.Fit(options);
            await DescribeAsync(ct).ConfigureAwait(false);
            await ToAllAsync(new RulesNote(_options), ct).ConfigureAwait(false);
            Refresh();
        }
    });

    // Quem ainda não entrou vê as regras pelo convite.
    private Task DescribeAsync(CancellationToken ct) => TryAsync("regras no convite", () => _link.DescribeAsync(CoopRoomCard.Write(_options, _game.About), ct));

    /// <summary>
    /// Um pedaço da voz da companheira daqui, para os amigos. Nunca espera. Devolve quantos vão ouvir.
    /// </summary>
    public int RelayVoice(string companionId, CompanionVoiceChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        if (companionId != Volatile.Read(ref _companionId) || _stop.IsCancellationRequested)
        {
            return 0;
        }

        var key = CoopKeys.Companion(Self);
        var data = new byte[4 + chunk.CalculateSize()];
        BitConverter.TryWriteBytes(data, key);
        using (var output = new Google.Protobuf.CodedOutputStream(new MemoryStream(data, 4, data.Length - 4)))
        {
            chunk.WriteTo(output);
        }

        _voice.Writer.TryWrite((key, data, true));
        return _view.Players.Count(p => !p.Self && p.Connected);
    }

    // ------------------------------------------------------------ as filas

    private void Post(Func<CancellationToken, Task> work)
    {
        if (!_work.Writer.TryWrite(work) && !_stop.IsCancellationRequested)
        {
            Log?.Invoke("a fila do co-op encheu: o jogo parou de responder?");
        }
    }

    private async Task WorkAsync()
    {
        var ct = _stop.Token;
        try
        {
            await foreach (var work in _work.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await TryAsync("co-op", () => work(ct)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // fim da partida
        }
    }

    // Um pedido que o jogo ou a rede recusou não derruba a partida: fica no log e o próximo ciclo tenta de novo.
    private async Task<bool> TryAsync(string what, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            if (_passing == what)
            {
                (_passing, _problem) = (null, null); // carregou, e agora deu certo: o aviso só confundiria
            }

            return true;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            var text = $"{what}: {ex.Message}";
            _passing = ex is ModBridgeUnavailableException ? what : null;
            _problemAt = Now;
            if (text != _problem)
            {
                _problem = text;
                Log?.Invoke(text);
            }

            return false;
        }
    }

    private async Task WatchRoomAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await foreach (var update in _link.WatchAsync(_stop.Token).ConfigureAwait(false))
                {
                    if (update.UpdateCase == CoopUpdate.UpdateOneofCase.Closed)
                    {
                        await EndAsync(update.Closed.Reason).ConfigureAwait(false);
                        return;
                    }

                    await _work.Writer.WriteAsync(ct => UpdateAsync(update, ct), _stop.Token).ConfigureAwait(false);
                }

                await EndAsync("a ligação com o ModBridge caiu").ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (ModBridgeUnavailableException)
            {
                await EndAsync("a ligação com o ModBridge caiu").ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                // Novidades perdidas: recomeça e pede tudo de novo, para os jogos não se desencontrarem.
                Log?.Invoke($"novidades da sala: {ex.Message}");
                Post(ResyncAsync);
                await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async Task WatchGameAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await foreach (var e in _game.EventsAsync(_stop.Token).ConfigureAwait(false))
                {
                    await _work.Writer.WriteAsync(ct => GameEventAsync(e, ct), _stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"eventos do jogo: {ex.Message}");
            }

            await Task.Delay(1000, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task TickAsync()
    {
        using var timer = new PeriodicTimer(TickTime);
        var pending = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                if (Interlocked.CompareExchange(ref pending, 1, 0) != 0)
                {
                    continue; // o jogo está lento: um ciclo na fila basta
                }

                Post(async ct =>
                {
                    Interlocked.Exchange(ref pending, 0);
                    await CycleAsync(ct).ConfigureAwait(false);
                });
            }
        }
        catch (OperationCanceledException)
        {
            // fim da partida
        }
    }

    private async Task VoiceAsync()
    {
        try
        {
            await foreach (var (key, data, mine) in _voice.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                await TryAsync("voz", async () =>
                {
                    if (mine)
                    {
                        await _link.SendAsync(IsHost ? 0 : CoopKeys.Host, CoopWire.Voice, data, _stop.Token).ConfigureAwait(false);
                        return;
                    }

                    string? entity;
                    lock (_entities)
                    {
                        entity = _entities.GetValueOrDefault(key);
                    }

                    if (entity is not null)
                    {
                        var chunk = CompanionVoiceChunk.Parser.ParseFrom(data, 4, data.Length - 4);
                        (chunk.SkipOwner, chunk.SkipOthers) = (false, true);
                        await _game.VoiceAsync(entity, chunk, _stop.Token).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // fim da partida
        }
    }

    private async Task EndAsync(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(_worker, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false); // o que estava no meio termina antes
        try
        {
            using var late = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _game.ControlAsync(new CoopRequest { Reset = new CoopReset() }, late.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log?.Invoke($"devolver o jogo ao normal: {ex.Message}"); // o jogo fechou: não há o que devolver
        }

        SaveLedger();
        SaveCampaign();
        Closed?.Invoke(reason);
    }

    // ------------------------------------------------------------ mandar

    private Task ToHostAsync(CoopNote note, CancellationToken ct) =>
        IsHost ? ReceiveAsync(note with { From = Self }, ct) : SendAsync(CoopKeys.Host, note, ct);

    private Task ToPeerAsync(uint peer, CoopNote note, CancellationToken ct) =>
        peer == Self ? ReceiveAsync(note with { From = Self }, ct) : SendAsync(peer, note, ct);

    /// <summary>Host: para todos, inclusive ele. Convidado: ao host, que repassa.</summary>
    private async Task ToAllAsync(CoopNote note, CancellationToken ct)
    {
        note = note with { From = Self };
        if (!IsHost)
        {
            await SendAsync(CoopKeys.Host, note, ct).ConfigureAwait(false);
            return;
        }

        if (_room.Peers.Count > 1)
        {
            await SendAsync(0, note, ct).ConfigureAwait(false);
        }

        await ReceiveAsync(note, ct).ConfigureAwait(false);
    }

    private async Task SendAsync(uint peer, CoopNote note, CancellationToken ct)
    {
        var (topic, data) = CoopWire.Write(note);
        await _link.SendAsync(peer, topic, data, ct).ConfigureAwait(false);
    }

    private Task<CommandReply> DoAsync(CoopRequest request, CancellationToken ct) => _game.ControlAsync(request, ct);

    // ------------------------------------------------------------ receber

    private async Task UpdateAsync(CoopUpdate update, CancellationToken ct)
    {
        switch (update.UpdateCase)
        {
            case CoopUpdate.UpdateOneofCase.Room when update.Room.Role != CoopRole.None:
                await RoomAsync(update.Room, ct).ConfigureAwait(false);
                break;
            case CoopUpdate.UpdateOneofCase.JoinAsked:
                _joinAsks[update.JoinAsked.Peer] = new CoopAskView(update.JoinAsked.Peer, update.JoinAsked.Name, update.JoinAsked.Address);
                _joinUntil[update.JoinAsked.Peer] = Now + TimeSpan.FromSeconds(60);
                break;
            case CoopUpdate.UpdateOneofCase.Message:
                var m = update.Message;
                if (m.Topic == CoopWire.Voice)
                {
                    await VoiceInAsync(m.Peer, m.Data.ToByteArray(), ct).ConfigureAwait(false);
                    return;
                }

                if (CoopWire.Read(m.Topic, m.Data.Span, IsHost ? m.Peer : null) is not { } note)
                {
                    return;
                }

                if (!IsHost)
                {
                    await ReceiveAsync(note, ct).ConfigureAwait(false);
                }
                else if (Accept(note) is { } clean)
                {
                    await ReceiveAsync(clean, ct).ConfigureAwait(false);
                    if (Relayed(clean))
                    {
                        foreach (var peer in Players.Where(p => p != Self && p != m.Peer).ToList())
                        {
                            await SendAsync(peer, clean, ct).ConfigureAwait(false);
                        }
                    }
                }

                break;
        }

        Refresh();
    }

    private async Task VoiceInAsync(uint from, byte[] data, CancellationToken ct)
    {
        if (data.Length < 4 || BitConverter.ToUInt32(data) is var key && IsHost && key != CoopKeys.Companion(from))
        {
            return;
        }

        _voice.Writer.TryWrite((BitConverter.ToUInt32(data), data, false));
        if (IsHost)
        {
            foreach (var peer in Players.Where(p => p != Self && p != from).ToList())
            {
                await _link.SendAsync(peer, CoopWire.Voice, data, ct).ConfigureAwait(false);
            }
        }
    }

    // Quem saiu, quem voltou.
    private async Task RoomAsync(CoopRoom room, CancellationToken ct)
    {
        var before = _room;
        _room = room;
        var here = room.Peers.Select(p => p.Id).ToHashSet();
        foreach (var gone in _arrived.Where(p => !here.Contains(p)).ToList())
        {
            _arrived.Remove(gone);
            await ForgetAsync(gone, ct).ConfigureAwait(false);
            await SayAsync(_link.Gone(gone, before.Peers.FirstOrDefault(p => p.Id == gone)?.Name ?? "Um jogador"), ct).ConfigureAwait(false);
        }

        var hostBack = !IsHost && room.Peers.Any(p => p.Id == CoopKeys.Host && p.Ready);
        if (!IsHost && !hostBack)
        {
            _arrived.Remove(CoopKeys.Host); // caiu: quando voltar, pede tudo de novo
            await HostLostAsync(ct).ConfigureAwait(false);
        }

        foreach (var peer in room.Peers.Where(p => p.Ready && _arrived.Add(p.Id)).ToList())
        {
            if (!IsHost && peer.Id == CoopKeys.Host)
            {
                await ResyncAsync(ct).ConfigureAwait(false);
            }

            // O host avisa quando o convidado se apresenta.
            if (!IsHost && peer.Id != Self)
            {
                await InformAsync($"{NameOf(peer.Id)} está na partida.", ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ForgetAsync(uint peer, CancellationToken ct)
    {
        _where.Remove(peer);
        _profiles.Remove(peer);
        _shown.Remove(peer);
        foreach (var key in new[] { CoopKeys.Player(peer), CoopKeys.Companion(peer) })
        {
            _equip.Remove(key);
            await RemovePuppetAsync(key, ct).ConfigureAwait(false);
        }

        if (IsHost)
        {
            _gathering.Forget(peer);
            await HostForgetAsync(peer, ct).ConfigureAwait(false);
        }
    }

    // Convidado: apresenta-se e o host manda tudo. Host: manda tudo a todos.
    private async Task ResyncAsync(CancellationToken ct)
    {
        if (IsHost)
        {
            foreach (var peer in Players.Where(p => p != Self).ToList())
            {
                await SyncAsync(peer, ct).ConfigureAwait(false);
            }

            return;
        }

        await ToHostAsync(new HelloNote(_me.Token), ct).ConfigureAwait(false);
        (_sentProfile, _sentWhere) = (null, null);
        foreach (var equip in _equip.Values.Where(e => CoopKeys.PeerOf(e.Key) == Self).ToList())
        {
            await ToHostAsync(equip, ct).ConfigureAwait(false);
        }

        await SendProgressAsync(CoopKeys.Host, _progress.Mine(), ct).ConfigureAwait(false); // o que fez enquanto estava sem sala
    }

    // ------------------------------------------------------------ o ciclo

    private bool Due(string what, double seconds)
    {
        var now = Now;
        if (_next.TryGetValue(what, out var at) && now < at)
        {
            return false;
        }

        _next[what] = now + TimeSpan.FromSeconds(seconds);
        return true;
    }

    private async Task BeginAsync(CancellationToken ct)
    {
        await DoAsync(new CoopRequest { Reset = new CoopReset() }, ct).ConfigureAwait(false); // resto de uma partida que caiu
        _terms = null;
        if (!_game.About.Support.Bodies)
        {
            return; // divide só o progresso
        }

        await DoAsync(new CoopRequest { Stream = new CoopStream { Enabled = true, PeriodMs = PoseMs, UnpausedMenus = true } }, ct).ConfigureAwait(false);
        _worn = null;
        await DoAsync(new CoopRequest { Share = new CoopShare { Key = CoopKeys.Player(Self), Every = 1 } }, ct).ConfigureAwait(false);
    }

    private async Task CycleAsync(CancellationToken ct)
    {
        // Numa tela de carregamento o jogo recusa: insiste até ele aceitar.
        if (!_begun && !(Due("início", 2) && (_begun = await TryAsync("preparar o jogo", () => BeginAsync(ct)).ConfigureAwait(false))))
        {
            return;
        }

        if (Due("eu", 0.25))
        {
            await TryAsync("posição", () => WhereAmIAsync(ct)).ConfigureAwait(false);
        }

        await TryAsync("condições da luta", () => TermsAsync(ct)).ConfigureAwait(false);
        var support = _game.About.Support;
        if (support.Progress && Due("progresso", 1))
        {
            await ProgressCycleAsync(ct).ConfigureAwait(false);
        }

        // A companheira de um amigo, ainda nascendo, pareceria a daqui.
        if (support.Bodies && (_birth == 0 || _birth != CoopKeys.Companion(CoopKeys.PeerOf(_birth))) && Due("companheira", 2))
        {
            await TryAsync("companheira", () => ProfileAsync(ct)).ConfigureAwait(false);
        }

        if (support.Bodies && Due("bonecos", 0.5))
        {
            await PuppetsAsync(ct).ConfigureAwait(false);
        }

        if (Due("volta", 0.25))
        {
            await TryAsync("quem morreu", () => RespawnCycleAsync(ct)).ConfigureAwait(false);
        }

        if (IsHost)
        {
            await HostCycleAsync(ct).ConfigureAwait(false);
        }
        else
        {
            await ConfirmAsync(ct).ConfigureAwait(false);
            if (support.Bodies && Due("inimigos", 0.5))
            {
                await LinkEnemiesAsync(ct).ConfigureAwait(false);
            }
        }

        if (support.Combat && Due("loot", 2))
        {
            await TryAsync("baús", () => LockLootAsync(ct)).ConfigureAwait(false);
        }

        if (Due("tela", 1))
        {
            Refresh();
        }
    }

    private async Task WhereAmIAsync(CancellationToken ct)
    {
        WhereNote now;
        try
        {
            var p = await _game.PlayerAsync(ct).ConfigureAwait(false);
            _playerId = p.Id;
            Map(CoopKeys.Player(Self), p.Id);
            var at = p.Position ?? Vec3.Zero;
            if (_sentWhere is not { Ready: true } || _sentWhere.World != p.World || Due("lugar", 5))
            {
                // Num interior, o nome do mundo pode se repetir: o teleporte quer a célula exata.
                var world = await _game.WorldAsync(ct).ConfigureAwait(false);
                _place = Flag(world.Extra, "interior") == true && world.Extra.TryGetValue("cell_form", out var cell) ? cell.AsString() ?? p.World : p.World;
            }

            now = new WhereNote(
                p.World, _place, at.X, at.Y, at.Z, p.Rotation?.Yaw ?? 0, Flag(p.Extra, "in_combat") == true, _down.ContainsKey(Self), p.World.Length > 0,
                p.MaxHealth > 0 ? Math.Clamp(p.Health / p.MaxHealth, 0, 1) : 1, Text(p.Extra, "worlds"));
        }
        catch (ModBridgeException)
        {
            now = new WhereNote("", "", 0, 0, 0, 0, false, _down.ContainsKey(Self), false, 1); // tela de carregamento
        }

        var old = _sentWhere;
        if (old is not null && old.World != now.World && !(RegionRules.Sees(old, now.World) && RegionRules.Sees(now, old.World)))
        {
            await WorldChangedAsync(ct).ConfigureAwait(false);
        }
        else if (old is not null && old.Near != now.Near)
        {
            await UnlinkUnloadedAsync(now, ct).ConfigureAwait(false);
        }

        if (old is null || old.World != now.World || old.Near != now.Near || old.InCombat != now.InCombat || old.Downed != now.Downed || old.Ready != now.Ready || Due("onde", 1))
        {
            _sentWhere = now;
            await ToAllAsync(now, ct).ConfigureAwait(false);
        }

        _where[Self] = now;
        await RegionAsync(ct).ConfigureAwait(false);
    }

    // Outra área: o jogo descarregou os bonecos daqui. O próximo ciclo recria os que estiverem no mesmo lugar.
    private async Task WorldChangedAsync(CancellationToken ct)
    {
        Forgo(_birth);
        foreach (var key in _puppets.ToList())
        {
            await RemovePuppetAsync(key, ct).ConfigureAwait(false);
        }

        _refused.Clear();
        _called.Clear();
        _saidNo.Clear();
        _locked.Clear();
    }

    // Um mapa vizinho saiu da memória: os inimigos dele se foram com ele, e serão ligados de novo quando ele voltar.
    private async Task UnlinkUnloadedAsync(WhereNote now, CancellationToken ct)
    {
        foreach (var e in _enemyInfo.Values.Where(e => _puppets.Contains(e.Key) && !RegionRules.Sees(now, e.World)).ToList())
        {
            await UnlinkEnemyAsync(e.Key, ct).ConfigureAwait(false);
        }
    }

    private async Task RegionAsync(CancellationToken ct)
    {
        var near = IsHost || RegionRules.Inside(_where.GetValueOrDefault(CoopKeys.Host), _where.GetValueOrDefault(Self), _near, _game.About.Support.WholeMap);
        if (near == _near)
        {
            return;
        }

        _near = near;
        if (!IsHost && _game.About.Support.Combat)
        {
            await (near
                ? InformAsync(_game.About.Support.WholeMap ? "No mapa do host: inimigos, combate e loot divididos." : "Na região do host: combate e loot divididos.", ct)
                : SayAsync("Fora da região do host: aqui você joga sozinho.", ct)).ConfigureAwait(false);
            if (!near)
            {
                await UnlockLootAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ProfileAsync(CancellationToken ct)
    {
        var companion = (await _game.CompanionsAsync(ct).ConfigureAwait(false)).FirstOrDefault(c => c.Alive && !_puppets.Contains(_keys.GetValueOrDefault(c.Id)));
        var key = CoopKeys.Companion(Self);
        if (companion?.Id != _companionId)
        {
            if (_companionId is not null)
            {
                await DoAsync(new CoopRequest { Unshare = new CoopUnshare { Key = key } }, ct).ConfigureAwait(false);
                Unmap(key);
            }

            if (companion is not null)
            {
                await DoAsync(new CoopRequest { Share = new CoopShare { Key = key, EntityId = companion.Id, Every = 1 } }, ct).ConfigureAwait(false);
                Map(key, companion.Id);
            }

            Volatile.Write(ref _companionId, companion?.Id);
        }

        var profile = new ProfileNote(
            _me.Name, _avatar, companion is null ? null : new CompanionInfo(companion.Name, companion.Type, Text(companion.Extra, "appearance")),
            await _game.HasHandsAsync(ct).ConfigureAwait(false), BodyToShow);
        if (profile != _sentProfile)
        {
            _sentProfile = profile;
            _profiles[Self] = profile with { From = Self }; // o host não devolve a cada um o que é dele
            await ToAllAsync(profile, ct).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ bonecos dos amigos

    private async Task PuppetsAsync(CancellationToken ct)
    {
        var me = _where.GetValueOrDefault(Self);
        await ShareLooksAsync(ct).ConfigureAwait(false);
        await WearAsync(ct).ConfigureAwait(false);
        foreach (var (peer, profile) in _profiles.Where(p => p.Key != Self).ToList())
        {
            var at = _where.GetValueOrDefault(peer);
            var together = me is { Ready: true } && at is { Ready: true } && RegionRules.Sees(me, at.World);
            var look = LookOf(peer, profile.Avatar);
            await RefreshLookAsync(peer, look, ct).ConfigureAwait(false);
            await PuppetAsync(CoopKeys.Player(peer), together && look is not null, profile.Name, "", look ?? "", at, ct).ConfigureAwait(false);
            var c = profile.Companion;
            await PuppetAsync(CoopKeys.Companion(peer), together && c is not null, c?.Name ?? "", c?.Base ?? "", c?.Avatar ?? "", at, ct).ConfigureAwait(false);
        }

        foreach (var (key, drop) in _dropped.ToList())
        {
            if (drop.Owner != Self && RegionRules.Sees(me, drop.World) && !_entities.ContainsKey(key))
            {
                Spawn(
                    "item no chão", new CoopPuppetSpawn { Key = key, Name = drop.Item.Name, Base = drop.Item.Id, Position = new Vec3(drop.X, drop.Y, drop.Z) },
                    c => LockAsync(_entities[key], true, c));
            }
        }
    }

    private async Task PuppetAsync(uint key, bool wanted, string name, string form, string avatar, WhereNote? at, CancellationToken ct)
    {
        if (!wanted)
        {
            await RemovePuppetAsync(key, ct).ConfigureAwait(false);
            return;
        }

        if (_puppets.Contains(key))
        {
            return;
        }

        var body = BodyOf(key);
        var spawn = new CoopPuppetSpawn
        {
            Key = key, Name = name, Base = form, Appearance = avatar, Body = body, Position = new Vec3(at!.X, at.Y, at.Z), Rotation = new Rotation(at.Yaw, 0),
        };
        Spawn($"boneco de {name}", spawn, async c =>
        {
            await DoAsync(new CoopRequest { Guard = new CoopGuard { EntityId = _entities[key], Enabled = true } }, c).ConfigureAwait(false);
            if (_equip.TryGetValue(key, out var equip))
            {
                await EquipAsync(equip, c).ConfigureAwait(false);
            }

            if (BodyOf(key) != body)
            {
                await DressAsync(CoopKeys.PeerOf(key), c).ConfigureAwait(false); // trocou de roupa enquanto nascia
            }

            if (key == CoopKeys.Player(CoopKeys.PeerOf(key)) && _down.ContainsKey(CoopKeys.PeerOf(key)))
            {
                await LockAsync(_entities[key], true, c).ConfigureAwait(false);
            }
        });
    }

    private async Task RemovePuppetAsync(uint key, CancellationToken ct)
    {
        Forgo(key);
        if (_puppets.Remove(key))
        {
            Unmap(key);
            await TryAsync("tirar o boneco", () => DoAsync(new CoopRequest { PuppetRemove = new CoopPuppetRemove { Key = key } }, ct)).ConfigureAwait(false);
        }
    }

    private Task EquipAsync(EquipNote e, CancellationToken ct)
    {
        var equip = new CoopPuppetEquip { Key = e.Key, MainHand = e.MainHand ?? "", OffHand = e.OffHand ?? "" };
        equip.Worn.AddRange(e.Worn);
        return DoAsync(new CoopRequest { PuppetEquip = equip }, ct);
    }

    private Task LockAsync(string entity, bool on, CancellationToken ct) =>
        DoAsync(new CoopRequest { LootLock = new CoopLootLock { EntityId = entity, Enabled = on } }, ct);

    private void Map(uint key, string entity)
    {
        lock (_entities)
        {
            if (_entities.TryGetValue(key, out var old))
            {
                _keys.Remove(old);
            }

            _entities[key] = entity;
            _keys[entity] = key;
        }
    }

    private void Unmap(uint key)
    {
        lock (_entities)
        {
            if (_entities.Remove(key, out var entity))
            {
                _keys.Remove(entity);
            }
        }
    }

    // ------------------------------------------------------------ miudezas

    private static bool? Flag(IDictionary<string, Value> extra, string name) => extra.TryGetValue(name, out var v) ? v.AsBool() : null;

    private static string Text(IDictionary<string, Value> extra, string name) => extra.TryGetValue(name, out var v) ? v.AsString() ?? "" : "";

    private static double Number(IDictionary<string, Value> extra, string name) => extra.TryGetValue(name, out var v) ? v.AsDouble() ?? 0 : 0;

    private string NameOf(uint peer) => _room.Peers.FirstOrDefault(p => p.Id == peer)?.Name is { Length: > 0 } name ? name : $"Jogador {peer}";

    /// <summary>A pessoa mudou se quer ver no jogo os avisos informativos.</summary>
    public void SetNotices(bool all) => _allNotices = all;

    /// <summary>
    /// Um aviso que só conta o que houve, sem nada a fazer: um item pego, uma porta aberta. Fica sempre na tela da sala; no jogo, só se a pessoa quiser.
    /// O que pede algo dela, ou que ela não pode perder (queda, morte, chefe, recusa), vai por <see cref="SayAsync"/>.
    /// </summary>
    private Task InformAsync(string text, CancellationToken ct)
    {
        if (_allNotices)
        {
            return SayAsync(text, ct);
        }

        Line("", text);
        return Task.CompletedTask;
    }

    private async Task SayAsync(string text, CancellationToken ct)
    {
        Line("", text);
        await TryAsync("aviso no jogo", () => _game.NoticeAsync(text, ct)).ConfigureAwait(false);
    }

    private void Line(string who, string text)
    {
        _lines.AddLast(new CoopLineView(who, text, Now));
        while (_lines.Count > 100)
        {
            _lines.RemoveFirst();
        }
    }

    private void Refresh()
    {
        _view = BuildView();
        Changed?.Invoke();
    }

    private CoopView BuildView()
    {
        var host = _where.GetValueOrDefault(CoopKeys.Host);
        var players = _room.Peers.Select(p =>
        {
            var at = _where.GetValueOrDefault(p.Id);
            return new CoopPlayerView(
                p.Id, p.Name, p.Self, p.Id == CoopKeys.Host, p.Ready, p.RttMs, p.Loss, at?.Health ?? 1, _down.ContainsKey(p.Id),
                p.Id == CoopKeys.Host || RegionRules.Inside(host, at, true, _game.About.Support.WholeMap), at?.World ?? "", _profiles.GetValueOrDefault(p.Id)?.Companion?.Name ?? "",
                _profiles.GetValueOrDefault(p.Id)?.Hands == true, _game.Looks.FirstOrDefault(l => l.Id == _looks.GetValueOrDefault(p.Id))?.Name ?? "");
        }).ToList();
        return new CoopView(
            IsHost, _room.Invite, _room.Port, players, _options, [.. _joinAsks.Values], [.. _visitAsks.Values], [.. _offers.Values], [.. _lines], _near,
            IsHost ? "Você é o host." : VisitRules.Refusal(host, _where.GetValueOrDefault(Self)), Now - _problemAt < ProblemShown ? _problem : null, _room.MaxPlayers, ProgressView());
    }
}
