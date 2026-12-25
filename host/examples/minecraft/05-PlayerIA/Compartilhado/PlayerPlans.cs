// PlayerPlans — as RECEITAS do Player IA: os nomes das que ficam em Planos/*.json (editáveis no Studio, aba "Planos"),
// a receita em CÓDIGO "estoque" (que muda com a mochila), o "chute" do objetivo em texto livre quando a IA não está e o
// leitor dos planos COMPOSTOS pela IA.
//
// Receitas em JSON (Planos/): obter_madeira, obter_pedra, obter_carvao, obter_ferro, picareta_pedra, picareta_ferro,
// fazer_tochas, abrigo_noturno, comer, explorar e chegar_ao_diamante. Cada passo chama uma habilidade
// (Compartilhado/PlayerSkills.cs) e pode ser PULADO por uma condição ("pular_se": ["tem:picareta_pedra"]) — é isso que
// faz o mesmo plano servir no começo do mundo e depois de uma morte ou de uma sessão nova: o que já foi feito é pulado.
// JSON e código coexistem; uma receita JSON com o mesmo nome de uma em código vence.
//
// Planos da IA (nível 3): a ferramenta compor_plano manda os passos como texto, um por ";":
//     obter(alvo: madeira, quantidade: 3); fabricar(item: picareta de madeira); cavar_escada(ate_y: -54)
// (também aceita uma lista JSON [{ "habilidade", "args", "descricao" }]). Só valem habilidades registradas; no máximo 12
// passos. O plano vira um Plan com Origin "ia" e roda como qualquer outro (o nível 4 também confere).

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

public static class PlayerPlans
{
    public const string Wood = "obter_madeira";
    public const string Stone = "obter_pedra";
    public const string Coal = "obter_carvao";
    public const string Iron = "obter_ferro";
    public const string StonePickaxe = "picareta_pedra";
    public const string IronPickaxe = "picareta_ferro";
    public const string Torches = "fazer_tochas";
    public const string Shelter = "abrigo_noturno";
    public const string Eat = "comer";
    public const string Explore = "explorar";
    public const string Diamond = "chegar_ao_diamante";
    public const string Stock = "estoque";

    private const int MaxSteps = 12;

    /// <summary>As metas do estoque (objetivo "recursos"): grupo, nome falado e quantidade.</summary>
    public static readonly (string Key, string Label, int Amount)[] StockTargets =
    [
        ("madeira", "madeira", 16),
        ("pedra", "pedra", 32),
        ("carvao", "carvão", 8),
        ("ferro", "ferro", 8),
    ];

