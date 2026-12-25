// PartnerIntents — o RECONHECEDOR DE ORDENS: as ordens comuns do dono no chat, em português, entendidas sem IA.
//
// Por quê: os modelos pequenos (o gemma-4-E2B do perfil "visao") às vezes só PROMETEM. "Parceiro, vai pra casa e me
// espera lá" → "Vou pra casa agora mesmo, não se preocupe." — e nenhuma ferramenta chamada: ele fica parado. O cérebro
// (Cerebros/PartnerMind.cs) marca quando uma ferramenta de AÇÃO roda no ciclo; no ActAsync, se a mensagem era do dono,
// nenhuma rodou e a frase é uma das ordens abaixo, ele cumpre a ordem pela MESMA rotina da ferramenta e registra no log
// ("a IA não chamou a ferramenta; executei a ordem reconhecida: ir_para_lugar(lugar: casa) → ok: indo até "casa"").
// A fala é a da IA, se combinar com o que aconteceu; senão uma confirmação curta ("Indo pra casa!") ou o motivo de não
// ter dado ("Não deu: não há lugar "casa" marcado neste mundo..."). Sem o motor (Fallback), vale o mesmo: a ordem é
// cumprida e ele confirma, em vez de responder uma frase pronta. A IA continua sendo o caminho principal — isto só
// cobre a promessa vazia.
//
// CONSERVADOR de propósito — na dúvida, nenhuma ordem (fica tudo com a IA):
// - a mensagem é comparada sem acento e sem maiúsculas ("Vá até a CASA!" = "va ate a casa"), sem o nome dele no
//   começo ou no fim ("Nova, vem comigo", "vem comigo, parceiro"), sem "por favor" e sem palavras de começo que não
//   mudam a ordem ("agora", "então", "ok", "pode"...);
// - a frase tem de COMEÇAR com a ordem, e o que sobra no fim só pode ser enfeite ("agora", "já", "rápido", "e me
//   espera lá"...): "vai pra casa e pega madeira" (duas ordens) não é nenhuma;
// - negação ("não vai pra casa", "nem pensa em me seguir") = nenhuma ordem;
// - lugar: só um lugar marcado neste mundo (ou "casa"); jogador: só um nome que ele já viu na lista de jogadores; item
//   e alvo de mineração: só os apelidos da tabela (Compartilhado/PartnerGear.cs: IsKnownItem, IsMineAlias), no
//   singular ou no plural ("madeira"/"madeiras", "tronco"/"troncos", "pedra"/"pedras", "ferro"/"ferros",
//   "carvão"/"carvões" — PartnerGear.Forms); a quantidade em dígitos ou por extenso ("6", "seis", "vinte e cinco",
//   "meia dúzia" — PartnerGear.WithDigits);
// - nome novo: as formas claras ("vou te chamar de Aurora", "seu nome agora é Aurora", "você se chama Aurora") com até
//   duas palavras; as ambíguas ("seu nome é Aurora", "agora você é Aurora") só com cara de nome — escrito com
//   maiúscula ou da lista de nomes — e nunca numa pergunta ("seu nome é Nova?") nem com adjetivo ("seu nome é lindo").
//
// | O dono diz                                                       | Vira                                          |
// | ---------------------------------------------------------------- | --------------------------------------------- |
// | "vai/vá/volta/corre/vamos pra/para/até (a) casa"                 | ir_para_lugar(lugar: casa)                    |
// | "me segue", "vem comigo", "vem cá", "segue", "bora"              | mudar_modo(modo: seguir)                      |
// | "fica aí", "espera", "me espera aqui", "para aí", "fique"        | mudar_modo(modo: ficar)                       |
// | "coleta", "recolhe", "pega os itens do chão", "cata as coisas"   | mudar_modo(modo: coletar)                     |
// | "me dá os itens", "entrega tudo", "me passa o que você pegou"    | entregar_itens() — a mochila toda, a quem pediu |
// | "me dá 1 pão", "me passa a picareta", "joga o ferro pra mim"     | entregar_itens(item: pao, quantidade: 1)      |
// | "dá os itens pra Ana", "entrega 2 pães pro Pedro"                | entregar_itens(para: Ana, ...)                |
// | "minera 5 de ferro", "pega 3 pedras", "busca madeira pra mim"    | minerar(alvo: ferro, quantidade: 5)           |
// | "pega 6 madeiras", "junta seis troncos", "coleta 10 pedras"      | minerar(alvo: madeiras, quantidade: 6)        |
// | "usa a espada", "equipa a picareta de ferro", "segura o escudo"  | equipar(item: espada)                         |
// | "vou te chamar de Aurora", "seu nome é Aurora"                   | mudar_nome(nome: Aurora)                      |
// | "o que você tem?", "inventário"                                  | só fala: "Estou com: ..." (se a IA não disse nada) |

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>Os tipos de ordem que o reconhecedor entende (cada um é uma ferramenta do cérebro).</summary>
public enum PartnerIntentKind
{
    /// <summary>ir_para_lugar.</summary>
    GoTo,

