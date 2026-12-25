// Social — quem está por perto e como vai a conversa com cada um, NESTA sessão (o que fica para sempre — quem ele já
// conheceu, o que a pessoa contou, a afinidade — está em People.cs, na memória).
//
// O VRChat não diz pelo OSC quem está na instância: a presença vem de quatro fontes, cada uma com a sua validade:
//   jogo     o adaptador lista outros jogadores (player.query com mais de um jogador; o VRChat só dá o local, outros
//            jogos dão todos, com distância) — vale enquanto aparecer na lista;
//   visão    o print + modelo de imagem viu gente (Vision.cs): vira "alguém" (anônimo) ou, se o nome acima da cabeça
//            foi lido duas vezes, a pessoa com esse nome — vale ~30 s (ou 3 intervalos da visão) depois do último olhar;
//   conversa alguém falou com ele (ação conversar, chat do jogo) — vale 3 min depois da última fala;
//   Studio   ação pessoa-por-perto (nome, perto) — vale 15 min ou até "perto": false.
// Saiu = nenhuma fonte vale mais: Tick devolve quem saiu (o Director anota na memória e o nível 4 vê no estado).
//
// Por pessoa: quando foi vista, quando falou com ele, quando ele falou com ela, se já foi cumprimentada, quantas
// tentativas dele ficaram sem resposta, se precisa de espaço (e até quando) e se se afastou (distância do jogo).
// Tudo dentro de lock: a percepção (principal), as ações, o cérebro e as habilidades (planos) mexem aqui.

/// <summary>Uma pessoa como as outras partes do projeto veem (cópia; não muda depois).</summary>
public sealed record PersonView(
    string Name,
    bool Anonymous,
    bool Present,
    string Sources,
    DateTimeOffset FirstSeen,
    DateTimeOffset? LastHeard,
    DateTimeOffset? LastSpokeTo,
    DateTimeOffset? GreetedAt,
    int Unanswered,
    DateTimeOffset? SpaceUntil,
    bool SpaceGiven,
    bool NeedsDistance,
    bool MovedAway,
    double? Distance,
    int Messages)
{
    /// <summary>Já falou com ele alguma vez nesta sessão?</summary>
    public bool Engaged => LastHeard is not null;

    /// <summary>A última troca (ela falou ou ele falou com ela).</summary>
    public DateTimeOffset? LastExchange =>
        LastHeard is { } heard && LastSpokeTo is { } spoke ? (heard > spoke ? heard : spoke) : LastHeard ?? LastSpokeTo;

    /// <summary>Ele está dando espaço a esta pessoa agora?</summary>
    public bool InSpace(DateTimeOffset now) => SpaceUntil is { } until && until > now;
}

public static class Social
{
    /// <summary>A pessoa sem nome que a visão viu ("cumprimentar alguém").</summary>
    public const string Someone = "alguém";

    private static readonly TimeSpan GameMemory = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TalkMemory = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StudioMemory = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan NameConfirmWindow = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan GreetingTransfer = TimeSpan.FromMinutes(3);
    private const double FarAway = 6;
    private const double MovingAway = 1.5;

    private static readonly object Sync = new();
    private static readonly Dictionary<string, Person> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (int Count, DateTimeOffset Last)> NameSightings = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> NamesById = new(StringComparer.Ordinal);
    private static bool _gameListsPlayers;

    private sealed class Person(string name, bool anonymous, DateTimeOffset now)
    {
        public string Name { get; } = name;
        public bool Anonymous { get; } = anonymous;
        public DateTimeOffset FirstSeen { get; } = now;
        public DateTimeOffset? GameSeen { get; set; }
        public DateTimeOffset? VisionSeen { get; set; }
        public DateTimeOffset? TalkSeen { get; set; }
        public DateTimeOffset? StudioSeen { get; set; }
        public DateTimeOffset? LastHeard { get; set; }
        public DateTimeOffset? LastSpokeTo { get; set; }
        public DateTimeOffset? GreetedAt { get; set; }
        public int Unanswered { get; set; }
        public DateTimeOffset? SpaceUntil { get; set; }
        public bool SpaceGiven { get; set; }
        public bool NeedsDistance { get; set; }
        public bool MovedAway { get; set; }
        public double? Distance { get; set; }
        public int Messages { get; set; }
        public bool WasPresent { get; set; }
        public DateTimeOffset? LeftAt { get; set; }
    }

