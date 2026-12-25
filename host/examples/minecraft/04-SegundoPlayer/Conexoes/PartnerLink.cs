// PartnerLink — conexão com o jogo: reencontra o parceiro ao conectar e o dispensa ao parar.
//
// OnConnectedAsync roda no começo do projeto, a cada hot reload e quando o jogo RECONECTA (ex.: você saiu e voltou
// ao mundo, ou o servidor reiniciou). Em todos os casos roda "chamar-parceiro" e espera: a ação reencontra o mesmo
// parceiro (pelo ID salvo ou pelo nome, só entre os seus) ou chama um novo.
//
// OnDisconnectedAsync:
// - "session-closed": o jogo caiu ou saiu do mundo — esquece o ID; na volta, OnConnectedAsync reencontra;
// - "reload": nada (o parceiro fica no mundo e a versão nova o reencontra);
// - "shutdown" (Parar no Studio, Ctrl+C): o parceiro se despede e vai embora (Partner.DismissOnStop).
//
// Num servidor com o ModBridge, as capacidades de companheiro chegam pelo relé (params["via"] = "relay") e só
// valem para o SEU companheiro; o exemplo avisa isso no começo.

public sealed class PartnerLink : IConnectionHandler
{
    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        var viaRelay = caps.GetParam(CapabilityNames.CompanionSpawn, "via")?.AsString() == "relay";
        if (viaRelay)
        {
            ctx.Log.Info("servidor remoto com o ModBridge (relé): só o SEU parceiro, com as permissões que o servidor concedeu.");
        }
        else if (ctx.Session.Game != "minecraft")
        {
            ctx.Log.Info($"exemplo do Minecraft rodando em \"{ctx.Session.Game}\": nomes de animação podem não existir aqui (o parceiro só não anima).");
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
            Partner.Lost();
            ctx.Log.Info("a sessão caiu: quando o jogo voltar, o parceiro é reencontrado.");
            return;
        }

        if (reason != DisconnectReasons.Shutdown || id is null || !Partner.DismissOnStop)
        {
            return;
        }

        try
        {
            var ct = ctx.CancellationToken;
            await PartnerTalk.SayAsync(ctx, id, "Até a próxima!", ct);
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
