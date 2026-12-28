// EstusGuard — bebe por você quando a vida fica baixa.
//
// Usa o item escolhido na barra rápida do jogo: deixe o frasco de Estus nela. Depois de um gole, só bebe de novo se a vida
// passar do limite de alívio, ou depois de Wait: sem frascos, não fica repetindo o gesto.

public sealed class EstusGuard : ModScript
{
    // Frações da vida cheia.
    private const double Danger = 0.35;
    private const double Relief = 0.6;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);

    private DateTimeOffset _lastSip = DateTimeOffset.MinValue;

    public override async Task OnTick(ScriptContext ctx)
    {
        if (!ctx.Time.Every("vida", TimeSpan.FromMilliseconds(200))
            || !ctx.Session.Capabilities.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerUseItem))
        {
            return;
        }

        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
            if (!me.Alive || me.MaxHealth <= 0)
            {
                return;
            }

            var health = me.Health / me.MaxHealth;
            if (health >= Relief)
            {
                _lastSip = DateTimeOffset.MinValue;
            }

            if (health > Danger || DateTimeOffset.UtcNow - _lastSip < Wait)
            {
                return;
            }

            _lastSip = DateTimeOffset.UtcNow;
            await ctx.Session.Player.UseItemAsync(ct: ctx.CancellationToken);
            ctx.Log.Info($"vida em {health:P0}: gole nº {ctx.State.Increment("goles")}.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"sem partida agora: {ex.Message}");
        }
    }
}
