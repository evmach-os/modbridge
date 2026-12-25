// OnChatCommand — ação de evento "player.chat": os comandos do parceiro pelo chat.
//
// e.SourceId = quem escreveu, data "message". Só mensagens que começam com "!" contam (o resto é conversa normal):
//   !marcar <lugar>   → guarda a sua posição como um lugar DESTE mundo (ação síncrona "marcar-lugar");
//   !lugares          → lista os lugares marcados neste mundo;
//   !ir <lugar>       → o parceiro vai até lá e espera (ação assíncrona "ir-ate-lugar");
//   !esquecer <lugar> → apaga o lugar da memória (RemoveFact);
//   !lembra [palavra] → o que ele lembra: o resumo, ou as lembranças com a palavra (ação síncrona "lembrar");
//   !seguir, !coletar, !ficar → troca o modo (ação síncrona "trocar-modo");
//   !nome [novo]      → sem nome: ele diz como se chama; com nome: o DONO troca o nome dele (de 1 a 20 letras, sem
//                       parênteses — Compartilhado/PartnerNames.cs): vira lembrança e ele fala o nome novo;
//   Equipamento e mineração (protocolo 1.4):
//   !minerar <alvo> [quantidade] → junta blocos: os à vista primeiro, senão cava procurando (decidido pelo host,
//                       ModBridge.Voxels — ação assíncrona "minerar"): ferro, carvão, cobre, ouro,
//                       diamante, redstone, lápis, esmeralda, pedra, madeira, terra, areia, cascalho, minério,
//                       qualquer — ou um ID ("minecraft:iron_ore"). "!minerar 5 ferro" e "!minerar ferro 5" valem;
//   !pegar [item]     → pega um item do chão e fica com ele (ação assíncrona "pegar-item"; vazio = o mais próximo);
//   !me-da [item] [quantidade] → entrega a VOCÊ um item que ele carrega (ação assíncrona "entregar-item"): "pão",
//                       "ferro", "espada" ou um ID; sem item = a mochila toda;
//   !entregar <jogador> [item] [quantidade] → o mesmo, para outro jogador ("!entregar Ana pão 2");
//   !inventario       → o que ele carrega (mãos, armadura, mochila);
//   !equipar [item]   → põe um item que ele carrega na mão ou no corpo ("!equipar picareta"; vazio = o melhor);
//   !ajuda            → a lista.
// Quem manda é o dono: os outros jogadores (num servidor) só podem usar !lembra (ele conta o que sente por ELES),
// !lugares, !inventario e !nome (sem nome novo). Ele atende pelo nome: "Nova, !seguir" vale como "!seguir" (o nome na
// frente é tirado), e uma conversa que chama "Nova" (ou "parceiro") ganha um aceno e uma resposta curta. As respostas
// saem como falas do parceiro ("<Nova> ..."), nunca como chat do jogador — assim nunca viram comando de novo.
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

        // "Nova, !seguir" vale como "!seguir": ele atende pelo nome (ou por "parceiro").
        var text = PartnerNames.WithoutAddress((e.GetString("message") ?? string.Empty).Trim(), Partner.Name);
        if (!text.StartsWith('!'))
        {
            await AnswerCallAsync(ctx, e, id, text); // conversa normal: só responde se chamarem por ele
            return;
        }

        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var command = PartnerGear.Plain(parts[0]); // "!Inventário" → "!inventario", "!me-dá" → "!me-da"
        var rest = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        var isOwner = e.SourceId == Partner.OwnerId;
        var who = await SpeakerNameAsync(ctx, e.SourceId);
        var ct = ctx.CancellationToken;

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
                    gear is null ? "Aqui eu não consigo ver o que carrego (falta companion.inventory)." : $"Estou com: {PartnerGear.Describe(gear)}.",
                    ct);
                return;

            case "!ajuda":
                await PartnerTalk.SayLinesAsync(ctx, id, PartnerTalk.HelpLines, ct);
                return;

            case "!nome" when rest.Length == 0:
                var owner = Partner.OwnerName;
                await PartnerTalk.SayAsync(
                    ctx,
                    id,
                    isOwner || owner is null ? $"Eu sou {Partner.Name}! Para trocar o meu nome: !nome <novo>." : $"Eu sou {Partner.Name} e ando com {owner}.",
                    ct);
                return;
        }

        if (!isOwner)
        {
            ctx.Log.Info($"{who} tentou \"{command}\"; só o dono manda no parceiro.");
            return;
        }

        switch (command)
        {
            case "!marcar":
                ctx.Actions.Run(Partner.MarkAction, ActionArgs.Of(("nome", rest.Length == 0 ? "casa" : rest)));
                break;

            case "!ir":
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

            case "!minerar":
                var (target, blocks) = PartnerGear.SplitCount(rest);
                if (target.Length == 0)
                {
                    await PartnerTalk.SayAsync(ctx, id, $"Minerar o quê? Ex.: !minerar ferro 3 ({PartnerGear.MineAliases}).", ct);
                    break;
                }

                await StartErrandAsync(ctx, id, Partner.MineAction, ActionArgs.Of(("alvo", target), ("quantidade", blocks ?? 1)), "Já estou minerando!", ct);
                break;

            case "!pegar":
                await StartErrandAsync(ctx, id, Partner.PickUpAction, ActionArgs.Of(("item", rest)), "Calma, já estou pegando uma coisa.", ct);
                break;

            case "!me-da" or "!meda" or "!me-de" or "!da":
                var (item, amount) = PartnerGear.SplitCount(rest);
                await StartErrandAsync(ctx, id, Partner.HandOverAction, ActionArgs.Of(("para", e.SourceId), ("item", item), ("quantidade", amount ?? 0)), "Calma, já estou entregando.", ct);
                break;

            case "!entregar":
                var words = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0)
                {
                    await PartnerTalk.SayAsync(ctx, id, "Entregar para quem? Ex.: !entregar Ana pão 2", ct);
                    break;
                }

                var (what, howMany) = PartnerGear.SplitCount(words.Length > 1 ? words[1] : string.Empty);
                await StartErrandAsync(ctx, id, Partner.HandOverAction, ActionArgs.Of(("para", words[0]), ("item", what), ("quantidade", howMany ?? 0)), "Calma, já estou entregando.", ct);
                break;

            case "!nome":
                var (renamed, said) = await PartnerNames.RenameAsync(ctx, id, rest, who, ct);
                ctx.Log.Info($"!nome {rest}: {(renamed ? "ok" : "não deu")} — {said}");
                await PartnerTalk.SayAsync(ctx, id, said, ct);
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

    /// <summary>Roda uma tarefa (minerar, pegar, entregar); se ela já estiver rodando (Skip), avisa em vez de sumir.</summary>
    private static async Task StartErrandAsync(ScriptContext ctx, string id, string action, ActionArgs args, string busyLine, CancellationToken ct)
    {
        if (ctx.Actions.IsRunning(action))
        {
            await PartnerTalk.SayAsync(ctx, id, busyLine, ct);
            return;
        }

        ctx.Actions.Run(action, args);
    }

    /// <summary>
    /// Conversa normal (sem "!"): sem IA, ele só responde quando chamam por ele — pelo nome ou "parceiro" — com um aceno e
    /// uma fala curta (no máximo a cada 5 s por jogador). A versão com IA conversa de verdade.
    /// </summary>
    private static async Task AnswerCallAsync(ScriptContext ctx, GameEvent e, string id, string text)
    {
        if (!PartnerNames.Calls(text, Partner.Name) || !ctx.Time.Every("chamado:" + e.SourceId, TimeSpan.FromSeconds(5)))
        {
            return;
        }

        var ct = ctx.CancellationToken;
        var who = await SpeakerNameAsync(ctx, e.SourceId);
        await PartnerTalk.AnimateAsync(ctx, id, "wave", TimeSpan.FromSeconds(2), ct);
        await PartnerTalk.SayAsync(ctx, id, $"Me chamou, {who}? Tô aqui! Escreva !ajuda para ver o que eu sei fazer.", ct);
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
