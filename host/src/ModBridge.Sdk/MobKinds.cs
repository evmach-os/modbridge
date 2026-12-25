using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Categoria de uma criatura do Minecraft pelo tipo (<c>EntityState.type</c>, ex.: <c>"minecraft:zombie"</c>) — o que
/// um parceiro precisa saber para reagir: <see cref="Hostil"/> (ataca sozinho), <see cref="Provocavel"/> (só ataca se
/// provocado: enderman, lobo, abelha, golem de ferro...), <see cref="Passivo"/>, <see cref="Jogador"/> e
/// <see cref="Parceiro"/> (o companheiro do ModBridge). Usado pelo pacote de aprendizado do Minecraft (filtro
/// <c>TargetCategory</c> dos impactos e a característica <c>ameaca_categoria</c>).
/// <code>
/// MobKinds.Category("minecraft:creeper")            // "hostil"
/// MobKinds.Category("minecraft:enderman")           // "provocavel"
/// MobKinds.Category("minecraft:spider", isNight: false) // "provocavel" (de dia a aranha só ataca se provocada)
/// MobKinds.Category("minecraft:oak_boat")           // null (não é criatura)
/// </code>
/// Tipos conferidos no registro do Minecraft 26.4.1 (inclusive os novos: <c>breeze</c>, <c>bogged</c>,
/// <c>creaking</c>, <c>parched</c>, <c>frostbite</c>, <c>zombie_nautilus</c>, <c>sulfur_cube</c>, <c>copper_golem</c>...).
/// Tipo sem namespace vale como <c>minecraft:</c> (<c>"zombie"</c> = <c>"minecraft:zombie"</c>).
/// </summary>
public static class MobKinds
{
    /// <summary>Ataca sozinho (zumbi, esqueleto, creeper, bruxa, slime, phantom, saqueadores, warden, breeze...).</summary>
    public const string Hostil = "hostil";

    /// <summary>
    /// Neutro que revida ou fica bravo se provocado (enderman, piglin-zumbi, piglin, lobo, abelha, golem de ferro,
    /// lhama, urso polar, panda, golfinho, cabra, náutilo; aranha de dia).
    /// </summary>
    public const string Provocavel = "provocavel";

    /// <summary>Não ataca (vaca, porco, aldeão, peixe, morcego...).</summary>
    public const string Passivo = "passivo";

    /// <summary>Um jogador (<c>minecraft:player</c>).</summary>
    public const string Jogador = "jogador";

    /// <summary>O companheiro do ModBridge (<c>modbridge:companion</c>).</summary>
    public const string Parceiro = "parceiro";

    /// <summary>Tipo do jogador no Minecraft.</summary>
    public const string PlayerType = "minecraft:player";

    /// <summary>Tipo do companheiro do ModBridge no Minecraft.</summary>
    public const string CompanionType = "modbridge:companion";

    /// <summary>As categorias, na ordem do "mais perigoso" para o "menos".</summary>
    public static IReadOnlyList<string> All { get; } = [Hostil, Provocavel, Passivo, Jogador, Parceiro];

    /// <summary>
    /// Hostis: atacam sozinhos. A aranha e a aranha da caverna NÃO estão aqui: dependem da luz (ver
    /// <see cref="DaylightNeutral"/>).
    /// </summary>
    public static IReadOnlySet<string> HostileTypes { get; } = Set(
        // mortos-vivos
        "zombie", "husk", "drowned", "zombie_villager", "frostbite", "giant",
        "skeleton", "stray", "bogged", "parched", "wither_skeleton", "phantom", "zombie_nautilus",
        // clássicos
        "creeper", "witch", "slime", "magma_cube", "silverfish", "endermite",
        // saqueadores e companhia
        "pillager", "vindicator", "evoker", "illusioner", "ravager", "vex",
        // Nether
        "blaze", "ghast", "hoglin", "zoglin", "piglin_brute",
        // oceano, End e chefes
        "guardian", "elder_guardian", "shulker", "ender_dragon", "wither",
        // novos (1.19+ / 26.x)
        "warden", "breeze", "creaking");

    /// <summary>Provocáveis: só atacam se provocados (ou em condições especiais).</summary>
    public static IReadOnlySet<string> ProvocableTypes { get; } = Set(
        "enderman", "zombified_piglin", "piglin", "wolf", "bee", "iron_golem", "llama", "trader_llama",
        "polar_bear", "panda", "dolphin", "goat", "nautilus");

