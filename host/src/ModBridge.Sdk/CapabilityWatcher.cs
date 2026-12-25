namespace ModBridge.Sdk;

/// <summary>
/// Atualização automática de <see cref="GameSession.Capabilities"/> (protocolo 1.1, docs/CONTRACTS.md §13.1).
/// </summary>
/// <remarks>
/// <para>
/// Um por <see cref="ModBridgeClient"/> (só com <see cref="ModBridgeClientOptions.AutoRefreshCapabilities"/>). Abre
/// <b>uma</b> assinatura interna de eventos (<c>session.capabilities_changed</c> e <c>session.closed</c>, todas as
/// sessões) quando a primeira <see cref="GameSession"/> é registrada; a cada <c>session.capabilities_changed</c>,
/// chama <see cref="GameSession.RefreshCoreAsync"/> nas sessões com aquele ID (as capacidades completas, com
/// versão e parâmetros, vêm do <c>GetCapabilities</c>; o evento só traz nomes).
/// </para>
/// <para>
/// As sessões são guardadas por referência fraca (a assinatura não segura sessões que o código largou). A
/// assinatura para quando não há mais sessões vivas (verificado a cada evento), quando o cliente é descartado,
/// e é reaberta com backoff (0,25 s até 5 s) se a stream cair. Ao (re)abrir, todas as sessões são recarregadas
/// uma vez, porque mudanças enquanto a stream estava fechada não chegam como evento.
/// </para>
/// <para>
/// Corrida entre abrir uma sessão e um evento: <see cref="Stamp"/> muda a cada (re)abertura e a cada evento de
/// mudança. <see cref="ModBridgeClient.GetSessionAsync"/> lê o carimbo antes de buscar as capacidades e o passa
/// a <see cref="Register"/>; se ele mudou nesse meio-tempo, a sessão é recarregada logo após o registro.
/// </para>
/// </remarks>
internal sealed class CapabilityWatcher : IDisposable
{
    private const string ReopenedReason = "assinatura de eventos (re)aberta";
    private const string RaceReason = "capacidades mudaram enquanto a sessão era aberta";

    private static readonly TimeSpan MinBackoff = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(5);

    private readonly ModBridgeClient _client;
    private readonly object _gate = new();
    private readonly List<WeakReference<GameSession>> _sessions = [];
    private CancellationTokenSource? _cts;
    private long _generation;
    private bool _running;
    private bool _disposed;
    private long _stamp;

    internal CapabilityWatcher(ModBridgeClient client)
    {
        _client = client;
    }

    /// <summary>Muda a cada (re)abertura da assinatura e a cada <c>session.capabilities_changed</c> recebido.</summary>
    internal long Stamp => Interlocked.Read(ref _stamp);

    /// <summary>
    /// Passa a manter <paramref name="session"/> atualizada (inicia a assinatura se preciso).
    /// <paramref name="stampBeforeFetch"/> = <see cref="Stamp"/> lido antes de buscar as capacidades da sessão.
    /// </summary>
    internal void Register(GameSession session, long stampBeforeFetch)
    {
        bool stale;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            PruneLocked(null);
            _sessions.Add(new WeakReference<GameSession>(session));
            if (!_running)
            {
                _running = true;
                var generation = ++_generation;
                var cts = new CancellationTokenSource();
                _cts = cts;
                var token = cts.Token;
                _ = Task.Run(() => RunAsync(generation, token), CancellationToken.None);
            }

            stale = Interlocked.Read(ref _stamp) != stampBeforeFetch;
        }

