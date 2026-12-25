// OnChatCommand — ação de evento "player.chat": comandos do jogador pelo chat.
//
// e.SourceId = quem escreveu, data "message". Só mensagens do PRÓPRIO jogador que começam com "!" contam:
//   !construir → liga/desliga o modo construtor (ação síncrona "modo-construtor");
//   !amanhecer → pula a noite (world.time); sem essa capacidade (ex.: servidor sem o grupo "world"), avisa;
//   !status    → anuncia o resumo dos reflexos (combate, vida, o que está nas mãos, fome, dia/noite, companheiro).
// Os nossos próprios anúncios começam com "[ModBridge]", então nunca são confundidos com comandos.
// No Minecraft, o chat chega pelo lado servidor (events.entity) — em singleplayer ou pelo relé.

[OnEvent("player.chat")]
public sealed class OnChatCommand : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var text = (e.GetString("message") ?? string.Empty).Trim();
        if (!text.StartsWith('!'))
        {
            return Task.CompletedTask; // conversa normal
        }

        var playerId = Reflex.PlayerId;
        if (playerId is null || e.SourceId != playerId)
        {
            return Task.CompletedTask; // comandos só do próprio jogador
        }

        var command = text.Split(' ', 2)[0].ToLowerInvariant();
        switch (command)
        {
            case Reflex.BuilderCommand:
                ctx.Actions.Run(Reflex.BuilderAction);
                break;

            case Reflex.DawnCommand:
                SkipNight(ctx);
                break;

            case Reflex.StatusCommand:
                ctx.Actions.Run(Reflex.AnnounceAction, ActionArgs.Of(("mensagem", Reflex.Status())));
                break;

            default:
                ctx.Log.Debug($"comando desconhecido no chat: {command}");
                break;
        }

        return Task.CompletedTask;
    }

    private static void SkipNight(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldTime))
        {
            PostNotice(ctx, "[ModBridge] Não posso mudar a hora aqui (sem world.time). Aguente firme até o amanhecer!");
            return;
        }

        if (!Reflex.IsNight)
        {
            PostNotice(ctx, "[ModBridge] Ainda é dia.");
            return;
        }

        var skips = ctx.State.Increment("noitesPuladas");
        ctx.Log.Info($"pulando a noite a pedido do jogador ({skips}ª vez).");
        var ct = ctx.CancellationToken;
        ctx.Fire(() => Reflex.SetMorningAsync(ctx, ct), "amanhecer");
    }

    private static void PostNotice(ScriptContext ctx, string message) =>
        ctx.Actions.Run(Reflex.AnnounceAction, ActionArgs.Of(("mensagem", message)));
}
