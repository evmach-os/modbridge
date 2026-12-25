using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace ModBridge.Studio.Language;

/// <summary>Documento gerado a partir dos metadados de um tipo de topo.</summary>
/// <param name="Path">Caminho virtual (sob <see cref="LanguageService.MetadataRoot"/>; nunca gravado em disco).</param>
/// <param name="Title">Título da aba (ex.: <c>List&lt;T&gt; [metadados]</c>).</param>
/// <param name="Text">Texto gerado (quebras de linha <c>\n</c>).</param>
/// <param name="Anchors">
/// Trecho do nome de cada tipo/membro escrito, chaveado por <see cref="DocumentationCommentId.CreateDeclarationId"/>.
/// </param>
internal sealed record MetadataDocument(string Path, string Title, SourceText Text, IReadOnlyDictionary<string, TextSpan> Anchors);

/// <summary>
/// Gera o "código" de um tipo de metadados, como o "[from metadata]" do Visual Studio: assinaturas públicas e
/// protegidas com a documentação XML em <c>///</c>, sem o corpo dos métodos (não precisa compilar; é só leitura).
/// </summary>
/// <remarks>
/// Regras: membros <c>public</c>/<c>protected</c>/<c>protected internal</c>; sem membros implícitos, nomes gerados
/// (com <c>&lt;</c>), acessores, construtor estático e membros gerados de record (<c>EqualityContract</c>,
/// <c>PrintMembers</c>). Membros de interface sem <c>public</c>/<c>abstract</c>. Atributos: só <c>[Flags]</c> e
/// <c>[Obsolete]</c>. Os <c>using</c> saem dos namespaces dos tipos citados (System primeiro), sem o do próprio tipo.
/// </remarks>
internal static class MetadataAsSource
{
    private const string Suffix = " [metadados]";

