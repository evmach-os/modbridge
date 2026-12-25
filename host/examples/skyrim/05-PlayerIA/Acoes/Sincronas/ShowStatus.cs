// ShowStatus — ação síncrona "status" (sem argumentos): para onde ele vai e os pontos com as visitas (memória).

[Action("status", Description = "Mostra no log para onde o Player IA vai e quantas vezes já foi a cada ponto.")]
public sealed class ShowStatus : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args) =>
        ctx.Log.Info($"indo a {ctx.State.Get("indo", "nenhum ponto")}; pontos: {Hero.Describe(ctx)}.");
}
