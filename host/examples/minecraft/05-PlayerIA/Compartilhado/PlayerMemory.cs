// PlayerMemory — a MEMÓRIA PERSISTENTE do Player IA: o PROGRESSO entre sessões, os LUGARES, onde ACHOU cada coisa e as
// LIÇÕES do nível 4.
//
// Duas memórias com o mesmo nome ("Jogador"):
// - World(ctx)  = ctx.Memory("Jogador")               → POR MUNDO (o save ou o servidor):
//     fatos "progresso" (a frase: "tenho picareta de pedra; faltam 3 ferros para a picareta de ferro; diamantes 0/3"),
//     "objetivo" (o objetivo da última sessão), "lugar:<nome>" (mesa, fornalha, abrigo, caverna... — [x, y, z]),
//     "achado:<alvo>" (onde achou ferro, diamante... — [x, y, z]), "mortes", "objetivoCumprido";
//     "explorado" (a TRILHA das expedições: [x, z, x, z...], as paradas de ~56 em ~56 m) e "vazio:<alvo>" (onde procurou
//     <alvo> num raio de 64 m e não tinha — a região sem árvore do deserto, por exemplo): a próxima expedição escolhe uma
//     direção longe dos dois (o mod não informa o bioma; a região "vazia" faz esse papel);
//     episódios com o dia do jogo: plano cumprido ou que falhou (e por quê), achados, mortes, reflexões;
// - Global(ctx) = ctx.Memory("Jogador", global: true) → vale em TODOS os mundos: as LIÇÕES do nível 4 (tipo "licao",
//     gravadas pelo próprio ModBridge: Cerebros/PlayerMind.cs liga a reflexão com Character = "Jogador") e as frases do
//     que o reflexo de combate aprendeu ("Aprendi: contra creeper perto, recuar costuma dar certo").
// Ao começar, o Principal lê o "progresso" da última vez e conta no chat ("Da última vez: ..."); o sistema de utilidade
// não depende disso (ele olha a mochila de verdade), mas a IA usa no pedido.
// Arquivos (formato "json"): .state/memoria/<mundo>/Jogador.json e .state/memoria/_global/Jogador.json — dá para abrir e
// até editar com o projeto parado.

public static class PlayerMemory
{
    /// <summary>A chave da memória (e o "Character" das lições do nível 4).</summary>
    public const string Name = "Jogador";

    public const string ProgressKey = "progresso";
    public const string ObjectiveKey = "objetivo";
    public const string PlacePrefix = "lugar:";
    public const string FoundPrefix = "achado:";
    public const string DeathsKey = "mortes";
    public const string GoalDoneKey = "objetivoCumprido";
    public const string ExploredKey = "explorado";
    public const string EmptyPrefix = "vazio:";

    /// <summary>Pontos guardados na trilha das expedições e em cada região "vazia".</summary>
    private const int MaxTrail = 120;
    private const int MaxEmpty = 60;

    /// <summary>Dois pontos mais perto que isto viram um só (m).</summary>
    private const double TrailSpacing = 24;

    /// <summary>A memória deste mundo.</summary>
    public static CharacterMemory World(ScriptContext ctx) => ctx.Memory(Name);

    /// <summary>A memória de todos os mundos (lições).</summary>
    public static CharacterMemory Global(ScriptContext ctx) => ctx.Memory(Name, global: true);

