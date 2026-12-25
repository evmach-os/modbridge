using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Grpc.Core;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>Filtro de assinatura de eventos.</summary>
public sealed class EventFilter
{
    /// <summary>Sessão (nulo = todas).</summary>
    public string? Session { get; set; }

    /// <summary>Tipos aceitos; aceita prefixo com curinga (<c>entity.*</c>). Vazio = todos.</summary>
    public List<string> Types { get; set; } = [];

    /// <summary>IDs de entidade (source ou target). Vazio = todas.</summary>
    public List<string> EntityIds { get; set; } = [];

    /// <summary>Inclui um <c>entity.updated</c> por entidade alterada a cada tick (opt-in, volumoso).</summary>
    public bool IncludeEntityUpdates { get; set; }

    /// <summary>Filtro que aceita tudo.</summary>
    public static EventFilter All => new();

    /// <summary>Filtro por tipos.</summary>
    public static EventFilter ForTypes(params string[] types) => new() { Types = [.. types] };

    /// <summary>Cópia.</summary>
    public EventFilter Clone() => new()
    {
        Session = Session,
        Types = [.. Types],
        EntityIds = [.. EntityIds],
        IncludeEntityUpdates = IncludeEntityUpdates,
    };

    /// <summary>Converte para a requisição gRPC.</summary>
    public SubscribeRequest ToRequest()
    {
        var request = new SubscribeRequest
        {
            Session = Session ?? string.Empty,
            IncludeEntityUpdates = IncludeEntityUpdates,
        };
        request.Types_.AddRange(Types.Where(t => !string.IsNullOrWhiteSpace(t)));
        request.EntityIds.AddRange(EntityIds.Where(t => !string.IsNullOrWhiteSpace(t)));
        return request;
    }

    /// <summary>Confere localmente se um evento passa no filtro (o bridge já filtra; útil em testes).</summary>
    public bool Matches(GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!string.IsNullOrEmpty(Session) && e.Session != Session)
        {
            return false;
        }

        if (Types.Count > 0 && !Types.Any(t => EventTypes.Matches(e.Type, t)))
        {
            return false;
        }

        if (EntityIds.Count > 0 && !EntityIds.Contains(e.SourceId) && !EntityIds.Contains(e.TargetId))
        {
            return false;
        }

        return true;
    }
}

/// <summary>Evento do jogo ou do bridge, com ajudantes para ler <c>data</c>.</summary>
public sealed class GameEvent
{
    // data["changed"] de entity.parameters_changed (CONTRACTS §14.1).
    private const string ChangedParametersKey = "changed";

    /// <summary>Envolve um evento gerado.</summary>
    public GameEvent(Event raw)
    {
        Raw = raw ?? throw new ArgumentNullException(nameof(raw));
    }

    /// <summary>Mensagem protobuf original.</summary>
    public Event Raw { get; }

    /// <summary>Tipo, ex.: <c>entity.died</c>.</summary>
    public string Type => Raw.Type;

    /// <summary>Sessão de origem.</summary>
    public string Session => Raw.Session;

    /// <summary>Momento do evento (Unix epoch em ms).</summary>
    public long TimestampMs => Raw.TimestampMs;

    /// <summary>Momento do evento.</summary>
    public DateTimeOffset Timestamp => DateTimeOffset.FromUnixTimeMilliseconds(Raw.TimestampMs);

    /// <summary>Origem (ex.: quem morreu, quem falou, observador).</summary>
    public EntityRef? Source => Raw.Source;

    /// <summary>Alvo (ex.: quem matou, companheiro clicado).</summary>
    public EntityRef? Target => Raw.Target;

    /// <summary>ID da origem (vazio se não houver).</summary>
    public string SourceId => Raw.Source?.Id ?? string.Empty;

    /// <summary>ID do alvo (vazio se não houver).</summary>
    public string TargetId => Raw.Target?.Id ?? string.Empty;

    /// <summary>Dados livres do evento.</summary>
    public Google.Protobuf.Collections.MapField<string, Value> Data => Raw.Data;

    /// <summary>Entidade (payload de <c>entity.spawned</c>/<c>entity.updated</c>), ou nulo.</summary>
    public EntityState? Entity => Raw.PayloadCase == Event.PayloadOneofCase.Entity ? Raw.Entity : null;

