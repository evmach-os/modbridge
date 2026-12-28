using System.IO;
using System.Text.Json;
using ModBridge.Coop;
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
    public string Name { get; init; } = "";

    public string Avatar { get; init; } = "";

    public bool TakeAll { get; init; } = true;

    /// <summary>Endereço a pôr no convite (vazio = o melhor).</summary>
    public string Address { get; init; } = "";

    public uint Port { get; init; }

    public bool CopySaves { get; init; } = true;

    /// <summary>Quantos cabem na próxima sala, contando o host.</summary>
    public uint MaxPlayers { get; init; } = CoopRoomSizes.Default;

    public CoopOptions Options { get; init; } = new();

    /// <summary>Dividir portas, atalhos e alavancas (§26.8).</summary>
    public bool ShareWorld { get; init; } = true;

    /// <summary>Dividir chefes derrotados e lugares de descanso.</summary>
    public bool ShareMilestones { get; init; } = true;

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
internal sealed record CoopStateDto(string? Unavailable, string? Busy, CoopView? Room, CoopSettings Settings, string? Ended, CoopSupport Support);

internal sealed record CoopJoinParams(string Invite);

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
internal sealed record CoopPeekDto(
    string HostName, uint Players, uint MaxPlayers, string Game, string GameVersion, string ModBridge, CoopOptions? Options, CoopSupport Support, IReadOnlyList<string> Differences);

internal sealed record CoopPeerParams(uint Peer, bool Accept);

internal sealed record CoopChatParams(string Text);

/// <summary>Uma cópia dos saves, para a tela. <paramref name="Id"/> = o nome da pasta.</summary>
internal sealed record CoopSaveCopyDto(string Game, string GameName, string Id, long AtMs, string Folder);

internal sealed record CoopSaveCopiesDto(IReadOnlyList<CoopSaveCopyDto> Copies);

internal sealed record CoopRestoreParams(string Game, string Id);

internal sealed record CoopTakeParams(uint Key, string? Id, IReadOnlyList<LootItem>? Items);

internal sealed record CoopAddressesDto(IReadOnlyList<string> Addresses);

/// <summary>
/// A tela "Jogar com amigos" (<c>coop/*</c>): abre a sala ou entra nela e liga o jogo às regras de <c>ModBridge.Coop</c>. Usa
/// uma ligação própria com o bridge, para a sala não cair se a sessão do Studio for trocada.
/// </summary>
internal sealed class CoopStudioService : IAsyncDisposable
{
    private static readonly string s_version = typeof(CoopStudioService).Assembly.GetName().Version?.ToString(3) ?? "?";

    private readonly JsonRpcHost _rpc;
    private readonly BridgeService _bridge;
    private readonly ConsoleSink _console;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _file = ModBridgeHome.PathOf("coop.json");
    private readonly System.Threading.Timer _notify;
    private CoopSettings _settings;
    private ModBridgeClient? _client;
    private CoopPlay? _play;
    private CoopSupport _support = new();
    private string _session = "";
    private string? _busy;
    private string? _ended;

