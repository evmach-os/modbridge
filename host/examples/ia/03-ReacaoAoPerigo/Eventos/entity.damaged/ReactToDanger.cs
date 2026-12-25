// ReactToDanger — ação de evento "entity.damaged": o jogador levou dano; a IA local decide a reação.
//
// O evento chega para QUALQUER entidade atingida: e.SourceId = quem foi atingido, e.TargetId = quem bateu (vazio em
// queda, fogo...), data "amount" e "cause". Aqui só interessa o jogador local, no máximo uma decisão a cada 2 s.
//
// 1. DECIDIR: DecideOrDefaultAsync<Reacao> pede ao perfil padrão ("visao") uma Reacao tipada, com o contexto do
//    jogo (vida, posição, quem está por perto, eventos recentes). Sem o motor-llm (ou se ele demorar mais que o
//    "timeoutMs" do perfil), devolve a reserva: a regra simples Reacao.ByRule.
// 2. AGIR: Fugir → vira de costas e corre 2 s; Lutar → encara quem bateu e golpeia; Ignorar → nada.

[OnEvent("entity.damaged")]
public sealed class ReactToDanger : IEventHandler
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ct);
            if (e.SourceId != me.Id || !ctx.Time.Every("reagir", MinInterval))
            {
                return;
            }

            var amount = e.GetDouble("amount") ?? 0;
            var cause = e.GetString("cause") ?? "desconhecida";
            var attacker = string.IsNullOrEmpty(e.TargetId) ? null : e.TargetId;
            var health = me.MaxHealth > 0 ? me.HealthFraction : 1.0;
            var from = attacker is null ? string.Empty : $", de {attacker}";

            // Decisão tipada, com contexto do jogo; sem IA, a regra simples.
            var reaction = await ctx.Ai()
                .Prompt($"Você levou {amount:0.#} de dano (causa: {cause}{from}). Fugir, lutar ou ignorar?")
                .AppendSystem("Você decide como o jogador reage ao perigo. Pense na vida dele e em quem está perto.")
                .WithContext(GameContext.Player | GameContext.Nearby | GameContext.RecentEvents)
                .DecideOrDefaultAsync(Reacao.ByRule(health, attacker is not null), ct);

            var count = ctx.State.Increment("reacoes");
            ctx.Log.Info($"reação nº {count}: {amount:0.#} de dano ({cause}) → {reaction.Escolha} — {reaction.Motivo ?? "sem motivo"}.");
            await ReactAsync(ctx, reaction.Escolha, attacker, ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para reagir ao dano: {ex.Message}");
        }
    }

    private static async Task ReactAsync(ScriptContext ctx, Escolha choice, string? attacker, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        var player = ctx.Session.Player;
        switch (choice)
        {
            case Escolha.Fugir when caps.Has(CapabilityNames.PlayerMovement):
                if (caps.Has(CapabilityNames.PlayerLook))
                {
                    await player.TurnAsync(180, ct: ct); // de costas para o perigo
                }

                await player.SetMovementAsync(forward: 1, sprint: true, duration: TimeSpan.FromSeconds(2), ct: ct);
                break;

            case Escolha.Lutar when attacker is not null:
                if (caps.Has(CapabilityNames.PlayerLook))
                {
                    await player.LookAtEntityAsync(attacker, ct: ct);
                }

                if (caps.Has(CapabilityNames.PlayerAttack))
                {
                    await player.AttackAsync(attacker, ct: ct);
                }

                break;

            default:
                break; // Ignorar (ou sem a capacidade de agir): só fica no log.
        }
    }
}
