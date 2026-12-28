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
//                  perception.vision) ou que já está ATRÁS DO DONO, mesmo longe da vista. Sem visão, defende pelo que está
//                  perto do dono. Sem arma (Partner.Armed, pelo inventário), encara no soco com 60 % de vida ou mais,
//                  menos creeper; ferido e sem arma, "ficar perto" (Cover) — avisa (no máximo 1×/min) e fica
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
//
// Protocolo 1.6 (o nativo "Parceiro com IA"):
// - DESLIGADO: com a vida em 0 ele desliga em vez de morrer. A cada pensamento, o estado do jogo (extra["powered"],
//   pose "shutdown") é conferido junto com os eventos (Compartilhado/PartnerPower.cs): desligado, o cérebro não manda
//   NADA e nunca chama outro parceiro; religou, volta ao modo escolhido;
// - REFLEXO: enquanto o reflexo de combate ("parceiro-combate", Reflexos/) está agindo (ctx.Reflexes.IsActive) e por
//   mais 3 s de calma (Partner.ReflexHolds), este cérebro não manda nada; depois entra de novo no modo (re-emite o
//   "seguir") e retoma a tarefa interrompida;
// - RETOMAR: uma tarefa longa interrompida por outra coisa que não o dono (reflexo, briga, desligamento) é retomada
//   quando ele volta a um modo normal (Partner.TakeResumable; no máximo duas vezes);
// - OPÇÕES: a distância de seguir ("distanciaSeguir") é relida a cada 5 s (Compartilhado/PartnerOptions.cs);
//
// Protocolo 1.8 (o mod do jogo é uma API fina; quem decide onde cavar e andar é o host — ModBridge.Voxels):
// - o "seguir" é o follow do JOGO (só a navegação comum: não cava nem constrói). Se ele TRAVA (8 s sem sair do lugar,
//   longe do dono), o cérebro roda "vir-ate-mim" (Acoes/Assincronas/ComeToOwner.cs):
//   o caminho do HOST, que cava e faz ponte (no máximo a cada 15 s);
// - um TRABALHO DO HOST em andamento (VoxelJobs: obter, minerar, túnel...) é parado quando o reflexo pega o corpo ou
//   quando ele precisa defender/recuar/ficar perto — como o jogo fazia com as tarefas dele (reason "interrupted"): a
//   tarefa fica "a retomar" e volta depois da calma;
// - ANTENA: a cada 10 s, acesa com o motor de IA no ar e apagada sem ele (Compartilhado/PartnerLook.cs); o cérebro de
//   IA a faz piscar enquanto pensa;
// - AUTONOMIA: sem ordens do dono há um tempo, acorda o cérebro de IA para escolher uma tarefa útil perto dele
//   (Compartilhado/PartnerChores.cs).

/// <summary>Decisão do cérebro: o estado, o motivo e, para "defender", o alvo.</summary>
public sealed record PartnerPlan(PartnerState State, string Reason, string? TargetId = null);

public sealed class PartnerBrain : ModScript
{
    private static readonly TimeSpan ThinkEvery = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan IdleEvery = TimeSpan.FromSeconds(9);
    private static readonly TimeSpan MeetEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GearEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AntennaEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ChoreCheckEvery = TimeSpan.FromSeconds(5);

