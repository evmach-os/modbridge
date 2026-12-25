using ModBridge.Protocol.V1;

namespace ModBridge.Voxels;

/// <summary>
/// As propriedades de um tipo de bloco, do jeito que o jogo as informou (<see cref="BlockInfo"/>, protocolo 1.8). É
/// com isso que o host decide — pisar, atravessar, cavar, evitar — sem regras do jogo gravadas no código.
/// </summary>
public sealed class BlockProps
{
    private readonly HashSet<string> _tags;
    private readonly HashSet<string> _tagPaths;

    private BlockProps(
        string id,
        bool known,
        bool air,
        bool solid,
        bool passable,
        bool liquid,
        bool dangerous,
        bool falls,
        bool replaceable,
        double hardness,
        string tool,
        int tier,
        string drop,
        IEnumerable<string> tags)
    {
        Id = id;
        Known = known;
        IsAir = air;
        Solid = solid;
        Passable = passable;
        Liquid = liquid;
        Dangerous = dangerous;
        Falls = falls;
        Replaceable = replaceable;
        Hardness = hardness;
        Tool = tool;
        Tier = tier;
        Drop = drop;
        _tags = new HashSet<string>(tags.Where(t => !string.IsNullOrWhiteSpace(t)), StringComparer.OrdinalIgnoreCase);
        _tagPaths = new HashSet<string>(_tags.Select(PathOf), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>"Desconhecido": fora do mundo ou região não carregada. Tratado como parede que não se quebra.</summary>
    public static BlockProps Unknown { get; } =
        new(string.Empty, false, false, true, false, false, false, false, false, -1, string.Empty, 0, string.Empty, []);

    /// <summary>O id do bloco no formato do jogo.</summary>
    public string Id { get; }

    /// <summary>O jogo informou este bloco (falso = <see cref="Unknown"/>).</summary>
    public bool Known { get; }

    /// <summary>É o ar do jogo.</summary>
    public bool IsAir { get; }

    /// <summary>Bloco cheio que colide: dá para pisar em cima e não dá para atravessar.</summary>
    public bool Solid { get; }

    /// <summary>Dá para atravessar andando (ar, grama alta, tocha...).</summary>
    public bool Passable { get; }

    /// <summary>Líquido (água, lava).</summary>
    public bool Liquid { get; }

    /// <summary>Fere ao encostar ou ficar dentro (lava, fogo, cacto...).</summary>
    public bool Dangerous { get; }

    /// <summary>Cai sem apoio (areia, cascalho).</summary>
    public bool Falls { get; }

    /// <summary>Colocar um bloco aqui substitui este (ar, água, grama alta).</summary>
    public bool Replaceable { get; }

    /// <summary>Dureza do jogo; menor que zero = inquebrável.</summary>
    public double Hardness { get; }

    /// <summary>A ferramenta certa (<c>pickaxe</c>, <c>axe</c>, <c>shovel</c>, <c>hoe</c>, <c>shears</c>, <c>sword</c>; vazio = a mão serve).</summary>
    public string Tool { get; }

    /// <summary>Nível mínimo da ferramenta para dropar (0 = qualquer; 1 madeira, 2 pedra, 3 ferro, 4 diamante).</summary>
    public int Tier { get; }

    /// <summary>O que costuma cair quebrando com a ferramenta certa (vazio = nada ou varia).</summary>
    public string Drop { get; }

    /// <summary>As tags do jogo.</summary>
    public IReadOnlyCollection<string> Tags => _tags;

    /// <summary>Inquebrável (rocha-mãe, ou desconhecido).</summary>
    public bool Unbreakable => !Known || Hardness < 0;

    /// <summary>Dá para quebrar (conhecido, não é ar nem líquido, não é inquebrável).</summary>
    public bool Breakable => Known && !IsAir && !Liquid && Hardness >= 0;

    /// <summary>Um corpo pode ocupar a célula sem se ferir (ar, grama alta, água).</summary>
    public bool Walkable => Known && (Passable || IsAir) && !Dangerous;

    /// <summary>Dá para ficar de pé em cima.</summary>
    public bool Floor => Known && Solid && !Dangerous;

    /// <summary>O id sem o prefixo do jogo (<c>"minecraft:stone"</c> → <c>"stone"</c>).</summary>
    public string Path => PathOf(Id);

    /// <summary>Tem a tag (com ou sem o prefixo: <c>"logs"</c> casa com <c>"minecraft:logs"</c>).</summary>
    public bool HasTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        var t = tag.Trim().TrimStart('#');
        return t.Contains(':', StringComparison.Ordinal) ? _tags.Contains(t) : _tagPaths.Contains(t);
    }

    /// <summary>Monta a partir do que o jogo mandou.</summary>
    public static BlockProps From(string id, BlockInfo? info, string airId)
    {
        if (string.IsNullOrEmpty(id))
        {
            return Unknown;
        }

        var air = string.Equals(id, airId, StringComparison.Ordinal);
        if (info is null)
        {
            // Sem informação (o jogo não mandou): o ar é ar; o resto, parede comum que se quebra.
            return air
                ? new BlockProps(id, true, true, false, true, false, false, false, true, 0, string.Empty, 0, string.Empty, [])
                : new BlockProps(id, true, false, true, false, false, false, false, false, 1, string.Empty, 0, id, []);
        }

        return new BlockProps(
            id,
            true,
            air,
            info.Solid,
            info.Passable || air,
            info.Liquid,
            info.Dangerous,
            info.Falls,
            info.Replaceable || air,
            info.Hardness,
            info.Tool ?? string.Empty,
            info.Tier,
            info.Drop ?? string.Empty,
            info.Tags);
    }

    /// <summary>O id sem o prefixo do jogo (e sem pastas: <c>"mock:item/stick"</c> → <c>"stick"</c>).</summary>
    public static string PathOf(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return string.Empty;
        }

        // "minecraft:stone" → "stone"; "mock:item/stick" → "stick".
        var i = id.IndexOf(':', StringComparison.Ordinal);
        var path = i < 0 ? id : id[(i + 1)..];
        var slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    /// <inheritdoc />
    public override string ToString() => Known ? Id : "?";
}
