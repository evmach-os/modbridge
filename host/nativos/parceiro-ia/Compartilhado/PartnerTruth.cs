// PartnerTruth — a TRAVA da fala: a IA não diz que fez o que não fez. Modelos pequenos respondem "Abri o barril." depois de
// uma ferramenta que falhou, ou sem chamar nenhuma; pedir no prompt não basta. Quem usa: Cerebros/PartnerMind.cs.
//
// Quando uma ação roda, a fala é a do RESULTADO (escrita pelo host, depois do fim). Esta trava cuida do resto — o texto da IA
// num ciclo em que nada foi feito:
// - pediram uma AÇÃO ("voa até a lua") e nada foi chamado: só passa quem diz que não dá ou pergunta; promessa ("Vou voar!"),
//   eco ("abrir o baú agora") e feito inventado viram "não sei fazer isso";
// - pergunta ou conversa: a frase que afirma um feito ("Abri o barril", "Derrubei 5 lobos") só passa se a memória tem aquele
//   feito (os episódios, sem as conversas: o dono ter PEDIDO não é ter feito); senão a frase sai.
// Tudo aqui é texto puro (sem o jogo): testável.

using System.Text.RegularExpressions;

public static class PartnerTruth
{
    /// <summary>A resposta a um pedido de ação que não virou ação nenhuma.</summary>
    public const string CannotLine = "Não fiz nada: isso eu não sei fazer por aqui.";

    /// <summary>No lugar de uma promessa ("Vou procurar carvão agora.") sem nenhuma ação começada.</summary>
    public const string NotStartedLine = "Não comecei nada. Me pede direto, tipo \"abre a porta\" ou \"vem comigo\".";

    /// <summary>A resposta quando perguntam de um feito que a memória não tem.</summary>
    public const string NotDoneLine = "Que eu lembre, não fiz isso.";

    // "abri", "já peguei", "derrubamos": a raiz do verbo é o que se procura na memória.
    private static readonly Regex Deed = new(
        @"\b(?<raiz>abr|acend|venc|constru|destru|vest|consegu|segu|cumpr|recolh|colh|vend|bat|corr|com|beb|reun)(?:i|imos|ei|emos|amos)\b|" // o "ei" também: modelos pequenos dizem "Abrei o barril"
        + @"\b(?<raiz>fech|peg|ach|encontr|cheg|destranc|destranqu|tranqu|apagu|cur|miner|cav|mat|derrub|derrot|elimin|enfrent|lut|us|pux|apert|revist|saque|"
        + @"entregu|jogu|coloqu|cri|mont|forj|fabriqu|cozinh|volt|mud|troqu|vir|quebr|cort|colet|junt|busqu|procur|par|guard|equip|esper|marqu|"
        + @"consert|plant|lev|salv|ativ|acion|arrum|prepar|desbloque|termin|acab|and|explor|visit|ajud|proteg|atac|ataqu|compr|limp|pass|anot)(?:ei|amos)\b|"
        + @"\b(?<raiz>fiz|fizemos|fui|fomos|trouxe|pus|dei|demos)\b",
        RegexOptions.CultureInvariant);

    // Sem verbo na primeira pessoa, mas dizendo que está feito.
    private static readonly Regex Finished = new(
        @"\b(?:pronto|prontinho|feito|resolvido|missao cumprida)\b|"
        + @"\b(?:abriu|fechou|acendeu|apagou|quebrou|destrancou)\b|"
        + @"\b(?:esta|ta|foi|ficou|agora e)(?: agora| bem)? (?:abert|fechad|destrancad|trancad|aces|acend|apagad|puxad|quebrad|feit|pront|construid|resolvid|minerad|entregue)",
        RegexOptions.CultureInvariant);

    // "Vou procurar carvão agora.": com nada começado, é mentira também. "Vou fugir se você morrer" é conversa.
    private static readonly Regex Promise = new(
        @"^(?:(?:ok|certo|claro|sim|ta|beleza|entendido|eu|ja|pode deixar)[ ,]+)*(?:vou|irei|estou indo|to indo) (?:la )?(?:procurar|buscar|pegar|minerar|cavar|abrir|fechar|fazer|"
        + @"construir|matar|atacar|trazer|juntar|coletar|fabricar|colocar|entregar|dar|destrancar|acender|curar|usar|montar|criar|para|pra|ate|te seguir|seguir|mudar|trocar|vir|ir|logo|ja|agora|correndo)\b|"
        + @"^(?:(?:ok|certo|claro|sim|eu|ja) )*(?:(?:estou|to) )?(?:indo|chegando|a caminho)\b",
        RegexOptions.CultureInvariant);

