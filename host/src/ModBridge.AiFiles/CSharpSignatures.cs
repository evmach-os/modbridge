using System.Globalization;
using System.Reflection;
using System.Text;

namespace ModBridge.AiFiles;

/// <summary>
/// Assinaturas C# legíveis a partir da reflexão (<c>public Task&lt;CommandReply&gt; BreakBlockAsync(string companionId, ...)</c>),
/// com nulidade (<c>string?</c>) pelo <see cref="NullabilityInfoContext"/>, modificadores, valores padrão e restrições
/// genéricas. Não é thread-safe (o <see cref="NullabilityInfoContext"/> guarda cache): uma instância por geração.
/// </summary>
internal sealed class CSharpSignatures
{
    private static readonly Dictionary<Type, string> s_keywords = new()
    {
        [typeof(void)] = "void",
        [typeof(object)] = "object",
        [typeof(string)] = "string",
        [typeof(bool)] = "bool",
        [typeof(byte)] = "byte",
        [typeof(sbyte)] = "sbyte",
        [typeof(char)] = "char",
        [typeof(short)] = "short",
        [typeof(ushort)] = "ushort",
        [typeof(int)] = "int",
        [typeof(uint)] = "uint",
        [typeof(long)] = "long",
        [typeof(ulong)] = "ulong",
        [typeof(float)] = "float",
        [typeof(double)] = "double",
        [typeof(decimal)] = "decimal",
        [typeof(nint)] = "nint",
        [typeof(nuint)] = "nuint",
    };

    private static readonly Dictionary<string, string> s_operators = new(StringComparer.Ordinal)
    {
        ["op_Addition"] = "+", ["op_Subtraction"] = "-", ["op_Multiply"] = "*", ["op_Division"] = "/",
        ["op_Modulus"] = "%", ["op_Equality"] = "==", ["op_Inequality"] = "!=", ["op_LessThan"] = "<",
        ["op_GreaterThan"] = ">", ["op_LessThanOrEqual"] = "<=", ["op_GreaterThanOrEqual"] = ">=",
        ["op_UnaryNegation"] = "-", ["op_UnaryPlus"] = "+", ["op_LogicalNot"] = "!", ["op_BitwiseAnd"] = "&",
        ["op_BitwiseOr"] = "|", ["op_ExclusiveOr"] = "^", ["op_OnesComplement"] = "~", ["op_True"] = "true",
        ["op_False"] = "false", ["op_Increment"] = "++", ["op_Decrement"] = "--", ["op_LeftShift"] = "<<",
        ["op_RightShift"] = ">>",
    };

    private readonly NullabilityInfoContext _nullability = new();

    // ------------------------------------------------------------------ nomes de tipo

    /// <summary>Nome do tipo para mostrar (<c>Outer.Inner&lt;T&gt;</c>, sem namespace).</summary>
    public static string DisplayName(Type type)
    {
        var chain = new List<Type>();
        for (var t = type; t is not null; t = t.IsGenericParameter ? null : t.DeclaringType)
        {
            chain.Insert(0, t);
        }

        var args = type.IsGenericType ? type.GetGenericArguments() : [];
        var used = 0;
        var parts = new List<string>();
        foreach (var t in chain)
        {
            var name = t.Name;
            var tick = name.IndexOf('`');
            var count = 0;
            if (tick >= 0)
            {
                _ = int.TryParse(name[(tick + 1)..], out count);
                name = name[..tick];
            }

            if (count > 0 && used + count <= args.Length)
            {
                name += "<" + string.Join(", ", args.Skip(used).Take(count).Select(a => a.Name)) + ">";
                used += count;
            }

            parts.Add(name);
        }

        return string.Join(".", parts);
    }

    /// <summary>Nome C# de um tipo usado numa assinatura (palavras-chave, genéricos, <c>?</c> de nulidade).</summary>
    public string TypeName(Type type, NullabilityInfo? info = null)
    {
        if (type.IsByRef || type.IsPointer)
        {
            var element = TypeName(type.GetElementType()!, info);
            return type.IsPointer ? element + "*" : element;
        }

        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return TypeName(underlying) + "?";
        }

        string name;
        if (type.IsArray)
        {
            var rank = type.GetArrayRank();
            name = TypeName(type.GetElementType()!, info?.ElementType) + "[" + new string(',', rank - 1) + "]";
        }
        else if (type.IsGenericParameter)
        {
            name = type.Name;
        }
        else if (s_keywords.TryGetValue(type, out var keyword))
        {
            name = keyword;
        }
        else if (type.IsGenericType)
        {
            var args = type.GetGenericArguments();
            var argInfos = info?.GenericTypeArguments;
            var rendered = args.Select((a, i) => TypeName(a, argInfos is not null && i < argInfos.Length ? argInfos[i] : null)).ToList();
            var definitionName = type.GetGenericTypeDefinition().FullName ?? type.Name;
            if (definitionName.StartsWith("System.ValueTuple`", StringComparison.Ordinal))
            {
                name = "(" + string.Join(", ", rendered) + ")";
            }
            else
            {
                name = NestedPrefix(type) + StripArity(type.Name) + "<" + string.Join(", ", rendered) + ">";
            }
        }
        else
        {
            name = NestedPrefix(type) + type.Name;
        }

