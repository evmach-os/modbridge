// OnQuestUpdated — ação de evento "quest.updated" (protocolo 1.9): uma MISSÃO mudou (começou, objetivo novo, terminou,
// falhou). Não sai no Minecraft.
//
// data "quest" (id), "name", "stage", "objective" e "state" (started, objective, completed, failed). Vai para a memória
// DO PERSONAGEM (fato "missoes" + lembrança no começo e no fim — Compartilhado/PartnerChronicle.cs) e ela comenta curto
// — depois da briga, se houver uma (combate antes de comentário: Compartilhado/PartnerControl.cs).

[OnEvent("quest.updated")]
public sealed class OnQuestUpdated : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var quest = e.GetString("quest");
        if (string.IsNullOrWhiteSpace(quest))
        {
            return;
        }

        var name = GameText.Title(e.GetString("name"), quest);
        if (name is null)
        {
            ctx.Log.Debug($"missão interna sem nome ({quest}): ignorada.");
            return;
        }

        var state = e.GetString("state");
        var changed = PartnerChronicle.QuestChanged(ctx, quest, name, e.GetLong("stage") ?? 0, e.GetString("objective"), state);
        ctx.Log.Info($"missão \"{name}\": {state ?? "objective"}{(changed is null ? string.Empty : $" — {changed}")}");
        if (changed is null || Partner.CompanionId is null)
        {
            return;
        }

        var comment = state switch
        {
            "started" => $"Uma missão nova: {name}. Tô contigo.",
            "completed" => $"Deu certo: {name}.",
            "failed" => $"Que pena... {name} não deu certo.",
            _ => null,
        };
        if (comment is not null)
        {
            await PartnerControl.CommentAsync(ctx, comment, ctx.CancellationToken);
        }
    }
}
