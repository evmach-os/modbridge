using System.Globalization;
using System.Text;

namespace ModBridge.Voxels;

/// <summary>
/// Casa ids de bloco ou de item com uma lista de padrões, separados por <c>|</c> ou vírgula:
/// <list type="bullet">
/// <item><c>minecraft:stone</c> — o id exato;</item>
/// <item><c>stone</c> — o id sem o prefixo do jogo (casa <c>minecraft:stone</c> e <c>mock:stone</c>);</item>
/// <item><c>*_ore</c>, <c>minecraft:*_log</c> — curinga <c>*</c>;</item>
/// <item><c>#logs</c>, <c>#minecraft:iron_ores</c> — tag do jogo (só para blocos: vem do <see cref="BlockProps"/>);</item>
/// <item><c>!minecraft:diorite</c> — exclui.</item>
/// </list>
/// </summary>
public sealed class BlockMatcher
{
    private readonly List<string> _include = [];
    private readonly List<string> _exclude = [];

    /// <summary>Lê os padrões.</summary>
    public BlockMatcher(string patterns)
    {
        foreach (var raw in (patterns ?? string.Empty).Split(['|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.StartsWith('!'))
            {
                _exclude.Add(raw[1..].Trim().ToLowerInvariant());
            }
            else
            {
                _include.Add(raw.ToLowerInvariant());
            }
        }

        Patterns = patterns ?? string.Empty;
    }

    /// <summary>Os padrões como vieram.</summary>
    public string Patterns { get; }

    /// <summary>Não tem nenhum padrão de inclusão.</summary>
    public bool IsEmpty => _include.Count == 0;

    /// <summary>O bloco casa (por id ou tag).</summary>
    public bool Matches(BlockProps block)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (!block.Known || block.IsAir)
        {
            return false;
        }

        return _include.Any(p => One(p, block.Id, block)) && !_exclude.Any(p => One(p, block.Id, block));
    }

    /// <summary>O id (de item ou bloco) casa; tags não contam aqui.</summary>
    public bool MatchesId(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        return _include.Any(p => One(p, id, null)) && !_exclude.Any(p => One(p, id, null));
    }

    /// <inheritdoc />
    public override string ToString() => Patterns;

    private static bool One(string pattern, string id, BlockProps? block)
    {
        if (pattern.StartsWith('#'))
        {
            return block?.HasTag(pattern) == true;
        }

        // Com prefixo, o prefixo tem de bater; o nome compara sem pastas ("mock:item/stick" casa "mock:stick").
        var lowerId = id.ToLowerInvariant();
        var path = BlockProps.PathOf(lowerId);
        var colon = pattern.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            var idColon = lowerId.IndexOf(':', StringComparison.Ordinal);
            var idNs = idColon < 0 ? string.Empty : lowerId[..idColon];
            if (!string.Equals(idNs, pattern[..colon], StringComparison.Ordinal))
            {
                return false;
            }

            pattern = pattern[(colon + 1)..];
        }

        return pattern.Contains('*', StringComparison.Ordinal) ? Glob(pattern, path) : path == pattern;
    }

    private static bool Glob(string pattern, string text)
    {
        var parts = pattern.Split('*');
        var pos = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0)
            {
                continue;
            }

            if (i == 0)
            {
                if (!text.StartsWith(part, StringComparison.Ordinal))
                {
                    return false;
                }

                pos = part.Length;
                continue;
            }

            var found = text.IndexOf(part, pos, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            pos = found + part.Length;
        }

        return parts[^1].Length == 0 || text.EndsWith(parts[^1], StringComparison.Ordinal);
    }
}

/// <summary>
/// Um recurso que dá para pedir por nome ("pedra", "ferro"): que blocos minerar, que itens contam como "ter", e dicas de
/// onde achar.
/// </summary>
/// <param name="Key">A chave (ex.: <c>pedra</c>).</param>
/// <param name="Label">O nome para falar (ex.: <c>"pedra"</c>).</param>
/// <param name="Blocks">Os blocos que dão o recurso.</param>
/// <param name="Items">Os itens que contam (o que cai deles).</param>
/// <param name="Underground">Fica no subsolo (minério de profundidade): sem achar por perto, cava para baixo.</param>
/// <param name="BestY">Altura boa para procurar (nulo = qualquer).</param>
public sealed record ResourceSpec(string Key, string Label, BlockMatcher Blocks, BlockMatcher Items, bool Underground = false, int? BestY = null)
{
    /// <summary>Só existe em cima da terra (madeira): sem achar no raio, NÃO cava procurando.</summary>
    public bool Surface { get; init; }

