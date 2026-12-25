using System.Globalization;
using System.Net.Sockets;
using Google.Protobuf;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Protocolo 1.1 contra o bridge real (docs/CONTRACTS.md §13.1): um shim falso, conectado por TCP no Game Link do
/// fixture, troca as capacidades do link com <c>CapabilitiesUpdate</c>; o bridge publica
/// <c>session.capabilities_changed</c> e o SDK atualiza <see cref="GameSession.Capabilities"/> sozinho.
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class SessionCapabilitiesTests
{
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);

    private readonly BridgeFixture _bridge;

    public SessionCapabilitiesTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    /// <summary>Fixture do bridge; pula o teste se o binário não existir.</summary>
    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CapabilitiesUpdate_IsPublished_AndGameSessionRefreshesItself()
    {
        await using var shim = await FakeShim.ConnectAsync(Bridge, [CapabilityNames.PlayerQuery], Ct);

        // Hello 1.0 (mesmo major) é aceito; o HelloAck traz a versão do bridge (a atual do protocolo).
        Assert.True(shim.Ack.Accepted, shim.Ack.Reason);
        Assert.Equal(1u, shim.Ack.ProtocolVersion.Major);
        Assert.Equal((uint)ProtocolInfo.Minor, shim.Ack.ProtocolVersion.Minor);

        var session = await Bridge.Client.GetSessionAsync(shim.SessionId, Ct);
        Assert.True(session.Capabilities.Has(CapabilityNames.PlayerQuery));
        Assert.False(session.Capabilities.Has(CapabilityNames.WorldTime));

        var gained = new TaskCompletionSource<SessionCapabilitiesChangedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var lost = new TaskCompletionSource<SessionCapabilitiesChangedEventArgs>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.CapabilitiesChanged += (_, e) =>
        {
            if (e.Current.Has(CapabilityNames.WorldTime))
            {
                gained.TrySetResult(e);
            }
            else if (e.Previous.Has(CapabilityNames.WorldTime))
            {
                lost.TrySetResult(e);
            }
        };

        await using var events = await Bridge.Client.Events.OpenAsync(
            new EventFilter { Session = shim.SessionId, Types = [EventTypes.SessionCapabilitiesChanged] },
            Ct);

        // O lado cliente "entrou num servidor com ModBridge" e ganhou world.time e npc.query.
        shim.SendCapabilities(
            [CapabilityNames.PlayerQuery, CapabilityNames.WorldTime, CapabilityNames.NpcQuery],
            "entrou no servidor de teste");

        var ev = await NextEventAsync(events, Ct);
        Assert.Equal(EventTypes.SessionCapabilitiesChanged, ev.Type);
        Assert.Equal(shim.SessionId, ev.Session);
        Assert.True(
            ev.GetStringList("added").SequenceEqual(new[] { CapabilityNames.WorldTime, CapabilityNames.NpcQuery }),
            "added: " + string.Join(", ", ev.GetStringList("added")));
        Assert.Empty(ev.GetStringList("removed"));
        Assert.Equal("entrou no servidor de teste", ev.GetString("reason"));
        Assert.Equal(FakeShim.Game, ev.GetString("game"));

        // A GameSession se atualizou sozinha (assinatura interna do SDK).
        var up = await gained.Task.WaitAsync(EventTimeout, Ct);
        Assert.Equal(shim.SessionId, up.SessionId);
        Assert.Contains(CapabilityNames.WorldTime, up.Added);
        Assert.Contains(CapabilityNames.NpcQuery, up.Added);
        Assert.Empty(up.Removed);
        Assert.Equal("entrou no servidor de teste", up.Reason);
        Assert.True(session.Capabilities.Has(CapabilityNames.WorldTime));
        Assert.True(session.Capabilities.Has(CapabilityNames.NpcQuery));
        Assert.Contains(session.Info.Capabilities, c => c.Name == CapabilityNames.WorldTime);

        // Saiu do servidor: perde o que tinha ganhado.
        shim.SendCapabilities([CapabilityNames.PlayerQuery], "saiu do servidor de teste");

        var ev2 = await NextEventAsync(events, Ct);
        Assert.Empty(ev2.GetStringList("added"));
        Assert.True(
            ev2.GetStringList("removed").SequenceEqual(new[] { CapabilityNames.WorldTime, CapabilityNames.NpcQuery }),
            "removed: " + string.Join(", ", ev2.GetStringList("removed")));

        var down = await lost.Task.WaitAsync(EventTimeout, Ct);
        Assert.Contains(CapabilityNames.WorldTime, down.Removed);
        Assert.Contains(CapabilityNames.NpcQuery, down.Removed);
        Assert.False(session.Capabilities.Has(CapabilityNames.WorldTime));
        Assert.True(session.Capabilities.Has(CapabilityNames.PlayerQuery));

        var fresh = await Bridge.Client.GetCapabilitiesAsync(shim.SessionId, Ct);
        Assert.True(fresh.ContentEquals(session.Capabilities), $"bridge: {fresh} / sessão: {session.Capabilities}");
    }

    [Fact]
    public async Task ClientDeadline_BecomesModBridgeTimeout_NotOperationCanceled()
    {
        // O shim falso nunca responde a comandos: o prazo do cliente (300 ms) estoura antes do prazo do bridge (2 s).
        // Com ThrowOperationCanceledOnCancellation, o gRPC entregava isso como OperationCanceledException — os scripts
        // viam "TaskCanceledException" ao chamar o parceiro; o SDK agora devolve ModBridgeTimeoutException.
        await using var shim = await FakeShim.ConnectAsync(Bridge, [CapabilityNames.PlayerQuery], Ct);
        shim.IgnoreCommands = true;
        await using var client = await ModBridgeClient.ConnectAsync(
            new ModBridgeClientOptions { Address = Bridge.ControlAddressText, DefaultCallTimeout = TimeSpan.FromSeconds(5) },
            Ct);
        var session = await client.GetSessionAsync(shim.SessionId, Ct);

        await using var hasty = await ModBridgeClient.ConnectAsync(
            new ModBridgeClientOptions { Address = Bridge.ControlAddressText, DefaultCallTimeout = TimeSpan.FromMilliseconds(300) },
            Ct);
        var timeout = await Assert.ThrowsAsync<ModBridgeTimeoutException>(() =>
            hasty.InvokeAsync(o => hasty.Raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session.Id }, o),
                CapabilityNames.PlayerQuery, Ct));
        Assert.Equal(Grpc.Core.StatusCode.DeadlineExceeded, timeout.StatusCode);

        // Cancelamento de verdade (o token de quem chamou) continua sendo cancelamento.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.InvokeAsync(o => client.Raw.Player.GetPlayersAsync(new GetPlayersRequest { Session = session.Id }, o),
                CapabilityNames.PlayerQuery, cts.Token));
    }

    [Fact]
    public async Task AutoRefreshDisabled_OnlyRefreshAsyncUpdates()
    {
        await using var client = await ModBridgeClient.ConnectAsync(
            new ModBridgeClientOptions { Address = Bridge.ControlAddressText, AutoRefreshCapabilities = false },
            Ct);
        await using var shim = await FakeShim.ConnectAsync(Bridge, [CapabilityNames.PlayerQuery], Ct);
        Assert.True(shim.Ack.Accepted, shim.Ack.Reason);

        var session = await client.GetSessionAsync(shim.SessionId, Ct);
        var raised = 0;
        SessionCapabilitiesChangedEventArgs? last = null;
        session.CapabilitiesChanged += (_, e) =>
        {
            Interlocked.Increment(ref raised);
            last = e;
        };

        shim.SendCapabilities([CapabilityNames.PlayerQuery, CapabilityNames.WorldWeather], "sem atualização automática");
        var applied = await TestUtil.PollAsync(
            async () => (await client.GetCapabilitiesAsync(shim.SessionId, Ct)).Has(CapabilityNames.WorldWeather),
            EventTimeout,
            Ct);
        Assert.True(applied, "o bridge deveria ter aplicado o CapabilitiesUpdate");

        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);
        Assert.False(
            session.Capabilities.Has(CapabilityNames.WorldWeather),
            "sem AutoRefreshCapabilities a sessão não muda sozinha");
        Assert.Equal(0, Volatile.Read(ref raised));

        await session.RefreshAsync(Ct);
        Assert.True(session.Capabilities.Has(CapabilityNames.WorldWeather));
        Assert.Equal(1, Volatile.Read(ref raised));
        Assert.NotNull(last);
        Assert.Equal(CapabilityNames.WorldWeather, Assert.Single(last!.Added));
        Assert.Empty(last.Removed);
        Assert.Equal("RefreshAsync", last.Reason);

        // Nada mudou desde o último refresh: sem evento.
        await session.RefreshAsync(Ct);
        Assert.Equal(1, Volatile.Read(ref raised));
    }

    /// <summary>Próximo evento da assinatura, com prazo.</summary>
    private static async Task<GameEvent> NextEventAsync(EventSubscription subscription, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(EventTimeout);
        try
        {
            await foreach (var e in subscription.ReadAllAsync(cts.Token))
            {
                return e;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"nenhum evento em {EventTimeout.TotalSeconds:0} s");
        }

        throw new TimeoutException("a stream de eventos terminou sem o evento esperado");
    }
}

