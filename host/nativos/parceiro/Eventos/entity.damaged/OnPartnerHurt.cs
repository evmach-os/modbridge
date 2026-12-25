// OnPartnerHurt — ação de evento "entity.damaged": alguém bateu no parceiro.
//
// e.SourceId = quem foi atingido, e.TargetId = quem bateu (vazio em queda, fogo...), data "amount" e "cause".
// Só interessa o parceiro atingido por um JOGADOR: a afinidade com ele desce (-0,15, nota "me bateu") e vira
// lembrança importante — o parceiro reclama na hora e, depois, cumprimenta essa pessoa com desconfiança, mesmo em
// outra sessão. Mob batendo não muda relação (a defesa e a memória de ameaças cuidam disso).
// Golpes seguidos do mesmo jogador contam uma vez a cada 3 s (uma briga não zera a afinidade num segundo).
// Precisa de events.entity. No Minecraft, o parceiro invulnerável (extra["invulnerable"]) não leva dano: sem evento.

[OnEvent("entity.damaged")]
public sealed class OnPartnerHurt : IEventHandler
{
    private static readonly TimeSpan SameAttackerEvery = TimeSpan.FromSeconds(3);

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        var attacker = e.TargetId;
        if (id is null || e.SourceId != id || string.IsNullOrEmpty(attacker))
        {
            return;
        }

        var name = await PlayerNameAsync(ctx, attacker);
        if (name is null || !ctx.Time.Every("pancada:" + attacker, SameAttackerEvery))
        {
            return; // não foi um jogador (ou já contou este golpe)
        }

        var isOwner = attacker == Partner.OwnerId;
        var line = PartnerMemory.Hit(ctx, name, isOwner);
        var relation = PartnerMemory.World(ctx).About(name);
        ctx.Log.Info($"{name} bateu no parceiro ({(e.GetDouble("amount") ?? 0):0.#} de dano): afinidade {relation.Affinity:+0.00;-0.00;0}.");
        await PartnerTalk.SayAsync(ctx, id, line, ctx.CancellationToken, PartnerMood.Startled);
    }

    /// <summary>Nome do jogador com esse ID, ou nulo se não for um jogador.</summary>
    private static async Task<string?> PlayerNameAsync(ScriptContext ctx, string entityId)
    {
        if (Partner.NameOf(entityId) is { } known)
        {
            return known; // o cérebro já viu esse jogador na lista
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return null;
        }

        try
        {
            var players = await ctx.Session.Player.GetPlayersAsync(ctx.CancellationToken);
            var player = players.FirstOrDefault(p => p.Id == entityId);
            if (player is null)
            {
                return null;
            }

            var name = Partner.PlayerName(player);
            Partner.RememberName(entityId, name);
            return name;
        }
        catch (ModBridgeException)
        {
            return null;
        }
    }
}
