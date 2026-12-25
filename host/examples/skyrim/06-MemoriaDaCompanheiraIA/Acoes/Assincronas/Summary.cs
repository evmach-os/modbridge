// Summary — ação assíncrona "resumo": o resumo da aventura deste personagem (lugares, missões, lembranças) no log.

[Action("resumo", Description = "Mostra no log o resumo da memória deste personagem.")]
public sealed class Summary : IAsyncAction
{
    public Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        ctx.Log.Info(Chronicle.Memory(ctx).Describe(maxEpisodes: 6));
        return Task.CompletedTask;
    }
}
