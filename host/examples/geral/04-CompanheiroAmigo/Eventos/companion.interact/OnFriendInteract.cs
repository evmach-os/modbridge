// OnFriendInteract — ação de evento "companion.interact".
//
// O jogador interagiu com um companheiro: e.SourceId = o jogador, e.TargetId = o companheiro; os dados trazem
// "hand", "item" e "sneaking". A resposta:
// 1. o companheiro olha para o jogador;
// 2. responde (a fala muda conforme quantas vezes já conversaram — contador no ctx.State desta classe);
// 3. se o jogador estava agachado, acena (animação "wave"; se o jogo não tiver, só aparece um aviso).

[OnEvent("companion.interact")]
public sealed class OnFriendInteract : IEventHandler
{
    private static readonly string[] Lines =
    [
        "Oi! Que bom te ver.",
        "Você de novo? Adoro companhia!",
        "A gente já é praticamente uma dupla.",
        "Pode contar comigo para o que precisar.",
    ];

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var talks = ctx.State.Increment("conversas");
        var sneaking = e.GetBool("sneaking") ?? false;
        var item = e.GetString("item");
        ctx.Log.Info(
            $"conversa nº {talks} com {e.SourceId} "
            + $"(agachado: {(sneaking ? "sim" : "não")}, item: {(string.IsNullOrEmpty(item) ? "nenhum" : item)}).");

        if (!ctx.Session.Capabilities.Has(CapabilityNames.CompanionControl) || string.IsNullOrEmpty(e.TargetId))
        {
            return;
        }

        var companions = ctx.Session.Companions;
        var ct = ctx.CancellationToken;
        var friendId = e.TargetId;
        try
        {
            if (!string.IsNullOrEmpty(e.SourceId))
            {
                await companions.LookAtEntityAsync(friendId, e.SourceId, ct);
            }

            var line = Lines[(int)((talks - 1) % Lines.Length)];
            await companions.SayAsync(friendId, line, ct: ct);

            if (sneaking)
            {
                await companions.PlayAnimationAsync(friendId, "wave", duration: TimeSpan.FromSeconds(2), ct: ct);
            }
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"o companheiro não conseguiu responder: {ex.Message}");
        }
    }
}
