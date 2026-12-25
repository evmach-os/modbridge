// CallFriend — chama o companheiro "Amigo" e faz ele seguir o jogador.
//
// Precisa de companion.spawn (e companion.control para seguir). Depois de um hot reload, reaproveita o mesmo
// companheiro: o ID fica em ctx.State. Ao parar o projeto (não numa recarga), o companheiro vai embora.
// A conversa fica em Eventos/companion.interact/OnFriendInteract.cs.

public sealed class CallFriend : ModScript
{
    public const string FriendName = "Amigo";
    private const string FollowSlot = "seguir";

    private string? _friendId;

    public override async Task OnStart(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionSpawn))
        {
            ctx.Log.Warn("a sessão não tem companion.spawn: não há companheiro para chamar.");
            return;
        }

        var ct = ctx.CancellationToken;
        var savedId = ctx.State.Get<string?>("amigo", null);
        var existing = await ctx.Session.Companions.ListAsync(ct);
        var friend = existing.FirstOrDefault(c => c.Id == savedId)
                     ?? existing.FirstOrDefault(c => c.Name == FriendName);
        if (friend is null)
        {
            friend = await ctx.Session.Companions.SpawnAsync(name: FriendName, ct: ct);
            ctx.Log.Info($"{FriendName} chegou: {friend.Describe()}");
        }
        else
        {
            ctx.Log.Info($"{FriendName} continua por aqui ({friend.Id}).");
        }

        _friendId = friend.Id;
        ctx.State.Set("amigo", friend.Id);

        if (caps.Has(CapabilityNames.CompanionControl))
        {
            // Comportamento pronto da biblioteca de comandos: segue o jogador até ser cancelado.
            ctx.Commands.Run(ctx.Commands.FollowPlayer(friend.Id, minDistance: 2, maxDistance: 8), FollowSlot);
        }

        ctx.Log.Info("interaja com o companheiro para conversar (no mock: Player.UseItem olhando para ele).");
    }

    public override async Task OnStop(ScriptContext ctx)
    {
        // Numa recarga o Amigo fica no mundo e a versão nova reaproveita (o ID está no estado).
        if (ctx.StopReason != ScriptStopReason.Shutdown || _friendId is null)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.DespawnAsync(_friendId, ctx.CancellationToken);
            ctx.State.Remove("amigo");
            ctx.Log.Info($"{FriendName} foi embora. Até a próxima!");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para dispensar o companheiro: {ex.Message}");
        }
    }
}
