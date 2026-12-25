// HearSomething — ação de evento "sound.played": o protagonista ouve e olha para o som.
//
// O evento chega para cada som tocado no mundo (capacidade perception.hearing): data "sound", "position", "volume"
// e "category" ("hostile", "neutral", "player", "voice", "block", "ambient"...). Aqui:
// - ignora os sons do próprio jogador (passos) e os que estão longe (mais de 16 m);
// - som "hostile" (gemido de zumbi, chiado de aranha...) vira estímulo de perigo na mente (fica em alerta);
// - se a mente está calma ou em alerta, VIRA A CÂMERA para o som (no máximo a cada 1,5 s). Fugindo ou lutando, a
//   atenção está em outro lugar: o som só fica registrado.
// Só categorias de "alguém" chamam a atenção (hostile, neutral, player, voice): blocos, música e ambiente não.

[OnEvent("sound.played")]
public sealed class HearSomething : IEventHandler
{
    private const double HearingRange = 16;
    private static readonly HashSet<string> Interesting = new(StringComparer.Ordinal) { "hostile", "neutral", "player", "voice" };

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var playerId = Mind.PlayerId;
        var position = e.GetVec3("position");
        if (playerId is null || e.SourceId == playerId || position is null)
        {
            return;
        }

        var category = e.GetString("category") ?? string.Empty;
        if (!Interesting.Contains(category))
        {
            return;
        }

        var caps = ctx.Session.Capabilities;
        var ct = ctx.CancellationToken;
        EntityState me;
        try
        {
            me = await ctx.Session.Player.GetLocalAsync(ct);
        }
        catch (ModBridgeException)
        {
            return; // sem jogador agora: nada a ouvir
        }

        var sound = e.ToHeardSound(me.Position);
        if (sound is null || me.Position is null || sound.Distance > HearingRange)
        {
            return;
        }

        var dangerous = category == "hostile";
        Mind.RegisterSound(position, dangerous);
        if (dangerous)
        {
            ctx.State.Increment("sonsPerigosos");
        }

        var state = Mind.State;
        if (state is not (MindState.Calm or MindState.Alert)
            || !caps.Has(CapabilityNames.PlayerLook)
            || !ctx.Time.Every("virarParaSom", TimeSpan.FromMilliseconds(1500)))
        {
            return;
        }

        try
        {
            await ctx.Session.Player.LookAtAsync(position, ct: ct);
            ctx.Log.Info($"ouvi {sound.Sound} ({category}) a {sound.Distance:0.0} m: olhando para lá{(dangerous ? " — parece perigoso" : string.Empty)}.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para virar para o som: {ex.Message}");
        }
    }
}