    // "Não vi nada lá dentro.": também diz que foi olhar.
    private static readonly Regex Looked = new(@"\b(?:vi|olhei|achei|encontrei|procurei|conferi|havia|tinha)\b", RegexOptions.CultureInvariant);

    private static readonly Regex ToolCall = new(@"[`*]*\b\p{L}+(?:_\p{L}+)+\b\s*(?:\([^)]*\))?[`*]*|\b\p{L}+\(\s*\p{L}+\s*[:=][^)]*\)", RegexOptions.CultureInvariant);

    private static readonly Regex Someday = new(@"\b(?:se|quando|amanha|depois|mais tarde)\b", RegexOptions.CultureInvariant);

    private static readonly Regex Denial = new(
        @"\b(?:nao|nunca|nem|jamais|nenhum|nenhuma|nada|sem|impossivel|falta|preciso|dificil|incapaz|ainda nao)\b", RegexOptions.CultureInvariant);

    private static readonly Regex Politeness = new(
        @"^(?:(?:oi|ei|ola|olha|ai|entao|agora|por favor|voce|vc|tu|pode|poderia|consegue|da pra|da para|quero que|preciso que|vai la e|vai la|me|se|te)\s+)+",
        RegexOptions.CultureInvariant);

    private static readonly Regex AskedDeed = new(
        @"\b(?:voce|vc|tu)(?: ja| nao)? (?<raiz>[a-z]{2,}?)(?:ou|eu|iu)\b", RegexOptions.CultureInvariant);

    // O começo de um pedido de ação no mundo (conversar — conta, fala, canta — não é).
    private static readonly HashSet<string> Imperatives = new(StringComparer.Ordinal)
    {
        "abre", "abra", "abrir", "fecha", "feche", "fechar", "pega", "pegue", "pegar", "traz", "traga", "trazer", "leva", "leve", "levar", "vai", "va", "volta", "volte",
        "vem", "venha", "sobe", "suba", "desce", "desca", "corre", "corra", "anda", "ande", "voa", "voe", "voar", "pula", "pule", "senta", "sente", "levanta",
        "deita", "faz", "faca", "fazer", "fabrica", "fabrique", "cria", "crie", "criar", "constroi", "construa", "construir", "monta", "monte", "montar", "cozinha",
        "cozinhe", "planta", "plante", "colhe", "mata", "mate", "matar", "ataca", "ataque", "atacar", "luta", "lute", "defende", "defenda", "protege", "proteja",
        "cura", "cure", "curar", "salva", "usa", "use", "usar", "acende", "acenda", "acender", "apaga", "apague", "puxa", "puxe", "empurra", "empurre", "aperta",
        "aperte", "aciona", "destranca", "destranque", "destrancar", "tranca", "tranque", "quebra", "quebre", "quebrar", "cava", "cave", "cavar", "minera", "minere",
        "minerar", "corta", "corte", "cortar", "junta", "junte", "procura", "procure", "procurar", "busca", "busque", "buscar", "acha", "ache", "encontra", "encontre",
        "coloca", "coloque", "colocar", "poe", "ponha", "bota", "bote", "tira", "tire", "joga", "jogue", "da", "entrega", "entregue", "passa", "passe", "guarda", "guarde",
        "troca", "troque", "trocar", "muda", "mude", "mudar", "vira", "vire", "veste", "vista", "equipa", "equipe", "segura", "segure", "solta", "larga", "para", "pare",
        "espera", "espere", "fica", "fique", "segue", "siga", "acampa", "vigia", "vigie", "saqueia", "revista", "reviste", "rouba", "roube", "compra", "compre",
        "vende", "venda", "explora", "explore", "invoca", "conjura", "lanca", "lance", "atira", "atire", "come", "bebe", "pinta", "pinte", "conserta", "conserte",
        "arruma", "arrume", "limpa", "limpe", "teleporta", "chama", "derrota", "derrote", "enfrenta", "enfrente", "coleta", "colete", "recolhe",
    };

