namespace ModBridge.Sdk;

/// <summary>Resultado de um Ping.</summary>
/// <param name="RoundTrip">Ida e volta medida no host (host → bridge [→ jogo] → host).</param>
/// <param name="LinkRoundTrip">
/// RTT bridge ↔ jogo medido pelo bridge com LinkPing (respondido na thread de rede do jogo, sem esperar tick).
/// Zero quando o Ping não tem sessão.
/// </param>
/// <param name="BridgeTimeUs">Relógio do bridge na resposta (Unix epoch, µs).</param>
/// <param name="Session">Sessão pingada (vazio = só o bridge).</param>
public sealed record PingResult(TimeSpan RoundTrip, TimeSpan LinkRoundTrip, long BridgeTimeUs, string Session)
{
    /// <summary>Estimativa do trecho host ↔ bridge (ida e volta total menos o RTT do link).</summary>
    public TimeSpan HostToBridge => RoundTrip > LinkRoundTrip ? RoundTrip - LinkRoundTrip : TimeSpan.Zero;

    /// <summary>O Ping incluiu o jogo?</summary>
    public bool IncludesGame => !string.IsNullOrEmpty(Session);

    /// <inheritdoc />
    public override string ToString() => IncludesGame
        ? $"ping {Session}: {RoundTrip.TotalMilliseconds:0.000} ms (link {LinkRoundTrip.TotalMilliseconds:0.000} ms)"
        : $"ping bridge: {RoundTrip.TotalMilliseconds:0.000} ms";
}
