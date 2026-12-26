using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Google.Protobuf;
using ModBridge.Ai;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Lang;

/// <summary>Um método visto pelos scripts em Lua e JavaScript (todas as sobrecargas do C# juntas).</summary>
/// <param name="Name">Nome em <c>camelCase</c>, sem o <c>Async</c>.</param>
/// <param name="Waits">Pausa o script (no JavaScript, <c>await</c>)?</param>
/// <param name="Overloads">Sobrecargas, da menor para a maior. As estáticas vêm de <see cref="LangExtras"/>: o objeto é o 1º parâmetro.</param>
internal sealed record ApiMethod(string Name, bool Waits, IReadOnlyList<MethodInfo> Overloads);

/// <summary>Uma propriedade lida pelos scripts.</summary>
internal sealed record ApiProperty(string Name, PropertyInfo Property);

/// <summary>Um tipo com funções: o script recebe um objeto ligado ao original, não uma cópia.</summary>
internal sealed record ApiType(string Name, Type Type, IReadOnlyList<ApiMethod> Methods, IReadOnlyList<ApiProperty> Properties);

/// <summary>
/// O SDK como os scripts em Lua e JavaScript o veem, montado por reflexão a partir de <see cref="LangContext"/>. Método novo
/// no SDK aparece sozinho; o que não dá para traduzir está em <see cref="Skipped"/>, e um teste cobra a justificativa.
/// </summary>
internal sealed class ApiMap
{
    /// <summary>Tipos fechados: dariam disco, rede, downloads ou o aceite dos modelos online ao script.</summary>
    private static readonly HashSet<string> s_closedTypes = new(StringComparer.Ordinal) { "MotorLlmClient", "AiEnvironment" };

    /// <summary>Métodos fechados: leem ou gravam um caminho dado pelo script.</summary>
    private static readonly HashSet<string> s_closedMethods = new(StringComparer.Ordinal) { "AiRequest.WithImageFile" };

    /// <summary>Têm outra forma nos scripts, em <see cref="LangExtras"/>: no C# pedem um objeto montado por fora ou uma função no meio.</summary>
    private static readonly HashSet<string> s_replaced = new(StringComparer.Ordinal)
    {
        "ReflexBuilder.Actions", "ReflexBuilder.Impacts", "ReflexBuilder.Perception", "ReflexBuilder.Choose",
        "GameToolset.ToToolbox", "AiRequest.WithTools",
    };

    /// <summary>Quem chama é o próprio ModBridge (passa o contexto do C#).</summary>
    private static readonly HashSet<string> s_internalMethods = new(StringComparer.Ordinal)
    {
        "StepAsync", "DeliverEventAsync", "StopAsync", "TickAsync", "DispatchEventAsync",
    };

    /// <summary>Podem rodar outro script antes de voltar: para quem chama, são uma espera.</summary>
    private static readonly HashSet<string> s_waits = new(StringComparer.Ordinal) { "ActionRunner.Run" };

    /// <summary>Tipos só de funções que devolvem a si mesmos.</summary>
    private static readonly HashSet<Type> s_fluent =
    [
        typeof(Perception), typeof(GameToolset), typeof(ReflexBuilder<LangSense>), typeof(ReflexActionBuilder<LangSense>),
        typeof(ReflexRuleBuilder<LangSense>), typeof(ImpactBuilder),
    ];

    private static readonly ILookup<Type, MethodInfo> s_extras = typeof(LangExtras)
        .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
        .ToLookup(m => m.GetParameters()[0].ParameterType);

    private static readonly Lazy<ApiMap> s_shared = new(() => new ApiMap());
    private readonly Dictionary<Type, ApiType> _types = [];
    private readonly SortedSet<string> _skipped = new(StringComparer.Ordinal);

    private ApiMap()
    {
        var queue = new Queue<Type>([typeof(LangContext), .. s_fluent]);
        while (queue.TryDequeue(out var type))
        {
            if (!_types.ContainsKey(type))
            {
                _types[type] = Build(type, queue);
            }
        }
    }

    /// <summary>O mapa (um por processo).</summary>
    public static ApiMap Shared => s_shared.Value;

    /// <summary>Tipos com funções.</summary>
    public IReadOnlyDictionary<Type, ApiType> Types => _types;

    /// <summary>Membros que ficaram de fora: <c>Tipo.Membro: motivo</c>.</summary>
    public IReadOnlyCollection<string> Skipped => _skipped;

    /// <summary>O tipo com funções de um valor (o próprio ou a base conhecida), ou nulo se ele vira JSON.</summary>
    public ApiType? Find(Type type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (_types.TryGetValue(t, out var found))
            {
                return found;
            }
        }

