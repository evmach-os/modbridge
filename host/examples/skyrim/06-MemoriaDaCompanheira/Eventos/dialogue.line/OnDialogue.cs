// OnDialogue — ação de evento "dialogue.line": uma fala de diálogo (data "text", "topic", "choice", "speaker_name").
// A escolha do jogador vira lembrança; as outras falas, só o log. Durante o diálogo o jogo segura a Brisa: ela não fala.

[OnEvent("dialogue.line")]
public sealed class OnDialogue : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.GetString("text") is not { Length: > 0 } text)
        {
            return Task.CompletedTask;
        }

        var choice = e.GetBool("choice") ?? false;
        ctx.Log.Info($"diálogo — {(choice ? "você" : e.GetString("speaker_name") ?? e.SourceId)}: {text}");
        if (choice)
        {
            Chronicle.Choice(ctx, text);
        }

        return Task.CompletedTask;
    }
}
