// PilotLink — conexão com o jogo: diz o que vai funcionar nesta sessão e arruma a casa ao sair.
//
// OnConnectedAsync (começo, cada hot reload e quando o jogo reconecta): confere TODAS as capacidades que o Player IA usa
// e escreve UM aviso com o que fica de fora. O essencial é o PILOTO AUTOMÁTICO (protocolo 1.7, mod 0.3.7 NOS DOIS
// LADOS): "player.tasks" (lado do mundo: caminho, scan, fabricar, fundir) e "player.autopilot" (lado do personagem:
// andar, minerar, colocar, comer, coletar). Sem eles, os planos falham com o motivo e o jogador só se defende (reflexos)
// e come da barra. Num servidor remoto, o lado do mundo vem pelo relé (se o servidor conceder).
//
// OnDisconnectedAsync: as ações e os planos já foram cancelados pelo host. Ao PARAR o projeto (botão Parar do Studio),
// manda o jogo largar tudo (stop do piloto) e solta as teclas — o personagem não fica andando nem minerando sozinho. A
// sessão caiu: esquece o jogador e o que se sabia dele (a memória persistente fica).

public sealed class PilotLink : IConnectionHandler
{
    private static readonly (string Capability, string Feature)[] Features =
    [
        (CapabilityNames.PlayerTasks, "calcular caminho, procurar, fabricar e fundir (piloto automático, lado do mundo)"),
        (CapabilityNames.PlayerAutopilot, "andar, minerar, colocar, comer e coletar (piloto automático, lado do personagem)"),
        (CapabilityNames.PlayerQuery, "saber a vida e a posição"),
        (CapabilityNames.PlayerInventory, "ler a mochila e a fome"),
        (CapabilityNames.PlayerEquip, "trocar o item da mão (espada, arco, comida)"),
        (CapabilityNames.PlayerUseItem, "comer, atirar com o arco e erguer o escudo"),
        (CapabilityNames.PlayerAttack, "golpear e caçar"),
        (CapabilityNames.PlayerLook, "mirar"),
        (CapabilityNames.PlayerMovement, "recuar e fugir"),
        (CapabilityNames.NpcQuery, "enxergar monstros e animais"),
        (CapabilityNames.EventsEntity, "sentir golpes e mortes"),
        (CapabilityNames.WorldQuery, "saber se é dia ou noite"),
        (CapabilityNames.PlayerChat, "narrar no chat"),
    ];

    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        var missing = Features.Where(f => !caps.Has(f.Capability)).Select(f => $"{f.Feature} ({f.Capability})").ToList();
        if (missing.Count == 0)
        {
            ctx.Log.Info("todas as capacidades presentes: piloto automático, reflexos e narração completos.");
        }
        else
        {
            ctx.Log.Warn($"nesta sessão fica de fora: {string.Join("; ", missing)}. "
                         + (Autopilot.CanDrive(ctx) && Autopilot.CanPlan(ctx)
                             ? "O resto funciona normalmente."
                             : "Sem o piloto automático (mod 0.3.7 no cliente E no servidor/singleplayer), os planos falham com o motivo e ele só se defende e come."));
        }

        if (caps.GetParam(CapabilityNames.PlayerQuery, "via")?.AsString() == "relay")
        {
            ctx.Log.Info("servidor remoto com o ModBridge (relé): o personagem obedece; o lado do mundo do piloto depende do servidor conceder \"player.tasks\".");
        }

        if (Hero.PlayerId is not null || !caps.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        try
        {
            Hero.Observe(await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken));
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Info($"o jogador ainda não está no mundo ({ex.Message}); o Principal tenta de novo.");
        }
    }

    public async Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        if (reason == DisconnectReasons.SessionClosed)
        {
            Hero.Forget();
            ctx.Log.Info("a sessão caiu: o Player IA espera o jogo voltar.");
            return;
        }

        if (reason == DisconnectReasons.Shutdown)
        {
            await Autopilot.StopQuietlyAsync(ctx);
            await HeroCombat.ReleaseMovementAsync(ctx);
            PlayerMemory.SaveProgress(ctx);
        }
    }
}