        return _types.Values.FirstOrDefault(t => t.Type.IsInterface && t.Type.IsAssignableFrom(type));
    }

    /// <summary><c>SetMovementAsync</c> → <c>setMovement</c>.</summary>
    public static string ScriptName(string name)
    {
        if (name.EndsWith("Async", StringComparison.Ordinal) && name.Length > 5)
        {
            name = name[..^5];
        }

        return JsonNamingPolicy.CamelCase.ConvertName(name);
    }

    /// <summary>Tira <c>Task</c>, <c>ValueTask</c> e <c>Nullable</c>.</summary>
    public static Type Unwrap(Type type, out bool waits)
    {
        waits = false;
        if (type == typeof(Task) || type == typeof(ValueTask))
        {
            waits = true;
            return typeof(void);
        }

        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>)))
        {
            waits = true;
            type = type.GetGenericArguments()[0];
        }

        return Nullable.GetUnderlyingType(type) ?? type;
    }

    /// <summary>Tipo do elemento de uma lista, ou nulo.</summary>
    public static Type? ElementOf(Type type)
    {
        if (type == typeof(string) || type == typeof(byte[]))
        {
            return null;
        }

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        return new[] { type }.Concat(type.GetInterfaces())
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0];
    }

    /// <summary>Tem funções próprias (vira objeto ligado), em vez de ser só dados (vira JSON)?</summary>
    public static bool HasFunctions(Type type)
    {
        if (type.IsPrimitive || type.IsEnum || type.IsValueType || type == typeof(string) || type == typeof(object)
            || type.Namespace?.StartsWith("ModBridge", StringComparison.Ordinal) != true
            || typeof(IMessage).IsAssignableFrom(type) || typeof(Exception).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type)
            || type.GetMethod("<Clone>$") is not null // record: só dados
            || type == typeof(GameEvent) || type == typeof(ActionArgs))
        {
            return false;
        }

        return s_fluent.Contains(type) || Methods(type).Any(m => m.ReturnType != type || type.IsInterface);
    }

    private static IEnumerable<MethodInfo> Methods(Type type) =>
        new[] { type }.Concat(type.IsInterface ? type.GetInterfaces() : [])
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            .Where(m => !m.IsSpecialName && m.DeclaringType != typeof(object) && m.GetBaseDefinition().DeclaringType != typeof(object)
                        && m.Name is not ("Dispose" or "DisposeAsync" or "GetEnumerator" or "Equals" or "GetHashCode" or "ToString"));

    private ApiType Build(Type type, Queue<Type> queue)
    {
        var properties = new List<ApiProperty>();
        foreach (var p in new[] { type }.Concat(type.IsInterface ? type.GetInterfaces() : []).SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)))
        {
            if (p.GetIndexParameters().Length > 0 || p.GetMethod is not { IsPublic: true })
            {
                continue;
            }

            if (Reason(p.PropertyType, returned: true) is { } why)
            {
                _skipped.Add($"{type.Name}.{p.Name}: {why}");
                continue;
            }

            Enqueue(p.PropertyType, queue);
            properties.Add(new ApiProperty(ScriptName(p.Name), p));
        }

        var methods = new List<ApiMethod>();
        foreach (var group in Methods(type).Concat(Extras(type)).GroupBy(m => ScriptName(m.Name), StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var good = new List<MethodInfo>();
            foreach (var original in group)
            {
                var m = Close(original);
                var why = Reason(type, m);
                if (why is not null)
                {
                    _skipped.Add($"{type.Name}.{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))}): {why}");
                    continue;
                }

                Enqueue(m.ReturnType, queue);
                foreach (var p in m.GetParameters().Where(p => typeof(Delegate).IsAssignableFrom(p.ParameterType)))
                {
                    foreach (var given in p.ParameterType.GetMethod("Invoke")!.GetParameters())
                    {
                        if (given.ParameterType != typeof(ScriptContext))
                        {
                            Enqueue(given.ParameterType, queue);
                        }
                    }
                }

                good.Add(m);
            }

            if (good.Count > 0)
            {
                Unwrap(good[0].ReturnType, out var waits);
                waits |= s_waits.Contains($"{type.Name}.{good[0].Name}");
                methods.Add(new ApiMethod(group.Key, waits, [.. good.OrderBy(m => Parameters(m).Count()).ThenBy(m => m.GetParameters().Any(IsSyncCallback))]));
            }
        }

        return new ApiType(NameOf(type), type, methods, properties);
    }

    /// <summary><c>IPlans</c> → <c>Plans</c>; <c>ReflexBuilder`1</c> → <c>ReflexBuilder</c>.</summary>
    internal static string NameOf(Type type)
    {
        var name = type.Name.Split('`')[0];
        return type.IsInterface && name.Length > 1 ? name[1..] : name.StartsWith("Lang", StringComparison.Ordinal) ? name[4..] : name;
    }

    /// <summary>Parâmetros que o script vê (sem o objeto, nas funções de <see cref="LangExtras"/>).</summary>
    public static IEnumerable<ParameterInfo> Parameters(MethodInfo m) => m.IsStatic ? m.GetParameters().Skip(1) : m.GetParameters();

    /// <summary><c>Action&lt;Opções&gt;</c>: em vez de função, o script passa um objeto com os campos a mudar.</summary>
    public static bool IsConfigure(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Action<>) && type.GetGenericArguments()[0] is { IsClass: true } options
        && options != typeof(string) && options != typeof(ScriptContext) && !typeof(IMessage).IsAssignableFrom(options) && !HasFunctions(options)
        && options.GetConstructor(Type.EmptyTypes) is not null;

    private static IEnumerable<MethodInfo> Extras(Type type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var m in s_extras[t])
            {
                yield return m;
            }
        }
    }

    private static bool IsSyncCallback(ParameterInfo p) =>
        typeof(Delegate).IsAssignableFrom(p.ParameterType) && !typeof(Task).IsAssignableFrom(p.ParameterType.GetMethod("Invoke")!.ReturnType);

    /// <summary>Fecha <c>Run&lt;T&gt;(T) where T : Behavior</c> no tipo da restrição.</summary>
    private static MethodInfo Close(MethodInfo m)
    {
        if (!m.IsGenericMethodDefinition)
        {
            return m;
        }

        var types = m.GetGenericArguments().Select(a => a.GetGenericParameterConstraints().FirstOrDefault(c => c.IsClass && c != typeof(ValueType))).ToArray();
        return types.Any(t => t is null) ? m : m.MakeGenericMethod(types!);
    }

    private static string? Reason(Type type, MethodInfo m)
    {
        if (s_closedMethods.Contains($"{type.Name}.{m.Name}"))
        {
            return "fechado: disco, rede ou processo";
        }

        if (s_replaced.Contains($"{NameOf(type)}.{m.Name}"))
        {
            return "outra forma nos scripts";
        }

        if (m.IsGenericMethodDefinition)
        {
            return "método genérico";
        }

        if (s_internalMethods.Contains(m.Name) && (typeof(Behavior).IsAssignableFrom(type) || type == typeof(CommandLibrary)))
        {
            return "uso interno";
        }

        return Reason(m.ReturnType, returned: true)
            ?? Parameters(m).Where(p => p.ParameterType != typeof(CancellationToken))
                .Select(p => p.IsOut || p.ParameterType.IsByRef ? "parâmetro por referência" : Reason(p.ParameterType, returned: false))
                .FirstOrDefault(r => r is not null);
    }

    private static void Enqueue(Type type, Queue<Type> queue)
    {
        type = Unwrap(type, out _);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
        {
            queue.Enqueue(typeof(LangSequence));
            type = type.GetGenericArguments()[0];
        }

        type = ElementOf(type) ?? type;
        if (HasFunctions(type))
        {
            queue.Enqueue(type);
        }
    }

    /// <summary>Por que um tipo não atravessa para o script (nulo = atravessa).</summary>
    private static string? Reason(Type type, bool returned)
    {
        type = Unwrap(type, out _);
        if (type == typeof(void) || type == typeof(CancellationToken))
        {
            return type == typeof(CancellationToken) && returned ? "token de cancelamento" : null;
        }

        if (type == typeof(Frame))
        {
            return "pixels ficam no C#"; // megabytes por quadro; a IA recebe a imagem sem passar pelo script
        }

        if (s_closedTypes.Contains(type.Name))
        {
            return "fechado: disco, rede ou processo";
        }

        if (typeof(Delegate).IsAssignableFrom(type))
        {
            if (returned)
            {
                return "função do C#";
            }

            var invoke = type.GetMethod("Invoke")!;
            return IsConfigure(type) ? null : invoke.GetParameters().Select(p => p.ParameterType)
                .Where(t => t != typeof(ScriptContext) && t != typeof(CancellationToken))
                .Select(t => Reason(t, returned: true)).Append(Reason(invoke.ReturnType, returned: false)).FirstOrDefault(r => r is not null);
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
        {
            return returned ? Reason(type.GetGenericArguments()[0], returned: true) : "sequência contínua";
        }

        if (type == typeof(ScriptContext))
        {
            return "uso interno";
        }

        if (type.IsPointer || type.IsByRefLike)
        {
            return "acesso direto à memória";
        }

        if (typeof(Type).IsAssignableFrom(type) || typeof(System.IO.Stream).IsAssignableFrom(type) || typeof(Task).IsAssignableFrom(type))
        {
            return $"tipo do .NET ({type.Name})";
        }

        if (type.Namespace?.StartsWith("Grpc", StringComparison.Ordinal) == true || type == typeof(ModBridgeClient) || type == typeof(RawClients))
        {
            return "acesso cru ao bridge";
        }

        if (ElementOf(type) is { } element && element != type && !typeof(IMessage).IsAssignableFrom(type))
        {
            return element.IsGenericType && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
                ? Reason(element.GetGenericArguments()[1], returned)
                : Reason(element, returned);
        }

        return null;
    }
}