    /// <summary>Hostis à noite (e no escuro), provocáveis de dia: a aranha e a aranha da caverna.</summary>
    public static IReadOnlySet<string> DaylightNeutral { get; } = Set("spider", "cave_spider");

    /// <summary>Criaturas passivas (as que não atacam). Tipos fora das listas e que não são criatura dão nulo.</summary>
    public static IReadOnlySet<string> PassiveTypes { get; } = Set(
        "allay", "armadillo", "axolotl", "bat", "camel", "camel_husk", "cat", "chicken", "cod", "copper_golem", "cow",
        "donkey", "fox", "frog", "glow_squid", "happy_ghast", "horse", "mooshroom", "mule", "ocelot", "parrot", "pig",
        "pufferfish", "rabbit", "salmon", "sheep", "skeleton_horse", "sniffer", "snow_golem", "squid", "strider",
        "sulfur_cube", "tadpole", "tropical_fish", "turtle", "villager", "wandering_trader", "zombie_horse");

    /// <summary>
    /// Categoria pelo tipo: <see cref="Hostil"/>, <see cref="Provocavel"/>, <see cref="Passivo"/>,
    /// <see cref="Jogador"/> ou <see cref="Parceiro"/>; nulo = tipo vazio, desconhecido (mod de terceiros) ou que não
    /// é criatura (barco, item, flecha...). A aranha conta como hostil (sem saber se é dia).
    /// </summary>
    /// <param name="type">Tipo do Minecraft (<c>"minecraft:zombie"</c> ou <c>"zombie"</c>).</param>
    public static string? Category(string? type) => Category(type, isNight: null);

    /// <summary>
    /// Categoria pelo tipo, sabendo se é noite: de dia (<paramref name="isNight"/> = falso) a aranha e a aranha da
    /// caverna são <see cref="Provocavel"/>; à noite (ou sem saber, nulo), <see cref="Hostil"/>.
    /// </summary>
    /// <param name="type">Tipo do Minecraft (<c>"minecraft:spider"</c> ou <c>"spider"</c>).</param>
    /// <param name="isNight">É noite? Nulo = não sei (vale hostil).</param>
    public static string? Category(string? type, bool? isNight)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return null;
        }

        var full = Normalize(type);
        if (full == PlayerType)
        {
            return Jogador;
        }

        if (full == CompanionType)
        {
            return Parceiro;
        }

        if (!full.StartsWith("minecraft:", StringComparison.Ordinal))
        {
            return null; // mod de terceiros: quem sabe é o estado (marcadores hostile/passive), ver Category(EntityState)
        }

        var name = full["minecraft:".Length..];
        if (HostileTypes.Contains(name))
        {
            return Hostil;
        }

        if (DaylightNeutral.Contains(name))
        {
            return isNight == false ? Provocavel : Hostil;
        }

        if (ProvocableTypes.Contains(name))
        {
            return Provocavel;
        }

        return PassiveTypes.Contains(name) ? Passivo : null;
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

    /// <summary>É hostil (<see cref="Hostil"/>)? A aranha conta como hostil quando não se sabe se é dia.</summary>
    public static bool IsHostile(string? type, bool? isNight = null) => Category(type, isNight) == Hostil;

    /// <summary>É provocável (<see cref="Provocavel"/>)?</summary>
    public static bool IsProvocable(string? type, bool? isNight = null) => Category(type, isNight) == Provocavel;

    /// <summary>
    /// Nome curto do tipo, sem o namespace do Minecraft: <c>"minecraft:creeper"</c> → <c>"creeper"</c>. Outros
    /// namespaces ficam inteiros (<c>"modbridge:companion"</c>). Vazio → vazio.
    /// </summary>
    public static string ShortName(string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return string.Empty;
        }

        var full = Normalize(type);
        return full.StartsWith("minecraft:", StringComparison.Ordinal) ? full["minecraft:".Length..] : full;
    }

    /// <summary>Tipo completo e em minúsculas: <c>"Zombie"</c> → <c>"minecraft:zombie"</c>.</summary>
    public static string Normalize(string type)
    {
        var text = type.Trim().ToLowerInvariant();
        return text.Contains(':', StringComparison.Ordinal) ? text : "minecraft:" + text;
    }

    private static IReadOnlySet<string> Set(params string[] names) => new HashSet<string>(names, StringComparer.Ordinal);
}
