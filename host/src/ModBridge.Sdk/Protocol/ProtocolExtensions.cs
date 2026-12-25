using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Google.Protobuf;
using ModBridge.Sdk;

// Extensões parciais das mensagens geradas (mesmo assembly do código do Grpc.Tools).
// Só ajudam na ergonomia; nada aqui muda o formato no fio.
namespace ModBridge.Protocol.V1;

/// <summary>Posição ou vetor em metros. Ajudantes matemáticos do SDK.</summary>
public sealed partial class Vec3
{
    /// <summary>Cria um vetor.</summary>
    public Vec3(double x, double y, double z)
        : this()
    {
        X = x;
        Y = y;
        Z = z;
    }

    /// <summary>Vetor nulo (0, 0, 0). Sempre uma instância nova (mensagens são mutáveis).</summary>
    public static Vec3 Zero => new(0, 0, 0);

    /// <summary>Comprimento do vetor.</summary>
    [JsonIgnore]
    public double Length => Math.Sqrt(LengthSquared);

    /// <summary>Comprimento ao quadrado.</summary>
    [JsonIgnore]
    public double LengthSquared => (X * X) + (Y * Y) + (Z * Z);

    /// <summary>Distância até outro ponto (infinito se <paramref name="other"/> for nulo).</summary>
    public double DistanceTo(Vec3? other) =>
        other is null ? double.PositiveInfinity : Math.Sqrt(DistanceSquaredTo(other));

    /// <summary>Distância ao quadrado até outro ponto.</summary>
    public double DistanceSquaredTo(Vec3 other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var dx = X - other.X;
        var dy = Y - other.Y;
        var dz = Z - other.Z;
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    /// <summary>Vetor unitário na mesma direção (zero se o comprimento for zero).</summary>
    public Vec3 Normalized()
    {
        var len = Length;
        return len < 1e-12 ? Zero : new Vec3(X / len, Y / len, Z / len);
    }

    /// <summary>Cópia com componentes trocados.</summary>
    public Vec3 With(double? x = null, double? y = null, double? z = null) =>
        new(x ?? X, y ?? Y, z ?? Z);

    /// <summary>Texto curto, ex.: <c>(1.0, 64.0, -3.5)</c>.</summary>
    public string Format(int decimals = 1)
    {
        var f = "F" + Math.Clamp(decimals, 0, 6).ToString(CultureInfo.InvariantCulture);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"({X.ToString(f, CultureInfo.InvariantCulture)}, {Y.ToString(f, CultureInfo.InvariantCulture)}, {Z.ToString(f, CultureInfo.InvariantCulture)})");
    }

    /// <summary>Desconstrói em (x, y, z).</summary>
    public void Deconstruct(out double x, out double y, out double z)
    {
        x = X;
        y = Y;
        z = Z;
    }

    /// <summary>Distância entre dois pontos.</summary>
    public static double Distance(Vec3 a, Vec3 b) => a.DistanceTo(b);

    /// <summary>Interpolação linear: <c>a + (b - a) * t</c>.</summary>
    public static Vec3 Lerp(Vec3 a, Vec3 b, double t)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return new Vec3(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t), a.Z + ((b.Z - a.Z) * t));
    }

    /// <summary>Soma.</summary>
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>Subtração.</summary>
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    /// <summary>Negação.</summary>
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);

    /// <summary>Escala.</summary>
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>Escala.</summary>
    public static Vec3 operator *(double s, Vec3 a) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>Divisão por escalar.</summary>
    public static Vec3 operator /(Vec3 a, double s) => new(a.X / s, a.Y / s, a.Z / s);
}

/// <summary>Orientação em graus. Ajudantes do SDK.</summary>
public sealed partial class Rotation
{
    /// <summary>Cria uma rotação (graus, convenção do jogo).</summary>
    public Rotation(float yaw, float pitch, float roll = 0)
        : this()
    {
        Yaw = yaw;
        Pitch = pitch;
        Roll = roll;
    }
}

/// <summary>Referência a entidade. Ajudantes do SDK.</summary>
public sealed partial class EntityRef
{
    /// <summary>Verdadeiro quando não aponta para nenhuma entidade.</summary>
    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrEmpty(Id);
}

/// <summary>Estado de entidade. Ajudantes do SDK (distância, marcadores).</summary>
public sealed partial class EntityState
{
    /// <summary>ID estável da entidade (atalho para <c>Ref.Id</c>).</summary>
    [JsonIgnore]
    public string Id => Ref?.Id ?? string.Empty;

    /// <summary>Tem o marcador <paramref name="tag"/>?</summary>
    public bool HasTag(string tag) => Tags.Contains(tag);

    /// <summary>É um jogador (marcador <c>player</c>)?</summary>
    [JsonIgnore]
    public bool IsPlayer => HasTag(EntityTags.Player);

