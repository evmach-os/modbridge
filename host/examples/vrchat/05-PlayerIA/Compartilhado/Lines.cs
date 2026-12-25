// Lines — as falas que ele cria sozinho (habilidade falar com "gerar") e as frases prontas de quando não há IA.
//
// Compose pede UMA frase curta à IA local (nível 3), com a personalidade (Settings.Persona), a memória da pessoa
// (.WithMemory: o que ela já contou, as conversas de antes) e quem está por perto:
//   cumprimento  oi para quem chegou (lembrando dela, se já se conhecem);
//   assunto      uma pergunta leve para puxar conversa (sem repetir o que já perguntou; com a dica "assunto", se veio);
//   despedida    tchau curto.
// Sem IA (motor fechado, erro, prazo): frases prontas em rodízio — "Oi de novo, Ana!" para quem ele já conhece.

public static class Lines
{
    public const string Greeting = "cumprimento";
    public const string Topic = "assunto";
    public const string Farewell = "despedida";

    private static readonly string[] Greetings = ["Oi{0}! Tudo bem por aí?", "Olá{0}! Que bom te ver por aqui.", "E aí{0}? Prazer!"];
    private static readonly string[] Topics =
    [
        "Você vem sempre a este mundo?",
        "Qual o seu mundo favorito no VRChat?",
        "Viu alguma coisa legal hoje?",
        "Que música você anda ouvindo?",
        "Faz tempo que você joga VRChat?",
        "Esse avatar é seu? Ficou muito bom!",
    ];

    private static readonly string[] Replies = ["Legal{0}!", "Hm, conta mais!", "Que bom{0}!", "Entendi{0}. E você, o que tem feito?"];

    private static long _rotation;

    /// <summary>Uma fala nova pela IA (ou a pronta, sem IA). Nunca vazia.</summary>
    public static async Task<string> ComposeAsync(ScriptContext ctx, string kind, string? person, string? hint, CancellationToken ct)
    {
        var fallback = Canned(ctx, kind, person);
        var who = People.IsReal(person) ? Social.Clean(person) : "a pessoa que chegou";
        var prompt = kind switch
        {
            Greeting => $"Cumprimente {who} com UMA frase curta e simpática (até 80 caracteres). Se a memória mostra que "
                + "vocês já se conhecem, mostre que lembra (o nome, algo que ela contou).",
            Farewell => $"Despeça-se de {who} com UMA frase curta (até 60 caracteres).",
            _ => $"Puxe UM assunto leve com {who}, numa pergunta curta (até 100 caracteres)"
                + (string.IsNullOrWhiteSpace(hint) ? string.Empty : $" sobre: {hint}")
                + ". Use a memória para não repetir perguntas já feitas e para lembrar do que a pessoa gosta.",
        };

        var request = ctx.Ai()
            .Prompt(prompt + " Responda só com a frase.")
            .WithSystem(Settings.Persona())
            .WithContext("Por perto", Social.Describe(DateTimeOffset.UtcNow))
            .Priority(1)
            .Tag("fala:" + kind)
            .MaxTokens(60);
        if (People.IsReal(person))
        {
            request = request.WithMemory(People.Memory(ctx), Social.Clean(person));
        }

        var text = CleanLine(await request.AskOrDefaultAsync(fallback, ct));
        return text.Length == 0 || text == "-" ? fallback : text;
    }

    /// <summary>A frase pronta de cada tipo (rodízio).</summary>
    public static string Canned(ScriptContext ctx, string kind, string? person)
    {
        var name = People.IsReal(person) ? Social.Clean(person) : string.Empty;
        var comma = name.Length > 0 ? $", {name}" : string.Empty;
        var n = Interlocked.Increment(ref _rotation);
        return kind switch
        {
            Greeting when name.Length > 0 && People.KnewBefore(ctx, name) => $"Oi de novo, {name}! Bom te ver.",
            Greeting => string.Format(System.Globalization.CultureInfo.InvariantCulture, Greetings[n % Greetings.Length], comma),
            Farewell => $"Foi bom conversar{comma}! Até mais.",
            _ => Topics[n % Topics.Length],
        };
    }

    /// <summary>Sem IA, a resposta a uma mensagem: oi, tchau, pergunta ou um "conta mais" em rodízio.</summary>
    public static string CannedReply(ScriptContext ctx, string from, string message)
    {
        var text = message.ToLowerInvariant();
        var name = People.IsReal(from) ? from : string.Empty;
        var comma = name.Length > 0 ? $", {name}" : string.Empty;
        if (text.Contains("tchau", StringComparison.Ordinal) || text.Contains("até mais", StringComparison.Ordinal) || text.Contains("falou", StringComparison.Ordinal))
        {
            return $"Tchau{comma}! Foi bom conversar.";
        }

        if (text.StartsWith("oi", StringComparison.Ordinal) || text.StartsWith("olá", StringComparison.Ordinal) || text.StartsWith("ola", StringComparison.Ordinal) || text.StartsWith("e aí", StringComparison.Ordinal))
        {
            return People.KnewBefore(ctx, name) ? $"Oi de novo{comma}! Que bom te ver." : $"Oi{comma}! Prazer, que bom te ver por aqui.";
        }

        if (text.Contains('?'))
        {
            return $"Boa pergunta{comma}! Ainda estou pensando nisso. E você?";
        }

        var n = Interlocked.Increment(ref _rotation);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, Replies[n % Replies.Length], comma);
    }

    /// <summary>A primeira linha, sem aspas, sem "- " de lista e sem "Anfitrião:" na frente.</summary>
    public static string CleanLine(string? text)
    {
        var line = (text ?? string.Empty).Replace("\r", string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0) ?? string.Empty;
        if (line.StartsWith("- ", StringComparison.Ordinal))
        {
            line = line[2..];
        }

        var colon = line.IndexOf(':');
        if (colon is > 0 and < 20 && !line[..colon].Contains(' ', StringComparison.Ordinal))
        {
            line = line[(colon + 1)..]; // "Anfitrião: Oi!" → "Oi!"
        }

        return line.Trim().Trim('"', '“', '”', '\'').Trim();
    }
}