    /// <summary>mudar_modo (seguir, ficar ou coletar).</summary>
    Mode,

    /// <summary>entregar_itens.</summary>
    Deliver,

    /// <summary>minerar.</summary>
    Mine,

    /// <summary>equipar.</summary>
    Equip,

    /// <summary>mudar_nome.</summary>
    Rename,

    /// <summary>"o que você tem?" — só fala (inventario_parceiro).</summary>
    Inventory,
}

/// <summary>Uma ordem reconhecida: o tipo e os argumentos da ferramenta equivalente.</summary>
/// <param name="Kind">Que ordem.</param>
/// <param name="Place">ir_para_lugar: o lugar (como está na memória).</param>
/// <param name="Mode">mudar_modo: seguir, ficar ou coletar.</param>
/// <param name="To">entregar_itens: o jogador (nulo = quem pediu).</param>
/// <param name="Item">entregar_itens/equipar: o item (nulo = a mochila toda).</param>
/// <param name="Count">entregar_itens/minerar: quantos (nulo = a pilha toda / 1 bloco).</param>
/// <param name="Target">minerar: o apelido do alvo (ferro, pedra...).</param>
/// <param name="Name">mudar_nome: o nome novo, como o dono escreveu.</param>
public sealed record PartnerIntent(
    PartnerIntentKind Kind,
    string? Place = null,
    string? Mode = null,
    string? To = null,
    string? Item = null,
    int? Count = null,
    string? Target = null,
    string? Name = null)
{
    /// <summary>A ordem como a chamada da ferramenta, para o log: "ir_para_lugar(lugar: casa)".</summary>
    public string Describe() => Kind switch
    {
        PartnerIntentKind.GoTo => $"ir_para_lugar(lugar: {Place})",
        PartnerIntentKind.Mode => $"mudar_modo(modo: {Mode})",
        PartnerIntentKind.Deliver => $"entregar_itens({Arguments(("para", To), ("item", Item), ("quantidade", Count?.ToString(CultureInfo.InvariantCulture)))})",
        PartnerIntentKind.Mine => $"minerar(alvo: {Target}, quantidade: {(Count ?? 1).ToString(CultureInfo.InvariantCulture)})",
        PartnerIntentKind.Equip => $"equipar(item: {Item})",
        PartnerIntentKind.Rename => $"mudar_nome(nome: {Name})",
        _ => "inventario_parceiro()",
    };

    private static string Arguments(params (string Key, string? Value)[] args) =>
        string.Join(", ", args.Where(a => !string.IsNullOrEmpty(a.Value)).Select(a => $"{a.Key}: {a.Value}"));
}

public static class PartnerIntents
{
    /// <summary>Mensagens mais compridas que isto (em palavras) não são uma ordem simples: ficam com a IA.</summary>
    private const int MaxWords = 16;

    // Enfeites que podem sobrar no FIM de uma ordem sem mudar o sentido ("vai pra casa e me espera lá", "vem comigo agora").
    private static readonly HashSet<string> Tail = Set(
        "agora", "mesmo", "ja", "rapido", "logo", "depressa", "correndo", "la", "ai", "aqui", "ali", "e", "me", "espera",
        "espere", "aguarda", "aguarde", "fica", "fique", "entao", "ta", "tah", "ok", "bom", "de", "novo", "um", "pouco",
        "parado", "sempre", "beleza", "blz", "viu", "certo", "valeu", "vlw", "obrigado", "obrigada", "pra", "para", "mim");

    // Palavras de COMEÇO que não mudam a ordem ("agora vem comigo", "ok, fica aí", "pode ir pra casa").
    private static readonly HashSet<string> Leading = Set(
        "agora", "entao", "ok", "okay", "beleza", "blz", "bom", "certo", "ta", "tah", "opa", "olha", "e", "ai", "ei", "oi",
        "pode", "poderia", "consegue");

