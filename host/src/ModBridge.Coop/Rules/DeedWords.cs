using ModBridge.Sdk;

namespace ModBridge.Coop.Rules;

/// <summary>O aviso do que um amigo fez (§26.8): primeiro a ação, depois como ela fica no mundo da pessoa.</summary>
public static class DeedWords
{
    // O que o amigo fez; o que já é assim aqui; o que só será quando a pessoa chegar lá.
    private static readonly Dictionary<string, (string Did, string Now, string Later)> s_things = new(StringComparer.Ordinal)
    {
        ["door"] = ("abriu uma porta", "Está aberta no seu mundo também.", "No seu, ela abre quando você chegar lá."),
        ["cell"] = ("abriu uma cela", "Está aberta no seu mundo também.", "No seu, ela abre quando você chegar lá."),
        ["wall"] = ("abriu uma parede falsa", "Está aberta no seu mundo também.", "No seu, ela abre quando você chegar lá."),
        ["lever"] = ("puxou uma alavanca", "Está puxada no seu mundo também.", "No seu, ela já vai estar puxada quando você chegar lá."),
        ["ladder"] = ("baixou uma escada", "Dá para subir no seu mundo também.", "No seu, ela baixa quando você chegar lá."),
        ["bridge"] = ("liberou uma ponte", "Dá para passar no seu mundo também.", "No seu, ela libera quando você chegar lá."),
    };

    private static readonly Dictionary<string, (string Did, string Now, string Later)> s_named = new(StringComparer.Ordinal)
    {
        ["boss"] = ("venceu", "A vitória vale no seu mundo também.", "No seu, a vitória vale quando você chegar lá."),
        ["woke"] = ("despertou", "Despertou no seu mundo também.", "No seu, desperta quando você chegar lá."),
        ["rest"] = ("liberou o ponto de descanso", "Está liberado no seu mundo também.", "No seu, ele libera quando você chegar lá."),
    };

    /// <summary>Muda a história ou a luta: um chefe, a morte de alguém, uma escolha. O resto (item, porta, ponto de descanso) só informa.</summary>
    /// <param name="info">O que foi.</param>
    public static bool Matters(CoopProgressInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.Shape == CoopProgressShapes.Choice || info.Act is "boss" or "woke" or "death"
            || (info.Kind == CoopProgressKinds.Milestone && info.Act != "rest"); // o jogo não disse a ação: pode ser um chefe
    }

    /// <summary>O aviso para a pessoa.</summary>
    /// <param name="who">O nome de quem fez.</param>
    /// <param name="info">O que foi. Uma ação que o programa não conhece usa só o nome.</param>
    /// <param name="later">No mundo daqui, só acontece quando a pessoa chegar lá.</param>
    public static string Tell(string who, CoopProgressInfo info, bool later)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.Kind == CoopProgressKinds.Loot)
        {
            return $"{who} pegou {info.Name}. Um para você também.";
        }

        if (info.Act == "key" && info.Detail.Length > 0)
        {
            return $"{who} pegou {info.Detail}. Um para você também.";
        }

        if (info.Act == "death")
        {
            var someone = info.Detail.Length > 0 ? info.Detail : "um personagem da história";
            return $"No mundo de {who}, {someone} morreu. {(later ? "No seu, some quando você voltar ao lugar onde fica." : "No seu também.")}";
        }

        if (s_things.TryGetValue(info.Act, out var thing))
        {
            var place = info.Detail.Length > 0 ? $" ({info.Detail})" : "";
            return $"{who} {thing.Did}{place}. {(later ? thing.Later : thing.Now)}";
        }

        return info.Detail.Length > 0 && s_named.TryGetValue(info.Act, out var named)
            ? $"{who} {named.Did} {info.Detail}. {(later ? named.Later : named.Now)}"
            : $"{who}: {info.Name}. {(later ? "No seu mundo, acontece quando você chegar lá." : "Agora vale no seu mundo também.")}";
    }
}
