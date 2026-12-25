// PartnerMemory — a memória PERSISTENTE do parceiro: o que fica num mundo e o que vale em todos.
//
// Duas memórias com o MESMO nome ("Parceiro" — Partner.MemoryName: a chave NÃO muda quando ele troca de nome próprio,
// senão ele esqueceria tudo), em escopos diferentes:
// - World(ctx)  = ctx.Memory("Parceiro")               → POR MUNDO (o save do singleplayer, ou o servidor):
//     fatos "lugar:<nome>" (os lugares marcados), "itensEntregues", "ameacas", "vitorias", "quedas",
//     "ultimoDiaComDono", "blocosMinerados", "minerados" (item → quantidade: o que a mineração e o "obter" renderam),
//     "achados" (alvo → onde achou: "ferro: numa caverna em (12, 40, -30)" — LUGARES MUDAM: o lugar perde peso com os
//     dias de jogo (opção "diasLugares") e a cada vez que ele volta lá e não acha mais o alvo; na segunda falta, é
//     esquecido — ver "lugares mudam" abaixo), "desligamentos", "curas" e
//     "equipamento" (o que ele carrega agora, em palavras); episódios com o dia do jogo (ameaça vista, vitória,
//     desligamento, presente, pancada, mineração, o que obteve e onde, o que fabricou, lugar marcado, idas e voltas
//     do dono); e as RELAÇÕES com cada jogador (afinidade, encontros, notas) — num servidor, as pessoas são as daquele
//     servidor.
// - Global(ctx) = ctx.Memory("Parceiro", global: true) → vale em TODOS os mundos:
//     fatos "dono" (o nome de quem manda nele), "nome" (o NOME PRÓPRIO dele: "Nova" — Compartilhado/PartnerNames.cs),
//     "cor" (a cor do corpo PEDIDA pelo dono: "vermelho", ou "default" = a original — Compartilhado/PartnerColors.cs;
//     sem o fato, a cor é automática), "itensEntreguesTotal" e "mundos" (os mundos por onde já passou); um episódio a
//     cada mundo novo, a cada nome ("Pedro me deu o nome Aurora (antes eu era Nova).") e a cada cor pedida ("Pedro me
//     pintou de vermelho (antes eu era azul).").
// Abrir é barato: a mesma instância volta para o mesmo (mundo, nome), então nada aqui guarda a memória num campo — e
// depois de um hot reload as chamadas continuam achando a mesma memória (ela vive no host, não no script).
//
// Gravação: cada mudança é gravada sozinha uns segundos depois (agrupando várias), ao parar e a cada recarga.
// SaveAsync grava na hora (Acoes/Sincronas/MarkPlace.cs usa: um lugar marcado não pode se perder).
// Com IA no projeto, os episódios antigos (passando de "maxEpisodes") viram um RESUMO feito pelo motor-llm, que entra
// no Describe; a IA também escreve aqui, pelas ferramentas de memória do cérebro (Cerebros/PartnerMind.cs).
// Arquivos (formato "json" do manifesto): .state/memoria/<mundo>/Parceiro.json e .state/memoria/_global/Parceiro.json
// — abra, leia e até edite com o projeto parado. Com "storage": "sqlite": tudo em .state/memoria.db.

using ModBridge.Memory;

/// <summary>Um lugar marcado pelo dono (valor do fato "lugar:&lt;nome&gt;" da memória do mundo).</summary>
/// <param name="X">Posição X (m).</param>
/// <param name="Y">Posição Y (m).</param>
/// <param name="Z">Posição Z (m).</param>
/// <param name="Day">Dia do jogo em que foi marcado (nulo = sem world.query).</param>
public sealed record SavedPlace(double X, double Y, double Z, long? Day)
{
    /// <summary>O ponto para o SDK (método, e não propriedade, para não entrar no JSON do fato).</summary>
    public Vec3 ToVec3() => new(X, Y, Z);

    public override string ToString() => $"({X:0}, {Y:0}, {Z:0})";
}

/// <summary>Itens entregues: neste mundo e em todos.</summary>
public readonly record struct DeliveryCount(long World, long Total);

/// <summary>Onde ele achou um alvo (valor do fato "achados" da memória do mundo: alvo → lugar).</summary>
/// <param name="Kind">"caverna", "ravina", "montanha", "escada" ou "por perto".</param>
/// <param name="X">Posição X (m).</param>
/// <param name="Y">Posição Y (m).</param>
/// <param name="Z">Posição Z (m).</param>
/// <param name="Day">Dia do jogo em que achou (ou confirmou) — nulo = sem world.query.</param>
/// <param name="Misses">Quantas vezes ele voltou lá (ou passou perto) e NÃO achou mais o alvo (0 nos arquivos antigos).</param>
public sealed record SavedFind(string Kind, double X, double Y, double Z, long? Day, int Misses = 0)
{
    /// <summary>A distância horizontal até um ponto, e a vertical (m).</summary>
    public (double Horizontal, double Vertical) DistanceTo(Vec3 point) =>
        (Math.Sqrt(((X - point.X) * (X - point.X)) + ((Z - point.Z) * (Z - point.Z))), Math.Abs(Y - point.Y));

    public override string ToString() => $"{PartnerTasks.PlaceWords(Kind)} em ({X:0}, {Y:0}, {Z:0})";
}

