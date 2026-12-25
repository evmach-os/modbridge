using System.Text.RegularExpressions;

// O JEITO de falar dele, igual no texto do jogo e na voz: gente jogando junto, em pt-BR. As frases prontas já são escritas
// assim; à IA vai o pedido (Style), e o que ela ainda deixar passar sai aqui (Natural). O filtro é pequeno de propósito: só
// tira enfeite (interjeição solta, vocativo, gesto narrado, emoji, "!" a mais). Nunca troca uma palavra do que foi dito.

public static class PartnerSpeech
{
    /// <summary>Como falar: vai no pedido da IA.</summary>
    public const string Style =
        "Fale como gente jogando junto, meio informal: \"tá\", \"pra\", \"a gente\", \"peraí\", \"bora\", sem repetir a mesma muleta. "
        + "No máximo duas frases curtas. Varie o começo e não repita o que você acabou de dizer. "
        + "Não comece com \"Ah\", \"Oh\", \"Uau\", \"Haha\" ou \"Claro\". Não chame a pessoa de amigo, de parceiro nem pelo nome. "
        + "Nada de narrar gestos, emojis, listas, aspas ou tom de assistente. A emoção vem do que você diz: no máximo um \"!\".";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex Emoji = new(@"[\p{Cs}\u200D\u20E3\uFE0F\u2600-\u27BF\u2B00-\u2BFF]+");

    // "*sorri*", "(sussurrando)", "[risos]": só com um verbo de gesto ou emoção; "*ferro*" e "(a 12 m)" são conteúdo.
    private static readonly Regex Gesture = new(
        @"(?<a>[*_(\[])+\s*(?:(?:com|em|dá|dando|faz|fazendo|solta|soltando|um|uma|se)\s+){0,2}"
        + @"(?:sorri|risad|riso|rindo|ri\b|suspir|sussurr|cochich|grit|pisc|acen|assent|gargalh|boceja|bocejo|chora|choro|murmur|tom\s+(?:alegre|triste|baixo|sério|animado))"
        + @"[^*_()\[\]]{0,40}[*_)\]]+[.,:]?", Options);

    private static readonly Regex Emphasis = new(@"(?<![\p{L}\d])[*_]{1,3}(?=\S)([^*_]+?)(?<=\S)[*_]{1,3}(?![\p{L}\d])");

    // "Ah!", "Oh,", "Uau...": só com pontuação depois ("Ah tá" e "Oh não" ficam). Risada sai de qualquer jeito.
    private static readonly Regex Interjection = new(
        @"^(?:(?:(?:a+h+|o+h+|ó|ua+u+|wow|hu*m+|ufa|eba|uhu+l*|yay)\s*[!,.…~]+|(?:(?:ha){2,}h?|(?:he){2,}|(?:hi){2,}|k{3,}|(?:rs){1,})(?![\p{L}\d])[!,.…]*)\s*)+", Options);

    private const string Friend = @"(?:(?:meu|minha)\s+)?(?:amig(?:o|a|ão|ona)|parceir(?:o|a|ão)|companheir[oa]|camarada|car[oa]\s+(?:amig[oa]|jogador|aventureir[oa]))(?:\s+de\s+aventura)?";

    private static readonly Regex FriendFirst = new($@"^{Friend}\s*[,!]\s*", Options);
    private static readonly Regex FriendAfterGreeting = new($@"^(?<g>oi|olá|opa|e\s+aí|ei|valeu|beleza|tá\s+bom|bom\s+dia|boa\s+(?:tarde|noite))\s+{Friend}(?=\s*(?:[!,.?…]|$))", Options);
    private static readonly Regex FriendLast = new($@",\s*{Friend}(?=\s*(?:[.!?…]+(?:\s|$)|$))", Options);

    // O modelo falando do PEDIDO em vez de responder: repete as regras, analisa "o usuário", anuncia o que vai dizer.
    private static readonly Regex Meta = new(
        @"\bo\s+usuári[oa]\b|\ba\s+usuária\b|\bthe\s+user\b|\bpedido\s+de\s+ação\b|\bregras?\s+de\s+fala\b|\btom\s+de\s+assistente\b"
        + @"|^(?:regras?|dados?|contexto|instruç(?:ão|ões)|análise|raciocínio|pensamento|observaç(?:ão|ões))\s*:"
        + @"|^respond(?:a|er|o)\s+(?:só|somente|apenas)\b"
        + @"|^(?:vou|devo|preciso|posso|vamos)\s+(?:falar|dizer|responder)\s+(?:algo\s+(?:como|assim|tipo)|só\s+a\s+fala|com\s+(?:uma|duas)\s+frases?|em\s+(?:uma|duas)\s+frases?)"
        + @"|^(?:no\s+)?máximo\s+(?:de\s+)?(?:um|uma|duas|\d)\s*(?:frases?|""!"")"
        + @"|^(?:não\s+(?:comece\s+com\s+""|chame\s+(?:a\s+pessoa\s+)?de\s+amigo)|sem\s+emojis?\b|varie\s+o\s+começo)"
        + @"|^(?:okay|ok|so|now)?,?\s*(?:i\s+(?:need|should|must)\s+to?|let\s+me)\b", Options);

