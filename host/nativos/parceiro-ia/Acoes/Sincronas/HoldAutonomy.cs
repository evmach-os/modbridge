// HoldAutonomy — os botões "Parar" e "Pode ir" da linha "Agora" (painel Planos do Studio) e do "Executar ação".

[Action(PartnerAutonomy.PauseAction, Description = "Para o que ele faz e segura a autonomia (volta com \"pode ir\" ou liberar-autonomia).")]
public sealed class PauseAutonomy : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        PartnerAutonomy.Hold(ctx, true);
        Partner.OwnerOrdered(ctx, cancelTasks: true);
        Partner.RequestFollow();
        ctx.Log.Info("autonomia segura: ele fica com você até o \"pode ir\".");
    }
}

[Action(PartnerAutonomy.ResumeAction, Description = "Devolve a autonomia (o mesmo que dizer \"pode ir\").")]
public sealed class ResumeAutonomy : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        PartnerAutonomy.Hold(ctx, false);
        ctx.Log.Info("autonomia liberada.");
    }
}
