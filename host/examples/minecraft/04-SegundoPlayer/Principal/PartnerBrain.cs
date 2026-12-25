// PartnerBrain — ação principal: o "cérebro" do parceiro (máquina de estados).
//
// A cada 0,4 s:
// 1. sem parceiro (ainda não chegou, caiu, sumiu): roda "chamar-parceiro" (no máximo a cada 5 s, e respeitando a
//    espera depois de uma recusa do servidor). Nunca acumula parceiros: com o dono morto (tela de morte), a ação não
//    chama ninguém e espera ele renascer; e se o parceiro some LOGO depois de chegar (menos de 3 s), o próximo chamado
//    espera 5 s, 10 s, 20 s... até 1 min (Partner.Lost/WarnQuickLoss);
// 2. lê o parceiro e o dono e DECIDE o estado, nesta ordem de prioridade:
//    a) recuar   — vida do parceiro abaixo de 35 % (fica até recuperar 70 %): segue colado no dono;
//    b) defender — um mob hostil a até 10 m do DONO que o parceiro PERCEBE (vê com linha de visada ou ouve;
//                  perception.vision). Sem visão, defende pelo que está perto do dono;
//    c) o modo escolhido pelo dono (clique no parceiro): seguir, coletar e entregar, ou ocioso;
// 3. na troca de estado, faz a transição (log + comandos de entrada) e, em todo "pensamento", mantém o estado:
//    seguir de novo depois de outra ação, pedir a próxima coleta, disparar a defesa, ou um gesto ocioso (animação ou
//    olhar para o dono — sem falar à toa).
//    "Seguir" normal: a uns 4–7 blocos do dono (o padrão do FollowAsync, 4,5 m, com a histerese do jogo: para ao chegar
//    e só volta a andar quando o dono se afasta mais 2,5 m), não colado; recuar segue colado (1 a 3 m) de propósito.
// A cada 3 s confere o RÓTULO em cima dele (Compartilhado/PartnerNames.cs): sozinho no mundo, "Nova"; com mais
// jogadores, "Nova (Pedro)" — e só chama o jogo quando muda (alguém entrou ou saiu, ou o dono trocou o nome).
//
// O modo escolhido e o nome próprio ficam no ctx.State (sobrevivem ao hot reload e, com o .state/, a reinícios do
// projeto). Ações longas (coletar, defender) são assíncronas e canceladas na troca de estado; a troca de modo é
// síncrona (Acoes/Sincronas/CycleMode.cs).

/// <summary>Decisão do cérebro: o estado, o motivo e, para "defender", o alvo.</summary>
public sealed record PartnerPlan(PartnerState State, string Reason, string? TargetId = null);

public sealed class PartnerBrain : ModScript
{
    private static readonly TimeSpan ThinkEvery = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan IdleEvery = TimeSpan.FromSeconds(9);
    private static readonly TimeSpan LabelEvery = TimeSpan.FromSeconds(3);

