// SessionKeeper — conexão com o jogo: abre a sessão do diário e pede as boas-vindas ao cérebro; fecha ao sair.
//
// OnConnectedAsync (início do projeto, cada hot reload e quando o jogo reconecta): Diary.BeginSession decide se é
// uma sessão NOVA — conta, toca o emote preferido (preferência "cumprimento"; padrão: acenar) e deixa as boas-vindas
// para o cérebro (Inbox + ctx.Brains.Wake; se ele ainda não começou, o primeiro ciclo dele pega do Inbox) — ou a
// MESMA que continua (recarga, queda rápida): aí não diz nada.
// OnDisconnectedAsync: na recarga, só marca "visto agora" (a versão nova continua a sessão). Ao parar o projeto ou
// se o jogo fechar, encerra a sessão (o resumo vai para a memória), se despede no chatbox com uma frase pronta (sem
// esperar a IA: o projeto está parando) e grava as memórias na hora com SaveAsync.

public sealed class SessionKeeper : IConnectionHandler
{
    public Task OnConnectedAsync(ScriptContext ctx)
    {
        var start = Diary.BeginSession(ctx);
        if (start is null)
        {
            ctx.Log.Info("a sessão continua (recarga ou o jogo voltou rápido).");
            return Task.CompletedTask;
        }

        var owner = Memories.Owner(ctx);
        var world = Memories.World(ctx);
        ctx.Log.Info($"sessão nº {start.Number} começou ({start.Today}ª hoje; visita nº {start.WorldVisits} a \"{world.World}\").");
        Inbox.RequestGreeting(start);
        ctx.Brains.Wake(Assistente.BrainName, "boas-vindas");

        if (Memories.OwnerName(owner).Length == 0)
        {
            ctx.Log.Info("diga seu nome ao assistente: Executar ação → conversar, {\"mensagem\": \"meu nome é Pedro\"} (ou meu-nome).");
        }

        var emote = Avatar.ParseEmote(owner.GetFact<string>(Fact.GreetingEmote)) ?? Avatar.WaveEmote;
        ctx.Fire(() => Avatar.PlayEmoteAsync(ctx, emote, ctx.CancellationToken), "emote de boas-vindas");
        return Task.CompletedTask;
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (reason == DisconnectReasons.Reload)
        {
            Diary.Touch(ctx);
            return;
        }

        var recap = Diary.EndSession(ctx, reason);
        if (recap is null)
        {
            return;
        }

        ctx.Log.Info($"sessão encerrada ({reason}): {recap}.");
        if (reason == DisconnectReasons.Shutdown)
        {
            await FarewellAsync(ctx, recap);
        }

        // Gravar agora é só adiantar: a memória já grava sozinha e o host grava de novo ao parar.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await Diary.SaveAsync(ctx, timeout.Token);
        }
        catch (Exception ex)
        {
            ctx.Log.Warn($"não deu para gravar a memória agora ({ex.Message}); o host tenta de novo ao parar.");
        }
    }

    private static async Task FarewellAsync(ScriptContext ctx, string recap)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            return;
        }

        var text = Chatbox.Split($"Até a próxima{Memories.Comma(Memories.Owner(ctx))}! Anotei: {recap}.")[0];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ctx.Session.Player.ChatAsync(text, ct: timeout.Token);
            ctx.Log.Info($"chatbox ← {text}");
        }
        catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException or ObjectDisposedException)
        {
            ctx.Log.Debug($"não deu para se despedir: {ex.Message}");
        }
    }
}
