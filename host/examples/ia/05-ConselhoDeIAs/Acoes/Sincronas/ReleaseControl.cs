// ReleaseControl — ação síncrona "soltar-controle": o piloto volta a só registrar e o jogador para.

[Action("soltar-controle", Description = "O piloto volta a só registrar as decisões e solta as teclas do jogador.")]
public sealed class ReleaseControl : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        ctx.Brains.SetDryRun("piloto", true);
        if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            var ct = ctx.CancellationToken;
            ctx.Fire(() => ctx.Session.Player.StopAsync(ct: ct), "soltar as teclas");
        }

        ctx.Log.Info("controle devolvido: o piloto volta a só registrar.");
    }
}
