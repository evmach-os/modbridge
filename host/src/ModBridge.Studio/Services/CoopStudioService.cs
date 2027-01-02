using System.IO;
using System.Reflection;
using System.Text.Json;
using ModBridge.Coop;
using ModBridge.Coop.Meeting;
using ModBridge.Coop.Rules;
using ModBridge.Installers;
using ModBridge.Protocol.V1;
using ModBridge.Runtime;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>O que a tela "Jogar com amigos" guarda (<c>coop.json</c>).</summary>
internal sealed record CoopSettings
{
    /// <summary>De fábrica. Uma instância de teste começa sem nenhum: ela nunca chama o de verdade.</summary>
    internal const string DefaultServer = "https://comunidade.eldris.com.br/";

    public string Name { get; init; } = "";

    public string Avatar { get; init; } = "";

    /// <summary>A aparência escolhida em cada jogo que oferece uma lista (jogo → id; sem escolha = uma livre, dada pelo host).</summary>
    public IReadOnlyDictionary<string, string> Looks { get; init; } = new Dictionary<string, string>();

    /// <summary>Os visuais que a pessoa guardou. A tela recebe só os nomes.</summary>
    public IReadOnlyList<CoopSkin> Skins { get; init; } = [];

    /// <summary>Com qual aparecer em cada jogo (jogo → nome; sem escolha = o próprio personagem).</summary>
    public IReadOnlyDictionary<string, string> Skin { get; init; } = new Dictionary<string, string>();

    public bool TakeAll { get; init; } = true;

    /// <summary>Mostrar no jogo também os avisos informativos.</summary>
    public bool AllNotices { get; init; } = true;

    /// <summary>Endereço a pôr no convite (vazio = o melhor).</summary>
    public string Address { get; init; } = "";

    public uint Port { get; init; }

    /// <summary>O serviço dos convites por link (vazio = nenhum: só rede local, VPN ou porta).</summary>
    public string Server { get; init; } = RuntimeService.TestInstance is null ? DefaultServer : "";

    /// <summary>Só pelo relé: o amigo não vê o endereço desta casa.</summary>
    public bool RelayOnly { get; init; }

    /// <summary>Um <c>modbridge://</c> no navegador abre este programa.</summary>
    public bool OpenLinks { get; init; } = true;

    public bool CopySaves { get; init; } = true;

    /// <summary>O jogo da próxima sala (vazio = o que estiver aberto).</summary>
    public string Game { get; init; } = "";

    /// <summary>O que cada jogo disse que sabe dividir, na última vez em que esteve aberto.</summary>
    public IReadOnlyDictionary<string, CoopSupport> Known { get; init; } = new Dictionary<string, CoopSupport>();

    /// <summary>Quantos cabem na próxima sala, contando o host.</summary>
    public uint MaxPlayers { get; init; } = CoopRoomSizes.Default;

    public CoopOptions Options { get; init; } = new();

    /// <summary>Dividir portas, atalhos e alavancas (§26.8).</summary>
    public bool ShareWorld { get; init; } = true;

    /// <summary>Dividir chefes derrotados e lugares de descanso.</summary>
    public bool ShareMilestones { get; init; } = true;

    /// <summary>Os outros assuntos que a pessoa não divide (<see cref="CoopProgressTopics"/>).</summary>
    public IReadOnlyList<string> TopicsOff { get; init; } = [];

    /// <summary>Código aleatório deste computador (ver <see cref="CoopSelf.Token"/>); a tela não o recebe.</summary>
    public string Token { get; init; } = "";
}

/// <summary><c>coop/state</c>.</summary>
/// <param name="Unavailable">Por que não dá para jogar com amigos agora; nulo = dá.</param>
/// <param name="Busy"><c>opening</c>, <c>joining</c> ou nulo.</param>
/// <param name="Room">A sala; nulo = nenhuma.</param>
/// <param name="Settings">Os ajustes.</param>
/// <param name="Ended">Por que a última sala acabou.</param>
/// <param name="Support">Que regras têm efeito no jogo aberto; a tela só mostra essas.</param>
/// <param name="Game">O jogo da sala ou o aberto.</param>
/// <param name="Looks">As aparências que ele oferece; vazio = ele usa avatares, ou não troca.</param>
/// <param name="CanInvite">O jogo está aberto e sabe convidar amigos pela Steam.</param>
/// <param name="Games">Os jogos que sabem jogar com amigos.</param>
/// <param name="CanKeepSkin">O jogo da sala já contou como é o personagem daqui: dá para guardar o visual dele.</param>
internal sealed record CoopStateDto(
    string? Unavailable, string? Busy, CoopView? Room, CoopSettings Settings, string? Ended, CoopSupport Support, string Game, IReadOnlyList<CoopLook> Looks,
    bool CanInvite, IReadOnlyList<CoopGameDto> Games, CoopLinksDto Links, bool CanKeepSkin = false);

/// <summary>Os convites por link.</summary>
/// <param name="Ready">Há um serviço configurado.</param>
/// <param name="Problem">O que dizer dele nesta sala; nulo = nada.</param>
internal sealed record CoopLinksDto(bool Ready, string? Problem);

/// <summary><c>coop/link</c>: o link para mandar.</summary>
internal sealed record CoopLinkDto(string Url);

/// <summary><c>coop/diagnosis</c>: como está a ligação, para ler e copiar.</summary>
internal sealed record CoopDiagnosisDto(string Text);

/// <summary><c>coop/opened</c>: o convite que chegou por um <c>modbridge://</c>; nulo = nenhum.</summary>
internal sealed record CoopOpenedDto(string? Invite);

