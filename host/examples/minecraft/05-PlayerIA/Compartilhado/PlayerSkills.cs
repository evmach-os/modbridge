// PlayerSkills — as HABILIDADES do jogador (ctx.Plans.RegisterSkill) e as CONDIÇÕES das receitas (RegisterCondition).
//
// Os NOMES são os mesmos das habilidades do parceiro com IA (nativo "parceiro-ia"): uma receita escrita para um serve de
// ponto de partida para o outro. A diferença é quem faz: aqui é o PRÓPRIO JOGADOR, pelo piloto automático do mod
// (Compartilhado/PlayerWork.cs sobre Compartilhado/Autopilot.cs).
//
// | Habilidade    | Argumentos (pt-BR)                       | O que faz                                                    |
// |---------------|------------------------------------------|--------------------------------------------------------------|
// | ir_ate        | lugar | x, y, z; chegar; cavar; construir | vai até um lugar lembrado ou coordenada, recalculando o caminho |
// | minerar       | alvo, quantidade, raio                   | scan perto → caminho → quebra (N blocos a mais); raio > 64 = expedição; "abrigo" abre o abrigo |
// | obter         | alvo, quantidade                         | a cadeia completa: ferramenta, anéis 16→64, melhor lugar, EXPEDIÇÃO (superfície) ou escada/túnel (fica com PELO MENOS N) |
// | fabricar      | item, quantidade, recolher_mesa          | coloca a bancada se precisar (e recolhe), faz o que faltar e fabrica |
// | fundir        | item, quantidade                         | combustível + fornalha perto (fabrica/coloca) e funde        |
// | colocar       | bloco, onde (frente/acima/abaixo/cercar) | põe um bloco; "cercar" fecha um abrigo 1x1                   |
// | comer         | item, cacar                              | come até satisfeito; sem comida, recolhe do chão e caça      |
// | coletar       | raio                                     | anda por cima dos itens no chão                              |
// | procurar      | alvo, distancia                          | acha um lugar NOVO (caverna, ravina, montanha, lugar) ou um material e vai até lá; além de 64 m, em expedição |
// | cavar_escada  | profundidade | ate_y                     | escada para baixo, degrau a degrau                           |
// | esperar       | segundos, ate                            | espera (ou até uma condição: "dia", "vida>=80")              |
//
// Condições (para "pular_se"/"pronto_quando" das receitas; "!" na frente nega):
//   tem:<item>[op n]  mochila e mãos ("tem:ferro>=3", "tem:picareta_pedra" = de pedra ou melhor, "tem:comida");
//   noite, dia        pela hora do jogo; escuro = entardecer ou noite ("!escuro" = já amanheceu); vida<op><pct> ("vida>=50"); fome<op><0-20> ("fome>=18");
//   altura<op><y>     onde estão os pés ("altura<=-50"); abrigado (fechado num abrigo).
// As condições olham o estado guardado em Hero (lido a cada 1 s e depois de cada habilidade).
//
// EXPEDIÇÃO (Compartilhado/PlayerWork.cs): ele é o próprio jogador — nada o prende a 64 m do começo. O que não existe por
// perto (madeira no deserto, animais, um lugar novo) ele vai buscar longe, em trechos, até o teto da opção "expedicaoMax"
// (padrão 1000 m; 0 = sem teto). O mod limita o scan a 64 m e o caminho a 128 m por pedido: a expedição encadeia trechos.
//
// Cada habilidade: confere o que o jogo deixa (sem o piloto automático = falha com o motivo, nunca erro de script),
// repassa o andamento do jogo ao passo (player.task_progress → Report) e lê o inventário de novo no fim.

using System.Globalization;
using System.Text.RegularExpressions;

public static class PlayerSkills
{
    public const string GoTo = "ir_ate";
    public const string Mine = "minerar";
    public const string Obtain = "obter";
    public const string Craft = "fabricar";
    public const string Smelt = "fundir";
    public const string Place = "colocar";
    public const string Eat = "comer";
    public const string Collect = "coletar";
    public const string Search = "procurar";
    public const string Stairs = "cavar_escada";
    public const string Wait = "esperar";

