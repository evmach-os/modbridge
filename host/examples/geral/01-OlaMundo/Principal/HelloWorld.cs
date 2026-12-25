// HelloWorld — a ação principal mais simples possível.
//
// - OnStart: cumprimenta no log (e no chat do jogo, se a sessão tiver player.chat) e conta quantas vezes o
//   projeto já começou. O contador fica em ctx.State: sobrevive ao hot reload e, com o estado salvo em .state/,
//   até a reinícios do projeto.
// - OnTick: a cada 5 segundos, mostra quantos ticks já rodaram.
// - OnEvent: mostra as mensagens de chat que chegarem (player.chat).
// - OnStop: despede-se (ctx.StopReason diz se é uma recarga ou o fim).
//
// Experimente: mude o texto de Greeting e salve. O host recompila e a versão nova entra no ar sozinha.

public sealed class HelloWorld : ModScript
{
    private const string Greeting = "Olá, mundo! O ModBridge está no controle.";

    public override async Task OnStart(ScriptContext ctx)
    {
        var starts = ctx.State.Increment("inicios");
        var session = ctx.Session;
        ctx.Log.Info($"{Greeting} (versão {ctx.Version}, início nº {starts})");
        ctx.Log.Info($"sessão {session.Id}: {session.Game} {session.GameVersion}, {session.Capabilities.Count} capacidade(s).");

        if (!session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            ctx.Log.Info("a sessão não tem player.chat: a saudação fica só no log.");
            return;
        }

        try
        {
            await session.Player.ChatAsync(Greeting, ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            // Ex.: o jogador ainda não entrou no mundo. Não é erro do projeto: só avisa.
            ctx.Log.Warn($"não deu para falar no chat: {ex.Message}");
        }
    }

    public override Task OnTick(ScriptContext ctx)
    {
        // Every devolve verdadeiro na primeira chamada e depois a cada 5 s; o TickCount > 1 pula o primeiro tick.
        if (ctx.Time.TickCount > 1 && ctx.Time.Every("relatorio", TimeSpan.FromSeconds(5)))
        {
            ctx.Log.Info($"ainda aqui: {ctx.Time.TickCount} ticks em {ctx.Time.Elapsed.TotalSeconds:0} s.");
        }

        return Task.CompletedTask;
    }

    public override Task OnEvent(ScriptContext ctx, GameEvent e)
    {
        if (e.Is(EventTypes.PlayerChat))
        {
            ctx.Log.Info($"chat de {e.SourceId}: {e.GetString("message")}");
        }

        return Task.CompletedTask;
    }

    public override Task OnStop(ScriptContext ctx)
    {
        ctx.Log.Info(ctx.StopReason == ScriptStopReason.Reload ? "até já (recarregando)..." : "tchau!");
        return Task.CompletedTask;
    }
}