public static class PartnerMemory
{
    /// <summary>Prefixo dos fatos de lugar: "lugar:casa", "lugar:mina"...</summary>
    public const string PlacePrefix = "lugar:";

    // Fatos da memória global.
    public const string OwnerKey = "dono";
    public const string NameKey = "nome";
    public const string ColorKey = "cor";
    public const string WorldsKey = "mundos";
    public const string DeliveredTotalKey = "itensEntreguesTotal";

    // Fatos da memória do mundo.
    public const string DeliveredKey = "itensEntregues";
    public const string ThreatsKey = "ameacas";
    public const string VictoriesKey = "vitorias";
    public const string FallsKey = "quedas";
    public const string LastDayKey = "ultimoDiaComDono";
    public const string BlocksMinedKey = "blocosMinerados";
    public const string MinedKey = "minerados";
    public const string EquipmentKey = "equipamento";
    public const string FoundKey = "achados";
    public const string ShutdownsKey = "desligamentos";
    public const string HealsKey = "curas";

    /// <summary>A memória deste mundo (o save ou o servidor da sessão atual).</summary>
    public static CharacterMemory World(ScriptContext ctx) => ctx.Memory(Partner.MemoryName);

    /// <summary>A memória que vale em todos os mundos.</summary>
    public static CharacterMemory Global(ScriptContext ctx) => ctx.Memory(Partner.MemoryName, global: true);

    /// <summary>Dia do jogo: 1 no primeiro dia do mundo (pelo tempo de jogo, não pela hora: dormir não conta).</summary>
    public static long? DayOf(WorldState world) =>
        world.DayLengthMs > 0 ? (world.GameTimeMs / world.DayLengthMs) + 1 : null;

    /// <summary>Um episódio na memória do mundo, com o dia do jogo e (se houver) de quem se trata.</summary>
    public static MemoryEpisode Note(ScriptContext ctx, string text, string kind, double importance, string? about = null) =>
        World(ctx).Remember(
            text,
            kind: kind,
            about: string.IsNullOrEmpty(about) ? null : new[] { about },
            importance: importance,
            source: "jogo",
            gameDay: Partner.GameDay);

    /// <summary>
    /// Grava as duas memórias AGORA, sem esperar a gravação automática (que agrupa as mudanças de alguns segundos).
    /// Falha de disco vira aviso no log: a memória continua alterada e é gravada de novo mais tarde.
    /// </summary>
    public static async Task SaveNowAsync(ScriptContext ctx, CancellationToken ct)
    {
        try
        {
            await World(ctx).SaveAsync(ct);
            await Global(ctx).SaveAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ctx.Log.Warn($"não deu para gravar a memória agora ({ex.Message}); ela será gravada de novo mais tarde.");
        }
    }

    /// <summary>Soma 1 a um fato numérico e devolve o valor novo.</summary>
    public static long Increment(CharacterMemory memory, string key)
    {
        var value = memory.GetFact<long>(key) + 1;
        memory.SetFact(key, value);
        return value;
    }

    // ------------------------------------------------------------------ encontros

    /// <summary>
    /// Um (re)encontro com um jogador: atualiza a memória e devolve o cumprimento. <paramref name="away"/> = quanto
    /// tempo ele ficou longe (nulo = não se sabe; usa a última vez na relação).
    /// </summary>
    public static string Encounter(ScriptContext ctx, string who, bool isOwner, TimeSpan? away)
    {
        var world = World(ctx);
        var before = world.About(who); // como estava ANTES deste encontro (0 encontros = nunca viu neste mundo)
        var mood = PartnerTalk.MoodSuffix(before.Affinity);
        string line;
        if (isOwner)
        {
            var allWorlds = Global(ctx);
            var knownOwner = allWorlds.GetFact<string>(OwnerKey);
            var sameOwner = string.Equals(knownOwner, who, StringComparison.OrdinalIgnoreCase);
            if (!sameOwner)
            {
                allWorlds.SetFact(OwnerKey, who);
            }

            if (before.Meetings == 0)
            {
                // Primeira vez NESTE mundo. A memória global diz se o dono já é conhecido de outro.
                RegisterWorld(ctx, who);
                line = sameOwner
                    ? "Mundo novo? De você eu lembro, mas daqui ainda não conheço nada."
                    : $"Prazer, eu sou {Partner.Name}. Vou lembrar do que a gente fizer, tá?";
            }
            else
            {
                var lastDay = world.GetFact<long?>(LastDayKey);
                var days = Partner.GameDay is { } today && lastDay is { } last ? today - last : 0;
                var time = away ?? (before.LastSeen is { } seen ? DateTimeOffset.UtcNow - seen : TimeSpan.Zero);
                var gap = days >= 1 ? $"{PartnerTalk.Days(days)} de jogo" : PartnerTalk.Elapsed(time);
                line = days >= 1
                    ? $"Voltou, hein? Faz {gap} que você saiu."
                    : $"Olha quem apareceu. Faz {gap} que a gente não se via.";
                Note(ctx, $"{who} voltou depois de {gap}.", "volta", 0.3, who);
            }
        }
        else if (before.Meetings == 0)
        {
            var owner = Partner.OwnerName;
            line = owner is null ? $"Prazer, eu sou {Partner.Name}." : $"Prazer, eu sou {Partner.Name} e ando com {owner}.";
            Note(ctx, $"Conheci {who}.", "encontro", 0.4, who);
        }
        else
        {
            line = "Oi de novo.";
        }

        world.Met(who); // encontros + 1 e "visto agora"
        return line + mood;
    }