    /// <summary>É o jogador local/principal (marcador <c>local</c>)?</summary>
    [JsonIgnore]
    public bool IsLocal => HasTag(EntityTags.Local);

    /// <summary>É um NPC (marcador <c>npc</c>)?</summary>
    [JsonIgnore]
    public bool IsNpc => HasTag(EntityTags.Npc);

    /// <summary>É um companheiro (marcador <c>companion</c>)?</summary>
    [JsonIgnore]
    public bool IsCompanion => HasTag(EntityTags.Companion);

    /// <summary>É hostil (marcador <c>hostile</c>)?</summary>
    [JsonIgnore]
    public bool IsHostile => HasTag(EntityTags.Hostile);

    /// <summary>Vida em fração de 0 a 1 (0 se <c>max_health</c> for 0).</summary>
    [JsonIgnore]
    public double HealthFraction => MaxHealth > 0 ? Math.Clamp(Health / MaxHealth, 0, 1) : 0;

    /// <summary>
    /// Protocolo 1.6: o companheiro está desligado (a vida chegou a 0 e ele não morreu: <c>pose = "shutdown"</c> ou
    /// <c>extra.powered = false</c>)? Enquanto desligado, qualquer ação dá <see cref="ModBridgeUnavailableException"/>.
    /// </summary>
    [JsonIgnore]
    public bool IsShutDown =>
        string.Equals(Pose, "shutdown", StringComparison.Ordinal)
        || (Extra.TryGetValue("powered", out var powered) && powered.AsBool() == false);

    /// <summary>
    /// Cor do corpo do companheiro (<c>extra.skin</c>): um nome de <see cref="CompanionSkins"/> (<c>vermelho</c>,
    /// <c>grafite</c>...); <c>""</c> = a cor padrão (azul) ou jogo que não informa. Muda com
    /// <see cref="CompanionApi.SetSkinAsync"/> ou o <c>skin</c> de <c>CompanionApi.ExpressAsync</c>.
    /// </summary>
    [JsonIgnore]
    public string Skin =>
        Extra.TryGetValue("skin", out var skin) ? skin.AsString()?.Trim() ?? string.Empty : string.Empty;

    /// <summary>Distância até outra entidade (infinito se faltar posição).</summary>
    public double DistanceTo(EntityState? other) =>
        Position is null || other?.Position is null ? double.PositiveInfinity : Position.DistanceTo(other.Position);

    /// <summary>Distância até um ponto (infinito se faltar posição).</summary>
    public double DistanceTo(Vec3? point) =>
        Position is null || point is null ? double.PositiveInfinity : Position.DistanceTo(point);

    /// <summary>Descrição curta para logs.</summary>
    public string Describe()
    {
        var name = string.IsNullOrEmpty(Name) ? Type : Name;
        return $"{name} [{Type}] #{Id} @ {Position?.Format() ?? "?"}";
    }

    /// <summary>
    /// Protocolo 1.2: a entidade tem o parâmetro ajustável <paramref name="name"/> (<c>EntityState.parameters</c>)?
    /// </summary>
    public bool HasParameter(string name) => !string.IsNullOrEmpty(name) && Parameters.ContainsKey(name);

    /// <summary>Valor cru de um parâmetro ajustável, ou nulo se a entidade não tem esse parâmetro.</summary>
    public Value? GetParameterValue(string name) =>
        !string.IsNullOrEmpty(name) && Parameters.TryGetValue(name, out var value) ? value : null;

    /// <summary>
    /// Lê um parâmetro ajustável convertido para <typeparamref name="T"/> (<c>bool</c>, <c>int</c>, <c>long</c>,
    /// <c>float</c>, <c>double</c>, <c>string</c>, <see cref="Vec3"/>, enum, <c>object</c> ou <see cref="Value"/>; aceita as
    /// versões anuláveis). Ausente ou não conversível = <paramref name="defaultValue"/>.
    /// <code>var afk = player.GetParameter("AFK", false);</code>
    /// </summary>
    public T GetParameter<T>(string name, T defaultValue = default!) =>
        TryGetParameter<T>(name, out var value) ? value : defaultValue;

    /// <summary>Tenta ler um parâmetro ajustável convertido para <typeparamref name="T"/> (ver <see cref="GetParameter{T}"/>).</summary>
    public bool TryGetParameter<T>(string name, [MaybeNullWhen(false)] out T value)
    {
        var raw = GetParameterValue(name);
        if (raw is null)
        {
            value = default;
            return false;
        }

        return raw.TryAs(out value);
    }

