// TakeControl — ação síncrona "assumir-controle": o piloto passa a mexer no jogador de verdade.
//
// O [Brain] do piloto começa com DryRun = true (decide e registra, sem agir). ctx.Brains.SetDryRun desliga isso
// em tempo de execução; Wake faz ele pensar já, sem esperar o próximo ciclo. soltar-controle devolve.

[Action("assumir-controle", Description = "O piloto passa a mexer no jogador de verdade (desliga o \"só registrar\").")]
public sealed class TakeControl : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        ctx.Brains.SetDryRun("piloto", false);
        if (ctx.Brains.IsRunning("piloto"))
        {
            ctx.Brains.Wake("piloto", "assumiu o controle");
        }

        ctx.Log.Warn("o piloto assumiu o controle do jogador (rode soltar-controle para devolver).");
    }
}
