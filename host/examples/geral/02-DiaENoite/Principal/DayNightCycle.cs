// DayNightCycle — o relógio do projeto.
//
// A cada 10 s lê o mundo (hora e duração do dia) e chama a ação síncrona "avancar-hora" passando esses valores
// como argumentos. A cada 3 avanços, chama "trocar-clima". As duas ações ficam em Acoes/Sincronas/ e também
// podem ser chamadas pelo botão "Executar ação" do Studio.
//
// Repare na divisão de trabalho: a parte que espera o jogo (ler o mundo) fica aqui, no OnTick assíncrono; as
// ações síncronas só calculam e disparam comandos com ctx.Fire, sem esperar.

public sealed class DayNightCycle : ModScript
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    public override Task OnStart(ScriptContext ctx)
    {
        if (!HasClock(ctx))
        {
            ctx.Log.Warn("a sessão não tem world.query + world.time: o ciclo de dia e noite fica parado.");
        }
        else
        {
            ctx.Log.Info($"ciclo de dia e noite ligado: um quarto do dia a cada {Interval.TotalSeconds:0} s.");
        }

        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (!HasClock(ctx))
        {
            return;
        }

        // No primeiro tick só marca o relógio: o primeiro avanço acontece depois de um intervalo inteiro.
        if (ctx.Time.TickCount == 1)
        {
            ctx.Time.Every("ciclo", Interval);
            return;
        }

        if (!ctx.Time.Every("ciclo", Interval))
        {
            return;
        }

        WorldState world;
        try
        {
            world = await ctx.Session.World.GetAsync(ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para ler o mundo: {ex.Message}");
            return;
        }

        // Ação síncrona: roda agora mesmo, dentro deste tick, com os valores que acabamos de ler.
        ctx.Actions.Run("avancar-hora", ActionArgs.Of(("hora", world.TimeOfDayMs), ("duracaoDoDia", world.DayLengthMs)));

        var steps = ctx.State.Increment("avancos");
        if (steps % 3 == 0)
        {
            ctx.Actions.Run("trocar-clima");
        }
    }

    private static bool HasClock(ScriptContext ctx) =>
        ctx.Session.Capabilities.HasAll(CapabilityNames.WorldQuery, CapabilityNames.WorldTime);
}