    /// <summary>Relatório de percepção (payload de <c>perception.changed</c>), ou nulo.</summary>
    public PerceptionReport? Perception => Raw.PayloadCase == Event.PayloadOneofCase.Perception ? Raw.Perception : null;

    /// <summary>O tipo casa com o padrão (<c>*</c>, <c>entity.*</c> ou nome exato)?</summary>
    public bool Is(string pattern) => EventTypes.Matches(Type, pattern);

    /// <summary>Valor cru de <c>data</c>, ou nulo.</summary>
    public Value? Get(string key) => Raw.Data.TryGetValue(key, out var v) ? v : null;

    /// <summary>Texto de <c>data</c>, ou nulo.</summary>
    public string? GetString(string key) => Get(key)?.AsString();

    /// <summary>Número real de <c>data</c>, ou nulo.</summary>
    public double? GetDouble(string key) => Get(key)?.AsDouble();

    /// <summary>Inteiro de <c>data</c>, ou nulo.</summary>
    public long? GetLong(string key) => Get(key)?.AsLong();

    /// <summary>Booleano de <c>data</c>, ou nulo.</summary>
    public bool? GetBool(string key) => Get(key)?.AsBool();

    /// <summary>Vetor de <c>data</c>, ou nulo.</summary>
    public Vec3? GetVec3(string key) => Get(key)?.AsVec3();

    /// <summary>Lista de textos de <c>data</c> (vazia se ausente).</summary>
    public IReadOnlyList<string> GetStringList(string key) => Get(key)?.AsStringList() ?? Array.Empty<string>();

    /// <summary>
    /// Para <c>entity.parameters_changed</c> (protocolo 1.2): os parâmetros que mudaram (<c>data["changed"]</c>, nome →
    /// valor novo), em cópia própria. Vazio se o evento não trouxer o mapa.
    /// <code>
    /// if (e.TryGetChangedParameter&lt;bool&gt;("AFK", out var afk) &amp;&amp; afk) { ... }
    /// </code>
    /// </summary>
    public IReadOnlyDictionary<string, Value> ChangedParameters
    {
        get
        {
            var changed = Get(ChangedParametersKey);
            var result = new Dictionary<string, Value>(StringComparer.Ordinal);
            if (changed is not null && changed.KindCase == Value.KindOneofCase.MapValue)
            {
                foreach (var kv in changed.MapValue.Fields)
                {
                    result[kv.Key] = kv.Value;
                }
            }

            return result;
        }
    }

    /// <summary>O parâmetro <paramref name="name"/> está entre os que mudaram (<see cref="ChangedParameters"/>)?</summary>
    public bool HasChangedParameter(string name)
    {
        var changed = Get(ChangedParametersKey);
        return !string.IsNullOrEmpty(name)
               && changed is not null
               && changed.KindCase == Value.KindOneofCase.MapValue
               && changed.MapValue.Fields.ContainsKey(name);
    }

    /// <summary>
    /// Valor novo de um parâmetro que mudou, convertido para <typeparamref name="T"/> (ver <see cref="Value.TryAs{T}"/>).
    /// Falso se o parâmetro não mudou neste evento ou não é conversível.
    /// </summary>
    public bool TryGetChangedParameter<T>(string name, [MaybeNullWhen(false)] out T value)
    {
        value = default;
        var changed = Get(ChangedParametersKey);
        if (string.IsNullOrEmpty(name)
            || changed is null
            || changed.KindCase != Value.KindOneofCase.MapValue
            || !changed.MapValue.Fields.TryGetValue(name, out var raw)
            || raw is null)
        {
            return false;
        }

        return raw.TryAs(out value);
    }

    /// <summary>
    /// Valor novo de um parâmetro que mudou (ver <see cref="TryGetChangedParameter{T}"/>), ou
    /// <paramref name="defaultValue"/>.
    /// </summary>
    public T GetChangedParameter<T>(string name, T defaultValue = default!) =>
        TryGetChangedParameter<T>(name, out var value) ? value : defaultValue;

