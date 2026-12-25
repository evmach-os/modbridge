using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// Ação de evento: a classe (que implementa <see cref="IEventHandler"/>) recebe os eventos do tipo indicado.
/// Pode haver vários <c>[OnEvent]</c> na mesma classe. Aceita o tipo exato (<c>"companion.interact"</c>),
/// prefixo com curinga (<c>"entity.*"</c>) ou tudo (<c>"*"</c>).
/// <code>
/// [OnEvent("entity.died")]
/// public sealed class ContarMortes : IEventHandler
/// {
///     public Task HandleAsync(ScriptContext ctx, GameEvent e) { ... }
/// }
/// </code>
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class OnEventAttribute : Attribute
{
    /// <summary>Assina um tipo de evento (ou curinga).</summary>
    /// <param name="eventType">Tipo (<c>"companion.interact"</c>), prefixo com curinga (<c>"entity.*"</c>) ou <c>"*"</c>.</param>
    public OnEventAttribute(string eventType)
    {
        EventType = eventType ?? string.Empty;
    }

    /// <summary>Tipo do evento ou curinga.</summary>
    public string EventType { get; }

    /// <summary>Filtro opcional: só eventos cuja origem (<c>source</c>) ou alvo (<c>target</c>) tem este ID.</summary>
    public string? EntityId { get; init; }
}

/// <summary>
/// Trata eventos do jogo. A classe precisa de pelo menos um <see cref="OnEventAttribute"/>, ser pública, concreta e
/// ter construtor público sem parâmetros. O host chama <see cref="HandleAsync"/> um evento de cada vez (fila própria
/// por classe); um erro vai para o log e não derruba nada.
/// </summary>
public interface IEventHandler
{
    /// <summary>Chamado para cada evento que casa com algum <c>[OnEvent]</c> da classe.</summary>
    Task HandleAsync(ScriptContext ctx, GameEvent e);
}

/// <summary>
/// Ação nomeada, chamável por scripts e handlers (<c>ctx.Actions.Run("nome")</c>) e pelo botão "Executar ação"
/// do Studio. A classe implementa <see cref="ISyncAction"/> ou <see cref="IAsyncAction"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ActionAttribute : Attribute
{
    /// <summary>Declara a ação.</summary>
    /// <param name="name">Nome único no projeto (ex.: <c>"patrulhar"</c>).</param>
    public ActionAttribute(string name)
    {
        Name = name ?? string.Empty;
    }

    /// <summary>Nome da ação.</summary>
    public string Name { get; }

    /// <summary>Descrição curta (aparece no Studio).</summary>
    public string? Description { get; init; }

    /// <summary>O que fazer se a ação for chamada enquanto ainda roda (padrão <see cref="ActionConcurrency.Replace"/>).</summary>
    public ActionConcurrency Concurrency { get; init; }
}

/// <summary>Política de concorrência de uma ação chamada enquanto ainda está rodando.</summary>
public enum ActionConcurrency
{
    /// <summary>
    /// Assíncrona: cancela a execução em andamento (token) e começa a nova. Síncrona: espera a anterior terminar
    /// (igual a <see cref="Queue"/>).
    /// </summary>
    Replace = 0,

    /// <summary>Entra na fila: começa quando as anteriores terminarem.</summary>
    Queue = 1,

    /// <summary>Roda junto com as outras execuções (cuidado com estado compartilhado).</summary>
    Parallel = 2,

    /// <summary>Ignora a chamada se já houver uma execução em andamento.</summary>
    Skip = 3,
}

/// <summary>
/// Ação síncrona: roda inteira dentro do tick de quem chama, sem esperar o jogo. Chamadas ao SDK são disparadas
/// com <see cref="ScriptContext.Fire"/> (sem <c>await</c>; erros vão para o log).
/// </summary>
public interface ISyncAction
{
    /// <summary>Executa a ação. <paramref name="ctx"/> é o contexto da própria ação (estado e log dela).</summary>
    void Run(ScriptContext ctx, ActionArgs args);
}

