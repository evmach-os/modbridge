// ControlReleased — ação de evento "companion.control_released": o jogo pegou a Brisa (data "cause": dialogue, scene,
// load, downed, game). A ação em andamento terminou com "interrupted"; a partir de agora toda ordem dá UNAVAILABLE.
// O script só anota e espera — sem brigar com o jogo.

[OnEvent("companion.control_released")]
public sealed class ControlReleased : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.SourceId != Aventura.Id)
        {
            return Task.CompletedTask;
        }

        Aventura.Held = e.GetString("cause") ?? "game";
        ctx.Log.Info($"o jogo pegou a {Aventura.Name} ({Aventura.Held}): espero o control_restored.");
        return Task.CompletedTask;
    }
}
