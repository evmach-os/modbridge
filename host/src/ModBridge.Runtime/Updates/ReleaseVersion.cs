using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace ModBridge.Runtime.Updates;

/// <summary>
/// Uma versão do ModBridge: <c>0.8.10</c>, <c>0.9.0-beta.1</c> ou, compilada num computador depois de uma tag,
/// <c>0.8.0-3-gabc1234</c> (docs/VERSOES.md). 0.8.10 vem depois de 0.8.9, e a beta, antes da final.
/// </summary>
public sealed partial record ReleaseVersion : IComparable<ReleaseVersion>
{
    private readonly string _text;

    private ReleaseVersion(string text, Match m)
    {
        _text = text;
        Numbers = (Number(m, 1), Number(m, 2), Number(m, 3));
        Pre = m.Groups["pre"].Value;
        Commits = m.Groups["commits"].Success ? Number(m, "commits") : 0;
    }

    /// <summary>A versão deste programa, com o sufixo de beta.</summary>
    public static ReleaseVersion Current { get; } = Parse(
        typeof(ReleaseVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0-dev");

    private (int Major, int Minor, int Patch) Numbers { get; }

    private string Pre { get; }

    private int Commits { get; }

    /// <summary>Pré-lançamento (<c>-beta.1</c>)?</summary>
    public bool IsBeta => Pre.Length > 0;

    /// <summary>Saiu numa release? Falso para o que foi compilado num computador.</summary>
    public bool IsPublished => Commits == 0 && Numbers != (0, 0, 0);

    /// <summary>Lê uma versão, com ou sem o <c>v</c> da tag; nulo se não for uma.</summary>
    public static ReleaseVersion? TryParse(string? text)
    {
        var clean = (text ?? string.Empty).Trim().Split('+')[0].TrimStart('v');
        return clean.Length <= 64 && Format().Match(clean) is { Success: true } m ? new ReleaseVersion(clean, m) : null;
    }

    /// <summary>Lê uma versão.</summary>
    /// <exception cref="FormatException">Não é uma versão.</exception>
    public static ReleaseVersion Parse(string text) => TryParse(text) ?? throw new FormatException($"\"{text}\" não é uma versão.");

    /// <inheritdoc />
    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var order = Numbers.CompareTo(other.Numbers);
        order = order != 0 ? order : ComparePre(Pre, other.Pre);
        return order != 0 ? order : Commits.CompareTo(other.Commits);
    }

    /// <inheritdoc />
    public bool Equals(ReleaseVersion? other) => other is not null && CompareTo(other) == 0;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Numbers, Pre.ToUpperInvariant(), Commits);

    /// <inheritdoc />
    public override string ToString() => _text;

    // A regra do semver: parte a parte, número com número, e número antes de texto.
    private static int ComparePre(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return b.Length.CompareTo(a.Length);
        }

        var (x, y) = (a.Split('.', '-'), b.Split('.', '-'));
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            var (isX, isY) = (int.TryParse(x[i], NumberStyles.None, CultureInfo.InvariantCulture, out var nx), int.TryParse(y[i], NumberStyles.None, CultureInfo.InvariantCulture, out var ny));
            var order = isX && isY ? nx.CompareTo(ny) : isX != isY ? (isX ? -1 : 1) : string.Compare(x[i], y[i], StringComparison.OrdinalIgnoreCase);
            if (order != 0)
            {
                return order;
            }
        }

        return x.Length.CompareTo(y.Length);
    }

    private static int Number(Match m, object group) =>
        int.Parse((group is int i ? m.Groups[i] : m.Groups[(string)group]).Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^([0-9]{1,6})\.([0-9]{1,6})\.([0-9]{1,6})(?:-(?<pre>[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*?))??(?:-(?<commits>[0-9]{1,6})-g[0-9a-f]{4,40})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Format();
}
