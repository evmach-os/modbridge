using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.Scripting;
using ModBridge.Sdk;

namespace ModBridge.AiFiles;

/// <summary>
/// <c>.modbridge/ai/REFERENCIA-API.md</c>: todos os tipos e membros públicos (e protegidos, para quem deriva) do Scripting
/// (inclui os reflexos/aprendizado), do SDK, do Ai e do Memory, com a assinatura C# e o texto do XML doc. Gerada em tempo
/// de execução por reflexão sobre os assemblies CARREGADOS — sempre a versão em uso — e os XML docs embutidos no
/// assembly (ver o <c>.csproj</c>). As mensagens do protocolo (<c>ModBridge.Protocol.V1</c>, geradas do .proto) entram
/// num apêndice compacto (só propriedades e enums).
/// </summary>
public static class ApiReference
{
    private const string ProtocolNamespace = "ModBridge.Protocol.V1";

    private static readonly Lazy<string> s_body = new(() => BuildBody(DefaultAssemblies!), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Assemblies documentados: Scripting, SDK, Ai e Memory (nesta ordem).</summary>
    public static IReadOnlyList<Assembly> DefaultAssemblies { get; } =
    [
        typeof(ScriptContext).Assembly,
        typeof(CapabilityNames).Assembly,
        typeof(AiRequest).Assembly,
        typeof(MemoryStore).Assembly,
    ];

    /// <summary>A referência completa (gerada uma vez por processo; o título leva a <paramref name="version"/>).</summary>
    public static string Generate(string version) =>
        $"# Referência da API do ModBridge {version}\n\n" + s_body.Value;

    /// <summary>Gera o corpo (sem título) para os assemblies dados.</summary>
    internal static string BuildBody(IReadOnlyList<Assembly> assemblies)
    {
        var docs = XmlDocs.Load(assemblies);
        var signatures = new CSharpSignatures();
        var sb = new StringBuilder();
        sb.Append("> Gerada pelo ModBridge Studio a partir dos assemblies em uso: sempre bate com a versão instalada. Não edite\n");
        sb.Append("> (é recriada quando o ModBridge atualiza). Para achar algo, procure pelo nome do tipo ou por `Tipo.Membro`\n");
        sb.Append("> (ex.: `ScriptContext.Session`, `CompanionApi.BreakBlockAsync`). Os conceitos estão no `GUIA.md`; os eventos e as\n");
        sb.Append("> capacidades do jogo, no `JOGO.md`.\n\n");
        if (docs.Missing.Count > 0)
        {
            sb.Append("> Sem o XML doc de: ").Append(string.Join(", ", docs.Missing)).Append(" (só as assinaturas).\n\n");
        }

        var groups = new List<(string Assembly, string Namespace, List<Type> Types)>();
        var protocol = new List<Type>();
        foreach (var assembly in assemblies)
        {
            var name = assembly.GetName().Name ?? "?";
            foreach (var ns in ExportedTypes(assembly)
                         .GroupBy(t => t.Namespace ?? string.Empty)
                         .OrderBy(g => g.Key.Length == 0 ? "~" : g.Key, StringComparer.Ordinal))
            {
                if (ns.Key == ProtocolNamespace)
                {
                    protocol.AddRange(ns.Where(IsProtocolDataType));
                    continue;
                }

                groups.Add((name, ns.Key, ns.OrderBy(CSharpSignatures.DisplayName, StringComparer.Ordinal).ToList()));
            }
        }

        // Índice
        sb.Append("## Índice\n\n");
        foreach (var (assembly, ns, types) in groups)
        {
            sb.Append("- **").Append(ns.Length == 0 ? "(sem namespace)" : ns).Append("** (").Append(assembly).Append("): ");
            sb.Append(string.Join(", ", types.Select(t => "`" + CSharpSignatures.DisplayName(t) + "`"))).Append('\n');
        }

        if (protocol.Count > 0)
        {
            sb.Append("- **").Append(ProtocolNamespace).Append("** (mensagens do protocolo, apêndice): ")
                .Append(protocol.Count).Append(" tipos (`EntityState`, `Vec3`, `CommandReply`...)\n");
        }

        sb.Append('\n');

        foreach (var (assembly, ns, types) in groups)
        {
            sb.Append("## ").Append(ns.Length == 0 ? "(sem namespace)" : ns).Append(" — ").Append(assembly).Append("\n\n");
            foreach (var type in types)
            {
                WriteType(sb, type, docs, signatures);
            }
        }

        if (protocol.Count > 0)
        {
            sb.Append("## Apêndice: mensagens do protocolo (").Append(ProtocolNamespace).Append(")\n\n");
            sb.Append("Tipos gerados do `.proto` que aparecem na API (estado de entidades, respostas de comandos...). Só as propriedades\n");
            sb.Append("e os valores dos enums; os métodos de serialização do protobuf ficam de fora.\n\n");
            foreach (var type in protocol.OrderBy(CSharpSignatures.DisplayName, StringComparer.Ordinal))
            {
                WriteProtocolType(sb, type, docs, signatures);
            }
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    // ------------------------------------------------------------------ tipos

    private static IEnumerable<Type> ExportedTypes(Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t is not null && t.IsVisible).Select(t => t!).ToArray();
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or NotSupportedException)
        {
            return [];
        }

        return types.Where(t => !t.Name.Contains('<') && !IsHidden(t));
    }

    private static bool IsHidden(MemberInfo member)
    {
        try
        {
            return member.GetCustomAttributes<EditorBrowsableAttribute>(false).Any(a => a.State == EditorBrowsableState.Never);
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or CustomAttributeFormatException)
        {
            return false;
        }
    }

    private static void WriteType(StringBuilder sb, Type type, XmlDocs docs, CSharpSignatures signatures)
    {
        var display = CSharpSignatures.DisplayName(type);
        sb.Append("### `").Append(display).Append("` — ").Append(CSharpSignatures.KindLabel(type)).Append("\n\n");
        sb.Append("```csharp\n").Append(Safe(() => signatures.TypeDeclaration(type), display)).Append("\n```\n\n");

        var typeDoc = Resolve(docs, docs.Get(XmlDocs.TypeId(type)), type);
        WriteDoc(sb, typeDoc, includeParams: !CSharpSignatures.IsRecord(type));
        var typeParams = XmlDocs.Named(typeDoc, "typeparam");
        if (typeParams.Count > 0)
        {
            sb.Append("Parâmetros de tipo:\n");
            foreach (var (name, text) in typeParams)
            {
                sb.Append("- `").Append(name).Append("`: ").Append(OneLine(text)).Append('\n');
            }

            sb.Append('\n');
        }

        if (obsolete(type) is { } message)
        {
            sb.Append("**Obsoleto:** ").Append(message).Append("\n\n");
        }

        if (type.IsEnum)
        {
            WriteEnum(sb, type, docs);
            return;
        }

        if (typeof(MulticastDelegate).IsAssignableFrom(type.BaseType))
        {
            return;
        }

        var members = Members(type).ToList();
        var fields = members.OfType<FieldInfo>().ToList();
        if (fields.Count > 0)
        {
            WriteFields(sb, display, fields, docs, signatures);
        }

        var inInterface = type.IsInterface;
        foreach (var group in members.Where(m => m is not FieldInfo)
                     .GroupBy(m => m is ConstructorInfo ? "(construtor)" : m.Name)
                     .OrderBy(g => SortKey(g.First()))
                     .ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = group.First();
            sb.Append("#### `").Append(display);
            sb.Append(first is ConstructorInfo ? "` (construtor)" : "." + MemberHeading(first) + "`").Append("\n\n");
            foreach (var member in group.OrderBy(ParameterCount))
            {
                sb.Append("```csharp\n").Append(Safe(() => signatures.Member(member, inInterface), member.Name)).Append("\n```\n\n");
                var doc = Resolve(docs, docs.Get(XmlDocs.MemberId(member)), member);
                if (doc is null && (member is PropertyInfo || member is ConstructorInfo))
                {
                    // Record posicional: o texto está no <param> do tipo.
                    var fromType = member is PropertyInfo property
                        ? XmlDocs.Named(typeDoc, "param").FirstOrDefault(p => p.Name == property.Name).Text
                        : null;
                    if (!string.IsNullOrEmpty(fromType))
                    {
                        sb.Append(fromType).Append("\n\n");
                    }
                    else if (member is ConstructorInfo ctor && typeDoc is not null)
                    {
                        WriteParams(sb, ctor.GetParameters().Select(p => p.Name ?? string.Empty), XmlDocs.Named(typeDoc, "param"));
                    }
                }
                else
                {
                    WriteDoc(sb, doc, includeParams: true);
                }

                if (obsolete(member) is { } memberObsolete)
                {
                    sb.Append("**Obsoleto:** ").Append(memberObsolete).Append("\n\n");
                }
            }
        }

        static string? obsolete(MemberInfo m)
        {
            try
            {
                return m.GetCustomAttribute<ObsoleteAttribute>(false) is { } o ? (string.IsNullOrEmpty(o.Message) ? "sim" : o.Message) : null;
            }
            catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or CustomAttributeFormatException)
            {
                return null;
            }
        }
    }

