// ShowUptime — ação síncrona "mostrar-tempo-online": há quanto tempo o projeto está rodando.
//
// O início vem de StatusClock (marcado pelo script principal e guardado no estado dele, então o hot reload não
// zera a contagem). Também conta quantas vezes esta ação já rodou, no ctx.State dela.

[Action("mostrar-tempo-online", Description = "Mostra há quanto tempo o projeto está no ar.")]
public sealed class ShowUptime : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var uptime = StatusClock.Uptime;
        var text = uptime < TimeSpan.FromSeconds(1)
            ? "Online agora mesmo"
            : $"Online há {StatusClock.Format(uptime)}";
        var runs = ctx.State.Increment("execucoes");
        Chatbox.Post(text);
        ctx.Log.Info($"chatbox ← {text} (vez nº {runs})");
    }
}