/// <summary>Conjuntos de capacidades e catálogo de eventos (sem bridge).</summary>
public sealed class CapabilitySetDiffTests
{
    private static Capability Cap(string name, uint version = 1) => new() { Name = name, Version = version };

    [Fact]
    public void DiffFrom_And_ContentEquals()
    {
        var before = new CapabilitySet([Cap(CapabilityNames.PlayerMovement), Cap(CapabilityNames.WorldQuery)]);
        var after = new CapabilitySet([Cap(CapabilityNames.WorldTime), Cap(CapabilityNames.WorldQuery)]);

        var (added, removed) = after.DiffFrom(before);
        Assert.Equal(CapabilityNames.WorldTime, Assert.Single(added));
        Assert.Equal(CapabilityNames.PlayerMovement, Assert.Single(removed));

        Assert.False(after.ContentEquals(before));
        Assert.True(before.ContentEquals(
            new CapabilitySet([Cap(CapabilityNames.WorldQuery), Cap(CapabilityNames.PlayerMovement)])));
        Assert.False(before.ContentEquals(
            new CapabilitySet([Cap(CapabilityNames.WorldQuery, 2), Cap(CapabilityNames.PlayerMovement)])));
        Assert.False(before.ContentEquals(null));

        var (none, gone) = before.DiffFrom(before);
        Assert.Empty(none);
        Assert.Empty(gone);
    }

