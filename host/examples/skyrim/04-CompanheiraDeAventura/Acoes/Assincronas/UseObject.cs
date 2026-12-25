// UseObject — ação assíncrona "usar-objeto": a Brisa usa um objeto (interact). "alvo" = o id (vazio = o mais perto à
// frente dela). Com o jogo segurando, guarda o alvo para retomar no control_restored.

[Action("usar-objeto", Concurrency = ActionConcurrency.Replace, Description = "A Brisa usa um objeto (porta, baú, corpo). alvo = o id.")]
public sealed class UseObject : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (Aventura.Id is not { } id || !ctx.Session.Capabilities.Has(CapabilityNames.CompanionInteract))
        {
            return;
        }

        var target = args.Get<string?>("alvo", null);
        var clean = string.IsNullOrWhiteSpace(target) ? null : target.Trim();
        if (Aventura.Held is not null)
        {
            Aventura.Resume = clean;
            ctx.Log.Info($"o jogo está com a {Aventura.Name}: \"{clean ?? "o que estiver à frente"}\" fica para depois.");
            return;
        }

        try
        {
            await ctx.Session.Companions.InteractAsync(id, clean, ct: ct);
        }
        catch (ModBridgeUnavailableException)
        {
            Aventura.Held ??= "game";
            Aventura.Resume = clean;
        }
    }
}
