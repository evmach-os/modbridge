// CyberpunkMind — (só na versão com IA) como o parceiro fala no CYBERPUNK 2077. O resto do cérebro é o comum.
//
// Ele é uma pessoa da cidade que o jogador conheceu agora, e não alguém da história. Com a opção "cyberpunkSurpresas"
// ligada, não comenta o que o jogador ainda não viu, por dois caminhos: o pedido à IA e uma conferência do texto. A
// conferência é a garantia: um modelo pequeno conhece a história e pode escorregar. Um nome da história só passa depois que
// o próprio jogador falar nele.

using System.Text.RegularExpressions;

public static class CyberpunkMind
{
    public const string StyleKey = "cyberpunkFala";
    public const string SecretsKey = "cyberpunkSurpresas";
    private const string HeardKey = "cyberpunk:nomesOuvidos";

    /// <summary>O que ele diz no lugar de uma fala que contaria a história.</summary>
    public const string Unknown = "Disso eu não sei nada. Me conta você.";

    // Gente e segredos da história, cada um com as formas de citar. Lugares e empresas que qualquer morador conhece ficam de fora.
    private static readonly (string Name, Regex Forms)[] Story =
    [
        Of("johnny", "johnny|silverhand"), Of("jackie", "jackie|welles"), Of("dexter", "dexter|deshawn|dex"), Of("evelyn", "evelyn|parker"),
        Of("judy", "judy|alvarez"), Of("panam", "panam"), Of("takemura", "takemura|goro"), Of("saburo", "saburo"), Of("yorinobu", "yorinobu"),
        Of("hanako", "hanako"), Of("oda", "sandayu"), Of("alt", "alt cunningham|cunningham"), Of("mikoshi", "mikoshi"), Of("relic", "relic|biochip"),
        Of("hellman", "hellman"), Of("smasher", "smasher"), Of("kerry", "kerry|eurodyne"), Of("river", "river ward"), Of("rogue", "rogue"),
        Of("placide", "placide"), Of("brigitte", "brigitte"), Of("blackwall", "blackwall|barreira negra"), Of("songbird", "songbird|so mi"),
        Of("reed", "solomon|reed"), Of("myers", "myers"), Of("hansen", "hansen"), Of("alex", "alex xenakis"), Of("viktor", "viktor|vektor"),
        Of("misty", "misty"), Of("tbug", "t-bug|t bug"), Of("roubo", "konpeki"),
    ];

    private static (string, Regex) Of(string name, string forms) =>
        (name, new Regex($@"\b(?:{forms})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    /// <summary>O pedido de sistema.</summary>
    public static string SystemPrompt(ScriptContext? ctx)
    {
        var secrets = ctx is null || ctx.Options.Get(SecretsKey, true);
        return $"Você é {Partner.Name}, uma pessoa comum de Night City que anda com {Partner.OwnerName ?? "V"}. {Style(ctx?.Options.Get(StyleKey, string.Empty))} "
               + $"Fale em português. {PartnerSpeech.Style}\n"
               + "Pediram uma AÇÃO? Chame a ferramenta. Quem conta o resultado é o jogo: NUNCA diga que fez algo. Exemplos: "
               + "\"vem comigo\" → mudar_modo(modo: seguir); \"fica aí\" → mudar_modo(modo: ficar); \"vai pro bar\" → ir_para_lugar(lugar: bar); "
               + "\"esquece isso\" → parar_tarefa().\n"
               + "Não há ferramenta para o pedido (dirigir, hackear, pegar itens)? Diga que isso você não faz.\n"
               + "Pergunta ou conversa? Só responda, sem ferramenta, com o que está nas notas (\"Memória\", \"Agora\"). O que não está lá "
               + "você não sabe: não invente lembranças nem feitos.\n"
               + (secrets
                   ? "Vocês se conheceram há pouco. Você NÃO conhece as missões, os segredos nem os amigos de quem você acompanha: não cite "
                     + "nomes nem acontecimentos da história antes dele. Se ele contar algo, reaja só ao que ele contou."
                   : string.Empty);
    }

    /// <summary>O jeito de falar escolhido nas opções.</summary>
    public static string Style(string? choice) => PartnerGear.Plain(choice) switch
    {
        "calmo e protetor" => "Fala com calma, repara no perigo e cuida de quem está do seu lado.",
        "curioso e falante" => "É curioso, repara nas pessoas e nas ruas e gosta de puxar assunto.",
        _ => "Tem o jeito da rua: direto, irônico e leal. Gíria leve, sem palavrão a cada frase.",
    };

    /// <summary>Guarda os nomes da história que o jogador falou: deles já dá para conversar.</summary>
    public static void Hear(ScriptContext ctx, string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var known = Known(ctx);
        var fresh = Mentions(message).Where(n => !known.Contains(n)).ToList();
        if (fresh.Count > 0)
        {
            PartnerMemory.World(ctx).SetFact(HeardKey, string.Join(',', known.Concat(fresh)));
        }
    }

    /// <summary>A fala, sem as frases que contariam algo que o jogador ainda não citou.</summary>
    public static string Guard(ScriptContext ctx, string line) =>
        ctx.Options.Get(SecretsKey, true) ? Clean(line, Known(ctx)) : line;

    /// <summary>A mesma regra, sem o jogo.</summary>
    public static string Clean(string line, IReadOnlyCollection<string> known)
    {
        var sentences = Regex.Split(line.Trim(), @"(?<=[.!?…])\s+").Where(s => s.Length > 0).ToList();
        var kept = sentences.Where(s => Mentions(s).All(known.Contains)).ToList();
        return kept.Count == sentences.Count ? line : kept.Count > 0 ? string.Join(' ', kept) : Unknown;
    }

    /// <summary>Os nomes da história citados num texto.</summary>
    public static IEnumerable<string> Mentions(string text) => Story.Where(s => s.Forms.IsMatch(text)).Select(s => s.Name);

    private static HashSet<string> Known(ScriptContext ctx) =>
        (PartnerMemory.World(ctx).GetFact<string>(HeardKey) ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
}