    public CoopStudioService(JsonRpcHost rpc, BridgeService bridge, ConsoleSink console)
    {
        (_rpc, _bridge, _console) = (rpc, bridge, console);
        _settings = Load();
        _notify = new System.Threading.Timer(_ => _rpc.Notify("coop/changed", State()));
        _bridge.SessionChanged += _ => Changed();
        FriendsVoice.Relay = (session, companion, chunk) => _play is { } play && session == _session ? play.RelayVoice(companion, chunk) : 0;

        rpc.Handle<CoopStateDto>("coop/state", _ => Task.FromResult(State()));
        rpc.Handle<CoopAddressesDto>("coop/addresses", AddressesAsync);
        rpc.Handle<CoopSettings, CoopStateDto>("coop/save", (p, _) => Task.FromResult(Save(p)));
        rpc.Handle<CoopStateDto>("coop/host", ct => EnterAsync("opening", null, ct));
        rpc.Handle<CoopJoinParams, CoopStateDto>("coop/join", (p, ct) => EnterAsync("joining", p.Invite, ct));
        rpc.Handle<CoopJoinParams, CoopPeekDto>("coop/peek", (p, ct) => PeekAsync(p.Invite, ct));
        rpc.Handle<CoopStateDto>("coop/leave", async _ =>
        {
            if (_play is { } play)
            {
                await play.LeaveAsync();
            }

            return State();
        });
        rpc.Handle<CoopPeerParams, CoopStateDto>("coop/approve", async (p, ct) =>
        {
            await Room().ApproveAsync(p.Peer, p.Accept, ct);
            return State();
        });
        rpc.Handle<CoopPeerParams, CoopStateDto>("coop/kick", async (p, ct) =>
        {
            await Room().KickAsync(p.Peer, ct);
            return State();
        });
        rpc.Handle<CoopPeerParams, CoopStateDto>("coop/answerVisit", (p, _) => Do(r => r.AnswerVisit(p.Peer, p.Accept)));
        rpc.Handle<CoopStateDto>("coop/visit", _ => Do(r => r.Visit()));
        rpc.Handle<CoopChatParams, CoopStateDto>("coop/chat", (p, _) => Do(r => r.Chat(p.Text)));
        rpc.Handle<CoopSaveCopiesDto>("coop/saveCopies", _ => Task.Run(SaveCopiesDto));
        rpc.Handle<CoopRestoreParams, CoopSaveCopiesDto>("coop/restoreSave", (p, _) => Task.Run(() => RestoreSave(p)));
        rpc.Handle<CoopTakeParams, CoopStateDto>("coop/take", (p, _) => Do(r => r.Take(new LootRef(p.Key, p.Id ?? ""), p.Items)));
    }

    /// <summary>Os amigos na sala, para o diagnóstico.</summary>
    public IReadOnlyList<(string Name, uint RttMs, bool Ready)> Friends =>
        _play?.View.Players.Where(p => !p.Self).Select(p => (p.Name, p.RttMs, p.Connected)).ToList() ?? [];

    public async ValueTask DisposeAsync()
    {
        FriendsVoice.Relay = null;
        if (_play is { } play)
        {
            await play.LeaveAsync();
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

    /// <summary>A cópia antes de o progresso dos amigos entrar: a pasta vem do instalador do jogo ou, sem ela, do próprio jogo.</summary>
    private sealed class Saves(string game) : ICoopSaves
    {
        public Task<string> CopyAsync(CoopSaveSource? told, CancellationToken ct) => Task.Run(() =>
        {
            var found = (GameInstallers.Find(game) as IGameSaves)?.FindSaves() ?? (told is null ? null : new GameSaves(told.Directory, told.Files))
                        ?? throw new IOException("O mod deste jogo não diz onde ficam os saves.");
            return SaveBackups.Create(game, found.Directory, found.Files, CopiesFolder, DateTimeOffset.Now).Folder;
        }, ct);
    }

    private CoopPlay Room() => _play ?? throw new StudioException("Não há sala aberta.");

    private Task<CoopStateDto> Do(Action<CoopPlay> action)
    {
        action(Room());
        return Task.FromResult(State());
    }

    private CoopStateDto State() => new(Unavailable(), _busy, _play?.View, _settings with { Token = "" }, _ended,
        _play is null && _bridge.Session is { } session ? CoopSupport.Of(session.Capabilities) : _support);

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

    private string? Unavailable() => _bridge.Session switch
    {
        null => "Abra o jogo com o mod instalado e carregue um save.",
        { Game: "minecraft" } => "O Minecraft já tem multiplayer: abra o mundo para a rede (LAN) ou use um servidor.",
        { } s when !s.Capabilities.Has(CapabilityNames.CoopPuppet) && !s.Capabilities.Has(CapabilityNames.CoopProgress) => $"O mod instalado em {s.Game} não tem co-op: atualize em \"Jogos e mods\".",
        _ => null,
    };

    private async Task<CoopAddressesDto> AddressesAsync(CancellationToken ct) =>
        new(_bridge.Client is { } client ? [.. (await client.Coop.GetRoomAsync(ct)).Addresses] : []);

    private async Task<CoopPeekDto> PeekAsync(string invite, CancellationToken ct)
    {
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
        IReadOnlyList<string> differences = card.About is not null && _bridge.Session is { } session
            ? about.Differences(new SessionGame(session, s_version).About)
            : [];
        return new CoopPeekDto(
            card.HostName, card.Players, card.MaxPlayers, GameInstallers.Find(about.Game)?.DisplayName ?? about.Game, about.GameVersion, about.ModBridge,
            card.Options, about.Support, differences);
    }

    private async Task<CoopStateDto> EnterAsync(string busy, string? invite, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct))
        {
            throw new StudioException("Já está abrindo ou entrando numa sala.");
        }

        try
        {
            if (_play is not null)
            {
                throw new StudioException("Você já está numa sala.");
            }

            if (Unavailable() is { } reason)
            {
                throw new StudioException(reason);
            }

            (_busy, _ended) = (busy, null);
            Changed();
            var current = _bridge.Session!;
            var name = _settings.Name.Trim() is { Length: > 0 } n ? n : "Jogador";
            await CopySavesAsync(current.Game);

            var client = _client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = current.Client.Address.ToString() }, ct);
            var session = await client.GetSessionAsync(current.Id, ct);
            var world = await session.World.GetAsync(ct: ct);
            var requirements = CoopRequirements.Of(session.Info, s_version);
            await client.Coop.LeaveAsync(ct: ct); // sala que sobrou de um Studio que fechou
            CoopRoom room;
            if (invite is null)
            {
                var request = new CoopHostRequest
                {
                    Session = session.Id, PlayerName = name, Port = _settings.Port, Address = _settings.Address, MaxPlayers = CoopRoomSizes.Clean(_settings.MaxPlayers),
                };
                request.Requirements.Add(requirements);
                room = await client.Coop.HostAsync(request, ct);
            }
            else
            {
                var request = new CoopJoinRequest { Session = session.Id, PlayerName = name, Invite = invite.Trim() };
                request.Requirements.Add(requirements);
                room = await client.Coop.JoinAsync(request, ct);
            }

