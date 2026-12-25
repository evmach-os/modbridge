// DefendOwner — ação assíncrona "defender": o parceiro ataca um hostil que ameaça o dono.
//
// O cérebro (Principal/PartnerBrain.cs) escolhe o alvo — um hostil perto do dono que o parceiro PERCEBE — e roda
// esta ação com o argumento "alvo", com arma ou, sem ela, bem de vida (ferido e sem arma, ele fica perto do dono). Ao
// atacar, o jogo põe na mão a melhor arma que ele carrega (protocolo 1.4). Ela:
// 1. manda atacar (companion attack) e solta um grito de guerra;
// 2. a cada 0,5 s confere: o jogo avisou o fim do ataque (companion.action_finished)? o alvo morreu ou sumiu
//    (npc.query)? o parceiro ficou fraco demais (aí desiste — o cérebro passa para "recuar")?
// 3. venceu: comemora (animação "celebrate" + fala) e guarda a vitória na memória do mundo, com o nome do inimigo e
//    o dia do jogo ("dia 4: Derrubei Zumbi defendendo Pedro.").
// Desiste depois de 25 s (alvo fugiu, ficou preso...).
//
// Concurrency = Replace: um alvo novo cancela a briga anterior (o parceiro troca de alvo na hora).

[Action(Partner.DefendAction, Description = "O parceiro ataca um hostil perto do dono (argumento alvo = ID do inimigo).", Concurrency = ActionConcurrency.Replace)]
public sealed class DefendOwner : IAsyncAction
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(25);

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var id = Partner.CompanionId;
        if (id is null || Partner.PoweredOff)
        {
            ctx.Log.Info(id is null ? "o parceiro ainda não chegou." : "o parceiro está desligado.");
            return;
        }

        var targetId = args.Get("alvo", string.Empty);
        if (string.IsNullOrEmpty(targetId))
        {
            ctx.Log.Info("\"defender\" precisa do argumento \"alvo\" (ID do inimigo); no dia a dia, o cérebro do parceiro escolhe sozinho.");
            return;
        }

        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.CompanionControl))
        {
            Partner.WarnOnce(ctx, "defesaSemControle", "sem companion.control: o parceiro não ataca.");
            return;
        }

        var canCheckTarget = caps.Has(CapabilityNames.NpcQuery);
        var companions = ctx.Session.Companions;
        var won = false;
        var targetName = "um inimigo";
        try
        {
            if (canCheckTarget && await ctx.Session.Npcs.TryGetAsync(targetId, ct) is { } foe)
            {
                targetName = string.IsNullOrEmpty(foe.Name) ? foe.Type : foe.Name;
            }

            using var attack = Partner.Expect(id, "attack");
            await companions.AttackAsync(id, targetId, ct);
            ctx.Log.Info($"o parceiro partiu para cima de {targetName} ({targetId})!");
            await PartnerTalk.SayAsync(ctx, id, PartnerTalk.Pick(PartnerTalk.DefendLines), ct, PartnerMood.Charge);

            var deadline = DateTimeOffset.UtcNow + GiveUpAfter;
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(500, ct);
                if (attack.IsDone)
                {
                    won = attack.Succeeded; // o jogo avisou o fim do ataque
                    break;
                }

                if (canCheckTarget)
                {
                    var target = await ctx.Session.Npcs.TryGetAsync(targetId, ct);
                    if (target is null || !target.Alive)
                    {
                        won = true;
                        break;
                    }
                }

                var self = await companions.TryGetAsync(id, ct);
                if (self is null)
                {
                    break; // o parceiro caiu: o handler de entity.died e o cérebro cuidam disso
                }

                if (Partner.OwnerPosition is { } owner && self.Position is { } here && here.DistanceTo(owner) > Partner.FightLeash)
                {
                    ctx.Log.Info("o dono se afastou: largo a briga e vou atrás dele.");
                    break;
                }

                if (self.MaxHealth > 0 && self.HealthFraction < Partner.RetreatHealth && !Partner.IsInvulnerable(self))
                {
                    ctx.Log.Info("o parceiro está ferido demais para continuar a briga.");
                    break;
                }
            }
        }
        catch (ModBridgeNotFoundException)
        {
            ctx.Log.Debug("o alvo (ou o parceiro) sumiu no meio da briga.");
        }
        catch (ModBridgeException ex) when (Partner.IsDegraded(ex))
        {
            Partner.WarnOnce(ctx, "defesaRecusada", $"o jogo não deixou o parceiro atacar ({ex.Message}).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"defesa interrompida: {ex.Message}");
        }
        finally
        {
            // Atacar substitui o "seguir": depois da briga, o Principal manda o parceiro voltar para perto do dono.
            Partner.RequestFollow();
        }

        if (!won)
        {
            return;
        }

        var wins = PartnerMemory.Victory(ctx, targetName, targetId);
        ctx.Log.Info($"{targetName} eliminado ({wins}ª vitória do parceiro neste mundo).");
        await PartnerTalk.AnimateAsync(ctx, id, "celebrate", TimeSpan.FromSeconds(2), ct);
        await PartnerTalk.SayAsync(ctx, id, PartnerTalk.Pick(PartnerTalk.VictoryLines), ct, PartnerMood.Glad);
    }
}