    /// <summary>Um episódio na memória do mundo, com o dia do jogo.</summary>
    public static void Note(ScriptContext ctx, string text, string kind, double importance)
    {
        try
        {
            World(ctx).Remember(text, kind: kind, importance: importance, source: "jogo", gameDay: Hero.Day);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ctx.Log.Debug($"não deu para lembrar \"{text}\": {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ lugares e achados

    /// <summary>Guarda um lugar ("mesa", "fornalha", "abrigo", "caverna"...).</summary>
    public static void MarkPlace(ScriptContext ctx, string name, Vec3 where) =>
        World(ctx).SetFact(PlacePrefix + PlayerItems.Key(name), Point(where));

    /// <summary>Onde fica um lugar lembrado, ou nulo.</summary>
    public static Vec3? Place(ScriptContext ctx, string name) => Read(World(ctx), PlacePrefix + PlayerItems.Key(name));

    /// <summary>Esquece um lugar (a mesa foi recolhida...).</summary>
    public static void ForgetPlace(ScriptContext ctx, string name) => World(ctx).RemoveFact(PlacePrefix + PlayerItems.Key(name));

    /// <summary>Os nomes dos lugares lembrados neste mundo.</summary>
    public static IReadOnlyList<string> PlaceNames(ScriptContext ctx) =>
        World(ctx).Facts.Keys.Where(k => k.StartsWith(PlacePrefix, StringComparison.Ordinal)).Select(k => k[PlacePrefix.Length..]).ToList();

    /// <summary>Achou <paramref name="target"/> (ferro, diamante, caverna...) em <paramref name="where"/>.</summary>
    public static void Found(ScriptContext ctx, string target, string label, Vec3 where)
    {
        var key = FoundPrefix + PlayerItems.Key(target);
        var memory = World(ctx);
        var before = Read(memory, key);
        memory.SetFact(key, Point(where));
        if (before is null || before.DistanceTo(where) > 24)
        {
            Note(ctx, $"Achei {label} em ({where.X:0}, {where.Y:0}, {where.Z:0}).", "achado", 0.6);
        }
    }

    /// <summary>Onde achou <paramref name="target"/> a até <paramref name="max"/> m daqui, ou nulo.</summary>
    public static Vec3? FoundNear(ScriptContext ctx, string target, Vec3 here, double max) =>
        Read(World(ctx), FoundPrefix + PlayerItems.Key(target)) is { } spot && spot.DistanceTo(here) <= max ? spot : null;

    /// <summary>O lugar lembrado não tem mais o alvo: esquece.</summary>
    public static void ForgetFound(ScriptContext ctx, string target) => World(ctx).RemoveFact(FoundPrefix + PlayerItems.Key(target));

    /// <summary>Onde achou <paramref name="target"/> pela última vez, a qualquer distância (a expedição vai para lá), ou nulo.</summary>
    public static Vec3? FoundAt(ScriptContext ctx, string target) => Read(World(ctx), FoundPrefix + PlayerItems.Key(target));

    // ------------------------------------------------------------------ expedições: a trilha e as regiões sem o alvo

    /// <summary>Uma parada de expedição (a trilha: as próximas escolhem outra direção).</summary>
    public static void Explored(ScriptContext ctx, Vec3 where) => AddPoint(ctx, ExploredKey, where, MaxTrail);

    /// <summary>Procurou <paramref name="target"/> aqui (até 64 m) e não tinha.</summary>
    public static void NoneHere(ScriptContext ctx, string target, Vec3 where) => AddPoint(ctx, EmptyPrefix + PlayerItems.Key(target), where, MaxEmpty);

    /// <summary>A trilha das expedições (pontos no plano: y = 0).</summary>
    public static IReadOnlyList<Vec3> ExploredPoints(ScriptContext ctx) => Trail(World(ctx), ExploredKey);

    /// <summary>Onde já procurou <paramref name="target"/> e não tinha (pontos no plano: y = 0).</summary>
    public static IReadOnlyList<Vec3> EmptyPoints(ScriptContext ctx, string target) => Trail(World(ctx), EmptyPrefix + PlayerItems.Key(target));

    private static void AddPoint(ScriptContext ctx, string key, Vec3 where, int max)
    {
        try
        {
            var memory = World(ctx);
            var points = memory.GetFact<double[]>(key)?.ToList() ?? [];
            var flat = new Vec3(where.X, 0, where.Z);
            for (var i = 0; i + 1 < points.Count; i += 2)
            {
                if (new Vec3(points[i], 0, points[i + 1]).DistanceTo(flat) < TrailSpacing)
                {
                    return; // já anotado
                }
            }

            points.Add(Math.Round(where.X, 1));
            points.Add(Math.Round(where.Z, 1));
            while (points.Count > max * 2)
            {
                points.RemoveRange(0, 2); // os mais velhos saem
            }

            memory.SetFact(key, points.ToArray());
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ctx.Log.Debug($"não deu para lembrar a trilha ({key}): {ex.Message}");
        }
    }

    private static IReadOnlyList<Vec3> Trail(CharacterMemory memory, string key)
    {
        var points = memory.GetFact<double[]>(key) ?? [];
        var list = new List<Vec3>(points.Length / 2);
        for (var i = 0; i + 1 < points.Length; i += 2)
        {
            list.Add(new Vec3(points[i], 0, points[i + 1]));
        }

        return list;
    }

    // ------------------------------------------------------------------ progresso

    /// <summary>
    /// O progresso em uma frase, pelo inventário de agora e pelo objetivo: "tenho picareta de pedra; faltam 3 ferros para a
    /// picareta de ferro; diamantes 0/3".
    /// </summary>
    public static string Progress(ScriptContext ctx)
    {
        var inv = Hero.Inventory;
        if (inv is null)
        {
            return "ainda não sei o que carrego";
        }

        var tier = PlayerItems.PickaxeTier(inv);
        var parts = new List<string> { tier == 0 ? "ainda sem picareta" : $"tenho {PlayerItems.TierLabel(tier)}" };
        var y = Hero.Position?.Y;
        switch (PlayerOptions.Objective(ctx))
        {
            case PlayerOptions.Diamond:
                var diamonds = PlayerItems.Count(inv, "diamante");
                if (tier < 1)
                {
                    parts.Add($"faltam {Math.Max(0, 3 - PlayerItems.Count(inv, "madeira"))} troncos para a picareta de madeira");
                }
                else if (tier < 2)
                {
                    parts.Add($"faltam {Math.Max(0, 3 - PlayerItems.Count(inv, "pedra"))} pedras para a picareta de pedra");
                }
                else if (tier < 3)
                {
                    var iron = PlayerItems.Count(inv, "ferro");
                    parts.Add(iron >= 3 ? "já tenho o ferro: falta fundir e fazer a picareta de ferro" : $"faltam {3 - iron} ferros para a picareta de ferro");
                }
                else if (diamonds < PlayerGoals.DiamondGoal && y is { } height && height > PlayerGoals.DiamondLayer + 8)
                {
                    parts.Add($"falta descer até a camada do diamante (estou em y={height:0}, a meta é y≈{PlayerGoals.DiamondLayer})");
                }

                parts.Add($"diamantes {diamonds}/{PlayerGoals.DiamondGoal}");
                break;

            case PlayerOptions.Resources:
                parts.Add(string.Join(", ", PlayerPlans.StockTargets.Select(t => $"{t.Label} {PlayerItems.Count(inv, t.Key)}/{t.Amount}")));
                break;

            case PlayerOptions.Shelter:
                parts.Add($"blocos para abrigo: {PlayerItems.Count(inv, "blocos")}; comida: {PlayerItems.Count(inv, "comida")}");
                break;

            case PlayerOptions.Explore:
                parts.Add($"lugares conhecidos: {PlaceNames(ctx).Count}");
                break;

            default:
                var text = PlayerOptions.ObjectiveText(ctx);
                parts.Add(text.Length > 0 ? $"objetivo livre: \"{text}\"" : "objetivo livre (sem texto)");
                break;
        }

        return string.Join("; ", parts);
    }

    /// <summary>Grava o progresso se mudou (e um episódio). Devolve a frase nova, ou nulo se não mudou.</summary>
    public static string? SaveProgress(ScriptContext ctx)
    {
        if (Hero.Inventory is null)
        {
            return null;
        }

        var memory = World(ctx);
        var now = Progress(ctx);
        var before = memory.GetFact<string>(ProgressKey);
        memory.SetFact(ObjectiveKey, PlayerOptions.Objective(ctx));
        if (string.Equals(now, before, StringComparison.Ordinal))
        {
            return null;
        }

        memory.SetFact(ProgressKey, now);
        Note(ctx, $"Progresso: {now}.", "progresso", 0.5);
        return now;
    }

    /// <summary>O progresso da última sessão (nulo = nunca jogou neste mundo).</summary>
    public static string? LastProgress(ScriptContext ctx) => World(ctx).GetFact<string>(ProgressKey);

    /// <summary>O objetivo da última sessão (nulo = nenhum).</summary>
    public static string? LastObjective(ScriptContext ctx) => World(ctx).GetFact<string>(ObjectiveKey);

    /// <summary>As lições do nível 4 (e o que o reflexo aprendeu), em texto para o pedido à IA ("" = nenhuma).</summary>
    public static string Lessons(ScriptContext ctx)
    {
        try
        {
            return ReflectionLessons.Describe(Global(ctx));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return string.Empty;
        }
    }

    /// <summary>Morreu: conta, lembra onde e de quê.</summary>
    public static long Died(ScriptContext ctx, string cause, Vec3? where)
    {
        var memory = World(ctx);
        var deaths = memory.GetFact<long>(DeathsKey) + 1;
        memory.SetFact(DeathsKey, deaths);
        var place = where is null ? string.Empty : $" em ({where.X:0}, {where.Y:0}, {where.Z:0})";
        Note(ctx, $"Morri{place} ({cause}). Perdi o que carregava; o progresso era: {LastProgress(ctx) ?? "nenhum"}.", "morte", 0.8);
        return deaths;
    }

    /// <summary>O objetivo foi cumprido (uma vez por objetivo e mundo).</summary>
    public static bool GoalDone(ScriptContext ctx, string objective)
    {
        var memory = World(ctx);
        var key = $"{GoalDoneKey}:{objective}";
        if (memory.GetFact<bool>(key))
        {
            return false;
        }

        memory.SetFact(key, true);
        Note(ctx, $"Cumpri o objetivo \"{PlayerOptions.ObjectiveLabel(objective)}\"!", "objetivo", 0.9);
        return true;
    }

    private static double[] Point(Vec3 p) => [Math.Round(p.X, 1), Math.Round(p.Y, 1), Math.Round(p.Z, 1)];

    private static Vec3? Read(CharacterMemory memory, string key) =>
        memory.GetFact<double[]>(key) is { Length: 3 } v ? new Vec3(v[0], v[1], v[2]) : null;
}
