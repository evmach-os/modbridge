using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using Grpc.Core;
using Grpc.Net.Client;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Cliente do Control API do bridge. Ponto de entrada do SDK:
/// <code>
/// await using var client = await ModBridgeClient.ConnectAsync();
/// var session = await client.GetSessionAsync();
/// await session.Player.SetMovementAsync(forward: 1);
/// </code>
/// </summary>
public sealed class ModBridgeClient : IAsyncDisposable, IDisposable
{
    private readonly ModBridgeClientOptions _options;
    private readonly GrpcChannel _channel;
    private readonly CapabilityWatcher? _capabilityWatcher;
    private int _disposed;

    private ModBridgeClient(ControlAddress address, ModBridgeClientOptions options)
    {
        Address = address;
        _options = options;
        _channel = CreateChannel(address, options);
        Raw = new RawClients(_channel);
        Input = new InputApi(this);
        Media = new MediaApi(this);
        Events = new EventsApi(this);
        Coop = new CoopApi(this);
        // Não abre nada aqui: a assinatura interna só começa na primeira GetSessionAsync.
        _capabilityWatcher = options.AutoRefreshCapabilities ? new CapabilityWatcher(this) : null;
    }

    /// <summary>Endereço em uso.</summary>
    public ControlAddress Address { get; }

    /// <summary>Clientes gRPC gerados (API crua).</summary>
    public RawClients Raw { get; }

    /// <summary>Input virtual do bridge (teclado, mouse, controle). Independe do jogo.</summary>
    public InputApi Input { get; }

    /// <summary>Captura de tela e áudio do bridge (memória compartilhada). Independe do jogo.</summary>
    public MediaApi Media { get; }

    /// <summary>Assinatura de eventos.</summary>
    public EventsApi Events { get; }

    /// <summary>A sala entre computadores (serviço <c>Coop</c>, protocolo 1.11, §26).</summary>
    public CoopApi Coop { get; }

    /// <summary>Opções efetivas (cópia).</summary>
    public ModBridgeClientOptions Options => _options.Clone();

    /// <summary>
    /// Conecta no bridge. Ordem: <see cref="ModBridgeClientOptions.Address"/>, variável
    /// <c>MODBRIDGE_CONTROL</c>, pipe <c>modbridge-control</c> e por fim <c>tcp://127.0.0.1:47900</c>.
    /// </summary>
    /// <exception cref="ModBridgeUnavailableException">Nenhum endereço respondeu.</exception>
    public static async Task<ModBridgeClient> ConnectAsync(
        ModBridgeClientOptions? options = null,
        CancellationToken ct = default)
    {
        options = options?.Clone() ?? new ModBridgeClientOptions();
        var configured = options.Address;
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = Environment.GetEnvironmentVariable(ControlAddress.EnvironmentVariable);
        }

        List<ControlAddress> candidates = string.IsNullOrWhiteSpace(configured)
            ? [ControlAddress.DefaultPipe, ControlAddress.DefaultTcp]
            : [ControlAddress.Parse(configured)];

        Exception? last = null;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var client = new ModBridgeClient(candidate, options);
            if (!options.VerifyConnection)
            {
                return client;
            }