    [Fact]
    public void SessionCapabilitiesChanged_IsABridgeEvent()
    {
        Assert.Equal("session.capabilities_changed", EventTypes.SessionCapabilitiesChanged);
        Assert.Contains(EventTypes.SessionCapabilitiesChanged, EventTypes.BridgeEvents);
        Assert.True(EventTypes.Matches(EventTypes.SessionCapabilitiesChanged, "session.*"));
    }
}

/// <summary>
/// Shim falso do Game Link por TCP (framing varint de <c>WriteDelimitedTo</c>/<c>ParseDelimitedFrom</c>): manda
/// <c>Hello</c> 1.0 com lado cliente, responde <c>LinkPing</c> e recusa comandos com <c>UNSUPPORTED</c>. Ao ser
/// descartado, manda <c>Goodbye</c>, fecha a conexão e espera a sessão sumir do bridge (o bridge é compartilhado
/// pelos testes da coleção).
/// </summary>
internal sealed class FakeShim : IAsyncDisposable
{
    public const string Game = "capstest";

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly ModBridgeClient _client;
    private readonly object _writeLock = new();
    private readonly Task _reader;
    private int _disposed;

    /// <summary>true = não responde a comandos (o bridge espera até o prazo dele).</summary>
    public bool IgnoreCommands { get; set; }