    /// <summary>Um recurso a partir de um id/tag cru (o item que conta é o próprio id, ou o drop do bloco).</summary>
    public static ResourceSpec Raw(string spec) =>
        new(spec, spec, new BlockMatcher(spec), new BlockMatcher(spec.StartsWith('#') ? string.Empty : spec));
}

/// <summary>
/// O vocabulário de recursos de um jogo: palavras (pt-BR e inglês) → <see cref="ResourceSpec"/>. O padrão de cada jogo
/// vem de <see cref="VoxelGame"/>; o projeto pode trocar qualquer palavra (<see cref="Define"/>), por exemplo para que
/// "pedra" aceite também ardósia.
/// </summary>
public sealed class VoxelVocabulary
{
    private readonly Dictionary<string, ResourceSpec> _words = new(StringComparer.Ordinal);

    /// <summary>As chaves e os recursos (cada recurso aparece uma vez por palavra que o chama).</summary>
    public IReadOnlyDictionary<string, ResourceSpec> Words => _words;

    /// <summary>
    /// Define (ou troca) um recurso e as palavras que o chamam.
    /// <code>
    /// vocab.Define("pedra", "pedra", blocks: "minecraft:stone|minecraft:cobblestone", items: "minecraft:cobblestone", aliases: ["pedregulho", "stone"]);
    /// </code>
    /// </summary>
    public ResourceSpec Define(
        string key,
        string label,
        string blocks,
        string items,
        bool underground = false,
        int? bestY = null,
        IEnumerable<string>? aliases = null,
        bool surface = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var spec = new ResourceSpec(key, label, new BlockMatcher(blocks), new BlockMatcher(items), underground, bestY) { Surface = surface };
        _words[Normalize(key)] = spec;
        foreach (var alias in aliases ?? [])
        {
            if (!string.IsNullOrWhiteSpace(alias))
            {
                _words[Normalize(alias)] = spec;
            }
        }

        return spec;
    }

    /// <summary>
    /// Acha o recurso de um texto: uma palavra conhecida (sem ligar para acento, maiúscula e plural), ou um id/tag cru
    /// (<c>minecraft:iron_ore</c>, <c>#minecraft:logs</c>). Nulo = não sei o que é.
    /// </summary>
    public ResourceSpec? Resolve(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var t = text.Trim();
        foreach (var n in Candidates(Normalize(t).Trim('.', '!', '?', ',', ';', '"', '\'', ' ')))
        {
            if (_words.TryGetValue(n, out var spec))
            {
                return spec;
            }

            foreach (var cut in new[] { "s", "es" })
            {
                if (n.Length > cut.Length + 2 && n.EndsWith(cut, StringComparison.Ordinal) && _words.TryGetValue(n[..^cut.Length], out spec))
                {
                    return spec;
                }
            }
        }

        return t.Contains(':', StringComparison.Ordinal) || t.StartsWith('#') || t.Contains('*', StringComparison.Ordinal)
            ? ResourceSpec.Raw(t)
            : null;
    }

    // O texto e versões sem o "enfeite" que as pessoas e a IA põem: artigo ("umas pedras"), "minério de ferro",
    // "bloco de terra", "ferro cru".
    private static IEnumerable<string> Candidates(string n)
    {
        yield return n;
        var words = n.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        string[] skipFront = ["o", "a", "os", "as", "um", "uma", "uns", "umas", "de", "do", "da", "dos", "das", "minerio", "minerios", "bloco", "blocos", "pedaco", "pedacos", "algum", "alguma", "alguns", "algumas", "mais"];
        string[] skipBack = ["cru", "crus", "bruto", "brutos", "bruta", "ore", "ores", "block", "blocks"];
        while (words.Count > 1 && skipFront.Contains(words[0]))
        {
            words.RemoveAt(0);
            yield return string.Join(' ', words);
        }

        while (words.Count > 1 && skipBack.Contains(words[^1]))
        {
            words.RemoveAt(words.Count - 1);
            yield return string.Join(' ', words);
        }
    }

    /// <summary>As palavras conhecidas (para mostrar ao usuário ou à IA).</summary>
    public IEnumerable<string> Labels() => _words.Values.Select(s => s.Label).Distinct(StringComparer.Ordinal);

    /// <summary>Minúsculas, sem acento, espaços normalizados.</summary>
    public static string Normalize(string text)
    {
        var decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch == '_' || ch == '-' ? ' ' : ch);
            }
        }

        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
