using System.Buffers;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ModBridge.Protocol.V1;
using ModBridge.ScriptEngine;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Lang;

/// <summary>
/// Atende os scripts de uma versão do projeto: acha o membro no <see cref="ApiMap"/>, converte os argumentos, chama e
/// converte a resposta.
/// </summary>
internal sealed class LangBinder : IEngineHost, IDisposable
{
    private static readonly MethodInfo s_sequence = typeof(LangSequence).GetMethod(nameof(LangSequence.Of))!;
    private static readonly MethodInfo s_invoke = typeof(LangFunction).GetMethod(nameof(LangFunction.Invoke))!;
    private static readonly MethodInfo s_invokeAsync = typeof(LangFunction).GetMethod(nameof(LangFunction.InvokeAsync))!;
    private static readonly MethodInfo s_invokeResult = typeof(LangFunction).GetMethod(nameof(LangFunction.InvokeResultAsync))!;

    private readonly IScriptLog _log;
    private readonly InputGuard _input;
    private readonly ConditionalWeakTable<ScriptContext, LangContext> _contexts = [];
    private readonly ConcurrentQueue<long> _unused = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _alive;

    public LangBinder(IScriptLog log, IGameWindow? window = null)
    {
        _log = log;
        _input = new InputGuard(window ?? new WindowsGameWindow());
        _alive = _lifetime.Token;
        Json = LangJson.Create(Objects);
    }

    /// <summary>O motor (posto logo depois de carregar: os arquivos já podem escrever no log ao carregar).</summary>
    public Engine? Engine { get; set; }

    public LangObjects Objects { get; } = new();

    public JsonSerializerOptions Json { get; }

    /// <summary>O mapa no formato do motor.</summary>
    public JsonElement EngineTypes() => JsonSerializer.SerializeToElement(ApiMap.Shared.Types.Values.ToDictionary(
        t => Objects.Mark(t.Name),
        t => new
        {
            methods = t.Methods.ToDictionary(m => m.Name, m => m.Waits),
            properties = t.Properties.Select(p => p.Name),
        }));

    public LangContext Context(ScriptContext ctx) => _contexts.GetValue(ctx, static c => new LangContext(c));

