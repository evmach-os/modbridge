using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Categoria de uma criatura pelo tipo (<c>EntityState.type</c>): o que um parceiro precisa saber para reagir. <see cref="Hostil"/> ataca
/// sozinho, <see cref="Provocavel"/> só ataca se provocado, e há <see cref="Passivo"/>, <see cref="Jogador"/> e <see cref="Parceiro"/> (o
/// companheiro do ModBridge). Que criatura é o quê vem do conector de cada jogo (<see cref="GameKnowledge.Creatures"/>). Usado pelo aprendizado do
/// parceiro (o filtro <c>TargetCategory</c> dos impactos e a característica <c>ameaca_categoria</c>).
/// <code>
/// MobKinds.Category("jogo:zombie")                 // "hostil"
/// MobKinds.Category("jogo:spider", isNight: false) // "provocavel" (de dia, essa aranha só ataca se provocada)
/// MobKinds.Category("jogo:boat")                   // null (não é criatura)
/// </code>
/// Tipo sem prefixo vale pelo nome (<c>"zombie"</c> = <c>"jogo:zombie"</c>), se algum jogo conhecido o tiver.
/// </summary>
public static class MobKinds
{
    /// <summary>Ataca sozinho.</summary>
    public const string Hostil = "hostil";

    /// <summary>
    /// Neutro que revida ou fica bravo se provocado.
    /// </summary>
    public const string Provocavel = "provocavel";

    /// <summary>Não ataca.</summary>
    public const string Passivo = "passivo";

    /// <summary>Um jogador (<see cref="PlayerType"/>, com ou sem o prefixo do jogo).</summary>
    public const string Jogador = "jogador";

    /// <summary>O companheiro do ModBridge (<c>modbridge:companion</c>).</summary>
    public const string Parceiro = "parceiro";

    /// <summary>Tipo do jogador, sem o prefixo do jogo.</summary>
    public const string PlayerType = "player";

    /// <summary>Tipo do companheiro do ModBridge.</summary>
    public const string CompanionType = "modbridge:companion";

    /// <summary>As categorias, na ordem do "mais perigoso" para o "menos".</summary>
    public static IReadOnlyList<string> All { get; } = [Hostil, Provocavel, Passivo, Jogador, Parceiro];

    /// <summary>Hostis de todos os jogos conhecidos, sem prefixo. As que dependem da luz estão em <see cref="DaylightNeutral"/>.</summary>
    public static IReadOnlySet<string> HostileTypes => Names(c => c.Hostile);

    /// <summary>Provocáveis: só atacam se provocados (ou em condições especiais).</summary>
    public static IReadOnlySet<string> ProvocableTypes => Names(c => c.Provocable);

    /// <summary>Hostis à noite (e no escuro), provocáveis de dia.</summary>
    public static IReadOnlySet<string> DaylightNeutral => Names(c => c.HostileAtNight);

    /// <summary>Criaturas passivas (as que não atacam). Tipos fora das listas e que não são criatura dão nulo.</summary>
    public static IReadOnlySet<string> PassiveTypes => Names(c => c.Passive);

    /// <summary>
    /// Categoria pelo tipo: <see cref="Hostil"/>, <see cref="Provocavel"/>, <see cref="Passivo"/>,
    /// <see cref="Jogador"/> ou <see cref="Parceiro"/>; nulo = tipo vazio, desconhecido (mod de terceiros) ou que não
    /// é criatura (barco, item, flecha...). Quem só é hostil à noite conta como hostil (sem saber se é dia).
    /// </summary>
    /// <param name="type">O tipo, com ou sem o prefixo do jogo.</param>
    public static string? Category(string? type) => Category(type, isNight: null);