        if (stale)
        {
            _ = RefreshQuietlyAsync(session, RaceReason, CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _running = false;
            _sessions.Clear();
            cts = _cts;
            _cts = null;
        }

        // O CTS não é descartado (sem timer nem WaitHandle): a tarefa da assinatura ainda pode observar o token.
        try
        {
            cts?.Cancel();
        }
        catch (AggregateException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunAsync(long generation, CancellationToken ct)
    {
        var backoff = MinBackoff;
        try
        {
            while (KeepRunning(generation))
            {
                try
                {
                    var filter = new EventFilter
                    {
                        Types = [EventTypes.SessionCapabilitiesChanged, EventTypes.SessionClosed],
                    };
                    var subscription = await _client.Events.OpenAsync(filter, ct).ConfigureAwait(false);
                    await using (subscription.ConfigureAwait(false))
                    {
                        backoff = MinBackoff;
                        Interlocked.Increment(ref _stamp);
                        RefreshMatching(null, ReopenedReason, ct);
                        await foreach (var e in subscription.ReadAllAsync(ct).ConfigureAwait(false))
                        {
                            if (e.Is(EventTypes.SessionCapabilitiesChanged))
                            {
                                Interlocked.Increment(ref _stamp);
                                var reason = e.GetString("reason");
                                RefreshMatching(
                                    e.Session,
                                    string.IsNullOrWhiteSpace(reason) ? EventTypes.SessionCapabilitiesChanged : reason,
                                    ct);
                            }
                            else if (e.Is(EventTypes.SessionClosed))
                            {
                                Forget(e.Session);
                            }

                            if (!KeepRunning(generation))
                            {
                                return;
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    // Cliente (canal gRPC) descartado.
                    return;
                }
                catch (Exception)
                {
                    // Bridge fora do ar ou stream interrompida: tenta de novo com backoff.
                }

                await Task.Delay(backoff, ct).ConfigureAwait(false);
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            lock (_gate)
            {
                if (_generation == generation)
                {
                    _running = false;
                }
            }
        }
    }

    /// <summary>Continua? Para (e libera um novo início) quando não há sessões vivas.</summary>
    private bool KeepRunning(long generation)
    {
        lock (_gate)
        {
            if (_disposed || _generation != generation)
            {
                return false;
            }

            PruneLocked(null);
            if (_sessions.Count > 0)
            {
                return true;
            }

            _running = false;
            return false;
        }
    }

    /// <summary>Recarrega (em paralelo, sem esperar) as sessões com o ID dado (nulo = todas).</summary>
    private void RefreshMatching(string? sessionId, string reason, CancellationToken ct)
    {
        List<GameSession> targets = [];
        lock (_gate)
        {
            PruneLocked(null);
            foreach (var weak in _sessions)
            {
                if (weak.TryGetTarget(out var session)
                    && (sessionId is null || string.Equals(session.Id, sessionId, StringComparison.Ordinal)))
                {
                    targets.Add(session);
                }
            }
        }

        foreach (var session in targets)
        {
            _ = RefreshQuietlyAsync(session, reason, ct);
        }
    }

    private async Task RefreshQuietlyAsync(GameSession session, string reason, CancellationToken ct)
    {
        try
        {
            await session.RefreshCoreAsync(reason, ct).ConfigureAwait(false);
        }
        catch (ModBridgeNotFoundException)
        {
            // A sessão acabou (o session.closed pode ter passado com a stream fechada).
            Forget(session.Id);
        }
        catch (Exception)
        {
            // Melhor esforço: bridge fora do ar, cliente descartado ou exceção de um assinante de
            // GameSession.CapabilitiesChanged. RefreshAsync continua disponível para quem precisar.
        }
    }

    /// <summary>Para de acompanhar as sessões com este ID (sessão encerrada).</summary>
    private void Forget(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            PruneLocked(sessionId);
        }
    }

    /// <summary>Tira referências mortas e, se <paramref name="forgetSessionId"/> não for nulo, as dessa sessão.</summary>
    private void PruneLocked(string? forgetSessionId)
    {
        _sessions.RemoveAll(weak =>
            !weak.TryGetTarget(out var session)
            || (forgetSessionId is not null && string.Equals(session.Id, forgetSessionId, StringComparison.Ordinal)));
    }
}
