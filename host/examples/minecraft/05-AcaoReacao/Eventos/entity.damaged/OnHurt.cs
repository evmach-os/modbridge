// OnHurt — ação de evento "entity.damaged": a REAÇÃO a um golpe recebido.
//
// e.SourceId = quem foi atingido, e.TargetId = quem bateu (vazio em queda, fogo...), data "amount" e "cause".
// Só interessa o próprio jogador:
// 0. marca a hora do dano (Reflex.MarkHurt): comer por fome espera 5 s sem dano;
// 1. reage na hora: com o escudo na mão secundária, as mãos livres e alguém para encarar → ação assíncrona
//    "erguer-escudo" virada para quem bateu; senão → ação assíncrona "esquivar" (as duas são Skip: golpes seguidos
//    não empilham reações);
// 2. se quem bateu é um NPC vivo (npc.query), ele vira ameaça para a autodefesa do Principal por 8 s — mesmo sem o
//    marcador "hostile" (ex.: um lobo irritado) — e o companheiro é chamado contra ele ("chamar-reforco").
//    Outro JOGADOR que bata em você (num servidor) não vira alvo: NPCs só.
// No modo construtor: só registra.

[OnEvent("entity.damaged")]
public sealed class OnHurt : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var playerId = Reflex.PlayerId;
        if (playerId is null || e.SourceId != playerId)
        {
            return;
        }

        Reflex.MarkHurt();
        var amount = e.GetDouble("amount") ?? 0;
        var attacker = e.TargetId;
        var hits = ctx.State.Increment("golpesRecebidos");
        var from = string.IsNullOrEmpty(attacker) ? string.Empty : $" de {attacker}";
        ctx.Log.Info($"levei {amount:0.#} de dano{from} ({hits}º golpe recebido).");

        if (Reflex.BuilderMode)
        {
            ctx.Log.Info($"modo construtor: sem esquiva nem contra-ataque (diga {Reflex.BuilderCommand} para voltar ao combate).");
            return;
        }

        if (!string.IsNullOrEmpty(attacker) && Reflex.CanBlock(ctx) && Reflex.HandsBusyWith is null)
        {
            ctx.Actions.Run(Reflex.ShieldAction, ActionArgs.Of(("alvo", attacker))); // escudo virado para quem bateu
        }
        else
        {
            ctx.Actions.Run(Reflex.DodgeAction, ActionArgs.Of(("atacante", attacker))); // sem escudo (ou mãos ocupadas): esquiva
        }

        if (string.IsNullOrEmpty(attacker) || !ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery))
        {
            return; // queda, fogo... (ninguém para enfrentar), ou sem como saber quem bateu
        }

        EntityState? npc;
        try
        {
            npc = await ctx.Session.Npcs.TryGetAsync(attacker, ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para identificar o atacante: {ex.Message}");
            return;
        }

        if (npc is not { Alive: true })
        {
            return; // não é NPC (outro jogador, por exemplo) ou já morreu
        }

        Reflex.RememberAttacker(attacker);
        if (Reflex.CompanionId is not null)
        {
            ctx.Actions.Run(Reflex.BackupAction, ActionArgs.Of(("alvo", attacker)));
        }
    }
}
