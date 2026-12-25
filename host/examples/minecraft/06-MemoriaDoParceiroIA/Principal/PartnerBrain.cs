// PartnerBrain — ação principal: o "cérebro" do parceiro (máquina de estados) e os encontros que ele lembra.
//
// A cada 0,4 s:
// 1. sem parceiro (ainda não chegou, caiu, sumiu): roda "chamar-parceiro" (no máximo a cada 5 s, e respeitando a
//    espera depois de uma recusa do servidor). Nunca acumula parceiros: com o dono morto (tela de morte), a ação não
//    chama ninguém e espera ele renascer; e se o parceiro some LOGO depois de chegar (menos de 3 s), o próximo chamado
//    espera 5 s, 10 s, 20 s... até 1 min (Partner.Lost/WarnQuickLoss);
// 2. lê o parceiro e o dono e DECIDE o estado, nesta ordem de prioridade:
//    a) recuar   — vida do parceiro abaixo de 35 % (fica até recuperar 70 %): segue colado no dono;
//    b) defender — um mob hostil a até 10 m do DONO que o parceiro PERCEBE (vê com linha de visada ou ouve;
//                  perception.vision). Sem visão, defende pelo que está perto do dono. Só COM ARMA (protocolo 1.4:
//                  Partner.Armed, pelo inventário): sem arma, "ficar perto" (Cover) — avisa (no máximo 1×/min) e fica
//                  colado no dono até a ameaça passar ou alguém lhe dar uma arma;
//    c) o modo escolhido: seguir, coletar e entregar, ocioso ou ir até um lugar marcado ("!ir casa");
// 3. na troca de estado, faz a transição (log + comandos de entrada) e, em todo "pensamento", mantém o estado.
//    As TAREFAS pedidas pelo dono (minerar, pegar, entregar — Partner.Errands) rodam por cima do modo: enquanto uma
//    delas roda, o cérebro não manda seguir, coletar nem fazer gestos (o comando novo atropelaria a tarefa).
//    "Seguir" normal: a uns 4–7 blocos do dono (o padrão do FollowAsync, 4,5 m, com a histerese do jogo: para ao chegar
//    e só volta a andar quando o dono se afasta mais 2,5 m), não colado; recuar e "ficar perto sem arma" seguem colados
//    (1 a 3 m) de propósito. Ocioso, ele faz gestos (animação, olhar para o dono) — sem falar à toa: ele fala quando
//    falam com ele, quando uma tarefa termina ou falha, quando ganha um item, com perigo perto do dono e no reencontro.
//
// A cada 5 s, relê o EQUIPAMENTO (companion.inventory: tem arma? o que tem na mochila?) e os ENCONTROS (a parte de
// memória), e confere o RÓTULO em cima dele (Compartilhado/PartnerNames.cs: sozinho no mundo, "Nova"; com mais
// jogadores, "Nova (Pedro)" — só chama o jogo quando muda). Nos encontros: lê o dia do jogo (world.query) e a lista de
// jogadores; quem ficou longe por mais de 2 min e voltou (o dono sempre; os outros a até 12 m do parceiro) é
// cumprimentado pelo nome com o que a memória diz. A memória monta o cumprimento pronto ("Bem-vindo de volta, Pedro!
// Faz 2 dias de jogo que você saiu.") e a IA o diz do jeito dela, com a memória no pedido (PartnerVoice.GreetAsync:
// WithMemory) — disparado com ctx.Fire, para o cérebro do corpo não parar enquanto a IA pensa. Sem o motor, sai a frase
// pronta.
// "Quando vi cada jogador pela última vez" fica no ctx.State (sobrevive ao hot reload, então salvar um arquivo não faz
// o parceiro cumprimentar de novo); a relação (encontros, afinidade) fica na memória do mundo (PartnerMemory.Encounter).
// A conversa no chat é do cérebro de IA (Cerebros/PartnerMind.cs); este arquivo cuida do corpo — as ferramentas da IA
// (minerar, entregar_itens, ir_para_lugar...) rodam as mesmas ações que os comandos "!...".
//
// O modo escolhido fica no ctx.State (sobrevive ao hot reload). Ações longas (coletar, defender, ir até) são
// assíncronas e canceladas na troca de estado; a troca de modo é síncrona (Acoes/Sincronas/CycleMode.cs).

/// <summary>Decisão do cérebro: o estado, o motivo e, para "defender", o alvo.</summary>
public sealed record PartnerPlan(PartnerState State, string Reason, string? TargetId = null);

public sealed class PartnerBrain : ModScript
{
    private static readonly TimeSpan ThinkEvery = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan IdleEvery = TimeSpan.FromSeconds(9);
    private static readonly TimeSpan MeetEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GearEvery = TimeSpan.FromSeconds(5);