    /// <summary>
    /// A mensagem CONTA algo em vez de pedir ("ela me disse \"abre a porta\"", "eu vou pra casa dormir")? Aí nenhuma
    /// ferramenta de ação roda, mesmo que a IA chame.
    /// </summary>
    public static bool IsReported(string? message) =>
        message is not null
        && (Regex.IsMatch(message, "[\"“”«»]")
            || Regex.IsMatch(Plain(message), @"^eu (?:ja )?(?:vou|fui|abri|fechei|fiz|peguei|achei|matei|estava|tava)\b")
            || Regex.IsMatch(Plain(message), @"^(?:(?:e|mas|ai|ontem|hoje|entao) )*(?:ele|ela|eles|elas|alguem|(?:o|a|os|as) (?:meu|minha|meus|minhas) \w+|(?:meu|minha) \w+) (?!me ajuda)\w+"));

    /// <summary>A mensagem pede uma ação no mundo ("voa até a lua", "você pode fechar a porta?")? Pergunta e conversa, não.</summary>
    public static bool AsksForAction(string? message, string partnerName) =>
        Regex.Split(message ?? string.Empty, "(?<=[.!?…])\\s+").Any(s => SentenceAsks(s, partnerName));

    private static bool SentenceAsks(string sentence, string partnerName)
    {
        var plain = Plain(sentence);
        var name = Plain(partnerName);
        if (name.Length > 0)
        {
            plain = Regex.Replace(plain, $@"^(?:(?:oi|ei|o|ola) )?{Regex.Escape(name)}\b\s*|\s*\b{Regex.Escape(name)}$", string.Empty);
        }

        var bare = Politeness.Replace(plain, string.Empty);
        if (Regex.IsMatch(plain, @"^(?:nao|nem|nunca)\b|^(?:para|pare) (?:de|com|onde|que|quem)\b"))
        {
            return false;
        }

        // "pode me acompanhar até a cidade?": depois da cortesia, qualquer infinitivo é um pedido.
        var first = bare.Split(' ')[0];
        return Imperatives.Contains(first)
               || (Regex.IsMatch(plain, @"^(?:\w+ )*?(?:pode|poderia|consegue|da pra|da para)\b") && Regex.IsMatch(first, "^[a-z]{2,}[aei]r$"));
    }

    /// <summary>A frase afirma um feito dele ("Abri o barril.", "Pronto.")? A negação ("não abri") não conta.</summary>
    public static bool ClaimsDeed(string sentence)
    {
        var plain = Plain(sentence);
        return Deed.Matches(plain).Any(m => !Denied(plain, m.Index)) || (Finished.Match(plain) is { Success: true } f && !Denied(plain, f.Index));
    }

    /// <summary>
    /// O que ele pode dizer num ciclo em que NADA foi feito. <paramref name="deeds"/> = os feitos lembrados (uma linha por
    /// feito, sem as conversas). Devolve <paramref name="line"/>, a parte dela que se sustenta, ou uma frase honesta.
    /// </summary>
    public static string Guard(string line, string? message, string partnerName, IReadOnlyCollection<string> deeds)
    {
        // O modelo pequeno às vezes ESCREVE a ferramenta em vez de chamá-la ("Mudar_modo(modo: seguir)"): nada foi feito, e o
        // nome dela não se fala.
        var spoken = ToolCall.Replace(line, string.Empty).Trim();
        if (spoken.Length != line.Trim().Length)
        {
            if (spoken.Trim(' ', '.', ',', ':', ';', '!', '-').Length == 0)
            {
                return CannotLine;
            }

            line = spoken;
        }

        if (AsksForAction(message, partnerName))
        {
            var refuses = line.Contains('?') || Denial.IsMatch(Plain(line));
            return refuses && !Sentences(line).Any(s => ClaimsDeed(s) || Promise.IsMatch(Plain(s)) || Looked.IsMatch(Plain(s))) ? line : CannotLine;
        }

        var plainDeeds = deeds.Select(Plain).ToList();
        var asked = message?.Contains('?') == true ? AskedDeed.Match(Plain(message)) : Match.Empty;
        var about = asked.Success ? Things(Plain(message)[(asked.Index + asked.Length)..]) : []; // de que ele perguntou: "o barril"
        if (asked.Success && Regex.IsMatch(Plain(line), "^(?:sim|claro|com certeza|aham|ja)\\b") && !Supports(plainDeeds, asked.Groups["raiz"].Value, about))
        {
            return NotDoneLine; // "você abriu o barril?" — "Sim!" sem nada na memória
        }

        var sentences = Sentences(line).ToList();
        var kept = sentences.Where(s => !Unsupported(s, plainDeeds, about)).ToList();
        if (kept.Any(s => Promise.IsMatch(Plain(s)) && !Someday.IsMatch(Plain(s))))
        {
            return NotStartedLine;
        }

        return kept.Count == sentences.Count ? line
            : kept.Count > 0 && !asked.Success ? string.Join(' ', kept)
            : message?.Contains('?') == true ? NotDoneLine
            : "Entendi.";
    }

