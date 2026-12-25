// SessionLink — conexão com o jogo.
//
// OnConnectedAsync (início do projeto, cada hot reload e quando o jogo reconecta): ninguém está "por perto" até a
// percepção dizer de novo; ele começa sozinho (o Director decide 3 s depois). Nada de anunciar no chatbox: num mundo
// público, chegar falando sozinho é spam.
// OnDisconnectedAsync: na recarga, nada (os planos são cancelados pelo host e a versão nova recomeça). O jogo caiu ou o
// projeto parou: cancela o plano e grava a memória das pessoas na hora (ela já grava sozinha; isto só adianta).

public sealed class SessionLink : IConnectionHandler
{
    public Task OnConnectedAsync(ScriptContext ctx)
    {
        Social.ResetPresence();
        var memory = People.Memory(ctx);
        ctx.Log.Info($"conectado: o anfitrião começa sozinho. Lembra de {memory.Relationships.Count} pessoa(s) "
            + $"({memory.EpisodeCount} lembranças). Para conversar com ele: Executar ação → conversar, "
            + "{\"de\": \"Ana\", \"mensagem\": \"oi!\"}.");
        return Task.CompletedTask;
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (reason == DisconnectReasons.Reload)
        {
            return;
        }

        ctx.Plans.Active(Director.Agent)?.Cancel($"o jogo desconectou ({reason})");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await People.Memory(ctx).SaveAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is System.IO.IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            ctx.Log.Warn($"não deu para gravar a memória agora ({ex.Message}); o host tenta de novo ao parar.");
        }
    }
}
