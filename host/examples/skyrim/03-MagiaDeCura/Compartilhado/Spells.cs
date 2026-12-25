// Spells — as habilidades que o jogo declarou (companion.abilities, params["list"]) e a regra de quando curar.
//
// O host escolhe a habilidade PELO NOME que o jogo deu: no mock, "heal" e "flames"; no Skyrim, o que o shim declarar
// (ex.: "healing", "flames", "unrelenting_force"). Apelidos em português ajudam o chat ("cura", "fogo").

public static class Spells
{
    /// <summary>Abaixo disto (fração da vida), ela cura o dono.</summary>
    public const double HealBelow = 0.6;

    /// <summary>A magia que uma cura custa no mock (o Skyrim manda a dele; abaixo disto ela espera recuperar).</summary>
    public const double HealCost = 15;

    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["heal"] = ["heal", "cura", "curar", "healing", "healing_hands"],
        ["flames"] = ["flames", "fogo", "chamas", "fire", "firebolt"],
    };

    /// <summary>Os nomes declarados (vazio = o jogo não tem habilidades).</summary>
    public static IReadOnlyList<string> Declared(ScriptContext ctx) =>
        ctx.Session.Capabilities.GetParam(CapabilityNames.CompanionAbilities, "list")?.AsStringList() ?? [];

    /// <summary>O nome declarado para "cura"/"fogo"/o próprio nome; nulo = ela não tem.</summary>
    public static string? Find(ScriptContext ctx, string wanted)
    {
        var declared = Declared(ctx);
        var exact = declared.FirstOrDefault(d => string.Equals(d, wanted, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        foreach (var (_, names) in Aliases)
        {
            if (names.Contains(wanted, StringComparer.OrdinalIgnoreCase)
                && declared.FirstOrDefault(d => names.Contains(d, StringComparer.OrdinalIgnoreCase)) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>A magia dela agora (parameters["magicka"]; nulo = o jogo não manda).</summary>
    public static double? Magicka(EntityState companion) =>
        companion.Parameters.TryGetValue("magicka", out var m) ? m.AsDouble() : null;
}