    // Afirma um feito que nenhuma lembrança sustenta: o verbo e ao menos uma das coisas citadas têm de estar no mesmo feito,
    // e um número citado, em algum.
    private static bool Unsupported(string sentence, IReadOnlyList<string> deeds, IReadOnlyList<string> about)
    {
        var plain = Plain(sentence);
        var claims = Deed.Matches(plain).ToList();
        for (var i = 0; i < claims.Count; i++)
        {
            var m = claims[i];
            if (Denied(plain, m.Index))
            {
                continue;
            }

            // As coisas citadas até o próximo verbo; "Abri sim!" responde sobre o que ele perguntou.
            var things = Things(plain[(m.Index + m.Length)..(i + 1 < claims.Count ? claims[i + 1].Index : plain.Length)]);
            var supported = (!plain.Contains("ontem", StringComparison.Ordinal) || deeds.Any(d => d.Contains("ontem", StringComparison.Ordinal))) && Supports(deeds, m.Groups["raiz"].Value, things.Count == 0 ? about : things);
            var numbers = Regex.Matches(plain, @"\b\d+\b").Select(n => n.Value).ToList();
            if (!supported || numbers.Any(n => !deeds.Any(d => Regex.IsMatch(d, $@"\b{n}\b"))))
            {
                return true;
            }
        }

        return Regex.IsMatch(plain, @"^(?:pronto|prontinho|feito)\b");
    }

    private static bool Supports(IReadOnlyList<string> deeds, string root, IReadOnlyList<string> things) =>
        deeds.Any(d => HasRoot(d, root) && (things.Count == 0 || things.Any(t => d.Contains(t[..Math.Min(t.Length, 5)], StringComparison.Ordinal))));

    private static List<string> Things(string plain) =>
        plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2 && !Common.Contains(w)).ToList();

    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "sim", "nao", "uma", "uns", "dos", "das", "nos", "nas", "por", "pra", "com", "que", "ele", "ela", "meu", "seu", "sua", "ali", "ate", "bem", "voce", "para", "isso", "aqui", "hoje", "ontem", "muito", "tudo", "agora", "minha", "nosso", "nossa", "como", "mais", "depois", "quando", "junto", "juntos", "juntas",
    };

    private static bool HasRoot(string deed, string root) =>
        Regex.IsMatch(deed, $@"\b{Regex.Escape(root.Length > 4 ? root[..4] : root)}");

    // "não abri", "ainda não achei", "nem peguei": até três palavras antes.
    private static bool Denied(string plain, int at) =>
        Regex.IsMatch(plain[..at], @"\b(?:nao|nunca|nem|sem|jamais)(?: \w+){0,2} ?$");

    private static IEnumerable<string> Sentences(string line) =>
        Regex.Split(line.Trim(), @"(?<=[.!?…])\s+").Where(s => s.Length > 0);

    private static string Plain(string? text) =>
        Regex.Replace(Regex.Replace(PartnerGear.Plain(text), "[^a-z0-9 -]+", " "), @"\s+", " ").Trim();
}