            var me = new CoopSelf { Name = name, Avatar = _settings.Avatar.Trim(), TakeAll = _settings.TakeAll, Token = _settings.Token, ShareWorld = _settings.ShareWorld, ShareMilestones = _settings.ShareMilestones };
            var game = new SessionGame(session, s_version);
            _support = game.About.Support;
            var play = new CoopPlay(game, new BridgeLink(client), room, me, _settings.Options, LedgerPath(world.SaveId), saves: new Saves(session.Game));
            play.Changed += Changed;
            play.Log += text => _console.Write(ScriptLogLevel.Warning, "co-op", text);
            play.Closed += why =>
            {
                _ended = why;
                _ = Task.Run(CloseAsync);
            };
            (_play, _session) = (play, session.Id);
            play.Start();
        }
        catch (ModBridgeException ex)
        {
            await CloseAsync();
            throw new StudioException(ex.Message);
        }
        catch
        {
            await CloseAsync();
            throw;
        }
        finally
        {
            _busy = null;
            _gate.Release();
            Changed();
        }

        return State();
    }

    private async Task CloseAsync()
    {
        var play = Interlocked.Exchange(ref _play, null);
        var client = Interlocked.Exchange(ref _client, null);
        if (play is not null)
        {
            await play.DisposeAsync();
        }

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
        if (!_settings.CopySaves || GameInstallers.Find(game) is not SkyrimInstaller skyrim)
        {
            return;
        }

        try
        {
            var folder = await Task.Run(() => SaveCopies.Copy(
                Path.Combine(skyrim.IniDirectory, "Saves"), ".ess", ModBridgeHome.PathOf(Path.Combine("coop", "saves")), DateTime.Now));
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
            Name = Short(p.Name, 32),
            Avatar = Short(p.Avatar, 64),
            Address = Short(p.Address, 64),
            Port = p.Port is 0 or >= 1024 and <= 65535 ? p.Port : 0,
            MaxPlayers = CoopRoomSizes.Clean(p.MaxPlayers),
            Options = (p.Options ?? new CoopOptions()).Clean(),
        };
        _play?.SetOptions(_settings.Options);
        _play?.SetSharing(_settings.ShareWorld, _settings.ShareMilestones);
        try
        {
            Directory.CreateDirectory(ModBridgeHome.Directory);
            File.WriteAllText(_file, JsonSerializer.Serialize(_settings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new StudioException($"Não foi possível salvar: {ex.Message}");
        }

        return State();
    }

    private static string Short(string? text, int max) => (text ?? "").Trim() is var t && t.Length > max ? t[..max] : t;
}
