using System.Text.RegularExpressions;

// A VOZ dele (ctx.Voice, só no Studio e só com "A companheira fala" ligada na tela Áudio): COMO dizer cada fala.
//
// - sem IA (e quando a IA não escolhe): a situação decide (brigando, fugindo ferido, presente recebido, desligando...);
// - com IA: ela pode começar a resposta com uma marca, "[alegre]" ou "[medo forte]". A marca nunca aparece no jogo.
//
// Contida por padrão: emoção exagerada soa falsa. O texto no jogo não espera a voz.

/// <summary>Como dizer uma fala em voz alta.</summary>
/// <param name="Emotion">A emoção.</param>
/// <param name="Intensity">0 a 1.</param>
/// <param name="Urgent">Corta a fala anterior.</param>
public sealed record PartnerMood(VoiceEmotion Emotion, double Intensity = ScriptVoice.DefaultIntensity, bool Urgent = false)
{
    private const double Strong = 0.7;

    public static readonly PartnerMood Neutral = new(VoiceEmotion.Neutral);
    public static readonly PartnerMood Glad = new(VoiceEmotion.Happy);
    public static readonly PartnerMood Down = new(VoiceEmotion.Sad);
    public static readonly PartnerMood Startled = new(VoiceEmotion.Surprised, Urgent: true);
    public static readonly PartnerMood Charge = new(VoiceEmotion.Angry, Urgent: true);
    public static readonly PartnerMood Danger = new(VoiceEmotion.Afraid, Urgent: true);

    /// <summary>O que acrescentar ao pedido da IA enquanto a voz está ligada.</summary>
    public const string Instruction =
        "\nSua fala também sai em voz alta. Se a cena pedir, comece a resposta com UMA marca: [alegre], [sussurro], [raiva], [medo], "
        + "[triste] ou [surpresa]. Quase sempre não ponha marca nenhuma. Só num momento extremo, use a forma forte: [medo forte].";

    /// <summary>Sem ninguém escolher: a situação dele agora.</summary>
    public static PartnerMood Now() => Partner.Current switch
    {
        PartnerState.Defend => Charge with { Urgent = false },
        PartnerState.Retreat or PartnerState.Cover => Danger with { Urgent = false },
        _ => Neutral,
    };

    /// <summary>Separa a marca do começo da fala. Sem marca (ou com uma que não é emoção), a fala volta igual e o humor é nulo.</summary>
    public static (string Text, PartnerMood? Mood) Read(string? text)
    {
        var line = text ?? string.Empty;
        var match = Tag.Match(line);
        if (!match.Success)
        {
            return (line, null);
        }

        var emotion = match.Groups["e"].Value.ToLowerInvariant() switch
        {
            "neutra" or "neutro" => VoiceEmotion.Neutral,
            "alegre" => VoiceEmotion.Happy,
            "sussurro" or "sussurrando" => VoiceEmotion.Whisper,
            "raiva" => VoiceEmotion.Angry,
            "medo" => VoiceEmotion.Afraid,
            "triste" => VoiceEmotion.Sad,
            _ => VoiceEmotion.Surprised,
        };
        return (line[match.Length..], new PartnerMood(emotion, match.Groups["f"].Success ? Strong : ScriptVoice.DefaultIntensity));
    }

    /// <summary>O que vale a pena ouvir: sem as frases que ensinam um comando ("Escreva !ajuda...").</summary>
    public static string Spoken(string text) =>
        text.Contains('!') ? string.Join(' ', Sentence.Split(text).Where(s => !Command.IsMatch(s))) : text;

    private static readonly Regex Tag = new(@"^\s*[""“]?\s*[\[(*]\s*(?<e>neutr[ao]|alegre|sussurr(?:o|ando)|raiva|medo|triste|surpresa)(?<f>\s+forte)?\s*[\])*]\s*[:,]?\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Sentence = new(@"(?<=[.!?…])\s+");

    private static readonly Regex Command = new(@"(?<![\p{L}\d!?.])!\p{L}");
}
