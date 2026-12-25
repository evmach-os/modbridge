// AdvanceTime — ação síncrona "avancar-hora".
//
// Recebe a hora atual e a duração do dia (argumentos "hora" e "duracaoDoDia", em ms), avança um quarto do dia
// e manda o jogo mudar a hora com ctx.Fire — sem esperar a resposta, porque uma ação síncrona roda inteira
// dentro do tick de quem chamou (nada de await aqui).
//
// Sem argumentos (ex.: "Executar ação" no Studio), continua de onde parou da última vez: os últimos valores
// ficam no ctx.State desta ação.

[Action("avancar-hora", Description = "Avança o relógio do mundo um quarto do dia.")]
public sealed class AdvanceTime : ISyncAction
{
    // Usado só se ninguém informou a duração do dia ainda (20 minutos).
    private const long FallbackDayLengthMs = 1_200_000;

    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldTime))
        {
            ctx.Log.Warn("a sessão não tem world.time: não dá para mudar a hora.");
            return;
        }

        var dayLength = args.Get("duracaoDoDia", ctx.State.Get("duracaoDoDia", FallbackDayLengthMs));
        if (dayLength <= 0)
        {
            dayLength = FallbackDayLengthMs;
        }

        var now = args.Get("hora", ctx.State.Get("hora", 0L));
        var next = (now + (dayLength / 4)) % dayLength;
        ctx.State.Set("hora", next);
        ctx.State.Set("duracaoDoDia", dayLength);

        var count = ctx.State.Increment("execucoes");
        ctx.Log.Info($"hora → {next} ms ({100.0 * next / dayLength:0}% do dia); avanço nº {count}.");

        // Dispara e segue: se o jogo recusar, o erro aparece no log com arquivo e linha.
        ctx.Fire(() => ctx.Session.World.SetTimeAsync(next, ct: ctx.CancellationToken), "mudar a hora");
    }
}
