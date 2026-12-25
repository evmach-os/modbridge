using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Scripting;

/// <summary>Um passo do plano como vai para a IA.</summary>
/// <param name="Id">Id do passo.</param>
/// <param name="Skill">Habilidade.</param>
/// <param name="Description">Descrição.</param>
/// <param name="Status"><c>feito</c> | <c>pulado</c> | <c>falhou</c> | <c>agora</c> | <c>falta</c>.</param>
/// <param name="Args">Argumentos em JSON compacto.</param>
/// <param name="Detail">Motivo da falha, alternativa usada, tempo...</param>
internal sealed record ReflectionStepView(string Id, string Skill, string Description, string Status, string Args, string? Detail);

/// <summary>Uma habilidade registrada (vai para a IA compor planos).</summary>
internal sealed record ReflectionSkill(string Name, string Description);

/// <summary>O retrato do plano para um pedido do nível 4 (montado a partir do <c>PlanRun</c>).</summary>
internal sealed record ReflectionSnapshot
{
    public required string Agent { get; init; }

    public required string RunId { get; init; }

    public required string Goal { get; init; }

    public string? Recipe { get; init; }

    public string? Order { get; init; }

    public string? OrderFrom { get; init; }

    public string? Said { get; init; }

    public required string Status { get; init; }

    public TimeSpan Elapsed { get; init; }

    public required IReadOnlyList<ReflectionStepView> Steps { get; init; }

    public IReadOnlyList<string> History { get; init; } = [];

    public IReadOnlyList<string> Revisions { get; init; } = [];

    public IReadOnlyList<string> Recent { get; init; } = [];

    public string? Description { get; init; }

    public required IReadOnlyList<ReflectionSkill> Skills { get; init; }

    public IReadOnlyList<string> Lessons { get; init; } = [];

    public required string Trigger { get; init; }

    public string? TriggerDetail { get; init; }

    /// <summary>Ids dos passos que ainda podem ser ajustados (o atual e os que faltam).</summary>
    public IReadOnlyList<string> OpenSteps { get; init; } = [];
}

/// <summary>Um passo proposto pela IA (replanejar), já validado.</summary>
internal sealed record ReflectionStepDraft(
    string Id,
    string Skill,
    IReadOnlyDictionary<string, object?> Args,
    string Description,
    IReadOnlyList<string>? SkipIf,
    IReadOnlyList<string>? DoneWhen);

/// <summary>A decisão do nível 4 depois da validação.</summary>
internal sealed record ReflectionVerdict
{
    /// <summary>O veredito em vigor (<see cref="ReflectionVerdicts"/>).</summary>
    public required string Verdict { get; init; }

    public string Reason { get; init; } = string.Empty;

    /// <summary>A frase para o jogador (só nos vereditos que mudam algo).</summary>
    public string? Said { get; init; }

    /// <summary><c>ajustar</c>: o passo.</summary>
    public string? AdjustStep { get; init; }

    /// <summary><c>ajustar</c>: os argumentos novos.</summary>
    public IReadOnlyDictionary<string, object?>? AdjustArgs { get; init; }

    /// <summary><c>replanejar</c> (ou a proposta de <c>perguntar</c>): o objetivo.</summary>
    public string? PlanGoal { get; init; }

    /// <summary><c>replanejar</c> (ou a proposta de <c>perguntar</c>): os passos.</summary>
    public IReadOnlyList<ReflectionStepDraft>? PlanSteps { get; init; }

    /// <summary>A lição (nula = nenhuma).</summary>
    public string? Lesson { get; init; }

    /// <summary>Observação da validação (nula = a resposta foi aceita como veio).</summary>
    public string? Note { get; init; }

    /// <summary>O veredito da IA, quando a validação trocou.</summary>
    public string? Original { get; init; }

    /// <summary><c>seguir</c> sem mudar nada (resposta inválida ou sem IA).</summary>
    public static ReflectionVerdict Follow(string reason, string? note = null, string? original = null) =>
        new() { Verdict = ReflectionVerdicts.Continue, Reason = reason, Note = note, Original = original };