    /// <summary>O jogo lista outros jogadores (não é o caso do VRChat)?</summary>
    public static bool GameListsPlayers
    {
        get
        {
            lock (Sync)
            {
                return _gameListsPlayers;
            }
        }
    }

    /// <summary>Nome limpo (sem aspas, uma linha, até 32 caracteres); vazio se não sobrou nada.</summary>
    public static string Clean(string? name)
    {
        var clean = (name ?? string.Empty).ReplaceLineEndings(" ").Trim().Trim('"', '\'', '@', '.', ',', '!', '?').Trim();
        return clean.Length > 32 ? clean[..32].Trim() : clean;
    }

    /// <summary>Sem nome, "alguém", "alguem" ou um "{pessoa}" que não foi trocado = qualquer pessoa.</summary>
    public static bool IsSomeone(string? name)
    {
        var clean = Clean(name);
        return clean.Length == 0
            || clean.StartsWith('{')
            || clean.Equals(Someone, StringComparison.OrdinalIgnoreCase)
            || clean.Equals("alguem", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"agora", "12 s", "3 min", "2 h".</summary>
    public static string Ago(TimeSpan time) =>
        time.TotalSeconds < 2 ? "agora"
        : time.TotalSeconds < 90 ? $"{(int)time.TotalSeconds} s"
        : time.TotalMinutes < 90 ? $"{(int)time.TotalMinutes} min"
        : $"{(int)time.TotalHours} h";

    // ─── entradas ───────────────────────────────────────────────────────────────────────────────

    /// <summary>A pessoa falou com ele (ação conversar ou chat do jogo). Quem fala com ele quer conversa: o espaço acaba.</summary>
    public static PersonView Heard(string name, DateTimeOffset now)
    {
        lock (Sync)
        {
            var p = Touch(name, now);
            p.TalkSeen = now;
            p.LastHeard = now;
            p.Messages++;
            p.Unanswered = 0;
            p.NeedsDistance = false;
            p.MovedAway = false;
            p.SpaceUntil = null;
            p.SpaceGiven = false;

            // O "alguém" que ele cumprimentou há pouco provavelmente é esta pessoa: o cumprimento passa para ela.
            if (!p.Anonymous && Known.TryGetValue(Someone, out var anon) && anon.GreetedAt is { } greeted && now - greeted < GreetingTransfer)
            {
                p.GreetedAt ??= greeted;
                Known.Remove(Someone);
            }

            return View(p, now);
        }
    }

    /// <summary>Ele falou com a pessoa (ou com todos: nulo). <paramref name="greeting"/> = conta como cumprimento.</summary>
    public static void SpokeTo(string? name, DateTimeOffset now, bool greeting)
    {
        lock (Sync)
        {
            var p = IsSomeone(name) ? Known.GetValueOrDefault(Someone) : Known.GetValueOrDefault(Clean(name));
            if (p is null)
            {
                return;
            }

            p.LastSpokeTo = now;
            if (greeting)
            {
                p.GreetedAt ??= now;
            }
        }
    }

    /// <summary>
    /// O plano cumprimentar terminou (deu certo ou não): conta como cumprimentada, para ele não acenar de novo em seguida.
    /// </summary>
    public static void Greeted(string? name, DateTimeOffset now)
    {
        lock (Sync)
        {
            if (Find(name) is { } p)
            {
                p.GreetedAt ??= now;
            }
        }
    }

    /// <summary>Mais uma tentativa dele sem resposta (o passo "esperar a resposta" acabou o tempo). Devolve quantas.</summary>
    public static int NoAnswer(string? name)
    {
        lock (Sync)
        {
            var p = Find(name);
            if (p is null)
            {
                return 0;
            }

            p.Unanswered++;
            return p.Unanswered;
        }
    }

    /// <summary>A pessoa precisa de espaço (o respeito vai escolher dar_espaco).</summary>
    public static void NeedSpace(string? name)
    {
        lock (Sync)
        {
            if (Find(name) is { } p && p.SpaceUntil is null)
            {
                p.NeedsDistance = true;
            }
        }
    }

    /// <summary>Começa a dar espaço: por <paramref name="time"/>, ele não cumprimenta nem puxa assunto com a pessoa.</summary>
    public static void GiveSpace(string? name, TimeSpan time, DateTimeOffset now)
    {
        lock (Sync)
        {
            if (Find(name) is not { } p)
            {
                return;
            }

            p.SpaceUntil = now + time;
            p.SpaceGiven = true;
            p.NeedsDistance = false;
            p.MovedAway = false;
        }
    }

    /// <summary>
    /// Os outros jogadores que o adaptador listou (nome e distância, se houver posição). Quem estava na lista e sumiu saiu;
    /// quem se afastou mais de 1,5 m e já passou de 6 m logo depois de uma conversa "se afastou".
    /// </summary>
    public static void SeenInGame(IReadOnlyList<(string Id, string Name, double? Distance)> others, DateTimeOffset now)
    {
        lock (Sync)
        {
            _gameListsPlayers = true;
            foreach (var (id, rawName, distance) in others)
            {
                var name = Clean(rawName);
                if (name.Length == 0)
                {
                    continue;
                }

                if (id.Length > 0)
                {
                    NamesById[id] = name;
                }

                var p = Touch(name, now);
                var before = p.Distance;
                p.GameSeen = now;
                p.Distance = distance;
                if (distance is { } d && before is { } b && d > FarAway && d - b > MovingAway
                    && p.LastSpokeTo is { } spoke && now - spoke < TimeSpan.FromMinutes(2) && p.SpaceUntil is null)
                {
                    p.MovedAway = true;
                }
            }
        }
    }

    /// <summary>O nome de um jogador pelo ID (do adaptador); nulo se não sabe.</summary>
    public static string? NameOfId(string id)
    {
        lock (Sync)
        {
            return NamesById.GetValueOrDefault(id);
        }
    }

    /// <summary>
    /// O que a visão viu: gente → "alguém" (e as pessoas com nome que já estão por perto, que provavelmente são elas);
    /// um nome lido duas vezes em 2 min → a pessoa com esse nome.
    /// </summary>
    public static void SeenByVision(Sight sight, DateTimeOffset now)
    {
        lock (Sync)
        {
            if (sight.Pessoas <= 0)
            {
                return;
            }

            var named = 0;
            foreach (var p in Known.Values.Where(p => !p.Anonymous && IsPresent(p, now)))
            {
                p.VisionSeen = now;
                named++;
            }

            foreach (var raw in sight.Nomes)
            {
                var name = Clean(raw);
                if (name.Length < 2 || IsSomeone(name))
                {
                    continue;
                }

                var (count, last) = NameSightings.GetValueOrDefault(name);
                count = now - last < NameConfirmWindow ? count + 1 : 1;
                NameSightings[name] = (count, now);
                if (count >= 2)
                {
                    var p = Touch(name, now);
                    if (p.VisionSeen != now)
                    {
                        named++;
                    }

                    p.VisionSeen = now;
                    if (Known.TryGetValue(Someone, out var anon) && anon.GreetedAt is { } greeted && now - greeted < GreetingTransfer)
                    {
                        p.GreetedAt ??= greeted;
                    }
                }
            }

            if (sight.Pessoas > named)
            {
                Touch(Someone, now).VisionSeen = now;
            }
        }
    }

    /// <summary>Ação pessoa-por-perto: o Studio diz quem chegou (perto) ou saiu.</summary>
    public static void FromStudio(string name, bool near, DateTimeOffset now)
    {
        lock (Sync)
        {
            if (near)
            {
                Touch(name, now).StudioSeen = now;
                return;
            }

            if (Find(name) is { } p)
            {
                p.GameSeen = null;
                p.VisionSeen = null;
                p.TalkSeen = null;
                p.StudioSeen = null;
            }
        }
    }

    /// <summary>Reconectou ao jogo: ninguém está "por perto" até a percepção dizer de novo.</summary>
    public static void ResetPresence()
    {
        lock (Sync)
        {
            Known.Clear();
            NameSightings.Clear();
        }
    }

    /// <summary>
    /// Atualiza quem saiu (nenhuma fonte vale mais) e devolve os nomes (só os com nome). Chame a cada poucos segundos.
    /// </summary>
    public static IReadOnlyList<(string Name, bool MidConversation)> Tick(DateTimeOffset now)
    {
        var left = new List<(string, bool)>();
        lock (Sync)
        {
            foreach (var p in Known.Values.ToList())
            {
                var present = IsPresent(p, now);
                if (present)
                {
                    p.WasPresent = true;
                    p.LeftAt = null;
                    continue;
                }

                if (!p.WasPresent)
                {
                    continue;
                }

                p.WasPresent = false;
                p.LeftAt = now;
                var view = View(p, now);
                if (p.Anonymous)
                {
                    Known.Remove(p.Name);
                    continue;
                }

                left.Add((p.Name, view.LastExchange is { } last && now - last < TimeSpan.FromMinutes(3)));
            }
        }

        return left;
    }

    // ─── consultas ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Todas as pessoas conhecidas nesta sessão (presentes ou não).</summary>
    public static IReadOnlyList<PersonView> Snapshot(DateTimeOffset now)
    {
        lock (Sync)
        {
            return Known.Values.Select(p => View(p, now)).ToList();
        }
    }

    public static PersonView? Get(string? name, DateTimeOffset now)
    {
        lock (Sync)
        {
            return Find(name) is { } p ? View(p, now) : null;
        }
    }

    /// <summary>Alguém por perto (mesmo a quem ele dá espaço)?</summary>
    public static bool AnyonePresent(DateTimeOffset now)
    {
        lock (Sync)
        {
            return Known.Values.Any(p => IsPresent(p, now));
        }
    }

    /// <summary>Alguém por perto com quem dá para conversar (fora quem está ganhando espaço)?</summary>
    public static bool AnyoneAvailable(DateTimeOffset now)
    {
        lock (Sync)
        {
            return Known.Values.Any(p => IsPresent(p, now) && !(p.SpaceUntil is { } until && until > now));
        }
    }

    /// <summary>A pessoa está por perto? "alguém"/nulo = qualquer pessoa.</summary>
    public static bool IsPresent(string? name, DateTimeOffset now)
    {
        lock (Sync)
        {
            return IsSomeone(name)
                ? Known.Values.Any(p => IsPresent(p, now))
                : Known.TryGetValue(Clean(name), out var p) && IsPresent(p, now);
        }
    }

    /// <summary>A pessoa falou com ele desde <paramref name="since"/>? "alguém"/nulo = qualquer pessoa.</summary>
    public static bool HeardSince(string? name, DateTimeOffset since)
    {
        lock (Sync)
        {
            return IsSomeone(name)
                ? Known.Values.Any(p => p.LastHeard >= since)
                : Known.TryGetValue(Clean(name), out var p) && p.LastHeard >= since;
        }
    }

    /// <summary>Texto para a IA (cérebro e nível 4): quem está perto, quem ganha espaço, quem saiu há pouco.</summary>
    public static string Describe(DateTimeOffset now)
    {
        var people = Snapshot(now);
        var lines = new List<string>();
        var near = people.Where(p => p.Present && !p.InSpace(now)).Select(p => DescribePerson(p, now)).ToList();
        lines.Add(near.Count == 0 ? "Ninguém por perto (que eu saiba)." : "Por perto: " + string.Join("; ", near) + ".");

        var space = people.Where(p => p.InSpace(now))
            .Select(p => $"{p.Name} (até {p.SpaceUntil!.Value.ToLocalTime():HH:mm}{(p.Present ? string.Empty : ", saiu")})")
            .ToList();
        if (space.Count > 0)
        {
            lines.Add("Dando espaço a: " + string.Join("; ", space) + ".");
        }

        var left = people.Where(p => !p.Present && !p.Anonymous && p.LastExchange is { } last && now - last < TimeSpan.FromMinutes(10))
            .Select(p => $"{p.Name} (conversamos há {Ago(now - p.LastExchange!.Value)})")
            .ToList();
        if (left.Count > 0)
        {
            lines.Add("Saíram: " + string.Join("; ", left) + ".");
        }

        if (!GameListsPlayers)
        {
            lines.Add("(O jogo não lista os jogadores: a presença vem da visão, da conversa e do Studio.)");
        }

        return string.Join("\n", lines);
    }

    // ─── interno ────────────────────────────────────────────────────────────────────────────────

    private static string DescribePerson(PersonView p, DateTimeOffset now)
    {
        var parts = new List<string> { $"visto por {p.Sources}" };
        if (p.LastHeard is { } heard)
        {
            parts.Add($"falou comigo há {Ago(now - heard)} ({p.Messages} mensagem(ns))");
        }
        else
        {
            parts.Add("ainda não falou comigo");
        }

        if (p.LastSpokeTo is { } spoke)
        {
            parts.Add($"falei com ele(a) há {Ago(now - spoke)}");
        }

        if (p.GreetedAt is null && p.LastSpokeTo is null)
        {
            parts.Add("não cumprimentado");
        }

        if (p.Unanswered > 0)
        {
            parts.Add($"{p.Unanswered} tentativa(s) minha(s) sem resposta");
        }

        if (p.NeedsDistance)
        {
            parts.Add("precisa de espaço");
        }

        if (p.MovedAway)
        {
            parts.Add("se afastou");
        }

        if (p.Distance is { } distance)
        {
            parts.Add($"a {distance:0} m");
        }

        return $"{p.Name} ({string.Join(", ", parts)})";
    }

    private static Person Touch(string name, DateTimeOffset now)
    {
        var anonymous = IsSomeone(name);
        var key = anonymous ? Someone : Clean(name);
        if (!Known.TryGetValue(key, out var p))
        {
            p = new Person(key, anonymous, now);
            Known[key] = p;
        }

        return p;
    }

    private static Person? Find(string? name) =>
        IsSomeone(name) ? Known.GetValueOrDefault(Someone) : Known.GetValueOrDefault(Clean(name));

    private static bool IsPresent(Person p, DateTimeOffset now) =>
        (p.GameSeen is { } game && now - game < GameMemory)
        || (p.VisionSeen is { } seen && now - seen < VisionMemory())
        || (p.TalkSeen is { } talk && now - talk < TalkMemory)
        || (p.StudioSeen is { } studio && now - studio < StudioMemory);

    private static TimeSpan VisionMemory()
    {
        var three = Settings.Current.VisionInterval * 3;
        return three > TimeSpan.FromSeconds(30) ? three : TimeSpan.FromSeconds(30);
    }

    private static PersonView View(Person p, DateTimeOffset now)
    {
        var sources = new List<string>();
        if (p.GameSeen is { } game && now - game < GameMemory)
        {
            sources.Add("jogo");
        }

        if (p.VisionSeen is { } seen && now - seen < VisionMemory())
        {
            sources.Add("visão");
        }

        if (p.TalkSeen is { } talk && now - talk < TalkMemory)
        {
            sources.Add("conversa");
        }

        if (p.StudioSeen is { } studio && now - studio < StudioMemory)
        {
            sources.Add("Studio");
        }

        return new PersonView(
            p.Name,
            p.Anonymous,
            sources.Count > 0,
            sources.Count > 0 ? string.Join("+", sources) : "ninguém (saiu)",
            p.FirstSeen,
            p.LastHeard,
            p.LastSpokeTo,
            p.GreetedAt,
            p.Unanswered,
            p.SpaceUntil,
            p.SpaceGiven,
            p.NeedsDistance,
            p.MovedAway,
            p.Distance,
            p.Messages);
    }
}
