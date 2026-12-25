using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ModBridge.AiFiles;

/// <summary>
/// XML docs (<c>&lt;Assembly&gt;.xml</c> do compilador) de um conjunto de assemblies: ids de documentação dos membros
/// (formato do compilador C#: <c>T:</c>, <c>M:</c>, <c>P:</c>, <c>F:</c>, <c>E:</c>) e o texto em Markdown.
/// Fonte: o recurso embutido (<see cref="AiResources.ApiDoc"/>); sem ele, o <c>.xml</c> ao lado do assembly ou em
/// <see cref="AppContext.BaseDirectory"/>.
/// </summary>
internal sealed partial class XmlDocs
{
    private readonly Dictionary<string, XElement> _members = new(StringComparer.Ordinal);

    /// <summary>Assemblies cujo XML doc foi encontrado.</summary>
    public List<string> Loaded { get; } = [];

    /// <summary>Assemblies sem XML doc (a referência sai só com as assinaturas).</summary>
    public List<string> Missing { get; } = [];

    public static XmlDocs Load(IEnumerable<Assembly> assemblies)
    {
        var docs = new XmlDocs();
        foreach (var assembly in assemblies)
        {
            var name = assembly.GetName().Name ?? string.Empty;
            XDocument? document = null;
            try
            {
                using var embedded = AiResources.ApiDoc(name);
                if (embedded is not null)
                {
                    document = XDocument.Load(embedded);
                }
                else
                {
                    foreach (var path in CandidatePaths(assembly, name))
                    {
                        if (File.Exists(path))
                        {
                            document = XDocument.Load(path);
                            break;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException)
            {
                document = null;
            }

            if (document is null)
            {
                docs.Missing.Add(name);
                continue;
            }

            docs.Loaded.Add(name);
            foreach (var member in document.Descendants("member"))
            {
                var id = (string?)member.Attribute("name");
                if (!string.IsNullOrEmpty(id))
                {
                    docs._members[id] = member;
                }
            }
        }

        return docs;
    }

    private static IEnumerable<string> CandidatePaths(Assembly assembly, string name)
    {
        string? location = null;
        try
        {
#pragma warning disable IL3000 // single-file: Location vazio (tratado)
            location = assembly.Location;
#pragma warning restore IL3000
        }
        catch (NotSupportedException)
        {
        }

        if (!string.IsNullOrEmpty(location))
        {
            yield return Path.ChangeExtension(location, ".xml");
        }

        yield return Path.Combine(AppContext.BaseDirectory, name + ".xml");
    }

    /// <summary>O elemento <c>&lt;member&gt;</c> de um id (nulo se não documentado).</summary>
    public XElement? Get(string? id) => id is not null && _members.TryGetValue(id, out var member) ? member : null;

    // ------------------------------------------------------------------ ids de documentação

    public static string TypeId(Type type) => "T:" + DefinitionName(type);

    public static string? MemberId(MemberInfo member)
    {
        var declaring = member.DeclaringType;
        if (declaring is null)
        {
            return null;
        }

        var owner = DefinitionName(declaring);
        switch (member)
        {
            case ConstructorInfo ctor:
                return "M:" + owner + "." + (ctor.IsStatic ? "#cctor" : "#ctor") + Parameters(ctor.GetParameters());
            case MethodInfo method:
            {
                var name = method.Name.Replace('.', '#');
                var arity = method.IsGenericMethodDefinition ? "``" + method.GetGenericArguments().Length : string.Empty;
                var id = "M:" + owner + "." + name + arity + Parameters(method.GetParameters());
                if (method.Name is "op_Implicit" or "op_Explicit")
                {
                    id += "~" + ParameterTypeName(method.ReturnType);
                }

                return id;
            }

            case PropertyInfo property:
            {
                var index = property.GetIndexParameters();
                return "P:" + owner + "." + property.Name.Replace('.', '#') + (index.Length > 0 ? Parameters(index) : string.Empty);
            }

            case FieldInfo field:
                return "F:" + owner + "." + field.Name;
            case EventInfo ev:
                return "E:" + owner + "." + ev.Name;
            default:
                return null;
        }
    }

    private static string Parameters(ParameterInfo[] parameters) =>
        parameters.Length == 0 ? string.Empty : "(" + string.Join(",", parameters.Select(p => ParameterTypeName(p.ParameterType))) + ")";

    /// <summary>Nome de definição (<c>Ns.Outer.Inner`1</c>): o do id <c>T:</c> e o dono dos membros.</summary>
    private static string DefinitionName(Type type)
    {
        if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            type = type.GetGenericTypeDefinition();
        }

        var name = type.FullName ?? ((type.Namespace is null ? string.Empty : type.Namespace + ".") + type.Name);
        return name.Replace('+', '.');
    }

    /// <summary>Tipo de parâmetro no formato do id (<c>System.Collections.Generic.IReadOnlyList{System.String}</c>, <c>`0</c>, <c>``0</c>).</summary>
    private static string ParameterTypeName(Type type)
    {
        if (type.IsByRef)
        {
            return ParameterTypeName(type.GetElementType()!) + "@";
        }

        if (type.IsPointer)
        {
            return ParameterTypeName(type.GetElementType()!) + "*";
        }

        if (type.IsArray)
        {
            var rank = type.GetArrayRank();
            var suffix = rank == 1 ? "[]" : "[" + string.Join(",", Enumerable.Repeat("0:", rank)) + "]";
            return ParameterTypeName(type.GetElementType()!) + suffix;
        }

        if (type.IsGenericParameter)
        {
            return (type.DeclaringMethod is not null ? "``" : "`") + type.GenericParameterPosition;
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            var args = type.GetGenericArguments();
            return ConstructedName(definition, args);
        }

        return (type.FullName ?? type.Name).Replace('+', '.');
    }

    /// <summary>
    /// Tipo genérico construído, com os argumentos distribuídos entre os níveis de aninhamento
    /// (<c>Outer{`0}.Inner{System.String}</c>).
    /// </summary>
    private static string ConstructedName(Type definition, Type[] args)
    {
        var chain = new List<Type>();
        for (var t = definition; t is not null; t = t.DeclaringType)
        {
            chain.Insert(0, t);
        }

        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(chain[0].Namespace))
        {
            sb.Append(chain[0].Namespace).Append('.');
        }

        var used = 0;
        for (var i = 0; i < chain.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('.');
            }

            var name = chain[i].Name;
            var tick = name.IndexOf('`');
            var count = 0;
            if (tick >= 0)
            {
                _ = int.TryParse(name[(tick + 1)..], out count);
                name = name[..tick];
            }

            sb.Append(name);
            if (count > 0 && used + count <= args.Length)
            {
                sb.Append('{').Append(string.Join(",", args.Skip(used).Take(count).Select(ParameterTypeName))).Append('}');
                used += count;
            }
        }

        return sb.ToString();
    }