    /// <summary>O dono está junto: guarda o dia do jogo (só grava quando o dia muda — nada de escrever a cada tick).</summary>
    public static void KeepDayWithOwner(ScriptContext ctx)
    {
        if (Partner.GameDay is not { } today)
        {
            return;
        }

        var world = World(ctx);
        if (world.GetFact<long?>(LastDayKey) != today)
        {
            world.SetFact(LastDayKey, today);
        }
    }

    /// <summary>O dono saiu do mundo (a sessão caiu ou o projeto parou).</summary>
    public static void Departure(ScriptContext ctx)
    {
        if (Partner.OwnerName is not { } owner)
        {
            return;
        }

        KeepDayWithOwner(ctx);
        Note(ctx, $"{owner} saiu do mundo.", "despedida", 0.2, owner);
    }

    /// <summary>O nome próprio guardado (fato global "nome"), ou nulo se ainda não ganhou um (ou o valor não vale).</summary>
    public static string? RememberedName(ScriptContext ctx) => PartnerNames.Clean(Global(ctx).GetFact<string>(NameKey)).Name;

    /// <summary>
    /// Guarda o nome próprio (fato global "nome": vale em todos os mundos) e a lembrança dele — "Pedro me deu o nome
    /// Aurora (antes eu era Nova)." ou, na primeira vez (<paramref name="old"/> nulo), "Ganhei o nome Nova.".
    /// </summary>
    public static void KeepName(ScriptContext ctx, string name, string? old, string? by)
    {
        var allWorlds = Global(ctx);
        allWorlds.SetFact(NameKey, name);
        var text = old is null ? $"Ganhei o nome {name}."
            : by is null ? $"Meu nome mudou de {old} para {name}."
            : $"{by} me deu o nome {name} (antes eu era {old}).";
        allWorlds.Remember(text, kind: "nome", about: by is null ? null : new[] { by }, importance: old is null ? 0.5 : 0.7);
    }

    /// <summary>
    /// A cor pedida pelo dono (fato global "cor": um nome da paleta ou "default" = a original), ou nulo = automática (ou
    /// o valor não vale).
    /// </summary>
    public static string? RememberedColor(ScriptContext ctx)
    {
        var text = Global(ctx).GetFact<string>(ColorKey);
        return CompanionSkins.IsKnown(text) ? CompanionSkins.FromText(text) : null;
    }

    /// <summary>
    /// Guarda a cor pedida (fato global "cor": vale em todos os mundos) e a lembrança dela — "Pedro me pintou de vermelho
    /// (antes eu era azul).". <paramref name="old"/> = a cor que ele mostrava (nulo = não se sabe).
    /// </summary>
    public static void KeepColor(ScriptContext ctx, string color, string? old, string? by)
    {
        var allWorlds = Global(ctx);
        allWorlds.SetFact(ColorKey, color);
        var now = color == CompanionSkins.Default ? "a minha cor original (azul)" : PartnerColors.Look(color);
        var text = (by is null ? $"Minha cor mudou para {now}" : color == CompanionSkins.Default ? $"{by} me devolveu {now}" : $"{by} me pintou de {now}")
                   + (old is null || old == PartnerColors.Look(color) ? "." : $" (antes eu era {old}).");
        allWorlds.Remember(text, kind: "cor", about: by is null ? null : new[] { by }, importance: 0.5);
    }

    /// <summary>Esquece a cor pedida ("!cor auto"): ele volta à cor automática. Devolve se havia uma.</summary>
    public static bool ForgetColor(ScriptContext ctx) => Global(ctx).RemoveFact(ColorKey);

