// OnTaskFinished — ação de evento "player.task_finished": chegou ao ponto (path) → ativa o objeto de lá; terminou o
// activate → registra (memória) e libera a próxima volta.

[OnEvent("player.task_finished")]
public sealed class OnTaskFinished : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var action = e.GetString("action");
        var success = e.GetBool("success") ?? false;
        var point = Hero.Find(ctx.State.Get<string?>("indo", null));
        if (action == "path" && success && point is not null)
        {
            Hero.Visited(ctx, point);
            try
            {
                await ctx.Session.Player.ActivateAsync(point.ObjectId, ct: ctx.CancellationToken);
                return; // espera o fim do activate
            }
            catch (ModBridgeException ex)
            {
                ctx.Log.Info($"não deu para ativar em {point.Name}: {ex.Message}");
            }
        }
        else if (action == "activate")
        {
            ctx.Log.Info(success
                ? $"ativei {e.GetString("target")} ({e.GetString("kind")}: {e.GetString("state") ?? "-"})."
                : $"não deu para ativar: {e.GetString("reason")}.");
        }
        else if (!success)
        {
            ctx.Log.Info($"{action} falhou: {e.GetString("reason")}.");
        }

        Hero.SetBusy(false);
    }
}
