using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModBridge.Sdk;

/// <summary>
/// O que o ModBridge sabe de um jogo: que criatura ataca, de que cada coisa é feita, como se chama cada item em português. São só dados, e moram
/// no arquivo <c>knowledge</c> do conector dele; as regras que os usam (<see cref="MobKinds"/>, o mundo de blocos, as ferramentas da IA) são de
/// todos os jogos. Os nomes vão sem o prefixo do jogo.
/// </summary>
public sealed record GameKnowledge
{
    // Com `init`, o leitor de JSON gerado troca o que falta no arquivo por nulo, e não pelo valor daqui: por isso `internal set`.
    private static readonly Lock s_lock = new();
    private static readonly Lazy<GameKnowledge> s_model = new(ReadModel);
    private static Func<IEnumerable<(string Game, string Json)>>? s_source;
    private static IReadOnlyDictionary<string, GameKnowledge>? s_all;

    /// <summary>O nome curto do jogo.</summary>
    [JsonIgnore]
    public string Game { get; internal set; } = string.Empty;

    /// <summary>O que vem antes dos dois pontos nos nomes do jogo (<c>jogo:item</c>); vazio = o nome curto dele.</summary>
    [JsonInclude]
    public string Prefix { get; internal set; } = string.Empty;

    /// <summary>As criaturas.</summary>
    [JsonInclude]
    public CreatureKnowledge Creatures { get; internal set; } = new();

    /// <summary>O mundo de blocos; nulo = o jogo não é de blocos.</summary>
    [JsonInclude]
    public BlockKnowledge? Blocks { get; internal set; }

    /// <summary>O jogo de mentira do ModBridge (<c>mock</c>), que também empresta as palavras a um jogo de blocos sem arquivo próprio.</summary>
    public static GameKnowledge Model => s_model.Value;

    /// <summary>O que se sabe de cada jogo, pelo nome curto. O jogo de mentira está sempre aqui.</summary>
    public static IReadOnlyDictionary<string, GameKnowledge> All
    {
        get
        {
            lock (s_lock)
            {
                return s_all ??= ReadAll(s_source?.Invoke() ?? []);
            }
        }
    }

    /// <summary>O de um jogo, ou nulo.</summary>
    public static GameKnowledge? For(string? game) => All.GetValueOrDefault((game ?? string.Empty).Trim().ToLowerInvariant());

    /// <summary>De onde vêm os arquivos dos jogos: quem abre o programa diz, uma vez.</summary>
    public static void Use(Func<IEnumerable<(string Game, string Json)>> source)
    {
        lock (s_lock)
        {
            (s_source, s_all) = (source, null);
        }
    }

    /// <summary>Lê de novo na próxima vez (entrou, saiu ou mudou um conector).</summary>
    public static void Reload()
    {
        lock (s_lock)
        {
            s_all = null;
        }
    }

