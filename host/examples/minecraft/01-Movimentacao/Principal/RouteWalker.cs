// RouteWalker — ação principal: confere as capacidades, dispara a volta e aceita comandos pelo chat.
//
// - OnStart: confere player.query + player.movement + player.look (sem elas, só avisa e fica parado) e começa uma
//   volta pela rota: ctx.Actions.Run("percorrer") inicia a ação assíncrona em SEGUNDO PLANO — o OnStart não
//   espera a volta terminar (ela leva vários segundos).
// - OnEvent: mensagens do próprio jogador no chat (evento player.chat, capacidade events.entity):
//   "!rota" começa outra volta (a anterior é cancelada: Concurrency = Replace) e "!parar" cancela a volta.
// - OnTick: a cada 5 s, enquanto a volta roda, um sinal de vida no log.
//
// No Minecraft, movimento, câmera, pulo e chat são do LADO CLIENTE: funcionam em singleplayer, num servidor com
// o ModBridge e até num servidor sem o mod. A posição (player.query) vem do lado servidor ou do relé; num servidor
// sem o mod ela não existe e o exemplo avisa e fica parado.

public sealed class RouteWalker : ModScript
{
    private string? _playerId;

    public override async Task OnStart(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        var missing = new[] { CapabilityNames.PlayerQuery, CapabilityNames.PlayerMovement, CapabilityNames.PlayerLook }
            .Where(c => !caps.Has(c))
            .ToList();
        if (missing.Count > 0)
        {
            ctx.Log.Warn($"faltam {string.Join(", ", missing)}: o exemplo fica parado. No Minecraft, entre num mundo com o "
                         + "cliente (movimento e câmera são do lado cliente; a posição vem do servidor ou do relé).");
            return;
        }

        if (ctx.Session.Game != "minecraft")
        {
            ctx.Log.Info($"exemplo feito para o Minecraft rodando em \"{ctx.Session.Game}\": só usa a API genérica, deve funcionar igual.");
        }

        if (!caps.Has(CapabilityNames.PlayerJump))
        {
            ctx.Log.Info("sem player.jump: quando travar, o jogador só tenta passos de lado.");
        }

        if (!caps.Has(CapabilityNames.EventsEntity))
        {
            ctx.Log.Info("sem events.entity: os comandos pelo chat (!rota, !parar) não chegam; use \"Executar ação\" no Studio.");
        }

        _playerId = await TryGetPlayerIdAsync(ctx);
        if (_playerId is null)
        {
            ctx.Log.Warn("ainda não há jogador no mundo: diga \"!rota\" no chat quando entrar (ou recarregue o projeto).");
            return;
        }

        var starts = ctx.State.Increment("inicios");
        ctx.Log.Info($"movimentação pronta (início nº {starts}). No chat: \"!rota\" para outra volta, \"!parar\" para parar.");
        ctx.Actions.Run(RoutePlan.WalkAction);
    }

    public override Task OnTick(ScriptContext ctx)
    {
        if (ctx.Time.TickCount > 1
            && ctx.Time.Every("andando", TimeSpan.FromSeconds(5))
            && ctx.Actions.IsRunning(RoutePlan.WalkAction))
        {
            ctx.Log.Debug("ainda percorrendo a rota...");
        }

        return Task.CompletedTask;
    }

    public override async Task OnEvent(ScriptContext ctx, GameEvent e)
    {
        if (!e.Is(EventTypes.PlayerChat))
        {
            return;
        }

        var text = (e.GetString("message") ?? string.Empty).Trim().ToLowerInvariant();
        if (!text.StartsWith('!'))
        {
            return; // conversa normal (inclusive o nosso próprio resumo da volta)
        }

        _playerId ??= await TryGetPlayerIdAsync(ctx);
        if (_playerId is null || e.SourceId != _playerId)
        {
            return; // no multiplayer, só o próprio jogador comanda o próprio personagem
        }

        switch (text)
        {
            case "!rota":
                ctx.Log.Info("nova volta pedida pelo chat.");
                ctx.Actions.Run(RoutePlan.WalkAction);
                break;
            case "!parar":
                if (ctx.Actions.IsRunning(RoutePlan.WalkAction))
                {
                    ctx.Actions.Cancel(RoutePlan.WalkAction);
                    ctx.Log.Info("volta cancelada pelo chat.");
                }

                break;
        }
    }

    private static async Task<string?> TryGetPlayerIdAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return null;
        }

        try
        {
            return (await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken)).Id;
        }
        catch (ModBridgeException)
        {
            return null;
        }
    }
}
