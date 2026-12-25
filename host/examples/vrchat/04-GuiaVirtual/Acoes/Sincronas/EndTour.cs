// EndTour — ação síncrona "encerrar-passeio": cancela o passeio e volta o roteiro para a primeira parada.
//
// ctx.Actions.Cancel("passeio") cancela o token da ação assíncrona: o await em que ela estiver (andar, falar,
// esperar a pausa) termina com cancelamento e o finally dela solta o movimento. Para começar de novo, rode a ação
// "passeio" (ou recarregue o projeto).

[Action("encerrar-passeio", Description = "Cancela o passeio e volta o roteiro para a primeira parada.")]
public sealed class EndTour : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        var wasRunning = ctx.Actions.IsRunning("passeio");
        ctx.Actions.Cancel("passeio");
        Guide.RequestFreshStart();
        Guide.SetPaused(false, string.Empty);
        ctx.Fire(() => Guide.StopWalkingAsync(ctx), "soltar o movimento");

        if (wasRunning)
        {
            ctx.Fire(() => Guide.NarrateAsync(ctx, "Fim do passeio. Obrigado por virem!", ctx.CancellationToken), "despedida");
        }

        ctx.Log.Info(wasRunning ? "passeio encerrado." : "nenhum passeio em andamento; o próximo começa da primeira parada.");
    }
}