/// <summary>
/// Ação assíncrona: pode esperar respostas do jogo e durar vários ticks. Roda em segundo plano; é cancelada
/// (o <c>ct</c> de <see cref="RunAsync"/>) ao parar o projeto, numa recarga, por
/// <see cref="ActionRunner.Cancel"/> ou por outra chamada com <see cref="ActionConcurrency.Replace"/>.
/// </summary>
public interface IAsyncAction
{
    /// <summary>Executa a ação. Respeite <paramref name="ct"/> (passe-o adiante nas chamadas ao SDK).</summary>
    Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct);
}

/// <summary>
/// Conexão com o jogo (sessão). <see cref="OnConnectedAsync"/> roda quando o projeto começa com a sessão
/// conectada (também a cada hot reload e quando o jogo reconecta); <see cref="OnDisconnectedAsync"/> roda quando
/// a versão para (recarga ou parada) ou quando a sessão cai — o motivo vem em <c>reason</c> (ver
/// <see cref="DisconnectReasons"/>). Em <see cref="OnDisconnectedAsync"/> as ações do projeto já foram canceladas.
/// </summary>
public interface IConnectionHandler
{
    /// <summary>A sessão está conectada e o projeto começou (ou recomeçou).</summary>
    Task OnConnectedAsync(ScriptContext ctx);

    /// <summary>A sessão caiu ou esta versão do projeto está parando.</summary>
    Task OnDisconnectedAsync(ScriptContext ctx, string reason);
}

/// <summary>Motivos passados para <see cref="IConnectionHandler.OnDisconnectedAsync"/>.</summary>
public static class DisconnectReasons
{
    /// <summary>Hot reload: uma versão nova do projeto vai entrar no lugar.</summary>
    public const string Reload = "reload";

    /// <summary>O projeto está parando (Parar no Studio, Ctrl+C, fim do <c>--once</c>).</summary>
    public const string Shutdown = "shutdown";

    /// <summary>A sessão de jogo fechou (o jogo saiu ou caiu).</summary>
    public const string SessionClosed = "session-closed";
}

/// <summary>
/// Argumentos de uma ação (valores JSON-serializáveis). Imutável.
/// <code>
/// ctx.Actions.Run("saudar", ActionArgs.Of(("nome", "Ana"), ("vezes", 2)));
/// // na ação:
/// var vezes = args.Get("vezes", 1);
/// </code>
/// </summary>
public sealed class ActionArgs : IReadOnlyDictionary<string, object?>
{
    private readonly Dictionary<string, object?> _values;

    private ActionArgs(Dictionary<string, object?> values)
    {
        _values = values;
    }

    /// <summary>Sem argumentos.</summary>
    public static ActionArgs Empty { get; } = new(new Dictionary<string, object?>(StringComparer.Ordinal));

    /// <inheritdoc />
    public int Count => _values.Count;

    /// <inheritdoc />
    public IEnumerable<string> Keys => _values.Keys;

    /// <inheritdoc />
    public IEnumerable<object?> Values => _values.Values;

    /// <inheritdoc />
    public object? this[string key] => _values[key];

    /// <summary>Cria a partir de pares (chave, valor). Chave repetida: vale a última.</summary>
    public static ActionArgs Of(params (string Key, object? Value)[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Length == 0)
        {
            return Empty;
        }

        var values = new Dictionary<string, object?>(items.Length, StringComparer.Ordinal);
        foreach (var (key, value) in items)
        {
            ArgumentNullException.ThrowIfNull(key);
            values[key] = value;
        }

        return new ActionArgs(values);
    }

    /// <summary>Cria a partir de um dicionário (copia os valores).</summary>
    public static ActionArgs From(IEnumerable<KeyValuePair<string, object?>> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in items)
        {
            values[kv.Key] = kv.Value;
        }