    /// <summary>Lê um arquivo; nulo = não é um arquivo destes.</summary>
    public static GameKnowledge? Parse(string game, string json)
    {
        try
        {
            var read = JsonSerializer.Deserialize(json, KnowledgeJson.Default.GameKnowledge);
            return read is null ? null : read with { Game = game, Prefix = read.Prefix.Length > 0 ? read.Prefix : game };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>O nome com o prefixo do jogo.</summary>
    public string Id(string name) => $"{Prefix}:{name}";

    // Um arquivo estragado não tira o conhecimento dos outros jogos.
    private static Dictionary<string, GameKnowledge> ReadAll(IEnumerable<(string Game, string Json)> files)
    {
        var all = new Dictionary<string, GameKnowledge>(StringComparer.Ordinal) { [Model.Game] = Model };
        foreach (var (game, json) in files)
        {
            if (Parse(game, json) is { } one)
            {
                all.TryAdd(game, one);
            }
        }

        return all;
    }

    private static GameKnowledge ReadModel()
    {
        using var stream = typeof(GameKnowledge).Assembly.GetManifestResourceStream("mundo-de-mentira.json")!;
        using var reader = new StreamReader(stream);
        return Parse("mock", reader.ReadToEnd()) ?? throw new InvalidOperationException("O mundo-de-mentira.json está estragado.");
    }
}

/// <summary>As criaturas de um jogo, pelo nome sem prefixo.</summary>
public sealed record CreatureKnowledge
{
    /// <summary>Atacam sozinhas.</summary>
    [JsonInclude]
    public IReadOnlyList<string> Hostile { get; internal set; } = [];

    /// <summary>Só atacam se provocadas.</summary>
    [JsonInclude]
    public IReadOnlyList<string> Provocable { get; internal set; } = [];

    /// <summary>Hostis à noite, provocáveis de dia.</summary>
    [JsonInclude]
    public IReadOnlyList<string> HostileAtNight { get; internal set; } = [];

    /// <summary>Não atacam.</summary>
    [JsonInclude]
    public IReadOnlyList<string> Passive { get; internal set; } = [];

    /// <summary>Explodem perto de quem atacam, e avisam antes.</summary>
    [JsonInclude]
    public IReadOnlyList<string> Explodes { get; internal set; } = [];

    /// <summary>O bom senso do parceiro diante de cada uma, antes de aprender: criatura → ação → peso.</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Instincts { get; internal set; } = new Dictionary<string, IReadOnlyDictionary<string, double>>();
}

/// <summary>O mundo de blocos de um jogo. Onde cabe mais de um nome, eles vão separados por <c>|</c>, com <c>*</c> de curinga e <c>#</c> de tag.</summary>
public sealed record BlockKnowledge
{
    /// <summary>O que se pede pelo nome ("pedra"): quais blocos são e que itens contam.</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, BlockWord> Words { get; internal set; } = new Dictionary<string, BlockWord>();

    /// <summary>Blocos que dá para gastar numa ponte.</summary>
    [JsonInclude]
    public string Cheap { get; internal set; } = string.Empty;

    /// <summary>As madeiras, e como cada uma se chama em português. A primeira é a de quando não se sabe.</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Woods { get; internal set; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Materiais com mais de um nome.</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, string> Groups { get; internal set; } = new Dictionary<string, string>();

    /// <summary>O que se junta do mundo, e com que ferramenta.</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, BlockSource> Sources { get; internal set; } = new Dictionary<string, BlockSource>();

    /// <summary>O que se fabrica ou funde.</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, BlockRecipe> Recipes { get; internal set; } = new Dictionary<string, BlockRecipe>();

    /// <summary>As peças que existem em toda madeira (porta, cerca...).</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, BlockRecipe> WoodRecipes { get; internal set; } = new Dictionary<string, BlockRecipe>();

    /// <summary>O nome falado do que não é ferramenta nem se junta do mundo.</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, string> Labels { get; internal set; } = new Dictionary<string, string>();

    /// <summary>Os apelidos de cada item (sem acento, minúsculos).</summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Names { get; internal set; } = new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>Um recurso pelo nome que se fala.</summary>
/// <param name="Label">Como mostrar.</param>
/// <param name="Blocks">Os blocos.</param>
/// <param name="Items">Os itens que contam.</param>
/// <param name="Aliases">Outras palavras para ele.</param>
/// <param name="Underground">Fica no subsolo.</param>
/// <param name="Surface">Só existe em cima da terra.</param>
/// <param name="BestY">Altura boa para procurar.</param>
public sealed record BlockWord(string Label, string Blocks, string Items, IReadOnlyList<string>? Aliases = null, bool Underground = false, bool Surface = false, int? BestY = null);

/// <summary>De onde se junta um material.</summary>
/// <param name="Word">A palavra em <see cref="BlockKnowledge.Words"/>.</param>
/// <param name="Tool">A ferramenta (vazio = a mão serve).</param>
/// <param name="Tier">O nível dela.</param>
public sealed record BlockSource(string Word, string Tool = "", int Tier = 0);

/// <summary>Como se faz um item.</summary>
/// <param name="Needs">Os ingredientes, na ordem de juntar, e quantos.</param>
/// <param name="Output">Quantos saem de uma vez.</param>
/// <param name="Table">Pede a mesa de trabalho.</param>
/// <param name="Furnace">Funde na fornalha.</param>
public sealed record BlockRecipe(IReadOnlyDictionary<string, int> Needs, int Output = 1, bool Table = false, bool Furnace = false);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(GameKnowledge))]
internal sealed partial class KnowledgeJson : JsonSerializerContext;
