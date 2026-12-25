// OnDied — ação de evento "entity.died": o jogador morreu (e.SourceId = quem morreu; e.TargetId = quem matou, se houver;
// data "cause").
//
// Morrer no Minecraft = perder a mochila e voltar ao ponto de renascer. Aqui: cancela o plano em andamento, conta a morte
// e guarda o que tinha (memória "Jogador": o progresso de antes vira o episódio da morte) e narra. Depois de renascer
// (clique em "Renascer" na tela de morte — o piloto não aperta), o sistema de utilidade recomeça sozinho: a mochila está
// vazia, então as receitas refazem desde a madeira (os passos já feitos são pulados pelas condições "tem:").
// O reflexo aprende com a morte também: o impacto "morri" (−15) vai para as decisões dos segundos anteriores.

[OnEvent(EventTypes.EntityDied)]
public sealed class OnDied : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var me = Hero.PlayerId;
        if (me is null || e.SourceId != me)
        {
            return Task.CompletedTask;
        }

        var cause = e.GetString("cause");
        var killer = string.IsNullOrEmpty(e.TargetId) ? null : e.TargetId;
        var why = !string.IsNullOrEmpty(cause) ? cause : killer is not null ? $"atacado por {killer}" : "causa desconhecida";
        ctx.Plans.Active(Hero.Agent)?.Cancel($"morri ({why})");
        Hero.SetShelter([]);
        // A mochila ficou no chão: a última leitura não vale mais (as receitas pulariam passos achando que ainda tem).
        Hero.Inventory = null;
        ctx.Fire(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3), ctx.CancellationToken); // renascer
            await Hero.RefreshInventoryAsync(ctx, ctx.CancellationToken);
        }, "reler a mochila depois de morrer");
        var deaths = PlayerMemory.Died(ctx, why, Hero.Position);
        ctx.Log.Warn($"o jogador morreu ({why}); mortes neste mundo: {deaths}. Clique em \"Renascer\" para ele continuar.");
        PlayerVoice.Say(ctx, deaths == 1 ? "Morri! Vou recomeçar com mais cuidado." : $"Morri de novo ({deaths}ª vez). Recomeçando.", important: true);
        return Task.CompletedTask;
    }
}