    public override Task OnStart(ScriptContext ctx)
    {
        Partner.ChosenMode = ctx.State.Get("modo", PartnerState.Follow);

        // O nome guardado vale mais que um escolhido na pressa (se "chamar-parceiro" rodou antes deste OnStart, o
        // rótulo é corrigido na próxima conferida).
        if (PartnerNames.Clean(ctx.State.Get<string?>("nome", null)).Name is { } saved)
        {
            Partner.SetName(saved);
            ctx.Log.Info($"nome do parceiro: {saved} (guardado no ctx.State; troque com !nome no chat).");
        }

        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.NpcQuery))
        {
            ctx.Log.Info("sem npc.query: o parceiro não identifica inimigos (sem defesa automática).");
        }
        else if (!caps.Has(CapabilityNames.PerceptionVision))
        {
            ctx.Log.Info("sem perception.vision: o parceiro defende pelo que está perto do dono, sem precisar ver.");
        }

        if (!caps.Has(CapabilityNames.EventsCompanion))
        {
            ctx.Log.Info("sem events.companion: sem troca de modo por clique (use \"Executar ação\") e a coleta espera pelo tempo-limite.");
        }

        ctx.Log.Info($"modo escolhido: {Partner.Describe(Partner.ChosenMode)}. Clique no parceiro para trocar; agachado + clique: relatório; !nome no chat.");
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (!ctx.Time.Every("pensar", ThinkEvery))
        {
            return;
        }

        ctx.State.Set("modo", Partner.ChosenMode);
        if (Partner.ChosenName is { } name)
        {
            ctx.State.Set("nome", name); // o "!nome" troca em Partner; aqui ele fica guardado
        }

        var id = Partner.CompanionId;
        if (id is null)
        {
            if (Partner.CanRetry
                && !ctx.Actions.IsRunning(Partner.SummonAction)
                && ctx.Time.Every("rechamar", TimeSpan.FromSeconds(5)))
            {
                ctx.Actions.Run(Partner.SummonAction);
            }

            return;
        }

        try
        {
            await ThinkAsync(ctx, id);
        }
        catch (ModBridgeException ex) when (Partner.IsDegraded(ex))
        {
            Partner.WarnOnce(ctx, "cerebro:" + ex.GetType().Name, $"o cérebro do parceiro perdeu um acesso ({ex.Message}); seguindo com o que der.");
        }
        catch (ModBridgeException ex)
        {
            if (ctx.Time.Every("erroCerebro", TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Warn($"cérebro do parceiro: {ex.Message}");
            }
        }
    }

    private static async Task ThinkAsync(ScriptContext ctx, string id)
    {
        var ct = ctx.CancellationToken;
        var companion = await ctx.Session.Companions.TryGetAsync(id, ct);
        if (companion is null || !companion.Alive)
        {
            var wait = Partner.Lost(); // sumiu logo depois de chegar? então o próximo chamado espera mais
            ctx.Actions.Cancel(Partner.CollectAction);
            ctx.Actions.Cancel(Partner.DefendAction);
            if (wait > TimeSpan.Zero)
            {
                Partner.WarnQuickLoss(ctx, wait);
            }
            else
            {
                ctx.Log.Warn($"{Partner.Name} sumiu (caiu ou foi removido); chamando de novo em instantes (com o mesmo nome).");
            }

            return;
        }

        var owner = await ctx.Session.Player.GetAsync(Partner.OwnerId, ct);
        var plan = await DecideAsync(ctx, companion, owner, ct);
        if (plan.State != Partner.Current)
        {
            await EnterAsync(ctx, id, plan, ct);
        }

        await KeepAsync(ctx, id, plan, ct);

        if (ctx.Time.Every("rotulo", LabelEvery))
        {
            await PartnerNames.KeepLabelAsync(ctx, id, null, ct); // "Nova" sozinho; "Nova (Pedro)" com mais gente
        }
    }

    private static async Task<PartnerPlan> DecideAsync(ScriptContext ctx, EntityState companion, EntityState owner, CancellationToken ct)
    {
        var current = Partner.Current;

        // a) Vida baixa: recua até se recuperar bem (a diferença entre 35 % e 70 % evita liga-desliga).
        if (!Partner.IsInvulnerable(companion) && companion.MaxHealth > 0)
        {
            var health = companion.HealthFraction;
            if (current == PartnerState.Retreat && health < Partner.RecoverHealth)
            {
                return new(PartnerState.Retreat, $"ainda ferido ({health:P0})");
            }

            if (health < Partner.RetreatHealth)
            {
                return new(PartnerState.Retreat, $"vida em {health:P0}");
            }
        }

        // b) Defender o dono. Enquanto a briga continua, não procura outro alvo.
        if (current == PartnerState.Defend && ctx.Actions.IsRunning(Partner.DefendAction))
        {
            return new(PartnerState.Defend, "ainda na briga");
        }

        var threat = await FindThreatAsync(ctx, companion, owner, ct);
        if (threat is not null)
        {
            var name = string.IsNullOrEmpty(threat.Name) ? threat.Type : threat.Name;
            return new(PartnerState.Defend, $"{name} a {threat.DistanceTo(owner):0.0} m do dono", threat.Id);
        }

        // c) O modo escolhido pelo dono.
        return new(Partner.ChosenMode, "modo escolhido pelo dono");
    }

    private static async Task<EntityState?> FindThreatAsync(ScriptContext ctx, EntityState companion, EntityState owner, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.NpcQuery) || owner.Position is null)
        {
            return null;
        }

        var nearOwner = await ctx.Session.Npcs.ListAsync(near: owner.Position, radius: Partner.DefendRadius, ct: ct);
        var hostiles = nearOwner
            .Where(n => n.Alive && n.IsHostile)
            .OrderBy(n => n.DistanceTo(owner))
            .ToList();
        if (hostiles.Count == 0)
        {
            return null;
        }

        if (!caps.Has(CapabilityNames.PerceptionVision))
        {
            return hostiles[0];
        }

        HashSet<string> perceived;
        try
        {
            // "Percebe" = vê com linha de visada ou ouve (o som tem a origem).
            var report = await ctx.Session.Perception.GetAsync(companion.Id, ct);
            perceived = report.Seen
                .Where(s => s.LineOfSight && s.Entity is not null)
                .Select(s => s.Entity.Id)
                .Concat(report.Heard.Where(h => h.Source is not null && !string.IsNullOrEmpty(h.Source.Id)).Select(h => h.Source.Id))
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (ModBridgeException ex)
        {
            Partner.WarnOnce(ctx, "visaoParceiro", $"sem a visão do parceiro ({ex.Message}): ele defende pelo que está perto do dono.");
            return hostiles[0];
        }

        var hint = Partner.TakeThreatHint();
        return hostiles.FirstOrDefault(h => h.Id == hint && perceived.Contains(h.Id))
               ?? hostiles.FirstOrDefault(h => perceived.Contains(h.Id));
    }

    private static async Task EnterAsync(ScriptContext ctx, string id, PartnerPlan plan, CancellationToken ct)
    {
        var from = Partner.Current;
        Partner.Current = plan.State;
        var transitions = ctx.State.Increment("transicoes");
        ctx.Log.Info($"{Partner.Name} #{transitions}: {Partner.Describe(from)} → {Partner.Describe(plan.State)} ({plan.Reason}).");

        if (plan.State != PartnerState.Collect)
        {
            ctx.Actions.Cancel(Partner.CollectAction);
        }

        if (plan.State != PartnerState.Defend)
        {
            ctx.Actions.Cancel(Partner.DefendAction);
        }

        var companions = ctx.Session.Companions;
        switch (plan.State)
        {
            case PartnerState.Follow:
                Partner.TakeFollowRequest();
                await companions.FollowAsync(id, maxDistance: 64, ct: ct);
                break;

            case PartnerState.Collect:
                Partner.RequestFollow(); // entre uma coleta e outra, acompanha o dono
                break;

            case PartnerState.Retreat:
                Partner.TakeFollowRequest();
                await PartnerTalk.SayAsync(ctx, id, "Estou ferido! Vou ficar atrás de você.", ct);
                await companions.FollowAsync(id, minDistance: 1, maxDistance: 3, speed: 1.3, ct: ct);
                break;

            case PartnerState.Idle:
                await companions.StopAsync(id, ct);
                if (Partner.OwnerId is { } ownerId)
                {
                    await companions.LookAtEntityAsync(id, ownerId, ct);
                }

                break;

            case PartnerState.Defend:
                ctx.State.Increment("defesas"); // KeepAsync dispara a ação "defender" logo em seguida
                break;
        }
    }

    private static async Task KeepAsync(ScriptContext ctx, string id, PartnerPlan plan, CancellationToken ct)
    {
        var companions = ctx.Session.Companions;
        switch (Partner.Current)
        {
            case PartnerState.Follow:
                if (Partner.TakeFollowRequest())
                {
                    await companions.FollowAsync(id, maxDistance: 64, ct: ct);
                }

                break;

            case PartnerState.Retreat:
                if (Partner.TakeFollowRequest())
                {
                    await companions.FollowAsync(id, minDistance: 1, maxDistance: 3, speed: 1.3, ct: ct);
                }

                break;

            case PartnerState.Collect:
                if (ctx.Actions.IsRunning(Partner.CollectAction))
                {
                    break;
                }

                if (ctx.Time.Every("coletar", TimeSpan.FromSeconds(3)))
                {
                    ctx.Actions.Run(Partner.CollectAction);
                }
                else if (Partner.TakeFollowRequest())
                {
                    await companions.FollowAsync(id, maxDistance: 64, ct: ct);
                }

                break;

            case PartnerState.Defend:
                if (plan.TargetId is not null && !ctx.Actions.IsRunning(Partner.DefendAction))
                {
                    ctx.Actions.Run(Partner.DefendAction, ActionArgs.Of(("alvo", plan.TargetId)));
                }

                break;

            case PartnerState.Idle:
                if (ctx.Time.Every("ocioso", IdleEvery))
                {
                    await FidgetAsync(ctx, id, ct);
                }

                break;
        }
    }

    /// <summary>
    /// Um gesto ao acaso enquanto está ocioso: animação ou olhar para o dono. Sem falas: frase periódica só para mostrar
    /// que está ativo enche o chat — que ele está ativo, já dá para ver.
    /// </summary>
    private static async Task FidgetAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        ctx.State.Increment("gestosOciosos");
        switch (Random.Shared.Next(2))
        {
            case 0:
                var animation = PartnerTalk.Pick(PartnerTalk.IdleAnimations);
                ctx.Log.Debug($"parceiro ocioso: {animation}.");
                await PartnerTalk.AnimateAsync(ctx, id, animation, TimeSpan.FromSeconds(3), ct);
                break;

            default:
                if (Partner.OwnerId is { } ownerId)
                {
                    await ctx.Session.Companions.LookAtEntityAsync(id, ownerId, ct);
                }

                break;
        }
    }
}
