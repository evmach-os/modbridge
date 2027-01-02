using System.IO;
using ModBridge.Coop;
using ModBridge.Coop.Rules;
using ModBridge.Installers;
using ModBridge.Protocol.V1;
using ModBridge.Runtime;
using ModBridge.Sdk;

namespace ModBridge.Studio.Services;

/// <summary>O jogo deste computador para a sala: aberto, fechado, reaberto ou trocado por outro (<see cref="RoomGame"/>).</summary>
internal sealed class CoopSeat(CoopStudioService studio, ModBridgeClient client, string game) : ICoopSeat
{
    private readonly RoomGame _room = new(game, studio.HasCoop);
    private GameSession? _session;
    private SessionGame? _open;
    private CoopStage _stage;
    private DateTimeOffset _seen;
    private string _save = "";
    private string? _mod;

    /// <summary>A sessão de agora; vazia = o jogo está fechado.</summary>
    public string SessionId => _session?.Id ?? "";

    /// <inheritdoc/>
    public async Task<CoopHere> LookAsync(CancellationToken ct)
    {
        var open = (await client.ListSessionsAsync(ct)).Select(s => (s.Id, s.Game)).ToList();
        var (before, id) = (_room.Game, _room.Look(open, studio.HostGame));
        if (_room.Game != before)
        {
            studio.Moved(_room.Game);
        }

        if (id != _session?.Id)
        {
            _session = id is null ? null : await client.GetSessionAsync(id, ct);
            _open = _session is null ? null : new SessionGame(_session, CoopStudioService.Version);
            _mod = _session is null ? null : await Task.Run(ModVersion, ct); // com o jogo aberto, ela não muda
            (_stage, _save) = (CoopStage.Closed, "");
        }

        var player = false;
        if (_session is { } session)
        {
            try
            {
                await session.Player.GetLocalAsync(ct);
                _save = (await session.World.GetAsync(ct: ct)).SaveId;
                (player, _seen) = (true, DateTimeOffset.UtcNow);
            }
            catch (ModBridgeException)
            {
                // no menu, ou carregando
            }
        }

        _stage = StageRules.Next(_session is not null, player, _stage, DateTimeOffset.UtcNow - _seen);
        return _session is null
            ? new CoopHere(_stage, "", "", CoopRequirements.Closed(_room.Game, CoopStudioService.Version), new CoopAbout(_room.Game, "", CoopStudioService.Version, studio.KnownSupport(_room.Game)))
            : new CoopHere(_stage, _session.Id, _stage == CoopStage.Menu ? "" : _save, CoopRequirements.Of(_session.Info, CoopStudioService.Version, _mod), _open!.About);
    }

    // Em mais de um lugar com versões diferentes (perfis do mesmo jogo), não se sabe qual está aberta.
    private string? ModVersion()
    {
        var found = GameInstallers.Find(_room.Game)?.Detect().Targets.Select(t => t.InstalledModVersion).OfType<string>().Distinct().ToList();
        return found is [var only] ? only : null;
    }

    /// <inheritdoc/>
    public Task<CoopPlay> OpenAsync(ICoopLink link, CoopRoom room, CoopOptions options, CancellationToken ct) =>
        _open is { } open ? studio.PlayAsync(open, _room.Game, _save, link, room, options) : throw new StudioException("O jogo fechou.");

    /// <inheritdoc/>
    public Task SayAsync(string text, CancellationToken ct) => _open?.NoticeAsync(text, ct) ?? Task.CompletedTask;
}

/// <summary>A cópia antes de o progresso dos amigos entrar: a pasta vem do instalador do jogo ou, sem ela, do próprio jogo.</summary>
internal sealed class CoopSaveFolder(string game, string copies) : ICoopSaves
{
    /// <inheritdoc/>
    public Task<string> CopyAsync(CoopSaveSource? told, CancellationToken ct) => Task.Run(() =>
    {
        var found = (GameInstallers.Find(game) as IGameSaves)?.FindSaves() ?? (told is null ? null : new GameSaves(told.Directory, told.Files))
                    ?? throw new IOException("O mod deste jogo não diz onde ficam os saves.");
        return SaveBackups.Create(game, found.Directory, found.Files, copies, DateTimeOffset.Now).Folder;
    }, ct);
}
