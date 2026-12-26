using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Lang;

/// <summary>
/// Como os valores do SDK atravessam para os scripts: <c>camelCase</c>, durações em ms, datas em ms desde 1970, enums como
/// texto, inteiros grandes demais para o JavaScript como texto, mensagens do protocolo como objetos simples e tipos com
/// funções como referências (<c>{"$h": número, "$t": tipo}</c>).
/// </summary>
internal static class LangJson
{
    /// <summary>Maior inteiro que o JavaScript guarda sem perder dígitos.</summary>
    private const long MaxSafe = (1L << 53) - 1;

    /// <summary>Opções de um projeto; <paramref name="objects"/> guarda os objetos entregues aos scripts.</summary>
    public static JsonSerializerOptions Create(LangObjects objects)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            MaxDepth = 64,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { objects.GuardPaths } },
        };
        options.Converters.Add(new ObjectReferences(objects));
        options.Converters.Add(new Messages(objects));
        options.Converters.Add(new Plain());
        options.Converters.Add(new Events());
        options.Converters.Add(new Args());
        options.Converters.Add(new Sense());
        options.Converters.Add(new Duration());
        options.Converters.Add(new Date());
        options.Converters.Add(new Long());
        options.Converters.Add(new UnsignedLong());
        options.Converters.Add(new Bytes());
        options.Converters.Add(new Text<Exception>(e => e.Message));
        options.Converters.Add(new Text<Type>(t => t.Name));
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    /// <summary>Atalhos de uma entidade, além do <c>id</c>: vêm dos marcadores dela.</summary>
    internal static readonly (string Name, string Doc, string Tag)[] EntityFlags =
    [
        ("isPlayer", "É um jogador?", EntityTags.Player), ("isLocal", "É o jogador deste computador?", EntityTags.Local),
        ("isNpc", "É um NPC?", EntityTags.Npc), ("isCompanion", "É um companheiro?", EntityTags.Companion), ("isHostile", "É hostil?", EntityTags.Hostile),
    ];

    private static void WriteLong(Utf8JsonWriter w, long v)
    {
        if (v is > MaxSafe or < -MaxSafe)
        {
            w.WriteStringValue(v.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            w.WriteNumberValue(v);
        }
    }

    private static void WriteUnsigned(Utf8JsonWriter w, ulong v)
    {
        if (v > MaxSafe)
        {
            w.WriteStringValue(v.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            w.WriteNumberValue(v);
        }
    }

    private static void WriteDouble(Utf8JsonWriter w, double v)
    {
        if (double.IsFinite(v))
        {
            w.WriteNumberValue(v);
        }
        else
        {
            w.WriteNullValue();
        }
    }

    // ------------------------------------------------------------------ protocolo

    public static void WriteMessage(Utf8JsonWriter w, IMessage message)
    {
        if (message is Value value)
        {
            WriteDynamic(w, value);
            return;
        }

        w.WriteStartObject();
        if (message is EntityState entity)
        {
            w.WriteString("id", entity.Id);
            foreach (var (name, _, tag) in EntityFlags)
            {
                w.WriteBoolean(name, entity.HasTag(tag));
            }
        }

        foreach (var field in message.Descriptor.Fields.InDeclarationOrder())
        {
            w.WritePropertyName(field.JsonName);
            var v = field.Accessor.GetValue(message);
            if (field.HasPresence && !field.Accessor.HasValue(message))
            {
                w.WriteNullValue();
            }
            else if (field.IsMap)
            {
                w.WriteStartObject();
                foreach (DictionaryEntry e in (IDictionary)v)
                {
                    w.WritePropertyName(Convert.ToString(e.Key, CultureInfo.InvariantCulture)!);
                    WriteField(w, e.Value);
                }

                w.WriteEndObject();
            }
            else if (field.IsRepeated)
            {
                w.WriteStartArray();
                foreach (var item in (IEnumerable)v)
                {
                    WriteField(w, item);
                }

                w.WriteEndArray();
            }
            else
            {
                WriteField(w, v);
            }
        }

        w.WriteEndObject();
    }

    private static void WriteField(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null: w.WriteNullValue(); break;
            case IMessage m: WriteMessage(w, m); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case int i: w.WriteNumberValue(i); break;
            case uint u: w.WriteNumberValue(u); break;
            case long l: WriteLong(w, l); break;
            case ulong ul: WriteUnsigned(w, ul); break;
            case float f: WriteDouble(w, f); break;
            case double d: WriteDouble(w, d); break;
            case ByteString bytes: w.WriteBase64StringValue(bytes.Span); break;
            case Enum e: w.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(e.ToString())); break;
            default: throw new JsonException($"campo de tipo desconhecido: {v.GetType().Name}");
        }
    }

    private static void WriteDynamic(Utf8JsonWriter w, Value value)
    {
        switch (value.KindCase)
        {
            case Value.KindOneofCase.BoolValue: w.WriteBooleanValue(value.BoolValue); break;
            case Value.KindOneofCase.IntValue: WriteLong(w, value.IntValue); break;
            case Value.KindOneofCase.DoubleValue: WriteDouble(w, value.DoubleValue); break;
            case Value.KindOneofCase.StringValue: w.WriteStringValue(value.StringValue); break;
            case Value.KindOneofCase.BytesValue: w.WriteBase64StringValue(value.BytesValue.Span); break;
            case Value.KindOneofCase.Vec3Value: WriteMessage(w, value.Vec3Value); break;
            case Value.KindOneofCase.ListValue:
                w.WriteStartArray();
                foreach (var item in value.ListValue.Values)
                {
                    WriteDynamic(w, item);
                }

                w.WriteEndArray();
                break;
            case Value.KindOneofCase.MapValue:
                w.WriteStartObject();
                foreach (var (key, item) in value.MapValue.Fields)
                {
                    w.WritePropertyName(key);
                    WriteDynamic(w, item);
                }

                w.WriteEndObject();
                break;
            default: w.WriteNullValue(); break;
        }
    }

    public static IMessage ReadMessage(JsonElement json, MessageDescriptor type)
    {
        if (type == Value.Descriptor)
        {
            return ReadDynamic(json);
        }

        var message = (IMessage)Activator.CreateInstance(type.ClrType)!;
        if (IsEmpty(json))
        {
            return message;
        }

        if (json.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"esperava um objeto {type.Name}, veio {Describe(json)}");
        }

        foreach (var p in json.EnumerateObject())
        {
            if (type == EntityState.Descriptor && (p.Name == "id" || EntityFlags.Any(f => f.Name == p.Name)))
            {
                continue; // atalhos: saem de ref e de tags
            }

            var field = type.Fields.InDeclarationOrder().FirstOrDefault(f => string.Equals(f.JsonName, p.Name, StringComparison.OrdinalIgnoreCase) || f.Name == p.Name)
                ?? throw new JsonException($"{type.Name} não tem o campo \"{p.Name}\"; tem: {string.Join(", ", type.Fields.InDeclarationOrder().Select(f => f.JsonName))}");
            if (p.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (field.IsMap)
            {
                var map = (IDictionary)field.Accessor.GetValue(message);
                var (key, item) = (field.MessageType.FindFieldByNumber(1), field.MessageType.FindFieldByNumber(2));
                foreach (var e in IsEmpty(p.Value) ? default : p.Value.EnumerateObject())
                {
                    map[ReadKey(e.Name, key)] = ReadField(e.Value, item);
                }
            }
            else if (field.IsRepeated)
            {
                var list = (IList)field.Accessor.GetValue(message);
                foreach (var e in IsEmpty(p.Value) ? default : p.Value.EnumerateArray())
                {
                    list.Add(ReadField(e, field));
                }
            }
            else
            {
                field.Accessor.SetValue(message, ReadField(p.Value, field));
            }
        }

        return message;
    }

    private static object ReadKey(string key, FieldDescriptor field) => field.FieldType switch
    {
        FieldType.String => key,
        FieldType.Bool => bool.Parse(key),
        FieldType.Int32 or FieldType.SInt32 or FieldType.SFixed32 => int.Parse(key, CultureInfo.InvariantCulture),
        FieldType.UInt32 or FieldType.Fixed32 => uint.Parse(key, CultureInfo.InvariantCulture),
        FieldType.UInt64 or FieldType.Fixed64 => ulong.Parse(key, CultureInfo.InvariantCulture),
        _ => long.Parse(key, CultureInfo.InvariantCulture),
    };

    private static object ReadField(JsonElement json, FieldDescriptor field)
    {
        try
        {
            return field.FieldType switch
            {
                FieldType.Message or FieldType.Group => ReadMessage(json, field.MessageType),
                FieldType.String => json.GetString()!,
                FieldType.Bool => json.GetBoolean(),
                FieldType.Bytes => ByteString.CopyFrom(json.GetBytesFromBase64()),
                FieldType.Enum => json.ValueKind == JsonValueKind.Number
                    ? Enum.ToObject(field.EnumType.ClrType, json.GetInt32())
                    : Enum.Parse(field.EnumType.ClrType, json.GetString()!, ignoreCase: true),
                FieldType.Double => Number(json),
                FieldType.Float => (float)Number(json),
                FieldType.Int32 or FieldType.SInt32 or FieldType.SFixed32 => checked((int)Integer(json)),
                FieldType.UInt32 or FieldType.Fixed32 => checked((uint)Integer(json)),
                FieldType.UInt64 or FieldType.Fixed64 => checked((ulong)Integer(json)),
                _ => checked((long)Integer(json)),
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            throw new JsonException($"valor inválido em \"{field.JsonName}\": {json.GetRawText()}", ex);
        }
    }

    private static double Number(JsonElement json) =>
        json.ValueKind == JsonValueKind.String ? double.Parse(json.GetString()!, CultureInfo.InvariantCulture) : json.GetDouble();

    /// <summary>Inteiro; aceita <c>3.0</c>, que é como o Lua escreve o resultado de uma divisão.</summary>
    private static decimal Integer(JsonElement json)
    {
        var n = json.ValueKind == JsonValueKind.String ? decimal.Parse(json.GetString()!, CultureInfo.InvariantCulture) : json.GetDecimal();
        return n == decimal.Truncate(n) ? n : throw new FormatException("precisa ser inteiro");
    }

    /// <summary>Valor livre do protocolo. Um objeto só com <c>x</c>, <c>y</c> e <c>z</c> numéricos é uma posição.</summary>
    public static Value ReadDynamic(JsonElement json)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.Object:
                if (IsVector(json))
                {
                    return new Value { Vec3Value = (Vec3)ReadMessage(json, Vec3.Descriptor) };
                }

                var map = new ValueMap();
                foreach (var p in json.EnumerateObject())
                {
                    map.Fields[p.Name] = ReadDynamic(p.Value);
                }

                return new Value { MapValue = map };
            case JsonValueKind.Array:
                var list = new ValueList();
                foreach (var item in json.EnumerateArray())
                {
                    list.Values.Add(ReadDynamic(item));
                }

                return new Value { ListValue = list };
            default:
                return Value.From(ToPlain(json));
        }
    }

    private static bool IsVector(JsonElement json)
    {
        var n = 0;
        foreach (var p in json.EnumerateObject())
        {
            if (p.Name is not ("x" or "y" or "z") || p.Value.ValueKind != JsonValueKind.Number)
            {
                return false;
            }

            n++;
        }

        return n == 3;
    }

    /// <summary>JSON → bool, long, double, string, lista e dicionário do .NET.</summary>
    public static object? ToPlain(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => json.GetString(),
        JsonValueKind.Number => json.TryGetInt64(out var l) ? l : json.GetDouble(),
        JsonValueKind.Array => json.EnumerateArray().Select(ToPlain).ToList(),
        JsonValueKind.Object => json.EnumerateObject().ToDictionary(p => p.Name, p => ToPlain(p.Value), StringComparer.Ordinal),
        _ => null,
    };

    /// <summary><c>{}</c> ou <c>[]</c>: a tabela vazia do Lua não diz se é lista ou objeto.</summary>
    public static bool IsEmpty(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => true,
        JsonValueKind.Array => json.GetArrayLength() == 0,
        JsonValueKind.Object => !json.EnumerateObject().Any(),
        _ => false,
    };

    /// <summary>Nome do tipo de um valor, para as mensagens de erro.</summary>
    public static string Describe(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "nada",
        JsonValueKind.True or JsonValueKind.False => "verdadeiro/falso",
        JsonValueKind.Number => "um número",
        JsonValueKind.String => "um texto",
        JsonValueKind.Array => "uma lista",
        _ => "um objeto",
    };

    // ------------------------------------------------------------------ conversores

    private sealed class ObjectReferences(LangObjects objects) : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => !type.IsValueType && (ApiMap.HasFunctions(type) || ApiMap.Shared.Types.ContainsKey(type));

        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(Reference<>).MakeGenericType(type), objects)!;
    }

    private sealed class Reference<T>(LangObjects objects) : JsonConverter<T>
        where T : class
    {
        public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var json = JsonElement.ParseValue(ref reader);
            if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("$h", out var h) && objects.Get(h.GetInt64()) is T found)
            {
                return found;
            }

            throw new JsonException($"esperava um {typeof(T).Name.TrimStart('I')} do ModBridge, veio {Describe(json)}");
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            var (id, type) = objects.Add(value);
            writer.WriteStartObject();
            writer.WriteNumber("$h", id);
            writer.WriteString("$t", type);
            writer.WriteEndObject();
        }
    }

    private sealed class Messages(LangObjects objects) : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => typeof(IMessage).IsAssignableFrom(type) && !type.IsInterface;

        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(Message<>).MakeGenericType(type), objects)!;
    }

    private sealed class Message<T>(LangObjects objects) : JsonConverter<T>
        where T : IMessage, new()
    {
        public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var message = (T)ReadMessage(JsonElement.ParseValue(ref reader), new T().Descriptor);
            objects.CheckPaths(message);
            return message;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            objects.IssuePaths(value);
            WriteMessage(writer, value);
        }
    }

    /// <summary><c>object</c>: valores simples do .NET, em vez de <see cref="JsonElement"/>.</summary>
    private sealed class Plain : JsonConverter<object>
    {
        public override object? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => ToPlain(JsonElement.ParseValue(ref reader));

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
        {
            if (value.GetType() == typeof(object))
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
                return;
            }

            JsonSerializer.Serialize(writer, value, value.GetType(), options);
        }
    }

    private sealed class Events : JsonConverter<GameEvent>
    {
        public override GameEvent? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var json = JsonElement.ParseValue(ref reader);
            var raw = new Event { Type = Text("type"), Session = Text("session") };
            if (json.TryGetProperty("timestampMs", out var at) && at.ValueKind == JsonValueKind.Number)
            {
                raw.TimestampMs = at.GetInt64();
            }

            foreach (var (name, field) in new[] { ("source", 4), ("target", 5), ("entity", 10), ("perception", 11) })
            {
                if (json.TryGetProperty(name, out var part) && part.ValueKind == JsonValueKind.Object)
                {
                    var f = Event.Descriptor.FindFieldByNumber(field);
                    f.Accessor.SetValue(raw, ReadMessage(part, f.MessageType));
                }
            }

            if (json.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in data.EnumerateObject())
                {
                    raw.Data[p.Name] = ReadDynamic(p.Value);
                }
            }

            return new GameEvent(raw);

            string Text(string name) => json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;
        }

        public override void Write(Utf8JsonWriter w, GameEvent e, JsonSerializerOptions options)
        {
            w.WriteStartObject();
            w.WriteString("type", e.Type);
            w.WriteString("session", e.Session);
            w.WriteNumber("timestampMs", e.TimestampMs);
            w.WriteString("sourceId", e.SourceId);
            w.WriteString("targetId", e.TargetId);
            foreach (var (name, part) in new (string, IMessage?)[] { ("source", e.Source), ("target", e.Target), ("entity", e.Entity), ("perception", e.Perception) })
            {
                w.WritePropertyName(name);
                WriteField(w, part);
            }

            w.WriteStartObject("data");
            foreach (var (key, value) in e.Data)
            {
                w.WritePropertyName(key);
                WriteDynamic(w, value);
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }
    }

    private sealed class Args : JsonConverter<ActionArgs>
    {
        public override ActionArgs? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var json = JsonElement.ParseValue(ref reader);
            return IsEmpty(json) ? ActionArgs.Empty : ActionArgs.FromJson(json.GetRawText());
        }

        public override void Write(Utf8JsonWriter writer, ActionArgs value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (var (key, item) in (IEnumerable<KeyValuePair<string, object?>>)value)
            {
                writer.WritePropertyName(key);
                JsonSerializer.Serialize(writer, item, options);
            }

            writer.WriteEndObject();
        }
    }

    private sealed class Sense : JsonConverter<LangSense>
    {
        public override LangSense? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new(JsonElement.ParseValue(ref reader));

        public override void Write(Utf8JsonWriter writer, LangSense value, JsonSerializerOptions options) => value.Json.WriteTo(writer);
    }

    private sealed class Duration : JsonConverter<TimeSpan>
    {
        public override TimeSpan Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number
                ? TimeSpan.FromMilliseconds(reader.GetDouble())
                : throw new JsonException("a duração é um número de milissegundos");

        public override void Write(Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options) => writer.WriteNumberValue(value.TotalMilliseconds);
    }

    private sealed class Date : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)reader.GetDouble())
                : throw new JsonException("a data é um número de milissegundos desde 1970");

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteNumberValue(value.ToUnixTimeMilliseconds());
    }

    private sealed class Long : JsonConverter<long>
    {
        public override long Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => (long)Integer(JsonElement.ParseValue(ref reader));

        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) => WriteLong(writer, value);
    }

    private sealed class UnsignedLong : JsonConverter<ulong>
    {
        public override ulong Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => (ulong)Integer(JsonElement.ParseValue(ref reader));

        public override void Write(Utf8JsonWriter writer, ulong value, JsonSerializerOptions options) => WriteUnsigned(writer, value);
    }

    private sealed class Bytes : JsonConverter<ByteString>
    {
        public override ByteString? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => ByteString.CopyFrom(reader.GetBytesFromBase64());

        public override void Write(Utf8JsonWriter writer, ByteString value, JsonSerializerOptions options) => writer.WriteBase64StringValue(value.Span);
    }

    /// <summary>Tipos do .NET que só fazem sentido como texto.</summary>
    private sealed class Text<T>(Func<T, string> write) : JsonConverter<T>
        where T : class
    {
        public override bool CanConvert(Type type) => typeof(T).IsAssignableFrom(type);

        public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new JsonException($"{typeof(T).Name} não vem do script");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(write(value));
    }
}