    // ------------------------------------------------------------------ texto (XML doc → Markdown)

    /// <summary>Texto Markdown de uma seção (<c>summary</c>, <c>remarks</c>, <c>returns</c>, <c>value</c>, <c>example</c>).</summary>
    public static string Section(XElement? member, string name)
    {
        var element = member?.Element(name);
        return element is null ? string.Empty : Render(element);
    }

    /// <summary>Pares nome → texto de <c>&lt;param&gt;</c> (ou <c>&lt;typeparam&gt;</c>).</summary>
    public static IReadOnlyList<(string Name, string Text)> Named(XElement? member, string element)
    {
        if (member is null)
        {
            return [];
        }

        return member.Elements(element)
            .Select(e => ((string?)e.Attribute("name") ?? string.Empty, Render(e)))
            .Where(p => p.Item1.Length > 0 && p.Item2.Length > 0)
            .ToList();
    }

    /// <summary>Pares exceção → quando (<c>&lt;exception cref&gt;</c>).</summary>
    public static IReadOnlyList<(string Type, string Text)> Exceptions(XElement? member)
    {
        if (member is null)
        {
            return [];
        }

        return member.Elements("exception")
            .Select(e => (ShortCref((string?)e.Attribute("cref")), Render(e)))
            .Where(p => p.Item1.Length > 0)
            .ToList();
    }

    /// <summary>O membro só herda a documentação (<c>&lt;inheritdoc/&gt;</c>)? Devolve o cref (pode ser vazio) ou nulo.</summary>
    public static string? InheritDoc(XElement? member)
    {
        var inherit = member?.Element("inheritdoc");
        return inherit is null ? null : (string?)inherit.Attribute("cref") ?? string.Empty;
    }

    /// <summary>Converte o conteúdo de um elemento em Markdown (parágrafos, <c>código</c>, listas, links).</summary>
    public static string Render(XElement element)
    {
        var sb = new StringBuilder();
        RenderNodes(element.Nodes(), sb);
        return Tidy(sb.ToString());
    }