    public override Task OnStart(ScriptContext ctx)
    {
        // MULTI-JOGO: o perfil do jogo da sessão (opção "jogo"; senão o jogo e as capacidades) escolhe as habilidades,
        // as receitas (Planos/<jogo>/), os comandos e as ferramentas (Compartilhado/PartnerGame.cs).
        var game = PartnerGame.Detect(ctx);
        ctx.Log.Info($"perfil do jogo: {PartnerGame.Title} ({PartnerGame.Why}).");
        PartnerAutonomy.Start(ctx);
        PartnerSkills.Register(ctx); // as habilidades e as condições dos PLANOS (ctx.Plans; receitas em Planos/<jogo>/)
        Partner.ChosenMode = ctx.State.Get("modo", PartnerState.Follow);
        Partner.Destination = ctx.State.Get<string?>("destino", null);
        Partner.FollowDistance = PartnerOptions.FollowDistance(ctx);
        ctx.Log.Info($"opções: {PartnerOptions.Describe(ctx, withAi: true)}.");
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

        if (game == PartnerGameKind.Minecraft && !caps.HasAll(CapabilityNames.CompanionDig, CapabilityNames.WorldBlocks))
        {
            ctx.Log.Info("sem companion.dig/world.blocks (protocolo 1.8): minerar, obter, procurar, cavar escada e \"vem aqui\" não "
                         + "funcionam (o host não lê o mundo nem quebra blocos). Atualize o ModBridge no jogo; num servidor, peça ao "
                         + "dono a permissão \"companion.dig\".");
        }

        if (game == PartnerGameKind.Minecraft && !caps.Has(CapabilityNames.CompanionCraft))
        {
            ctx.Log.Info("sem companion.craft (protocolo 1.6): fabricar e colocar não funcionam. Atualize o ModBridge no jogo.");
        }

        // A memória já está aberta (ela vive no host): o mesmo parceiro de ontem, neste mundo e em todos.
        var world = PartnerMemory.World(ctx);
        var allWorlds = PartnerMemory.Global(ctx);
        var owner = allWorlds.GetFact<string>(PartnerMemory.OwnerKey);
        var name = PartnerOptions.Name(ctx) ?? PartnerMemory.RememberedName(ctx);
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
        var ordered = Partner.TakeOrder(); // ordem do dono: agora, não na próxima rodada
        if (!ctx.Time.Every("pensar", ThinkEvery) && !ordered)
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

        // Desligado (protocolo 1.6): é o MESMO parceiro, sentado e apagado — nada de chamar outro nem de mandar ações.
        if (companion is not null && Partner.IsShutDown(companion))
        {
            await PartnerPower.ShutDownAsync(ctx, id, "vida em 0", ct); // o evento normalmente chega antes: aqui só confere
            return;
        }

        if (companion is not null && Partner.PoweredOff && PoweredOn(companion))
        {
            await PartnerPower.RebootedAsync(ctx, id, companion.Health, ct); // o "religou" se perdeu: o estado diz que voltou
        }

        if (Partner.PoweredOff)
        {
            return;
        }

        if (companion is null && Partner.CompanionId != id)
        {
            return; // trocou de corpo enquanto eu perguntava (Eventos/entity.removed): no próximo ciclo, com o ID novo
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

        // A regra de controle (protocolo 1.9, Compartilhado/PartnerControl.cs): o jogo está com o corpo (cena, diálogo,
        // queda)? Não manda NADA — toda ordem voltaria UNAVAILABLE. Quando ele soltar, entra de novo no modo e retoma.
        if (PartnerControl.Sync(ctx, companion))
        {
            if (await CyberpunkScenes.LeaveAsync(ctx, id, ct))
            {
                return;
            }

            ctx.Actions.Cancel(Partner.CollectAction);
            ctx.Actions.Cancel(Partner.DefendAction);
            ctx.Actions.Cancel(Partner.GoToAction);
            Partner.Current = null;
            return;
        }

        if (ctx.Time.Every("encontros", MeetEvery))
        {
            await MeetAsync(ctx, companion, owner, ct);
        }

        if (ctx.Time.Every("equipamento", GearEvery))
        {
            await PartnerGear.RefreshAsync(ctx, id, ct); // Partner.Armed e o fato "equipamento" da memória
            KeepOptions(ctx);
            await PartnerObjects.LookAroundAsync(ctx, ct); // o que há por perto, para a IA responder sem inventar
        }

        if (PartnerGame.IsMinecraft && ctx.Time.Every("antena", AntennaEvery))
        {
            await PartnerLook.KeepAntennaAsync(ctx, id, ct); // acesa com o motor de IA no ar, apagada sem ele
        }

        // O reflexo de combate está com o corpo (ou acabou de soltar): espera. Depois, entra de novo no modo e retoma.
        if (Partner.ReflexHolds(ctx))
        {
            StopHostWork(ctx, id, "o reflexo pegou o corpo");
            return;
        }

        var plan = await DecideAsync(ctx, companion, owner, ct);
        var emergency = plan.State is PartnerState.Defend or PartnerState.Retreat or PartnerState.Cover;
        if (emergency)
        {
            StopHostWork(ctx, id, Partner.Describe(plan.State)); // a briga tem a vez: a tarefa fica "a retomar"
        }

        using (await Partner.TakeBodyAsync(ct)) // conferir e mandar numa vez só: nada entra no meio
        {
            // Abrindo um baú, curando...: trocar de modo agora cancelaria o pedido; entra nele quando terminar. E se o dono
            // escolheu outro modo enquanto eu decidia, este plano ficou velho: no próximo pensamento, com o modo novo.
            if (!emergency && (Partner.UsingBody(id) || plan.State != Partner.ChosenMode))
            {
                return;
            }

            if (plan.State != Partner.Current)
            {
                await EnterAsync(ctx, id, plan, ct);
            }

            await KeepAsync(ctx, id, plan, ct);
        }

        CheckFollowStuck(ctx, companion, owner);
        if (PartnerControl.TakeComment(ctx) is { } comment)
        {
            ctx.Fire(() => PartnerTalk.SayAsync(ctx, id, comment, ct), "comentário guardado"); // combate antes de comentário
        }

        ResumeInterrupted(ctx, plan);
        if (PartnerAutonomy.On(ctx))
        {
            if (ctx.Time.Every("autonomo", PartnerAutonomy.DecideEvery))
            {
                await PartnerAutonomy.CycleAsync(ctx, companion, owner, ct); // sempre com um objetivo em andamento
            }
        }
        else if (ctx.Time.Every("autonomia", ChoreCheckEvery))
        {
            PartnerChores.MaybeWake(ctx, companion, owner); // sem ordens há um tempo? a IA escolhe uma tarefa útil
        }
    }

    // O trabalho do host (VoxelJobs) com o corpo dele para: o reflexo ou a briga mandam no corpo agora. A tarefa que
    // esperava por ele termina com "interrupted" (e fica "a retomar").
    private static void StopHostWork(ScriptContext ctx, string id, string why)
    {
        if (VoxelJobs.Current(ctx.Session, id) is { } work && VoxelJobs.Stop(ctx.Session, id))
        {
            ctx.Log.Info($"parei o trabalho do host \"{work}\" ({why}).");
        }
    }

    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(8);
    private static Vec3? _lastSpot; // onde ele "ancorou": andar de um lado para o outro num buraco não é sair do lugar
    private static DateTimeOffset? _stuckSince;

    // "Seguir" travado (8 s sem sair de perto do mesmo ponto, longe do dono ou com ele 3+ blocos acima ou abaixo): o follow do jogo
    // corre e, a mais de 64 blocos, teleporta, mas não cava nem faz ponte; travado, ele vem pelo caminho do HOST (ação "vir-ate-mim"), no máximo a cada 15 s.
    private static void CheckFollowStuck(ScriptContext ctx, EntityState companion, EntityState owner)
    {
        // Longe demais até para vir andando: larga o "vir" do host e volta ao follow do jogo, que teleporta. Uma tarefa que o
        // dono pediu segue (ele pode ter mandado buscar algo longe).
        if (PartnerGame.IsMinecraft
            && Partner.ChosenMode == PartnerState.Follow
            && companion.DistanceTo(owner) > Partner.TeleportDistance
            && (!Partner.OnErrand(ctx) || ctx.Actions.IsRunning(Partner.ComeAction)))
        {
            if (ctx.Time.Every("alcancar", TimeSpan.FromSeconds(3)))
            {
                ctx.Log.Info($"fiquei a {companion.DistanceTo(owner):0} m do dono: volto para perto de uma vez.");
                ctx.Actions.Cancel(Partner.ComeAction);
                Partner.ComeFailedAt = null;
                Partner.RequestFollow(); // o próximo pensamento manda o "seguir"
            }

            return;
        }

        if (Partner.Current != PartnerState.Follow
            || Partner.OnErrand(ctx)
            || companion.Position is not { } here
            || owner.Position is not { } there
            || !PartnerGame.IsMinecraft // o "vir" do host cava e faz ponte: é do Minecraft (no Skyrim, o follow do jogo basta)
            || !ctx.Session.Capabilities.HasAll(CapabilityNames.WorldBlocks, CapabilityNames.CompanionDig))
        {
            _stuckSince = null;
            _lastSpot = null;
            return;
        }

        var distance = here.DistanceTo(there);
        var moved = _lastSpot is null || here.DistanceTo(_lastSpot) > 2.5;
        if (moved)
        {
            _lastSpot = here;
        }

        if (!double.IsFinite(distance) || (distance <= Partner.FollowDistance + 2 && Math.Abs(here.Y - there.Y) < 3))
        {
            _stuckSince = null;
            _lastSpot = null;
            return;
        }

        var now = DateTimeOffset.UtcNow;
        _stuckSince = moved ? null : _stuckSince ?? now;
        var stuck = _stuckSince is { } since && now - since >= StuckAfter;
        if (Partner.ComeFailedAt is { } failed && now - failed < TimeSpan.FromSeconds(40))
        {
            return; // acabou de tentar e não deu: dá um tempo antes de cavar de novo
        }

        if (stuck && ctx.Time.Every("vemSozinho", TimeSpan.FromSeconds(15)))
        {
            ctx.Log.Info($"o seguir travou ({distance:0} m do dono): vou pelo caminho do host.");
            _stuckSince = null;
            ctx.Actions.Run(Partner.ComeAction, ActionArgs.Of(("avisar", false)));
        }
    }


    // O estado do jogo diz que ele está LIGADO (extra["powered"] verdadeiro)? Jogo que não manda: só o evento religa.
    private static bool PoweredOn(EntityState companion) =>
        companion.Extra.TryGetValue("powered", out var powered) && powered.AsBool() == true;

    // As opções que valem sem recarga: a distância de seguir (mudou → segue de novo com a nova).
    private static void KeepOptions(ScriptContext ctx)
    {
        var distance = PartnerOptions.FollowDistance(ctx);
        if (Math.Abs(distance - Partner.FollowDistance) > 0.01)
        {
            Partner.FollowDistance = distance;
            Partner.RequestFollow();
            ctx.Log.Info($"distância de seguir: {distance:0.#} m (opção \"{PartnerOptions.FollowDistanceKey}\").");
        }
    }

    // Uma tarefa interrompida por outra coisa que não o dono (reflexo, briga, desligamento): de volta a um modo normal e
    // sem outra tarefa rodando, retoma (a ação diz "Voltando ao que eu fazia: ...").
    private static void ResumeInterrupted(ScriptContext ctx, PartnerPlan plan)
    {
        if (plan.State is PartnerState.Defend or PartnerState.Retreat or PartnerState.Cover || Partner.OnErrand(ctx))
        {
            return;
        }

        if (Partner.TakeResumable() is { } task)
        {
            ctx.Log.Info($"retomando a tarefa interrompida: {task.Spoken} ({task.Args.Get("retomadas", 1)}ª retomada).");
            ctx.Actions.Run(task.Action, task.Args);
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
            var world = await ctx.Session.World.GetAsync(ct: ct);
            Partner.GameDay = PartnerMemory.DayOf(world);
            Partner.IsNight = IsNight(world); // a tarefa útil "vigiar" e o reflexo usam
        }

        var players = await ctx.Session.Player.GetPlayersAsync(ct);
        Partner.PlayerCount = players.Count; // sozinho no mundo, todo chat do dono é com o parceiro (Cerebros/PartnerMind.cs)
        await PartnerCall.RefreshAsync(ctx, companion.Id, owner.Id, players.Count, ct); // "Kael, vem cá" é com o Kael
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
        if (players.Count > 1)
        {
            await PartnerNames.KeepUniqueAsync(ctx, companion.Id, owner.Id, ct); // dois "Nova" no mundo: um dos dois troca
        }

        await PartnerNames.KeepLabelAsync(ctx, companion.Id, players.Count, ct); // "Nova" sozinho; "Nova (Pedro)" com mais gente
    }

    // Noite: no Minecraft, das 13000 às 23000 do dia de 24000 ticks (o tick 0 é o amanhecer, 6h); nos outros jogos, das
    // 20h às 6h, contando o dia a partir da meia-noite.
    // TODO(fase-8, comum): o contrato não diz onde o time_of_day_ms começa (amanhecer no Minecraft, meia-noite no
    // Skyrim?); um campo "is_night" (ou a hora do amanhecer) no WorldState tiraria este palpite do host.
    private static bool IsNight(WorldState world)
    {
        var length = world.DayLengthMs > 0 ? world.DayLengthMs : 1_200_000;
        var fraction = (double)(world.TimeOfDayMs % length) / length;
        return PartnerGame.IsMinecraft
            ? fraction is >= 13000.0 / 24000 and < 23000.0 / 24000
            : fraction is >= 20.0 / 24 or < 6.0 / 24;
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
            return Partner.Armed || CanBrawl(companion, threat)
                ? new PartnerPlan(PartnerState.Defend, reason, threat.Id)
                : new PartnerPlan(PartnerState.Cover, $"{reason}, e estou sem arma", threat.Id); // sem arma não encara: fica perto
        }

        // c) O modo escolhido (clique, chat ou "Executar ação").
        return new(Partner.ChosenMode, "modo escolhido pelo dono");
    }