    private static string MemberHeading(MemberInfo member) => member switch
    {
        PropertyInfo p when p.GetIndexParameters().Length > 0 => "this[]",
        MethodInfo m when m.Name.StartsWith("op_", StringComparison.Ordinal) => m.Name,
        _ => member.Name,
    };

    private static int SortKey(MemberInfo member) => member switch
    {
        ConstructorInfo => 0,
        PropertyInfo => 1,
        EventInfo => 2,
        MethodInfo => 3,
        _ => 4,
    };

    private static int ParameterCount(MemberInfo member) => member switch
    {
        MethodBase m => m.GetParameters().Length,
        PropertyInfo p => p.GetIndexParameters().Length,
        _ => 0,
    };

    /// <summary>Membros declarados no tipo, visíveis para quem usa (público) ou deriva (protegido, só em tipos não selados).</summary>
    private static IEnumerable<MemberInfo> Members(Type type)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static
                                   | BindingFlags.DeclaredOnly;
        var allowProtected = !type.IsSealed && !type.IsValueType;
        bool Visible(MethodBase? m) => m is not null && (m.IsPublic || (allowProtected && (m.IsFamily || m.IsFamilyOrAssembly)));

        MemberInfo[] all;
        try
        {
            all = type.GetMembers(Flags);
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or NotSupportedException)
        {
            yield break;
        }