    // Global: a lista de mundos por onde o parceiro já passou (um episódio global a cada mundo novo).
    private static void RegisterWorld(ScriptContext ctx, string owner)
    {
        var allWorlds = Global(ctx);
        var worldId = World(ctx).World;
        var worlds = allWorlds.GetFact<List<string>>(WorldsKey) ?? [];
        if (worlds.Contains(worldId, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        worlds.Add(worldId);
        allWorlds.SetFact(WorldsKey, worlds);
        allWorlds.Remember($"Cheguei a um mundo novo com {owner}: \"{worldId}\" (o {worlds.Count}º).", kind: "mundo", about: [owner], importance: 0.6);
    }

    // ------------------------------------------------------------------ o que aconteceu

    /// <summary>Um item entregue ao dono: conta neste mundo e no total (e vira lembrança a cada 10).</summary>
    public static DeliveryCount CountDelivery(ScriptContext ctx)
    {
        var inWorld = Increment(World(ctx), DeliveredKey);
        var total = Increment(Global(ctx), DeliveredTotalKey);
        if (inWorld % 10 == 0)
        {
            Note(ctx, $"Já entreguei {inWorld} itens neste mundo.", "coleta", 0.3, Partner.OwnerName);
        }

        return new(inWorld, total);
    }

    /// <summary>O parceiro avistou um hostil perto do dono.</summary>
    public static long Threat(ScriptContext ctx, string name)
    {
        var count = Increment(World(ctx), ThreatsKey);
        var owner = Partner.OwnerName;
        Note(ctx, owner is null ? $"Vi {name} por perto." : $"Vi {name} perto de {owner}.", "ameaca", 0.3, owner);
        return count;
    }

    // Os inimigos já contados há pouco: a mesma morte chega pela ação "defender" e pelo evento "entity.died".
    private static readonly Dictionary<string, DateTimeOffset> Counted = new(StringComparer.Ordinal);

    /// <summary>
    /// O parceiro venceu uma briga. <paramref name="foeId"/> = quem ele derrubou: a mesma morte só conta uma vez (o id
    /// pode voltar com outro inimigo, então a marca vale 1 min).
    /// </summary>
    public static long Victory(ScriptContext ctx, string name, string? foeId = null)
    {
        if (!string.IsNullOrEmpty(foeId))
        {
            lock (Counted)
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var old in Counted.Where(c => now - c.Value > TimeSpan.FromMinutes(1)).Select(c => c.Key).ToList())
                {
                    Counted.Remove(old);
                }

                if (!Counted.TryAdd(foeId, now))
                {
                    return World(ctx).GetFact<long>(VictoriesKey);
                }
            }
        }

        var count = Increment(World(ctx), VictoriesKey);
        var owner = Partner.OwnerName;
        Note(ctx, owner is null ? $"Derrubei {name}." : $"Derrubei {name} defendendo {owner}.", "vitoria", 0.5, owner);
        return count;
    }

    /// <summary>
    /// O que ele FEZ, uma linha por feito, para a trava da fala (Compartilhado/PartnerTruth.cs): os episódios deste mundo sem
    /// as conversas (pedirem não é fazer), as contagens e os lugares por onde passou.
    /// </summary>
    public static IReadOnlyList<string> Deeds(ScriptContext ctx)
    {
        var world = World(ctx);
        var deeds = world.Recent(80).Where(e => e.Kind is not "conversa").Select(e => e.Text).ToList();
        if (world.GetFact<long>(VictoriesKey) is > 0 and var wins)
        {
            deeds.Add($"Derrubei, derrotei, matei, venci e eliminei {wins} inimigos na luta.");
        }

        if (world.GetFact<long>(DeliveredKey) is > 0 and var given)
        {
            deeds.Add($"Entreguei e dei {given} itens.");
        }

        deeds.AddRange(PlaceNames(ctx).Concat(PartnerChronicle.Places(ctx)).Select(p => $"Fui, fomos, visitei, cheguei, passei, andei, conheci {p}."));
        return deeds;
    }

    /// <summary>O parceiro caiu (morreu). Lembrança importante: aparece primeiro quando o resumo é cortado.</summary>
    public static long Fall(ScriptContext ctx, string cause)
    {
        var count = Increment(World(ctx), FallsKey);
        Note(ctx, $"Caí em combate (causa: {cause}).", "queda", 0.9);
        return count;
    }

    /// <summary>
    /// Um jogador DEU um item ao parceiro (companion.item_received: agachado + clique com o item, ou jogado perto). A
    /// afinidade sobe (comida e equipamento +0,10, flor +0,05, outra coisa +0,03) e vira lembrança — com onde o item
    /// foi parar. Devolve o agradecimento. <paramref name="who"/> nulo = não se sabe quem deu (só a lembrança).
    /// </summary>
    public static string Received(ScriptContext ctx, string? who, string item, int count, string slot, bool equipped)
    {
        var kind = PartnerGear.GiftKind(item);
        var name = PartnerGear.ItemName(item);
        var what = count > 1 ? $"{count} {name}" : name;
        var placed = equipped ? $" e equipei ({PartnerGear.SlotName(slot)})" : string.Empty;
        if (who is null)
        {
            Note(ctx, $"Ganhei {what}{placed}.", "presente", 0.4);
            return equipped ? $"Opa, {name} {PartnerGear.SlotName(slot)}." : $"Opa, {name}. Guardei.";
        }

        var delta = kind switch
        {
            "comida" or "equipamento" => 0.10,
            "flor" => 0.05,
            _ => 0.03,
        };
        var relation = World(ctx).Adjust(who, delta, $"me deu {what}");
        Note(ctx, $"{who} me deu {what}{placed}.", "presente", kind == "equipamento" ? 0.6 : 0.5, who);
        return PartnerTalk.ThanksLine(kind, name, slot, equipped, relation.Affinity);
    }

    /// <summary>
    /// Uma mineração terminou: soma os blocos ("blocosMinerados") e o que rendeu por item ("minerados") NESTE mundo, e
    /// vira lembrança ("Minerei 3 blocos de minério de ferro para Pedro (ferro bruto x3)."). Na falha por falta de
    /// ferramenta, a lembrança é do que faltou. Devolve o total de blocos minerados neste mundo.
    /// </summary>
    public static long Mined(ScriptContext ctx, string label, MineResult result, string? by)
    {
        var world = World(ctx);
        var total = world.GetFact<long>(BlocksMinedKey);
        if (result.Mined > 0)
        {
            total += result.Mined;
            world.SetFact(BlocksMinedKey, total);
        }

        if (result.Items.Count > 0)
        {
            var counts = world.GetFact<Dictionary<string, long>>(MinedKey) ?? new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var item in result.Items)
            {
                counts[item.Id] = counts.GetValueOrDefault(item.Id) + item.Count;
            }

            world.SetFact(MinedKey, counts);
        }