        return values.Count == 0 ? Empty : new ActionArgs(values);
    }

    /// <summary>
    /// Cria a partir de um objeto JSON (ex.: <c>{"vezes": 2, "nome": "Ana"}</c>, digitado no Studio). Os valores
    /// ficam como <see cref="JsonElement"/> e são convertidos em <see cref="Get{T}"/>. Texto vazio = sem argumentos.
    /// </summary>
    /// <exception cref="JsonException">JSON inválido.</exception>
    /// <exception cref="ArgumentException">O JSON não é um objeto.</exception>
    public static ActionArgs FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Os argumentos da ação precisam ser um objeto JSON: {\"chave\": valor}.", nameof(json));
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            values[prop.Name] = prop.Value.ValueKind == JsonValueKind.Null ? null : prop.Value.Clone();
        }

        return values.Count == 0 ? Empty : new ActionArgs(values);
    }

    /// <summary>
    /// Lê um argumento convertido para <typeparamref name="T"/> (números, textos, bools, enums, JSON...), ou
    /// <paramref name="defaultValue"/> se não existir ou não converter.
    /// </summary>
    public T Get<T>(string key, T defaultValue = default!) =>
        TryGet<T>(key, out var value) ? value : defaultValue;

    /// <summary>Tenta ler um argumento convertido para <typeparamref name="T"/>.</summary>
    public bool TryGet<T>(string key, [MaybeNullWhen(false)] out T value)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_values.TryGetValue(key, out var raw) && raw is not null)
        {
            return TryConvert(raw, out value);
        }

        value = default;
        return false;
    }

    /// <summary>Cópia com um argumento a mais (ou trocado).</summary>
    public ActionArgs With(string key, object? value)
    {
        ArgumentNullException.ThrowIfNull(key);
        var values = new Dictionary<string, object?>(_values, StringComparer.Ordinal)
        {
            [key] = value,
        };
        return new ActionArgs(values);
    }

    /// <inheritdoc />
    public bool ContainsKey(string key) => _values.ContainsKey(key);

    /// <inheritdoc />
    public bool TryGetValue(string key, out object? value) => _values.TryGetValue(key, out value);

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _values.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    public override string ToString()
    {
        if (_values.Count == 0)
        {
            return "(sem argumentos)";
        }

        var sb = new StringBuilder();
        foreach (var kv in _values)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append(kv.Key).Append('=');
            sb.Append(kv.Value switch
            {
                null => "null",
                JsonElement e => e.GetRawText(),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                var other => other.ToString(),
            });
        }

        return sb.ToString();
    }

    private static bool TryConvert<T>(object raw, [MaybeNullWhen(false)] out T value)
    {
        if (raw is T typed)
        {
            value = typed;
            return true;
        }

        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        try
        {
            object? result;
            if (raw is JsonElement element)
            {
                result = element.ValueKind == JsonValueKind.Null
                    ? null
                    : target == typeof(string) && element.ValueKind != JsonValueKind.String
                        ? element.GetRawText()
                        : element.Deserialize(typeof(T), NewJsonOptions());
            }
            else if (target.IsEnum)
            {
                result = raw is string text
                    ? Enum.Parse(target, text, ignoreCase: true)
                    : Enum.ToObject(target, Convert.ToInt64(raw, CultureInfo.InvariantCulture));
            }
            else if (target == typeof(string))
            {
                result = raw is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : raw.ToString();
            }
            else if (target == typeof(TimeSpan) && raw is string span)
            {
                result = TimeSpan.Parse(span, CultureInfo.InvariantCulture);
            }
            else if (target == typeof(Guid) && raw is string guid)
            {
                result = Guid.Parse(guid);
            }
            else if (raw is IConvertible && typeof(IConvertible).IsAssignableFrom(target))
            {
                result = Convert.ChangeType(raw, target, CultureInfo.InvariantCulture);
            }
            else
            {
                // Último recurso: ida e volta por JSON (ex.: dicionário → record do script).
                var options = NewJsonOptions();
                var json = JsonSerializer.SerializeToElement(raw, raw.GetType(), options);
                result = json.Deserialize(typeof(T), options);
            }

            if (result is T converted)
            {
                value = converted;
                return true;
            }
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException or ArgumentException
                                       or JsonException or NotSupportedException or InvalidOperationException)
        {
        }

        value = default;
        return false;
    }

    // Opções novas a cada conversão (com resolver próprio): o cache de metadados não segura tipos de um script
    // descarregado (mesma regra do ScriptState).
    private static JsonSerializerOptions NewJsonOptions() => new()
    {
        PropertyNameCaseInsensitive = true,
        IncludeFields = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };
}