    private static readonly Regex Thinking = new(@"<think(?:ing)?>.*?(?:</think(?:ing)?>|$)", Options | RegexOptions.Singleline);

    private static readonly Regex Label = new(@"^(?:fala|resposta|responda)\s*:\s*", Options);

    /// <summary>
    /// Só a FALA de uma resposta em que o modelo também escreveu o próprio raciocínio ou repetiu as regras do pedido. A fala
    /// antes disso fica e o resto sai; se ele começou pelo raciocínio, vale a última frase completa depois dele. Vazia = não
    /// havia fala. <paramref name="self"/> = o nome dele, que às vezes vem na frente ("Lucy: ...").
    /// </summary>
    public static string OnlySpeech(string? text, string? self, out bool leaked)
    {
        var raw = text ?? string.Empty;
        var visible = Thinking.Replace(raw, "\n");
        leaked = visible.Length != raw.Length && visible.Trim().Length == 0;
        var kept = new List<string>();
        string? last = null;
        foreach (var part in visible.Split('\n'))
        {
            var line = part.Trim();
            if (!string.IsNullOrWhiteSpace(self))
            {
                line = Regex.Replace(line, $@"^[""*]*{Regex.Escape(self.Trim())}[*]*\s*:[*]*\s*", string.Empty, Options);
            }

            line = Label.Replace(line, string.Empty);
            if (line.Length == 0)
            {
                continue;
            }

            // Frase a frase: o raciocínio também vem emendado na mesma linha.
            var clean = new List<string>();
            var meta = false;
            foreach (var sentence in Regex.Split(line, @"(?<=[.!?…])\s+"))
            {
                if (Meta.IsMatch(sentence.TrimStart('-', '*', '•', ' ', '"')))
                {
                    meta = true;
                    break;
                }

                clean.Add(sentence);
            }

            if (!leaked)
            {
                if (clean.Count > 0)
                {
                    kept.Add(string.Join(' ', clean));
                }

                leaked = meta;
                if (leaked && kept.Count > 0)
                {
                    break; // já falou: daqui em diante é conversa dele com ele mesmo
                }
            }
            else if (!meta && !Regex.IsMatch(line, @"^[-*•\d]") && Regex.IsMatch(line, @"[.!?…][""”]?$"))
            {
                last = line;
            }
        }

        return kept.Count > 0 ? string.Join('\n', kept) : last ?? string.Empty;
    }

    /// <summary>
    /// A fala sem enfeite. Vazia = era só enfeite. <paramref name="listener"/> = o nome de quem ouve, para tirar o vocativo;
    /// nulo com mais de um jogador por perto, quando o nome diz com quem ele fala.
    /// </summary>
    public static string Natural(string? text, string? listener = null)
    {
        var line = Emoji.Replace(text ?? string.Empty, " ");
        line = Gesture.Replace(line, " ");
        line = Emphasis.Replace(line, "$1").Trim();
        line = Interjection.Replace(line, string.Empty);
        line = FriendFirst.Replace(line, string.Empty);
        line = FriendAfterGreeting.Replace(line, "${g}");
        line = FriendLast.Replace(line, string.Empty);
        if (!string.IsNullOrWhiteSpace(listener))
        {
            // Com outra vírgula na frase ("Vi a Ana, o João, Pedro.") pode ser uma lista: fica.
            var name = Regex.Escape(listener.Trim());
            line = Regex.Replace(line, $@"^{name}\s*[,!]\s*", string.Empty, Options);
            line = Regex.Replace(line, $@"(?<=(?:^|[.!?…]\s+)[^,.!?…]*),\s*{name}(?=\s*(?:[.!?…]+(?:\s|$)|$))", string.Empty, Options);
        }

        line = OneExclamation(Regex.Replace(line, @"[ \t]{2,}", " "));
        line = Regex.Replace(line, @"[ \t]+(?=[,.?…](?:\s|$))", string.Empty).Trim();
        return line.Length > 0 && char.IsLower(line[0]) && !(text ?? string.Empty).TrimStart().StartsWith(line, StringComparison.Ordinal)
            ? char.ToUpperInvariant(line[0]) + line[1..] // o que vinha antes saiu
            : line;
    }

    // Só o primeiro "!" fica; os outros viram ponto. O "!" de um comando ("!parar") não é pontuação.
    private static string OneExclamation(string line)
    {
        var used = false;
        return Regex.Replace(line, @"(?<=\S)[!?]*![!?]*(?=\s|$|[""”»)])", m =>
        {
            if (m.Value.Contains('?'))
            {
                return "?";
            }

            var mark = used ? "." : "!";
            used = true;
            return mark;
        });
    }
}