    /// <summary>Registra as habilidades e as condições (no começo de cada versão do projeto).</summary>
    public static void Register(ScriptContext ctx)
    {
        var plans = ctx.Plans;
        plans.RegisterSkill(GoTo, "Vai até um lugar lembrado (lugar: mesa, fornalha, abrigo, caverna_1...) ou uma coordenada (x, y, z), recalculando o caminho no meio.",
            (s, a, ct) => Guard(s, GoTo, () => GoToAsync(s, a, ct)));
        plans.RegisterSkill(Mine, "Minera blocos de um alvo JÁ por perto (alvo: madeira, pedra, carvão, ferro, diamante, terra... ou um ID; quantidade = blocos a mais; raio, padrão 24; acima de 64, sai em expedição até o raio). alvo \"abrigo\" abre o abrigo.",
            (s, a, ct) => Guard(s, Mine, () => MineAsync(s, a, ct)));
        plans.RegisterSkill(Obtain, "A cadeia COMPLETA para ficar com pelo menos N de um recurso: faz a picareta que faltar, procura em anéis até 64 m, vai a cavernas/ravinas; sem achar por perto, sai em EXPEDIÇÃO (anda longe até achar) — minério de subsolo, cava escada e túneis (alvo: madeira, pedra, carvão, ferro, cobre, ouro, diamante, terra, comida; quantidade).",
            (s, a, ct) => Guard(s, Obtain, () => PlayerWork.ObtainAsync(s, Text(a, "alvo") ?? string.Empty, Math.Clamp(Int(a, "quantidade", 1), 1, 64), ct)));
        plans.RegisterSkill(Craft, "Fabrica um item (item: mesa, fornalha, tocha, gravetos, tábuas, picareta de madeira/pedra/ferro, espada de ferro, baú... ou um ID; quantidade). Coloca a mesa de trabalho se precisar e faz os ingredientes que faltarem.",
            (s, a, ct) => Guard(s, Craft, () => CraftAsync(s, a, ct)));
        plans.RegisterSkill(Smelt, "Funde na fornalha (item: ferro, ouro, cobre, areia, pedra, madeira, carne... ou um ID; quantidade). Fabrica e coloca a fornalha se precisar; combustível da mochila.",
            (s, a, ct) => Guard(s, Smelt, () => SmeltAsync(s, a, ct)));
        plans.RegisterSkill(Place, "Coloca um bloco que carrega (bloco: tocha, mesa, fornalha, pedra, terra, blocos...; onde: frente, acima, abaixo ou cercar = fecha um abrigo 1x1 em volta).",
            (s, a, ct) => Guard(s, Place, () => PlayerWork.PlaceAsync(s, Text(a, "bloco") ?? "blocos", Text(a, "onde") ?? "frente", ct)));
        plans.RegisterSkill(Eat, "Come até ficar satisfeito (item opcional). Sem comida, recolhe o que está no chão e, com cacar (padrão sim), caça um animal.",
            (s, a, ct) => Guard(s, Eat, () => PlayerWork.EatAsync(s, Text(a, "item"), Bool(a, "cacar", true), ct)));
        plans.RegisterSkill(Collect, "Recolhe os itens no chão até um raio (raio, padrão 8 m).",
            (s, a, ct) => Guard(s, Collect, () => CollectAsync(s, a, ct)));
        plans.RegisterSkill(Search, "Acha um lugar NOVO e vai até lá (alvo: caverna, ravina, montanha, lugar = qualquer um) — ou onde um material está à vista (alvo: ferro, carvão...). distancia: até quantos metros (padrão: o teto da expedição; até 64 só olha em volta, além disso sai em expedição). Lembra o lugar.",
            (s, a, ct) => Guard(s, Search, () => PlayerWork.SearchAsync(s, Text(a, "alvo") ?? "caverna", SearchDistance(s.Ctx, a), ct)));
        plans.RegisterSkill(Stairs, "Cava uma escada para baixo, degrau a degrau (profundidade: quantos blocos, padrão 16; ou ate_y: até que altura, ex.: -54 para a camada do diamante).",
            (s, a, ct) => Guard(s, Stairs, () => StairsAsync(s, a, ct)));
        plans.RegisterSkill(Wait, "Espera (segundos, padrão 10, até 900) — ou até uma condição (ate: dia, noite, vida>=80...).",
            (s, a, ct) => Guard(s, Wait, () => PlayerWork.WaitAsync(s, Dbl(a, "segundos", 10), Text(a, "ate"), ct)));

        plans.RegisterCondition("tem", (_, arg) => PlayerConditions.HasItem(arg));
        plans.RegisterCondition("noite", (_, _) => Hero.IsNight);
        plans.RegisterCondition("dia", (_, _) => !Hero.IsNight);
        plans.RegisterCondition("escuro", (_, _) => Hero.IsDusk);
        plans.RegisterCondition("vida", (_, arg) => PlayerConditions.Compare(Hero.Health * 100, arg));
        plans.RegisterCondition("fome", (_, arg) => PlayerConditions.Compare(Hero.FoodPoints, arg));
        plans.RegisterCondition("altura", (_, arg) => Hero.Position is { } p && PlayerConditions.Compare(p.Y, arg));
        plans.RegisterCondition("abrigado", (_, _) => Hero.Sheltered);
        // Picareta do material pedido OU MELHOR ("picareta:pedra" vale com uma de ferro); e as combinações que a lista
        // "pular_se" (que é E) não expressa: já tenho o que este passo iria buscar?
        plans.RegisterCondition("picareta", (_, arg) => PlayerConditions.PickaxeAtLeast(arg));
        plans.RegisterCondition("madeira_suficiente", (_, _) => PlayerConditions.PickaxeAtLeast("pedra")
            || (PlayerConditions.PickaxeAtLeast("madeira")
                && (PlayerConditions.HasItem("graveto>=2") || PlayerConditions.HasItem("tabuas>=2") || PlayerConditions.HasItem("madeira>=1"))));
        plans.RegisterCondition("pedra_suficiente", (_, _) => PlayerConditions.PickaxeAtLeast("pedra")
            || PlayerConditions.HasItem("pedra>=3"));
    }

