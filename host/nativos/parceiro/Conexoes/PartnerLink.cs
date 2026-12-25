// PartnerLink — conexão com o jogo: reencontra o parceiro ao conectar e, quando o dono sai, guarda a despedida.
//
// OnConnectedAsync roda no começo do projeto, a cada hot reload e quando o jogo RECONECTA (ex.: você saiu e voltou
// ao mundo, ou o servidor reiniciou). Em todos os casos roda "chamar-parceiro" e espera: a ação reencontra o mesmo
// parceiro (pelo ID salvo ou pelo nome próprio, só entre os seus) ou chama um novo, com o nome que a memória lembra. O
// cumprimento ("Bem-vindo de volta...") sai do Principal, no primeiro encontro com o dono depois de um tempo longe —
// inclusive se você trocou de mundo: a memória do mundo novo começa vazia, mas a global lembra de você (e do nome dele).
//
// OnDisconnectedAsync:
// - "session-closed": o jogo caiu ou saiu do mundo — a memória guarda a despedida e o dia do jogo (é dele que sai o
//   "Faz 2 dias de jogo que você saiu"); na volta, OnConnectedAsync reencontra;
// - "reload": nada (o parceiro fica no mundo e a versão nova o reencontra; a memória continua aberta no host);
// - "shutdown" (Parar no Studio, Ctrl+C): guarda a despedida; o parceiro se despede e vai embora
//   (Partner.DismissOnStop). O host grava a memória em disco logo depois, sozinho. No Skyrim a companheira FICA (é uma
//   seguidora gravada no save; quem a dispensa é o jogador, no jogo).
//
// Num servidor com o ModBridge, as capacidades de companheiro chegam pelo relé (params["via"] = "relay") e só
// valem para o SEU companheiro; o exemplo avisa isso no começo.

public sealed class PartnerLink : IConnectionHandler
{
    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        PartnerGame.Detect(ctx); // o perfil do jogo (Compartilhado/PartnerGame.cs): o Principal também detecta, sem custo
        var viaRelay = caps.GetParam(CapabilityNames.CompanionSpawn, "via")?.AsString() == "relay";
        if (viaRelay)
        {
            ctx.Log.Info("servidor remoto com o ModBridge (relé): só o SEU parceiro, com as permissões que o servidor concedeu.");
        }
        else if (ctx.Session.Game != PartnerGame.Id)
        {
            ctx.Log.Info($"perfil do {PartnerGame.Title} rodando em \"{ctx.Session.Game}\": nomes de animação podem não existir aqui ({PartnerGame.Noun} só não anima).");
        }

        if (!caps.HasAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl))
        {
            ctx.Log.Warn("a sessão não tem companion.spawn + companion.control: sem parceiro. Num servidor sem o ModBridge "
                         + "não há companheiro; num servidor com ele, peça ao dono o grupo \"companion\".");
            return;
        }

        await ctx.Actions.RunAsync(Partner.SummonAction, ct: ctx.CancellationToken);
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        var id = Partner.CompanionId;
        if (reason == DisconnectReasons.SessionClosed)
        {
            PartnerMemory.Departure(ctx);
            Partner.Lost();
            ctx.Log.Info("a sessão caiu: a despedida ficou na memória; quando o jogo voltar, o parceiro é reencontrado.");
            return;
        }

        if (reason != DisconnectReasons.Shutdown)
        {
            return;
        }

        PartnerMemory.Departure(ctx);
        if (id is null || !Partner.DismissOnStop)
        {
            return;
        }

        // No Skyrim ela é uma seguidora de verdade, gravada no save: fica com o jogador (quem dispensa é ele, no jogo).
        if (!PartnerGame.IsMinecraft)
        {
            ctx.Log.Info($"{Partner.Name} fica com você no jogo (fim do projeto; o ModBridge só para de comandar).");
            Partner.Lost();
            return;
        }

        try
        {
            var ct = ctx.CancellationToken;
            var owner = Partner.OwnerName;
            await PartnerTalk.SayAsync(ctx, id, owner is null ? "Falou, até mais." : "Falou, até mais. Vou lembrar de tudo.", ct);
            await ctx.Session.Companions.DespawnAsync(id, ct);
            ctx.Log.Info($"{Partner.Name} foi embora (fim do projeto).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para dispensar o parceiro: {ex.Message}");
        }
        finally
        {
            Partner.Lost();
        }
    }
}
