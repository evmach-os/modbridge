// PeriodicPrints — ação principal: um print a cada Prints.Interval (10 s).
//
// OnStart mostra o alvo e a pasta de mídia do bridge (GetMediaToolsStatusAsync não exige capacidade, mas falha com
// o bridge em --no-media — por isso o try/catch). OnTick só decide QUANDO; quem tira o print é a ação
// "tirar-print", para que o print periódico e o das mortes passem pela mesma fila e pela mesma retenção.

public sealed class PeriodicPrints : ModScript
{
    public override async Task OnStart(ScriptContext ctx)
    {
        ctx.Log.Info(
            $"prints de {Prints.Describe(ctx)} a cada {Prints.Interval.TotalSeconds:0} s e a cada morte; "
            + $"ficam os {Prints.KeepLatest} mais recentes.");
        if (!Prints.CanCapture(ctx))
        {
            return;
        }

        try
        {
            var status = await ctx.Client.Media.GetMediaToolsStatusAsync(ctx.CancellationToken);
            ctx.Log.Info(
                $"pasta de mídia: {status.OutputDir} ({status.DiskUsedBytes / (1024.0 * 1024.0):0} MB usados de "
                + $"{status.DiskLimitBytes / (1024.0 * 1024.0):0} MB).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"estado das ferramentas de mídia indisponível: {ex.Message}");
        }
    }

    public override Task OnTick(ScriptContext ctx)
    {
        if (ctx.Time.Every("print", Prints.Interval))
        {
            Prints.Request(ctx, "periódico");
        }

        return Task.CompletedTask;
    }
}