/// <summary>Objetos do SDK entregues aos scripts de uma versão. Cada entrega conta uma vez, e cada soltura desconta.</summary>
internal sealed class LangObjects
{
    private readonly object _lock = new();
    private readonly Dictionary<object, long> _ids = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<long, Entry> _entries = [];
    private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(long Id, long At)> _released = [];
    private long _next;

    /// <summary>
    /// Sorteado por versão e posto no nome dos tipos: um dado de fora (um evento, a mensagem de um amigo) que imite uma
    /// referência não vira objeto no script.
    /// </summary>
    private readonly string _secret = "#" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));

    /// <summary>Nome do tipo nas referências desta versão.</summary>
    public string Mark(string type) => type + _secret;

    [ThreadStatic]
    private static bool t_used;

    /// <summary>Quantos objetos os scripts seguram.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>A escrita que acabou de rodar nesta linha de execução entregou algum objeto?</summary>
    public static bool TakeUsed()
    {
        var used = t_used;
        t_used = false;
        return used;
    }

    public (long Id, string Type) Add(object value)
    {
        t_used = true;
        lock (_lock)
        {
            if (_ids.TryGetValue(value, out var id))
            {
                var entry = _entries[id];
                entry.Count++;
                return (id, Mark(entry.Type.Name));
            }

            var type = ApiMap.Shared.Find(value.GetType()) ?? throw new JsonException($"{value.GetType().Name} não atravessa para o script");
            id = ++_next;
            _ids[value] = id;
            _entries[id] = new Entry(value, type) { Count = 1 };
            return (id, Mark(type.Name));
        }
    }

    public object? Get(long id)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(id, out var entry) ? entry.Value : null;
        }
    }

    public (object Value, ApiType Type) Find(long id)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(id, out var entry) ? (entry.Value, entry.Type) : throw new InvalidOperationException("esse objeto não existe mais");
        }
    }

    /// <summary>
    /// Desconta uma entrega. Só vale daqui a pouco: o script pode soltar um objeto que acabou de passar numa chamada que
    /// ainda nem foi lida.
    /// </summary>
    public void Release(long id)
    {
        lock (_lock)
        {
            _released.Enqueue((id, Environment.TickCount64));
            while (_released.TryPeek(out var old) && Environment.TickCount64 - old.At >= ReleaseDelayMs)
            {
                _released.Dequeue();
                Drop(old.Id);
            }
        }
    }

    /// <summary>Espera antes de soltar um objeto (os testes diminuem).</summary>
    internal long ReleaseDelayMs { get; set; } = 10_000;

    private void Drop(long id)
    {
        if (_entries.TryGetValue(id, out var entry) && --entry.Count == 0)
        {
            _entries.Remove(id);
            _ids.Remove(entry.Value);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _ids.Clear();
            _paths.Clear();
            _released.Clear();
        }
    }

    /// <summary>
    /// Script não escolhe arquivo do disco: num campo de caminho, só volta um valor que o próprio ModBridge entregou.
    /// </summary>
    public void GuardPaths(JsonTypeInfo type)
    {
        foreach (var p in type.Properties)
        {
            // No conversor, e não no Set: vale também para o que entra pelo construtor.
            if (p.PropertyType == typeof(string) && IsPath(p.Name))
            {
                p.CustomConverter = new PathText(this, p.Name);
            }
        }
    }

    /// <summary>Recusa um caminho que o ModBridge não entregou a este projeto.</summary>
    public void CheckPath(string name, string? path)
    {
        if (string.IsNullOrEmpty(path) || !IsPath(name))
        {
            return;
        }

        lock (_lock)
        {
            if (!_paths.Contains(path))
            {
                throw new JsonException($"\"{name}\": scripts em Lua e JavaScript não escolhem arquivos do disco");
            }
        }
    }

    /// <summary>Confere os caminhos de uma mensagem do protocolo que veio do script.</summary>
    public void CheckPaths(IMessage message) => VisitPaths(message, CheckPath);

    /// <summary>Anota os caminhos de uma mensagem que vai para o script.</summary>
    public void IssuePaths(IMessage message) => VisitPaths(message, (_, path) => Issue(path));

    private void Issue(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            lock (_lock)
            {
                _paths.Add(path);
            }
        }
    }

    private static void VisitPaths(IMessage message, Action<string, string?> visit)
    {
        foreach (var field in message.Descriptor.Fields.InDeclarationOrder())
        {
            var isPath = field.FieldType == FieldType.String && IsPath(field.Name);
            if (!isPath && field.FieldType != FieldType.Message)
            {
                continue;
            }

            var value = field.Accessor.GetValue(message);
            var items = field.IsMap ? ((IDictionary)value).Values : field.IsRepeated ? (IEnumerable)value : new[] { value };
            foreach (var item in items)
            {
                if (item is IMessage inner)
                {
                    VisitPaths(inner, visit);
                }
                else if (isPath && item is string path)
                {
                    visit(field.JsonName, path);
                }
            }
        }
    }

    /// <summary>Nome de um campo que leva um caminho (<c>profile</c> não é um).</summary>
    public static bool IsPath(string name) =>
        !name.EndsWith("profile", StringComparison.OrdinalIgnoreCase)
        && (name.EndsWith("path", StringComparison.OrdinalIgnoreCase) || name.EndsWith("directory", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("dir", StringComparison.OrdinalIgnoreCase) || name.EndsWith("folder", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("file", StringComparison.OrdinalIgnoreCase));

    private sealed class PathText(LangObjects objects, string name) : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var path = reader.GetString();
            objects.CheckPath(name, path);
            return path;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            objects.Issue(value);
            writer.WriteStringValue(value);
        }
    }

    private sealed class Entry(object value, ApiType type)
    {
        public object Value { get; } = value;

        public ApiType Type { get; } = type;

        public int Count { get; set; }
    }
}
