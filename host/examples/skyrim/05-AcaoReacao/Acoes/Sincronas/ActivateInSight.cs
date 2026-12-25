// ActivateInSight — ação síncrona "ativar" (sem argumentos = o que está na mira; "alvo" = o id): o mesmo do "!ativar".

[Action("ativar", Description = "O jogador ativa o objeto na mira (porta, alavanca, baú) — ou o do argumento alvo.")]
public sealed class ActivateInSight : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var target = args.Get<string?>("alvo", null);
        ctx.Fire(() => Hero.ActivateAsync(ctx, target), "ativar");
    }
}
