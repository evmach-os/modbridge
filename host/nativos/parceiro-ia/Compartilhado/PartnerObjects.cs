// PartnerObjects — QUAL objeto o dono quis dizer: "o barril aqui perto", "a porta", "o baú". Quem acha é o HOST, na lista
// de objetos do jogo (world.objects, CONTRACTS §22.9): nome, tipo e distância. A IA e os comandos só passam a palavra;
// ninguém inventa um id, e "não achei" vem sempre com o que HÁ por perto.
//
// A regra (Pick, sem o jogo: testável):
// - a palavra diz o TIPO (porta → door; baú, barril, saco → container; alavanca, veio, corpo, tocha...) e, para o que tem
//   nome próprio, também o NOME (barril = "Barril"/"Barrel"): pediram o barril e só há um baú? Não achei — nada de abrir o
//   baú no lugar;
// - "porta", "baú" e os outros nomes gerais aceitam qualquer um do tipo, menos o que tem nome de outra coisa (o portão, o
//   cofre). No Skyrim a porta tem o nome do lugar aonde leva;
// - "a porta da taverna": o que vem depois tem de estar no nome; senão, não achei;
// - uma palavra que não é da tabela vale se estiver no nome de um objeto ("a Bannered Mare");
// - entre os que servem, o mais perto do dono.
// Já aberto/fechado do jeito pedido: não mexe (o "usar" do jogo é um liga-desliga) e diz que já está.

using ModBridge.Protocol.V1;

/// <summary>O que o pedido achou: o objeto (nulo = nenhum), como falar dele e, sem objeto, a frase com o que há por perto.</summary>
/// <param name="Object">O objeto do jogo.</param>
/// <param name="Label">Com o artigo: "o barril", "a porta".</param>
/// <param name="Missing">Sem objeto: "Não achei nenhum barril. Por perto tem baú (3 m) e porta (5 m)."</param>
public sealed record ObjectPick(WorldObject? Object, string Label, string? Missing);

public static class PartnerObjects
{
    /// <summary>Até onde ela procura o objeto pedido (m, em volta do dono).</summary>
    public const double SearchRadius = 32;

    // Um tipo de coisa: as palavras do dono, o artigo, o kind do jogo, os nomes que o jogo usa (PT/EN; vazio = qualquer um
    // do tipo) e se o tipo é "geral" (aceita os sem nome próprio).
    private sealed record Thing(string[] Words, string Article, string Kind, string[] Names, bool General = false);

    private static readonly Thing[] Things =
    [
        new(["porta", "portas", "alcapao"], "a", ObjectKinds.Door, ["porta", "door", "alcapao", "trapdoor"], General: true),
        new(["portao", "portoes", "grade"], "o", ObjectKinds.Door, ["portao", "gate", "grade", "grate"]),
        new(["bau", "baus", "arca"], "o", ObjectKinds.Container, ["bau", "chest", "arca"], General: true),
        new(["barril", "barris"], "o", ObjectKinds.Container, ["barril", "barrel"]),
        new(["cofre", "cofres"], "o", ObjectKinds.Container, ["cofre", "strongbox", "safe"]),
        new(["saco", "sacos", "saca"], "o", ObjectKinds.Container, ["saco", "sack", "saca"]),
        new(["caixote", "caixotes"], "o", ObjectKinds.Container, ["caixote", "crate"]),
        new(["caixa", "caixas"], "a", ObjectKinds.Container, ["caixa", "box", "crate", "shulker"]),
        new(["urna", "urnas"], "a", ObjectKinds.Container, ["urna", "urn"]),
        new(["armario", "guarda-roupa"], "o", ObjectKinds.Container, ["armario", "guarda-roupa", "wardrobe", "cupboard"]),
        new(["comoda"], "a", ObjectKinds.Container, ["comoda", "dresser"]),
        new(["mochila", "bolsa"], "a", ObjectKinds.Container, ["mochila", "bolsa", "satchel", "knapsack", "purse"]),
        new(["corpo", "corpos", "cadaver"], "o", ObjectKinds.Corpse, [], General: true),
        new(["veio", "veios", "minerio"], "o", ObjectKinds.OreVein, [], General: true),
        new(["alavanca", "alavancas", "corrente"], "a", ObjectKinds.Lever, [], General: true),
        new(["botao", "botoes"], "o", ObjectKinds.Button, [], General: true),
        new(["cama", "camas"], "a", ObjectKinds.Bed, [], General: true),
        new(["forja"], "a", ObjectKinds.Station, ["forja", "forge"]),
        new(["braseiro"], "o", ObjectKinds.Light, ["braseiro", "brazier"]),
        new(["fogueira"], "a", ObjectKinds.Light, ["fogueira", "campfire"]),
        new(["item", "itens"], "o", ObjectKinds.Item, [], General: true),
    ];

