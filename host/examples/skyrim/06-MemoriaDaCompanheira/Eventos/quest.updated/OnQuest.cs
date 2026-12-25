// OnQuest — ação de evento "quest.updated": uma missão mudou (data "quest", "name", "stage", "objective", "state").
// Atualiza o fato "missoes" e comenta o começo e o fim — depois da luta.

[OnEvent("quest.updated")]
public sealed class OnQuest : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.GetString("quest") is not { Length: > 0 } id)
        {
            return;
        }

        var quest = Chronicle.Update(ctx, id, e.GetString("name"), e.GetLong("stage") ?? 0, e.GetString("objective"), e.GetString("state"));
        ctx.Log.Info($"missão {quest.Name}: {quest.State} (etapa {quest.Stage}).");
        var line = quest.State switch
        {
            "started" => $"Uma missão nova: {quest.Name}.",
            "completed" => $"Conseguimos: {quest.Name}!",
            "failed" => $"{quest.Name}... não deu.",
            _ => null,
        };
        if (line is not null)
        {
            await Companion.CommentAsync(ctx, line);
        }
    }
}
