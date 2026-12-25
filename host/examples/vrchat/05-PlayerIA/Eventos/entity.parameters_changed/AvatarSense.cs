// AvatarSense — ação de evento "entity.parameters_changed": os parâmetros do avatar como sentidos do Player IA.
//
// - AFK (do VRChat, só leitura): AFK conta como descanso (o cansaço cai) e a exploração para;
// - Seated (do VRChat): sentado (entra no estado que a IA vê);
// - VelocityMagnitude (do VRChat): a velocidade, assim que muda — é por ela que a habilidade andar sabe se o avatar saiu
//   do lugar ou bateu em algo (andar às cegas).
// O resto (gestos, toggles seus) só entra na lista de parâmetros que a habilidade gesto pode usar (pela sondagem).
// O evento chega agrupado (a cada 50 ms) e só com o que mudou; tudo aqui é rápido e não chama o jogo.

[OnEvent("entity.parameters_changed")]
public sealed class AvatarSense : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.TryGetChangedParameter<bool>(Avatar.AfkParameter, out var afk) && Avatar.SetAfk(afk))
        {
            ctx.Log.Info(afk
                ? "o VRChat marcou AFK: conta como descanso, e ele não sai explorando."
                : "voltou do AFK.");
        }

        if (e.TryGetChangedParameter<bool>(Avatar.SeatedParameter, out var seated) && Avatar.SetSeated(seated))
        {
            ctx.Log.Debug(seated ? "sentou." : "levantou.");
        }

        if (e.TryGetChangedParameter<double>(Avatar.SpeedParameter, out var speed))
        {
            Avatar.RecordSpeed(speed);
        }

        return Task.CompletedTask;
    }
}