    /// <summary>
    /// Parâmetros ajustáveis como objetos .NET simples (<c>bool</c>, <c>long</c>, <c>double</c>, <c>string</c>,
    /// <see cref="Vec3"/>...), em cópia própria. Para o mapa cru use <see cref="Parameters"/>.
    /// </summary>
    public IReadOnlyDictionary<string, object?> GetParameters()
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in Parameters)
        {
            result[kv.Key] = kv.Value?.ToObject();
        }

        return result;
    }
}

/// <summary>Valor dinâmico (<c>extra</c>/<c>data</c>). Conversões do SDK.</summary>
public sealed partial class Value
{
    /// <summary>Converte um objeto .NET em <see cref="Value"/>.</summary>
    public static Value From(object? value)
    {
        switch (value)
        {
            case null:
                return new Value();
            case Value v:
                return v;
            case bool b:
                return new Value { BoolValue = b };
            case string s:
                return new Value { StringValue = s };
            case byte or sbyte or short or ushort or int or uint or long:
                return new Value { IntValue = Convert.ToInt64(value, CultureInfo.InvariantCulture) };
            case ulong ul:
                return new Value { IntValue = unchecked((long)ul) };
            case float or double or decimal:
                return new Value { DoubleValue = Convert.ToDouble(value, CultureInfo.InvariantCulture) };
            case byte[] bytes:
                return new Value { BytesValue = ByteString.CopyFrom(bytes) };
            case ByteString bs:
                return new Value { BytesValue = bs };
            case Vec3 vec:
                return new Value { Vec3Value = vec };
            case Enum e:
                return new Value { StringValue = e.ToString() };
            case IEnumerable<KeyValuePair<string, object?>> dict:
            {
                var map = new ValueMap();
                foreach (var kv in dict)
                {
                    map.Fields[kv.Key] = From(kv.Value);
                }

                return new Value { MapValue = map };
            }

            case IDictionary legacyDict:
            {
                var map = new ValueMap();
                foreach (DictionaryEntry entry in legacyDict)
                {
                    map.Fields[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] =
                        From(entry.Value);
                }

                return new Value { MapValue = map };
            }

            case IEnumerable items:
            {
                var list = new ValueList();
                foreach (var item in items)
                {
                    list.Values.Add(From(item));
                }

                return new Value { ListValue = list };
            }

            default:
                return new Value { StringValue = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty };
        }
    }

    /// <summary>Converte para um objeto .NET simples (bool, long, double, string, byte[], Vec3, listas e dicionários).</summary>
    public object? ToObject() => KindCase switch
    {
        KindOneofCase.BoolValue => BoolValue,
        KindOneofCase.IntValue => IntValue,
        KindOneofCase.DoubleValue => DoubleValue,
        KindOneofCase.StringValue => StringValue,
        KindOneofCase.BytesValue => BytesValue.ToByteArray(),
        KindOneofCase.Vec3Value => Vec3Value,
        KindOneofCase.ListValue => ListValue.Values.Select(v => v.ToObject()).ToList(),
        KindOneofCase.MapValue => ListToDictionary(MapValue),
        _ => null,
    };

    /// <summary>Texto (converte números/bools; nulo se vazio ou composto).</summary>
    public string? AsString() => KindCase switch
    {
        KindOneofCase.StringValue => StringValue,
        KindOneofCase.BoolValue => BoolValue ? "true" : "false",
        KindOneofCase.IntValue => IntValue.ToString(CultureInfo.InvariantCulture),
        KindOneofCase.DoubleValue => DoubleValue.ToString(CultureInfo.InvariantCulture),
        KindOneofCase.Vec3Value => Vec3Value.Format(3),
        _ => null,
    };

