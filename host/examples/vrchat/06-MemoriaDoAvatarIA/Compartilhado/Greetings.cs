// Greetings — as frases do assistente montadas com o que está na memória: as boas-vindas de uma sessão nova e o
// resumo "o que eu lembro de você". Só LÊ a memória (quem grava é o Diary).
//
// Boas-vindas (até três mensagens):
//   1ª sessão de todas:  "Oi! Sou seu assistente e vou lembrar de você. Qual é o seu nome?"
//   de novo no mesmo dia: "Oi de novo, Pedro! 3ª sessão hoje."
//   outro dia:            "Que bom te ver de volta, Pedro! Desde ontem."
//   + "Da última vez: 25 min, 4 emotes (mais: dançar), humor feliz."   (fato "ultimaSessao")
//   + uma rotina anotada que fale de hoje — "Lembrete: karaokê às sextas à noite" (Recall + filtro) — ou, sem
//     rotina, o seu horário de costume: "Você costuma aparecer à noite." (fato "horarios"), ou o último lugar
//     marcado neste mundo (memória deste mundo)
// Resumo: sessões, tempo, desde quando se conhecem (relação com o dono), emote favorito, humor mais comum,
// preferências, e os lugares e momentos DESTE mundo.

using System.Globalization;
using ModBridge.Memory;

public static class Greetings
{
    private static readonly string[] Weekdays = ["domingo", "segunda", "terça", "quarta", "quinta", "sexta", "sábado"];

    /// <summary>O dia da semana em português ("sexta").</summary>
    public static string Weekday(DateTimeOffset time) => Weekdays[(int)time.DayOfWeek];

    /// <summary>As boas-vindas de uma sessão nova, uma mensagem de chatbox por item.</summary>
    public static IReadOnlyList<string> Welcome(CharacterMemory owner, CharacterMemory world, SessionStart start)
    {
        var lines = new List<string>();
        var comma = Memories.Comma(owner);
        if (start.Number == 1)
        {
            lines.Add(comma.Length > 0
                ? $"Oi{comma}! Sou seu assistente e vou lembrar de você."
                : "Oi! Sou seu assistente e vou lembrar de você. Qual é o seu nome?");
            return lines;
        }

        var now = DateTimeOffset.Now;
        lines.Add(start.Today > 1
            ? $"Oi de novo{comma}! {start.Today}ª sessão hoje."
            : $"Que bom te ver de volta{comma}! {Since(start.PreviousSeen, now)}");

        if (owner.GetFact<string>(Fact.LastSession) is { Length: > 0 } last)
        {
            lines.Add($"Da última vez: {last}.");
        }

        if ((Reminder(owner, now) ?? Habit(owner) ?? LastPlace(world)) is { } extra)
        {
            lines.Add(extra);
        }

        return lines;
    }

    /// <summary>O resumo "o que eu lembro de você" (sem IA; a versão com IA usa como frase pronta).</summary>
    public static IReadOnlyList<string> Summary(CharacterMemory owner, CharacterMemory world)
    {
        var lines = new List<string>();
        var name = Memories.OwnerName(owner);
        var played = TimeSpan.FromSeconds(owner.GetFact<long>(Fact.PlayedSeconds));
        var since = owner.About(Memories.OwnerKey).FirstSeen is { } first ? $" desde {first.ToLocalTime():dd/MM/yyyy}" : string.Empty;
        lines.Add($"{(name.Length > 0 ? name : "Você")}: {Memories.Plural(owner.GetFact<long>(Fact.Sessions), "sessão", "sessões")}, "
            + $"{Memories.Duration(played)} de jogo{since}.");

        var bits = new List<string>();
        if (Memories.Top(owner, Fact.Emotes) is { } emote)
        {
            bits.Add($"emote favorito: {emote}");
        }

        if (Memories.Top(owner, Fact.MoodSeconds) is { } mood)
        {
            bits.Add($"humor mais comum: {mood}");
        }

        var preferences = Memories.Preferences(owner);
        if (preferences.Count > 0)
        {
            bits.Add("preferências: " + string.Join(", ", preferences.Select(p => $"{p.Key} {p.Value}")));
        }

        if (bits.Count > 0)
        {
            var text = string.Join("; ", bits);
            lines.Add(char.ToUpperInvariant(text[0]) + text[1..] + ".");
        }

        var places = world.GetFact<List<string>>(Fact.Places) ?? new List<string>();
        var moments = world.GetFact<long>(Fact.Moments);
        if (places.Count > 0 || moments > 0)
        {
            var names = places.Count > 0 ? $" ({string.Join(", ", places.TakeLast(3))})" : string.Empty;
            lines.Add($"Aqui: {Memories.Plural(places.Count, "lugar", "lugares")}{names} e {Memories.Plural(moments, "momento", "momentos")}.");
        }

        return lines;
    }

    // "Desde ontem!", "Faz 3 dias.", "Faz 12 dias, que saudade!".
    private static string Since(DateTimeOffset? previous, DateTimeOffset now)
    {
        if (previous is not { } seen)
        {
            return string.Empty;
        }

        var days = (now.Date - seen.ToLocalTime().Date).Days;
        return days switch
        {
            <= 0 => "Voltou rápido!",
            1 => "Desde ontem!",
            < 7 => $"Faz {days} dias.",
            _ => $"Faz {days} dias, que saudade!",
        };
    }

    // Uma rotina anotada que fale de hoje: se ela cita um dia da semana, tem de ser o de hoje; senão, o período do dia.
    private static string? Reminder(CharacterMemory owner, DateTimeOffset now)
    {
        var day = Weekday(now);
        var period = Memories.PeriodWord(now);
        var routine = owner.Recall(query: $"rotina {day} {period}", about: Memories.OwnerKey, max: 8)
            .FirstOrDefault(e => e.Kind == "rotina"
                && (Weekdays.Any(d => Mentions(e.Text, d)) ? Mentions(e.Text, day) : Mentions(e.Text, period)));
        if (routine is null)
        {
            return null;
        }

        var text = routine.Text.StartsWith("Rotina: ", StringComparison.Ordinal) ? routine.Text["Rotina: ".Length..] : routine.Text;
        return $"Lembrete: {text}";
    }

    // O último lugar marcado neste mundo (fato "lugares").
    private static string? LastPlace(CharacterMemory world) =>
        world.GetFact<List<string>>(Fact.Places) is { Count: > 0 } places
            ? $"Último lugar marcado aqui: {places[^1]}."
            : null;

    // O horário de costume, depois de algumas sessões.
    private static string? Habit(CharacterMemory owner) =>
        owner.GetFact<long>(Fact.Sessions) >= 3 && Memories.Top(owner, Fact.DayPeriods) is { } period
            ? $"Você costuma aparecer {Memories.PeriodPhrase(period)}."
            : null;

    // O texto cita a palavra? (sem diferenciar maiúsculas nem acentos: "sabado" acha "sábado").
    private static bool Mentions(string text, string word) =>
        CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}
