// Utility — o sistema de utilidade: "o que fazer agora?".
//
// Quatro necessidades. Cada uma tem uma URGÊNCIA (0 a 1, do que ele percebe agora) e um PESO (0 a 10, das opções +
// o ajuste do objetivo); a nota é urgência × peso (0 a 10) e a maior vence:
//
//   social       há gente por perto que ainda não conversou com ele (cumprimentar: 0,9), ou a conversa com quem já
//                respondeu parou há mais de 1 min (puxar_assunto: 0,6); quem nunca respondeu ganha no máximo uma
//                pergunta leve (0,25). A afinidade da memória soma até ±0,1. Quem acabou de falar (20 s) ou com quem
//                ele acabou de falar (25 s) não conta: a conversa está acontecendo, e quem responde é o cérebro.
//   exploração   sozinho: 0,7; com gente (mas ninguém para puxar conversa): 0,15 a 0,35.
//   descanso     cresce com o tempo ATIVO: 0 até 5 min, 1 aos 25 min (no meio de uma conversa, × 0,4).
//   respeito     alguém não respondeu (0,5 por tentativa sem resposta, até 0,9 — uma vez: depois de ganhar espaço, só
//                de novo se voltar a conversar), se afastou (0,9) ou precisa de espaço (0,95) → dar_espaco.
//
// O pesoRespeito também muda o social: com 7 ou mais, uma tentativa sem resposta já basta para dar espaço (com 3 a 6,
// duas; abaixo, três), e define por quanto tempo ele deixa a pessoa em paz (2 a 10 min).
// Quem decide trocar de plano (histerese) e o empate (nível 3) é o Director.

public enum Need
{
    Social,
    Exploration,
    Rest,
    Respect,
}

/// <summary>Uma opção do "o que fazer agora": a necessidade, a receita, com quem, a nota e o porquê.</summary>
public sealed record Choice(Need Need, string Recipe, string? Person, double Urgency, double Score, string Why)
{
    /// <summary>"social: cumprimentar Ana (6,3)".</summary>
    public string Label => $"{Utility.NeedName(Need)}: {Recipe}{(Person is null ? string.Empty : " " + Person)} ({Score:0.0})";
}

/// <summary>Os nomes das receitas (os arquivos de Planos/).</summary>
public static class Recipes
{
    public const string Greet = "cumprimentar";
    public const string Topic = "puxar_assunto";
    public const string Explore = "explorar";
    public const string Rest = "descansar";
    public const string GiveSpace = "dar_espaco";

    public static IReadOnlyList<string> All { get; } = [Greet, Topic, Explore, Rest, GiveSpace];
}

public static class Utility
{
    /// <summary>Abaixo desta nota, nada vale um plano: ele fica parado, observando.</summary>
    public const double MinScore = 1.0;

    private static readonly TimeSpan JustHeard = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan JustSpoke = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan IdleTalk = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan GentleTry = TimeSpan.FromMinutes(3);

    /// <summary>Tentativas sem resposta antes de dar espaço (pelo pesoRespeito).</summary>
    public static int MaxAttempts
    {
        get
        {
            var respect = Settings.Weight(Need.Respect);
            return respect >= 7 ? 1 : respect >= 3 ? 2 : 3;
        }
    }

    /// <summary>Por quanto tempo ele deixa em paz quem precisou de espaço (2 a 10 min, pelo pesoRespeito).</summary>
    public static TimeSpan SpaceTime => TimeSpan.FromMinutes(2 + (Settings.Weight(Need.Respect) * 0.8));

    /// <summary>Quanto tempo descansar (45 s a 3 min e 15 s, pelo pesoDescanso).</summary>
    public static int RestSeconds => (int)(45 + (15 * Settings.Weight(Need.Rest)));

    public static string NeedName(Need need) => need switch
    {
        Need.Social => "social",
        Need.Exploration => "exploração",
        Need.Rest => "descanso",
        _ => "respeito",
    };

    /// <summary>A urgência do descanso (0 a 1) pelo tempo ativo.</summary>
    public static double RestUrgency(double activeMinutes) => Math.Clamp((activeMinutes - 5) / 20, 0, 1);

    /// <summary>As opções de agora (a melhor de cada necessidade que tem alguma urgência), da maior nota para a menor.</summary>
    public static IReadOnlyList<Choice> Evaluate(ScriptContext ctx, DateTimeOffset now)
    {
        var people = Social.Snapshot(now);
        var choices = new List<Choice>();
        if (BestSocial(ctx, people, now) is { } social)
        {
            choices.Add(social);
        }

        if (BestRespect(people, now) is { } respect)
        {
            choices.Add(respect);
        }

        choices.Add(Exploration(people, now));
        if (RestChoice(people, now) is { } rest)
        {
            choices.Add(rest);
        }

        return choices.Where(c => c.Score > 0).OrderByDescending(c => c.Score).ToList();
    }