    /// <summary>Número real (converte inteiro e texto; nulo se não for número).</summary>
    public double? AsDouble() => KindCase switch
    {
        KindOneofCase.DoubleValue => DoubleValue,
        KindOneofCase.IntValue => IntValue,
        KindOneofCase.BoolValue => BoolValue ? 1 : 0,
        KindOneofCase.StringValue when double.TryParse(StringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    /// <summary>Inteiro (converte real e texto; nulo se não for número).</summary>
    public long? AsLong() => KindCase switch
    {
        KindOneofCase.IntValue => IntValue,
        KindOneofCase.DoubleValue => (long)Math.Round(DoubleValue),
        KindOneofCase.BoolValue => BoolValue ? 1 : 0,
        KindOneofCase.StringValue when long.TryParse(StringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) => l,
        _ => null,
    };

    /// <summary>Booleano (converte inteiro e "true"/"false"; nulo se não der).</summary>
    public bool? AsBool() => KindCase switch
    {
        KindOneofCase.BoolValue => BoolValue,
        KindOneofCase.IntValue => IntValue != 0,
        KindOneofCase.StringValue when bool.TryParse(StringValue, out var b) => b,
        _ => null,
    };

    /// <summary>Vetor (aceita vec3, mapa x/y/z ou lista de 3 números).</summary>
    public Vec3? AsVec3()
    {
        switch (KindCase)
        {
            case KindOneofCase.Vec3Value:
                return Vec3Value;
            case KindOneofCase.MapValue:
            {
                var f = MapValue.Fields;
                if (f.TryGetValue("x", out var x) && f.TryGetValue("y", out var y) && f.TryGetValue("z", out var z))
                {
                    return new Vec3(x.AsDouble() ?? 0, y.AsDouble() ?? 0, z.AsDouble() ?? 0);
                }

                return null;
            }

            case KindOneofCase.ListValue when ListValue.Values.Count == 3:
                return new Vec3(
                    ListValue.Values[0].AsDouble() ?? 0,
                    ListValue.Values[1].AsDouble() ?? 0,
                    ListValue.Values[2].AsDouble() ?? 0);
            default:
                return null;
        }
    }

    /// <summary>
    /// Converte para <typeparamref name="T"/>: <c>bool</c>, <c>int</c>, <c>long</c>, <c>float</c>, <c>double</c>,
    /// <c>string</c>, <see cref="Vec3"/>, enum (por nome ou número), <c>object</c> (<see cref="ToObject"/>) ou
    /// <see cref="Value"/> (o próprio); aceita as versões anuláveis (<c>bool?</c>...). Falso se vazio ou não conversível.
    /// </summary>
    public bool TryAs<T>([MaybeNullWhen(false)] out T result)
    {
        result = default;
        if (KindCase == KindOneofCase.None)
        {
            return false;
        }

        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        object? converted;
        if (target == typeof(Value))
        {
            converted = this;
        }
        else if (target == typeof(bool))
        {
            converted = AsBool();
        }
        else if (target == typeof(long))
        {
            converted = AsLong();
        }
        else if (target == typeof(int))
        {
            var l = AsLong();
            converted = l is null ? null : (object)(int)Math.Clamp(l.Value, int.MinValue, int.MaxValue);
        }
        else if (target == typeof(double))
        {
            converted = AsDouble();
        }
        else if (target == typeof(float))
        {
            var d = AsDouble();
            converted = d is null ? null : (object)(float)d.Value;
        }
        else if (target == typeof(string))
        {
            converted = AsString();
        }
        else if (target == typeof(Vec3))
        {
            converted = AsVec3();
        }
        else if (target.IsEnum)
        {
            converted = null;
            if (KindCase == KindOneofCase.IntValue)
            {
                converted = Enum.ToObject(target, IntValue);
            }
            else if (KindCase == KindOneofCase.StringValue
                     && Enum.TryParse(target, StringValue, ignoreCase: true, out var parsed))
            {
                converted = parsed;
            }
        }
        else
        {
            converted = ToObject();
            if (converted is not T)
            {
                return false;
            }
        }

        if (converted is null)
        {
            return false;
        }

        result = (T)converted;
        return true;
    }

    /// <summary>Converte para <typeparamref name="T"/> (ver <see cref="TryAs{T}"/>); <paramref name="defaultValue"/> se não der.</summary>
    public T As<T>(T defaultValue = default!) => TryAs<T>(out var result) ? result : defaultValue;

    /// <summary>Lista de textos (aceita lista ou um único texto).</summary>
    public IReadOnlyList<string> AsStringList()
    {
        if (KindCase == KindOneofCase.ListValue)
        {
            return ListValue.Values.Select(v => v.AsString()).Where(s => s is not null).Select(s => s!).ToList();
        }

        var single = AsString();
        return single is null ? Array.Empty<string>() : new[] { single };
    }

    /// <summary>Texto legível para logs.</summary>
    public string Describe()
    {
        switch (KindCase)
        {
            case KindOneofCase.StringValue:
                return StringValue;
            case KindOneofCase.ListValue:
                return "[" + string.Join(", ", ListValue.Values.Select(v => v.Describe())) + "]";
            case KindOneofCase.MapValue:
            {
                var sb = new StringBuilder("{");
                var first = true;
                foreach (var kv in MapValue.Fields)
                {
                    if (!first)
                    {
                        sb.Append(", ");
                    }

                    first = false;
                    sb.Append(kv.Key).Append('=').Append(kv.Value.Describe());
                }

                return sb.Append('}').ToString();
            }

            case KindOneofCase.BytesValue:
                return $"<{BytesValue.Length} bytes>";
            case KindOneofCase.None:
                return "null";
            default:
                return AsString() ?? string.Empty;
        }
    }

    private static Dictionary<string, object?> ListToDictionary(ValueMap map)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in map.Fields)
        {
            dict[kv.Key] = kv.Value.ToObject();
        }

        return dict;
    }
}
