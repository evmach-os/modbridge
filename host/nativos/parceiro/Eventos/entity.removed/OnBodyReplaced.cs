// OnBodyReplaced — ação de evento "entity.removed": o parceiro trocou de corpo, e o ID dele mudou.
//
// No Skyrim, passar de um avatar feminino para um masculino (ou o contrário) recria a companheira com outro corpo base:
// chega entity.removed com data reason = "appearance" e replaced_by = o ID novo. É o mesmo parceiro — sem isto o cérebro
// acharia que ele sumiu, cancelaria as tarefas e chamaria outro. Outros motivos (saiu de perto...) não interessam aqui.

[OnEvent("entity.removed")]
public sealed class OnBodyReplaced : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.GetString("reason") == "appearance" && Partner.Replaced(e.SourceId, e.GetString("replaced_by")))
        {
            ctx.Log.Info($"{Partner.Name}: corpo novo com a aparência ({e.SourceId} → {Partner.CompanionId}).");
        }

        return Task.CompletedTask;
    }
}