        if (!type.IsValueType && info is { ReadState: NullabilityState.Nullable })
        {
            name += "?";
        }

        return name;
    }

    private static string NestedPrefix(Type type)
    {
        if (type.IsGenericParameter || type.DeclaringType is null)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        for (var t = type.DeclaringType; t is not null; t = t.DeclaringType)
        {
            sb.Insert(0, StripArity(t.Name) + ".");
        }

        return sb.ToString();
    }

    private static string StripArity(string name)
    {
        var tick = name.IndexOf('`');
        return tick < 0 ? name : name[..tick];
    }

    // ------------------------------------------------------------------ tipos

    /// <summary>Tipo é um <c>record</c> (classe com <c>&lt;Clone&gt;$</c>, struct com <c>PrintMembers</c> gerado)?</summary>
    public static bool IsRecord(Type type)
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        try
        {
            return type.IsClass
                ? type.GetMethod("<Clone>$", Flags) is not null
                : type.IsValueType && type.GetMethods(Flags).Any(m => m.Name == "PrintMembers" && IsCompilerGenerated(m));
        }
        catch (Exception ex) when (ex is AmbiguousMatchException or TypeLoadException or FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Rótulo em pt-BR do tipo (classe, record, interface, enum...).</summary>
    public static string KindLabel(Type type)
    {
        if (type.IsEnum)
        {
            return "enum";
        }

        if (type.IsInterface)
        {
            return "interface";
        }

        if (typeof(MulticastDelegate).IsAssignableFrom(type.BaseType))
        {
            return "delegate";
        }

        if (type.IsValueType)
        {
            return IsRecord(type) ? "record struct" : "struct";
        }

        if (typeof(Attribute).IsAssignableFrom(type))
        {
            return "atributo";
        }

        if (type.IsAbstract && type.IsSealed)
        {
            return "classe estática";
        }

        if (IsRecord(type))
        {
            return "record";
        }

        return type.IsAbstract ? "classe abstrata" : "classe";
    }

    /// <summary>Declaração do tipo (<c>public sealed class CompanionApi : SessionApi</c>).</summary>
    public string TypeDeclaration(Type type)
    {
        var name = DisplayName(type);
        var visibility = type.IsNestedFamily || type.IsNestedFamORAssem ? "protected" : "public";
        if (typeof(MulticastDelegate).IsAssignableFrom(type.BaseType) && type.GetMethod("Invoke") is { } invoke)
        {
            return $"{visibility} delegate {TypeName(invoke.ReturnType, Nullability(invoke.ReturnParameter))} {name}({Parameters(invoke.GetParameters(), false)});";
        }

        if (type.IsEnum)
        {
            var underlying = Enum.GetUnderlyingType(type);
            return $"{visibility} enum {name}" + (underlying == typeof(int) ? string.Empty : " : " + TypeName(underlying));
        }

        var sb = new StringBuilder(visibility).Append(' ');
        if (type.IsInterface)
        {
            sb.Append("interface ");
        }
        else if (type.IsValueType)
        {
            if (HasAttribute(type, "IsReadOnlyAttribute"))
            {
                sb.Append("readonly ");
            }

            sb.Append(IsRecord(type) ? "record struct " : "struct ");
        }
        else
        {
            if (type.IsAbstract && type.IsSealed)
            {
                sb.Append("static ");
            }
            else if (type.IsAbstract)
            {
                sb.Append("abstract ");
            }
            else if (type.IsSealed)
            {
                sb.Append("sealed ");
            }

            sb.Append(IsRecord(type) ? "record " : "class ");
        }

        sb.Append(name);
        var bases = new List<string>();
        if (type.BaseType is { } baseType && baseType != typeof(object) && baseType != typeof(ValueType))
        {
            bases.Add(TypeName(baseType));
        }

        bases.AddRange(DirectInterfaces(type).Select(i => TypeName(i)));
        if (bases.Count > 0)
        {
            sb.Append(" : ").Append(string.Join(", ", bases));
        }

        sb.Append(Constraints(type.IsGenericTypeDefinition ? type.GetGenericArguments() : []));
        return sb.ToString();
    }

    private static IEnumerable<Type> DirectInterfaces(Type type)
    {
        Type[] all;
        try
        {
            all = type.GetInterfaces();
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException)
        {
            return [];
        }

        var inherited = new HashSet<Type>(type.BaseType?.GetInterfaces() ?? []);
        foreach (var iface in all)
        {
            foreach (var parent in iface.GetInterfaces())
            {
                inherited.Add(parent);
            }
        }

        return all.Where(i => !inherited.Contains(i) && i.IsVisible).OrderBy(i => i.Name, StringComparer.Ordinal);
    }

    private string Constraints(Type[] genericArguments)
    {
        var sb = new StringBuilder();
        foreach (var arg in genericArguments.Where(a => a.IsGenericParameter))
        {
            var parts = new List<string>();
            var attrs = arg.GenericParameterAttributes;
            var isStruct = attrs.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint);
            if (attrs.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint))
            {
                parts.Add("class");
            }

            if (isStruct)
            {
                parts.Add("struct");
            }

            foreach (var constraint in arg.GetGenericParameterConstraints())
            {
                if (!(isStruct && constraint == typeof(ValueType)))
                {
                    parts.Add(TypeName(constraint));
                }
            }

            if (attrs.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint) && !isStruct)
            {
                parts.Add("new()");
            }

            if (parts.Count > 0)
            {
                sb.Append(" where ").Append(arg.Name).Append(" : ").Append(string.Join(", ", parts));
            }
        }

        return sb.ToString();
    }

    // ------------------------------------------------------------------ membros

    /// <summary>Assinatura de um membro (construtor, método, propriedade, campo ou evento).</summary>
    public string Member(MemberInfo member, bool inInterface)
    {
        switch (member)
        {
            case ConstructorInfo ctor:
                return $"{Visibility(ctor)} {StripArity(ctor.DeclaringType!.Name)}({Parameters(ctor.GetParameters(), false)});";
            case MethodInfo method:
                return Method(method, inInterface);
            case PropertyInfo property:
                return Property(property, inInterface);
            case FieldInfo field:
                return Field(field);
            case EventInfo ev:
            {
                var add = ev.AddMethod!;
                var mods = inInterface ? string.Empty : Visibility(add) + " " + Modifiers(add);
                return $"{mods}event {TypeName(ev.EventHandlerType!, Nullability(ev))} {ev.Name};".TrimStart();
            }

            default:
                return member.ToString() ?? member.Name;
        }
    }

    private string Method(MethodInfo method, bool inInterface)
    {
        var returnType = TypeName(method.ReturnType, Nullability(method.ReturnParameter));
        var isExtension = method.IsStatic && method.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false);
        var parameters = Parameters(method.GetParameters(), isExtension);
        var prefix = inInterface ? (method.IsStatic ? "static " : string.Empty) : Visibility(method) + " " + Modifiers(method);
        if (method.Name is "op_Implicit" or "op_Explicit")
        {
            return $"{prefix}{(method.Name == "op_Implicit" ? "implicit" : "explicit")} operator {returnType}({parameters});";
        }

        if (s_operators.TryGetValue(method.Name, out var op))
        {
            return $"{prefix}{returnType} operator {op}({parameters});";
        }

        var generic = method.IsGenericMethodDefinition
            ? "<" + string.Join(", ", method.GetGenericArguments().Select(a => a.Name)) + ">"
            : string.Empty;
        var constraints = method.IsGenericMethodDefinition ? Constraints(method.GetGenericArguments()) : string.Empty;
        return $"{prefix}{returnType} {method.Name}{generic}({parameters}){constraints};";
    }

    private string Property(PropertyInfo property, bool inInterface)
    {
        var getter = property.GetMethod is { } g && IsVisible(g) ? g : null;
        var setter = property.SetMethod is { } s && IsVisible(s) ? s : null;
        var main = getter ?? setter;
        var prefix = main is null || inInterface ? (main?.IsStatic == true ? "static " : string.Empty) : Visibility(main) + " " + Modifiers(main);
        if (property.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute), false))
        {
            prefix += "required ";
        }

        var index = property.GetIndexParameters();
        var name = index.Length > 0 ? $"this[{Parameters(index, false)}]" : property.Name;
        var accessors = new List<string>();
        if (getter is not null)
        {
            accessors.Add(main is not null && getter != main && !inInterface ? Visibility(getter) + " get;" : "get;");
        }

        if (setter is not null)
        {
            var isInit = setter.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.Name == "IsExternalInit");
            var keyword = isInit ? "init;" : "set;";
            accessors.Add(main is not null && setter != main && !inInterface && Visibility(setter) != Visibility(main)
                ? Visibility(setter) + " " + keyword
                : keyword);
        }

        return $"{prefix}{TypeName(property.PropertyType, Nullability(property))} {name} {{ {string.Join(" ", accessors)} }}";
    }

    private string Field(FieldInfo field)
    {
        var visibility = field.IsPublic ? "public" : "protected";
        var type = TypeName(field.FieldType, Nullability(field));
        if (field.IsLiteral)
        {
            return $"{visibility} const {type} {field.Name} = {Literal(field.GetRawConstantValue(), field.FieldType)};";
        }

        var mods = (field.IsStatic ? "static " : string.Empty) + (field.IsInitOnly ? "readonly " : string.Empty);
        return $"{visibility} {mods}{type} {field.Name};";
    }

    /// <summary>Valor de um campo <c>const</c> (para as tabelas de constantes).</summary>
    public static string ConstantValue(FieldInfo field) =>
        field.IsLiteral ? Literal(field.GetRawConstantValue(), field.FieldType) : string.Empty;

    private string Parameters(ParameterInfo[] parameters, bool isExtension)
    {
        var parts = new List<string>(parameters.Length);
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            var sb = new StringBuilder();
            if (i == 0 && isExtension)
            {
                sb.Append("this ");
            }

            if (p.CustomAttributes.Any(a => a.AttributeType.Name is "ParamArrayAttribute" or "ParamCollectionAttribute"))
            {
                sb.Append("params ");
            }

            var type = p.ParameterType;
            if (type.IsByRef)
            {
                sb.Append(p.IsOut ? "out " : p.IsIn || HasAttribute(p, "IsReadOnlyAttribute") ? "in " : "ref ");
            }

            sb.Append(TypeName(type, Nullability(p))).Append(' ').Append(string.IsNullOrEmpty(p.Name) ? "arg" + i : p.Name);
            if (p.HasDefaultValue)
            {
                object? value;
                try
                {
                    value = p.RawDefaultValue;
                }
                catch (FormatException)
                {
                    value = null;
                }

                if (value is not DBNull && value != Missing.Value)
                {
                    sb.Append(" = ").Append(Literal(value, type.IsByRef ? type.GetElementType()! : type));
                }
            }

            parts.Add(sb.ToString());
        }

        return string.Join(", ", parts);
    }

    private static string Literal(object? value, Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        switch (value)
        {
            case null:
                return type.IsValueType && Nullable.GetUnderlyingType(type) is null ? "default" : "null";
            case string s:
                return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
            case bool b:
                return b ? "true" : "false";
            case char c:
                return "'" + (c == '\'' ? "\\'" : c.ToString()) + "'";
        }

        if (target.IsEnum)
        {
            try
            {
                var enumValue = Enum.ToObject(target, value);
                var name = Enum.GetName(target, enumValue);
                return name is not null
                    ? StripArity(target.Name) + "." + name
                    : "(" + StripArity(target.Name) + ")" + Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            catch (ArgumentException)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "default";
            }
        }

        return value switch
        {
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            float f => f.ToString("R", CultureInfo.InvariantCulture) + "f",
            decimal m => m.ToString(CultureInfo.InvariantCulture) + "m",
            long l => l.ToString(CultureInfo.InvariantCulture) + "L",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "default",
        };
    }

    // ------------------------------------------------------------------ util

    /// <summary>Visível para quem usa ou deriva: público ou protegido.</summary>
    public static bool IsVisible(MethodBase method) => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

    private static string Visibility(MethodBase method) => method.IsPublic ? "public" : "protected";

    private static string Modifiers(MethodInfo method)
    {
        if (method.IsStatic)
        {
            return "static ";
        }

        if (method.DeclaringType?.IsInterface == true)
        {
            return string.Empty;
        }

        if (method.IsAbstract)
        {
            return "abstract ";
        }

        MethodInfo baseDefinition;
        try
        {
            baseDefinition = method.GetBaseDefinition();
        }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or NotSupportedException)
        {
            baseDefinition = method;
        }

        if (baseDefinition != method && baseDefinition.DeclaringType != method.DeclaringType)
        {
            return method.IsFinal ? "sealed override " : "override ";
        }

        return method.IsVirtual && !method.IsFinal ? "virtual " : string.Empty;
    }

    private static bool IsCompilerGenerated(MemberInfo member) =>
        member.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");

    private static bool HasAttribute(MemberInfo member, string name) =>
        member.CustomAttributes.Any(a => a.AttributeType.Name == name);

    private static bool HasAttribute(ParameterInfo parameter, string name) =>
        parameter.CustomAttributes.Any(a => a.AttributeType.Name == name);

    private NullabilityInfo? Nullability(ParameterInfo parameter) => Safe(() => _nullability.Create(parameter));

    private NullabilityInfo? Nullability(PropertyInfo property) => Safe(() => _nullability.Create(property));

    private NullabilityInfo? Nullability(FieldInfo field) => Safe(() => _nullability.Create(field));

    private NullabilityInfo? Nullability(EventInfo ev) => Safe(() => _nullability.Create(ev));

    private static NullabilityInfo? Safe(Func<NullabilityInfo> create)
    {
        try
        {
            return create();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or TypeLoadException
                                       or FileNotFoundException)
        {
            return null;
        }
    }
}