    public override Task OnStart(ScriptContext ctx)
    {
        Partner.ChosenMode = ctx.State.Get("modo", PartnerState.Follow);
        Partner.Destination = ctx.State.Get<string?>("destino", null);
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.NpcQuery))
        {
            ctx.Log.Info("sem npc.query: o parceiro não identifica inimigos (sem defesa automática nem ameaças na memória).");
        }
        else if (!caps.Has(CapabilityNames.PerceptionVision))
        {
            ctx.Log.Info("sem perception.vision: o parceiro defende pelo que está perto do dono, sem precisar ver.");
        }

        if (!caps.Has(CapabilityNames.WorldQuery))
        {
            ctx.Log.Info("sem world.query: as lembranças ficam sem o dia do jogo (e a memória \"por mundo\" usa um mundo padrão).");
        }

        if (!caps.Has(CapabilityNames.EventsCompanion))
        {
            ctx.Log.Info("sem events.companion: sem troca de modo nem presentes por clique (use \"Executar ação\").");
        }

        if (!caps.Has(CapabilityNames.CompanionInventory))
        {
            ctx.Log.Info("sem companion.inventory (protocolo 1.4): o parceiro não recebe itens nem troca de equipamento, e defende sempre (como antes).");
        }

        if (!caps.HasAll(CapabilityNames.CompanionDig, CapabilityNames.WorldBlocks))
        {
            ctx.Log.Info("sem companion.dig/world.blocks (protocolo 1.8): !minerar não funciona. Num servidor, peça ao dono a permissão \"companion.dig\".");
        }

        // A memória já está aberta (ela vive no host): o mesmo parceiro de ontem, neste mundo e em todos.
        var world = PartnerMemory.World(ctx);
        var allWorlds = PartnerMemory.Global(ctx);
        var owner = allWorlds.GetFact<string>(PartnerMemory.OwnerKey);
        var name = PartnerMemory.RememberedName(ctx);
        if (name is not null)
        {
            Partner.SetName(name); // o nome próprio vale desde já (logs, chat); sem nome, "chamar-parceiro" escolhe um
        }

        ctx.Log.Info($"memória do mundo \"{world.World}\": {world.EpisodeCount} lembranças, {world.Relationships.Count} pessoas, "
                     + $"{PartnerMemory.PlaceNames(ctx).Count} lugares. Global: dono {(owner is null ? "ainda desconhecido" : $"\"{owner}\"")}, "
                     + $"nome {(name is null ? "ainda não escolhido" : $"\"{name}\" (troque com !nome)")}.");
        ctx.Log.Info($"modo escolhido: {Partner.Describe(Partner.ChosenMode)}. Converse com ele no chat (!ajuda para os comandos); clique nele para trocar o modo.");
        return Task.CompletedTask;
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (!ctx.Time.Every("pensar", ThinkEvery))
        {
            return;
        }

        ctx.State.Set("modo", Partner.ChosenMode);
        ctx.State.Set("destino", Partner.Destination);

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
        catch (OperationCanceledException) when (!ctx.CancellationToken.IsCancellationRequested)
        {
            // O prazo de uma chamada estourou (o jogo demorou a responder): pensa de novo no próximo ciclo.
            if (ctx.Time.Every("cerebroDemorou", TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Info("o jogo demorou a responder ao cérebro do parceiro; seguindo.");
            }
        }
    }

    private static async Task ThinkAsync(ScriptContext ctx, string id)
    {
        var ct = ctx.CancellationToken;
        var companion = await ctx.Session.Companions.TryGetAsync(id, ct);
        if (companion is not null && await KeepPowerAsync(ctx, companion, ct))
        {
            return; // desligado: é o mesmo parceiro — nada de chamar outro nem de mandar ações
        }

        if (companion is null || !companion.Alive)
        {
            var wait = Partner.Lost(); // sumiu logo depois de chegar? então o próximo chamado espera mais
            ctx.Actions.Cancel(Partner.CollectAction);
            ctx.Actions.Cancel(Partner.DefendAction);
            ctx.Actions.Cancel(Partner.GoToAction);
            foreach (var errand in Partner.Errands)
            {
                ctx.Actions.Cancel(errand);
            }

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
        Partner.UpdateOwner(owner);
        if (ctx.Time.Every("encontros", MeetEvery))
        {
            await MeetAsync(ctx, companion, owner, ct);
        }

        if (ctx.Time.Every("equipamento", GearEvery))
        {
            await PartnerGear.RefreshAsync(ctx, id, ct); // Partner.Armed e o fato "equipamento" da memória
        }

        if (ctx.Time.Every("antena", TimeSpan.FromSeconds(10)))
        {
            await KeepAntennaAsync(ctx, id, ct);
        }

        var plan = await DecideAsync(ctx, companion, owner, ct);
        if (plan.State != Partner.Current)
        {
            await EnterAsync(ctx, id, plan, ct);
        }

        await KeepAsync(ctx, id, plan, ct);
    }

    /// <summary>
    /// Protocolo 1.6: com a vida em 0 ele DESLIGA em vez de morrer (sentado, apagado, invulnerável; religa sozinho em
    /// ~3 min ou com um minério). Avisa o dono UMA vez e para a coleta/defesa; ao religar, o cérebro entra de novo no
    /// modo escolhido. Verdadeiro = desligado (o cérebro não manda nada).
    /// </summary>
    private static async Task<bool> KeepPowerAsync(ScriptContext ctx, EntityState companion, CancellationToken ct)
    {
        switch (Partner.UpdatePower(companion))
        {
            case 1:
                ctx.Actions.Cancel(Partner.CollectAction);
                ctx.Actions.Cancel(Partner.DefendAction);
                ctx.Actions.Cancel(Partner.GoToAction);
                ctx.Log.Warn($"{Partner.Name} desligou (vida em 0): religa sozinho em ~3 min de jogo, ou na hora com um minério "
                             + "(agachado + clique com carvão, ferro...). Nenhum parceiro novo é chamado.");
                await PartnerTalk.SayAsync(ctx, companion.Id, "Desliguei! Me dá um minério (carvão, ferro...) que eu volto mais rápido.", ct);
                break;

            case -1:
                ctx.Log.Info($"{Partner.Name} religou: volta ao modo {Partner.Describe(Partner.ChosenMode)}.");
                break;
        }

        return Partner.PoweredOff;
    }

    // A antena na cabeça dele (protocolo 1.6): acesa com o motor de IA no ar, apagada sem ele. Só chama o jogo quando
    // muda (ou para um parceiro novo); jogo sem a ação "expression" (ModBridge antes do 0.3.6): desiste em silêncio.
    private static string? _antenna;
    private static string? _antennaFor;

    private static async Task KeepAntennaAsync(ScriptContext ctx, string id, CancellationToken ct)
    {
        var antenna = await ctx.Ai().IsAvailableAsync(ct) ? CompanionAntenna.On : CompanionAntenna.Off;
        if (antenna == _antenna && id == _antennaFor)
        {
            return;
        }

        _antenna = antenna;
        _antennaFor = id;
        try
        {
            await ctx.Session.Companions.ExpressAsync(id, antenna: antenna, ct: ct);
            ctx.Log.Debug($"antena {(antenna == CompanionAntenna.On ? "acesa (IA no ar)" : "apagada (sem IA)")}.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"o jogo não mudou a antena ({ex.Message}); precisa do ModBridge 0.3.6.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _antenna = null; // o jogo demorou: tenta de novo na próxima
        }
    }

    /// <summary>
    /// Dia do jogo, e quem chegou perto depois de um tempo longe: cumprimenta com o que lembra. No fim, o rótulo em cima
    /// dele pela quantidade de jogadores no mundo.
    /// </summary>
    private static async Task MeetAsync(ScriptContext ctx, EntityState companion, EntityState owner, CancellationToken ct)
    {
        if (ctx.Session.Capabilities.Has(CapabilityNames.WorldQuery))
        {
            Partner.GameDay = PartnerMemory.DayOf(await ctx.Session.World.GetAsync(ct: ct));
        }

        var players = await ctx.Session.Player.GetPlayersAsync(ct);
        Partner.PlayerCount = players.Count; // sozinho no mundo, todo chat do dono é com o parceiro (Cerebros/PartnerMind.cs)
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var player in players)
        {
            if (string.IsNullOrEmpty(player.Id))
            {
                continue;
            }

            var name = Partner.PlayerName(player);
            Partner.RememberName(player.Id, name);
            var isOwner = player.Id == owner.Id;
            if (!isOwner && player.DistanceTo(companion) > Partner.MeetRadius)
            {
                continue;
            }

            // Visto por perto há pouco (inclusive antes de um hot reload)? Então não é um reencontro.
            var key = "perto:" + player.Id;
            var last = ctx.State.Get(key, 0L);
            ctx.State.Set(key, now);
            if (last > 0 && now - last < (long)Partner.ReencounterAfter.TotalMilliseconds)
            {
                continue;
            }

            var away = last > 0 ? TimeSpan.FromMilliseconds(now - last) : (TimeSpan?)null;
            var line = PartnerMemory.Encounter(ctx, name, isOwner, away);
            ctx.Log.Info($"encontro com {name} (frase pronta: {line})");
            await PartnerTalk.AnimateAsync(ctx, companion.Id, "wave", TimeSpan.FromSeconds(2), ct);
            var companionId = companion.Id;
            ctx.Fire(() => PartnerVoice.GreetAsync(ctx, companionId, name, line, ct), "cumprimentar");
        }

        PartnerMemory.KeepDayWithOwner(ctx);
        await PartnerNames.KeepLabelAsync(ctx, companion.Id, players.Count, ct); // "Nova" sozinho; "Nova (Pedro)" com mais gente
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
            var reason = $"{name} a {threat.DistanceTo(owner):0.0} m do dono";
            return Partner.Armed
                ? new PartnerPlan(PartnerState.Defend, reason, threat.Id)
                : new PartnerPlan(PartnerState.Cover, $"{reason}, e estou sem arma", threat.Id); // sem arma não encara: fica perto
        }

        // c) O modo escolhido (clique, chat ou "Executar ação").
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

        if (plan.State is PartnerState.Defend or PartnerState.Retreat or PartnerState.Cover)
        {
            // A briga tem a vez: a mineração (um trabalho do host com o corpo dele) para — o que já juntou conta.
            ctx.Actions.Cancel(Partner.MineAction);
        }

        if (plan.State != PartnerState.Defend)
        {
            ctx.Actions.Cancel(Partner.DefendAction);
        }

        if (plan.State != PartnerState.GoTo)
        {
            ctx.Actions.Cancel(Partner.GoToAction);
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

            case PartnerState.Cover:
                Partner.TakeFollowRequest();
                if (ctx.Time.Every("avisoSemArma", Partner.UnarmedWarnEvery))
                {
                    var threat = plan.TargetId is { } targetId && ctx.Session.Capabilities.Has(CapabilityNames.NpcQuery)
                        ? await ctx.Session.Npcs.TryGetAsync(targetId, ct)
                        : null;
                    var threatName = threat is null ? "um monstro" : string.IsNullOrEmpty(threat.Name) ? threat.Type : threat.Name;
                    ctx.Log.Info($"o parceiro está sem arma e {threatName} está perto do dono: fica colado no dono.");
                    await PartnerTalk.SayAsync(ctx, id, PartnerTalk.UnarmedLine(threatName), ct);
                }

                await companions.FollowAsync(id, minDistance: 1, maxDistance: 3, speed: 1.3, ct: ct);
                break;

            case PartnerState.Idle:
                await companions.StopAsync(id, ct);
                if (Partner.OwnerId is { } ownerId)
                {
                    await companions.LookAtEntityAsync(id, ownerId, ct);
                }

                break;

            case PartnerState.GoTo:
                // A ação "ir-ate-lugar" faz a viagem (e volta a ela depois de uma briga, com o mesmo destino).
                if (Partner.Destination is { } place && !ctx.Actions.IsRunning(Partner.GoToAction))
                {
                    ctx.Actions.Run(Partner.GoToAction, ActionArgs.Of(("lugar", place)));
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
        var onErrand = Partner.Errands.Any(ctx.Actions.IsRunning); // minerando, pegando ou entregando
        switch (Partner.Current)
        {
            case PartnerState.Follow:
                if (!onErrand && Partner.TakeFollowRequest())
                {
                    await companions.FollowAsync(id, maxDistance: 64, ct: ct);
                }

                break;

            case PartnerState.Retreat or PartnerState.Cover:
                if (Partner.TakeFollowRequest())
                {
                    await companions.FollowAsync(id, minDistance: 1, maxDistance: 3, speed: 1.3, ct: ct);
                }

                break;

            case PartnerState.Collect:
                if (onErrand || ctx.Actions.IsRunning(Partner.CollectAction))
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
                if (!onErrand && ctx.Time.Every("ocioso", IdleEvery))
                {
                    await FidgetAsync(ctx, id, ct);
                }

                break;

            case PartnerState.GoTo:
                // Chegou e está esperando no lugar: de vez em quando um gesto, como no modo ocioso.
                if (!onErrand && !ctx.Actions.IsRunning(Partner.GoToAction) && ctx.Time.Every("ocioso", IdleEvery))
                {
                    await FidgetAsync(ctx, id, ct);
                }

                break;
        }
    }

    /// <summary>
    /// Um gesto ao acaso enquanto está ocioso: animação ou olhar para o dono. Sem falas: frase periódica só para mostrar
    /// que está ativo enche o chat (e o contexto da IA) — que ele está ativo, já dá para ver.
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
