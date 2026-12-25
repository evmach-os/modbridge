// LookAround — ação assíncrona "observar-ambiente": olha a tela do jogo e comenta a iluminação.
//
// Precisa de media.screen (captura de tela do bridge, só Windows). Sem ela — bridge com --no-media, ou outro
// sistema — a ação só avisa no log (uma vez) e termina: o resto do assistente funciona igual.
// Concurrency = Skip: se uma observação ainda estiver rodando, o pedido novo é ignorado.
//
// Comenta só quando a "faixa" muda (escuro / normal / claro), para não repetir a mesma frase.

[Action("observar-ambiente", Description = "Captura um quadro da janela do jogo e comenta se está escuro (precisa de media.screen).", Concurrency = ActionConcurrency.Skip)]
public sealed class LookAround : IAsyncAction
{
    private const double Dark = 0.15;
    private const double Bright = 0.85;

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.MediaScreen) || !OperatingSystem.IsWindows())
        {
            if (!ctx.State.Get("avisouSemTela", false))
            {
                ctx.State.Set("avisouSemTela", true);
                ctx.Log.Info("sem media.screen (captura de tela do bridge): o assistente não comenta a iluminação.");
            }

            return;
        }

        double? brightness;
        try
        {
            brightness = await Vision.MeasureBrightnessAsync(ctx, ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"não deu para capturar a tela agora: {ex.Message}");
            return;
        }

        if (brightness is not double value)
        {
            ctx.Log.Debug("a captura não entregou quadro a tempo.");
            return;
        }

        var band = value < Dark ? "escuro" : value > Bright ? "claro" : "normal";
        ctx.Log.Info($"brilho médio da tela: {value:P0} ({band}).");
        var previous = ctx.State.Get("faixa", "normal");
        ctx.State.Set("faixa", band);
        if (band == previous)
        {
            return;
        }

        switch (band)
        {
            case "escuro":
                Chatbox.Post("Está escuro aqui... alguém acende a luz?");
                break;
            case "claro":
                Chatbox.Post("Que claridade! Cadê meus óculos de sol?");
                break;
            default:
                Chatbox.Post("Agora sim, dá para ver tudo.");
                break;
        }
    }
}