            try
            {
                await client.VerifyAsync(ct).ConfigureAwait(false);
                return client;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                await client.DisposeAsync().ConfigureAwait(false);
            }
        }

        throw new ModBridgeUnavailableException(
            $"Não foi possível conectar ao bridge ({string.Join(", ", candidates)}): {last?.Message}",
            last);
    }

    /// <summary>Cria um cliente para um endereço específico, sem verificar a conexão.</summary>
    public static ModBridgeClient Create(ControlAddress address, ModBridgeClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new ModBridgeClient(address, options?.Clone() ?? new ModBridgeClientOptions());
    }

    /// <summary>Lista as sessões de jogo conectadas.</summary>
    public async Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(CancellationToken ct = default)
    {
        var response = await InvokeAsync(
            o => Raw.Session.ListSessionsAsync(new ListSessionsRequest(), o),
            null,
            ct).ConfigureAwait(false);
        return response.Sessions.ToList();
    }

    /// <summary>
    /// Abre uma sessão. Sem <paramref name="id"/>: a única sessão conectada (erro se houver zero ou várias).
    /// Com <see cref="ModBridgeClientOptions.AutoRefreshCapabilities"/> (padrão), a sessão devolvida mantém
    /// <see cref="GameSession.Capabilities"/> atualizada sozinha (protocolo 1.1).
    /// </summary>
    /// <exception cref="ModBridgeNotFoundException">Sessão inexistente (ou nenhuma sessão).</exception>
    /// <exception cref="ModBridgeFailedPreconditionException">Várias sessões e nenhum <paramref name="id"/>.</exception>
    public async Task<GameSession> GetSessionAsync(string? id = null, CancellationToken ct = default)
    {
        // Carimbo lido antes de buscar os dados: se uma mudança chegar entre a busca e o registro, a sessão é
        // recarregada (ver CapabilityWatcher).
        var stamp = _capabilityWatcher?.Stamp ?? 0;
        var sessions = await ListSessionsAsync(ct).ConfigureAwait(false);
        SessionInfo? info;
        if (string.IsNullOrEmpty(id))
        {
            if (sessions.Count == 0)
            {
                throw new ModBridgeNotFoundException("Nenhuma sessão de jogo conectada ao bridge.");
            }

            if (sessions.Count > 1)
            {
                throw new ModBridgeFailedPreconditionException(
                    "Há várias sessões conectadas; informe o ID: " + string.Join(", ", sessions.Select(s => s.Id)));
            }

            info = sessions[0];
        }
        else
        {
            info = sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (info is null)
            {
                throw new ModBridgeNotFoundException($"Sessão '{id}' não encontrada.");
            }
        }

        var caps = await GetCapabilitiesAsync(info.Id, ct).ConfigureAwait(false);
        var session = new GameSession(this, info, caps);
        _capabilityWatcher?.Register(session, stamp);
        return session;
    }

    /// <summary>
    /// Espera uma sessão aparecer (e o bridge responder). Útil quando o jogo ainda está abrindo.
    /// </summary>
    /// <param name="id">ID da sessão; nulo = a única sessão.</param>
    /// <param name="timeout">Tempo máximo (nulo = sem limite).</param>
    /// <param name="ct">Cancelamento.</param>
    public async Task<GameSession> WaitForSessionAsync(
        string? id = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await GetSessionAsync(id, ct).ConfigureAwait(false);
            }
            catch (ModBridgeNotFoundException)
            {
            }
            catch (ModBridgeUnavailableException)
            {
            }
            catch (ModBridgeTimeoutException)
            {
            }

            if (timeout is { } t && Stopwatch.GetElapsedTime(start) > t)
            {
                throw new ModBridgeTimeoutException(
                    $"Nenhuma sessão {(string.IsNullOrEmpty(id) ? string.Empty : $"'{id}' ")}apareceu em {t.TotalSeconds:0.#} s.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Capacidades da sessão + capacidades do bridge.</summary>
    public async Task<CapabilitySet> GetCapabilitiesAsync(string? session = null, CancellationToken ct = default)
    {
        var response = await InvokeAsync(
            o => Raw.Session.GetCapabilitiesAsync(new GetCapabilitiesRequest { Session = session ?? string.Empty }, o),
            null,
            ct).ConfigureAwait(false);
        return new CapabilitySet(response.Capabilities);
    }

    /// <summary>
    /// Ping. Sem sessão: mede host ↔ bridge. Com sessão: o bridge faz LinkPing até o jogo (thread de rede,
    /// sem esperar tick) e devolve o RTT do link em <see cref="PingResult.LinkRoundTrip"/>.
    /// </summary>
    public Task<PingResult> PingAsync(string? session = null, CancellationToken ct = default) =>
        PingAsync(session, ReadOnlyMemory<byte>.Empty, ct);

    /// <summary>Ping com payload (ecoado pelo bridge), para medir o efeito do tamanho da mensagem.</summary>
    public async Task<PingResult> PingAsync(string? session, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        var request = new PingRequest { Session = session ?? string.Empty, ClientTimeUs = UnixTimeMicroseconds() };
        if (!payload.IsEmpty)
        {
            request.Payload = Google.Protobuf.ByteString.CopyFrom(payload.Span);
        }

        var start = Stopwatch.GetTimestamp();
        var response = await InvokeAsync(o => Raw.Session.PingAsync(request, o), null, ct).ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(start);
        return new PingResult(
            elapsed,
            TimeSpan.FromTicks(Math.Max(0, response.LinkRttUs) * 10),
            response.BridgeTimeUs,
            response.Session);
    }

    /// <summary>
    /// Executa uma chamada unária crua com o deadline padrão e o mapeamento de erros do SDK.
    /// Ex.: <c>await client.InvokeAsync(o =&gt; client.Raw.Npc.GetNpcAsync(req, o), "npc.query", ct)</c>.
    /// </summary>
    /// <param name="call">Fábrica da chamada (recebe as <see cref="CallOptions"/> a usar).</param>
    /// <param name="capability">Capacidade exigida (vai para <see cref="CapabilityMissingException.Capability"/>).</param>
    /// <param name="ct">Cancelamento.</param>
    public async Task<T> InvokeAsync<T>(
        Func<CallOptions, AsyncUnaryCall<T>> call,
        string? capability = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var timeout = _options.DefaultCallTimeout;
        DateTime? deadline = timeout == Timeout.InfiniteTimeSpan || timeout <= TimeSpan.Zero
            ? null
            : DateTime.UtcNow.Add(timeout);
        var options = new CallOptions(deadline: deadline, cancellationToken: ct);
        try
        {
            using var pending = call(options);
            return await pending.ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && !ct.IsCancellationRequested
                                       && deadline is { } due && DateTime.UtcNow >= due)
        {
            // Pelo named pipe, o prazo do cliente vencido chega como CANCELLED ("Timeout expired"), não DEADLINE_EXCEEDED.
            throw new ModBridgeTimeoutException(
                $"o bridge não respondeu em {timeout.TotalSeconds:0.#} s" + (capability is null ? "." : $" ({capability})."),
                ex);
        }
        catch (RpcException ex)
        {
            throw ModBridgeErrors.FromRpc(ex, capability, ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // Com ThrowOperationCanceledOnCancellation, o prazo da chamada estourado também chega como
            // OperationCanceledException: só é prazo se o prazo venceu mesmo. Antes disso, foi o outro lado que cancelou
            // (o bridge/jogo desistiu do pedido: o servidor do jogo travou, a sessão caiu...) — não "não respondeu em 10 s".
            if (deadline is { } due && DateTime.UtcNow >= due.AddMilliseconds(-50))
            {
                throw new ModBridgeTimeoutException(
                    $"o bridge não respondeu em {timeout.TotalSeconds:0.#} s" + (capability is null ? "." : $" ({capability})."),
                    ex);
            }

            throw new ModBridgeException(
                "o pedido foi cancelado pelo bridge ou pelo jogo antes da resposta (o jogo travou ou a sessão caiu?)"
                + (capability is null ? "." : $" ({capability})."),
                ex,
                StatusCode.Cancelled);
        }
    }

    /// <summary>Unix epoch em microssegundos (relógio do host).</summary>
    public static long UnixTimeMicroseconds() => (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) / 10;

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _capabilityWatcher?.Dispose();
        _channel.Dispose();
    }

    /// <inheritdoc />
    public override string ToString() => $"ModBridgeClient({Address})";

    private async Task VerifyAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_options.ConnectTimeout);
        try
        {
            using var call = Raw.Session.PingAsync(
                new PingRequest { ClientTimeUs = UnixTimeMicroseconds() },
                new CallOptions(deadline: DateTime.UtcNow.Add(_options.ConnectTimeout), cancellationToken: cts.Token));
            await call.ResponseAsync.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ModBridgeUnavailableException(
                $"O bridge não respondeu em {Address} dentro de {_options.ConnectTimeout.TotalMilliseconds:0} ms.");
        }
        catch (RpcException ex)
        {
            throw ModBridgeErrors.FromRpc(ex, null, ct);
        }
    }

    private static GrpcChannel CreateChannel(ControlAddress address, ModBridgeClientOptions options)
    {
        var handler = new SocketsHttpHandler
        {
            EnableMultipleHttp2Connections = true,
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            KeepAlivePingDelay = TimeSpan.FromSeconds(60),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
            ConnectTimeout = options.ConnectTimeout > TimeSpan.Zero ? options.ConnectTimeout : TimeSpan.FromSeconds(5),
        };

        if (address.Transport == ControlTransport.Pipe)
        {
            var pipeName = address.PipeName;
            var pipeTimeoutMs = (int)Math.Clamp(options.PipeConnectTimeout.TotalMilliseconds, 1, int.MaxValue);
            handler.ConnectCallback = async (_, token) =>
            {
                var pipe = new NamedPipeClientStream(
                    serverName: ".",
                    pipeName: pipeName,
                    direction: PipeDirection.InOut,
                    options: PipeOptions.WriteThrough | PipeOptions.Asynchronous,
                    impersonationLevel: TokenImpersonationLevel.Anonymous);
                try
                {
                    await pipe.ConnectAsync(pipeTimeoutMs, token).ConfigureAwait(false);
                    return pipe;
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            };
        }

        return GrpcChannel.ForAddress(address.HttpUri, new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = true,
            ThrowOperationCanceledOnCancellation = true,
            MaxReceiveMessageSize = options.MaxReceiveMessageSize,
        });
    }
}