    // Chamamentos antes do nome ("ô Nova", "ei parceiro").
    private static readonly HashSet<string> Hails = Set("ei", "oi", "o", "ow", "ou", "hey", "psiu", "e", "ola", "opa");

    private static readonly HashSet<string> Negations = Set("nao", "naum", "nem", "nunca", "jamais");

    // ------------------------------------------------------------------ ir a um lugar

    private static readonly HashSet<string> GoVerbs = Set(
        "vai", "va", "ir", "volta", "volte", "voltar", "corre", "corra", "correr", "vamos", "vamo", "bora", "vem", "venha",
        "vir", "anda", "ande", "andar", "segue", "siga", "seguir", "retorna", "retorne", "retornar");

    private static readonly HashSet<string> Towards = Set("pra", "para", "pro", "ate", "a", "ao");

    private static readonly HashSet<string> PlaceArticles = Set("a", "o", "na", "no", "nossa", "nosso", "minha", "meu", "sua", "seu", "tua", "teu");

    // ------------------------------------------------------------------ modos

    private static readonly string[][] FollowOrders =
    [
        ["me", "segue"], ["me", "siga"], ["me", "seguir"], ["segue", "me"], ["siga", "me"], ["me", "acompanha"],
        ["me", "acompanhe"], ["vem", "comigo"], ["venha", "comigo"], ["vir", "comigo"], ["anda", "comigo"],
        ["ande", "comigo"], ["fica", "comigo"], ["fique", "comigo"], ["cola", "em", "mim"], ["cola", "comigo"],
        ["vem", "ca"], ["venha", "ca"], ["vem", "aqui"], ["venha", "aqui"], ["volta", "aqui"], ["volte", "aqui"],
        ["segue"], ["siga"], ["seguir"], ["vem"], ["venha"], ["vamos"], ["vamo"], ["bora"],
    ];

    private static readonly HashSet<string> StayVerbs = Set(
        "fica", "fique", "ficar", "espera", "espere", "esperar", "aguarda", "aguarde", "aguardar", "para", "pare", "parar");

    private static readonly HashSet<string> StayWords = Set(
        "ai", "aqui", "ali", "la", "parado", "parada", "quieto", "quieta", "onde", "esta", "voce", "tu", "de", "boa", "mesmo");

    private static readonly HashSet<string> CollectVerbs = Set(
        "coleta", "colete", "coletar", "recolhe", "recolha", "recolher", "cata", "cate", "catar", "junta", "junte", "juntar",
        "pega", "pegue", "pegar");

    // Estes sozinhos já são "coletar"; "pega" e "junta" precisam do que pegar ("pega os itens do chão").
    private static readonly HashSet<string> CollectAlone = Set("coleta", "colete", "coletar", "recolhe", "recolha", "recolher", "cata", "cate", "catar");

    private static readonly HashSet<string> GroundThings = Set("itens", "item", "coisas", "coisa", "drops", "tralha", "tralhas", "tranqueira", "tudo", "chao");

    private static readonly HashSet<string> GroundWords = Set(
        "itens", "item", "coisas", "coisa", "drops", "tralha", "tralhas", "tranqueira", "tudo", "chao", "os", "as", "o", "a",
        "todos", "todas", "que", "tiver", "estiver", "tem", "cair", "caiu", "do", "no", "pelo", "por", "perto");

    // ------------------------------------------------------------------ entregar

    private static readonly HashSet<string> GiveVerbs = Set(
        "da", "de", "dar", "entrega", "entregue", "entregar", "passa", "passe", "passar", "joga", "jogue", "jogar", "manda",
        "mande", "mandar", "devolve", "devolva", "devolver");

    private static readonly HashSet<string> ToWords = Set("pra", "para", "pro", "pros", "pras", "a", "ao", "aos");

    private static readonly HashSet<string> EverythingThings = Set("itens", "item", "coisas", "tudo", "drops", "mochila");

    private static readonly HashSet<string> EverythingVerbs = Set(
        "tem", "pegou", "minerou", "carrega", "coletou", "juntou", "achou", "guardou", "conseguiu", "ganhou", "carregando");

    private static readonly HashSet<string> EverythingWords = Set(
        "os", "as", "o", "a", "todos", "todas", "toda", "todo", "que", "oque", "q", "voce", "vc", "tu", "ai", "na", "sua",
        "tua", "seus", "suas", "teus", "tuas", "esses", "essas", "estes", "estas", "de", "da", "do", "ta", "esta");