    /// <summary>
    /// Para <c>sound.played</c>: converte em <see cref="HeardSound"/> (distância/volume percebido calculados a
    /// partir de <paramref name="listener"/>, se informado; sem atenuação, só distância).
    /// </summary>
    public HeardSound? ToHeardSound(Vec3? listener = null)
    {
        if (!Is(EventTypes.SoundPlayed))
        {
            return null;
        }

        var sound = new HeardSound
        {
            Sound = GetString("sound") ?? string.Empty,
            Category = GetString("category") ?? string.Empty,
            TimestampMs = TimestampMs,
            Volume = (float)(GetDouble("volume") ?? 1.0),
            SourceVolume = (float)(GetDouble("volume") ?? 1.0),
        };
        var position = GetVec3("position");
        if (position is not null)
        {
            sound.Position = position;
            if (listener is not null)
            {
                sound.Distance = listener.DistanceTo(position);
            }
        }

        if (Source is not null)
        {
            sound.Source = Source;
        }

        return sound;
    }

    /// <inheritdoc />
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ').Append(Type);
        if (!string.IsNullOrEmpty(Session))
        {
            sb.Append(" [").Append(Session).Append(']');
        }

        if (!string.IsNullOrEmpty(SourceId))
        {
            sb.Append(" src=").Append(SourceId);
        }

        if (!string.IsNullOrEmpty(TargetId))
        {
            sb.Append(" tgt=").Append(TargetId);
        }

        foreach (var kv in Raw.Data)
        {
            sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value.Describe());
        }

        if (Entity is { } entity)
        {
            sb.Append(" entity=").Append(entity.Describe());
        }

        if (Perception is { } p)
        {
            sb.Append(" seen=").Append(p.Seen.Count).Append(" heard=").Append(p.Heard.Count);
        }

        return sb.ToString();
    }
}

/// <summary>Assinatura de eventos aberta (o bridge já confirmou a stream).</summary>
public sealed class EventSubscription : IAsyncDisposable
{
    private readonly AsyncServerStreamingCall<Event> _call;
    private readonly CancellationTokenSource _cts;
    private int _disposed;

    internal EventSubscription(AsyncServerStreamingCall<Event> call, CancellationTokenSource cts)
    {
        _call = call;
        _cts = cts;
    }

    /// <summary>Lê os eventos até a stream terminar, o token cancelar ou a assinatura ser descartada.</summary>
    public async IAsyncEnumerable<GameEvent> ReadAllAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        var token = linked.Token;
        while (true)
        {
            bool hasNext;
            try
            {
                hasNext = await _call.ResponseStream.MoveNext(token).ConfigureAwait(false);
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && token.IsCancellationRequested)
            {
                yield break;
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                yield break;
            }
            catch (RpcException ex)
            {
                throw ModBridgeErrors.FromRpc(ex, null, token);
            }

            if (!hasNext)
            {
                yield break;
            }

            yield return new GameEvent(_call.ResponseStream.Current);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _call.Dispose();
        _cts.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Eventos do jogo e do bridge (serviço <c>Events</c>).</summary>
public sealed class EventsApi
{
    private readonly ModBridgeClient _client;

    internal EventsApi(ModBridgeClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Abre a assinatura e espera o bridge confirmar (cabeçalhos da resposta) antes de devolver. Use quando
    /// precisar ter certeza de que está inscrito antes de disparar algo no jogo.
    /// </summary>
    public async Task<EventSubscription> OpenAsync(EventFilter? filter = null, CancellationToken ct = default)
    {
        var request = (filter ?? new EventFilter()).ToRequest();
        var cts = new CancellationTokenSource();
        AsyncServerStreamingCall<Event>? call = null;
        try
        {
            call = _client.Raw.Events.Subscribe(request, new CallOptions(cancellationToken: cts.Token));
            await call.ResponseHeadersAsync.WaitAsync(ct).ConfigureAwait(false);
            return new EventSubscription(call, cts);
        }
        catch (RpcException ex)
        {
            call?.Dispose();
            cts.Dispose();
            throw ModBridgeErrors.FromRpc(ex, null, ct);
        }
        catch
        {
            call?.Dispose();
            cts.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Assina eventos e devolve uma sequência assíncrona; termina quando <paramref name="ct"/> cancela ou o
    /// bridge fecha a stream.
    /// <code>
    /// await foreach (var e in client.Events.SubscribeAsync(EventFilter.ForTypes("entity.*"), ct))
    ///     Console.WriteLine(e);
    /// </code>
    /// </summary>
    public async IAsyncEnumerable<GameEvent> SubscribeAsync(
        EventFilter? filter = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var subscription = await OpenAsync(filter, ct).ConfigureAwait(false);
        await using (subscription.ConfigureAwait(false))
        {
            await foreach (var e in subscription.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return e;
            }
        }
    }
}