    /// <summary>A validação trocou a resposta por <c>seguir</c> (inválida)?</summary>
    public bool Invalid => Verdict == ReflectionVerdicts.Continue && Note is not null;
}

/// <summary>
/// O pedido do nível 4 (system, blocos e esquema JSON da §9.2) e a validação da resposta: habilidades só as registradas;
/// <c>replanejar</c> que muda o objetivo vira <c>perguntar</c>; resposta inválida vira <c>seguir</c> (com a nota).
/// </summary>
internal static class ReflectionPrompt
{
    /// <summary>Instruções do nível 4 (somadas ao system do perfil e ao do cérebro).</summary>
    public const string SystemText =
        "Agora você é o nível 4 (Refletir) deste personagem: confere se o plano dele está dando certo e decide. Vereditos:\n"
        + "- \"seguir\": está indo bem; nada muda.\n"
        + "- \"reforcar\": insistir no caminho atual (depois de uma falha, tentar o mesmo passo de novo).\n"
        + "- \"ajustar\": mudar os argumentos de UM passo que ainda não terminou: \"ajuste\": {\"passo\": id, \"args\": {...}}.\n"
        + "- \"replanejar\": trocar os passos que faltam por outros: \"plano\": {\"objetivo\": o MESMO objetivo, \"passos\": [...]}, "
        + "só com as habilidades da lista.\n"
        + "- \"desistir\": não dá para cumprir; o plano é cancelado.\n"
        + "- \"perguntar\": precisa do dono (ex.: mudar o objetivo pedido); o plano espera um sim/não.\n"
        + "Regras: mudar o caminho pode, avisando; mudar o OBJETIVO pedido nunca por conta própria (pergunte). \"fala\" é a "
        + "frase curta para o jogador (português, primeira pessoa, sem emoji), obrigatória em ajustar, replanejar, desistir "
        + "e perguntar; em seguir e reforcar use null. \"motivo\": curto. \"licao\": algo geral e útil para as próximas vezes "
        + "(ex.: \"Para minerar ferro, antes garantir uma picareta de pedra\"), ou null. Campos que não se aplicam: null.";

    /// <summary>Pedido final.</summary>
    public const string Question = "O plano está dando certo? Responda com o JSON do veredito.";

    /// <summary>Os blocos do pedido (rótulo, texto), na ordem.</summary>
    public static IReadOnlyList<(string Label, string Text)> Blocks(ReflectionSnapshot s)
    {
        var blocks = new List<(string, string)>();
        var order = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(s.Order))
        {
            order.Append('"').Append(ReflectionAi.Shorten(s.Order, 400)).Append('"');
            if (!string.IsNullOrWhiteSpace(s.OrderFrom))
            {
                order.Append(" (de ").Append(s.OrderFrom).Append(')');
            }
        }
        else
        {
            order.Append("(sem pedido: o personagem começou sozinho)");
        }

        if (!string.IsNullOrWhiteSpace(s.Said))
        {
            order.Append("\nO personagem respondeu: \"").Append(ReflectionAi.Shorten(s.Said, 300)).Append('"');
        }

        blocks.Add(("Pedido", order.ToString()));

        var plan = new StringBuilder();
        plan.Append("Objetivo: ").Append(s.Goal);
        if (!string.IsNullOrWhiteSpace(s.Recipe))
        {
            plan.Append(" (receita ").Append(s.Recipe).Append(')');
        }

        plan.Append("\nSituação: ").Append(s.Status).Append(", há ").Append(FormatTime(s.Elapsed)).Append("\nPassos:");
        var n = 0;
        foreach (var step in s.Steps)
        {
            plan.Append('\n').Append(++n).Append(". [").Append(step.Status).Append("] ").Append(step.Id)
                .Append(" — ").Append(step.Skill).Append(' ').Append(step.Args);
            if (!string.IsNullOrWhiteSpace(step.Description))
            {
                plan.Append(" — ").Append(step.Description);
            }

            if (!string.IsNullOrWhiteSpace(step.Detail))
            {
                plan.Append(" (").Append(step.Detail).Append(')');
            }
        }

        blocks.Add(("Plano", plan.ToString()));
        if (s.History.Count > 0)
        {
            blocks.Add(("Histórico", string.Join("\n", s.History.TakeLast(15))));
        }