    // ------------------------------------------------------------------ equipar e minerar

    private static readonly HashSet<string> EquipVerbs = Set(
        "usa", "use", "usar", "equipa", "equipe", "equipar", "segura", "segure", "segurar", "pega", "pegue", "pegar",
        "empunha", "empunhe", "empunhar", "veste", "vista", "vestir", "poe", "ponha", "coloca", "coloque", "colocar", "bota",
        "bote", "botar", "troca", "troque", "trocar");

    private static readonly HashSet<string> Gear = Set(
        "espada", "picareta", "machado", "pa", "enxada", "escudo", "arma", "arco", "besta", "tridente", "capacete",
        "peitoral", "calca", "calcas", "bota", "botas");

    private static readonly HashSet<string> GearLead = Set("a", "o", "as", "os", "sua", "seu", "tua", "teu", "uma", "um", "essa", "esse", "melhor", "pra", "para", "pela", "pelo");

    private static readonly HashSet<string> GearTail = Set("na", "no", "mao", "principal", "corpo");

    private static readonly HashSet<string> MineVerbs = Set(
        "minera", "minere", "minerar", "pega", "pegue", "pegar", "busca", "busque", "buscar", "procura", "procure",
        "procurar", "extrai", "extraia", "extrair", "cava", "cave", "cavar", "quebra", "quebre", "quebrar", "corta", "corte",
        "cortar", "coleta", "colete", "coletar", "cata", "cate", "catar", "junta", "junte", "juntar", "tira", "tire", "tirar",
        "arruma", "arrume", "arrumar", "arranja", "arranje", "arranjar");

    private static readonly HashSet<string> Vague = Set(
        "uns", "umas", "alguns", "algumas", "mais", "bastante", "muito", "muita", "muitos", "muitas", "pouco", "pouca");

    private static readonly string[] BlockWords = ["minerio de ", "minerios de ", "bloco de ", "blocos de ", "pedaco de ", "pedacos de "];

    // ------------------------------------------------------------------ inventário e nome

    private static readonly Regex InventoryQuestion = new(
        @"^(?:(?:me )?(?:mostra|mostre|diz|diga|fala|fale) )?(?:o |oque )?(?:que|q|oque) (?:(?:voce|vc|tu|ce) )?"
        + @"(?:tem|carrega|leva|guardou|pegou|minerou|coletou|ta carregando|esta carregando|ta levando|tem guardado)"
        + @"(?: (?:ai|agora|ainda|contigo|com voce|na mochila|na sua mochila|no inventario|no seu inventario|de bom))*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex InventoryShow = new(
        @"^(?:(?:me )?(?:mostra|mostre|ve|veja|abre|abra|olha|olhe) )?(?:o |seu |teu |sua |tua )?(?:inventario|mochila)$",
        RegexOptions.CultureInvariant);

    // "forte": formas que só podem ser um nome novo. "nomeE" ("seu nome é X") e "voceE" ("agora você é X") são ambíguas:
    // só valem com cara de nome (e "você é X" só com "agora").
    private static readonly Regex RenameOrder = new(
        @"^(?<agora>(?:a partir de )?agora |de agora em diante )?(?:entao )?(?:"
        + @"(?<forte>(?:o )?(?:seu|teu) nome (?:agora )?(?:vai ser|sera|passa a ser|fica sendo|fica)"
        + @"|(?:o )?(?:seu|teu) nome agora (?:e|eh)"
        + @"|(?:eu )?vou (?:te chamar|chamar voce|chamar vc|chamar tu) de"
        + @"|(?:eu )?(?:quero )?te chamar de|te chamo de"
        + @"|(?:voce|vc|tu) (?:agora )?(?:se chama|vai se chamar|passa a se chamar|vai chamar))"
        + @"|(?<nomeE>(?:o )?(?:seu|teu) nome (?:e|eh))"
        + @"|(?<voceE>(?:voce|vc|tu) (?<agora2>agora )?(?:e|eh))"
        + @") (?<nome>.+)$",
        RegexOptions.CultureInvariant);

