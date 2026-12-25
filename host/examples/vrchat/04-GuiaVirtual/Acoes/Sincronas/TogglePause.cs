// TogglePause — ação síncrona "pausar-retomar": pausa ou retoma o passeio.
//
// Sem argumentos, alterna (pelo botão "Executar ação" do Studio). Com "pausado" (true/false), força o estado.
// A pausa não cancela a ação "passeio": ela fica esperando em Guide.WaitWhilePausedAsync e continua da mesma fala
// quando retomar. Ao pausar, o movimento é solto na hora (ctx.Fire, sem esperar).

[Action("pausar-retomar", Description = "Pausa ou retoma o passeio (argumento opcional \"pausado\": true/false).")]
public sealed class TogglePause : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var paused = args.ContainsKey("pausado") ? args.Get("pausado", false) : !Guide.IsPaused;
        Guide.ApplyPause(ctx, paused, "ação pausar-retomar");
        ctx.State.Increment(paused ? "pausas" : "retomadas");
    }
}
