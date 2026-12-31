using ModBridge.Authoring;
using ModBridge.Authoring.Avatars;
using ModBridge.Installers;
using ModBridge.Protocol.V1;
using ModBridge.Runtime;
using ModBridge.Sdk;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// O que o painel Blender faz no jogo aberto (<c>avatar/*</c>): largar um objeto do usuário na frente do jogador e trocar a
/// aparência da companheira, inclusive voltar à do jogo. A escolha fica na memória do parceiro: sem isso, o script poria a skin
/// de volta na próxima chegada.
/// </summary>
internal sealed class AvatarLiveService
{
    private const string Reopen = "O jogo só lê os itens novos ao abrir: feche o jogo, clique em \"Copiar para o jogo\" e abra de novo.";

    private readonly BridgeService _bridge;
    private readonly MemoryStudioService _memory;
    private readonly AvatarStore _store = new(ModBridgeHome.Directory, () => GameInstallers.All.OfType<SkseInstaller>().FirstOrDefault(g => g.Skse.Avatars is not null)?.AvatarPlugin);

    public AvatarLiveService(JsonRpcHost rpc, BridgeService bridge, MemoryStudioService memory)
    {
        _bridge = bridge;
        _memory = memory;
        rpc.Handle<AvatarNameParams, AvatarLiveResultDto>("avatar/drop", (p, ct) => AuthoringErrors.Run(() => DropAsync(p.Name, ct)));
        rpc.Handle<AvatarNameParams, AvatarLiveResultDto>("avatar/appearance", (p, ct) => AuthoringErrors.Run(() => AppearanceAsync(p.Name, ct)));
    }

    private async Task<AvatarLiveResultDto> DropAsync(string name, CancellationToken ct)
    {
        var item = await Task.Run(() => _store.Items().FirstOrDefault(i => i.Name == name), ct)
                   ?? throw new AuthoringException($"Objeto não encontrado: {name}.");
        var session = RequireGame();
        try
        {
            var player = await session.Player.GetLocalAsync(ct);
            var (x, y, z) = DropPoint.InFront(player.Position.X, player.Position.Y, player.Position.Z, player.Rotation?.Yaw ?? 0, item.SizeM);
            await session.World.SpawnEntityAsync(item.FormKey, new Vec3 { X = x, Y = y, Z = z }, ct: ct);
            return new AvatarLiveResultDto($"\"{item.Title}\" caiu na sua frente.");
        }
        catch (ModBridgeNotFoundException)
        {
            throw new AuthoringException($"O jogo aberto ainda não conhece \"{item.Title}\". {Reopen}");
        }
        catch (ModBridgeException ex)
        {
            throw new AuthoringException($"O jogo não criou o objeto: {ex.Message}", ex);
        }
    }

    private async Task<AvatarLiveResultDto> AppearanceAsync(string avatar, CancellationToken ct)
    {
        var plain = avatar is "default";
        var session = RequireGame();
        try
        {
            var companions = (await session.Companions.ListAsync(ct)).Where(c => c.Alive).ToList();
            if (companions.Count == 0)
            {
                throw new AuthoringException("Não há companheira no jogo agora: rode o projeto dela e tente de novo.");
            }

            foreach (var companion in companions)
            {
                await session.Companions.SetAppearanceAsync(companion.Id, avatar, ct);
            }
        }
        catch (ModBridgeInvalidArgumentException)
        {
            throw new AuthoringException($"O jogo aberto ainda não conhece \"{avatar}\". {Reopen}");
        }
        catch (ModBridgeException ex)
        {
            throw new AuthoringException($"O jogo não trocou a aparência: {ex.Message}", ex);
        }

        await _memory.RememberAppearanceAsync(avatar, ct);
        return new AvatarLiveResultDto(plain ? "Skin descarregada: a companheira está com a aparência do jogo." : $"A companheira está com \"{avatar}\".");
    }

    private GameSession RequireGame() =>
        _bridge.Session is { } session && GameInstallers.Find(session.Game) is SkseInstaller { Skse.Avatars: not null }
            ? session
            : throw new AuthoringException("Nenhum jogo que aceite avatares está conectado: abra o jogo pelo SKSE, carregue um save e escolha a sessão no Studio.");
}
