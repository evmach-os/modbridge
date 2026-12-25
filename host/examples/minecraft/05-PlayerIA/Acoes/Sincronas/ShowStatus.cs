// ShowStatus — ação síncrona "status": o retrato do Player IA no log, para o Studio ("Executar ação").
//
// POR QUE SÍNCRONA: só lê o que já está guardado (Hero, PlayerGoals, a memória) — nada de esperar o jogo. Não muda nada:
// o controle humano do Player IA é o Studio (opções e o botão Parar); esta ação só mostra o que ele está pensando:
// estado, objetivo, progresso, o plano em andamento e os pontos de cada necessidade (urgência × peso).

[Action("status", Description = "Mostra no log o estado do jogador, o objetivo, o progresso, o plano em andamento e os pontos de cada necessidade (urgência × peso).", Concurrency = ActionConcurrency.Skip)]
public sealed class ShowStatus : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        ctx.Log.Info($"estado: {Hero.Describe()}");
        ctx.Log.Info($"objetivo: {PlayerOptions.DescribeObjective(ctx)}");
        ctx.Log.Info($"progresso: {PlayerMemory.Progress(ctx)}");
        ctx.Log.Info($"plano: {PlayerGoals.DescribeCurrent()}{(ctx.Plans.Active(Hero.Agent) is { } run ? $" — {run}" : string.Empty)}");
        ctx.Log.Info($"necessidades:\n{PlayerGoals.DescribeScores()}");
        var lessons = PlayerMemory.Lessons(ctx);
        ctx.Log.Info(lessons.Length > 0 ? $"lições: {lessons}" : "lições: nenhuma ainda");
    }
}
