// OnChatCommand — ação de evento "player.chat": os comandos do parceiro pelo chat.
//
// e.SourceId = quem escreveu, data "message". Contam as mensagens que começam com "!" e, do DONO, as ordens que se entendem
// sem IA ("vem comigo", "abre o baú", "procura ferro": PartnerHearing.FastOrder — o mesmo reconhecedor da voz), que saem na
// hora. O resto é conversa, e quem responde é o cérebro de IA (Cerebros/PartnerMind.cs, que ignora as duas):
//   !marcar <lugar>   → guarda a sua posição como um lugar DESTE mundo (ação síncrona "marcar-lugar");
//   !lugares          → lista os lugares marcados neste mundo;
//   !ir <lugar>       → o parceiro vai até lá e espera (ação assíncrona "ir-ate-lugar");
//   !esquecer <lugar> → apaga o lugar da memória (RemoveFact);
//   !lembra [palavra] → o que ele lembra: contado pela IA, ou as lembranças com a palavra (ação síncrona "lembrar");
//   !seguir, !coletar, !ficar → troca o modo (ação síncrona "trocar-modo");
//   !vem, !aqui       → vem até você pelo caminho do HOST (cava e faz ponte se precisar) e depois segue você (ação
//                       "vir-ate-mim"; o "seguir" é o follow do jogo, que não cava);
//   !nome [novo]      → sem nome: ele diz como se chama; com nome: o DONO troca o nome dele (de 1 a 20 letras, sem
//                       parênteses — Compartilhado/PartnerNames.cs): vira lembrança e ele fala o nome novo;
//   !cor [cor]        → sem cor: ele diz a cor dele (e de onde ela vem); com cor: o DONO troca a cor do corpo — azul,
//                       vermelho, verde, amarelo, roxo, laranja, rosa, grafite (apelidos valem: "preto" = grafite),
//                       "padrão" (a original) ou "auto" (esquece a pedida: ele volta a escolher) — e ela fica lembrada
//                       em todos os mundos, como o nome (Compartilhado/PartnerColors.cs). Com a opção "cor" escolhida
//                       no Studio, ele responde que a cor se troca lá. Pela conversa, "muda tua cor pra vermelho" e
//                       "fica verde" passam pela mesma rotina;
//   Equipamento e mineração (protocolo 1.4):
//   !minerar <alvo> [quantidade] → junta blocos: os à vista primeiro, senão cava procurando (túnel 3x3 ou escada;
//                       decidido pelo host — ação assíncrona "minerar"): ferro, carvão, cobre, ouro,
//                       diamante, redstone, lápis, esmeralda, pedra, madeira, terra, areia, cascalho, minério,
//                       qualquer — ou um ID ("minecraft:iron_ore"). "!minerar 5 ferro" e "!minerar ferro 5" valem;
//   !pegar [item]     → pega um item do chão e fica com ele (ação assíncrona "pegar-item"; vazio = o mais próximo);
//   !me-da [item] [quantidade] → entrega a VOCÊ um item que ele carrega (ação assíncrona "entregar-item"): "pão",
//                       "ferro", "espada" ou um ID; sem item = a mochila toda;
//   !entregar <jogador> [item] [quantidade] → o mesmo, para outro jogador ("!entregar Ana pão 2");
//   !inventario       → o que ele carrega (mãos, armadura, mochila);
//   !equipar [item]   → põe um item que ele carrega na mão ou no corpo ("!equipar picareta"; vazio = o melhor);
//   Tarefas do protocolo 1.6 (Compartilhado/PartnerTasks.cs):
//   !obter <alvo> [n] → a tarefa completa: faz a ferramenta, procura, minera e volta ("!obter ferro 3"). Ferro, madeira,
//                       pedra e carvão têm RECEITA (Planos/obter_*.json): viram um PLANO passo a passo (ação "plano",
//                       com o "obter" do mod de reserva); os outros, a ação "obter";
//   !plano <receita> [n] → segue uma receita de Planos/ ("!plano obter_ferro 3", "!plano tochas 16", "!plano abrigo");
//                       "!plano" sozinho lista as receitas (Compartilhado/PartnerPlans.cs);
//   !procurar <alvo>  → acha o melhor lugar e vai até lá: caverna, ravina, montanha ou um material (ação "procurar");
//   !fabricar <item> [n] → fabrica com o que carrega: tocha, mesa, picareta de pedra... (ação "fabricar");
//   !colocar <bloco>  → coloca à frente dele: tocha, mesa, fornalha, baú, pedra... (ação "colocar");
//   !escada [profundidade] → cava uma escada para baixo, em degraus (padrão 16, até 48; ação "cavar-escada");
//   !abrir/!fechar <objeto> → porta, baú, barril, alavanca: o host acha o mais perto (Compartilhado/PartnerObjects.cs);
//   !comigo / !livre  → segura e devolve o modo autônomo ("fica comigo", "pode ir" — Compartilhado/PartnerAutonomy.cs);
//   !proteger [raio] / !desproteger → ele não quebra nada em volta daqui ("não mexe aqui" — Compartilhado/PartnerGuard.cs);
//   !parar            → larga a tarefa em andamento (e o jogo para também);
//   !ajuda            → a lista.
// Uma tarefa de cada vez: pedir outra no meio responde "Estou ocupado: ... Diga !parar". Todo comando do dono é uma
// ORDEM (Partner.OwnerOrdered): a tarefa útil escolhida sozinho cede a vez na hora. Desligado, ele não atende (só o log).
// Quem manda é o dono: os outros jogadores (num servidor) só podem usar !lembra (ele conta o que sente por ELES),
// !lugares, !inventario, !nome (sem nome novo) e !cor (sem cor) — e, com mais gente no mundo, só com o NOME dele na
// frente ("Nova, !lugares"): sem o nome, quem responde é o parceiro de quem digitou, não todos os parceiros do mundo
// (Compartilhado/PartnerHearing.cs). Ele atende pelo nome: "Nova, !seguir" vale como "!seguir" (o nome na frente é
// tirado); "parceiro, !seguir" só do dono. A conversa que chama "Nova" é do cérebro. As respostas saem como falas do parceiro ("<Nova> ..."),
// nunca como chat do jogador — assim nunca viram comando de novo.
// MULTI-JOGO: no Skyrim (Compartilhado/PartnerGame.cs) os comandos da companheira — !esperar, !vaguear, !abrir, !saquear,
// !curar, !habilidade, !aparencia, !missoes, !locais, !falas — vêm antes (Compartilhado/Jogos/Skyrim/SkyrimCommands.cs);
// e, com o jogo segurando o corpo (cena, diálogo, queda — Compartilhado/PartnerControl.cs), nenhuma ordem sai.
// No Minecraft, o chat chega pelo lado servidor (events.entity) — em singleplayer ou pelo relé.

