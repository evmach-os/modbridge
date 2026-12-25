// LookNow — ação assíncrona "olhar": um olhar AGORA (print + modelo de imagem), fora do intervalo da visão.
//
// Mostra no log o que ele vê: quantas pessoas e onde, se há parede/obstáculo à frente, para onde parece interessante
// ir, os nomes que leu e a descrição do lugar. O resultado também alimenta a presença (Social), como qualquer olhar.
// No painel IA → Chamadas do Studio aparece o print (miniatura), o pedido e o JSON da resposta.
// Sem media.screen (bridge sem captura, o mock dos testes), com a opção usarVisao desligada ou sem IA: só avisa.

[Action("olhar", Concurrency = ActionConcurrency.Skip, Description = "Um olhar agora pela visão (print + IA): gente, obstáculo e para onde parece interessante.")]
public sealed class LookNow : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (!Settings.Current.UseVision)
        {
            ctx.Log.Info("a visão está desligada (opção usarVisao).");
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.MediaScreen))
        {
            ctx.Log.Info("sem media.screen: o bridge está sem captura de tela (ex.: --no-media), então não há visão.");
            return;
        }

        var seen = await Vision.LookAsync(ctx, "ação olhar", force: true, ct);
        ctx.Log.Info(seen is null
            ? "a visão não respondeu (o motor-llm está aberto? veja o painel IA do Studio)."
            : $"vejo: {Vision.Describe(seen)}");
    }
}