    /// <summary>O array de argumentos de uma função de script; o 1º é o <c>ctx</c>.</summary>
    public ReadOnlyMemory<byte> Arguments(ScriptContext ctx, params ReadOnlySpan<object?> args)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = Json.Encoder });
        w.WriteStartArray();
        JsonSerializer.Serialize(w, Context(ctx), Json);
        foreach (var a in args)
        {
            JsonSerializer.Serialize(w, a, a?.GetType() ?? typeof(object), Json);
        }

        w.WriteEndArray();
        w.Flush();
        LangObjects.TakeUsed();
        return buffer.WrittenMemory;
    }

    /// <summary>Anota uma função que o host não usa mais; o motor a esquece na próxima oportunidade.</summary>
    internal void Forget(long function) => _unused.Enqueue(function);

    // ------------------------------------------------------------------ pedidos do motor

    async Task<ReadOnlyMemory<byte>> IEngineHost.CallAsync(ulong task, string name, JsonElement args, CancellationToken ct)
    {
        switch (name)
        {
            case "sleep":
                var ms = args.TryGetProperty("ms", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : throw new ArgumentException("sleep precisa do tempo em milissegundos");
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(ms, 0, int.MaxValue - 1)), ct).ConfigureAwait(false);
                return default;
            case "invoke":
                var (target, method, list) = Target(args);
                var (value, type) = Invoke(target, method, list, ct);
                if (value is Task running)
                {
                    await running.ConfigureAwait(false);
                    type = ApiMap.Unwrap(type, out _);
                    value = type == typeof(void) ? null : running.GetType().GetProperty("Result")!.GetValue(running);
                }

                return Result(value, type);
            default:
                throw new ArgumentException($"função desconhecida: {name}");
        }
    }

    ReadOnlyMemory<byte> IEngineHost.CallSync(string name, JsonElement args)
    {
        switch (name)
        {
            case "get":
                var (owner, type) = Objects.Find(args.GetProperty("h").GetInt64());
                var wanted = args.GetProperty("p").GetString();
                var property = type.Properties.First(p => p.Name == wanted).Property;
                return Result(Unwrapped(() => property.GetValue(owner)), property.PropertyType);
            case "invoke":
                var (target, method, list) = Target(args);
                var (value, returned) = Invoke(target, method, list, Alive);
                return Result(value, returned);
            case "log":
                WriteLog(args);
                return default;
            case "fire":
                var ctx = ((LangContext)Objects.Find(args.GetProperty("h").GetInt64()).Value).Inner;
                var function = args.GetProperty("f").GetInt64();
                ctx.Fire(() => Task.Run(() => Engine!.RunAsync(0, "$once", Arguments(ctx, function), ctx.CancellationToken)));
                return default;
            case "release":
                if (args.TryGetProperty("h", out var released) && released.ValueKind == JsonValueKind.Array)
                {
                    foreach (var h in released.EnumerateArray())
                    {
                        Objects.Release(h.GetInt64());
                    }
                }

                var unused = new List<long>();
                while (_unused.TryDequeue(out var id))
                {
                    unused.Add(id);
                }

                return unused.Count == 0 ? default : JsonSerializer.SerializeToUtf8Bytes(unused);
            default:
                throw new ArgumentException($"função desconhecida: {name}");
        }
    }

    void IEngineHost.Unhandled(ulong task, EngineError error) =>
        _log.Error(error.Line > 0 ? $"{error.File}:{error.Line}: {error.Message} (faltou um await?)" : $"{error.Message} (faltou um await?)");

    private CancellationToken Alive => _alive;

    private void WriteLog(JsonElement args)
    {
        var level = args.GetProperty("level").GetString() switch
        {
            "debug" => ScriptLogLevel.Debug,
            "warn" => ScriptLogLevel.Warning,
            "error" => ScriptLogLevel.Error,
            _ => ScriptLogLevel.Info,
        };
        var log = args.TryGetProperty("h", out var h) && h.ValueKind == JsonValueKind.Number && Objects.Get(h.GetInt64()) is LangContext ctx ? ctx.Inner.Log : _log;
        log.Write(level, args.GetProperty("message").GetString() ?? string.Empty);
    }

    // ------------------------------------------------------------------ chamada

    private (object Target, ApiMethod Method, JsonElement[] Args) Target(JsonElement args)
    {
        var (target, type) = Objects.Find(args.GetProperty("h").GetInt64());
        var name = args.GetProperty("m").GetString();
        var method = type.Methods.FirstOrDefault(m => m.Name == name) ?? throw new MissingMethodException($"{type.Name} não tem a função {name}");
        // A tabela vazia do Lua chega como objeto.
        var a = args.GetProperty("a");
        return (target, method, a.ValueKind == JsonValueKind.Array ? [.. a.EnumerateArray()] : []);
    }

    private (object? Value, Type Type) Invoke(object target, ApiMethod method, JsonElement[] args, CancellationToken ct)
    {
        // `f(a, nil)` é o mesmo que `f(a)`.
        var count = args.Length;
        while (count > 0 && args[count - 1].ValueKind == JsonValueKind.Null)
        {
            count--;
        }

        args = args[..count];
        string? problem = null;
        t_functions = null;
        foreach (var overload in method.Overloads)
        {
            if (Bind(overload, args, ct, ref problem) is not { } values)
            {
                continue;
            }

            if (target is InputApi input)
            {
                CheckInput(input, overload, values);
            }

            var value = Unwrapped(() => overload.IsStatic ? overload.Invoke(null, [target, .. values]) : overload.Invoke(target, values));
            if (value is ValueTask plain)
            {
                value = plain.AsTask();
            }
            else if (value?.GetType() is { IsGenericType: true } v && v.GetGenericTypeDefinition() == typeof(ValueTask<>))
            {
                value = v.GetMethod("AsTask")!.Invoke(value, null);
            }

            return (value, overload.ReturnType);
        }

        throw new ArgumentException($"{method.Name}: {problem ?? "argumentos demais"}. Uso: {string.Join(" ou ", method.Overloads.Select(o => Usage(method.Name, o)))}");
    }

    private static string Usage(string name, MethodInfo m) =>
        $"{name}({string.Join(", ", ApiMap.Parameters(m).Where(p => p.ParameterType != typeof(CancellationToken)).Select(p => p.Name + (p.IsOptional ? "?" : string.Empty)))})";

    /// <summary>
    /// Argumentos na ordem do C#. Um objeto no fim, só com nomes dos parâmetros que faltam, vale como argumentos com nome:
    /// <c>setMovement({ forward: 1, sprint: true })</c>.
    /// </summary>
    private object?[]? Bind(MethodInfo method, JsonElement[] args, CancellationToken ct, ref string? problem)
    {
        var parameters = ApiMap.Parameters(method).ToArray();
        var visible = parameters.Where(p => p.ParameterType != typeof(CancellationToken)).ToArray();
        var rest = visible.Length > 0 && visible[^1].IsDefined(typeof(ParamArrayAttribute), false) ? visible[^1] : null;
        if (args.Length > visible.Length && rest is null)
        {
            problem ??= "argumentos demais";
            return null;
        }

        var given = new Dictionary<ParameterInfo, JsonElement>();
        var positional = args.Length;
        if (args.Length > 0 && args[^1] is { ValueKind: JsonValueKind.Object } last && args.Length <= visible.Length)
        {
            var missing = visible.Skip(args.Length - 1).ToDictionary(p => p.Name!, StringComparer.OrdinalIgnoreCase);
            var fields = last.EnumerateObject().ToArray();
            if (fields.Length > 0 && fields.All(f => missing.ContainsKey(f.Name)))
            {
                positional--;
                foreach (var f in fields)
                {
                    given[missing[f.Name]] = f.Value;
                }
            }
        }

        var values = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            if (p.ParameterType == typeof(CancellationToken))
            {
                values[i] = ct;
                continue;
            }

            var index = Array.IndexOf(visible, p);
            try
            {
                if (p == rest && (index >= positional || args[index].ValueKind != JsonValueKind.Array))
                {
                    var element = p.ParameterType.GetElementType()!;
                    var items = args.Skip(index).Take(Math.Max(0, positional - index)).ToArray();
                    var array = Array.CreateInstance(element, items.Length);
                    for (var n = 0; n < items.Length; n++)
                    {
                        array.SetValue(Convert(items[n], element), n);
                    }

                    values[i] = array;
                }
                else if (index < positional ? args[index] is var json : given.TryGetValue(p, out json))
                {
                    if (json.ValueKind == JsonValueKind.Null && p.IsOptional)
                    {
                        values[i] = Default(p);
                    }
                    else
                    {
                        values[i] = Convert(json, p.ParameterType);
                        Objects.CheckPath(p.Name!, values[i] as string);
                    }
                }
                else if (p.IsOptional)
                {
                    values[i] = Default(p);
                }
                else
                {
                    problem = $"falta {p.Name}";
                    return null;
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException or OverflowException)
            {
                problem = $"{p.Name}: {Reason(ex, p.ParameterType)}";
                return null;
            }
        }

        return values;
    }

    private static object? Default(ParameterInfo p) =>
        p.HasDefaultValue && p.DefaultValue is not null ? p.DefaultValue
        : p.ParameterType.IsValueType && Nullable.GetUnderlyingType(p.ParameterType) is null ? Activator.CreateInstance(p.ParameterType) : null;

    private static string Reason(Exception ex, Type type)
    {
        // A mensagem do System.Text.Json é em inglês e fala de tipos do C#.
        var message = ex.Message;
        var name = (Nullable.GetUnderlyingType(type) ?? type).Name;
        return message.StartsWith("The JSON", StringComparison.Ordinal) || message.Contains("could not be converted", StringComparison.Ordinal)
            ? $"valor de tipo errado (esperava {(type == typeof(string) ? "um texto" : name is "Int32" or "Double" or "Single" or "UInt32" or "Int64" ? "um número" : name == "Boolean" ? "verdadeiro ou falso" : name)})"
            : message;
    }

    internal object? Convert(JsonElement json, Type type)
    {
        if (typeof(Delegate).IsAssignableFrom(type))
        {
            return ApiMap.IsConfigure(type) ? Configure(json, type) : Delegate(json, type);
        }

        if (json.ValueKind == JsonValueKind.Null)
        {
            return type.IsValueType && Nullable.GetUnderlyingType(type) is null ? throw new JsonException("não pode ser nulo") : null;
        }

        if (type == typeof(string) && json.ValueKind != JsonValueKind.String)
        {
            throw new JsonException($"esperava um texto, veio {LangJson.Describe(json)}");
        }

        // Lista vazia do Lua chega como {}.
        if (json.ValueKind == JsonValueKind.Object && LangJson.IsEmpty(json) && ApiMap.ElementOf(type) is { } element
            && !(element.IsGenericType && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)) && type != typeof(ActionArgs))
        {
            return JsonSerializer.Deserialize("[]", type, Json);
        }

        // 3.0 vindo do Lua serve num parâmetro inteiro.
        var plain = Nullable.GetUnderlyingType(type) ?? type;
        if (json.ValueKind == JsonValueKind.Number && (plain == typeof(int) || plain == typeof(uint)) && json.GetDouble() is var number)
        {
            return number == Math.Floor(number)
                ? System.Convert.ChangeType(number, plain, System.Globalization.CultureInfo.InvariantCulture)
                : throw new JsonException("precisa ser um número inteiro");
        }

        return json.Deserialize(type, Json);
    }

    /// <summary>Objeto do script → <c>Action&lt;Opções&gt;</c> que muda só os campos dados.</summary>
    private Delegate Configure(JsonElement json, Type type)
    {
        var options = type.GetGenericArguments()[0];
        var changes = new List<(PropertyInfo, object?)>();
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"esperava um objeto com as opções, veio {LangJson.Describe(json)}");
        }

        foreach (var f in json.EnumerateObject())
        {
            var p = options.GetProperty(f.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (p?.SetMethod is not { IsPublic: true })
            {
                throw new JsonException($"não existe a opção \"{f.Name}\"");
            }

            var value = Convert(f.Value, p.PropertyType);
            Objects.CheckPath(p.Name, value as string);
            changes.Add((p, value));
        }

        Action<object> apply = o =>
        {
            foreach (var (p, v) in changes)
            {
                p.SetValue(o, v);
            }
        };
        var target = Expression.Parameter(options);
        return Expression.Lambda(type, Expression.Invoke(Expression.Constant(apply), target), target).Compile();
    }

    /// <summary>Função do script → delegate do C#. A função recebe sempre o <c>ctx</c> primeiro, e depois o que o C# passaria.</summary>
    private Delegate Delegate(JsonElement json, Type type)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("$f", out var id))
        {
            throw new JsonException($"esperava uma função, veio {LangJson.Describe(json)}");
        }

        // Uma só por função, mesmo tentando várias sobrecargas: o fim dela avisa o motor.
        var number = id.GetInt64();
        t_functions ??= [];
        if (!t_functions.TryGetValue(number, out var function))
        {
            var owner = json.TryGetProperty("$c", out var c) && c.ValueKind == JsonValueKind.Number ? Objects.Get(c.GetInt64()) as LangContext : null;
            t_functions[number] = function = new LangFunction(this, number, owner?.Inner);
        }

        var invoke = type.GetMethod("Invoke")!;
        var parameters = invoke.GetParameters().Select(p => Expression.Parameter(p.ParameterType)).ToArray();
        var ctx = parameters.FirstOrDefault(p => p.Type == typeof(ScriptContext));
        var ct = parameters.FirstOrDefault(p => p.Type == typeof(CancellationToken));
        var args = Expression.NewArrayInit(typeof(object), parameters.Where(p => p != ctx && p != ct).Select(p => Expression.Convert(p, typeof(object))));
        var self = Expression.Constant(function);
        Expression context = ctx is null ? Expression.Constant(null, typeof(ScriptContext)) : ctx;
        Expression token = ct is null ? Expression.Constant(CancellationToken.None) : ct;
        Expression body;
        if (invoke.ReturnType == typeof(Task))
        {
            body = Expression.Call(self, s_invokeAsync, context, args, token);
        }
        else if (typeof(Task).IsAssignableFrom(invoke.ReturnType))
        {
            body = Expression.Call(self, s_invokeResult.MakeGenericMethod(invoke.ReturnType.GetGenericArguments()[0]), context, args, token);
        }
        else
        {
            body = Expression.Call(self, s_invoke, context, args, Expression.Constant(invoke.ReturnType));
            if (invoke.ReturnType != typeof(void))
            {
                body = Expression.Convert(body, invoke.ReturnType);
            }
        }

        return Expression.Lambda(type, body, parameters).Compile();
    }

    /// <summary>Funções do script na chamada que está sendo montada.</summary>
    [ThreadStatic]
    private static Dictionary<long, LangFunction>? t_functions;

    private static T Unwrapped<T>(Func<T> call)
    {
        try
        {
            return call();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is { } inner)
        {
            throw inner;
        }
    }

    /// <summary><c>{"v": valor, "o": tem objetos?}</c>.</summary>
    private ReadOnlyMemory<byte> Result(object? value, Type declared)
    {
        if (value is null)
        {
            return "{}"u8.ToArray();
        }

        var type = ApiMap.Unwrap(declared, out _);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
        {
            value = s_sequence.MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(null, [value, Alive])!;
            type = typeof(LangSequence);
        }

        var buffer = new ArrayBufferWriter<byte>(256);
        using var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = Json.Encoder });
        LangObjects.TakeUsed();
        w.WriteStartObject();
        w.WritePropertyName("v");
        JsonSerializer.Serialize(w, value, type, Json);
        w.WriteBoolean("o", LangObjects.TakeUsed());
        w.WriteEndObject();
        w.Flush();
        return buffer.WrittenMemory;
    }

    // ------------------------------------------------------------------ teclado e mouse

    private void CheckInput(InputApi input, MethodInfo method, object?[] values)
    {
        if (method.Name == nameof(InputApi.GetStatusAsync))
        {
            return;
        }

        object request = values.FirstOrDefault(v => v is SendKeysRequest or SendMouseRequest or GamepadState) ?? method.Name switch
        {
            nameof(InputApi.TapKeyAsync) => Key(KeyActionType.Tap),
            nameof(InputApi.PressKeyAsync) => Key(KeyActionType.Press),
            nameof(InputApi.ReleaseKeyAsync) => Key(KeyActionType.Release),
            nameof(InputApi.TypeTextAsync) => new SendKeysRequest { Text = (string)values[0]!, FocusWindow = Focus() },
            nameof(InputApi.MoveMouseAsync) => Mouse(MouseActionType.MoveRelative),
            nameof(InputApi.MoveMouseToAsync) => Mouse(MouseActionType.MoveAbsolute),
            nameof(InputApi.ClickAsync) => Mouse(MouseActionType.ButtonTap),
            nameof(InputApi.ScrollAsync) => Mouse(MouseActionType.Wheel),
            // Função nova no SDK: fechada até alguém dizer aqui o que ela faz.
            _ => throw new InvalidOperationException($"{ApiMap.ScriptName(method.Name)} ainda não está disponível em scripts Lua e JavaScript"),
        };
        _input.Check(ProcessId(), request);

        SendKeysRequest Key(KeyActionType type) =>
            new() { FocusWindow = Focus(), Actions = { new KeyAction { Key = (string)values[0]!, Type = type } } };

        static SendMouseRequest Mouse(MouseActionType type) => new() { Actions = { new MouseAction { Type = type } } };

        string Focus()
        {
            var i = Array.FindIndex(method.GetParameters(), p => p.Name == "focusWindow");
            return i >= 0 ? values[i] as string ?? string.Empty : string.Empty;
        }
    }

    /// <summary>Processo do jogo da sessão atual (0 = o jogo não informa).</summary>
    private uint ProcessId() => Session?.Invoke()?.Info.ProcessId ?? 0;

    /// <summary>Sessão de jogo do projeto.</summary>
    public Func<GameSession?>? Session { get; set; }

    public void Dispose()
    {
        _lifetime.Cancel();
        Engine?.Dispose();
        Engine = null;
        Objects.Clear();
        _lifetime.Dispose();
    }
}