/// <summary>Um jogo que sabe jogar com amigos.</summary>
/// <param name="Open">Está aberto e ligado ao ModBridge.</param>
/// <param name="Launch">O ModBridge sabe abri-lo.</param>
internal sealed record CoopGameDto(string Id, string Name, bool Open, bool Launch);

/// <summary><c>coop/invited</c>: um convite da Steam, em palavras.</summary>
internal sealed record CoopInvitedDto(string Text);

/// <param name="Game">O jogo da sala; nulo = o ModBridge pergunta ao host.</param>
internal sealed record CoopJoinParams(string Invite, string? Game = null);

/// <summary><c>coop/peek</c>: a sala do convite, antes de entrar.</summary>
/// <param name="HostName">Quem abriu.</param>
/// <param name="Players">Quantos estão.</param>
/// <param name="MaxPlayers">Quantos cabem.</param>
/// <param name="Game">O nome do jogo (vazio = o host ainda não disse).</param>
/// <param name="GameVersion">A versão dele.</param>
/// <param name="ModBridge">A versão do ModBridge do host.</param>
/// <param name="Options">As regras; nulo = o host ainda não disse.</param>
/// <param name="Support">Que regras têm efeito no jogo do host.</param>
/// <param name="Differences">O que vai impedir a entrada, em frases.</param>
/// <param name="GameId">O jogo da sala, no ModBridge.</param>
/// <param name="RoomVersion">Pelo link: a versão exata do ModBridge da sala, quando é outra (vazia = é a mesma, ou não se sabe).</param>
/// <param name="Link">O convite como <c>modbridge://</c>, para reabrir com ele depois de trocar de versão.</param>
/// <param name="ByLink">Veio de um link: as regras e o resto só aparecem quando o host aceitar.</param>
internal sealed record CoopPeekDto(
    string HostName, uint Players, uint MaxPlayers, string Game, string GameVersion, string ModBridge, CoopOptions? Options, CoopSupport Support, IReadOnlyList<string> Differences,
    string GameId, string RoomVersion = "", bool ByLink = false, string Link = "");

internal sealed record CoopPeerParams(uint Peer, bool Accept);

internal sealed record CoopChatParams(string Text);

internal sealed record CoopGoBackParams(string Key);

/// <summary><c>coop/keepSkin</c> e <c>coop/dropSkin</c>: o nome de um visual do jogo da tela.</summary>
internal sealed record CoopSkinParams(string Name);

/// <summary>Uma cópia dos saves, para a tela. <paramref name="Id"/> = o nome da pasta.</summary>
internal sealed record CoopSaveCopyDto(string Game, string GameName, string Id, long AtMs, string Folder);

internal sealed record CoopSaveCopiesDto(IReadOnlyList<CoopSaveCopyDto> Copies);

internal sealed record CoopRestoreParams(string Game, string Id);

internal sealed record CoopTakeParams(uint Key, string? Id, IReadOnlyList<LootItem>? Items);

internal sealed record CoopAddressesDto(IReadOnlyList<string> Addresses);

/// <summary>
/// A tela "Jogar com amigos" (<c>coop/*</c>): abre a sala ou entra nela e liga o jogo às regras de <c>ModBridge.Coop</c>. Usa
/// uma ligação própria com o bridge, para a sala não cair se a sessão do Studio for trocada. A sala não depende do jogo aberto: ver
/// <see cref="CoopLobby"/>.
/// </summary>
internal sealed class CoopStudioService : IAsyncDisposable, IInviteDoor, IMenuDoor
{
    internal static readonly string Version = typeof(CoopStudioService).Assembly.GetName().Version?.ToString(3) ?? "?";