    private static void RenderNodes(IEnumerable<XNode> nodes, StringBuilder sb)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case XText text:
                    sb.Append(CollapseSpaces(text.Value));
                    break;
                case XElement el:
                    RenderElement(el, sb);
                    break;
            }
        }
    }

    private static void RenderElement(XElement el, StringBuilder sb)
    {
        switch (el.Name.LocalName)
        {
            case "c":
                sb.Append('`').Append(CollapseSpaces(el.Value).Trim()).Append('`');
                break;
            case "code":
                sb.Append("\n\n```csharp\n").Append(Dedent(el.Value)).Append("\n```\n\n");
                break;
            case "para":
                sb.Append("\n\n");
                RenderNodes(el.Nodes(), sb);
                sb.Append("\n\n");
                break;
            case "br":
                sb.Append('\n');
                break;
            case "see":
            case "seealso":
            {
                var cref = (string?)el.Attribute("cref");
                var href = (string?)el.Attribute("href");
                var langword = (string?)el.Attribute("langword");
                var inner = CollapseSpaces(el.Value).Trim();
                if (langword is not null)
                {
                    sb.Append('`').Append(langword).Append('`');
                }
                else if (href is not null)
                {
                    sb.Append('[').Append(inner.Length > 0 ? inner : href).Append("](").Append(href).Append(')');
                }
                else if (cref is not null)
                {
                    sb.Append('`').Append(inner.Length > 0 ? inner : ShortCref(cref)).Append('`');
                }
                else
                {
                    sb.Append(inner);
                }

                break;
            }

            case "paramref":
            case "typeparamref":
                sb.Append('`').Append((string?)el.Attribute("name") ?? string.Empty).Append('`');
                break;
            case "list":
                sb.Append("\n\n");
                foreach (var item in el.Elements("item").Concat(el.Elements("listheader")))
                {
                    var term = item.Element("term");
                    var description = item.Element("description");
                    sb.Append("- ");
                    if (term is not null)
                    {
                        sb.Append("**").Append(Render(term)).Append("**");
                        if (description is not null)
                        {
                            sb.Append(": ");
                        }
                    }

                    sb.Append(description is not null ? Render(description) : term is null ? Render(item) : string.Empty);
                    sb.Append('\n');
                }

                sb.Append('\n');
                break;
            case "inheritdoc":
                break;
            default:
                RenderNodes(el.Nodes(), sb);
                break;
        }
    }

    /// <summary><c>T:ModBridge.Sdk.CompanionApi</c> → <c>CompanionApi</c>; <c>M:Ns.T.M(System.String)</c> → <c>T.M</c>.</summary>
    public static string ShortCref(string? cref)
    {
        if (string.IsNullOrEmpty(cref))
        {
            return string.Empty;
        }

        var text = cref.Length > 2 && cref[1] == ':' ? cref[2..] : cref;
        var kind = cref.Length > 2 && cref[1] == ':' ? cref[0] : 'T';
        var paren = text.IndexOf('(');
        if (paren >= 0)
        {
            text = text[..paren];
        }

        var isCtor = text.Contains("#ctor", StringComparison.Ordinal) || text.Contains("#cctor", StringComparison.Ordinal);
        text = text.Replace(".#ctor", string.Empty, StringComparison.Ordinal).Replace(".#cctor", string.Empty, StringComparison.Ordinal);
        text = BacktickArity().Replace(text, string.Empty);
        text = text.Replace('{', '<').Replace('}', '>').Replace('#', '.');
        var parts = text.Split('.');
        var keep = kind is 'T' or 'N' || isCtor ? 1 : 2;
        var result = string.Join(".", parts.Skip(Math.Max(0, parts.Length - keep)));
        return isCtor ? result + " (construtor)" : result;
    }

    private static string CollapseSpaces(string text) => Whitespace().Replace(text, " ");

    private static string Dedent(string code)
    {
        var lines = code.Replace("\r\n", "\n").Split('\n').ToList();
        while (lines.Count > 0 && lines[0].Trim().Length == 0)
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var indent = lines.Where(l => l.Trim().Length > 0)
            .Select(l => l.Length - l.TrimStart().Length)
            .DefaultIfEmpty(0)
            .Min();
        return string.Join("\n", lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()));
    }

    /// <summary>Junta espaços, tira espaços no começo das linhas (fora dos blocos de código) e limita linhas vazias.</summary>
    private static string Tidy(string text)
    {
        var lines = text.Split('\n');
        var sb = new StringBuilder();
        var inCode = false;
        var blank = 0;
        foreach (var raw in lines)
        {
            if (raw.StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                blank = 0;
                sb.Append(raw.TrimEnd()).Append('\n');
                continue;
            }

            if (inCode)
            {
                sb.Append(raw.TrimEnd()).Append('\n');
                continue;
            }

            var line = raw.Trim();
            if (line.Length == 0)
            {
                if (++blank > 1 || sb.Length == 0)
                {
                    continue;
                }
            }
            else
            {
                blank = 0;
            }

            sb.Append(line).Append('\n');
        }

        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"`+\d+")]
    private static partial Regex BacktickArity();
}