    // Palavras que não são nome ("seu nome é lindo", "agora você é meu parceiro", "vou te chamar de volta").
    private static readonly HashSet<string> NotNames = Set(
        "volta", "novo", "novamente", "depois", "amanha", "hoje", "noite", "tarde", "manha", "quando", "vez", "la", "aqui", "ai",
        "o", "a", "os", "as", "um", "uma", "meu", "minha", "seu", "sua", "nosso", "nossa", "de", "do", "da", "que", "qual",
        "como", "isso", "esse", "essa", "este", "esta", "muito", "mais", "bem", "mal", "legal", "lindo", "linda", "bonito",
        "bonita", "feio", "feia", "estranho", "estranha", "esquisito", "esquisita", "engracado", "engracada", "otimo", "otima",
        "ruim", "top", "show", "demais", "chato", "chata", "burro", "burra", "perfeito", "perfeita", "fofo", "fofa",
        "diferente", "grande", "pequeno", "parceiro", "parceira", "amigo", "amiga", "voce", "eu", "ele", "ela", "nada",
        "ninguem", "sim", "mesmo", "outro", "outra");

    private static readonly char[] Punctuation = ['.', ',', '!', '?', ';', ':', '"', '\'', '“', '”', '«', '»', '(', ')', '*', '~', '-'];

    /// <summary>
    /// A ordem que a mensagem do dono dá, ou nulo (não é uma ordem clara: fica com a IA). <paramref name="partnerName"/> =
    /// o nome próprio dele (tirado do começo/fim: "Nova, vem comigo"); <paramref name="places"/> = os lugares marcados
    /// neste mundo; <paramref name="players"/> = os nomes dos jogadores conhecidos ("dá os itens pra Ana").
    /// </summary>
    public static PartnerIntent? Recognize(string? message, string partnerName, IEnumerable<string> places, IEnumerable<string> players)
    {
        var original = (message ?? string.Empty).Trim();
        var w = Words(original);
        if (w.Count == 0 || w.Count > MaxWords || original.StartsWith('!'))
        {
            return null;
        }

        StripAddress(w, Words(partnerName));
        StripPolite(w);
        if (w.Count == 0 || w.Any(Negations.Contains))
        {
            return null;
        }

        if (Rename(original, w, partnerName) is { } rename)
        {
            return rename; // antes de tirar o "agora" do começo: "agora você é Aurora" depende dele
        }

        StripLeading(w);
        return Inventory(w) ?? GoTo(w, places) ?? Mode(w) ?? Deliver(w, players) ?? Equip(w) ?? Mine(w);
    }

