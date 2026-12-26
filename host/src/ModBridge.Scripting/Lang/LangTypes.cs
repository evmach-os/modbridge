using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Lang;

/// <summary>
/// Descrição da API para o editor, gerada do <see cref="ApiMap"/>: <c>modbridge.d.ts</c> (TypeScript) e
/// <c>modbridge.lua</c> (anotações do Lua Language Server). Nada é escrito à mão além das formas dos componentes.
/// </summary>
internal sealed partial class LangTypes
{
    private static readonly Lazy<string> s_typeScript = new(() => new LangTypes(lua: false).Build());
    private static readonly Lazy<string> s_lua = new(() => new LangTypes(lua: true).Build());
    private static readonly ConcurrentDictionary<Assembly, IReadOnlyDictionary<string, string>> s_docs = new();

    // Palavras que o Lua não deixa usar depois do ponto: o script escreve com "_" no fim.
    private static readonly HashSet<string> s_reserved = new(StringComparer.Ordinal)
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if", "in", "local", "nil", "not", "or", "repeat", "return", "then", "true", "until", "while",
    };

    private readonly bool _lua;
    private readonly Dictionary<Type, string> _names = [];
    private readonly Queue<Type> _pending = new();

    private LangTypes(bool lua) => _lua = lua;

    /// <summary>O <c>modbridge.d.ts</c>.</summary>
    public static string TypeScript => s_typeScript.Value;

    /// <summary>O <c>modbridge.lua</c>.</summary>
    public static string Lua => s_lua.Value;

    private string Build()
    {
        foreach (var type in ApiMap.Shared.Types.Values)
        {
            _names[type.Type] = type.Type == typeof(LangContext) ? "Ctx" : type.Name;
        }

        var header = Header();
        var body = new StringBuilder();
        foreach (var type in ApiMap.Shared.Types.Values.OrderBy(t => t.Type != typeof(LangContext)).ThenBy(t => t.Name, StringComparer.Ordinal))
        {
            WriteObject(body, type);
        }

        while (_pending.TryDequeue(out var type))
        {
            WriteData(body, type);
        }

        return header + body;
    }

    // ------------------------------------------------------------------ tipos com funções

    private void WriteObject(StringBuilder o, ApiType type)
    {
        var name = _names[type.Type];
        var context = type.Type == typeof(LangContext);
        if (_lua)
        {
            o.AppendLine();
            Doc(o, "---", Summary(type.Type));
            o.AppendLine($"---@class {name}");
            foreach (var p in type.Properties)
            {
                o.AppendLine($"---@field {p.Name} {Name(p.Property.PropertyType, false, Nullable(p.Property))}{Inline(Summary(p.Property))}");
            }

            if (context)
            {
                o.AppendLine("---@field cancelled boolean A tarefa foi cancelada?");
                o.AppendLine("---@field log Log Mensagens no painel do Studio.");
                o.AppendLine("---@field sleep fun(ms: number) Espera, em milissegundos, sem travar o jogo.");
                o.AppendLine("---@field fire fun(run: fun(ctx: Ctx)) Deixa a função rodando por conta própria.");
            }

            o.AppendLine($"local {name} = {{}}");
        }
        else
        {
            o.AppendLine();
            Doc(o, "", Summary(type.Type));
            o.AppendLine($"interface {name} {{");
            foreach (var p in type.Properties)
            {
                Doc(o, "  ", Summary(p.Property));
                o.AppendLine($"  readonly {p.Name}: {Name(p.Property.PropertyType, false, Nullable(p.Property))};");
            }

            if (context)
            {
                o.AppendLine("  /** A tarefa foi cancelada? */");
                o.AppendLine("  readonly cancelled: boolean;");
                o.AppendLine("  /** Mensagens no painel do Studio. */");
                o.AppendLine("  readonly log: Log;");
                o.AppendLine("  /** Espera, em milissegundos, sem travar o jogo. */");
                o.AppendLine("  sleep(ms: number): Promise<void>;");
                o.AppendLine("  /** Deixa a função rodando por conta própria; erro nela vai para o log. */");
                o.AppendLine("  fire(run: (ctx: Ctx) => unknown): void;");
            }
        }

        foreach (var m in type.Methods)
        {
            var signatures = m.Overloads.Select(f => (Method: f, Parameters: ApiMap.Parameters(f).Where(p => p.ParameterType != typeof(CancellationToken)).ToArray())).ToList();
            if (_lua)
            {
                foreach (var (f, ps) in signatures.Skip(1))
                {
                    o.AppendLine($"---@overload fun({string.Join(", ", ps.Select(p => LuaParameter(p, type: true)))}){LuaReturn(f, ": ")}");
                }

                foreach (var (f, ps) in signatures.Where(s => HasNamed(s.Parameters)).Take(1))
                {
                    o.AppendLine($"---@overload fun(args: {Named(ps)}){LuaReturn(f, ": ")}");
                }

                var (first, parameters) = signatures[0];
                Doc(o, "---", Summary(first));
                foreach (var p in parameters)
                {
                    o.AppendLine($"---@param {(IsRest(p) ? "..." : Identifier(p.Name!) + (p.IsOptional ? "?" : string.Empty))} {Name(IsRest(p) ? p.ParameterType.GetElementType()! : p.ParameterType, true, false)}{Inline(Parameter(first, p))}");
                }

                if (ApiMap.Unwrap(first.ReturnType, out _) != typeof(void))
                {
                    o.AppendLine($"---@return {LuaReturn(first, string.Empty)}");
                }

                var method = s_reserved.Contains(m.Name) ? m.Name + "_" : m.Name;
                o.AppendLine($"function {name}.{method}({string.Join(", ", parameters.Select(p => IsRest(p) ? "..." : Identifier(p.Name!)))}) end");
            }
            else
            {
                foreach (var (f, ps) in signatures)
                {
                    Doc(o, "  ", Summary(f));
                    o.AppendLine($"  {m.Name}({string.Join(", ", TsParameters(ps))}): {TsReturn(f, m.Waits)};");
                }

                foreach (var (f, ps) in signatures.Where(s => HasNamed(s.Parameters)).Take(1))
                {
                    o.AppendLine($"  {m.Name}(args: {Named(ps)}): {TsReturn(f, m.Waits)};");
                }
            }
        }

        if (!_lua)
        {
            o.AppendLine("}");
        }
    }

    private static bool HasNamed(ParameterInfo[] parameters) =>
        parameters.Length > 1 && !parameters.Any(p => IsRest(p) || typeof(Delegate).IsAssignableFrom(p.ParameterType));

    private string Named(ParameterInfo[] parameters)
    {
        var fields = parameters.Select(p => $"{p.Name}{(p.IsOptional ? "?" : string.Empty)}: {Name(p.ParameterType, true, false)}");
        return _lua ? $"{{ {string.Join(", ", fields)} }}" : $"{{ {string.Join("; ", fields)} }}";
    }

    private static bool IsRest(ParameterInfo p) => p.IsDefined(typeof(ParamArrayAttribute), false);

    private static string Identifier(string name) => s_reserved.Contains(name) ? name + "_" : name;

    private IEnumerable<string> TsParameters(ParameterInfo[] parameters)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            // No TypeScript, depois de um opcional todos precisam ser.
            var optional = p.IsOptional && parameters.Skip(i).All(q => q.IsOptional || IsRest(q));
            yield return IsRest(p)
                ? $"...{p.Name}: {Name(p.ParameterType, true, false)}"
                : $"{p.Name}{(optional ? "?" : string.Empty)}: {Name(p.ParameterType, true, p.IsOptional)}";
        }
    }

    private string LuaParameter(ParameterInfo p, bool type) =>
        IsRest(p) ? $"...: {Name(p.ParameterType.GetElementType()!, true, false)}" : $"{Identifier(p.Name!)}{(p.IsOptional ? "?" : string.Empty)}{(type ? ": " + Name(p.ParameterType, true, false) : string.Empty)}";

    private string TsReturn(MethodInfo m, bool waits)
    {
        var type = Returned(m);
        return waits ? $"Promise<{type}>" : type;
    }

    private string LuaReturn(MethodInfo m, string prefix) => ApiMap.Unwrap(m.ReturnType, out _) == typeof(void) ? string.Empty : prefix + Returned(m);

    private string Returned(MethodInfo m)
    {
        var type = ApiMap.Unwrap(m.ReturnType, out _);
        if (type == typeof(void))
        {
            return "void";
        }

        var info = new NullabilityInfoContext().Create(m.ReturnParameter);
        if (info.GenericTypeArguments.Length > 0 && m.ReturnType.IsGenericType && typeof(Task).IsAssignableFrom(m.ReturnType))
        {
            info = info.GenericTypeArguments[0];
        }

        return Name(type, false, info.ReadState == NullabilityState.Nullable);
    }

    // ------------------------------------------------------------------ dados

    private void WriteData(StringBuilder o, Type type)
    {
        var name = _names[type];
        o.AppendLine();
        if (type.IsEnum)
        {
            Doc(o, _lua ? "---" : "", Summary(type));
            var values = string.Join(" | ", Enum.GetNames(type).Distinct().Select(n => $"\"{JsonNamingPolicy.CamelCase.ConvertName(n)}\""));
            o.AppendLine(_lua ? $"---@alias {name} {values}" : $"type {name} = {values};");
            return;
        }

        IEnumerable<(string Name, string Type, string? Doc)> fields = typeof(IMessage).IsAssignableFrom(type)
            ? ((IMessage)Activator.CreateInstance(type)!).Descriptor.Fields.InDeclarationOrder()
                .Select(f => (f.JsonName, FieldType(f), Summary(type.GetProperty(f.PropertyName)!)))
            : type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.GetMethod is { IsPublic: true } && p.Name != "EqualityContract"
                            && !typeof(Delegate).IsAssignableFrom(p.PropertyType) && p.PropertyType != typeof(CancellationToken))
                .Select(p => (JsonNamingPolicy.CamelCase.ConvertName(p.Name), Name(p.PropertyType, false, Nullable(p)), Summary(p)));
        if (type == typeof(EntityState))
        {
            fields = LangJson.EntityFlags.Select(f => (f.Name, "boolean", (string?)f.Doc)).Prepend(("id", "string", "Id da entidade.")).Concat(fields);
        }

        Doc(o, _lua ? "---" : "", Summary(type));
        o.AppendLine(_lua ? $"---@class {name}" : $"interface {name} {{");
        foreach (var (field, fieldType, doc) in fields.ToList())
        {
            if (_lua)
            {
                o.AppendLine($"---@field {field}? {fieldType}{Inline(doc)}");
            }
            else
            {
                Doc(o, "  ", doc);
                o.AppendLine($"  {field}: {fieldType};");
            }
        }

        if (!_lua)
        {
            o.AppendLine("}");
        }
    }

    private string FieldType(FieldDescriptor f)
    {
        if (f.IsMap)
        {
            return Dictionary(FieldType(f.MessageType.FindFieldByNumber(2)));
        }

        var one = f.FieldType switch
        {
            Google.Protobuf.Reflection.FieldType.Message or Google.Protobuf.Reflection.FieldType.Group => Name(f.MessageType.ClrType, false, false),
            Google.Protobuf.Reflection.FieldType.Enum => Name(f.EnumType.ClrType, false, false),
            Google.Protobuf.Reflection.FieldType.String or Google.Protobuf.Reflection.FieldType.Bytes => "string",
            Google.Protobuf.Reflection.FieldType.Bool => "boolean",
            _ => "number",
        };
        return f.IsRepeated ? List(one) : f.HasPresence && one != "any" ? one + (_lua ? "|nil" : " | null") : one;
    }

    /// <summary>Nome de um tipo na linguagem. <paramref name="input"/>: o script escreve só os campos que quiser.</summary>
    private string Name(Type type, bool input, bool nullable)
    {
        nullable |= System.Nullable.GetUnderlyingType(type) is not null;
        type = ApiMap.Unwrap(type, out _);
        var name = Plain(type, input);
        return nullable && name != "any" && name != "void" ? (_lua ? (name.StartsWith("fun(", StringComparison.Ordinal) ? $"({name})" : name) + "|nil" : name.Contains("=>", StringComparison.Ordinal) ? $"({name}) | null" : name + " | null") : name;
    }

    private string Plain(Type type, bool input)
    {
        if (type == typeof(void))
        {
            return "void";
        }

        if (type == typeof(string) || type == typeof(byte[]) || type == typeof(ByteString) || type == typeof(ReadOnlyMemory<byte>) || type == typeof(char)
            || type == typeof(Guid) || type == typeof(Uri) || type == typeof(Version) || typeof(Exception).IsAssignableFrom(type) || typeof(Type).IsAssignableFrom(type))
        {
            return "string";
        }

        if (type == typeof(bool))
        {
            return "boolean";
        }

        if (type == typeof(TimeSpan) || type == typeof(DateTimeOffset) || (type.IsPrimitive && type != typeof(char)) || type == typeof(decimal))
        {
            return "number";
        }

        if (type == typeof(object) || type == typeof(JsonElement) || type == typeof(Value) || type == typeof(LangSense) || type.Namespace?.StartsWith("System.Text.Json", StringComparison.Ordinal) == true)
        {
            return "any";
        }

        if (type == typeof(GameEvent))
        {
            return "GameEvent";
        }

        if (type == typeof(ActionArgs))
        {
            return Dictionary("any");
        }

        if (typeof(Delegate).IsAssignableFrom(type))
        {
            return ApiMap.IsConfigure(type) ? Plain(type.GetGenericArguments()[0], input: true) : Function(type);
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
        {
            return "Sequence";
        }

        if (_names.TryGetValue(type, out var known))
        {
            return Wrap(type, known, input);
        }

        if (!typeof(IMessage).IsAssignableFrom(type) && ApiMap.ElementOf(type) is { } element)
        {
            return element.IsGenericType && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
                ? Dictionary(Name(element.GetGenericArguments()[1], input, false))
                : List(Name(element, input, false));
        }

        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            return List("any");
        }

        var name = Unique(type);
        _names[type] = name;
        _pending.Enqueue(type);
        return Wrap(type, name, input);
    }

    private string Wrap(Type type, string name, bool input) =>
        input && !_lua && !type.IsEnum && !ApiMap.Shared.Types.ContainsKey(type) ? $"Input<{name}>" : name;

    private string Unique(Type type)
    {
        var name = type.IsGenericType
            ? type.Name.Split('`')[0] + string.Concat(type.GetGenericArguments().Select(a => Letters().Replace(Plain(a, false), "")))
            : ApiMap.NameOf(type);
        var candidate = name;
        for (var n = 2; _names.ContainsValue(candidate) || candidate is "Log" or "GameEvent" or "Input" or "Component" or "EventType" or "Record" or "Promise"; n++)
        {
            candidate = name + n;
        }

        return candidate;
    }

    private string Function(Type type)
    {
        var invoke = type.GetMethod("Invoke")!;
        var given = invoke.GetParameters().Where(p => p.ParameterType != typeof(ScriptContext) && p.ParameterType != typeof(CancellationToken)).ToList();
        var parameters = new[] { "ctx: Ctx" }.Concat(given.Select((p, i) => $"{(p.Name is { Length: > 0 } n && !n.StartsWith("arg", StringComparison.Ordinal) ? n : "v" + (i + 1))}: {Name(p.ParameterType, false, false)}"));
        var result = ApiMap.Unwrap(invoke.ReturnType, out var waits);
        if (_lua)
        {
            return $"fun({string.Join(", ", parameters)}){(result == typeof(void) ? string.Empty : ": " + Name(result, true, false))}";
        }

        var returned = result == typeof(void) ? "unknown" : Name(result, true, result.IsClass);
        return $"({string.Join(", ", parameters)}) => {(waits && result != typeof(void) ? $"{returned} | Promise<{returned}>" : returned)}";
    }

    private string List(string item) => item.Contains(' ', StringComparison.Ordinal) || item.Contains('|', StringComparison.Ordinal) ? $"({item})[]" : item + "[]";

    private string Dictionary(string item) => _lua ? $"table<string, {item}>" : $"Record<string, {item}>";

    private static bool Nullable(PropertyInfo p) => new NullabilityInfoContext().Create(p).ReadState == NullabilityState.Nullable;

    // ------------------------------------------------------------------ textos

    /// <summary>Tabela de tradução dos comentários: a do XML que acompanha cada DLL (sem ele, sem comentários).</summary>
    private static IReadOnlyDictionary<string, string> Docs(Assembly assembly) => s_docs.GetOrAdd(assembly, static a =>
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var file = string.IsNullOrEmpty(a.Location) ? null : Path.ChangeExtension(a.Location, ".xml");
            if (file is null || !File.Exists(file))
            {
                return result;
            }

            foreach (var member in XDocument.Load(file).Descendants("member"))
            {
                var name = ((string?)member.Attribute("name") ?? "").Split('(')[0];
                name = Generic().Replace(name, "");
                if (member.Element("summary") is { } summary)
                {
                    result.TryAdd(name, Clean(summary));
                }

                foreach (var p in member.Elements("param"))
                {
                    result.TryAdd(name + "/" + (string?)p.Attribute("name"), Clean(p));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            // Sem os comentários, os tipos continuam valendo.
        }

        return result;
    });

    private static string Clean(XElement element)
    {
        foreach (var see in element.Descendants().Where(e => e.Name.LocalName is "see" or "paramref" or "typeparamref" or "seealso").ToList())
        {
            var target = (string?)see.Attribute("langword") ?? (string?)see.Attribute("name") ?? ((string?)see.Attribute("cref"))?.Split('(')[0].Split('.')[^1] ?? "";
            see.ReplaceWith(Generic().Replace(target, ""));
        }

        return Spaces().Replace(element.Value, " ").Trim().Replace("*/", "* /", StringComparison.Ordinal);
    }

    private static string? Summary(MemberInfo member)
    {
        var type = member as Type ?? member.DeclaringType!;
        var name = (type.IsGenericType ? type.GetGenericTypeDefinition().FullName : type.FullName)?.Replace('+', '.');
        name = Generic().Replace(name ?? "", "");
        var key = member switch { Type => "T:" + name, PropertyInfo => $"P:{name}.{member.Name}", _ => $"M:{name}.{member.Name}" };
        return Docs(type.Assembly).GetValueOrDefault(key);
    }

    private static string? Parameter(MethodInfo m, ParameterInfo p)
    {
        var type = m.DeclaringType!;
        var name = Generic().Replace((type.IsGenericType ? type.GetGenericTypeDefinition().FullName : type.FullName) ?? "", "").Replace('+', '.');
        return Docs(type.Assembly).GetValueOrDefault($"M:{name}.{m.Name}/{p.Name}");
    }

    private static void Doc(StringBuilder o, string indent, string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            o.AppendLine(indent == "---" ? "---" + text : $"{indent}/** {text} */");
        }
    }

    private static string Inline(string? text) => string.IsNullOrEmpty(text) ? string.Empty : " " + text;

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex Letters();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex("`+[0-9]+")]
    private static partial Regex Generic();

    private string Header()
    {
        var events = EventCatalog.All.Select(e => $"\"{e.Type}\"").ToList();
        return _lua
            ? $$"""
            ---@meta
            -- Gerado pelo ModBridge a partir do SDK. Não edite: o Studio grava de novo.

            ---@alias EventType {{string.Join(" | ", events)}} | string

            ---@class Log
            ---@field debug fun(...: any)
            ---@field info fun(...: any)
            ---@field warn fun(...: any)
            ---@field error fun(...: any)

            ---@class GameEvent
            ---@field type string
            ---@field session string
            ---@field timestampMs number
            ---@field sourceId string
            ---@field targetId string
            ---@field source EntityRef|nil
            ---@field target EntityRef|nil
            ---@field entity EntityState|nil
            ---@field perception {{Plain(typeof(PerceptionReport), false)}}|nil
            ---@field data table<string, any>

            ---@class Component Um arquivo: principal, evento, ação, conexão, cérebro ou reflexo.
            ---@field onStart? fun(ctx: Ctx)
            ---@field onTick? fun(ctx: Ctx)
            ---@field onEvent? fun(ctx: Ctx, e: GameEvent)
            ---@field onStop? fun(ctx: Ctx)
            ---@field onConnected? fun(ctx: Ctx)
            ---@field onDisconnected? fun(ctx: Ctx, reason: string)
            ---@field event? EventType|EventType[]
            ---@field entityId? string
            ---@field handle? fun(ctx: Ctx, e: GameEvent)
            ---@field action? string
            ---@field sync? boolean
            ---@field concurrency? {{Plain(typeof(ActionConcurrency), false)}}
            ---@field description? string
            ---@field run? fun(ctx: Ctx, args: table<string, any>)
            ---@field brain? string
            ---@field profile? string
            ---@field everyMs? number
            ---@field wakeOn? EventType|EventType[]
            ---@field maxCallsPerMinute? number
            ---@field startEnabled? boolean
            ---@field dryRun? boolean
            ---@field system? string|fun(ctx: Ctx): string
            ---@field decision? table Formato da decisão; sem ele, a IA responde em texto.
            ---@field reflection? {{Plain(typeof(ReflectionOptions), false)}}
            ---@field perceive? fun(ctx: Ctx, p: Perception, cycle: {{Plain(typeof(BrainCycle), false)}})
            ---@field act? fun(ctx: Ctx, decision: any, cycle: BrainCycle)
            ---@field shouldThink? fun(ctx: Ctx, cycle: BrainCycle): boolean
            ---@field shouldWake? fun(ctx: Ctx, e: GameEvent): boolean
            ---@field fallback? fun(ctx: Ctx, cycle: BrainCycle, error: string|nil): any
            ---@field tools? fun(ctx: Ctx): GameToolset
            ---@field describeForReflection? fun(ctx: Ctx): string
            ---@field onReflectionSaid? fun(ctx: Ctx, speech: {{Plain(typeof(ReflectionSpeech), false)}})
            ---@field reflex? string
            ---@field tickMs? number
            ---@field task? string
            ---@field configure? fun(ctx: Ctx, r: ReflexBuilder)

            ---Declara um componente (só ajuda o editor).
            ---@param c Component
            ---@return Component
            function component(c) end

            ---Ação de evento.
            ---@param type EventType|EventType[]
            ---@param handle fun(ctx: Ctx, e: GameEvent)
            ---@return Component
            function event(type, handle) end

            ---Ação com nome.
            ---@param name string
            ---@param run fun(ctx: Ctx, args: table<string, any>)
            ---@param options? Component
            ---@return Component
            function action(name, run, options) end

            ---Distância entre duas entidades ou posições (infinito se faltar uma).
            ---@param a EntityState|Vec3|nil
            ---@param b EntityState|Vec3|nil
            ---@return number
            function distance(a, b) end

            """
            : $$"""
            // Gerado pelo ModBridge a partir do SDK. Não edite: o Studio grava de novo.

            type EventType = {{string.Join(" | ", events)}} | (string & {});

            /** O que se passa para uma função: só os campos que interessam. */
            type Input<T> = T extends (infer U)[] ? Input<U>[] : T extends object ? { [K in keyof T]?: Input<T[K]> } : T;

            interface Log {
              debug(...values: unknown[]): void;
              info(...values: unknown[]): void;
              warn(...values: unknown[]): void;
              error(...values: unknown[]): void;
            }

            interface GameEvent {
              type: string;
              session: string;
              timestampMs: number;
              /** Id da origem ("" = sem origem). */
              sourceId: string;
              /** Id do alvo ("" = sem alvo). */
              targetId: string;
              source: {{Plain(typeof(EntityRef), false)}} | null;
              target: EntityRef | null;
              entity: {{Plain(typeof(EntityState), false)}} | null;
              perception: {{Plain(typeof(PerceptionReport), false)}} | null;
              data: Record<string, any>;
            }

            /** Um arquivo: principal, evento, ação, conexão, cérebro ou reflexo. */
            interface Component {
              onStart?(ctx: Ctx): unknown;
              onTick?(ctx: Ctx): unknown;
              onEvent?(ctx: Ctx, e: GameEvent): unknown;
              onStop?(ctx: Ctx): unknown;
              onConnected?(ctx: Ctx): unknown;
              onDisconnected?(ctx: Ctx, reason: string): unknown;
              /** Tipos de evento que chamam `handle`. */
              event?: EventType | EventType[];
              /** Só eventos com esta origem ou alvo. */
              entityId?: string;
              handle?(ctx: Ctx, e: GameEvent): unknown;
              /** Nome da ação que chama `run`. */
              action?: string;
              /** Roda inteira no tique de quem chama, sem esperar o jogo. */
              sync?: boolean;
              concurrency?: {{Plain(typeof(ActionConcurrency), false)}};
              description?: string;
              run?(ctx: Ctx, args: Record<string, any>): unknown;
              /** Nome do cérebro. */
              brain?: string;
              profile?: string;
              everyMs?: number;
              wakeOn?: EventType | EventType[];
              maxCallsPerMinute?: number;
              startEnabled?: boolean;
              dryRun?: boolean;
              system?: string | ((ctx: Ctx) => string);
              /** Formato da decisão: { acao: ["atacar", "fugir"], alvo: "string?: id" }. Sem ele, a IA responde em texto. */
              decision?: Record<string, any>;
              reflection?: Input<{{Plain(typeof(ReflectionOptions), false)}}>;
              perceive?(ctx: Ctx, p: Perception, cycle: {{Plain(typeof(BrainCycle), false)}}): unknown;
              act?(ctx: Ctx, decision: any, cycle: BrainCycle): unknown;
              shouldThink?(ctx: Ctx, cycle: BrainCycle): boolean;
              shouldWake?(ctx: Ctx, e: GameEvent): boolean;
              fallback?(ctx: Ctx, cycle: BrainCycle, error: string | null): any;
              tools?(ctx: Ctx): GameToolset;
              describeForReflection?(ctx: Ctx): string;
              onReflectionSaid?(ctx: Ctx, speech: {{Plain(typeof(ReflectionSpeech), false)}}): unknown;
              /** Nome do reflexo. */
              reflex?: string;
              tickMs?: number;
              task?: string;
              configure?(ctx: Ctx, r: ReflexBuilder): unknown;
            }

            /** Declara um componente (só ajuda o editor). */
            declare function component(c: Component): Component;
            /** Ação de evento. */
            declare function event(type: EventType | EventType[], handle: (ctx: Ctx, e: GameEvent) => unknown): Component;
            /** Ação com nome. */
            declare function action(name: string, run: (ctx: Ctx, args: Record<string, any>) => unknown, options?: Component): Component;
            /** Distância entre duas entidades ou posições (infinito se faltar uma). */
            declare function distance(a: EntityState | Vec3 | null | undefined, b: EntityState | Vec3 | null | undefined): number;
            declare const console: Log & { log(...values: unknown[]): void };

            """;
    }
}