    // ------------------------------------------------------------------ as habilidades

    private static async Task<SkillResult> GoToAsync(ISkillContext s, ActionArgs a, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (Autopilot.Missing(ctx, drive: true, plan: true) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        Vec3? target;
        string label;
        if (Text(a, "lugar") is { } place)
        {
            target = PlayerMemory.Place(ctx, place);
            label = place;
            if (target is null)
            {
                var known = PlayerMemory.PlaceNames(ctx);
                return SkillResult.Fail($"não lembro de nenhum lugar \"{place}\"{(known.Count > 0 ? $" (conheço: {string.Join(", ", known)})" : string.Empty)}");
            }
        }
        else if (a.ContainsKey("x") && a.ContainsKey("z"))
        {
            var here = Hero.Position;
            target = new Vec3(Dbl(a, "x", 0), Dbl(a, "y", here?.Y ?? 64), Dbl(a, "z", 0));
            label = $"({target.X:0}, {target.Y:0}, {target.Z:0})";
        }
        else
        {
            return SkillResult.Fail("diga o lugar (lugar: mesa) ou a coordenada (x, y, z)");
        }

        var went = await PlayerWork.GoToAsync(s, target, Dbl(a, "chegar", 1.5), label, ct, Bool(a, "cavar", true), Bool(a, "construir", true));
        return went.Success ? SkillResult.Ok($"cheguei em {label}") : SkillResult.Fail(went.Reason ?? $"não cheguei em {label}");
    }

    private static async Task<SkillResult> MineAsync(ISkillContext s, ActionArgs a, CancellationToken ct)
    {
        var ctx = s.Ctx;
        var alvo = Text(a, "alvo") ?? string.Empty;
        if (PlayerItems.Key(alvo) == "abrigo")
        {
            return await PlayerWork.BreakShelterAsync(s, ct);
        }

        if (Autopilot.Missing(ctx, drive: true, plan: true) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        var target = PlayerItems.ObtainTargetFor(alvo);
        if (target is null || target.Key == "comida")
        {
            return SkillResult.Fail($"não sei minerar \"{alvo}\" (ex.: madeira, pedra, carvão, ferro, diamante, terra ou um ID)");
        }

        var inv = await Hero.RefreshInventoryAsync(ctx, ct);
        if (PlayerItems.PickaxeTier(inv) < target.Tier)
        {
            var tool = await PlayerWork.EnsurePickaxeAsync(s, target.Tier, ct);
            if (!tool.Success)
            {
                return SkillResult.Fail($"preciso de {PlayerItems.TierLabel(target.Tier)} para {target.Label}: {tool.Reason}");
            }
        }

        var before = PlayerItems.Count(Hero.Inventory, target.CountKey);
        var goal = before + Math.Clamp(Int(a, "quantidade", 1), 1, 64);
        var radius = Math.Clamp(Dbl(a, "raio", 24), 4, Math.Max(4, PlayerOptions.ExpeditionLimit(ctx)));
        var scan = await Autopilot.ScanAsync(ctx, target.Scan, Math.Min(radius, PlayerWork.ScanReach), sites: false, ct);
        int have;
        string? reason = null;
        if (scan.Blocks.Count == 0)
        {
            if (radius <= PlayerWork.ScanReach)
            {
                return SkillResult.Fail($"nenhum {target.Label} à vista em {radius:0} m");
            }

            // O raio passa do scan (64 m): expedição até o raio.
            PlayerWork.Expedition trip;
            (have, trip) = await PlayerWork.MineFarAsync(s, target, goal, radius, PlayerWork.StepDeadline(s), ct);
            reason = trip.Found ? null : $"expedição: {trip.Reason}";
        }
        else
        {
            Vec3? where;
            (have, reason, where) = await PlayerWork.MineHitsAsync(s, target, scan.Blocks, goal, ct);
            if (where is not null)
            {
                PlayerMemory.Found(ctx, target.Key, target.Label, where);
            }
        }

        return have >= goal
            ? SkillResult.Ok($"minerei {have - before} de {target.Label}", PlayerWork.Data(("tem", have)))
            : SkillResult.Fail($"minerei {have - before} de {goal - before} de {target.Label}{(reason is null ? string.Empty : $" ({reason})")}", PlayerWork.Data(("tem", have)));
    }

    // "distancia" do procurar: o que veio, senão o teto da expedição (sem teto = infinito).
    private static double SearchDistance(ScriptContext ctx, ActionArgs a)
    {
        var limit = PlayerOptions.ExpeditionLimit(ctx);
        return a.ContainsKey("distancia") ? Math.Clamp(Dbl(a, "distancia", limit), 16, Math.Max(16, limit)) : limit;
    }

    private static async Task<SkillResult> CraftAsync(ISkillContext s, ActionArgs a, CancellationToken ct)
    {
        var inv = await Hero.RefreshInventoryAsync(s.Ctx, ct);
        var item = Text(a, "item") ?? string.Empty;
        var id = PlayerItems.CraftIdFor(item, inv);
        if (id is null)
        {
            return SkillResult.Fail($"não sei fabricar \"{item}\" (ex.: mesa, fornalha, tocha, gravetos, picareta de pedra ou um ID)");
        }

        return await PlayerWork.CraftItemAsync(s, id, Math.Clamp(Int(a, "quantidade", 1), 1, 64), 0, Bool(a, "recolher_mesa", true), ct);
    }

    private static async Task<SkillResult> SmeltAsync(ISkillContext s, ActionArgs a, CancellationToken ct)
    {
        var inv = await Hero.RefreshInventoryAsync(s.Ctx, ct);
        var item = Text(a, "item") ?? "ferro";
        var input = PlayerItems.SmeltInputFor(item, inv);
        if (input is null)
        {
            return SkillResult.Fail($"não sei fundir \"{item}\" (ex.: ferro, ouro, cobre, areia, pedra, madeira, carne ou um ID)");
        }

        var count = Math.Clamp(Int(a, "quantidade", 1), 1, 64);
        if (PlayerItems.SmeltOutputFor(input) is { } output && PlayerItems.Count(inv, output) >= count && PlayerItems.Count(inv, input) == 0)
        {
            return SkillResult.Ok($"já tenho {PlayerItems.Count(inv, output)} de {PlayerItems.Label(output)}");
        }

        return await PlayerWork.SmeltAsync(s, input, Math.Min(count, Math.Max(1, PlayerItems.Count(inv, input))), ct);
    }

    private static async Task<SkillResult> CollectAsync(ISkillContext s, ActionArgs a, CancellationToken ct)
    {
        var ctx = s.Ctx;
        if (Autopilot.Missing(ctx, drive: true, plan: false) is { } missing)
        {
            return SkillResult.Fail(missing);
        }

        var radius = Math.Clamp(Dbl(a, "raio", 8), 2, 24);
        s.Report($"recolhendo itens até {radius:0} m");
        var collected = await Autopilot.CollectAsync(ctx, radius, ct);
        if (!collected.Success && !collected.ReasonHas("nothing", "no_items", "nenhum", "vazio"))
        {
            return SkillResult.Fail($"não deu para recolher: {collected.Reason}");
        }

        var items = collected.Event is { } e ? PlayerItems.ReadItems(e.Get("items")) : Array.Empty<ItemAmount>();
        return SkillResult.Ok(items.Count > 0 ? $"recolhi {PlayerItems.Describe(items)}" : "nada para recolher");
    }

    private static async Task<SkillResult> StairsAsync(ISkillContext s, ActionArgs a, CancellationToken ct)
    {
        var here = await Hero.PositionAsync(s.Ctx, ct);
        if (here is null)
        {
            return SkillResult.Fail("não sei onde estou (sem player.query)");
        }

        var y = (int)Math.Floor(here.Y + 0.001);
        var targetY = a.ContainsKey("ate_y") ? Int(a, "ate_y", y - 16) : y - Math.Clamp(Int(a, "profundidade", 16), 1, 128);
        targetY = Math.Max(targetY, -58);
        if (y <= targetY)
        {
            return SkillResult.Ok($"já estou em y={y}");
        }

        var dug = await PlayerWork.StaircaseAsync(s, targetY, Math.Max(1, y - targetY) + 4, ct);
        var now = Hero.Position is { } p ? (int)Math.Floor(p.Y + 0.001) : y;
        if (now < y)
        {
            PlayerMemory.Note(s.Ctx, $"Desci em escada de y={y} até y={now}.", "escada", 0.4);
        }

        return dug.Success
            ? SkillResult.Ok($"desci até y={now}", PlayerWork.Data(("y", now)))
            : SkillResult.Fail($"{dug.Reason} (desci de y={y} até y={now})", PlayerWork.Data(("y", now)));
    }

    // Toda habilidade passa por aqui: repassa o andamento do jogo ao passo, transforma um "não" do jogo em falha com
    // motivo (nunca erro de script) e lê o inventário no fim (as condições "tem:" olham o estado novo).
    private static async Task<SkillResult> Guard(ISkillContext s, string name, Func<Task<SkillResult>> run)
    {
        var ctx = s.Ctx;
        using var progress = Autopilot.Reporting(s.Report);
        try
        {
            return await run();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ModBridgeException ex)
        {
            var why = Hero.IsDegraded(ex) ? $"o jogo não deixa agora ({ex.Message})" : ex.Message;
            ctx.Log.Info($"{name}: {why}");
            return SkillResult.Fail(why);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException)
        {
            ctx.Log.Warn($"{name}: {ex.GetType().Name}: {ex.Message}");
            return SkillResult.Fail($"erro: {ex.Message}");
        }
        finally
        {
            if (!ctx.IsStopping)
            {
                ctx.Fire(() => RefreshQuietlyAsync(ctx), "reler o inventário");
            }
        }
    }

    private static async Task RefreshQuietlyAsync(ScriptContext ctx)
    {
        try
        {
            await Hero.RefreshInventoryAsync(ctx, ctx.CancellationToken);
        }
        catch (ModBridgeException)
        {
            // Fica a leitura anterior; o Principal relê em 1 s.
        }
    }

    // ------------------------------------------------------------------ argumentos (texto, número, sim/não)

    /// <summary>Um argumento em texto (nulo/vazio = não veio).</summary>
    public static string? Text(ActionArgs a, string key)
    {
        if (!a.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }

        var text = a.TryGet<string>(key, out var s) ? s : Convert.ToString(raw, CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>Um argumento inteiro (aceita número ou texto "3").</summary>
    public static int Int(ActionArgs a, string key, int fallback)
    {
        var value = Dbl(a, key, double.NaN);
        return double.IsFinite(value) ? (int)Math.Round(value) : fallback;
    }

    /// <summary>Um argumento número (aceita número ou texto "1,5"/"1.5").</summary>
    public static double Dbl(ActionArgs a, string key, double fallback)
    {
        if (a.TryGet<double>(key, out var number) && double.IsFinite(number))
        {
            return number;
        }

        return Text(a, key) is { } text
               && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
               && double.IsFinite(parsed)
            ? parsed
            : fallback;
    }

    /// <summary>Um argumento sim/não (aceita true/false, "sim"/"não").</summary>
    public static bool Bool(ActionArgs a, string key, bool fallback)
    {
        if (a.TryGet<bool>(key, out var flag))
        {
            return flag;
        }

        return PlayerItems.Plain(Text(a, key)) switch
        {
            "sim" or "s" or "true" or "1" or "yes" => true,
            "nao" or "n" or "false" or "0" or "no" => false,
            _ => fallback,
        };
    }
}

/// <summary>As condições das receitas (veja o topo de PlayerSkills.cs).</summary>
public static class PlayerConditions
{
    private static readonly Regex Amount = new(@"^\s*(?<what>.+?)\s*(?<op>>=|<=|==|!=|=|>|<)\s*(?<n>-?\d+(?:[.,]\d+)?)\s*$", RegexOptions.CultureInvariant);

    private static readonly Regex Comparison = new(@"^\s*(?<op>>=|<=|==|!=|=|>|<)?\s*(?<n>-?\d+(?:[.,]\d+)?)\s*$", RegexOptions.CultureInvariant);

    /// <summary>"tem": "ferro>=3", "picareta_pedra", "comida", "minecraft:torch<4".</summary>
    /// <summary>"madeira", "pedra", "ferro", "diamante": tem uma picareta desse material ou melhor (usa a contagem por nível do PlayerItems).</summary>
    public static bool PickaxeAtLeast(string? arg)
    {
        var alias = (arg ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "pedra" or "stone" => "picareta_pedra",
            "ferro" or "iron" => "picareta_ferro",
            "diamante" or "diamond" => "picareta_diamante",
            _ => "picareta_madeira",
        };
        return PlayerItems.Count(Hero.Inventory, alias) >= 1;
    }

    public static bool HasItem(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return false;
        }

        var match = Amount.Match(arg);
        if (!match.Success)
        {
            return PlayerItems.Count(Hero.Inventory, arg) >= 1;
        }

        return Apply(PlayerItems.Count(Hero.Inventory, match.Groups["what"].Value), match.Groups["op"].Value, Number(match.Groups["n"].Value));
    }

    /// <summary>"vida", "fome", "altura": <paramref name="arg"/> = "&gt;=50", "&lt;=-50" ou só o número (= "&gt;=").</summary>
    public static bool Compare(double value, string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return value > 0;
        }

        var match = Comparison.Match(arg);
        return match.Success && Apply(value, match.Groups["op"].Success ? match.Groups["op"].Value : ">=", Number(match.Groups["n"].Value));
    }

    /// <summary>Uma condição inteira ("dia", "!noite", "vida>=80", "tem:comida") — para o "esperar até".</summary>
    public static bool Check(string condition)
    {
        var text = condition.Trim();
        var negated = false;
        while (text.StartsWith('!'))
        {
            negated = !negated;
            text = text[1..].TrimStart();
        }

        var end = 0;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }

        var name = PlayerItems.Plain(text[..end]);
        var arg = text[end..].TrimStart(':').Trim();
        var result = name switch
        {
            "tem" => HasItem(arg),
            "noite" => Hero.IsNight,
            "dia" => !Hero.IsNight,
            "escuro" => Hero.IsDusk,
            "vida" => Compare(Hero.Health * 100, arg),
            "fome" => Compare(Hero.FoodPoints, arg),
            "altura" => Hero.Position is { } p && Compare(p.Y, arg),
            "abrigado" => Hero.Sheltered,
            _ => false,
        };
        return negated ? !result : result;
    }

    private static double Number(string text) => double.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static bool Apply(double value, string op, double n) => op switch
    {
        ">=" => value >= n,
        "<=" => value <= n,
        ">" => value > n,
        "<" => value < n,
        "!=" => Math.Abs(value - n) > 1e-9,
        _ => Math.Abs(value - n) < 1e-9,
    };
}