        var isRecord = CSharpSignatures.IsRecord(type);
        foreach (var member in all)
        {
            if (member.Name.Contains('<') || IsHidden(member))
            {
                continue;
            }

            switch (member)
            {
                case ConstructorInfo ctor when !ctor.IsStatic && Visible(ctor) && !(type.IsAbstract && type.IsSealed):
                    // Construtor de cópia do record (protegido, gerado): fora.
                    if (isRecord && ctor.GetParameters() is [var only] && only.ParameterType == type)
                    {
                        continue;
                    }

                    yield return ctor;
                    break;
                case MethodInfo method when Visible(method) && IncludeMethod(method, isRecord):
                    yield return method;
                    break;
                case PropertyInfo property when (Visible(property.GetMethod) || Visible(property.SetMethod))
                                                && !(isRecord && property.Name == "EqualityContract"):
                    yield return property;
                    break;
                case FieldInfo field when (field.IsPublic || (allowProtected && (field.IsFamily || field.IsFamilyOrAssembly)))
                                          && !field.IsSpecialName:
                    yield return field;
                    break;
                case EventInfo ev when Visible(ev.AddMethod):
                    yield return ev;
                    break;
            }
        }
    }

    private static bool IncludeMethod(MethodInfo method, bool isRecord)
    {
        if (method.IsSpecialName && !method.Name.StartsWith("op_", StringComparison.Ordinal))
        {
            return false; // get_/set_/add_/remove_
        }

        if (method.Name is "Finalize" or "PrintMembers" || (isRecord && method.Name == "Deconstruct"))
        {
            return false;
        }

        if (method.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute"))
        {
            return false; // Equals/GetHashCode/==/!= dos records
        }

        try
        {
            var baseDefinition = method.GetBaseDefinition();
            if (baseDefinition.DeclaringType == typeof(object))
            {
                return false; // ToString/Equals/GetHashCode sobrescritos
            }
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or NotSupportedException)
        {
        }

        return true;
    }

    private static void WriteFields(StringBuilder sb, string display, List<FieldInfo> fields, XmlDocs docs, CSharpSignatures signatures)
    {
        sb.Append("| Campo | Tipo / valor | Descrição |\n|---|---|---|\n");
        foreach (var field in fields.OrderBy(f => f.IsLiteral ? 0 : 1).ThenBy(f => f.MetadataToken))
        {
            var doc = docs.Get(XmlDocs.MemberId(field));
            var value = field.IsLiteral
                ? CSharpSignatures.ConstantValue(field)
                : (field.IsStatic ? "static " : string.Empty) + (field.IsInitOnly ? "readonly " : string.Empty)
                  + Safe(() => signatures.TypeName(field.FieldType), field.FieldType.Name);
            sb.Append("| `").Append(display).Append('.').Append(field.Name).Append("` | `").Append(Cell(value)).Append("` | ")
                .Append(Cell(OneLine(XmlDocs.Section(doc, "summary")))).Append(" |\n");
        }

        sb.Append('\n');
    }

    private static void WriteEnum(StringBuilder sb, Type type, XmlDocs docs)
    {
        var display = CSharpSignatures.DisplayName(type);
        sb.Append("| Valor | Número | Descrição |\n|---|---|---|\n");
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(f => f.MetadataToken))
        {
            var doc = docs.Get(XmlDocs.MemberId(field));
            var number = Convert.ToString(field.GetRawConstantValue(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            sb.Append("| `").Append(display).Append('.').Append(field.Name).Append("` | ").Append(number).Append(" | ")
                .Append(Cell(OneLine(XmlDocs.Section(doc, "summary")))).Append(" |\n");
        }

        sb.Append('\n');
    }

    private static void WriteDoc(StringBuilder sb, XElement? doc, bool includeParams)
    {
        if (doc is null)
        {
            return;
        }

        Paragraph(sb, XmlDocs.Section(doc, "summary"));
        Paragraph(sb, XmlDocs.Section(doc, "value"));
        if (includeParams)
        {
            var parameters = XmlDocs.Named(doc, "param");
            if (parameters.Count > 0)
            {
                WriteParams(sb, parameters.Select(p => p.Name), parameters);
            }
        }

        var returns = XmlDocs.Section(doc, "returns");
        if (returns.Length > 0)
        {
            sb.Append("Retorna: ").Append(returns).Append("\n\n");
        }

        var exceptions = XmlDocs.Exceptions(doc);
        if (exceptions.Count > 0)
        {
            sb.Append("Exceções:\n");
            foreach (var (type, text) in exceptions)
            {
                sb.Append("- `").Append(type).Append('`').Append(text.Length > 0 ? ": " + OneLine(text) : string.Empty).Append('\n');
            }

            sb.Append('\n');
        }

        Paragraph(sb, XmlDocs.Section(doc, "remarks"));
        Paragraph(sb, XmlDocs.Section(doc, "example"));
    }

    private static void WriteParams(StringBuilder sb, IEnumerable<string> order, IReadOnlyList<(string Name, string Text)> parameters)
    {
        var lines = order
            .Select(name => parameters.FirstOrDefault(p => p.Name == name))
            .Where(p => p.Name is { Length: > 0 } && p.Text.Length > 0)
            .ToList();
        if (lines.Count == 0)
        {
            return;
        }

        sb.Append("Parâmetros:\n");
        foreach (var (name, text) in lines)
        {
            sb.Append("- `").Append(name).Append("`: ").Append(Indent(text)).Append('\n');
        }

        sb.Append('\n');
    }

    /// <summary><c>&lt;inheritdoc/&gt;</c> (ou membro sem doc que sobrescreve/implementa): o texto do membro base.</summary>
    private static XElement? Resolve(XmlDocs docs, XElement? doc, MemberInfo member, int depth = 0)
    {
        if (depth > 4)
        {
            return doc;
        }

        var inherit = XmlDocs.InheritDoc(doc);
        if (doc is not null && inherit is null)
        {
            return doc;
        }

        if (!string.IsNullOrEmpty(inherit))
        {
            return docs.Get(inherit) ?? doc;
        }

        if (doc is null && member is Type)
        {
            return null; // tipo sem doc não herda o texto da base (só com <inheritdoc/> explícito)
        }

        foreach (var candidate in BaseMembers(member))
        {
            var found = docs.Get(candidate is Type t ? XmlDocs.TypeId(t) : XmlDocs.MemberId(candidate));
            if (found is not null)
            {
                return Resolve(docs, found, candidate, depth + 1);
            }
        }

        return doc;
    }

    private static IEnumerable<MemberInfo> BaseMembers(MemberInfo member)
    {
        var results = new List<MemberInfo>();
        try
        {
            switch (member)
            {
                case Type type:
                    if (type.BaseType is { } bt && bt != typeof(object))
                    {
                        results.Add(bt.IsGenericType ? bt.GetGenericTypeDefinition() : bt);
                    }

                    results.AddRange(type.GetInterfaces().Select(i => i.IsGenericType ? i.GetGenericTypeDefinition() : i));
                    break;
                case MethodInfo method:
                {
                    var baseDefinition = method.GetBaseDefinition();
                    if (baseDefinition != method)
                    {
                        results.Add(baseDefinition);
                    }

                    var declaring = method.DeclaringType;
                    if (declaring is not null && !declaring.IsInterface)
                    {
                        foreach (var iface in declaring.GetInterfaces())
                        {
                            var map = declaring.GetInterfaceMap(iface);
                            var index = Array.IndexOf(map.TargetMethods, method);
                            if (index >= 0)
                            {
                                results.Add(map.InterfaceMethods[index]);
                            }
                        }
                    }

                    break;
                }

                case PropertyInfo property:
                {
                    var declaring = property.DeclaringType;
                    for (var t = declaring?.BaseType; t is not null && t != typeof(object); t = t.BaseType)
                    {
                        if (t.GetProperty(property.Name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly) is { } p)
                        {
                            results.Add(p);
                            break;
                        }
                    }

                    foreach (var iface in declaring?.GetInterfaces() ?? [])
                    {
                        if (iface.GetProperty(property.Name) is { } p)
                        {
                            results.Add(p);
                        }
                    }

                    break;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or AmbiguousMatchException or TypeLoadException
                                       or FileNotFoundException or NotSupportedException)
        {
        }

        return results;
    }

    // ------------------------------------------------------------------ protocolo

    private static bool IsProtocolDataType(Type type)
    {
        if (type.IsEnum)
        {
            return true;
        }

        try
        {
            return type.IsClass && !type.IsAbstract && type.GetInterfaces().Any(i => i.FullName == "Google.Protobuf.IMessage");
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException)
        {
            return false;
        }
    }

    private static void WriteProtocolType(StringBuilder sb, Type type, XmlDocs docs, CSharpSignatures signatures)
    {
        var display = CSharpSignatures.DisplayName(type);
        sb.Append("### `").Append(display).Append("` — ").Append(type.IsEnum ? "enum do protocolo" : "mensagem do protocolo").Append("\n\n");
        Paragraph(sb, XmlDocs.Section(docs.Get(XmlDocs.TypeId(type)), "summary"));
        if (type.IsEnum)
        {
            WriteEnum(sb, type, docs);
            return;
        }

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(p => p.GetIndexParameters().Length == 0)
            .OrderBy(p => p.MetadataToken)
            .ToList();
        if (properties.Count == 0)
        {
            return;
        }

        sb.Append("| Propriedade | Tipo | Descrição |\n|---|---|---|\n");
        foreach (var property in properties)
        {
            var doc = docs.Get(XmlDocs.MemberId(property));
            sb.Append("| `").Append(display).Append('.').Append(property.Name).Append("` | `")
                .Append(Cell(Safe(() => signatures.TypeName(property.PropertyType), property.PropertyType.Name))).Append("` | ")
                .Append(Cell(OneLine(XmlDocs.Section(doc, "summary")))).Append(" |\n");
        }

        sb.Append('\n');
    }

    // ------------------------------------------------------------------ texto

    private static void Paragraph(StringBuilder sb, string text)
    {
        if (text.Length > 0)
        {
            sb.Append(text).Append("\n\n");
        }
    }

    private static string OneLine(string text) => string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())).Trim();

    private static string Indent(string text) => text.Replace("\n", "\n  ");

    private static string Cell(string text) => text.Replace("|", "\\|").Replace("\n", " ");

    private static string Safe(Func<string> render, string fallback)
    {
        try
        {
            return render();
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or NotSupportedException or InvalidOperationException
                                       or ArgumentException)
        {
            return fallback;
        }
    }
}
