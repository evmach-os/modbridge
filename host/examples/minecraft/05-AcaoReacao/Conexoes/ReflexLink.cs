// ReflexLink — conexão com o jogo: diz o que vai funcionar nesta sessão e arruma a casa ao sair.
//
// OnConnectedAsync (começo, cada hot reload e quando o jogo reconecta): confere TODAS as capacidades que os
// reflexos usam e escreve UM aviso com o que fica de fora — é assim que o exemplo "degrada": cada parte confere a
// sua capacidade antes de agir e segue sem ela. Sem player.inventory/player.equip (protocolo 1.3: jogo antigo ou
// outro jogo), o mesmo aviso explica o combate de antes: golpes com o que estiver na mão, sem arco nem escudo, e
// comida só na mão secundária. Também identifica o jogador e se a sessão é um servidor remoto (relé): lá, agir com o
// próprio personagem (inclusive trocar de item) é sempre permitido, mas hora/clima exigem o grupo "world".
//
// OnDisconnectedAsync: as ações já foram canceladas pelo host. Ao parar o projeto, solta as teclas (uma esquiva ou
// um passo de aproximação cortado no meio não deixa o jogador andando sozinho); a sessão caiu: esquece o jogador, o
// companheiro, o inventário e quem estava com as mãos.

public sealed class ReflexLink : IConnectionHandler
{
    private static readonly (string Capability, string Feature)[] Features =
    [
        (CapabilityNames.PlayerQuery, "saber a vida e a posição"),
        (CapabilityNames.NpcQuery, "enxergar inimigos"),
        (CapabilityNames.PlayerAttack, "golpear"),
        (CapabilityNames.PlayerLook, "mirar"),
        (CapabilityNames.PlayerMovement, "esquivar e se aproximar"),
        (CapabilityNames.PlayerJump, "pular na esquiva"),
        (CapabilityNames.PlayerInventory, "ler a barra, as mãos e a fome"),
        (CapabilityNames.PlayerEquip, "trocar o item da mão (espada, arco, escudo, comida)"),
        (CapabilityNames.PlayerUseItem, "comer, atirar com o arco e erguer o escudo"),
        (CapabilityNames.EventsEntity, "sentir golpes e ler o chat"),
        (CapabilityNames.WorldQuery, "saber se é noite"),
        (CapabilityNames.WorldTime, "pular a noite"),
        (CapabilityNames.CompanionControl, "chamar o companheiro"),
        (CapabilityNames.PlayerChat, "anunciar no chat"),
    ];

    public async Task OnConnectedAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        var missing = Features
            .Where(f => !caps.Has(f.Capability))
            .Select(f => $"{f.Feature} ({f.Capability})")
            .ToList();
        if (missing.Count == 0)
        {
            ctx.Log.Info("todas as capacidades presentes: reflexos completos.");
        }
        else
        {
            var fallback = Reflex.HasKit(ctx)
                ? string.Empty
                : " Sem ler/trocar o item da mão, o combate é o de antes: golpes com o que estiver na mão, sem arco nem "
                  + "escudo, e come o que estiver na mão secundária só com a vida baixa.";
            ctx.Log.Warn($"nesta sessão fica de fora: {string.Join("; ", missing)}.{fallback} O resto funciona normalmente.");
        }

        var viaRelay = caps.GetParam(CapabilityNames.PlayerQuery, "via")?.AsString() == "relay";
        if (viaRelay)
        {
            ctx.Log.Info("servidor remoto com o ModBridge (relé): o seu personagem sempre obedece; hora e clima dependem do grupo \"world\".");
        }

        if (Reflex.PlayerId is not null || !caps.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        try
        {
            Reflex.PlayerId = (await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken)).Id;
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
            Reflex.PlayerId = null;
            Reflex.CompanionId = null;
            Reflex.IsNight = false;
            Reflex.Inventory = null;
            Reflex.ResetHands();
            ctx.Log.Info("a sessão caiu: os reflexos esperam o jogo voltar.");
            return;
        }

        if (reason == DisconnectReasons.Shutdown && ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            await Reflex.ReleaseMovementAsync(ctx);
        }
    }
}