    private static readonly Regex StepText = new(@"^\s*(?<skill>[\p{L}_][\p{L}\p{N}_]*)\s*(\((?<args>.*)\))?\s*$", RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex Number = new(@"\d+", RegexOptions.CultureInvariant);

    /// <summary>Registra as receitas em código (as JSON o ModBridge lê sozinho de Planos/).</summary>
    public static void Register(ScriptContext ctx) =>
        ctx.Plans.RegisterRecipe(Stock, "Junta um estoque de madeira, pedra, carvão e ferro, começando pelo que mais falta (muda com a mochila).", BuildStock);

    // "estoque": um passo "obter" por recurso, do que mais falta para o que menos falta; cada um pula se já tem a meta.
    private static Plan BuildStock(ScriptContext ctx, ActionArgs args)
    {
        var scale = Math.Clamp(PlayerSkills.Dbl(args, "escala", 1), 0.25, 8);
        var inv = Hero.Inventory;
        var steps = StockTargets
            .Select(t => (t.Key, t.Label, Amount: Math.Max(1, (int)Math.Round(t.Amount * scale))))
            .OrderBy(t => (double)PlayerItems.Count(inv, t.Key) / t.Amount)
            .Select(t => new PlanStep(
                t.Key,
                PlayerSkills.Obtain,
                Args(("alvo", t.Key), ("quantidade", t.Amount)),
                $"Juntar {t.Amount} de {t.Label}",
                SkipIf: [$"tem:{t.Key}>={t.Amount}"],
                Timeout: TimeSpan.FromMinutes(8)))
            .Append(new PlanStep("recolher", PlayerSkills.Collect, Args(("raio", 8)), "Recolher o que caiu"))
            .ToList();
        return new Plan(string.Empty, "Juntar um estoque de recursos", steps, PlanOrigins.Recipe, Stock);
    }

    /// <summary>Argumentos de um passo.</summary>
    public static IReadOnlyDictionary<string, object?> Args(params (string Key, object? Value)[] items) =>
        items.ToDictionary(i => i.Key, i => i.Value, StringComparer.Ordinal);

    // ------------------------------------------------------------------ objetivo livre sem IA

    /// <summary>
    /// O objetivo em texto livre → a receita mais parecida, por palavras-chave (sem IA): "diamante" → chegar_ao_diamante;
    /// "picareta de ferro" → picareta_ferro; "ferro", "carvão", "madeira", "pedra", "tocha", "abrigo", "comida",
    /// "explorar". Um número no texto vira a quantidade. Nulo = não reconheceu (o estoque vale).
    /// </summary>
    public static (string Recipe, ActionArgs Args)? Guess(string? text)
    {
        var plain = PlayerItems.Plain(text);
        if (plain.Length == 0)
        {
            return null;
        }

        var amount = Number.Match(plain) is { Success: true } m && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, 64) : (int?)null;
        ActionArgs With(int fallback) => ActionArgs.Of(("quantidade", amount ?? fallback));
        if (plain.Contains("diamante", StringComparison.Ordinal))
        {
            return (Diamond, With(PlayerGoals.DiamondGoal));
        }

        if (plain.Contains("picareta", StringComparison.Ordinal) && plain.Contains("ferro", StringComparison.Ordinal))
        {
            return (IronPickaxe, ActionArgs.Empty);
        }

        if (plain.Contains("picareta", StringComparison.Ordinal))
        {
            return (StonePickaxe, ActionArgs.Empty);
        }

        (string Word, string Recipe, int Amount)[] table =
        [
            ("ferro", Iron, 6), ("carvao", Coal, 8), ("madeira", Wood, 16), ("tronco", Wood, 16), ("arvore", Wood, 16),
            ("pedra", Stone, 32), ("tocha", Torches, 8), ("abrigo", Shelter, 1), ("noite", Shelter, 1),
            ("comida", Eat, 1), ("comer", Eat, 1), ("fome", Eat, 1), ("explor", Explore, 1), ("caverna", Explore, 1),
            ("ravina", Explore, 1),
        ];
        foreach (var (word, recipe, fallback) in table)
        {
            if (plain.Contains(word, StringComparison.Ordinal))
            {
                return (recipe, With(fallback));
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ planos da IA

    /// <summary>
    /// Monta um plano a partir dos passos que a IA escreveu (texto "habilidade(arg: valor, ...); ..." ou lista JSON). Erro
    /// em pt-BR (volta para a IA tentar de novo) se uma habilidade não existe ou não há passos.
    /// </summary>
    public static (Plan? Plan, string? Error) Compose(ScriptContext ctx, string? goal, string? text)
    {
        var known = ctx.Plans.Skills.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return (null, "passos vazios");
        }

        List<(string Skill, Dictionary<string, object?> Args, string? Description)> parsed;
        try
        {
            parsed = raw.StartsWith('[') ? FromJson(raw) : FromText(raw);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return (null, $"não entendi os passos ({ex.Message}); use: habilidade(arg: valor, ...); habilidade(...)");
        }

        if (parsed.Count == 0)
        {
            return (null, "nenhum passo; use: habilidade(arg: valor, ...); habilidade(...)");
        }

        if (parsed.Count > MaxSteps)
        {
            return (null, $"passos demais ({parsed.Count}); no máximo {MaxSteps}");
        }

        var unknown = parsed.Select(p => p.Skill).Where(s => !known.Contains(s)).Distinct().ToList();
        if (unknown.Count > 0)
        {
            return (null, $"habilidade desconhecida: {string.Join(", ", unknown)}; as que existem: {string.Join(", ", known.Order())}");
        }

        var steps = parsed.Select((p, i) => new PlanStep(
                $"passo{i + 1}",
                p.Skill,
                p.Args,
                string.IsNullOrWhiteSpace(p.Description) ? Describe(p.Skill, p.Args) : p.Description!.Trim(),
                Timeout: p.Skill is PlayerSkills.Stairs or PlayerSkills.Obtain ? TimeSpan.FromMinutes(15) : (TimeSpan?)null))
            .ToList();
        var title = string.IsNullOrWhiteSpace(goal) ? "Plano da IA" : goal.Trim();
        return (new Plan(string.Empty, title, steps, PlanOrigins.Ai), null);
    }

    /// <summary>As receitas (nome: descrição), para o pedido à IA.</summary>
    public static string DescribeRecipes(ScriptContext ctx) =>
        string.Join("\n", ctx.Plans.Recipes.Where(r => r.Error is null).Select(r => $"- {r.Name}: {r.Description}"));

    /// <summary>As habilidades (nome: descrição), para a IA compor planos.</summary>
    public static string DescribeSkills(ScriptContext ctx) =>
        string.Join("\n", ctx.Plans.Skills.Select(s => $"- {s.Name}: {s.Description}"));

    /// <summary>Os padrões de uma receita quando a IA (ou o sistema de utilidade) não diz a quantidade.</summary>
    public static ActionArgs DefaultArgs(string recipe, int? quantity) => recipe switch
    {
        Diamond => ActionArgs.Of(("quantidade", quantity ?? PlayerGoals.DiamondGoal)),
        Wood => ActionArgs.Of(("quantidade", quantity ?? 16)),
        Stone => ActionArgs.Of(("quantidade", quantity ?? 32)),
        Coal => ActionArgs.Of(("quantidade", quantity ?? 8)),
        Iron => ActionArgs.Of(("quantidade", quantity ?? 6)),
        Torches => ActionArgs.Of(("quantidade", quantity ?? 8)),
        _ => quantity is { } q ? ActionArgs.Of(("quantidade", q)) : ActionArgs.Empty,
    };

    private static string Describe(string skill, IReadOnlyDictionary<string, object?> args)
    {
        var parts = args.Where(a => a.Value is not null).Select(a => $"{a.Key}: {PlanValue(a.Value)}");
        var list = string.Join(", ", parts);
        return list.Length == 0 ? skill : $"{skill} ({list})";
    }

    private static string PlanValue(object? value) => value switch
    {
        null => string.Empty,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    // "obter(alvo: madeira, quantidade: 3); fabricar(item: mesa)" (também "obter alvo=madeira quantidade=3").
    private static List<(string, Dictionary<string, object?>, string?)> FromText(string text)
    {
        var result = new List<(string, Dictionary<string, object?>, string?)>();
        foreach (var piece in text.Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var line = piece.TrimStart('-', '*', ' ', '\t').Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var match = StepText.Match(line);
            string skill;
            string argText;
            if (match.Success)
            {
                skill = match.Groups["skill"].Value;
                argText = match.Groups["args"].Value;
            }
            else
            {
                var space = line.IndexOf(' ');
                if (space <= 0)
                {
                    throw new FormatException($"passo sem habilidade: \"{line}\"");
                }

                skill = line[..space];
                argText = line[(space + 1)..];
            }

            // "item: picareta de madeira, quantidade: 1" separa por vírgula (o valor pode ter espaços); "alvo=madeira
            // quantidade=3" (sem vírgula nem dois-pontos), por espaço.
            var args = new Dictionary<string, object?>(StringComparer.Ordinal);
            var separators = argText.Contains(',') || argText.Contains(':') ? new[] { ',' } : new[] { ' ', '\t' };
            foreach (var pair in argText.Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var cut = pair.IndexOfAny(new[] { ':', '=' });
                if (cut <= 0)
                {
                    // Sem nome ("obter(ferro, 3)"): o primeiro texto é o alvo/item, o primeiro número a quantidade.
                    var loose = Value(pair);
                    var key = loose is double ? "quantidade" : skill is PlayerSkills.Craft or PlayerSkills.Smelt or PlayerSkills.Eat ? "item" : skill == PlayerSkills.Place ? "bloco" : "alvo";
                    args.TryAdd(key, loose);
                    continue;
                }

                args[PlayerItems.Key(pair[..cut].Trim().Trim('"', '\''))] = Value(pair[(cut + 1)..]);
            }

            result.Add((PlayerItems.Key(skill), args, null));
        }

        return result;
    }

    // [{ "habilidade": "obter", "args": { "alvo": "ferro", "quantidade": 3 }, "descricao": "..." }]
    private static List<(string, Dictionary<string, object?>, string?)> FromJson(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var result = new List<(string, Dictionary<string, object?>, string?)>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var skill = item.TryGetProperty("habilidade", out var h) ? h.GetString() : item.TryGetProperty("skill", out var k) ? k.GetString() : null;
            if (string.IsNullOrWhiteSpace(skill))
            {
                throw new FormatException("passo sem \"habilidade\"");
            }

            var args = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (item.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in a.EnumerateObject())
                {
                    args[PlayerItems.Key(p.Name)] = p.Value.ValueKind switch
                    {
                        JsonValueKind.Number => p.Value.GetDouble(),
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        JsonValueKind.String => Value(p.Value.GetString() ?? string.Empty),
                        _ => p.Value.GetRawText(),
                    };
                }
            }

            var description = item.TryGetProperty("descricao", out var d) ? d.GetString() : null;
            result.Add((PlayerItems.Key(skill), args, description));
        }

        return result;
    }

    // Um valor escrito pela IA: número (3, -54, 1.5), sim/não, ou o texto sem aspas.
    private static object? Value(string text)
    {
        var clean = text.Trim().Trim('"', '\'', ' ');
        if (double.TryParse(clean.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            return number;
        }

        return PlayerItems.Plain(clean) switch
        {
            "sim" or "true" => true,
            "nao" or "false" => false,
            _ => clean,
        };
    }
}