/// <summary>Função que o script entregou ao SDK (uma habilidade de plano, a condição de um comportamento).</summary>
internal sealed class LangFunction(LangBinder binder, long id, ScriptContext? owner)
{
    ~LangFunction() => binder.Forget(id);

    /// <summary>Sem espera: a função precisa responder na hora.</summary>
    public object? Invoke(ScriptContext? ctx, object?[] args, Type result)
    {
        var json = Engine.RunNow(0, "$fn", Arguments(ctx, args));
        GC.KeepAlive(this);
        return result == typeof(void) || json.ValueKind == JsonValueKind.Null ? Default(result) : binder.Convert(json, result);
    }

    public Task InvokeAsync(ScriptContext? ctx, object?[] args, CancellationToken ct) => RunAsync(ctx, args, ct);

    public async Task<T?> InvokeResultAsync<T>(ScriptContext? ctx, object?[] args, CancellationToken ct)
    {
        var json = await RunAsync(ctx, args, ct).ConfigureAwait(false);
        return json.ValueKind == JsonValueKind.Null ? default : (T?)binder.Convert(json, typeof(T));
    }

    private Engine Engine => binder.Engine ?? throw new OperationCanceledException("a versão do script já parou");

    private async Task<JsonElement> RunAsync(ScriptContext? ctx, object?[] args, CancellationToken ct)
    {
        var context = ctx ?? owner;
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, context?.CancellationToken ?? CancellationToken.None);
        // Em outra linha de execução: quem chama pode estar no meio de uma função de script.
        var json = await Task.Run(() => Engine.RunAsync(0, "$fn", Arguments(ctx, args), both.Token), both.Token).ConfigureAwait(false);
        GC.KeepAlive(this);
        return json;
    }

    private ReadOnlyMemory<byte> Arguments(ScriptContext? ctx, object?[] args) =>
        binder.Arguments(ctx ?? owner ?? throw new InvalidOperationException("função sem contexto"), [id, .. args]);

    private static object? Default(Type type) => type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
}
