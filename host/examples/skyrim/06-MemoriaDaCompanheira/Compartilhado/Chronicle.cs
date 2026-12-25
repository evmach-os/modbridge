// Chronicle — a MEMÓRIA da companheira (ctx.Memory("Brisa")): é por MUNDO, e no Skyrim o mundo é o PERSONAGEM (o id
// da sessão é o GUID gravado no co-save do SKSE). Carregar um save antigo do mesmo personagem não apaga nada; outro
// personagem começa com a memória vazia — a global (ctx.Memory("Brisa", global: true)) guarda o que vale para todos
// (quantos personagens ela já acompanhou).
// - fato "locais":  id → Place (nome, tipo, visitas); lembrança na primeira vez;
// - fato "missoes": id → Quest (nome, etapa, objetivo, estado); lembrança no começo e no fim;
// - lembrança das ESCOLHAS do jogador nos diálogos (choice = true); as falas comuns ficam só no log.
// O comentário por conta própria espera a luta acabar (combate antes de comentário): Companion.CommentAsync.

public sealed record Place(string Name, string Kind, int Visits);

public sealed record Quest(string Name, long Stage, string? Objective, string State)
{
    public bool Active => State is not ("completed" or "failed");
}

public static class Chronicle
{
    public const string MemoryName = "Brisa";

    public static CharacterMemory Memory(ScriptContext ctx) => ctx.Memory(MemoryName);

    /// <summary>Entrou num lugar: conta a visita; devolve o lugar e se é a primeira vez.</summary>
    public static (Place Place, bool First) Enter(ScriptContext ctx, string id, string? name, string? kind)
    {
        var memory = Memory(ctx);
        var all = memory.GetFact<Dictionary<string, Place>>("locais") ?? new Dictionary<string, Place>();
        var first = !all.TryGetValue(id, out var old);
        var place = new Place(string.IsNullOrWhiteSpace(name) ? id : name.Trim(), string.IsNullOrWhiteSpace(kind) ? "other" : kind, (old?.Visits ?? 0) + 1);
        all[id] = place;
        memory.SetFact("locais", all);
        if (first)
        {
            memory.Remember($"Chegamos a {place.Name} ({Words(place.Kind)}) pela primeira vez.", kind: "lugar", importance: 0.5, source: "location.changed");
        }

        return (place, first);
    }

    /// <summary>Uma missão mudou: atualiza o fato e, no começo/fim, a lembrança.</summary>
    public static Quest Update(ScriptContext ctx, string id, string? name, long stage, string? objective, string? state)
    {
        var memory = Memory(ctx);
        var all = memory.GetFact<Dictionary<string, Quest>>("missoes") ?? new Dictionary<string, Quest>();
        var quest = new Quest(string.IsNullOrWhiteSpace(name) ? id : name.Trim(), stage, objective, string.IsNullOrWhiteSpace(state) ? "objective" : state);
        all[id] = quest;
        memory.SetFact("missoes", all);
        var line = quest.State switch
        {
            "started" => $"Começamos a missão \"{quest.Name}\".",
            "completed" => $"Terminamos a missão \"{quest.Name}\".",
            "failed" => $"A missão \"{quest.Name}\" falhou.",
            _ => null,
        };
        if (line is not null)
        {
            memory.Remember(line, kind: "missao", importance: 0.6, source: "quest.updated");
        }

        return quest;
    }

    /// <summary>Uma escolha do jogador num diálogo vira lembrança.</summary>
    public static void Choice(ScriptContext ctx, string text) =>
        Memory(ctx).Remember($"Você escolheu dizer: \"{(text.Length <= 80 ? text : text[..77] + "...")}\".", kind: "escolha", importance: 0.45, source: "dialogue.line");

    public static IReadOnlyList<string> Places(ScriptContext ctx) =>
        (Memory(ctx).GetFact<Dictionary<string, Place>>("locais") ?? new Dictionary<string, Place>()).Values
        .OrderByDescending(p => p.Visits).Select(p => $"{p.Name} ({Words(p.Kind)}, {p.Visits}x)").ToList();

    public static IReadOnlyList<string> Quests(ScriptContext ctx) =>
        (Memory(ctx).GetFact<Dictionary<string, Quest>>("missoes") ?? new Dictionary<string, Quest>()).Values
        .Where(q => q.Active).Select(q => q.Objective is null ? q.Name : $"{q.Name}: {q.Objective}").ToList();

    public static string Words(string? kind) => kind switch
    {
        "city" => "cidade",
        "town" => "vila",
        "dungeon" => "masmorra",
        "interior" => "interior",
        "wilderness" => "ermos",
        _ => "lugar",
    };
}