    // Sem arma, mas inteiro: encara no soco (bate 4, como uma espada de madeira) para o dono não apanhar sozinho. Creeper não:
    // de mãos vazias, ele explode antes de cair.
    private static bool CanBrawl(EntityState companion, EntityState threat) =>
        PartnerGame.IsMinecraft
        && (companion.MaxHealth <= 0 || companion.HealthFraction >= Partner.BrawlHealth)
        && !threat.Type.EndsWith("creeper", StringComparison.Ordinal);

    private static async Task<EntityState?> FindThreatAsync(ScriptContext ctx, EntityState companion, EntityState owner, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.NpcQuery) || owner.Position is null || !CyberpunkScenes.Fights(ctx))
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
               ?? hostiles.FirstOrDefault(h => perceived.Contains(h.Id))
               // Longe ou atrás de uma parede ele não vê, mas quem já está atrás do DONO é briga dele: vem ajudar.
               ?? hostiles.FirstOrDefault(h => h.Target is { } target && target.Id == owner.Id);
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

        if (plan.State != PartnerState.GoTo)
        {
            ctx.Actions.Cancel(Partner.GoToAction);
        }

        var companions = ctx.Session.Companions;
        switch (plan.State)
        {
            case PartnerState.Follow:
                if (Partner.OnErrand(ctx))
                {
                    Partner.RequestFollow(); // "vem aqui" (ou outra tarefa) com o corpo: segue quando ela terminar
                    break;
                }

                Partner.TakeFollowRequest();
                await companions.FollowAsync(id, minDistance: Partner.FollowDistance, maxDistance: 64, ct: ct);
                break;

            case PartnerState.Collect:
                Partner.RequestFollow(); // entre uma coleta e outra, acompanha o dono
                break;

            case PartnerState.Retreat:
                Partner.TakeFollowRequest();
                await PartnerTalk.SayAsync(ctx, id, "Tô ferido, vou ficar atrás de você.", ct, PartnerMood.Danger);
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
                    await PartnerTalk.SayAsync(ctx, id, PartnerTalk.UnarmedLine(threatName), ct, PartnerMood.Danger);
                }

                await companions.FollowAsync(id, minDistance: 1, maxDistance: 3, speed: 1.3, ct: ct);
                break;

            case PartnerState.Idle:
                if (!PartnerGame.IsMinecraft)
                {
                    // Skyrim: "ficar" é o wait do jogo (parada ou passeando, como o dono pediu no !esperar/!vaguear).
                    var (sandbox, radius) = SkyrimActs.WaitStyle;
                    await SkyrimActs.WaitAsync(ctx, id, sandbox, radius, null, ct);
                    break;
                }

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
        var onErrand = Partner.OnErrand(ctx); // minerando, pegando, entregando — ou um trabalho do host com o corpo
        switch (Partner.Current)
        {
            case PartnerState.Follow:
                if (!onErrand && Partner.TakeFollowRequest())
                {
                    await companions.FollowAsync(id, minDistance: Partner.FollowDistance, maxDistance: 64, ct: ct);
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
                    await companions.FollowAsync(id, minDistance: Partner.FollowDistance, maxDistance: 64, ct: ct);
                }

                break;

            case PartnerState.Defend:
                if (plan.TargetId is not null && !ctx.Actions.IsRunning(Partner.DefendAction))
                {
                    ctx.Actions.Run(Partner.DefendAction, ActionArgs.Of(("alvo", plan.TargetId)));
                }

                break;

            case PartnerState.Idle:
                if (!onErrand && PartnerGame.IsMinecraft && ctx.Time.Every("ocioso", IdleEvery)) // no Skyrim, o wait do jogo já anima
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
