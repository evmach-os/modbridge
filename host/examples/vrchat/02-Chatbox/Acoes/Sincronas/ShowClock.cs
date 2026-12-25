// ShowClock — ação síncrona "mostrar-relogio": a hora local no chatbox.
//
// Ação síncrona: roda inteira dentro do tick de quem chamou, sem await. Ela só monta o texto e agenda com
// Chatbox.Post; o envio (com o limite de 1 mensagem a cada 1,5 s) é do script principal.
// Argumento opcional: "prefixo" (padrão "Agora são").

[Action("mostrar-relogio", Description = "Mostra a hora local no chatbox.")]
public sealed class ShowClock : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var prefix = args.Get("prefixo", "Agora são");
        var text = $"{prefix} {DateTime.Now:HH:mm}";
        Chatbox.Post(text);
        ctx.Log.Info($"chatbox ← {text}");
    }
}