    /// <summary>A nota atual de uma necessidade (para a histerese do plano em andamento); 0 = sumiu.</summary>
    public static double ScoreOf(IReadOnlyList<Choice> choices, Need need, string? person) =>
        choices.Where(c => c.Need == need && (person is null || c.Person is null || Same(c.Person, person)))
            .Select(c => c.Score)
            .DefaultIfEmpty(0)
            .Max();

    private static Choice? BestSocial(ScriptContext ctx, IReadOnlyList<PersonView> people, DateTimeOffset now)
    {
        Choice? best = null;
        var weight = Settings.Weight(Need.Social);
        foreach (var p in people)
        {
            if (!p.Present || p.InSpace(now) || p.NeedsDistance || p.MovedAway)
            {
                continue;
            }

            if ((p.LastHeard is { } heard && now - heard < JustHeard) || (p.LastSpokeTo is { } spoke && now - spoke < JustSpoke))
            {
                continue; // a conversa está acontecendo agora: quem responde é o cérebro
            }

            double urgency;
            string recipe;
            string why;
            if (p.GreetedAt is null && p.LastHeard is null && p.LastSpokeTo is null)
            {
                urgency = 0.9;
                recipe = Recipes.Greet;
                why = $"{p.Name} está por perto e ainda não conversamos";
            }
            else if (p.Unanswered >= MaxAttempts)
            {
                continue; // já tentou o bastante: é com o respeito
            }
            else if (p.Engaged && p.LastExchange is { } last && now - last > IdleTalk)
            {
                urgency = Math.Min(0.8, 0.6 + (p.Messages * 0.02));
                recipe = Recipes.Topic;
                why = $"a conversa com {p.Name} parou há {Social.Ago(now - last)}";
            }
            else if (!p.Engaged && p.Unanswered == 0 && p.GreetedAt is { } greeted && now - greeted > GentleTry)
            {
                urgency = 0.25;
                recipe = Recipes.Topic;
                why = $"{p.Name} ainda não respondeu; uma pergunta leve";
            }
            else
            {
                continue;
            }

            if (!p.Anonymous)
            {
                urgency = Math.Clamp(urgency + (0.1 * People.Affinity(ctx, p.Name)), 0, 1);
            }

            var choice = new Choice(Need.Social, recipe, p.Name, urgency, urgency * weight, why);
            if (best is null || choice.Score > best.Score)
            {
                best = choice;
            }
        }

        return best;
    }

    private static Choice? BestRespect(IReadOnlyList<PersonView> people, DateTimeOffset now)
    {
        Choice? best = null;
        var weight = Settings.Weight(Need.Respect);
        foreach (var p in people)
        {
            if (!p.Present || p.InSpace(now))
            {
                continue;
            }

            double urgency;
            string why;
            if (p.NeedsDistance)
            {
                urgency = 0.95;
                why = $"{p.Name} precisa de espaço";
            }
            else if (p.MovedAway)
            {
                urgency = 0.9;
                why = $"{p.Name} se afastou";
            }
            else if (p.Unanswered > 0 && !p.SpaceGiven)
            {
                urgency = Math.Min(0.9, 0.5 + (0.2 * (p.Unanswered - 1)));
                why = $"{p.Name} não respondeu ({p.Unanswered}×)";
            }
            else
            {
                continue;
            }

            var choice = new Choice(Need.Respect, Recipes.GiveSpace, p.Name, urgency, urgency * weight, why);
            if (best is null || choice.Score > best.Score)
            {
                best = choice;
            }
        }

        return best;
    }

    private static Choice Exploration(IReadOnlyList<PersonView> people, DateTimeOffset now)
    {
        var available = people.Any(p => p.Present && !p.InSpace(now));
        var anyone = people.Any(p => p.Present);
        var (urgency, why) = available
            ? (0.15, "há gente por perto: explorar pouco")
            : anyone
                ? (0.35, "só gente a quem estou dando espaço: mudar de lugar")
                : (0.7, "sozinho: procurar gente e lugares");
        if (Avatar.IsAfk)
        {
            urgency = 0;
        }

        return new Choice(Need.Exploration, Recipes.Explore, null, urgency, urgency * Settings.Weight(Need.Exploration), why);
    }

    private static Choice? RestChoice(IReadOnlyList<PersonView> people, DateTimeOffset now)
    {
        var active = Director.ActiveMinutes;
        var urgency = RestUrgency(active);
        if (urgency <= 0 || Avatar.IsAfk)
        {
            return null;
        }

        var talking = people.Any(p => p.Present && p.LastExchange is { } last && now - last < IdleTalk);
        if (talking)
        {
            urgency *= 0.4;
        }

        var why = $"ativo há {active:0} min{(talking ? " (no meio de uma conversa)" : string.Empty)}";
        return new Choice(Need.Rest, Recipes.Rest, null, urgency, urgency * Settings.Weight(Need.Rest), why);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
