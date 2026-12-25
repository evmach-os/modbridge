// PauseByParameter — ação de evento "entity.parameters_changed": pausa/retoma pelo avatar.
//
// - MB_Pausar (bool, um toggle do seu avatar): true = pausa, false = retoma;
// - AFK (bool, do VRChat): ficou ausente → pausa; voltou → retoma, mas só se foi o AFK que pausou (uma pausa pelo
//   toggle ou pelo botão continua valendo).

[OnEvent("entity.parameters_changed")]
public sealed class PauseByParameter : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.TryGetChangedParameter<bool>(Guide.PauseParameter, out var pause))
        {
            Guide.ApplyPause(ctx, pause, $"toggle {Guide.PauseParameter}");
        }

        if (e.TryGetChangedParameter<bool>(Guide.AfkParameter, out var afk))
        {
            if (afk)
            {
                Guide.ApplyPause(ctx, true, "AFK");
            }
            else if (Guide.PauseReason == "AFK")
            {
                Guide.ApplyPause(ctx, false, "voltou do AFK");
            }
        }

        return Task.CompletedTask;
    }
}