        var forWho = by is null ? string.Empty : $" para {by}";
        if (result.Mined > 0)
        {
            var got = result.Items.Count == 0 ? string.Empty : $" ({PartnerGear.ListItems(result.Items)})";
            Note(ctx, $"Minerei {PartnerTalk.Blocks(result.Mined)} de {label}{forWho}{got}.", "mineracao", 0.3, by);
        }

        if (result.Reason == "missing_tool")
        {
            Note(ctx, $"Não consegui minerar {label}: preciso de {PartnerGear.WithArticle(result.Needed)}.", "mineracao", 0.4, by);
        }

        return total;
    }

    /// <summary>"Minerei 14 blocos neste mundo: ferro bruto x8, pedregulho x6." (nulo = ainda não minerou nada aqui).</summary>
    public static string? MinedSummary(ScriptContext ctx)
    {
        var world = World(ctx);
        var total = world.GetFact<long>(BlocksMinedKey);
        if (total <= 0)
        {
            return null;
        }

        var counts = world.GetFact<Dictionary<string, long>>(MinedKey);
        var top = counts is null
            ? new List<string>()
            : counts.OrderByDescending(kv => kv.Value).Take(4).Select(kv => $"{PartnerGear.ItemName(kv.Key)} x{kv.Value}").ToList();
        return top.Count == 0
            ? $"Minerei {PartnerTalk.Blocks(total)} neste mundo."
            : $"Minerei {PartnerTalk.Blocks(total)} neste mundo: {string.Join(", ", top)}.";
    }

    /// <summary>
    /// Um "obter" terminou: soma o que rendeu (fato "minerados"), guarda ONDE achou (fato "achados": alvo → lugar) e
    /// vira lembrança ("Obtive ferro bruto x3 para Pedro numa caverna em (12, 40, -30); no caminho, carvão x5.").
    /// <paramref name="where"/>/<paramref name="spot"/> = o tipo de lugar e onde minerou (PartnerTasks.Where).
    /// </summary>
    public static void Obtained(ScriptContext ctx, string label, TaskResult result, string? by, string? where, Vec3? spot)
    {
        var world = World(ctx);
        var all = result.Obtained.Concat(result.Extras).ToList();
        if (all.Count > 0)
        {
            var counts = world.GetFact<Dictionary<string, long>>(MinedKey) ?? new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var item in all)
            {
                counts[item.Id] = counts.GetValueOrDefault(item.Id) + item.Count;
            }

            world.SetFact(MinedKey, counts);
        }

        var kind = where ?? result.PlaceStep;
        string? place = null;
        if (spot is not null && result.Obtained.Count > 0)
        {
            var found = world.GetFact<Dictionary<string, SavedFind>>(FoundKey) ?? new Dictionary<string, SavedFind>(StringComparer.Ordinal);
            var saved = new SavedFind(kind ?? "por perto", Math.Round(spot.X), Math.Round(spot.Y), Math.Round(spot.Z), Partner.GameDay);
            found[label] = saved;
            world.SetFact(FoundKey, found);
            place = saved.ToString();
        }

        var forWho = by is null ? string.Empty : $" para {by}";
        if (result.Obtained.Count > 0)
        {
            var extras = result.Extras.Count == 0 ? string.Empty : $"; no caminho, {PartnerGear.ListItems(result.Extras)}";
            Note(ctx, $"Obtive {PartnerGear.ListItems(result.Obtained)}{forWho} {place ?? PartnerTasks.PlaceWords(kind)}{extras}.", "obter", 0.5, by);
        }
        else if (!result.Success && result.Reason is { } reason && reason != "shutdown")
        {
            Note(ctx, $"Tentei conseguir {label}{forWho}, mas não deu ({reason}).", "obter", 0.3, by);
        }
    }

    /// <summary>Um "procurar" achou um lugar: guarda onde (fato "achados") e vira lembrança.</summary>
    public static void Explored(ScriptContext ctx, string label, TaskResult result, string? by)
    {
        var best = result.Found.FirstOrDefault(f => f.Kind == result.BestKind) ?? result.Found.FirstOrDefault();
        if (!result.Success || best is null)
        {
            return;
        }

        var world = World(ctx);
        var found = world.GetFact<Dictionary<string, SavedFind>>(FoundKey) ?? new Dictionary<string, SavedFind>(StringComparer.Ordinal);
        var saved = new SavedFind(best.Kind, Math.Round(best.X), Math.Round(best.Y), Math.Round(best.Z), Partner.GameDay);
        found[label] = saved;
        world.SetFact(FoundKey, found);
        var visible = result.VisibleTargets > 0 ? $", com {label} à vista" : string.Empty;
        Note(ctx, $"Procurei {label} e achei {saved}{visible}.", "procurar", 0.4, by);
    }

    /// <summary>
    /// Onde ele já achou cada coisa neste mundo, do lugar mais confiável ao menos ("ferro: numa caverna em (12, 40, -30)";
    /// "carvão: num paredão de montanha em (...) (dia 3: pode ter mudado)"), ou vazio. Os que perderam peso
    /// (<see cref="FindWeight"/>) vão para o fim, com o aviso.
    /// </summary>
    public static IReadOnlyList<string> FoundSummary(ScriptContext ctx)
    {
        var today = Partner.GameDay;
        var days = PartnerOptions.PlaceDays(ctx);
        return Finds(World(ctx))
            .Select(kv => (kv.Key, Find: kv.Value, Weight: FindWeight(kv.Value, today, days)))
            .OrderByDescending(f => f.Weight)
            .Select(f => $"{f.Key}: {f.Find}{FindCaveat(f.Find, f.Weight, today)}")
            .ToList();
    }

    // ------------------------------------------------------------------ lugares mudam

    /// <summary>Até que distância (m, na horizontal) um lugar visitado (ou onde ele minerou) é "o mesmo" que o lembrado.</summary>
    public const double FindRadius = 24;

    /// <summary>Até quanto da altura (m) ainda é "o mesmo" lugar (uma caverna desce bastante).</summary>
    public const double FindHeight = 24;

    /// <summary>O raio da busca do "obter"/"procurar" (m a partir do dono), quando a ação não disse outro.</summary>
    public const double SearchRadius = 64;

    /// <summary>
    /// O peso de uma lembrança de lugar (1 = fresca): cada vez que ele voltou lá e NÃO achou o alvo, metade; passados
    /// <paramref name="days"/> dias de jogo desde que achou (ou confirmou), metade — e metade de novo a cada
    /// <paramref name="days"/> dias. Sem o dia (sem world.query), só as faltas contam.
    /// </summary>
    public static double FindWeight(SavedFind find, long? today, int days)
    {
        var weight = Math.Pow(0.5, Math.Max(0, find.Misses));
        if (today is { } now && find.Day is { } day && days > 0 && now - day > days)
        {
            weight *= Math.Pow(0.5, Math.Ceiling((now - day - days) / (double)days));
        }

        return weight;
    }

    /// <summary>
    /// O fim de um "obter"/"procurar" ensina sobre o lugar lembrado deste alvo (fato "achados"): com o campo "visited" do
    /// jogo, <see cref="CheckVisited"/>; sem ele (mod antigo) e com "nothing_found", o lugar lembrado que estava dentro da
    /// busca (<paramref name="radius"/> m do dono; 0 = 64) e não foi achado perde peso. Chame ANTES de guardar o lugar
    /// novo (Obtained/Explored). Devolve o que mudou, para o log (nulo = nada).
    /// </summary>
    public static string? LearnFromSearch(ScriptContext ctx, string label, TaskResult result, double radius)
    {
        if (result.Visited.Count > 0)
        {
            return CheckVisited(ctx, label, result.Visited);
        }

        return result.Reason == "nothing_found" && Partner.OwnerPosition is { } owner
            ? MissedNear(ctx, label, owner, radius > 0 ? radius : SearchRadius, "procurei em volta e não achei")
            : null;
    }

    /// <summary>
    /// Os lugares por onde o "obter"/"procurar" passou (<paramref name="visited"/>): se um deles fica perto do lugar
    /// lembrado para <paramref name="label"/> (até <see cref="FindRadius"/> m), o "found" dele decide — achou o alvo lá: a
    /// lembrança fica fresca de novo (o dia de hoje, sem faltas); não achou: perde peso e, na segunda falta (ou já
    /// velha), é esquecida. Devolve o que mudou, para o log (nulo = nada).
    /// </summary>
    public static string? CheckVisited(ScriptContext ctx, string label, IReadOnlyList<VisitedPlace> visited)
    {
        var world = World(ctx);
        var finds = Finds(world);
        if (visited.Count == 0 || !finds.TryGetValue(label, out var saved))
        {
            return null;
        }

        var near = visited.Where(v => Near(saved, v.Position, FindRadius)).ToList();
        if (near.Count == 0)
        {
            return null;
        }

        if (near.Any(v => v.Found))
        {
            if (saved.Misses == 0 && saved.Day == Partner.GameDay)
            {
                return null;
            }

            finds[label] = saved with { Misses = 0, Day = Partner.GameDay ?? saved.Day };
            world.SetFact(FoundKey, finds);
            return $"{label}: ainda tem {saved} (lembrança renovada)";
        }

        return Miss(ctx, world, finds, label, saved, "voltei lá e não tinha mais");
    }

    /// <summary>
    /// Ele procurou <paramref name="label"/> em volta de <paramref name="where"/> (até <paramref name="radius"/> m — a
    /// mineração do que está à vista, ou a busca do "obter") e não achou nada: se o lugar lembrado fica dentro disso, a
    /// lembrança perde peso (na segunda vez, ou já velha, é esquecida). Devolve o que mudou (nulo = nada).
    /// </summary>
    public static string? MissedNear(ScriptContext ctx, string label, Vec3 where, double radius, string why = "voltei lá e não achei nada")
    {
        var world = World(ctx);
        var finds = Finds(world);
        return finds.TryGetValue(label, out var saved) && Near(saved, where, radius)
            ? Miss(ctx, world, finds, label, saved, why)
            : null;
    }

    // Uma falta: rebaixa (Misses + 1) ou esquece — o que já tinha falhado antes, ou o que já perdeu peso pela idade.
    private static string Miss(ScriptContext ctx, CharacterMemory world, Dictionary<string, SavedFind> finds, string label, SavedFind saved, string why)
    {
        var demoted = saved with { Misses = saved.Misses + 1 };
        var weight = FindWeight(demoted, Partner.GameDay, PartnerOptions.PlaceDays(ctx));
        if (demoted.Misses >= 2 || weight < 0.3)
        {
            finds.Remove(label);
            world.SetFact(FoundKey, finds);
            Note(ctx, $"Lugares mudam: {why} {label} {saved}. Esqueci esse lugar.", "lugar", 0.4);
            return $"{label}: esqueci {saved} ({why})";
        }

        finds[label] = demoted;
        world.SetFact(FoundKey, finds);
        Note(ctx, $"Lugares mudam: {why} {label} {saved}. Talvez tenha acabado.", "lugar", 0.3);
        return $"{label}: {saved} perdeu peso ({why}; peso {weight:0.##})";
    }

    // O aviso de um lugar que perdeu peso: " (dia 3: pode ter mudado)", " (da última vez não achei)" ou nada.
    private static string FindCaveat(SavedFind find, double weight, long? today)
    {
        if (weight >= 1)
        {
            return string.Empty;
        }

        if (find.Misses > 0)
        {
            return " (da última vez não achei: pode ter acabado)";
        }

        return find.Day is { } day && today is { } now ? $" (achei faz {PartnerTalk.Days(now - day)}: pode ter mudado)" : " (antigo: pode ter mudado)";
    }

    // O ponto está perto do lugar lembrado (até "radius" m na horizontal e FindHeight na altura)?
    private static bool Near(SavedFind find, Vec3 point, double radius)
    {
        var (horizontal, vertical) = find.DistanceTo(point);
        return horizontal <= radius && vertical <= Math.Max(FindHeight, radius);
    }

    // O fato "achados" (alvo → lugar), ou vazio.
    private static Dictionary<string, SavedFind> Finds(CharacterMemory world) =>
        world.GetFact<Dictionary<string, SavedFind>>(FoundKey) ?? new Dictionary<string, SavedFind>(StringComparer.Ordinal);

    /// <summary>Ele fabricou algo a pedido (lembrança curta).</summary>
    public static void Crafted(ScriptContext ctx, IReadOnlyList<ItemCount> items, string? by)
    {
        if (items.Count > 0)
        {
            Note(ctx, $"Fabriquei {PartnerGear.ListItems(items)}{(by is null ? string.Empty : $" para {by}")}.", "fabricar", 0.3, by);
        }
    }

    /// <summary>Ele cavou uma escada para baixo (lembrança com o lugar de onde começou).</summary>
    public static void DugStairs(ScriptContext ctx, TaskResult result, Vec3? from, string? by)
    {
        if (result.Depth <= 0)
        {
            return;
        }

        var where = from is null ? string.Empty : $" a partir de ({from.X:0}, {from.Y:0}, {from.Z:0})";
        Note(ctx, $"Cavei uma escada de {PartnerTalk.Blocks(result.Depth)} para baixo{where}.", "escada", 0.3, by);
    }

    /// <summary>
    /// Ele DESLIGOU (protocolo 1.6: a vida chegou a 0 — não morre, desliga). Lembrança importante, como a antiga
    /// "queda", e o fato "desligamentos". Devolve quantas vezes já desligou neste mundo.
    /// </summary>
    public static long Shutdown(ScriptContext ctx, string cause)
    {
        var count = Increment(World(ctx), ShutdownsKey);
        Note(ctx, $"Desliguei (causa: {cause}).", "desligou", 0.8, Partner.OwnerName);
        return count;
    }

    /// <summary>Ele se curou com um minério (fato "curas"; dado pelo jogador vira lembrança, o da mochila não).</summary>
    public static long Healed(ScriptContext ctx, string item, string source)
    {
        var count = Increment(World(ctx), HealsKey);
        if (source == "given")
        {
            Note(ctx, $"Comi {PartnerGear.ItemName(item)} que me deram e recuperei vida.", "cura", 0.3, Partner.OwnerName);
        }

        return count;
    }

    /// <summary>O fato "equipamento" (o que ele carrega, em palavras): só grava quando muda.</summary>
    public static void KeepEquipment(ScriptContext ctx, string summary)
    {
        var world = World(ctx);
        if (world.GetFact<string>(EquipmentKey) != summary)
        {
            world.SetFact(EquipmentKey, summary);
        }
    }

    /// <summary>Um jogador bateu no parceiro: a afinidade desce.</summary>
    public static string Hit(ScriptContext ctx, string who, bool isOwner)
    {
        var relation = World(ctx).Adjust(who, -0.15, "me bateu");
        Note(ctx, $"{who} me bateu.", "pancada", 0.6, who);
        return PartnerTalk.HurtLine(isOwner, relation.Affinity);
    }

    // ------------------------------------------------------------------ lugares

    /// <summary>
    /// Nome de lugar limpo: minúsculas, espaços simples, até 32 letras ("Casa  da Praia" → "casa da praia"). Tira aspas
    /// e o prefixo da chave do fato — a IA às vezes manda "lugar:casa" (é o nome que ela vê na memória).
    /// </summary>
    public static string CleanPlaceName(string? name)
    {
        var text = (name ?? string.Empty).Trim().Trim('"', '\'', '“', '”', '«', '»').Trim();
        if (text.StartsWith(PlacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            text = text[PlacePrefix.Length..].Trim().Trim('"', '\'', '“', '”').Trim();
        }

        var clean = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        return clean.Length > 32 ? clean[..32].TrimEnd() : clean;
    }

    /// <summary>Guarda um lugar NESTE mundo (fato "lugar:&lt;nome&gt;"); marcar de novo com o mesmo nome substitui.</summary>
    public static SavedPlace MarkPlace(ScriptContext ctx, string name, Vec3 position, string? by)
    {
        var place = new SavedPlace(Math.Round(position.X, 1), Math.Round(position.Y, 1), Math.Round(position.Z, 1), Partner.GameDay);
        World(ctx).SetFact(PlacePrefix + name, place);
        PartnerGuard.Load(ctx); // a volta de um lugar marcado: ele não mexe por conta própria
        Note(ctx, $"{by ?? "O dono"} marcou o lugar \"{name}\" em {place}.", "lugar", 0.6, by);
        return place;
    }

    /// <summary>O lugar marcado com este nome neste mundo, ou nulo.</summary>
    public static SavedPlace? FindPlace(ScriptContext ctx, string name) =>
        World(ctx).GetFact<SavedPlace>(PlacePrefix + name);

    /// <summary>Esquece um lugar (apaga o fato). Falso se não existia.</summary>
    public static bool ForgetPlace(ScriptContext ctx, string name)
    {
        var forgot = World(ctx).RemoveFact(PlacePrefix + name);
        PartnerGuard.Load(ctx);
        return forgot;
    }

    /// <summary>Nomes dos lugares marcados neste mundo, em ordem.</summary>
    public static IReadOnlyList<string> PlaceNames(ScriptContext ctx) =>
        World(ctx).Facts.Keys
            .Where(k => k.StartsWith(PlacePrefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[PlacePrefix.Length..])
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

    // ------------------------------------------------------------------ lembrar

    /// <summary>O resumo falado de "!lembra": números, lugares, o que sente por quem pergunta e a lembrança mais nova.</summary>
    public static IReadOnlyList<string> Summary(ScriptContext ctx, string who)
    {
        var world = World(ctx);
        var allWorlds = Global(ctx);
        var relation = world.About(who);
        var places = PlaceNames(ctx);
        var lines = new List<string>
        {
            $"{who}, neste mundo: {world.GetFact<long>(DeliveredKey)} itens entregues ({allWorlds.GetFact<long>(DeliveredTotalKey)} em todos), "
            + $"{world.GetFact<long>(ThreatsKey)} ameaças vistas, {world.GetFact<long>(VictoriesKey)} vitórias e "
            + $"{world.GetFact<long>(ShutdownsKey) + world.GetFact<long>(FallsKey)} vezes que eu apaguei.",
            places.Count == 0 ? "Nenhum lugar marcado aqui (use !marcar casa)." : $"Lugares: {string.Join(", ", places)}.",
            MinedSummary(ctx) ?? "Ainda não minerei nada aqui (peça: !minerar ferro).",
            relation.Notes.Count == 0
                ? $"De você: {PartnerTalk.Feeling(relation.Affinity)} ({relation.Meetings} encontros)."
                : $"De você: {PartnerTalk.Feeling(relation.Affinity)} ({relation.Meetings} encontros; {relation.Notes[^1]}).",
        };

        var finds = FoundSummary(ctx);
        if (finds.Count > 0)
        {
            lines.Add($"Onde achei: {string.Join("; ", finds.Take(3))}.");
        }

        var latest = world.Recent(5).Where(e => e.Kind is not ("volta" or "despedida")).MaxBy(e => e.Time);
        if (latest is not null)
        {
            lines.Add($"A última coisa que lembro: {Format(latest)}");
        }

        return lines;
    }

    /// <summary>"!lembra zumbi": as lembranças deste mundo que combinam com a palavra (Recall: palavra + recência + importância).</summary>
    public static IReadOnlyList<string> RecallLines(ScriptContext ctx, string query)
    {
        var found = World(ctx).Recall(query, max: 3);
        if (found.Count == 0)
        {
            return [$"Não lembro de nada sobre \"{query}\" neste mundo."];
        }

        return found.Select(Format).ToList();
    }

    /// <summary>
    /// O texto que a memória dá à IA (Describe: resumo, fatos, relação com <paramref name="who"/>, lembranças) — o mesmo
    /// que WithMemory põe no pedido. Vai também para o log, para você ver o que o parceiro "sabe".
    /// </summary>
    public static string DescribeForLog(ScriptContext ctx, string? who, string? query = null)
    {
        var world = World(ctx);
        var allWorlds = Global(ctx);
        return $"memória do mundo \"{world.World}\" ({world.EpisodeCount} episódios):{Environment.NewLine}"
               + world.Describe(about: who, query: query)
               + $"{Environment.NewLine}memória global ({allWorlds.EpisodeCount} episódios):{Environment.NewLine}"
               + allWorlds.Describe(about: who);
    }

    /// <summary>"dia 4: Derrubei Zumbi defendendo Pedro."</summary>
    public static string Format(MemoryEpisode episode) =>
        episode.GameDay is { } day ? $"dia {day}: {episode.Text}" : episode.Text;
}