    /// <summary>A versão inteira, como nas releases ("0.8.0-beta.2").</summary>
    internal static readonly string Release =
        (typeof(CoopStudioService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

    private readonly JsonRpcHost _rpc;
    private readonly BridgeService _bridge;
    private readonly ConsoleSink _console;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _file = ModBridgeHome.PathOf("coop.json");
    private readonly System.Threading.Timer _notify;
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _invites;
    private readonly MenuDesk _desk;
    private readonly Task _menu;
    private CoopSettings _settings;
    private ModBridgeClient? _client;
    private CoopLobby? _lobby;
    private CoopSeat? _seat;
    private string _game = "";
    private readonly LinkDiary _diary = new();
    private MeetingLink? _link;
    private MeetingClient? _meetings;
    private CancellationTokenSource? _entering;
    private string? _opened;
    private string? _busy;
    private string? _ended;

    public CoopStudioService(JsonRpcHost rpc, BridgeService bridge, ConsoleSink console)
    {
        (_rpc, _bridge, _console) = (rpc, bridge, console);
        _settings = Load();
        _notify = new System.Threading.Timer(_ => _rpc.Notify("coop/changed", State()));
        _bridge.SessionChanged += session =>
        {
            Learn(session);
            Changed();
        };
        _bridge.StateChanged += Changed; // a tela aberta antes de o bridge ligar sai do "ainda está ligando"
        FriendsVoice.Relay = (session, companion, chunk) => _lobby?.Play is { } play && session == _seat?.SessionId ? play.RelayVoice(companion, chunk) : 0;

        rpc.Handle<CoopStateDto>("coop/state", _ => Task.FromResult(State()));
        rpc.Handle<CoopAddressesDto>("coop/addresses", AddressesAsync);
        rpc.Handle<CoopSettings, CoopStateDto>("coop/save", (p, _) => Task.FromResult(Save(p)));
        rpc.Handle<CoopStateDto>("coop/host", ct => EnterAsync("opening", null, null, ct));
        rpc.Handle<CoopJoinParams, CoopStateDto>("coop/join", (p, ct) => EnterAsync("joining", p.Invite, p.Game, ct));
        rpc.Handle<CoopJoinParams, CoopPeekDto>("coop/peek", (p, ct) => PeekAsync(p.Invite, ct));
        rpc.Handle<CoopLinkDto>("coop/link", LinkAsync);
        rpc.Handle<CoopDiagnosisDto>("coop/diagnosis", _ => Task.FromResult(new CoopDiagnosisDto(
            _diary.Write(Release.Length == 0 ? Version : Release, _lobby is null ? Wanted() : _game, _lobby?.View, _link?.Meeting))));
        rpc.Handle<CoopOpenedDto>("coop/opened", _ => Task.FromResult(new CoopOpenedDto(Interlocked.Exchange(ref _opened, null))));
        rpc.Handle<CoopStateDto>("coop/leave", async _ =>
        {
            await LeaveAsync();
            return State();
        });
        rpc.Handle<CoopPeerParams, CoopStateDto>("coop/approve", async (p, ct) =>
        {
            await AnswerAsync(p.Peer, p.Accept, ct);
            return State();
        });
        rpc.Handle<CoopPeerParams, CoopStateDto>("coop/kick", async (p, ct) =>
        {
            await Room().KickAsync(p.Peer, ct);
            return State();
        });
        rpc.Handle<CoopPeerParams, CoopStateDto>("coop/answerVisit", (p, _) => Do(_ => Play().AnswerVisit(p.Peer, p.Accept)));
        rpc.Handle<CoopStateDto>("coop/visit", _ => Do(_ => Play().Visit()));
        rpc.Handle<CoopGoBackParams, CoopStateDto>("coop/goBack", (p, _) => Do(_ => Play().GoBack(p.Key)));
        rpc.Handle<CoopStateDto>("coop/recoverProgress", _ => Do(_ => Play().RecoverProgress()));
        rpc.Handle<CoopChatParams, CoopStateDto>("coop/chat", (p, _) => Do(r => r.Chat(p.Text)));
        rpc.Handle<CoopSkinParams, CoopStateDto>("coop/keepSkin", (p, _) => Task.FromResult(KeepSkin(p.Name)));
        rpc.Handle<CoopSkinParams, CoopStateDto>("coop/dropSkin", (p, _) => Task.FromResult(DropSkin(p.Name)));
        rpc.Handle<CoopSaveCopiesDto>("coop/saveCopies", _ => Task.Run(SaveCopiesDto));
        rpc.Handle<CoopRestoreParams, CoopSaveCopiesDto>("coop/restoreSave", (p, _) => Task.Run(() => RestoreSave(p)));
        rpc.Handle<CoopTakeParams, CoopStateDto>("coop/take", (p, _) => Do(_ => Play().Take(new LootRef(p.Key, p.Id ?? ""), p.Items)));
        rpc.Handle<CoopStateDto>("coop/invite", InviteAsync);
        TellProgram();
        SyncLinks();
        _desk = new MenuDesk(this);
        _invites = Task.Run(WatchInvitesAsync);
        _menu = Task.Run(WatchMenuAsync);
    }

    // ------------------------------------------------------------------ convites pela Steam (§26.10)

    bool IInviteDoor.InRoom => _lobby is not null;

    bool IInviteDoor.Busy => _busy is not null;

    Task<string?> IInviteDoor.TakeAsync(CancellationToken ct) =>
        _bridge.Session is { } session && Invites(session) ? session.Coop.TakeInviteAsync(ct) : Task.FromResult<string?>(null);

    // A sala não espera o personagem: quem ainda está no menu entra na partida sozinho depois.
    Task<bool> IInviteDoor.ReadyAsync(CancellationToken ct) => Task.FromResult(_bridge.Session is { } session && Invites(session));

    Task IInviteDoor.JoinAsync(string invite, CancellationToken ct) => EnterAsync("joining", invite, _bridge.Session?.Game, ct);

    void IInviteDoor.Say(string text)
    {
        _rpc.Notify("coop/invited", new CoopInvitedDto(text));
        if (_bridge.Session is { } session && ShowsMenu(session))
        {
            _desk.Say(text); // por cima de qualquer tela do jogo, também no menu dele
            return;
        }

        _console.Write(ScriptLogLevel.Info, "co-op", text);
        if (_bridge.Session is { } other)
        {
            _ = NoticeAsync(other, text);
        }
    }

    private static bool Invites(GameSession session) => session.Capabilities.Has(CapabilityNames.CoopInvite);

    // A pessoa está olhando para o jogo, e não para esta janela.
    private static async Task NoticeAsync(GameSession session, string text)
    {
        try
        {
            await new SessionGame(session, Version).NoticeAsync(text, CancellationToken.None);
        }
        catch (ModBridgeException)
        {
            // sem aviso no jogo, fica o da janela
        }
    }

    private async Task<CoopStateDto> InviteAsync(CancellationToken ct)
    {
        if (Room().View is not { IsHost: true, Invite: { Length: > 0 } invite } || _bridge.Session is not { } session)
        {
            throw new StudioException("Só quem abriu a sala convida.");
        }

        try
        {
            await session.Coop.InviteAsync(invite, ct);
        }
        catch (ModBridgeException ex)
        {
            throw new StudioException(ex.Message);
        }

        return State();
    }

    private async Task LeaveAsync()
    {
        _entering?.Cancel(); // ainda esperando o host aceitar
        if (_lobby is { } lobby)
        {
            await lobby.LeaveAsync();
        }
    }

    private async Task AnswerAsync(uint peer, bool accept, CancellationToken ct)
    {
        _diary.Add(accept ? "você aceitou um pedido; esperando a pessoa chegar" : "você recusou um pedido");
        await Room().ApproveAsync(peer, accept, ct);
    }

    // ------------------------------------------------------------------ a sala no menu dentro do jogo (§26.14)

    CoopMenu? IMenuDoor.Look() => _bridge.Session is { } session && ShowsMenu(session)
        ? MenuDesk.Of(_lobby?.View, _busy is null && Plays(session) && Unavailable() is null, Invites(session))
        : null;

    Task IMenuDoor.ShowAsync(CoopMenu room, CancellationToken ct) => _bridge.Session?.Coop.ShowMenuAsync(room, ct) ?? Task.CompletedTask;

    Task IMenuDoor.OpenAsync(CancellationToken ct) => EnterAsync("opening", null, null, ct);

    Task IMenuDoor.InviteAsync(CancellationToken ct) => InviteAsync(ct);

    // O link, como na tela. Sem o serviço dos links, o código da sala.
    async Task IMenuDoor.CopyAsync(CancellationToken ct)
    {
        if (Room().View is not { IsHost: true, Invite: { Length: > 0 } invite })
        {
            throw new StudioException("Só quem abriu a sala convida.");
        }

        if (Server is not null)
        {
            try
            {
                invite = (await LinkAsync(ct)).Url;
            }
            catch (StudioException)
            {
                // o motivo já está no diagnóstico, e o código também serve
            }
        }

        try
        {
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => System.Windows.Clipboard.SetText(invite));
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            throw new StudioException("Outro programa está usando a área de transferência. Tente copiar de novo.");
        }
    }

    Task IMenuDoor.AnswerAsync(uint peer, bool accept, CancellationToken ct) => AnswerAsync(peer, accept, ct);

    Task IMenuDoor.LeaveAsync(CancellationToken ct) => LeaveAsync();

    void IMenuDoor.Said(string text) => _console.Write(ScriptLogLevel.Info, "co-op", text);

    private static bool ShowsMenu(GameSession session) => session.Capabilities.Has(CapabilityNames.CoopMenu);

    private async Task WatchMenuAsync()
    {
        var desk = _desk;
        CancellationTokenSource? hearing = null;
        GameSession? heard = null;
        using var timer = new PeriodicTimer(MenuDesk.Every);
        try
        {
            while (await timer.WaitForNextTickAsync(_closing.Token))
            {
                try
                {
                    var session = _bridge.Session is { } open && ShowsMenu(open) ? open : null;
                    if (!ReferenceEquals(session, heard))
                    {
                        hearing?.Cancel();
                        hearing?.Dispose();
                        hearing = null;
                        heard = session;
                        if (session is not null)
                        {
                            hearing = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                            _ = HearMenuAsync(desk, session, hearing.Token);
                        }
                    }

                    await desk.StepAsync(_closing.Token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    StudioDiagnostics.Write("menu no jogo", ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // o Studio está fechando
        }
        finally
        {
            hearing?.Cancel();
            hearing?.Dispose();
        }
    }

    // Um pedido já aceito vai até o fim mesmo que o jogo feche: a sala não depende dele.
    private async Task HearMenuAsync(MenuDesk desk, GameSession session, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await foreach (var e in session.SubscribeAsync(EventFilter.ForTypes(EventTypes.CoopMenu), ct))
                {
                    await desk.DoAsync(e.GetString("action") ?? "", e.GetString("peer") ?? "", _closing.Token);
                }

                await Task.Delay(MenuDesk.Every, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                StudioDiagnostics.Write("pedidos do menu no jogo", ex);
                try
                {
                    await Task.Delay(MenuDesk.Repeats, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private async Task WatchInvitesAsync()
    {
        var desk = new InviteDesk(this);
        using var timer = new PeriodicTimer(InviteDesk.Every);
        try
        {
            while (await timer.WaitForNextTickAsync(_closing.Token))
            {
                try
                {
                    await desk.StepAsync(_closing.Token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    StudioDiagnostics.Write("convites", ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // o Studio está fechando
        }
    }

    private static void TellProgram()
    {
        try
        {
            if (Environment.ProcessPath is { } program)
            {
                ProgramFile.Tell(ModBridgeHome.Directory, program);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StudioDiagnostics.Write("modbridge-programa.txt", ex);
        }
    }

    // ------------------------------------------------------------------ convites por link (§26.12)

    /// <summary>Um convite que veio de fora, já conferido: fica guardado até a tela o mostrar.</summary>
    public void Opened(string invite)
    {
        _opened = invite;
        _rpc.Notify("coop/linkOpened", null);
    }

    // Uma instância de teste não toma os links do ModBridge da pessoa.
    private void SyncLinks()
    {
        try
        {
            if (RuntimeService.TestInstance is null && Environment.ProcessPath is { } program)
            {
                if (_settings.OpenLinks)
                {
                    LinkProtocol.Register(program);
                }
                else if (string.Equals(LinkProtocol.Program(), program, StringComparison.OrdinalIgnoreCase))
                {
                    LinkProtocol.Unregister();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StudioDiagnostics.Write("registrar os links de convite", ex);
        }
    }

    private Uri? Server => MeetingClient.Clean(_settings.Server);

    private MeetingClient Meetings() => _meetings ??= new MeetingClient(
        Server ?? throw new StudioException("Falta o endereço do servidor de convites. Ele fica em \"Regras e rede\", antes de abrir a sala."));

    private string? Problem => _link?.Meeting is not { } meeting ? null
        : meeting.Ended is { } ended && Room().IsHost ? $"O link desta sala não vale mais: {ended} Quem já entrou continua. Copie um link novo para convidar mais gente."
        // Só enquanto alguém aceito não chega: com todos ligados direto, a falta do relé não importa.
        : meeting.NoRelay && Room() is { IsHost: true } room && meeting.Admitted > room.View.Players.Count(p => !p.Self && p.Connected)
            ? $"Quem você aceitou ainda não chegou. O servidor de passagem está desligado, então só a ligação direta serve. Se ela não vier: {char.ToLowerInvariant(MeetingErrors.OtherWay[0])}{MeetingErrors.OtherWay[1..]}" : null;

    /// <summary>O host pede um link; a sala só passa a existir no serviço agora.</summary>
    private async Task<CoopLinkDto> LinkAsync(CancellationToken ct)
    {
        if (_lobby is not { IsHost: true } || _link is not { } link || _client is not { } client)
        {
            throw new StudioException("Só quem abriu a sala convida.");
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (link.Meeting is not { Ended: null } meeting)
            {
                var name = GameInstallers.Find(_game)?.DisplayName ?? _game;
                meeting = await MeetingRoom.HostAsync(
                    Meetings(), new BridgeMeeting(client), await client.Coop.GetRoomAsync(ct), Short(name, 40), PlayerName, true, _settings.RelayOnly, ct);
                Listen(meeting);
                await link.UseAsync(meeting);
            }

            _diary.Add("link criado");
            return new CoopLinkDto(await meeting.LinkAsync(Release, _game, _bridge.Session is { } s && s.Game == _game ? new SessionGame(s, Version).About.GameVersion : "", ct));
        }
        catch (Exception ex) when (ex is MeetingException or ModBridgeException)
        {
            _diary.Add($"o link não saiu: {ex.Message}");
            throw new StudioException(ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Listen(MeetingRoom meeting)
    {
        meeting.Changed += Changed;
        meeting.Log += text =>
        {
            _diary.Add(text);
            _console.Write(ScriptLogLevel.Info, "co-op", text);
        };
    }

    private async Task<CoopPeekDto> PeekLinkAsync(InviteLink link, CancellationToken ct)
    {
        MeetingPreviewDto seen;
        try
        {
            seen = await Meetings().PreviewAsync(link.Code, ct);
        }
        catch (MeetingException ex)
        {
            throw new StudioException(ex.Message);
        }

        var game = GameOf(seen.Jogo) is { Length: > 0 } known ? known : Games().Any(g => g.Id == link.Game) ? link.Game : "";
        var other = link.Version.Length > 0 && link.Version != Release;
        List<string> differences = [];
        if (other)
        {
            differences.Add($"A sala usa o ModBridge {link.Version}, e o seu é o {Release}. Os dois precisam ser iguais.");
        }

        if (game.Length == 0)
        {
            differences.Add("O seu ModBridge não tem co-op para este jogo: atualize-o.");
        }
        else if (_bridge.Session is { } open && open.Game == game)
        {
            var mine = new SessionGame(open, Version).About.GameVersion;
            if (link.GameVersion.Length > 0 && mine.Length > 0 && mine != link.GameVersion)
            {
                differences.Add($"O jogo da sala está na versão {link.GameVersion}, e o seu na {mine}. Os dois precisam ser iguais.");
            }
        }
        else if (GameInstallers.Find(game) is { } installer && await Task.Run(() => installer.Detect(), ct) is { State: InstallState.NotDetected })
        {
            differences.Add($"Não achei {installer.DisplayName} neste computador. Se ele estiver em outra pasta, escolha-a na tela Jogar.");
        }

        return new CoopPeekDto(
            "", seen.Pessoas, seen.Maximo, Short(seen.Jogo, 40), link.GameVersion, link.Version, null, KnownSupport(game), differences, game,
            other ? link.Version : "", true, other ? link.ToProtocol() : "");
    }

    // O serviço guarda o nome que as pessoas leem.
    private string GameOf(string name) => Games().FirstOrDefault(g => Short(g.Name, 40) == name || g.Id == name)?.Id ?? "";

    private string PlayerName => _settings.Name.Trim() is { Length: > 0 } n ? n : "Jogador";

    /// <summary>Os amigos na sala, para o diagnóstico.</summary>
    public IReadOnlyList<(string Name, uint RttMs, bool Ready)> Friends =>
        _lobby?.View.Players.Where(p => !p.Self).Select(p => (p.Name, p.RttMs, p.Connected)).ToList() ?? [];

    public async ValueTask DisposeAsync()
    {
        FriendsVoice.Relay = null;
        await _closing.CancelAsync();
        await _invites;
        await _menu;
        if (_lobby is { } lobby)
        {
            await lobby.LeaveAsync();
        }

        await CloseAsync();
        await _notify.DisposeAsync();
    }

    private static string CopiesFolder => ModBridgeHome.PathOf(Path.Combine("coop", "copias"));

    private CoopSaveCopiesDto RestoreSave(CoopRestoreParams p)
    {
        if (string.Equals(_bridge.Session?.Game, p.Game, StringComparison.OrdinalIgnoreCase))
        {
            throw new StudioException("Feche o jogo antes: aberto, ele grava por cima do save restaurado.");
        }

        var backup = SaveBackups.List(CopiesFolder).FirstOrDefault(b => b.Game == p.Game && Path.GetFileName(b.Folder) == p.Id)
                     ?? throw new StudioException("Esta cópia não existe mais.");
        try
        {
            var before = SaveBackups.Restore(backup, CopiesFolder, DateTimeOffset.Now);
            _console.Write(ScriptLogLevel.Info, "co-op", $"Save restaurado de {backup.Folder}." + (before is null ? "" : $" O que havia ficou em {before.Folder}."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível restaurar: {ex.Message} Confira se o jogo está fechado.");
        }

        return SaveCopiesDto();
    }

    private static CoopSaveCopiesDto SaveCopiesDto() => new([.. SaveBackups.List(CopiesFolder).Take(30).Select(b => new CoopSaveCopyDto(
        b.Game, GameInstallers.Find(b.Game)?.DisplayName ?? b.Game, Path.GetFileName(b.Folder), b.At.ToUnixTimeMilliseconds(), b.Folder))]);

    private CoopLobby Room() => _lobby ?? throw new StudioException("Não há sala aberta.");

    private CoopPlay Play() => Room().Play ?? throw new StudioException("O jogo ainda não está ligado ao do host.");

    private Task<CoopStateDto> Do(Action<CoopLobby> action)
    {
        action(Room());
        return Task.FromResult(State());
    }

    private CoopStateDto State()
    {
        var open = _bridge.Session;
        var game = _lobby is null ? Wanted() : _game;
        var here = open is not null && open.Game == game ? open : null;
        return new(Unavailable(), _busy, _lobby?.View, _settings with { Token = "", Skins = [.. _settings.Skins.Select(s => s with { Body = "" })] }, _ended,
            here is null ? _settings.Known.GetValueOrDefault(game, new()) : CoopSupport.Of(here.Capabilities), game,
            here is null ? [] : new SessionGame(here, Version).Looks, here is not null && Invites(here), Games(), new CoopLinksDto(Server is not null, _lobby is null ? null : Problem),
            _lobby?.Play is { Body.Length: > 0 });
    }

    private static bool Plays(GameSession session) =>
        GameInstallers.Find(session.Game) is not { HasCoop: false } && (session.Capabilities.Has(CapabilityNames.CoopPuppet) || session.Capabilities.Has(CapabilityNames.CoopProgress));

    private IReadOnlyList<CoopGameDto> Games()
    {
        var open = _bridge.Session;
        var list = GameInstallers.All.Where(i => i.HasCoop).Select(i => new CoopGameDto(i.GameId, i.DisplayName, open?.Game == i.GameId, true)).ToList();
        if (open is not null && Plays(open) && list.All(g => g.Id != open.Game))
        {
            list.Add(new CoopGameDto(open.Game, open.Game, true, false));
        }

        return list;
    }

    /// <summary>O jogo da próxima sala: o aberto ou, com tudo fechado, o escolhido na tela.</summary>
    private string Wanted()
    {
        var games = Games();
        return games.FirstOrDefault(g => g.Open)?.Id ?? games.FirstOrDefault(g => g.Id == _settings.Game)?.Id ?? "";
    }

    internal bool HasCoop(string game) => Games().Any(g => g.Id == game);

    /// <summary>O jogo de quem hospeda a sala daqui; nulo = é este computador, ou ele ainda não disse.</summary>
    internal string? HostGame => _lobby?.HostGame;

    /// <summary>A sala passou para outro jogo: a tela e as aparências também.</summary>
    internal void Moved(string game)
    {
        _game = game;
        _diary.Add($"a sala passou para {GameInstallers.Find(game)?.DisplayName ?? game}");
        Changed();
    }

    internal CoopSupport KnownSupport(string game) => _settings.Known.GetValueOrDefault(game, new());

    // Guarda o que o jogo sabe dividir, para as regras certas aparecerem com ele fechado.
    private void Learn(GameSession? session)
    {
        if (session is null || !Plays(session))
        {
            return;
        }

        var support = CoopSupport.Of(session.Capabilities);
        if (_settings.Known.GetValueOrDefault(session.Game) != support)
        {
            _settings = _settings with { Known = new Dictionary<string, CoopSupport>(_settings.Known) { [session.Game] = support } };
            try
            {
                Write();
            }
            catch (StudioException ex)
            {
                StudioDiagnostics.Write("coop.json", ex);
            }
        }
    }

    // Junta mudanças seguidas numa notificação só.
    private void Changed()
    {
        try
        {
            _notify.Change(100, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // o Studio está fechando
        }
    }

    private string? Unavailable() => _bridge switch
    {
        { Client: null } => "O ModBridge ainda está ligando.",
        { Session: { } s } when GameInstallers.Find(s.Game)?.HasCoop == true && !Plays(s) =>
            $"O mod instalado em {GameInstallers.Find(s.Game)!.DisplayName} não tem co-op: atualize na tela Jogar.",
        _ => null,
    };

    private async Task<CoopAddressesDto> AddressesAsync(CancellationToken ct) =>
        new(_bridge.Client is { } client ? [.. (await client.Coop.GetRoomAsync(ct)).Addresses] : []);

    private async Task<CoopPeekDto> PeekAsync(string invite, CancellationToken ct)
    {
        if (InviteLink.FromPasted(invite) is { } link)
        {
            return await PeekLinkAsync(link, ct);
        }

        if (_bridge.Client is not { } client)
        {
            throw new StudioException("O ModBridge ainda está ligando. Tente de novo em alguns segundos.");
        }

        CoopRoomCard card;
        try
        {
            card = CoopRoomCard.Read(await client.Coop.PeekAsync(invite.Trim(), ct));
        }
        catch (ModBridgeException ex)
        {
            throw new StudioException(ex.Message);
        }

        var about = card.About ?? new CoopAbout("", "", "", new CoopSupport());
        return Peek(card, about, Differences(about));
    }

    // Com o jogo fechado ainda não se sabe a versão dele: só o ModBridge é conferido.
    private IReadOnlyList<string> Differences(CoopAbout about)
    {
        if (about.Game.Length == 0)
        {
            return [];
        }

        var mine = _bridge.Session is { } session && session.Game == about.Game
            ? new SessionGame(session, Version).About
            : new CoopAbout(about.Game, about.GameVersion, Version, about.Support);
        return Games().Any(g => g.Id == about.Game) ? about.Differences(mine) : ["O seu ModBridge não tem co-op para este jogo: atualize-o."];
    }

    private static CoopPeekDto Peek(CoopRoomCard card, CoopAbout about, IReadOnlyList<string> differences)
    {
        return new CoopPeekDto(
            card.HostName, card.Players, card.MaxPlayers, GameInstallers.Find(about.Game)?.DisplayName ?? about.Game, about.GameVersion, about.ModBridge,
            card.Options, about.Support, differences, about.Game);
    }

    private async Task<CoopStateDto> EnterAsync(string busy, string? invite, string? game, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct))
        {
            throw new StudioException("Já está abrindo ou entrando numa sala.");
        }

        MeetingRoom? meeting = null;
        try
        {
            if (_lobby is not null)
            {
                throw new StudioException("Você já está numa sala.");
            }

            if (Unavailable() is { } reason)
            {
                throw new StudioException(reason);
            }

            (_busy, _ended) = (busy, null);
            _diary.Add(invite is null ? "abrindo a sala" : InviteLink.FromPasted(invite) is null ? "entrando pelo convite por código" : "entrando pelo link");
            _entering = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
            ct = _entering.Token;
            Changed();
            var link = invite is null ? null : InviteLink.FromPasted(invite);
            if (link is not null)
            {
                game = GameOf((await Meetings().PreviewAsync(link.Code, ct)).Jogo);
            }

            var client = _client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = _bridge.Client!.Address.ToString() }, ct);
            game = string.IsNullOrEmpty(game) && invite is not null && link is null ? CoopRoomCard.Read(await client.Coop.PeekAsync(invite.Trim(), ct)).About?.Game : game;
            game = string.IsNullOrEmpty(game) && link is null ? Wanted() : game ?? "";
            if (Games().All(g => g.Id != game))
            {
                throw new StudioException(game.Length == 0 && link is null ? "Escolha o jogo da sala." : "O seu ModBridge não tem co-op para o jogo desta sala: atualize-o.");
            }

            var seat = new CoopSeat(this, client, game);
            var here = await seat.LookAsync(ct);
            var name = PlayerName;
            await client.Coop.LeaveAsync(ct: ct); // sala que sobrou de um Studio que fechou
            CoopRoom room;
            if (invite is null)
            {
                var request = new CoopHostRequest
                {
                    Session = here.Session, PlayerName = name, Port = _settings.Port, Address = _settings.Address, MaxPlayers = CoopRoomSizes.Clean(_settings.MaxPlayers),
                };
                request.Requirements.Add(here.Needs.ToDictionary());
                room = await client.Coop.HostAsync(request, ct);
            }
            else
            {
                var request = new CoopJoinRequest { Session = here.Session, PlayerName = name, Invite = link is null ? invite.Trim() : "" };
                if (link is not null)
                {
                    meeting = await MeetingRoom.AskAsync(Meetings(), new BridgeMeeting(client), link, name, _settings.RelayOnly, ct);
                    Listen(meeting);
                    request.Meeting = await meeting.AdmittedAsync(ct);
                }

                // O link pode ser de antes de a sala trocar de jogo. Com o jogo fechado aqui, entra-se, e a sala diz qual é o de agora.
                request.Requirements.Add(here.Needs.Where(n => here.Session.Length > 0 || n.Key != CoopRequirements.Game).ToDictionary());
                room = await client.Coop.JoinAsync(request, ct);
            }

            var joined = new MeetingLink(new BridgeLink(client));
            await joined.UseAsync(meeting);
            (_link, meeting) = (joined, null);
            var lobby = new CoopLobby(seat, joined, room, here, _settings.Options);
            lobby.Changed += Changed;
            lobby.Log += Warn;
            lobby.Trace += text => StudioDiagnostics.Note("co-op", text);
            lobby.Closed += why =>
            {
                _ended = why;
                _diary.Add($"a sala acabou: {why}");
                _ = Task.Run(() => CloseAsync());
            };
            (_lobby, _seat, _game) = (lobby, seat, game);
            lobby.Start();
            _diary.Add(invite is null ? "sala aberta" : "entrou na sala");
        }
        catch (OperationCanceledException) when (_entering is { IsCancellationRequested: true })
        {
            await CloseAsync(meeting);
            throw new StudioException("Você desistiu de entrar.");
        }
        catch (Exception ex) when (ex is ModBridgeException or MeetingException)
        {
            _diary.Add($"parou: {ex.Message}");
            await CloseAsync(meeting);
            throw new StudioException(meeting is null ? ex.Message : MeetingErrors.NotLinked(ex.Message, meeting.NoRelay, _settings.RelayOnly));
        }
        catch
        {
            await CloseAsync(meeting);
            throw;
        }
        finally
        {
            Interlocked.Exchange(ref _entering, null)?.Dispose();
            _busy = null;
            _gate.Release();
            Changed();
        }

        return State();
    }

    private void Warn(string text)
    {
        _console.Write(ScriptLogLevel.Warning, "co-op", text);
        StudioDiagnostics.Note("co-op", text);
    }

    /// <summary>Uma partida nova, com os ajustes de agora.</summary>
    internal async Task<CoopPlay> PlayAsync(SessionGame game, string id, string save, ICoopLink link, CoopRoom room, CoopOptions options)
    {
        await CopySavesAsync(id);
        var s = _settings;
        var me = new CoopSelf
        {
            Name = PlayerName, Avatar = Wearing(id, game.Looks), TakeAll = s.TakeAll, AllNotices = s.AllNotices, Token = s.Token,
            ShareWorld = s.ShareWorld, ShareMilestones = s.ShareMilestones, TopicsOff = s.TopicsOff ?? [],
        };
        var play = new CoopPlay(game, link, room, me, options, LedgerPath(save), saves: new CoopSaveFolder(id, CopiesFolder),
            campaignPath: CampaignFile.PathOf(ModBridgeHome.PathOf(Path.Combine("coop", "campanhas")), id, save));
        play.UseSkin(SkinOf(id));
        return play;
    }

    private string SkinOf(string game) => SkinShelf.BodyOf(_settings.Skins, game, _settings.Skin.GetValueOrDefault(game));

    /// <summary>Guarda como o personagem daqui está agora, para usar depois com qualquer personagem deste jogo.</summary>
    private CoopStateDto KeepSkin(string name)
    {
        var body = Play().Body;
        try
        {
            _settings = _settings with { Skins = SkinShelf.Keep(_settings.Skins, _game, name ?? "", body) };
        }
        catch (ArgumentException e)
        {
            throw new StudioException(e.Message);
        }

        return SkinsChanged();
    }

    private CoopStateDto DropSkin(string name)
    {
        _settings = _settings with { Skins = SkinShelf.Drop(_settings.Skins, _lobby is null ? Wanted() : _game, name) };
        return SkinsChanged();
    }

    private CoopStateDto SkinsChanged()
    {
        _lobby?.Play?.UseSkin(SkinOf(_game));
        Write();
        return State();
    }

    /// <summary>O que a pessoa quer vestir: da lista do jogo ou, sem lista, o avatar.</summary>
    private string Wearing(string game, IReadOnlyList<CoopLook> looks) => looks.Count == 0 ? _settings.Avatar.Trim() : _settings.Looks.GetValueOrDefault(game, "");

    /// <param name="entering">A sala do link em que ainda não se entrou. Sai antes de o cliente do serviço fechar: é por ele que ela avisa.</param>
    private async Task CloseAsync(MeetingRoom? entering = null)
    {
        if (entering is not null)
        {
            await entering.DisposeAsync();
        }

        var lobby = Interlocked.Exchange(ref _lobby, null);
        _seat = null;
        var client = Interlocked.Exchange(ref _client, null);
        if (lobby is not null)
        {
            await lobby.DisposeAsync();
        }

        if (Interlocked.Exchange(ref _link, null) is { } link)
        {
            await link.DisposeAsync();
        }

        Interlocked.Exchange(ref _meetings, null)?.Dispose();
        if (client is not null)
        {
            await client.DisposeAsync();
        }

        Changed();
    }

    // O livro do loot é do save do host.
    private static string? LedgerPath(string saveId)
    {
        var clean = new string(saveId.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(80).ToArray());
        return clean.Length == 0 ? null : ModBridgeHome.PathOf(Path.Combine("coop", $"loot-{clean}.json"));
    }

    private async Task CopySavesAsync(string game)
    {
        if (!_settings.CopySaves || GameInstallers.Find(game) is not SkseInstaller skse)
        {
            return;
        }

        try
        {
            var folder = await Task.Run(() => SaveCopies.Copy(
                Path.Combine(skse.IniDirectory, "Saves"), ".ess", ModBridgeHome.PathOf(Path.Combine("coop", "saves")), DateTime.Now));
            if (folder is not null)
            {
                _console.Write(ScriptLogLevel.Info, "co-op", $"Saves copiados para {folder}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem a cópia de segurança não se entra: é ela que protege o save de quem joga.
            throw new StudioException($"Não foi possível copiar os seus saves antes de entrar: {ex.Message} Libere espaço, ou desligue a cópia nesta tela.");
        }
    }

    private CoopSettings Load()
    {
        CoopSettings? loaded = null;
        try
        {
            loaded = File.Exists(_file) ? JsonSerializer.Deserialize<CoopSettings>(File.ReadAllText(_file)) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            StudioDiagnostics.Write("coop.json", ex);
        }

        var settings = loaded ?? new CoopSettings();
        return settings.Token.Length >= 16 ? settings : settings with { Token = Guid.NewGuid().ToString("N") };
    }

    private CoopStateDto Save(CoopSettings p)
    {
        _settings = p with
        {
            Token = _settings.Token,
            Known = _settings.Known,
            Skins = _settings.Skins,
            Skin = (p.Skin ?? new Dictionary<string, string>()).Take(64).ToDictionary(l => Short(l.Key, 64), l => Short(l.Value, 32)),
            Game = Short(p.Game, 64),
            Name = Short(p.Name, 32),
            Avatar = Short(p.Avatar, 64),
            Looks = (p.Looks ?? new Dictionary<string, string>()).Take(64).ToDictionary(l => Short(l.Key, 64), l => Short(l.Value, 64)),
            Address = Short(p.Address, 64),
            Server = MeetingClient.Clean(p.Server)?.AbsoluteUri ?? "",
            Port = p.Port is 0 or >= 1024 and <= 65535 ? p.Port : 0,
            MaxPlayers = CoopRoomSizes.Clean(p.MaxPlayers),
            Options = (p.Options ?? new CoopOptions()).Clean(),
            TopicsOff = [.. (p.TopicsOff ?? []).Where(t => t is { Length: > 0 and <= 32 }).Distinct().Take(16)],
        };
        SyncLinks();
        if (_lobby is null && _busy is null)
        {
            Interlocked.Exchange(ref _meetings, null)?.Dispose(); // o endereço pode ter mudado
        }

        _lobby?.SetOptions(_settings.Options);
        if (_lobby?.Play is { } play)
        {
            play.SetSharing(_settings.ShareWorld, _settings.ShareMilestones);
            play.SetTopicsOff(_settings.TopicsOff);
            play.SetNotices(_settings.AllNotices);
            play.Wear(Wearing(_game, play.Looks));
            play.UseSkin(SkinOf(_game));
        }

        Write();
        return State();
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(ModBridgeHome.Directory);
            File.WriteAllText(_file, JsonSerializer.Serialize(_settings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível salvar: {ex.Message}");
        }
    }

    private static string Short(string? text, int max) => (text ?? "").Trim() is var t && t.Length > max ? t[..max] : t;
}