[OnEvent("player.chat")]
public sealed class OnChatCommand : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var id = Partner.CompanionId;
        if (id is null)
        {
            return; // sem parceiro, ninguém para responder
        }

        if (e.SourceId == Partner.OwnerId && PartnerCall.IsForAnother(e))
        {
            return; // "Kael, vem cá": é com o parceiro de outro jogador
        }

        // "Nova, !seguir" vale como "!seguir": ele atende pelo nome (e, o dono, também por "parceiro").
        var isOwner = e.SourceId == Partner.OwnerId;
        var (text, named) = PartnerNames.Address((e.GetString("message") ?? string.Empty).Trim(), Partner.Name, isOwner);
        if (!text.StartsWith('!'))
        {
            if (!isOwner || PartnerHearing.FastOrder(ctx, e) is not { } order)
            {
                return; // conversa normal: é do cérebro de IA
            }

            ctx.Log.Info($"\"{text}\" → {order}");
            text = order;
        }

        if (!PartnerHearing.CommandForMe(isOwner, named, Partner.PlayerCount))
        {
            ctx.Log.Debug($"\"{text}\" sem o meu nome, de outro jogador: é com o parceiro dele.");
            return;
        }

        if (Partner.PoweredOff)
        {
            ctx.Log.Info($"{Partner.Name} está desligado e não atende \"{text}\": {PartnerPower.WakeHint}.");
            return;
        }

        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var command = PartnerGear.Plain(parts[0]); // "!Inventário" → "!inventario", "!me-dá" → "!me-da"
        var rest = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        var who = await SpeakerNameAsync(ctx, e.SourceId);
        if (isOwner)
        {
            PartnerHearing.MarkConversation(); // o dono está falando com ele: o próximo chat (sem o nome) ainda é com ele
        }

        var ct = ctx.CancellationToken;

        // A regra de controle (Compartilhado/PartnerControl.cs): com o jogo segurando o corpo (cena, diálogo, queda),
        // nenhuma ordem vai para o jogo — ele responderia UNAVAILABLE. Só o log.
        if (PartnerControl.GameHolds)
        {
            ctx.Log.Info($"o jogo está com {Partner.Name} ({PartnerControl.Describe(PartnerControl.Cause)}): \"{text}\" fica sem resposta.");
            return;
        }

        // No Skyrim, os comandos da companheira vêm antes (Compartilhado/Jogos/Skyrim/SkyrimCommands.cs); o resto é comum.
        if (PartnerGame.IsSkyrim && await SkyrimCommands.HandleAsync(ctx, id, command, rest, isOwner, who, e.SourceId, ct))
        {
            return;
        }

        switch (command)
        {
            case "!lembra" or "!lembrar":
                ctx.Actions.Run(Partner.RecallAction, ActionArgs.Of(("sobre", rest), ("quem", who)));
                return;

            case "!lugares":
                var places = PartnerMemory.PlaceNames(ctx);
                await PartnerTalk.SayAsync(
                    ctx,
                    id,
                    places.Count == 0 ? "Nenhum lugar marcado neste mundo ainda." : $"Lugares deste mundo: {string.Join(", ", places)}.",
                    ct);
                return;

            case "!inventario" or "!inv":
                var gear = await PartnerGear.RefreshAsync(ctx, id, ct);
                await PartnerTalk.SayAsync(
                    ctx,
                    id,
                    gear is null ? "Aqui eu não consigo ver o que carrego (falta companion.inventory)." : $"Tô com: {PartnerGear.Describe(gear)}.",
                    ct);
                return;

            case "!ajuda":
                await PartnerTalk.SayLinesAsync(ctx, id, PartnerTalk.HelpLines, ct, aloud: false);
                return;

            case "!nome" when rest.Length == 0:
                var owner = Partner.OwnerName;
                await PartnerTalk.SayAsync(
                    ctx,
                    id,
                    isOwner || owner is null ? $"Eu sou {Partner.Name}. Pra trocar o meu nome: !nome <novo>." : $"Eu sou {Partner.Name} e ando com {owner}.",
                    ct);
                return;

            case "!cor" when rest.Length == 0:
                await PartnerTalk.SayAsync(ctx, id, await PartnerColors.DescribeAsync(ctx, id, isOwner, ct), ct);
                return;
        }

        if (!isOwner)
        {
            ctx.Log.Info($"{who} tentou \"{command}\"; só o dono manda no parceiro.");
            return;
        }

        if (await PartnerAutonomy.CommandAsync(ctx, id, command, rest, ct))
        {
            return; // fica comigo, pode ir, proteger: não são tarefas
        }

        Partner.OwnerOrdered(ctx); // uma ordem: a tarefa útil escolhida sozinho cede a vez (a troca de modo cancela também as pedidas)
        switch (command)
        {
            case "!marcar":
                ctx.Actions.Run(Partner.MarkAction, ActionArgs.Of(("nome", rest.Length == 0 ? "casa" : rest)));
                break;

            case "!ir":
                Partner.CancelTasks(ctx); // ir até um lugar é trocar de modo: larga a tarefa em andamento
                ctx.Actions.Run(Partner.GoToAction, ActionArgs.Of(("lugar", rest.Length == 0 ? "casa" : rest)));
                break;

            case "!esquecer":
                var name = PartnerMemory.CleanPlaceName(rest);
                var forgot = name.Length > 0 && PartnerMemory.ForgetPlace(ctx, name);
                ctx.Log.Info(forgot ? $"lugar \"{name}\" esquecido." : $"\"{name}\" não estava marcado.");
                await PartnerTalk.SayAsync(ctx, id, forgot ? $"Pronto, esqueci \"{name}\"." : $"Eu não conhecia \"{name}\".", ct);
                break;

            case "!seguir" or "!coletar" or "!ficar":
                ctx.Actions.Run(Partner.CycleAction, ActionArgs.Of(("modo", command[1..])));
                break;

            case "!vem" or "!aqui" or "!vir":
                Partner.ChosenMode = PartnerState.Follow;
                Partner.CancelTasks(ctx); // vir até o dono larga a tarefa em andamento (como trocar de modo)
                ctx.Actions.Run(Partner.ComeAction, ActionArgs.Of(("alvo", e.SourceId)));
                break;

            case "!minerar":
                var (target, blocks) = PartnerGear.SplitCount(rest);
                if (target.Length == 0)
                {
                    await PartnerTalk.SayAsync(ctx, id, $"Minerar o quê? Ex.: !minerar ferro 3 ({PartnerGear.MineAliases}).", ct);
                    break;
                }

                await StartErrandAsync(ctx, id, Partner.MineAction, ActionArgs.Of(("alvo", target), ("quantidade", blocks ?? 1)), ct);
                break;

            case "!obter" or "!buscar":
                var (wanted, howMuch) = PartnerGear.SplitCount(rest);
                if (wanted.Length == 0)
                {
                    await PartnerTalk.SayAsync(ctx, id, $"Obter o quê? Ex.: !obter ferro 3 ({PartnerTasks.ObtainAliases}).", ct);
                    break;
                }

                // Falta ferramenta ou material no caminho? Vira PLANO (PartnerPlans.ForObtain); senão, a tarefa "obter".
                await PartnerGear.RefreshAsync(ctx, id, ct);
                var (obtainAction, obtainArgs) = PartnerPlans.ForObtain(ctx, wanted, howMuch ?? 1, new PlanOrder(text, who));
                await StartErrandAsync(ctx, id, obtainAction, obtainArgs, ct);
                break;

            case "!plano" or "!receita" or "!receitas":
                if (PartnerPlans.FromCommand(ctx, rest, new PlanOrder(text, who)) is { } planArgs)
                {
                    await StartErrandAsync(ctx, id, PartnerPlans.PlanAction, planArgs, ct);
                }
                else if (PartnerGame.IsMinecraft && PartnerPlans.ForGoal(ctx, rest, null, new PlanOrder(text, who)) is { } thought)
                {
                    await StartErrandAsync(ctx, id, thought.Action, thought.Args, ct); // "!plano picareta de ferro"
                }
                else
                {
                    await PartnerTalk.SayAsync(ctx, id, PartnerPlans.RecipesLine(ctx, rest), ct);
                }

                break;

            case "!procurar" or "!explorar":
                await StartErrandAsync(ctx, id, Partner.ExploreAction, ActionArgs.Of(("alvo", rest.Length == 0 ? "caverna" : rest)), ct);
                break;

            case "!fabricar" or "!fazer" or "!craftar":
                var (craft, many) = PartnerGear.SplitCount(rest);
                if (craft.Length == 0)
                {
                    await PartnerTalk.SayAsync(ctx, id, "Fabricar o quê? Ex.: !fabricar tocha 8, !fabricar picareta de pedra, !fabricar mesa.", ct);
                    break;
                }

                // Falta material que ele tem de buscar? Vira um PLANO, de trás para frente (PartnerPlans.Think).
                await PartnerGear.RefreshAsync(ctx, id, ct);
                var (craftAction, craftArgs) = PartnerPlans.ForCraft(ctx, craft, Math.Clamp(many ?? 1, 1, 64), new PlanOrder(text, who));
                await StartErrandAsync(ctx, id, craftAction, craftArgs, ct);
                break;

            case "!colocar" or "!por":
                await StartErrandAsync(ctx, id, Partner.PlaceAction, ActionArgs.Of(("bloco", rest.Length == 0 ? "tocha" : rest)), ct);
                break;

            case "!abrir" or "!fechar" or "!usar-objeto" or "!puxar": // (no Skyrim, SkyrimCommands já tratou)
                var verb = command == "!fechar" ? "fechar" : command == "!abrir" ? "abrir" : "usar";
                await SkyrimCommands.RunAsync(ctx, id, rest.Length == 0 ? "usar o objeto" : $"{verb} {PartnerObjects.LabelFor(rest)}", () => PartnerObjects.UseAsync(ctx, id, rest, verb, ct), ct);
                break;

            case "!escada" or "!cavar":
                var depth = int.TryParse(rest.Split(' ', 2)[0], out var d) ? d : 16;
                await StartErrandAsync(ctx, id, Partner.StairsAction, ActionArgs.Of(("profundidade", depth)), ct);
                break;

            case "!parar" or "!cancelar":
                var busy = Partner.OnErrand(ctx);
                var alone = PartnerAutonomy.On(ctx);
                if (alone)
                {
                    PartnerAutonomy.Hold(ctx, true); // "para" vale até o "pode ir"
                }

                Partner.CancelTasks(ctx);
                Partner.RequestFollow();
                ctx.Log.Info(busy ? "o dono mandou parar: tarefa cancelada." : "o dono mandou parar (não havia tarefa).");
                await PartnerTalk.SayAsync(ctx, id, alone ? "Parei. Quando quiser que eu volte, diz \"pode ir\"." : busy ? "Parei." : "Não tô fazendo nada agora.", ct);
                break;

            case "!pegar":
                await StartErrandAsync(ctx, id, Partner.PickUpAction, ActionArgs.Of(("item", rest)), ct);
                break;

            case "!me-da" or "!meda" or "!me-de" or "!da":
                var (item, amount) = PartnerGear.SplitCount(rest);
                await StartErrandAsync(ctx, id, Partner.HandOverAction, ActionArgs.Of(("para", e.SourceId), ("item", item), ("quantidade", amount ?? 0)), ct);
                break;

            case "!entregar":
                var words = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0)
                {
                    await PartnerTalk.SayAsync(ctx, id, "Entregar para quem? Ex.: !entregar Ana pão 2", ct);
                    break;
                }

                var (what, howMany) = PartnerGear.SplitCount(words.Length > 1 ? words[1] : string.Empty);
                await StartErrandAsync(ctx, id, Partner.HandOverAction, ActionArgs.Of(("para", words[0]), ("item", what), ("quantidade", howMany ?? 0)), ct);
                break;

            case "!nome":
                var (renamed, said) = await PartnerNames.RenameAsync(ctx, id, rest, who, ct);
                ctx.Log.Info($"!nome {rest}: {(renamed ? "ok" : "não deu")} — {said}");
                await PartnerTalk.SayAsync(ctx, id, said, ct);
                break;

            case "!cor":
                var (painted, _, colorLine) = await PartnerColors.RequestAsync(ctx, id, rest, who, ct);
                ctx.Log.Info($"!cor {rest}: {(painted ? "ok" : "não deu")} — {colorLine}");
                await PartnerTalk.SayAsync(ctx, id, colorLine, ct);
                break;

            case "!equipar" or "!usar":
                var (ok, line) = await PartnerGear.EquipAsync(ctx, id, rest, null, ct);
                ctx.Log.Info($"!equipar {rest}: {(ok ? "ok" : "não deu")} — {line}");
                await PartnerTalk.SayAsync(ctx, id, line, ct);
                break;

            default:
                ctx.Log.Debug($"comando desconhecido no chat: {command}");
                break;
        }
    }

    /// <summary>
    /// Roda uma tarefa (minerar, obter, fabricar, entregar...). Uma de cada vez: com outra rodando, avisa em vez de
    /// sumir — a não ser a tarefa útil escolhida sozinho, que a ordem acabou de cancelar (espera ela soltar o corpo).
    /// </summary>
    private static async Task StartErrandAsync(ScriptContext ctx, string id, string action, ActionArgs args, CancellationToken ct)
    {
        for (var i = 0; i < 15 && ctx.Actions.IsRunning(Partner.ChoreAction); i++)
        {
            await Task.Delay(200, ct);
        }

        for (var i = 0; PartnerPlans.DropQuestion() || (i > 0 && i < 10 && Partner.OnErrand(ctx)); i++)
        {
            await Task.Delay(200, ct); // só esperava um "sim": a ordem nova vale
        }

        if (Partner.OnErrand(ctx))
        {
            var busy = Partner.CurrentTask.Task;
            await PartnerTalk.SayAsync(ctx, id, busy is null ? "Peraí, já tô fazendo uma coisa. Diz !parar se quiser outra." : $"Tô ocupado: {busy}. Diz !parar e pede de novo.", ct);
            return;
        }

        ctx.Actions.Run(action, args);
    }

    /// <summary>Nome de quem escreveu: do cache do cérebro, ou perguntando ao jogo (o ID, se não der).</summary>
    private static async Task<string> SpeakerNameAsync(ScriptContext ctx, string playerId)
    {
        if (Partner.NameOf(playerId) is { } known)
        {
            return known;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery) || string.IsNullOrEmpty(playerId))
        {
            return string.IsNullOrEmpty(playerId) ? "alguém" : playerId;
        }

        try
        {
            var player = await ctx.Session.Player.GetAsync(playerId, ctx.CancellationToken);
            var name = Partner.PlayerName(player);
            Partner.RememberName(playerId, name);
            return name;
        }
        catch (Exception ex) when (ex is ModBridgeException || (ex is OperationCanceledException && !ctx.CancellationToken.IsCancellationRequested))
        {
            return playerId;
        }
    }
}
