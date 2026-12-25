namespace ModBridge.Sdk;

/// <summary>Opções de conexão do <see cref="ModBridgeClient"/>.</summary>
public sealed class ModBridgeClientOptions
{
    /// <summary>
    /// Endereço do Control API (<c>pipe://nome</c> ou <c>tcp://host:porta</c>). Nulo = usa a variável
    /// <c>MODBRIDGE_CONTROL</c>; sem ela, tenta o pipe <c>modbridge-control</c> e depois
    /// <c>tcp://127.0.0.1:47900</c>.
    /// </summary>
    public string? Address { get; set; }

    /// <summary>Tempo máximo para abrir o named pipe (por conexão HTTP/2).</summary>
    public TimeSpan PipeConnectTimeout { get; set; } = TimeSpan.FromMilliseconds(750);

    /// <summary>Tempo máximo do Ping de verificação feito em <see cref="ModBridgeClient.ConnectAsync"/>.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Deadline padrão das chamadas unárias. <see cref="Timeout.InfiniteTimeSpan"/> = sem deadline.</summary>
    public TimeSpan DefaultCallTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Se verdadeiro, <see cref="ModBridgeClient.ConnectAsync"/> faz um Ping antes de devolver o cliente.</summary>
    public bool VerifyConnection { get; set; } = true;

    /// <summary>Tamanho máximo de mensagem recebida (bytes).</summary>
    public int MaxReceiveMessageSize { get; set; } = 32 * 1024 * 1024;

    /// <summary>
    /// Protocolo 1.1. Verdadeiro (padrão): as <see cref="GameSession"/> obtidas deste cliente atualizam
    /// <see cref="GameSession.Capabilities"/> sozinhas e disparam <see cref="GameSession.CapabilitiesChanged"/> quando
    /// o bridge publica <c>session.capabilities_changed</c>. Para isso o cliente abre, na primeira
    /// <see cref="ModBridgeClient.GetSessionAsync"/>, <b>uma</b> assinatura interna de eventos (só
    /// <c>session.capabilities_changed</c> e <c>session.closed</c>), compartilhada por todas as sessões e encerrada
    /// quando não houver mais sessões vivas ou o cliente for descartado. Falso: nenhuma assinatura interna; só
    /// <see cref="GameSession.RefreshAsync"/> atualiza as capacidades.
    /// </summary>
    public bool AutoRefreshCapabilities { get; set; } = true;

    internal ModBridgeClientOptions Clone() => (ModBridgeClientOptions)MemberwiseClone();
}