    /// <summary>Tipos citados nas assinaturas: nome curto (com os tipos que contêm), tipos especiais e anulabilidade.</summary>
    private static readonly SymbolDisplayFormat s_typeFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>Título da aba: nome com os parâmetros de tipo (ex.: <c>List&lt;T&gt;</c>).</summary>
    private static readonly SymbolDisplayFormat s_titleFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters);

    /// <summary>
    /// Tipo de topo (sem tipo que o contenha) do símbolo, na definição original: o próprio tipo, o tipo do membro, o
    /// dono do parâmetro... Nulo para namespaces e símbolos sem tipo.
    /// </summary>
    public static INamedTypeSymbol? GetTopLevelType(ISymbol symbol)
    {
        for (var current = symbol; current is not null; current = current.ContainingSymbol)
        {
            if (current is INamedTypeSymbol type)
            {
                var top = type;
                while (top.ContainingType is { } containing)
                {
                    top = containing;
                }

                return top.OriginalDefinition;
            }
        }

        return null;
    }

    /// <summary>
    /// Caminho virtual do documento: <c>MetadataRoot\&lt;nome do assembly&gt;\&lt;nome de metadados completo&gt;.cs</c>
    /// (ex.: <c>...\ModBridge.Scripting\ModBridge.Scripting.ScriptContext.cs</c>), já normalizado.
    /// </summary>
    public static string GetPath(INamedTypeSymbol topLevelType)
    {
        var assemblyName = topLevelType.ContainingAssembly?.Identity.Name;
        return ProjectLayout.NormalizePath(Path.Combine(
            LanguageService.MetadataRoot,
            SanitizeFileName(string.IsNullOrEmpty(assemblyName) ? "desconhecido" : assemblyName),
            SanitizeFileName(GetFullMetadataName(topLevelType)) + ".cs"));
    }

    /// <summary>
    /// Lê de um caminho virtual (normalizado) o nome do assembly (pasta) e o nome de metadados do tipo (arquivo sem
    /// <c>.cs</c>) — o inverso de <see cref="GetPath"/>.
    /// </summary>
    public static bool TryParsePath(string fullPath, out string assemblyName, out string typeMetadataName)
    {
        assemblyName = string.Empty;
        typeMetadataName = string.Empty;
        var root = LanguageService.MetadataRoot + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = fullPath[root.Length..].Split(Path.DirectorySeparatorChar);
        if (segments.Length != 2 || segments[0].Length == 0 || segments[1].Length <= 3 ||
            !segments[1].EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        assemblyName = segments[0];
        typeMetadataName = segments[1][..^3];
        return true;
    }

    /// <summary>Acha um tipo de topo pelo nome do assembly e nome de metadados, entre as referências da compilação.</summary>
    public static INamedTypeSymbol? FindType(Compilation compilation, string assemblyName, string typeMetadataName)
    {
        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly &&
                string.Equals(assembly.Identity.Name, assemblyName, StringComparison.OrdinalIgnoreCase) &&
                assembly.GetTypeByMetadataName(typeMetadataName) is { ContainingType: null } type)
            {
                return type;
            }
        }

        return null;
    }

    /// <summary>
    /// Id de documentação da declaração (<c>T:</c>, <c>M:</c>, <c>P:</c>, <c>F:</c>, <c>E:</c>) ou nulo para símbolos
    /// sem id (parâmetros, parâmetros de tipo, locais, namespaces).
    /// </summary>
    public static string? TryGetDeclarationId(ISymbol symbol)
    {
        if (symbol is not (INamedTypeSymbol or IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol))
        {
            return null;
        }

        try
        {
            var id = DocumentationCommentId.CreateDeclarationId(symbol);
            return string.IsNullOrEmpty(id) ? null : id;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Gera o documento do tipo de topo (texto, título, caminho virtual e âncoras).</summary>
    public static MetadataDocument Generate(INamedTypeSymbol topLevelType, CancellationToken ct)
    {
        var type = topLevelType.OriginalDefinition;
        var ns = type.ContainingNamespace;
        var namespaceName = ns is null || ns.IsGlobalNamespace ? null : GetNamespaceName(ns);
        var writer = new Writer(namespaceName, ct);
        writer.WriteType(type, namespaceName is null ? 0 : 1);

        var sb = new StringBuilder();
        sb.Append("#region Assembly ").Append(type.ContainingAssembly?.Identity.GetDisplayName() ?? "?").Append('\n');
        sb.Append("// Gerado pelo ModBridge Studio a partir dos metadados (só leitura, sem o corpo dos métodos).\n");
        sb.Append("#endregion\n\n");

        var usings = writer.Namespaces
            .OrderBy(n => IsSystemNamespace(n) ? 0 : 1)
            .ThenBy(n => n, StringComparer.Ordinal)
            .ToList();
        foreach (var name in usings)
        {
            sb.Append("using ").Append(name).Append(";\n");
        }

        if (usings.Count > 0)
        {
            sb.Append('\n');
        }

        if (namespaceName is not null)
        {
            sb.Append("namespace ").Append(namespaceName).Append("\n{\n");
        }

        var bodyStart = sb.Length;
        sb.Append(writer.Text);
        if (namespaceName is not null)
        {
            sb.Append("}\n");
        }

        var anchors = new Dictionary<string, TextSpan>(StringComparer.Ordinal);
        foreach (var (id, span) in writer.Anchors)
        {
            anchors[id] = new TextSpan(bodyStart + span.Start, span.Length);
        }

        return new MetadataDocument(GetPath(type), GetTitle(type), SourceText.From(sb.ToString(), Encoding.UTF8), anchors);
    }

    /// <summary>Linhas da documentação XML do símbolo, prontas para vir depois de <c>/// </c> (vazio se não houver ou se o XML não parsear).</summary>
    internal static IReadOnlyList<string> GetDocumentationLines(ISymbol symbol, CancellationToken ct)
    {
        string? xml;
        try
        {
            xml = symbol.GetDocumentationCommentXml(expandIncludes: true, cancellationToken: ct);
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(xml))
        {
            return [];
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
            return [];
        }

        // Conteúdo interno de <member>: cada elemento de topo (summary, param, returns...) com a indentação comum removida.
        var member = root.Element("member") ?? root;
        var lines = new List<string>();
        foreach (var node in member.Nodes())
        {
            switch (node)
            {
                case XElement element:
                    lines.AddRange(Dedent(element.ToString(SaveOptions.DisableFormatting)));
                    break;
                case XText text when !string.IsNullOrWhiteSpace(text.Value):
                    foreach (var line in SplitLines(text.ToString(SaveOptions.DisableFormatting)))
                    {
                        var trimmed = line.Trim();
                        if (trimmed.Length > 0)
                        {
                            lines.Add(trimmed);
                        }
                    }

                    break;
            }
        }

        return lines;
    }

    private static string GetTitle(INamedTypeSymbol type) => type.ToDisplayString(s_titleFormat) + Suffix;

    /// <summary>Nome de metadados completo de um tipo de topo (ex.: <c>System.Collections.Generic.List`1</c>).</summary>
    private static string GetFullMetadataName(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace ? type.MetadataName : GetNamespaceName(ns) + "." + type.MetadataName;
    }

    private static string GetNamespaceName(INamespaceSymbol ns)
    {
        var parts = new Stack<string>();
        for (var current = ns; current is { IsGlobalNamespace: false }; current = current.ContainingNamespace)
        {
            parts.Push(current.Name);
        }

        return string.Join(".", parts);
    }

    private static bool IsSystemNamespace(string name) =>
        name == "System" || name.StartsWith("System.", StringComparison.Ordinal);

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0)
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    /// <summary>Linhas de um elemento XML: a primeira como está, as demais sem a indentação comum.</summary>
    private static List<string> Dedent(string xml)
    {
        var lines = SplitLines(xml).Select(l => l.TrimEnd()).ToList();
        var indent = int.MaxValue;
        for (var i = 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Length > 0)
            {
                indent = Math.Min(indent, line.Length - line.TrimStart().Length);
            }
        }

        if (indent == int.MaxValue)
        {
            indent = 0;
        }

        for (var i = 1; i < lines.Count; i++)
        {
            var line = lines[i];
            lines[i] = line.Length == 0 ? line : line[Math.Min(indent, line.Length)..];
        }

        return lines;
    }

    private static bool IsVisible(Accessibility accessibility) =>
        accessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;

    /// <summary>O símbolo e todos os tipos que o contêm são visíveis fora do assembly?</summary>
    private static bool IsExternallyVisible(ISymbol symbol)
    {
        for (var current = symbol; current is not null and not INamespaceSymbol; current = current.ContainingSymbol)
        {
            if (!IsVisible(current.DeclaredAccessibility))
            {
                return false;
            }
        }

        return true;
    }

    private static string AccessibilityText(Accessibility accessibility) => accessibility switch
    {
        Accessibility.Public => "public ",
        Accessibility.Protected => "protected ",
        Accessibility.ProtectedOrInternal => "protected internal ",
        Accessibility.Internal => "internal ",
        Accessibility.ProtectedAndInternal => "private protected ",
        Accessibility.Private => "private ",
        _ => string.Empty,
    };

    private static string Escape(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    private static string Indentation(int depth) => new(' ', depth * 4);

    /// <summary>Texto de um operador (<c>op_Addition</c> → <c>+</c>) ou nulo se o nome não é de operador.</summary>
    private static string? OperatorText(string metadataName)
    {
        var kind = SyntaxFacts.GetOperatorKind(metadataName);
        if (kind == SyntaxKind.None)
        {
            return null;
        }

        var text = SyntaxFacts.GetText(kind);
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static bool IsCheckedOperator(string metadataName) =>
        metadataName.StartsWith("op_Checked", StringComparison.Ordinal);

    /// <summary>Literal C# de uma constante primitiva (com sufixo nos números que precisam).</summary>
    private static string FormatPrimitive(object? value)
    {
        switch (value)
        {
            case null:
                return "null";
            case float f:
                if (float.IsNaN(f))
                {
                    return "float.NaN";
                }

                if (float.IsInfinity(f))
                {
                    return f > 0 ? "float.PositiveInfinity" : "float.NegativeInfinity";
                }

                return f.ToString("R", CultureInfo.InvariantCulture) + "F";
            case double d:
                if (double.IsNaN(d))
                {
                    return "double.NaN";
                }

                if (double.IsInfinity(d))
                {
                    return d > 0 ? "double.PositiveInfinity" : "double.NegativeInfinity";
                }

                return d.ToString("R", CultureInfo.InvariantCulture) + "D";
            case decimal m:
                return m.ToString(CultureInfo.InvariantCulture) + "M";
            case long l:
                return l.ToString(CultureInfo.InvariantCulture) + "L";
            case ulong ul:
                return ul.ToString(CultureInfo.InvariantCulture) + "UL";
            case uint u:
                return u.ToString(CultureInfo.InvariantCulture) + "U";
            default:
                return SymbolDisplay.FormatPrimitive(value, quoteStrings: true, useHexadecimalNumbers: false)
                    ?? Convert.ToString(value, CultureInfo.InvariantCulture)
                    ?? string.Empty;
        }
    }

    /// <summary>Ordem dos grupos de membros: campos, construtores, propriedades, eventos, métodos, operadores, tipos aninhados.</summary>
    private static int MemberOrder(ISymbol member) => member switch
    {
        IFieldSymbol => 0,
        IMethodSymbol { MethodKind: MethodKind.Constructor } => 1,
        IMethodSymbol { MethodKind: MethodKind.Destructor } => 2,
        IPropertySymbol => 3,
        IEventSymbol => 4,
        IMethodSymbol { MethodKind: MethodKind.Ordinary } => 5,
        IMethodSymbol => 6,
        _ => 7,
    };

    private static bool ShouldWrite(INamedTypeSymbol type, ISymbol member)
    {
        if (member.IsImplicitlyDeclared || member.Name.Contains('<') || !IsVisible(member.DeclaredAccessibility))
        {
            return false;
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return member is IFieldSymbol { HasConstantValue: true };
        }

        return member switch
        {
            // Acessores, construtor estático e implementações explícitas ficam de fora (os acessores saem na propriedade/evento).
            IMethodSymbol method =>
                (method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor or MethodKind.Destructor or
                    MethodKind.UserDefinedOperator or MethodKind.Conversion) &&
                !(type.IsRecord && method.Name == "PrintMembers"),
            IPropertySymbol property => !(type.IsRecord && property.Name == "EqualityContract"),
            IFieldSymbol or IEventSymbol or INamedTypeSymbol => true,
            _ => false,
        };
    }

    /// <summary>Escreve o corpo (tipo e membros) e junta as âncoras e os namespaces citados.</summary>
    private sealed class Writer
    {
        private readonly StringBuilder _sb = new();
        private readonly Dictionary<string, TextSpan> _anchors = new(StringComparer.Ordinal);
        private readonly HashSet<string> _namespaces = new(StringComparer.Ordinal);
        private readonly string? _ownNamespace;
        private readonly CancellationToken _ct;

        public Writer(string? ownNamespace, CancellationToken ct)
        {
            _ownNamespace = ownNamespace;
            _ct = ct;
        }

        /// <summary>Texto escrito (o corpo dentro do namespace).</summary>
        public StringBuilder Text => _sb;

        /// <summary>Âncoras relativas ao início de <see cref="Text"/>.</summary>
        public IReadOnlyDictionary<string, TextSpan> Anchors => _anchors;

        /// <summary>Namespaces dos tipos citados (sem o do próprio tipo).</summary>
        public IEnumerable<string> Namespaces => _namespaces;

        public void WriteType(INamedTypeSymbol type, int depth)
        {
            _ct.ThrowIfCancellationRequested();
            var indent = Indentation(depth);
            var inInterface = type.ContainingType is { TypeKind: TypeKind.Interface };
            WriteDocumentation(type, indent);
            WriteAttributes(type, indent);
            _sb.Append(indent);
            AppendAccessibility(type.DeclaredAccessibility, inInterface);

            if (type.TypeKind == TypeKind.Delegate && type.DelegateInvokeMethod is { } invoke)
            {
                _sb.Append("delegate ");
                AppendReturnType(invoke);
                AppendAnchored(type, Escape(type.Name));
                AppendTypeParameters(type.TypeParameters);
                AppendParameters(invoke.Parameters, isExtension: false);
                AppendConstraints(type.TypeParameters);
                _sb.Append(";\n");
                return;
            }

            _sb.Append(TypeKeyword(type)).Append(' ');
            AppendAnchored(type, Escape(type.Name));
            AppendTypeParameters(type.TypeParameters);
            AppendBaseList(type);
            AppendConstraints(type.TypeParameters);
            _sb.Append('\n').Append(indent).Append("{\n");

            var members = type.GetMembers()
                .Where(m => ShouldWrite(type, m))
                .OrderBy(m => MemberOrder(m))
                .ToList();
            for (var i = 0; i < members.Count; i++)
            {
                if (i > 0)
                {
                    _sb.Append('\n');
                }

                WriteMember(type, members[i], depth + 1);
            }

            _sb.Append(indent).Append("}\n");
        }

        private void WriteMember(INamedTypeSymbol type, ISymbol member, int depth)
        {
            _ct.ThrowIfCancellationRequested();
            if (member is INamedTypeSymbol nested)
            {
                WriteType(nested, depth);
                return;
            }

            var indent = Indentation(depth);
            var inInterface = type.TypeKind == TypeKind.Interface;
            WriteDocumentation(member, indent);
            WriteAttributes(member, indent);
            _sb.Append(indent);
            switch (member)
            {
                case IFieldSymbol field when type.TypeKind == TypeKind.Enum:
                    AppendAnchored(field, Escape(field.Name));
                    _sb.Append(" = ").Append(FormatPrimitive(field.ConstantValue)).Append(',');
                    break;
                case IFieldSymbol field:
                    AppendField(field, inInterface);
                    break;
                case IPropertySymbol property:
                    AppendProperty(property, inInterface);
                    break;
                case IEventSymbol @event:
                    AppendAccessibility(@event.DeclaredAccessibility, inInterface);
                    AppendModifiers(@event, inInterface);
                    _sb.Append("event ").Append(TypeName(@event.Type)).Append(' ');
                    AppendAnchored(@event, Escape(@event.Name));
                    _sb.Append(';');
                    break;
                case IMethodSymbol method:
                    AppendMethod(type, method, inInterface);
                    break;
            }

            _sb.Append('\n');
        }

        private void AppendField(IFieldSymbol field, bool inInterface)
        {
            AppendAccessibility(field.DeclaredAccessibility, inInterface);
            if (field.IsConst)
            {
                _sb.Append("const ");
            }
            else
            {
                if (field.IsStatic)
                {
                    _sb.Append("static ");
                }

                if (field.IsReadOnly)
                {
                    _sb.Append("readonly ");
                }

                if (field.IsVolatile)
                {
                    _sb.Append("volatile ");
                }
            }

            _sb.Append(TypeName(field.Type)).Append(' ');
            AppendAnchored(field, Escape(field.Name));
            if (field.IsConst && field.HasConstantValue)
            {
                _sb.Append(" = ").Append(FormatConstant(field.ConstantValue, field.Type));
            }

            _sb.Append(';');
        }

        private void AppendProperty(IPropertySymbol property, bool inInterface)
        {
            AppendAccessibility(property.DeclaredAccessibility, inInterface);
            AppendModifiers(property, inInterface);
            if (property.ReturnsByRefReadonly)
            {
                _sb.Append("ref readonly ");
            }
            else if (property.ReturnsByRef)
            {
                _sb.Append("ref ");
            }

            _sb.Append(TypeName(property.Type)).Append(' ');
            if (property.IsIndexer)
            {
                AppendAnchored(property, "this");
                AppendParameters(property.Parameters, isExtension: false, '[', ']');
            }
            else
            {
                AppendAnchored(property, Escape(property.Name));
            }

            _sb.Append(" { ");
            if (property.GetMethod is { } getter && IsVisible(getter.DeclaredAccessibility))
            {
                AppendAccessorAccessibility(getter, property, inInterface);
                _sb.Append("get; ");
            }

            if (property.SetMethod is { } setter && IsVisible(setter.DeclaredAccessibility))
            {
                AppendAccessorAccessibility(setter, property, inInterface);
                _sb.Append(setter.IsInitOnly ? "init; " : "set; ");
            }

            _sb.Append('}');
        }

        private void AppendAccessorAccessibility(IMethodSymbol accessor, IPropertySymbol property, bool inInterface)
        {
            if (!inInterface && accessor.DeclaredAccessibility != property.DeclaredAccessibility)
            {
                _sb.Append(AccessibilityText(accessor.DeclaredAccessibility));
            }
        }

        private void AppendMethod(INamedTypeSymbol type, IMethodSymbol method, bool inInterface)
        {
            switch (method.MethodKind)
            {
                case MethodKind.Constructor:
                    AppendAccessibility(method.DeclaredAccessibility, inInterface);
                    AppendAnchored(method, Escape(type.Name));
                    AppendParameters(method.Parameters, isExtension: false);
                    _sb.Append(';');
                    return;

                case MethodKind.Destructor:
                    _sb.Append('~');
                    AppendAnchored(method, Escape(type.Name));
                    _sb.Append("();");
                    return;

                case MethodKind.Conversion:
                    AppendAccessibility(method.DeclaredAccessibility, inInterface);
                    AppendModifiers(method, inInterface);
                    AppendAnchored(method, method.Name.EndsWith("Implicit", StringComparison.Ordinal) ? "implicit" : "explicit");
                    _sb.Append(" operator ");
                    if (IsCheckedOperator(method.Name))
                    {
                        _sb.Append("checked ");
                    }

                    _sb.Append(TypeName(method.ReturnType));
                    AppendParameters(method.Parameters, isExtension: false);
                    _sb.Append(';');
                    return;

                case MethodKind.UserDefinedOperator when OperatorText(method.Name) is { } operatorText:
                    AppendAccessibility(method.DeclaredAccessibility, inInterface);
                    AppendModifiers(method, inInterface);
                    AppendReturnType(method);
                    _sb.Append("operator ");
                    if (IsCheckedOperator(method.Name))
                    {
                        _sb.Append("checked ");
                    }

                    AppendAnchored(method, operatorText);
                    AppendParameters(method.Parameters, isExtension: false);
                    _sb.Append(';');
                    return;

                default:
                    AppendAccessibility(method.DeclaredAccessibility, inInterface);
                    AppendModifiers(method, inInterface);
                    AppendReturnType(method);
                    AppendAnchored(method, Escape(method.Name));
                    AppendTypeParameters(method.TypeParameters);
                    AppendParameters(method.Parameters, method.IsExtensionMethod);
                    AppendConstraints(method.TypeParameters);
                    _sb.Append(';');
                    return;
            }
        }

        private void AppendAccessibility(Accessibility accessibility, bool inInterface)
        {
            if (!inInterface)
            {
                _sb.Append(AccessibilityText(accessibility));
            }
        }

        /// <summary><c>static</c>, <c>abstract</c>, <c>virtual</c>, <c>override</c>, <c>sealed override</c> (em interfaces, só <c>static</c>).</summary>
        private void AppendModifiers(ISymbol member, bool inInterface)
        {
            if (member.IsStatic)
            {
                _sb.Append("static ");
            }

            if (inInterface)
            {
                return;
            }

            if (member.IsAbstract)
            {
                _sb.Append("abstract ");
            }
            else if (member.IsOverride)
            {
                _sb.Append(member.IsSealed ? "sealed override " : "override ");
            }
            else if (member.IsVirtual)
            {
                _sb.Append("virtual ");
            }
        }

        private void AppendReturnType(IMethodSymbol method)
        {
            if (method.ReturnsByRefReadonly)
            {
                _sb.Append("ref readonly ");
            }
            else if (method.ReturnsByRef)
            {
                _sb.Append("ref ");
            }

            _sb.Append(method.ReturnsVoid ? "void" : TypeName(method.ReturnType)).Append(' ');
        }

        private void AppendParameters(ImmutableArray<IParameterSymbol> parameters, bool isExtension, char open = '(', char close = ')')
        {
            _sb.Append(open);
            for (var i = 0; i < parameters.Length; i++)
            {
                if (i > 0)
                {
                    _sb.Append(", ");
                }

                var parameter = parameters[i];
                if (i == 0 && isExtension)
                {
                    _sb.Append("this ");
                }

                if (parameter.IsParams)
                {
                    _sb.Append("params ");
                }

                _sb.Append(parameter.RefKind switch
                {
                    RefKind.Ref => "ref ",
                    RefKind.Out => "out ",
                    RefKind.In => "in ",
                    RefKind.RefReadOnlyParameter => "ref readonly ",
                    _ => string.Empty,
                });
                _sb.Append(TypeName(parameter.Type)).Append(' ');
                _sb.Append(parameter.Name.Length == 0 ? "arg" + i.ToString(CultureInfo.InvariantCulture) : Escape(parameter.Name));
                if (parameter.HasExplicitDefaultValue)
                {
                    _sb.Append(" = ").Append(FormatDefaultValue(parameter));
                }
            }

            _sb.Append(close);
        }

        private void AppendTypeParameters(ImmutableArray<ITypeParameterSymbol> typeParameters)
        {
            if (typeParameters.IsEmpty)
            {
                return;
            }

            _sb.Append('<');
            for (var i = 0; i < typeParameters.Length; i++)
            {
                if (i > 0)
                {
                    _sb.Append(", ");
                }

                var typeParameter = typeParameters[i];
                _sb.Append(typeParameter.Variance switch
                {
                    VarianceKind.In => "in ",
                    VarianceKind.Out => "out ",
                    _ => string.Empty,
                });
                _sb.Append(Escape(typeParameter.Name));
            }

            _sb.Append('>');
        }

        private void AppendConstraints(ImmutableArray<ITypeParameterSymbol> typeParameters)
        {
            foreach (var typeParameter in typeParameters)
            {
                var parts = new List<string>();
                if (typeParameter.HasReferenceTypeConstraint)
                {
                    parts.Add(typeParameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated ? "class?" : "class");
                }
                else if (typeParameter.HasUnmanagedTypeConstraint)
                {
                    parts.Add("unmanaged");
                }
                else if (typeParameter.HasValueTypeConstraint)
                {
                    parts.Add("struct");
                }
                else if (typeParameter.HasNotNullConstraint)
                {
                    parts.Add("notnull");
                }

                foreach (var constraint in typeParameter.ConstraintTypes)
                {
                    if (typeParameter.HasValueTypeConstraint && constraint.SpecialType == SpecialType.System_ValueType)
                    {
                        continue;
                    }

                    parts.Add(TypeName(constraint));
                }

                if (typeParameter.HasConstructorConstraint && !typeParameter.HasValueTypeConstraint)
                {
                    parts.Add("new()");
                }

                if (typeParameter.AllowsRefLikeType)
                {
                    parts.Add("allows ref struct");
                }

                if (parts.Count > 0)
                {
                    _sb.Append(" where ").Append(Escape(typeParameter.Name)).Append(" : ").Append(string.Join(", ", parts));
                }
            }
        }

        private void AppendBaseList(INamedTypeSymbol type)
        {
            var bases = new List<string>();
            if (type.TypeKind == TypeKind.Enum)
            {
                if (type.EnumUnderlyingType is { SpecialType: not SpecialType.System_Int32 } underlying)
                {
                    bases.Add(TypeName(underlying));
                }
            }
            else
            {
                if (type.TypeKind == TypeKind.Class &&
                    type.BaseType is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum) } baseType)
                {
                    bases.Add(TypeName(baseType));
                }

                foreach (var implemented in type.Interfaces)
                {
                    if (IsExternallyVisible(implemented))
                    {
                        bases.Add(TypeName(implemented));
                    }
                }
            }

            if (bases.Count > 0)
            {
                _sb.Append(" : ").Append(string.Join(", ", bases));
            }
        }

        private static string TypeKeyword(INamedTypeSymbol type)
        {
            switch (type.TypeKind)
            {
                case TypeKind.Interface:
                    return "interface";
                case TypeKind.Enum:
                    return "enum";
                case TypeKind.Struct:
                    {
                        var prefix = (type.IsReadOnly ? "readonly " : string.Empty) + (type.IsRefLikeType ? "ref " : string.Empty);
                        return prefix + (type.IsRecord ? "record struct" : "struct");
                    }

                default:
                    {
                        var prefix = type.IsStatic
                            ? "static "
                            : (type.IsAbstract ? "abstract " : string.Empty) + (type.IsSealed ? "sealed " : string.Empty);
                        return prefix + (type.IsRecord ? "record" : "class");
                    }
            }
        }

        /// <summary>Valor padrão de um parâmetro opcional (enum pelo nome do membro, <c>default</c> para structs).</summary>
        private string FormatDefaultValue(IParameterSymbol parameter)
        {
            var value = parameter.ExplicitDefaultValue;
            var type = parameter.Type;
            if (value is null)
            {
                return type.IsReferenceType || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ? "null" : "default";
            }

            return FormatConstant(value, type);
        }

        /// <summary>Constante tipada: enum pelo nome do membro (ou conversão do número), primitivos como literal.</summary>
        private string FormatConstant(object? value, ITypeSymbol type)
        {
            if (value is null)
            {
                return "null";
            }

            var effective = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0]
                : type;
            if (effective is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                foreach (var member in enumType.GetMembers().OfType<IFieldSymbol>())
                {
                    if (member.HasConstantValue && Equals(member.ConstantValue, value))
                    {
                        return TypeName(enumType) + "." + Escape(member.Name);
                    }
                }

                var number = FormatPrimitive(value);
                return "(" + TypeName(enumType) + ")" + (number.StartsWith('-') ? "(" + number + ")" : number);
            }

            return FormatPrimitive(value);
        }

        /// <summary>Atributos mostrados: só <c>[Flags]</c> (enums) e <c>[Obsolete]</c>.</summary>
        private void WriteAttributes(ISymbol symbol, string indent)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                if (attribute.AttributeClass is not { } attributeClass ||
                    attributeClass.ContainingNamespace is not { } ns ||
                    GetNamespaceName(ns) != "System")
                {
                    continue;
                }

                string? text = null;
                if (attributeClass.Name == "FlagsAttribute" && symbol is INamedTypeSymbol { TypeKind: TypeKind.Enum })
                {
                    text = "[Flags]";
                }
                else if (attributeClass.Name == "ObsoleteAttribute")
                {
                    var arguments = attribute.ConstructorArguments
                        .Where(a => a.Kind != TypedConstantKind.Array)
                        .Select(a => FormatPrimitive(a.Value))
                        .ToList();
                    text = arguments.Count == 0 ? "[Obsolete]" : "[Obsolete(" + string.Join(", ", arguments) + ")]";
                }

                if (text is null)
                {
                    continue;
                }

                AddNamespace(ns);
                _sb.Append(indent).Append(text).Append('\n');
            }
        }

        private void WriteDocumentation(ISymbol symbol, string indent)
        {
            foreach (var line in GetDocumentationLines(symbol, _ct))
            {
                _sb.Append(indent).Append("///");
                if (line.Length > 0)
                {
                    _sb.Append(' ').Append(line);
                }

                _sb.Append('\n');
            }
        }

        /// <summary>Escreve o nome e guarda a âncora (trecho do nome) pelo id de documentação do símbolo.</summary>
        private void AppendAnchored(ISymbol symbol, string text)
        {
            var start = _sb.Length;
            _sb.Append(text);
            if (TryGetDeclarationId(symbol) is { } id)
            {
                _anchors.TryAdd(id, new TextSpan(start, text.Length));
            }
        }

        /// <summary>Nome curto do tipo (anotando os namespaces citados, para os <c>using</c>).</summary>
        private string TypeName(ITypeSymbol type)
        {
            var parts = type.ToDisplayParts(s_typeFormat);
            foreach (var part in parts)
            {
                if (part.Kind != SymbolDisplayPartKind.Keyword && part.Symbol is INamedTypeSymbol named)
                {
                    AddNamespace(named.ContainingNamespace);
                }
            }

            return parts.ToDisplayString();
        }

        private void AddNamespace(INamespaceSymbol? ns)
        {
            if (ns is null || ns.IsGlobalNamespace)
            {
                return;
            }

            var name = GetNamespaceName(ns);
            if (!string.Equals(name, _ownNamespace, StringComparison.Ordinal))
            {
                _namespaces.Add(name);
            }
        }
    }
}
