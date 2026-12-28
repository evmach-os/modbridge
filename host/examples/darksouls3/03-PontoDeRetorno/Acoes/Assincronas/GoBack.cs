// GoBack — ação "ponto": marca onde você está e, nas próximas vezes, leva você de volta.
//
// O argumento "marcar" (true) troca o lugar marcado. A volta só vale na mesma área do mundo, porque o jogo carrega uma de cada vez,
// e sem inimigos por perto. O lugar fica em ctx.State e continua valendo depois de fechar o jogo.

[Action("ponto", Description = "Marca este lugar; depois, volta a ele. Com marcar = true, marca de novo.")]
public sealed class GoBack : IAsyncAction
{
    private const double CalmRadius = 12;

    /// <summary>O lugar marcado.</summary>
    public sealed record Point(string World, string Place, double X, double Y, double Z);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.HasAll(
                CapabilityNames.PlayerQuery, CapabilityNames.PlayerTeleport, CapabilityNames.WorldQuery, CapabilityNames.NpcQuery))
        {
            ctx.Log.Warn("a sessão não tem player.teleport e as leituras que esta ação usa.");
            return;
        }

        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ct);
            var world = await ctx.Session.World.GetAsync(ct: ct);
            var point = ctx.State.Get<Point?>("ponto", null);
            if (point is null || args.Get("marcar", false))
            {
                point = new Point(world.World, NameOf(world), me.Position.X, me.Position.Y, me.Position.Z);
                ctx.State.Set("ponto", point);
                ctx.Log.Info($"lugar marcado: {point.Place}. Rode de novo para voltar aqui.");
                return;
            }

            if (world.World != point.World)
            {
                ctx.Log.Warn($"o lugar marcado fica em {point.Place}, e você está em {NameOf(world)}. Vá até lá primeiro.");
                return;
            }

            var near = await ctx.Session.Npcs.ListAsync(me.Position, CalmRadius, ct: ct);
            if (near.Any(n => n.Alive))
            {
                ctx.Log.Warn("há alguém por perto: afaste-se antes de voltar.");
                return;
            }

            await ctx.Session.Player.TeleportAsync(new Vec3 { X = point.X, Y = point.Y, Z = point.Z }, ct: ct);
            ctx.Log.Info($"de volta a {point.Place}.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu agora: {ex.Message}");
        }
    }

    /// <summary>O nome do lugar, quando o jogo diz.</summary>
    private static string NameOf(WorldState world) =>
        world.Extra.TryGetValue("place", out var place) && place.StringValue.Length > 0 ? place.StringValue : world.World;
}
