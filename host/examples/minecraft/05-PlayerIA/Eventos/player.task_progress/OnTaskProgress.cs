// OnTaskProgress — ação de evento "player.task_progress" (protocolo 1.7): o ANDAMENTO de uma ação longa do piloto
// automático (walk, mine_block, collect, eat).
//
// data: "action", "step" (ex.: "ponto", "quebrando", "coletando", "comendo"), "detail" (texto curto) e, quando dá,
// "progress" (0 a 1). Repassa para o passo do plano em andamento (Autopilot.Progress → ISkillContext.Report): é isso que
// zera o relógio de "parado" do plano (15 s sem andamento → o nível 4 confere) e aparece na aba "Planos" do Studio.

[OnEvent(EventTypes.PlayerTaskProgress)]
public sealed class OnTaskProgress : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (Hero.PlayerId is { } me && !string.IsNullOrEmpty(e.SourceId) && e.SourceId != me)
        {
            return Task.CompletedTask; // outro jogador
        }

        Autopilot.Progress(e);
        return Task.CompletedTask;
    }
}