    private FakeShim(TcpClient tcp, NetworkStream stream, ModBridgeClient client, HelloAck ack)
    {
        _tcp = tcp;
        _stream = stream;
        _client = client;
        Ack = ack;
        _reader = Task.Factory.StartNew(
            ReadLoop,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    /// <summary>Resposta do bridge ao <c>Hello</c>.</summary>
    public HelloAck Ack { get; }

    /// <summary>Sessão criada para este shim (ex.: <c>capstest-1</c>).</summary>
    public string SessionId => Ack.SessionId;

    public static async Task<FakeShim> ConnectAsync(
        BridgeFixture bridge,
        IEnumerable<string> capabilities,
        CancellationToken ct)
    {
        var separator = bridge.GameLink.LastIndexOf(':');
        var host = bridge.GameLink[..separator];
        var port = int.Parse(bridge.GameLink[(separator + 1)..], CultureInfo.InvariantCulture);

        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(host, port, ct);
            var stream = tcp.GetStream();
            var hello = new Hello
            {
                // Shim 1.0: o bridge 1.1 aceita (mesmo major).
                ProtocolVersion = new ProtocolVersion { Major = 1, Minor = 0 },
                Game = Game,
                GameVersion = "1.0",
                Side = Side.Client,
                InstanceId = Guid.NewGuid().ToString("N"),
                ShimVersion = "teste",
                ProcessId = (uint)Environment.ProcessId,
            };
            hello.Capabilities.AddRange(capabilities.Select(ToCapability));
            new ShimMessage { Hello = hello }.WriteDelimitedTo(stream);
            await stream.FlushAsync(ct);

            var first = await Task.Run(() => BridgeMessage.Parser.ParseDelimitedFrom(stream), ct)
                .WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (first.MsgCase != BridgeMessage.MsgOneofCase.HelloAck)
            {
                throw new InvalidOperationException($"esperava HelloAck, veio {first.MsgCase}");
            }

            return new FakeShim(tcp, stream, bridge.Client, first.HelloAck);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>Protocolo 1.1: substitui as capacidades do link.</summary>
    public void SendCapabilities(IEnumerable<string> capabilities, string reason)
    {
        var update = new CapabilitiesUpdate { Reason = reason };
        update.Capabilities.AddRange(capabilities.Select(ToCapability));
        Send(new ShimMessage { Capabilities = update });
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Send(new ShimMessage { Goodbye = new Goodbye { Reason = "fim do teste" } });
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        _tcp.Dispose();
        try
        {
            await _reader.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
        }

        try
        {
            await TestUtil.PollAsync(
                async () => (await _client.ListSessionsAsync(CancellationToken.None)).All(s => s.Id != SessionId),
                TimeSpan.FromSeconds(5),
                CancellationToken.None);
        }
        catch (ModBridgeException)
        {
        }
    }

    private static Capability ToCapability(string name) => new() { Name = name, Version = 1 };

    private void Send(ShimMessage message)
    {
        lock (_writeLock)
        {
            message.WriteDelimitedTo(_stream);
            _stream.Flush();
        }
    }

    private void ReadLoop()
    {
        try
        {
            while (true)
            {
                var message = BridgeMessage.Parser.ParseDelimitedFrom(_stream);
                switch (message.MsgCase)
                {
                    case BridgeMessage.MsgOneofCase.Ping:
                        Send(new ShimMessage
                        {
                            Pong = new LinkPong { Nonce = message.Ping.Nonce, SentUs = message.Ping.SentUs },
                        });
                        break;
                    case BridgeMessage.MsgOneofCase.Command when IgnoreCommands:
                        // simula um jogo travado: o comando nunca é respondido
                        break;
                    case BridgeMessage.MsgOneofCase.Command:
                        Send(new ShimMessage
                        {
                            Result = new CommandResult
                            {
                                RequestId = message.Command.RequestId,
                                Code = ResultCode.Unsupported,
                                Message = "não suportado pelo shim falso",
                            },
                        });
                        break;
                    case BridgeMessage.MsgOneofCase.Goodbye:
                        return;
                }
            }
        }
        catch (Exception)
        {
            // Conexão fechada (fim do teste ou o bridge derrubou o link).
        }
    }
}