    /// <summary>
    /// Categoria pelo tipo, sabendo se é noite: de dia (<paramref name="isNight"/> = falso) quem está em <see cref="DaylightNeutral"/> é
    /// <see cref="Provocavel"/>; à noite (ou sem saber, nulo), <see cref="Hostil"/>.
    /// </summary>
    /// <param name="type">O tipo, com ou sem o prefixo do jogo.</param>
    /// <param name="isNight">É noite? Nulo = não sei (vale hostil).</param>
    public static string? Category(string? type, bool? isNight)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return null;
        }

        if (type.Trim().Equals(CompanionType, StringComparison.OrdinalIgnoreCase))
        {
            return Parceiro;
        }

        var (creatures, name) = Find(type);
        if (name == PlayerType)
        {
            return Jogador;
        }

        // De um mod de terceiros ou de um jogo sem lista: quem sabe é o estado (marcadores hostile/passive), ver Category(EntityState).
        return creatures is null ? null
            : creatures.Hostile.Contains(name) ? Hostil
            : creatures.HostileAtNight.Contains(name) ? isNight == false ? Provocavel : Hostil
            : creatures.Provocable.Contains(name) ? Provocavel
            : creatures.Passive.Contains(name) ? Passivo : null;
    }

    /// <summary>
    /// Categoria de uma entidade: pelo tipo (<see cref="Category(string?, bool?)"/>) e, se o tipo não for conhecido
    /// (mod de terceiros, outro jogo), pelos marcadores genéricos do estado (<c>player</c>, <c>companion</c>,
    /// <c>hostile</c>, <c>passive</c>). Nulo = nem uma coisa nem outra.
    /// </summary>
    /// <param name="entity">O estado da entidade.</param>
    /// <param name="isNight">É noite? Nulo = não sei.</param>
    public static string? Category(EntityState? entity, bool? isNight = null)
    {
        if (entity is null)
        {
            return null;
        }

        var byType = Category(entity.Type, isNight);
        if (byType is not null)
        {
            return byType;
        }

        if (entity.IsPlayer)
        {
            return Jogador;
        }

        if (entity.IsCompanion)
        {
            return Parceiro;
        }

        if (entity.IsHostile)
        {
            return Hostil;
        }

        return entity.HasTag(EntityTags.Passive) ? Passivo : null;
    }

    /// <summary>É hostil (<see cref="Hostil"/>)? Quem só é hostil à noite conta como hostil quando não se sabe se é dia.</summary>
    public static bool IsHostile(string? type, bool? isNight = null) => Category(type, isNight) == Hostil;

    /// <summary>É provocável (<see cref="Provocavel"/>)?</summary>
    public static bool IsProvocable(string? type, bool? isNight = null) => Category(type, isNight) == Provocavel;

    /// <summary>Explode perto de quem ataca (e avisa antes)?</summary>
    public static bool Explodes(string? type) => !string.IsNullOrWhiteSpace(type) && Find(type) is { Creatures: { } creatures, Name: var name } && creatures.Explodes.Contains(name);

    /// <summary>
    /// Nome curto do tipo, sem o prefixo do jogo: <c>"jogo:creeper"</c> → <c>"creeper"</c>. O prefixo de um mod de terceiros fica
    /// (<c>"modbridge:companion"</c>). Vazio → vazio.
    /// </summary>
    public static string ShortName(string? type) => string.IsNullOrWhiteSpace(type) ? string.Empty : Find(type).Name;

    /// <summary>Tipo completo e em minúsculas: <c>"Zombie"</c> → <c>"jogo:zombie"</c>, se algum jogo conhecido o tiver.</summary>
    public static string Normalize(string type)
    {
        var text = type.Trim().ToLowerInvariant();
        return !text.Contains(':', StringComparison.Ordinal) && Owner(text) is { } game ? game.Id(text) : text;
    }

    // As criaturas do jogo do tipo e o nome sem o prefixo dele. Prefixo de ninguém: sem criaturas, e o nome fica inteiro.
    private static (CreatureKnowledge? Creatures, string Name) Find(string type)
    {
        var text = type.Trim().ToLowerInvariant();
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return (Owner(text)?.Creatures, text);
        }

        return GameKnowledge.All.Values.FirstOrDefault(g => text.AsSpan(0, colon).SequenceEqual(g.Prefix)) is { } game
            ? (game.Creatures, text[(colon + 1)..])
            : (null, text);
    }

    private static GameKnowledge? Owner(string name) =>
        GameKnowledge.All.Values.FirstOrDefault(g => new[] { g.Creatures.Hostile, g.Creatures.HostileAtNight, g.Creatures.Provocable, g.Creatures.Passive }.Any(l => l.Contains(name)));

    private static HashSet<string> Names(Func<CreatureKnowledge, IReadOnlyList<string>> list) => new(GameKnowledge.All.Values.SelectMany(g => list(g.Creatures)), StringComparer.Ordinal);
}