    private static readonly HashSet<string> Articles = new(StringComparer.Ordinal)
    {
        "o", "a", "os", "as", "um", "uma", "esse", "essa", "este", "esta", "aquele", "aquela", "isso", "meu", "minha",
    };

    // O que só diz ONDE ("aqui perto", "da frente"): não faz parte do nome.
    private static readonly System.Text.RegularExpressions.Regex Whereabouts = new(
        @" (?:(?:que (?:esta|ta) )?(?:aqui|ali|ai|la)(?: (?:perto|do lado|na frente|atras|embaixo|em cima|dentro|fora))?|(?:por )?perto|"
        + @"mais (?:perto|proxim[oa])|d[ae] frente|na frente|do lado|pra mim|para mim|de novo|agora|por favor)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A palavra é um tipo de objeto que ela sabe procurar ("barril aqui perto" sim; "olho" não)?</summary>
    public static bool Knows(string? what)
    {
        var words = Words(what);
        return words.Count > 0 && ThingFor(words[0]) is not null
               && (words.Count == 1 || (words[1] is "de" or "do" or "da" or "dos" or "das" && words.Count is 3 or 4 && !words.Contains("e")));
    }

    /// <summary>
    /// O primeiro tipo de objeto citado na frase ("vê o que tem naquele barril" → "barril"); nulo = nenhum. Para conferir
    /// (ou preencher) o alvo que a IA passou.
    /// </summary>
    public static string? Mentioned(string? message) =>
        PartnerGear.Plain(message).Split([' ', ',', '.', '!', '?', ';', ':', '"'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(w => ThingFor(w) is { Kind: not ObjectKinds.Item });

    /// <summary>Escolhe entre <paramref name="objects"/> (do mais perto para o mais longe) o que <paramref name="what"/> quer dizer.</summary>
    public static ObjectPick Pick(IReadOnlyList<WorldObject> objects, string? what)
    {
        var ordered = objects.OrderBy(o => o.DistanceM).ToList();
        if (ordered.FirstOrDefault(o => string.Equals(o.Id, what?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } exact)
        {
            return new(exact, LabelOf(exact), null);
        }

        var words = Words(what);
        if (words.Count == 0)
        {
            return new(null, "isso", $"Não sei em que mexer. {Nearby(ordered)}");
        }

        var thing = ThingFor(words[0]);
        var spoken = SpokenOf(thing, words);
        var label = thing is null ? spoken : $"{thing.Article} {spoken}";
        var qualifiers = (thing is null ? words : words.Skip(1)).Where(w => w.Length > 2 && w is not ("dos" or "das")).ToList();
        var found = ordered.Where(o => thing is null || Fits(o, thing));
        if (qualifiers.Count > 0 && !(thing?.Kind == ObjectKinds.OreVein && qualifiers is ["minerio"]))
        {
            found = found.Where(o => qualifiers.All(q => HasWord(NameOf(o), q)));
        }

        // "a porta" sem nenhuma porta comum, só um portão: serve.
        var match = found.FirstOrDefault()
                    ?? (thing is { General: true, Kind: ObjectKinds.Door } && qualifiers.Count == 0 ? ordered.FirstOrDefault(o => o.Kind == thing.Kind) : null);
        if (match is not null)
        {
            return new(match, thing is null ? LabelOf(match) : label, null);
        }

        var none = thing?.Article == "a" ? "nenhuma" : "nenhum";
        return new(null, label, $"Não achei {none} {(thing is null ? $"\"{spoken}\"" : spoken)} por aqui. {Nearby(ordered)}");
    }

    /// <summary>Como falar do que o dono disse, com artigo e acento: "bau aqui perto" → "o baú"; nulo → "isso".</summary>
    public static string LabelFor(string? what)
    {
        var words = Words(what);
        return words.Count == 0 || LooksLikeId(what!.Trim()) ? "isso" : ThingFor(words[0]) is { } thing ? $"{thing.Article} {SpokenOf(thing, words)}" : string.Join(' ', words);
    }

    private static string SpokenOf(Thing? thing, List<string> words) =>
        thing is null ? string.Join(' ', words)
        : thing.Kind == ObjectKinds.OreVein ? Spoken(thing)
        : string.Join(' ', words.Skip(1).Prepend(words[0] == thing.Words[0] ? Spoken(thing) : words[0]));

    /// <summary>"Por perto tem baú (3 m) e porta (5 m)." — ou que não há nada.</summary>
    public static string Nearby(IEnumerable<WorldObject> objects)
    {
        var names = objects.OrderBy(o => o.DistanceM)
            .Where(o => o.Kind != ObjectKinds.Light)
            .GroupBy(ShortName, StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .Select(g => $"{g.Key} ({Math.Max(1, Math.Round(g.First().DistanceM)):0} m{(g.First().Locked ? ", trancado" : string.Empty)})")
            .ToList();
        return names.Count switch
        {
            0 => "Não vejo nada de usar por perto.",
            1 => $"Por perto só vejo {names[0]}.",
            _ => $"Por perto tem {string.Join(", ", names.Take(names.Count - 1))} e {names[^1]}.",
        };
    }

    private static string _lastSeen = string.Empty;

    /// <summary>O que havia por perto na última olhada (<see cref="LookAroundAsync"/>), pronto para a IA; vazio = nada lido.</summary>
    public static string LastSeen => Volatile.Read(ref _lastSeen);

    /// <summary>Relê o que há por perto (o Principal chama de tempos em tempos, na versão com IA).</summary>
    public static async Task LookAroundAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (ctx.Session.Capabilities.Has(CapabilityNames.WorldObjects))
        {
            Volatile.Write(ref _lastSeen, Nearby((await AroundAsync(ctx, ct)).Where(o => o.DistanceM <= 16)));
        }
    }

    /// <summary>Os objetos em volta do dono (vazio se o jogo não lista ou recusou).</summary>
    public static async Task<IReadOnlyList<WorldObject>> AroundAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldObjects))
        {
            return [];
        }

        try
        {
            return (await ctx.Session.World.GetObjectsAsync(radiusM: SearchRadius, limit: 128, ct: ct)).Objects;
        }
        catch (ModBridgeException ex) when (ex is not ModBridgeUnavailableException)
        {
            ctx.Log.Debug($"não deu para listar os objetos: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// O pedido inteiro: acha o objeto, usa (o interact do jogo) e devolve a frase do que ACONTECEU. <paramref name="verb"/>
    /// = abrir, fechar, pegar, minerar, revistar ou usar; <paramref name="what"/> = a palavra do dono ou um id (vazio = o
    /// que estiver à frente dela).
    /// </summary>
    public static async Task<ActResult> UseAsync(ScriptContext ctx, string id, string? what, string verb, CancellationToken ct)
    {
        if (!SkyrimActs.CanInteract(ctx))
        {
            return new(false, "Aqui eu não sei usar portas nem baús.", "unsupported");
        }

        var lists = ctx.Session.Capabilities.Has(CapabilityNames.WorldObjects);
        var target = SkyrimActs.Blank(what);
        if (!lists)
        {
            // O jogo não lista: só um id de verdade, ou o que estiver à frente.
            return await SkyrimActs.InteractAsync(ctx, id, target is not null && LooksLikeId(target) ? target : null, null, ct);
        }

        var around = await AroundAsync(ctx, ct);
        if (target is null)
        {
            var front = await SkyrimActs.InteractAsync(ctx, id, null, null, ct);
            return front.Reason == "not_found" ? front with { Line = $"Não achei nada bem na minha frente. {Nearby(around)}" } : front;
        }

        var pick = Pick(around, target);
        if (pick.Object is not { } found)
        {
            // Um id que a lista não traz (alguém, um corpo): o jogo diz se existe.
            return LooksLikeId(target)
                ? await SkyrimActs.InteractAsync(ctx, id, target, null, ct)
                : new(false, pick.Missing!, "not_found");
        }

        var name = Capital(pick.Label);
        if ((verb == "abrir" && found.State == "open") || (verb == "fechar" && found.State == "closed"))
        {
            return new(true, $"{name} já está {(verb == "abrir" ? "abert" : "fechad")}{(pick.Label.StartsWith("a ", StringComparison.Ordinal) ? "a" : "o")}.", null, found.Kind, found.State, found.Id);
        }

        var result = await SkyrimActs.InteractAsync(ctx, id, found.Id, null, ct);
        ctx.Log.Info($"{verb} \"{target}\" → {found.Id} ({found.Name}, {found.DistanceM:0.#} m): {(result.Success ? $"ok {result.State}" : result.Reason)}.");
        return result with { Line = result.Success ? DoneLine(verb, pick.Label, result) : $"Não consegui {verb} {pick.Label}: {SkyrimActs.ReasonText(result.Reason)}." };
    }

    /// <summary>A frase do que aconteceu com o objeto: pelo estado que o JOGO informou, não pelo verbo pedido.</summary>
    public static string DoneLine(string verb, string label, ActResult result)
    {
        var on = label.StartsWith("a ", StringComparison.Ordinal) ? $"na {label[2..]}" : label.StartsWith("o ", StringComparison.Ordinal) ? $"no {label[2..]}" : $"em {label}";
        var line = (verb, result.State) switch
        {
            ("fechar", "open") or ("abrir" or "usar", "open") => $"Abri {label}.",
            ("abrir", "closed") when result.Kind == ObjectKinds.Container => $"Abri {label} e já fechei.",
            ("fechar" or "abrir" or "usar", "closed") => $"Fechei {label}.",
            (_, "on" or "off") => $"Mexi {on}.",
            ("abrir", _) => $"Abri {label}.",
            ("fechar", _) => $"Fechei {label}.",
            ("pegar", _) => $"Peguei {label}.",
            ("minerar", _) => $"Minerei {label}.",
            ("revistar", _) => $"Revistei {label}.",
            _ => $"Usei {label}.",
        };
        if (result.Items is not { Count: > 0 } items || verb == "pegar")
        {
            return line;
        }

        // O Skyrim manda a forma ("Skyrim.esm|0x00000F x3"), que não é nome para falar.
        return items.Any(i => i.Contains('|'))
            ? $"{line} Peguei o que tinha ({items.Count} {(items.Count == 1 ? "coisa" : "coisas")})."
            : $"{line} Peguei: {string.Join(", ", items.Select(PartnerGear.ItemName))}.";
    }

    /// <summary>Tem cara de id do jogo ("0xFF000843", "block:1,2,3", "mock:chest"), não de palavra?</summary>
    public static bool LooksLikeId(string text) =>
        !text.Contains(' ') && (text.Contains(':') || text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.Any(char.IsDigit));

    // ------------------------------------------------------------------ ajudantes

    // "o barril aqui perto, por favor" → barril.
    private static List<string> Words(string? what)
    {
        var plain = " " + System.Text.RegularExpressions.Regex.Replace(PartnerGear.Plain(what), "[^a-z0-9-]+", " ").Trim();
        for (var before = string.Empty; before != plain;)
        {
            before = plain;
            plain = Whereabouts.Replace(plain, string.Empty);
        }

        var words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && Articles.Contains(words[0]))
        {
            words.RemoveAt(0);
        }

        return words;
    }

    private static Thing? ThingFor(string word) => Things.FirstOrDefault(t => t.Words.Contains(word));

    private static bool Fits(WorldObject o, Thing thing)
    {
        if (o.Kind != thing.Kind)
        {
            return false;
        }

        var name = NameOf(o);
        return thing.Names.Any(n => HasWord(name, n))
               || (thing.General && !Things.Any(t => t != thing && t.Kind == o.Kind && t.Names.Any(n => HasWord(name, n))));
    }

    // O nome que o jogo mostra mais o tipo do bloco ("minecraft:barrel" → barrel). A forma do Skyrim ("Skyrim.esm|0x...") não diz nada.
    private static string NameOf(WorldObject o) =>
        PartnerGear.Plain(o.Base.Contains('|') ? o.Name : $"{o.Name} {o.Base}").Replace('_', ' ').Replace(':', ' ').Replace('/', ' ');

    private static bool HasWord(string text, string word) => $" {text} ".Contains($" {word} ", StringComparison.Ordinal);

    private static string LabelOf(WorldObject o) => Things.FirstOrDefault(t => Fits(o, t)) is { } t ? $"{t.Article} {ShortName(o)}" : $"\"{o.Name}\"";

    private static string ShortName(WorldObject o)
    {
        var thing = Things.FirstOrDefault(t => Fits(o, t));
        var name = o.Name.Trim();
        // A porta com o nome do lugar aonde leva fica com o nome ("porta The Bannered Mare").
        return thing is null || name.Length == 0
            ? name.Length > 0 ? name : thing?.Words[0] ?? "um objeto"
            : thing.Names.Any(n => HasWord(PartnerGear.Plain(name), n)) || thing.Names.Length == 0 && o.Kind != ObjectKinds.Item
                ? Spoken(thing)
                : o.Kind == ObjectKinds.Door ? $"porta \"{name}\"" : name.ToLowerInvariant();
    }

    // O nome falado, com acento (as palavras da tabela são sem).
    private static string Spoken(Thing thing) => thing.Words[0] switch
    {
        "portao" => "portão", "bau" => "baú", "armario" => "armário", "comoda" => "cômoda", "veio" => "veio de minério", "botao" => "botão",
        var word => word,
    };

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
