// WakeLia — ação síncrona "acordar-lia": o cérebro da Lia roda um ciclo agora, fora do ritmo de 5 s.
//
// ctx.Brains controla os cérebros do projeto pelo nome do [Brain]: List, Start, Stop, Wake, SetDryRun, IsRunning.
// Se a Lia estiver no meio de um ciclo, o pedido vira "pendente" e roda logo depois (não há fila).

[Action("acordar-lia", Description = "O cérebro da Lia pensa agora (um ciclo fora do ritmo).")]
public sealed class WakeLia : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Brains.IsRunning("lia"))
        {
            ctx.Log.Warn("o cérebro da Lia está parado (Studio: painel IA → Cérebros → iniciar).");
            return;
        }

        ctx.Brains.Wake("lia", "ação acordar-lia");
        ctx.Log.Info("Lia acordada: o ciclo aparece no painel IA → Cérebros.");
    }
}
