// ControlRestored — ação de evento "companion.control_restored": o jogo soltou a Brisa. A ordem anterior NÃO volta
// sozinha: o host reaplica o modo (seguir/esperar/acampar) e retoma o objeto que ela ia usar (Aventura.Resume).

[OnEvent("companion.control_restored")]
public sealed class ControlRestored : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e) =>
        e.SourceId == Aventura.Id ? ResumeAsync(ctx, e.GetString("cause") ?? "game") : Task.CompletedTask;

    /// <summary>De volta ao host: modo e tarefa interrompida. Idempotente (o estado e o evento podem chegar os dois).</summary>
    public static async Task ResumeAsync(ScriptContext ctx, string cause)
    {
        if (Aventura.Held is null)
        {
            return;
        }

        Aventura.Held = null;
        ctx.Log.Info($"o jogo soltou a {Aventura.Name} (depois de {cause}): volto ao modo \"{Aventura.Mode}\".");
        await Aventura.ApplyModeAsync(ctx);
        if (Aventura.Resume is { } target)
        {
            Aventura.Resume = null;
            ctx.Actions.Run("usar-objeto", ActionArgs.Of(("alvo", target)));
        }

        if (cause == "downed")
        {
            await Aventura.CommentAsync(ctx, "Ufa... de pé de novo.");
        }
    }
}
