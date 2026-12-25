using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ModBridge.Scripting;

/// <summary>
/// Estado de um script que sobrevive ao hot reload. Os valores precisam ser serializáveis em JSON
/// (System.Text.Json): números, textos, bools, listas, dicionários, records simples, <c>Vec3</c>...
/// Na recarga, tudo é serializado e a versão nova lê com <see cref="Get{T}"/> no tipo que quiser — inclusive
/// records definidos no próprio script (a versão nova do record é outro tipo, mas o JSON é o mesmo).
/// Thread-safe.
/// </summary>
public sealed class ScriptState
{
    private readonly object _lock = new();
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> _carried = new(StringComparer.Ordinal);

    // Uma instância de opções (com um resolver próprio) por versão de script: o cache de metadados do
    // System.Text.Json fica preso a ela e morre junto com a versão, sem segurar tipos do script descarregado.
    private readonly JsonSerializerOptions _json;

    /// <summary>Cria um estado vazio.</summary>
    public ScriptState()
    {
        _json = CreateOptions();
    }

    /// <summary>Quantidade de chaves.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _values.Count + _carried.Count;
            }
        }
    }

    /// <summary>Chaves existentes.</summary>
    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (_lock)
            {
                return _values.Keys.Concat(_carried.Keys).Distinct(StringComparer.Ordinal).ToList();
            }
        }
    }

    /// <summary>Recria um estado a partir do JSON produzido por <see cref="ToJson"/>.</summary>
    public static ScriptState FromJson(string? json)
    {
        var state = new ScriptState();
        if (string.IsNullOrWhiteSpace(json))
        {
            return state;
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return state;
        }

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            state._carried[prop.Name] = prop.Value.Clone();
        }

        return state;
    }

    /// <summary>Existe a chave?</summary>
    public bool ContainsKey(string key)
    {
        lock (_lock)
        {
            return _values.ContainsKey(key) || _carried.ContainsKey(key);
        }
    }

    /// <summary>Lê um valor convertido para <typeparamref name="T"/>, ou <paramref name="defaultValue"/>.</summary>
    public T Get<T>(string key, T defaultValue = default!) =>
        TryGet<T>(key, out var value) ? value : defaultValue;

    /// <summary>Tenta ler um valor convertido para <typeparamref name="T"/>.</summary>
    public bool TryGet<T>(string key, [MaybeNullWhen(false)] out T value)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_lock)
        {
            if (_values.TryGetValue(key, out var live))
            {
                if (live is T typed)
                {
                    value = typed;
                    return true;
                }

                if (live is null)
                {
                    value = default;
                    return false;
                }

                try
                {
                    var element = JsonSerializer.SerializeToElement(live, live.GetType(), _json);
                    var converted = element.Deserialize<T>(_json);
                    if (converted is not null)
                    {
                        value = converted;
                        return true;
                    }
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
                {
                }

                value = default;
                return false;
            }

            if (_carried.TryGetValue(key, out var carried))
            {
                try
                {
                    var converted = carried.Deserialize<T>(_json);
                    if (converted is not null)
                    {
                        _values[key] = converted;
                        _carried.Remove(key);
                        value = converted;
                        return true;
                    }
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
                {
                }
            }

            value = default;
            return false;
        }
    }

    /// <summary>
    /// Grava um valor. Tipos que não são primitivos são validados na hora (precisam serializar em JSON).
    /// </summary>
    /// <exception cref="ArgumentException">O valor não é serializável em JSON.</exception>
    public void Set<T>(string key, T value)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (value is not null && !IsTriviallySerializable(value.GetType()))
        {
            try
            {
                lock (_lock)
                {
                    JsonSerializer.SerializeToElement(value, value.GetType(), _json);
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                throw new ArgumentException(
                    $"O valor de '{key}' ({value.GetType().Name}) não é serializável em JSON: {ex.Message}",
                    nameof(value),
                    ex);
            }
        }

        lock (_lock)
        {
            _values[key] = value;
            _carried.Remove(key);
        }
    }

    /// <summary>Lê ou cria um valor.</summary>
    public T GetOrAdd<T>(string key, Func<T> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (TryGet<T>(key, out var existing))
        {
            return existing;
        }

        var created = factory();
        Set(key, created);
        return created;
    }

    /// <summary>Soma <paramref name="delta"/> a um contador inteiro (cria com 0) e devolve o novo valor.</summary>
    public long Increment(string key, long delta = 1)
    {
        lock (_lock)
        {
            var current = TryGet<long>(key, out var v) ? v : 0;
            var next = current + delta;
            _values[key] = next;
            _carried.Remove(key);
            return next;
        }
    }

    /// <summary>Remove uma chave.</summary>
    public bool Remove(string key)
    {
        lock (_lock)
        {
            var a = _values.Remove(key);
            var b = _carried.Remove(key);
            return a || b;
        }
    }

    /// <summary>Remove tudo.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _values.Clear();
            _carried.Clear();
        }
    }

    /// <summary>
    /// Serializa todo o estado num objeto JSON. Valores que não serializam são descartados e listados em
    /// <paramref name="errors"/>.
    /// </summary>
    public string ToJson(ICollection<string>? errors = null)
    {
        var root = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var kv in _carried)
            {
                root[kv.Key] = kv.Value;
            }

            foreach (var kv in _values)
            {
                try
                {
                    root[kv.Key] = kv.Value is null
                        ? JsonSerializer.SerializeToElement<object?>(null, _json)
                        : JsonSerializer.SerializeToElement(kv.Value, kv.Value.GetType(), _json);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
                {
                    errors?.Add($"{kv.Key}: {ex.Message}");
                }
            }
        }

        return JsonSerializer.Serialize(root, _json);
    }

    /// <inheritdoc />
    public override string ToString() => ToJson();

    private static bool IsTriviallySerializable(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
        || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
        || type == typeof(Guid);

    private static JsonSerializerOptions CreateOptions() => new()
    {
        IncludeFields = true,
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals | JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        ReferenceHandler = null,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };
}
