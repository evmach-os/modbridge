using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace ModBridge.Studio.Language;

/// <summary>Partes da documentação XML de um símbolo, já em Markdown.</summary>
/// <param name="Summary">Resumo (<c>&lt;summary&gt;</c>) ou nulo.</param>
/// <param name="Returns">Retorno (<c>&lt;returns&gt;</c>) ou nulo.</param>
/// <param name="Parameters">Documentação por nome de parâmetro (<c>&lt;param&gt;</c>).</param>
internal sealed record DocumentationParts(string? Summary, string? Returns, IReadOnlyDictionary<string, string> Parameters)
{
    /// <summary>Sem documentação.</summary>
    public static DocumentationParts Empty { get; } = new(null, null, new Dictionary<string, string>());
}

/// <summary>Converte comentários de documentação XML (<c>///</c>) em Markdown simples.</summary>
internal static partial class DocumentationFormatter
{
    /// <summary>Documentação de um símbolo (métodos de extensão reduzidos e genéricos construídos usam a definição original).</summary>
    public static DocumentationParts ForSymbol(ISymbol? symbol, CancellationToken cancellationToken)
    {
        if (symbol is null)
        {
            return DocumentationParts.Empty;
        }

        var source = (symbol is IMethodSymbol { ReducedFrom: { } reducedFrom } ? reducedFrom : symbol).OriginalDefinition;
        string? xml;
        try
        {
            xml = source.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException)
        {
            xml = null;
        }

        return Parse(xml);
    }

    /// <summary>Lê o XML de documentação (elemento <c>member</c> ou fragmento).</summary>
    public static DocumentationParts Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return DocumentationParts.Empty;
        }

        XElement root;
        try
        {
            var body = xml.TrimStart();
            if (body.StartsWith("<?xml", StringComparison.Ordinal))
            {
                var end = body.IndexOf("?>", StringComparison.Ordinal);
                body = end >= 0 ? body[(end + 2)..] : body;
            }

            root = XElement.Parse("<doc>" + body + "</doc>", LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return DocumentationParts.Empty;
        }

        var member = root.Element("member") ?? root;
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var param in member.Elements("param"))
        {
            var name = (string?)param.Attribute("name");
            var text = Render(param);
            if (!string.IsNullOrEmpty(name) && text is not null)
            {
                parameters.TryAdd(name, text);
            }
        }

        return new DocumentationParts(Render(member.Element("summary")), Render(member.Element("returns")), parameters);
    }

    /// <summary>Converte um elemento em Markdown (nulo se vazio).</summary>
    public static string? Render(XElement? element)
    {
        if (element is null)
        {
            return null;
        }

        var sb = new StringBuilder();
        AppendNodes(sb, element);
        var text = Normalize(sb.ToString());
        return text.Length == 0 ? null : text;
    }

    private static void AppendNodes(StringBuilder sb, XElement element)
    {
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text:
                    sb.Append(WhitespaceRegex().Replace(text.Value, " "));
                    break;
                case XElement child:
                    AppendElement(sb, child);
                    break;
            }
        }
    }

    private static void AppendElement(StringBuilder sb, XElement element)
    {
        switch (element.Name.LocalName)
        {
            case "see":
            case "seealso":
                var cref = (string?)element.Attribute("cref");
                var langword = (string?)element.Attribute("langword");
                var href = (string?)element.Attribute("href");
                var inner = element.Nodes().Any() ? Render(element) : null;
                if (!string.IsNullOrEmpty(href))
                {
                    sb.Append('[').Append(inner ?? href).Append("](").Append(href).Append(')');
                }
                else if (inner is not null)
                {
                    sb.Append(inner);
                }
                else if (!string.IsNullOrEmpty(langword))
                {
                    sb.Append('`').Append(langword).Append('`');
                }
                else if (!string.IsNullOrEmpty(cref))
                {
                    sb.Append('`').Append(SimplifyCref(cref)).Append('`');
                }

                break;
            case "paramref":
            case "typeparamref":
                sb.Append('`').Append((string?)element.Attribute("name")).Append('`');
                break;
            case "c":
                sb.Append('`').Append(element.Value.Trim()).Append('`');
                break;
            case "code":
                sb.Append("\n\n```csharp\n").Append(Dedent(element.Value)).Append("\n```\n\n");
                break;
            case "para":
                sb.Append("\n\n");
                AppendNodes(sb, element);
                sb.Append("\n\n");
                break;
            case "br":
                sb.Append('\n');
                break;
            case "b":
            case "strong":
                sb.Append("**");
                AppendNodes(sb, element);
                sb.Append("**");
                break;
            case "i":
            case "em":
                sb.Append('_');
                AppendNodes(sb, element);
                sb.Append('_');
                break;
            case "list":
                sb.Append('\n');
                foreach (var item in element.Elements("item"))
                {
                    var term = Render(item.Element("term"));
                    var description = Render(item.Element("description"));
                    sb.Append("\n- ");
                    if (term is null && description is null)
                    {
                        sb.Append(Render(item));
                    }
                    else
                    {
                        if (term is not null)
                        {
                            sb.Append("**").Append(term).Append("**");
                            if (description is not null)
                            {
                                sb.Append(" — ");
                            }
                        }

                        sb.Append(description);
                    }
                }

                sb.Append("\n\n");
                break;
            default:
                AppendNodes(sb, element);
                break;
        }
    }

    /// <summary><c>T:ModBridge.Sdk.GameSession</c> → <c>GameSession</c>; <c>M:A.B.C(System.Int32)</c> → <c>B.C</c>.</summary>
    private static string SimplifyCref(string cref)
    {
        var text = cref.Length > 2 && cref[1] == ':' ? cref[2..] : cref;
        var paren = text.IndexOf('(', StringComparison.Ordinal);
        if (paren >= 0)
        {
            text = text[..paren];
        }

        text = text.Replace("{", "<", StringComparison.Ordinal).Replace("}", ">", StringComparison.Ordinal);
        var parts = text.Split('.');
        var kind = cref.Length > 2 && cref[1] == ':' ? cref[0] : 'T';
        var simple = kind is 'M' or 'P' or 'F' or 'E' && parts.Length >= 2
            ? parts[^2] + "." + parts[^1]
            : parts[^1];
        return GenericArityRegex().Replace(simple, string.Empty);
    }

    private static string Dedent(string code)
    {
        var lines = code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var indent = lines
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l.Length - l.TrimStart().Length)
            .DefaultIfEmpty(0)
            .Min();
        return string.Join('\n', lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()));
    }

    /// <summary>Apara espaços nas pontas das linhas e junta linhas em branco, preservando blocos de código.</summary>
    private static string Normalize(string text)
    {
        var parts = text.Split("```", StringSplitOptions.None);
        for (var i = 0; i < parts.Length; i += 2)
        {
            var part = SpacesAroundNewLineRegex().Replace(parts[i], "\n");
            part = ManyNewLinesRegex().Replace(part, "\n\n");
            part = MultipleSpacesRegex().Replace(part, " ");
            parts[i] = part;
        }

        return string.Join("```", parts).Trim();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"[ \t]*\n[ \t]*")]
    private static partial Regex SpacesAroundNewLineRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyNewLinesRegex();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex MultipleSpacesRegex();

    [GeneratedRegex(@"`\d+")]
    private static partial Regex GenericArityRegex();
}
