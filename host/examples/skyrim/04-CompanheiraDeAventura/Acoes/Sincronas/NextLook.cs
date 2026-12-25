// NextLook — ação síncrona "proxima-aparencia" (sem argumentos): troca a Brisa para a próxima aparência da lista que o
// jogo declarou (companion.appearance, params["avatars"]; no mock: default, red, blue).

[Action("proxima-aparencia", Description = "A Brisa troca para a próxima aparência que o jogo oferece.")]
public sealed class NextLook : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var avatars = ctx.Session.Capabilities.GetParam(CapabilityNames.CompanionAppearance, "avatars")?.AsStringList() ?? [];
        if (Aventura.Id is not { } id || avatars.Count == 0)
        {
            ctx.Log.Info("sem a Brisa ou sem companion.appearance: nada a trocar.");
            return;
        }

        var next = avatars[(int)(ctx.State.Increment("aparencia") % avatars.Count)];
        ctx.Fire(async () =>
        {
            try
            {
                await ctx.Session.Companions.SetAppearanceAsync(id, next, ctx.CancellationToken);
                await Aventura.SayAsync(ctx, $"Que tal assim? ({next})");
            }
            catch (ModBridgeException ex)
            {
                ctx.Log.Info($"não deu para trocar a aparência: {ex.Message}");
            }
        }, "aparência");
    }
}