    /// <summary>O texto em palavras: sem acento, minúsculas, pontuação vira espaço ("Vá até a CASA!" → va, ate, a, casa).</summary>
    public static List<string> Words(string? text)
    {
        var chars = PartnerGear.Plain(text).Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray();
        return new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    // ------------------------------------------------------------------ cada ordem

    // "vai pra casa", "volta até a mina", "vamos pra nossa casa e me espera lá".
    private static PartnerIntent? GoTo(List<string> w, IEnumerable<string> places)
    {
        if (w.Count < 3 || !GoVerbs.Contains(w[0]))
        {
            return null;
        }

        var at = w[1] == "embora" ? 2 : 1;
        if (at >= w.Count || !Towards.Contains(w[at]))
        {
            return null;
        }

        at++;
        var targets = new List<(string Name, List<string> Words)>();
        foreach (var place in places)
        {
            var words = Words(place);
            if (words.Count > 0)
            {
                targets.Add((place, words));
            }
        }

        if (!targets.Any(t => t.Words.Count == 1 && t.Words[0] == "casa"))
        {
            targets.Add(("casa", new List<string> { "casa" })); // não marcada: a rotina responde que não conhece
        }

        targets.Sort((a, b) => b.Words.Count.CompareTo(a.Words.Count)); // "casa da praia" antes de "casa"
        for (var skip = 0; skip <= 2 && at + skip < w.Count; skip++)
        {
            if (skip > 0 && !PlaceArticles.Contains(w[at + skip - 1]))
            {
                break;
            }

            foreach (var (name, words) in targets)
            {
                if (StartsWith(w, at + skip, words) && OnlyTail(w, at + skip + words.Count))
                {
                    return new PartnerIntent(PartnerIntentKind.GoTo, Place: name);
                }
            }
        }

        return null;
    }

    // "me segue" / "fica aí" / "pega os itens do chão".
    private static PartnerIntent? Mode(List<string> w)
    {
        foreach (var order in FollowOrders)
        {
            if (StartsWith(w, 0, order) && OnlyTail(w, order.Length))
            {
                return new PartnerIntent(PartnerIntentKind.Mode, Mode: "seguir");
            }
        }

        var at = w.Count > 1 && w[0] == "me" && (w[1] is "espera" or "espere" or "aguarda" or "aguarde") ? 1 : 0;
        if (StayVerbs.Contains(w[at]) && OnlyTail(w, at + 1, StayWords))
        {
            return new PartnerIntent(PartnerIntentKind.Mode, Mode: "ficar");
        }

        if (CollectVerbs.Contains(w[0])
            && OnlyTail(w, 1, GroundWords)
            && (CollectAlone.Contains(w[0]) || w.Skip(1).Any(GroundThings.Contains)))
        {
            return new PartnerIntent(PartnerIntentKind.Mode, Mode: "coletar");
        }

        return null;
    }

    // "me dá os itens", "me dá 1 pão", "passa pra mim o ferro", "dá os itens pra Ana", "entrega tudo".
    private static PartnerIntent? Deliver(List<string> w, IEnumerable<string> players)
    {
        var at = 0;
        var toAsker = false;
        if (w[0] == "me")
        {
            toAsker = true;
            at = 1;
        }

        if (at >= w.Count || !GiveVerbs.Contains(w[at]))
        {
            return null;
        }

        var rest = w.Skip(at + 1).ToList();

        // Quem recebe logo depois do verbo: "passa pra mim o ferro".
        if (rest.Count >= 2 && ToWords.Contains(rest[0]) && (rest[1] is "mim" or "eu"))
        {
            toAsker = true;
            rest.RemoveRange(0, 2);
        }

        // Quem recebe no fim: "... pra mim", "... pra Ana", "... pro Pedro" (depois, só enfeite).
        string? to = null;
        for (var k = rest.Count - 1; k >= 0; k--)
        {
            if (!ToWords.Contains(rest[k]))
            {
                continue;
            }

            var after = k + 1;
            if (after < rest.Count && (rest[after] is "o" or "a"))
            {
                after++;
            }

            if (after < rest.Count && (rest[after] is "mim" or "eu") && OnlyTail(rest, after + 1))
            {
                toAsker = true;
                rest.RemoveRange(k, rest.Count - k);
                break;
            }

            if (PlayerAt(rest, after, players) is { } player)
            {
                to = player;
                rest.RemoveRange(k, rest.Count - k);
                break;
            }
        }

        TrimTail(rest);
        Digits(rest);
        var everything = rest.Count == 0 ? to is not null : IsEverything(rest); // "entrega pra Ana" = a mochila toda
        if (everything)
        {
            return new PartnerIntent(PartnerIntentKind.Deliver, To: to);
        }

        // Um item: só com quem recebe dito ("me dá", "pra mim", "pra Ana") — "joga o pão" pode ser jogar fora.
        if (rest.Count == 0 || (!toAsker && to is null))
        {
            return null;
        }

        var (what, count) = PartnerGear.SplitCount(string.Join(' ', rest));
        return PartnerGear.IsKnownItem(what) ? new PartnerIntent(PartnerIntentKind.Deliver, To: to, Item: what, Count: count) : null;
    }

    // "usa a espada", "equipa a picareta de ferro", "segura o escudo na mão".
    private static PartnerIntent? Equip(List<string> w)
    {
        if (!EquipVerbs.Contains(w[0]))
        {
            return null;
        }

        var rest = w.Skip(1).ToList();
        TrimTail(rest, GearTail);
        while (rest.Count > 0 && GearLead.Contains(rest[0]))
        {
            rest.RemoveAt(0);
        }

        if (rest.Count == 0 || !Gear.Contains(rest[0]))
        {
            return null;
        }

        var what = string.Join(' ', rest);
        return PartnerGear.IsKnownItem(what) ? new PartnerIntent(PartnerIntentKind.Equip, Item: what) : null;
    }

    // "minera 5 de ferro", "pega 3 pedras", "vai buscar madeira pra mim", "me arruma um pouco de carvão".
    private static PartnerIntent? Mine(List<string> w)
    {
        var at = w[0] == "me" ? 1 : 0;
        if (at < w.Count && (w[at] is "vai" or "va"))
        {
            at++;
        }

        if (at >= w.Count || !MineVerbs.Contains(w[at]))
        {
            return null;
        }

        var rest = w.Skip(at + 1).ToList();
        TrimTail(rest);
        if (rest.Count >= 2 && rest[0] == "um" && rest[1] == "pouco")
        {
            rest.RemoveRange(0, 2); // "um pouco de carvão"
        }

        while (rest.Count > 0 && (Vague.Contains(rest[0]) || rest[0] is "ai" or "la"))
        {
            rest.RemoveAt(0); // "uns 5 de ferro", "mais pedra", "pega aí 3 pedras"
        }

        Digits(rest);
        var (what, count) = PartnerGear.SplitCount(string.Join(' ', rest));
        foreach (var block in BlockWords)
        {
            if (what.StartsWith(block, StringComparison.Ordinal))
            {
                what = what[block.Length..]; // "5 blocos de pedra", "minério de ferro"
                break;
            }
        }

        return PartnerGear.IsMineAlias(what)
            ? new PartnerIntent(PartnerIntentKind.Mine, Target: what, Count: Math.Clamp(count ?? 1, 1, 64))
            : null;
    }

    // "o que você tem?", "o que tem aí na mochila", "mostra o inventário".
    private static PartnerIntent? Inventory(List<string> w)
    {
        var text = string.Join(' ', w);
        return InventoryQuestion.IsMatch(text) || InventoryShow.IsMatch(text) ? new PartnerIntent(PartnerIntentKind.Inventory) : null;
    }

    // "vou te chamar de Aurora", "seu nome agora é Aurora", "você se chama Aurora", "seu nome é Aurora", "agora você é Aurora".
    private static PartnerIntent? Rename(string original, List<string> w, string partnerName)
    {
        if (original.TrimEnd().EndsWith('?'))
        {
            return null; // "você se chama Nova?" é pergunta
        }

        var words = new List<string>(w);
        while (words.Count > 1 && words[0] != "agora" && Leading.Contains(words[0]))
        {
            words.RemoveAt(0); // "ok, vou te chamar de Aurora" (o "agora" fica: "agora você é Aurora" depende dele)
        }

        var m = RenameOrder.Match(string.Join(' ', words));
        if (!m.Success)
        {
            return null;
        }

        // Fraco = ambíguo: "seu nome é Aurora" (sem "agora") e "agora você é Aurora".
        var weak = !m.Groups["forte"].Success && !(m.Groups["nomeE"].Success && m.Groups["agora"].Success);
        if (m.Groups["voceE"].Success && !m.Groups["agora"].Success && !m.Groups["agora2"].Success)
        {
            return null; // "você é legal" não dá nome a ninguém; "agora você é Aurora", sim
        }

        var name = Words(m.Groups["nome"].Value);
        TrimTail(name);
        if (name.Count == 0 || name.Count > (weak ? 1 : 2) || name.Any(NotNames.Contains))
        {
            return null;
        }

        var typed = AsTyped(original, name);
        var joined = string.Join(' ', name);
        var looksLikeName = (typed is not null && char.IsUpper(typed[0])) || PartnerNames.Pool.Any(n => PartnerNames.Same(n, joined));
        if (weak && !looksLikeName)
        {
            return null;
        }

        var chosen = typed is not null && typed.Any(char.IsUpper) ? typed : Capitalize(typed ?? joined);
        if (PartnerNames.Clean(chosen).Name is not { } clean
            || !clean.All(c => char.IsLetter(c) || c is ' ' or '-' or '\'')
            || PartnerNames.Same(clean, partnerName))
        {
            return null; // nome que não vale (ou o mesmo de agora: nada a fazer)
        }

        return new PartnerIntent(PartnerIntentKind.Rename, Name: clean);
    }

    // ------------------------------------------------------------------ ajudantes

    // Tira o nome dele (ou "parceiro") do começo — com um chamamento antes ("ô Nova") — e do fim ("vem comigo, Nova").
    private static void StripAddress(List<string> w, List<string> name)
    {
        string[][] calls = [[.. name], ["parceiro"], ["parceira"]];
        var start = w.Count > 1 && Hails.Contains(w[0]) && calls.Any(c => StartsWith(w, 1, c)) ? 1 : 0;
        foreach (var call in calls)
        {
            if (StartsWith(w, start, call))
            {
                w.RemoveRange(0, start + call.Length);
                break;
            }
        }

        foreach (var call in calls)
        {
            if (StartsWith(w, w.Count - call.Length, call))
            {
                w.RemoveRange(w.Count - call.Length, call.Length);
                break;
            }
        }
    }

    // "por favor", "pfv"... em qualquer lugar.
    private static void StripPolite(List<string> w)
    {
        for (var i = w.Count - 1; i >= 0; i--)
        {
            if (w[i] is "pfv" or "pf" or "porfa" or "pls" or "plz" or "please")
            {
                w.RemoveAt(i);
            }
            else if (w[i] == "favor" && i > 0 && w[i - 1] == "por")
            {
                w.RemoveRange(i - 1, 2);
                i--;
            }
        }
    }

    // "agora", "então", "ok", "pode", "você pode"... no começo (sempre sobra ao menos uma palavra).
    private static void StripLeading(List<string> w)
    {
        while (w.Count > 1)
        {
            if (Leading.Contains(w[0]))
            {
                w.RemoveAt(0);
            }
            else if ((w[0] is "voce" or "vc" or "tu") && (w[1] is "pode" or "poderia" or "consegue"))
            {
                w.RemoveRange(0, 2);
            }
            else
            {
                break;
            }
        }
    }

    // Tira o enfeite do fim ("de novo", "pra mim", "agora").
    private static void TrimTail(List<string> w, HashSet<string>? extra = null)
    {
        while (w.Count > 0 && (Tail.Contains(w[^1]) || (extra is not null && extra.Contains(w[^1]))))
        {
            w.RemoveAt(w.Count - 1);
        }
    }

    // De "from" até o fim, só enfeite (ou as palavras de "extra")?
    private static bool OnlyTail(IReadOnlyList<string> w, int from, HashSet<string>? extra = null)
    {
        for (var i = from; i < w.Count; i++)
        {
            if (!Tail.Contains(w[i]) && (extra is null || !extra.Contains(w[i])))
            {
                return false;
            }
        }

        return true;
    }

    // As palavras de "w" a partir de "at" começam com "phrase"?
    private static bool StartsWith(IReadOnlyList<string> w, int at, IReadOnlyList<string> phrase)
    {
        if (phrase.Count == 0 || at < 0 || at + phrase.Count > w.Count)
        {
            return false;
        }

        for (var i = 0; i < phrase.Count; i++)
        {
            if (w[at + i] != phrase[i])
            {
                return false;
            }
        }

        return true;
    }

    // Um jogador conhecido a partir de "at" (e depois só enfeite): o nome dele como o jogo mandou.
    private static string? PlayerAt(List<string> w, int at, IEnumerable<string> players)
    {
        foreach (var player in players)
        {
            var words = Words(player);
            if (StartsWith(w, at, words) && OnlyTail(w, at + words.Count))
            {
                return player;
            }
        }

        return null;
    }

    // "os itens", "tudo", "o que você pegou", "tudo da mochila": a mochila toda.
    private static bool IsEverything(List<string> w) =>
        w.All(x => EverythingThings.Contains(x) || EverythingVerbs.Contains(x) || EverythingWords.Contains(x))
        && (w.Any(EverythingThings.Contains) || ((w.Contains("que") || w.Contains("oque") || w.Contains("q")) && w.Any(EverythingVerbs.Contains)));

    // "seis" → "6", "vinte e cinco" → "25", "meia dúzia" → "6" (PartnerGear.WithDigits; o SplitCount entende "um"/"uma").
    private static void Digits(List<string> w)
    {
        var digits = PartnerGear.WithDigits(w);
        w.Clear();
        w.AddRange(digits);
    }

    // O nome como o dono escreveu (maiúsculas e acentos): as últimas palavras da mensagem que, sem acento, dão "name".
    private static string? AsTyped(string original, IReadOnlyList<string> name)
    {
        var typed = original
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim(Punctuation))
            .Where(t => t.Length > 0)
            .ToList();
        for (var i = typed.Count - name.Count; i >= 0; i--)
        {
            var same = true;
            for (var j = 0; j < name.Count && same; j++)
            {
                same = string.Join(' ', Words(typed[i + j])) == name[j];
            }

            if (same)
            {
                return string.Join(' ', typed.Skip(i).Take(name.Count));
            }
        }

        return null;
    }

    // "aurora" → "Aurora"; "dona benta" → "Dona Benta".
    private static string Capitalize(string text) =>
        string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => char.ToUpperInvariant(x[0]) + x[1..]));

    private static HashSet<string> Set(params string[] words) => new(words, StringComparer.Ordinal);
}