        if (s.Revisions.Count > 0)
        {
            blocks.Add(("Revisões anteriores", string.Join("\n", s.Revisions.TakeLast(5))));
        }

        if (s.Recent.Count > 0)
        {
            blocks.Add(("Andamento recente", string.Join("\n", s.Recent.TakeLast(12))));
        }

        if (!string.IsNullOrWhiteSpace(s.Description))
        {
            blocks.Add(("Estado atual", ReflectionAi.Shorten(s.Description, 2000)));
        }

        blocks.Add(("Habilidades", s.Skills.Count == 0
            ? "(nenhuma registrada: não dá para replanejar)"
            : string.Join("\n", s.Skills.Select(k => "- " + k.Name + ": " + k.Description))));
        if (s.Lessons.Count > 0)
        {
            blocks.Add(("Lições", string.Join("\n", s.Lessons.Select(l => "- " + l))));
        }

        blocks.Add(("Gatilho", TriggerText(s.Trigger) + (string.IsNullOrWhiteSpace(s.TriggerDetail) ? string.Empty : ": " + s.TriggerDetail)));
        return blocks;
    }

    /// <summary>O esquema da resposta (§9.2), com as habilidades registradas como <c>enum</c>.</summary>
    public static string Schema(IReadOnlyList<ReflectionSkill> skills)
    {
        static JsonObject OrNull(string type) => new() { ["type"] = new JsonArray(type, "null") };
        static JsonObject Strings() => new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } };
        var skill = new JsonObject { ["type"] = "string" };
        if (skills.Count > 0)
        {
            skill["enum"] = new JsonArray(skills.Select(k => (JsonNode)JsonValue.Create(k.Name)!).ToArray());
        }

        var step = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string" },
                ["habilidade"] = skill,
                ["args"] = new JsonObject { ["type"] = "object" },
                ["descricao"] = new JsonObject { ["type"] = "string" },
                ["pular_se"] = Strings(),
                ["pronto_quando"] = Strings(),
            },
            ["required"] = new JsonArray("id", "habilidade", "args", "descricao", "pular_se", "pronto_quando"),
            ["additionalProperties"] = false,
        };
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["veredito"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray(ReflectionVerdicts.All.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()),
                },
                ["motivo"] = new JsonObject { ["type"] = "string" },
                ["fala"] = OrNull("string"),
                ["ajuste"] = new JsonObject
                {
                    ["type"] = new JsonArray("object", "null"),
                    ["properties"] = new JsonObject
                    {
                        ["passo"] = new JsonObject { ["type"] = "string" },
                        ["args"] = new JsonObject { ["type"] = "object" },
                    },
                    ["required"] = new JsonArray("passo", "args"),
                    ["additionalProperties"] = false,
                },
                ["plano"] = new JsonObject
                {
                    ["type"] = new JsonArray("object", "null"),
                    ["properties"] = new JsonObject
                    {
                        ["objetivo"] = new JsonObject { ["type"] = "string" },
                        ["passos"] = new JsonObject { ["type"] = "array", ["items"] = step },
                    },
                    ["required"] = new JsonArray("objetivo", "passos"),
                    ["additionalProperties"] = false,
                },
                ["licao"] = OrNull("string"),
            },
            ["required"] = new JsonArray("veredito", "motivo", "fala", "ajuste", "plano", "licao"),
            ["additionalProperties"] = false,
        };
        return schema.ToJsonString();
    }

    /// <summary>
    /// Lê e valida a resposta: veredito conhecido; <c>ajustar</c> só num passo aberto e com <c>args</c> objeto;
    /// <c>replanejar</c> com passos de habilidades registradas e o mesmo objetivo (outro objetivo → <c>perguntar</c>);
    /// fala ausente num veredito que muda algo → uma frase padrão. Inválido → <c>seguir</c> com a nota.
    /// </summary>
    public static ReflectionVerdict Parse(string? json, ReflectionSnapshot s)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        }
        catch (JsonException ex)
        {
            return ReflectionVerdict.Follow(string.Empty, $"resposta inválida (não é JSON: {ex.Message})");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ReflectionVerdict.Follow(string.Empty, "resposta inválida (não é um objeto)");
            }

            var raw = (ReflectionAi.Text(root, "veredito", "verdict") ?? string.Empty).ToLowerInvariant();
            var verdict = NormalizeVerdict(raw);
            var reason = ReflectionAi.Shorten(ReflectionAi.Text(root, "motivo", "reason") ?? string.Empty, 400);
            var said = ReflectionAi.Text(root, "fala", "said");
            var lesson = ReflectionAi.Text(root, "licao", "lição", "lesson");
            if (verdict is null)
            {
                return ReflectionVerdict.Follow(reason, $"veredito desconhecido: '{raw}'", raw.Length == 0 ? null : raw) with { Lesson = lesson };
            }

            switch (verdict)
            {
                case ReflectionVerdicts.Continue:
                case ReflectionVerdicts.Reinforce:
                case ReflectionVerdicts.GiveUp:
                    return WithSpeech(new ReflectionVerdict { Verdict = verdict, Reason = reason, Lesson = lesson }, said, s);

                case ReflectionVerdicts.Adjust:
                    return ParseAdjust(root, verdict, reason, said, lesson, s);

                case ReflectionVerdicts.Replan:
                case ReflectionVerdicts.Ask:
                    return ParsePlan(root, verdict, reason, said, lesson, s);
            }

            return ReflectionVerdict.Follow(reason, $"veredito desconhecido: '{raw}'", raw);
        }
    }

    /// <summary>
    /// O objetivo proposto é o mesmo? (Sem acento, maiúsculas, pontuação e palavras vazias; os números têm de ser os
    /// mesmos e as palavras quase todas.) Vazio = o mesmo.
    /// </summary>
    public static bool SameGoal(string current, string? proposed)
    {
        if (string.IsNullOrWhiteSpace(proposed))
        {
            return true;
        }

        var a = Words(current);
        var b = Words(proposed);
        if (a.SetEquals(b))
        {
            return true;
        }

        var numbersA = a.Where(IsNumber).ToHashSet(StringComparer.Ordinal);
        var numbersB = b.Where(IsNumber).ToHashSet(StringComparer.Ordinal);
        if (!numbersA.SetEquals(numbersB))
        {
            return false;
        }

        var union = a.Union(b, StringComparer.Ordinal).Count();
        var common = a.Intersect(b, StringComparer.Ordinal).Count();
        return union > 0 && (double)common / union >= 0.75;
    }

    /// <summary>Vereditos que exigem <c>fala</c> (mudam algo que o jogador precisa saber).</summary>
    public static bool NeedsSpeech(string verdict) =>
        verdict is ReflectionVerdicts.Adjust or ReflectionVerdicts.Replan or ReflectionVerdicts.GiveUp or ReflectionVerdicts.Ask;

    /// <summary>Frase padrão quando a IA não mandou a <c>fala</c> num veredito que muda algo.</summary>
    public static string DefaultSpeech(string verdict, string reason, string goal)
    {
        var why = string.IsNullOrWhiteSpace(reason) ? string.Empty : " " + reason.TrimEnd('.') + ".";
        return verdict switch
        {
            ReflectionVerdicts.Adjust => "Vou mudar um detalhe do plano." + why,
            ReflectionVerdicts.Replan => $"Mudei o caminho para \"{goal}\"." + why,
            ReflectionVerdicts.GiveUp => $"Não vou conseguir \"{goal}\"." + why,
            ReflectionVerdicts.Ask => "Posso mudar o que você pediu?" + why,
            _ => string.Empty,
        };
    }

    // ------------------------------------------------------------------ privado

    private static ReflectionVerdict ParseAdjust(JsonElement root, string verdict, string reason, string? said, string? lesson, ReflectionSnapshot s)
    {
        if (ReflectionAi.Child(root, JsonValueKind.Object, "ajuste", "adjust") is not { } adjust)
        {
            return ReflectionVerdict.Follow(reason, "ajustar sem \"ajuste\"", verdict) with { Lesson = lesson };
        }

        var stepId = ReflectionAi.Text(adjust, "passo", "step", "id");
        var open = s.OpenSteps.FirstOrDefault(id => string.Equals(id, stepId, StringComparison.Ordinal))
                   ?? s.OpenSteps.FirstOrDefault(id => string.Equals(id, stepId, StringComparison.OrdinalIgnoreCase));
        if (open is null)
        {
            return ReflectionVerdict.Follow(reason, $"ajustar um passo que não está aberto: '{stepId}'", verdict) with { Lesson = lesson };
        }

        if (ReflectionAi.Child(adjust, JsonValueKind.Object, "args") is not { } args)
        {
            return ReflectionVerdict.Follow(reason, "ajustar sem \"args\"", verdict) with { Lesson = lesson };
        }

        return WithSpeech(
            new ReflectionVerdict { Verdict = verdict, Reason = reason, Lesson = lesson, AdjustStep = open, AdjustArgs = Args(args) },
            said,
            s);
    }

    private static ReflectionVerdict ParsePlan(JsonElement root, string verdict, string reason, string? said, string? lesson, ReflectionSnapshot s)
    {
        var plan = ReflectionAi.Child(root, JsonValueKind.Object, "plano", "plan");
        if (plan is null)
        {
            // Perguntar sem proposta é válido (ex.: "quer que eu continue mesmo assim?").
            return verdict == ReflectionVerdicts.Ask
                ? WithSpeech(new ReflectionVerdict { Verdict = verdict, Reason = reason, Lesson = lesson }, said, s)
                : ReflectionVerdict.Follow(reason, "replanejar sem \"plano\"", verdict) with { Lesson = lesson };
        }

        var goal = ReflectionAi.Text(plan.Value, "objetivo", "goal");
        if (ReflectionAi.Child(plan.Value, JsonValueKind.Array, "passos", "steps") is not { } stepsJson)
        {
            return verdict == ReflectionVerdicts.Ask
                ? WithSpeech(new ReflectionVerdict { Verdict = verdict, Reason = reason, Lesson = lesson, PlanGoal = goal }, said, s)
                : ReflectionVerdict.Follow(reason, "replanejar sem \"passos\"", verdict) with { Lesson = lesson };
        }

        var steps = new List<ReflectionStepDraft>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var e in stepsJson.EnumerateArray())
        {
            index++;
            var skillName = ReflectionAi.Text(e, "habilidade", "skill");
            var skill = s.Skills.FirstOrDefault(k => string.Equals(k.Name, skillName, StringComparison.Ordinal))
                        ?? s.Skills.FirstOrDefault(k => string.Equals(k.Name, skillName, StringComparison.OrdinalIgnoreCase));
            if (skill is null)
            {
                var note = $"{verdict} com habilidade desconhecida: '{skillName}'";
                return verdict == ReflectionVerdicts.Ask
                    ? WithSpeech(new ReflectionVerdict { Verdict = verdict, Reason = reason, Lesson = lesson, Note = note + " (proposta descartada)" }, said, s)
                    : ReflectionVerdict.Follow(reason, note, verdict) with { Lesson = lesson };
            }

            var id = ReflectionAi.Text(e, "id") ?? $"passo_{index}";
            while (!ids.Add(id))
            {
                id += "_" + index.ToString(CultureInfo.InvariantCulture);
            }

            steps.Add(new ReflectionStepDraft(
                id,
                skill.Name,
                ReflectionAi.Child(e, JsonValueKind.Object, "args") is { } a ? Args(a) : new Dictionary<string, object?>(StringComparer.Ordinal),
                ReflectionAi.Text(e, "descricao", "descrição", "description") ?? skill.Name,
                ReflectionAi.Strings(e, "pular_se", "skipIf"),
                ReflectionAi.Strings(e, "pronto_quando", "doneWhen")));
        }

        if (steps.Count == 0)
        {
            return verdict == ReflectionVerdicts.Ask
                ? WithSpeech(new ReflectionVerdict { Verdict = verdict, Reason = reason, Lesson = lesson, PlanGoal = goal }, said, s)
                : ReflectionVerdict.Follow(reason, "replanejar sem passos", verdict) with { Lesson = lesson };
        }

        var result = new ReflectionVerdict
        {
            Verdict = verdict,
            Reason = reason,
            Lesson = lesson,
            PlanGoal = string.IsNullOrWhiteSpace(goal) ? s.Goal : goal,
            PlanSteps = steps,
        };
        if (verdict == ReflectionVerdicts.Replan && !SameGoal(s.Goal, goal))
        {
            // Mudar o objetivo só perguntando (§9.2): a proposta fica para o "sim" do dono.
            result = result with
            {
                Verdict = ReflectionVerdicts.Ask,
                Original = ReflectionVerdicts.Replan,
                Note = $"replanejar mudava o objetivo (\"{s.Goal}\" → \"{goal}\"): virou perguntar",
            };
            if (string.IsNullOrWhiteSpace(said) || !said.TrimEnd().EndsWith('?'))
            {
                said = $"Em vez de \"{s.Goal}\", posso \"{goal}\"?" + (string.IsNullOrWhiteSpace(said) ? string.Empty : " " + said.Trim());
            }
        }

        return WithSpeech(result, said, s);
    }

    /// <summary>Põe a fala só nos vereditos que mudam algo (sem ela, uma frase padrão + nota).</summary>
    private static ReflectionVerdict WithSpeech(ReflectionVerdict v, string? said, ReflectionSnapshot s)
    {
        if (!NeedsSpeech(v.Verdict))
        {
            return v with { Said = null };
        }

        if (!string.IsNullOrWhiteSpace(said))
        {
            return v with { Said = ReflectionAi.Shorten(said, 300) };
        }

        var note = "sem \"fala\": usando uma frase padrão";
        return v with { Said = DefaultSpeech(v.Verdict, v.Reason, s.Goal), Note = v.Note is null ? note : v.Note + "; " + note };
    }

    private static string? NormalizeVerdict(string raw)
    {
        var clean = ReflectionLessons.Normalize(raw).Replace(" ", string.Empty, StringComparison.Ordinal);
        return clean switch
        {
            "seguir" or "continuar" => ReflectionVerdicts.Continue,
            "reforcar" => ReflectionVerdicts.Reinforce,
            "ajustar" => ReflectionVerdicts.Adjust,
            "replanejar" => ReflectionVerdicts.Replan,
            "desistir" => ReflectionVerdicts.GiveUp,
            "perguntar" => ReflectionVerdicts.Ask,
            _ => null,
        };
    }

    /// <summary>Argumentos da IA como os de <c>ActionArgs.FromJson</c> (valores em <see cref="JsonElement"/>).</summary>
    private static Dictionary<string, object?> Args(JsonElement obj)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in obj.EnumerateObject())
        {
            values[prop.Name] = prop.Value.ValueKind == JsonValueKind.Null ? null : prop.Value.Clone();
        }

        return values;
    }

    private static readonly HashSet<string> s_stopWords = new(StringComparer.Ordinal)
    {
        "a", "o", "as", "os", "de", "do", "da", "dos", "das", "um", "uma", "uns", "umas", "e", "para", "pra", "com", "no",
        "na", "nos", "nas", "em", "por", "mais",
    };

    private static HashSet<string> Words(string text) =>
        ReflectionLessons.Normalize(text)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !s_stopWords.Contains(w))
            .Select(Stem)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Raiz grosseira (plural): "ferros" → "ferro", "tochas" → "tocha".</summary>
    private static string Stem(string word) =>
        word.Length > 3 && word.EndsWith('s') && !IsNumber(word) ? word[..^1] : word;

    private static bool IsNumber(string word) => word.All(char.IsDigit);

    private static string TriggerText(string trigger) => trigger switch
    {
        ReflectionTriggers.AfterOrder => "conferir se o pedido começou de verdade",
        ReflectionTriggers.Stalled => "um passo parou (sem andamento)",
        ReflectionTriggers.Failed => "um passo falhou (e as alternativas também); o plano vai desistir se nada mudar",
        ReflectionTriggers.Periodic => "conferência periódica de uma tarefa longa",
        ReflectionTriggers.AfterFight => "acabou uma luta no meio do plano",
        _ => trigger,
    };

    private static string FormatTime(TimeSpan t) =>
        t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{Math.Max(0, (int)t.TotalSeconds)} s";
}
