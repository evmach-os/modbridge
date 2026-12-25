// OnCommand — ação de evento "player.chat" (só do próprio jogador): "!ativar [id]" (o que está na mira, ou o objeto) e
// "!ir x y z" (anda até o ponto pelo piloto automático).

[OnEvent("player.chat")]
public sealed class OnCommand : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var parts = (e.GetString("message") ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return;
        }

        switch (parts[0].ToLowerInvariant())
        {
            case "!ativar" or "!abrir":
                await Hero.ActivateAsync(ctx, parts.Length > 1 ? parts[1] : null);
                break;

            case "!ir" when parts.Length == 4
                            && double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var x)
                            && double.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out var y)
                            && double.TryParse(parts[3], System.Globalization.CultureInfo.InvariantCulture, out var z):
                try
                {
                    await ctx.Session.Player.PathAsync(new Vec3(x, y, z), arriveDistance: 1.5, ct: ctx.CancellationToken);
                }
                catch (ModBridgeException ex)
                {
                    ctx.Log.Info($"não deu para ir: {ex.Message}");
                }

                break;
        }
    }
}
