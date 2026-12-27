using Grpc.Core;
using Grpc.Net.Client;
using Proto = ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Clientes gRPC gerados, para quem precisa da API crua (mesmo canal do <see cref="ModBridgeClient"/>).
/// Erros aqui chegam como <see cref="RpcException"/>; use <see cref="ModBridgeClient.InvokeAsync{T}"/>
/// para obter o mapeamento para as exceções do SDK.
/// </summary>
public sealed class RawClients
{
    internal RawClients(GrpcChannel channel)
    {
        Channel = channel;
        CallInvoker = channel.CreateCallInvoker();
        Session = new Proto.Session.SessionClient(CallInvoker);
        Player = new Proto.Player.PlayerClient(CallInvoker);
        World = new Proto.World.WorldClient(CallInvoker);
        Npc = new Proto.Npc.NpcClient(CallInvoker);
        Companion = new Proto.Companion.CompanionClient(CallInvoker);
        Perception = new Proto.Perception.PerceptionClient(CallInvoker);
        Input = new Proto.Input.InputClient(CallInvoker);
        Media = new Proto.Media.MediaClient(CallInvoker);
        Events = new Proto.Events.EventsClient(CallInvoker);
        Coop = new Proto.Coop.CoopClient(CallInvoker);
        Vr = new Proto.Vr.VrClient(CallInvoker);
    }

    /// <summary>Canal gRPC (pipe ou TCP).</summary>
    public GrpcChannel Channel { get; }

    /// <summary>Invocador de chamadas do canal.</summary>
    public CallInvoker CallInvoker { get; }

    /// <summary>Serviço <c>Session</c>.</summary>
    public Proto.Session.SessionClient Session { get; }

    /// <summary>Serviço <c>Player</c>.</summary>
    public Proto.Player.PlayerClient Player { get; }

    /// <summary>Serviço <c>World</c>.</summary>
    public Proto.World.WorldClient World { get; }

    /// <summary>Serviço <c>Npc</c>.</summary>
    public Proto.Npc.NpcClient Npc { get; }

    /// <summary>Serviço <c>Companion</c>.</summary>
    public Proto.Companion.CompanionClient Companion { get; }

    /// <summary>Serviço <c>Perception</c>.</summary>
    public Proto.Perception.PerceptionClient Perception { get; }

    /// <summary>Serviço <c>Input</c> (bridge).</summary>
    public Proto.Input.InputClient Input { get; }

    /// <summary>Serviço <c>Media</c> (bridge).</summary>
    public Proto.Media.MediaClient Media { get; }

    /// <summary>Serviço <c>Events</c>.</summary>
    public Proto.Events.EventsClient Events { get; }

    /// <summary>Serviço <c>Coop</c> (a sala entre computadores, protocolo 1.11).</summary>
    public Proto.Coop.CoopClient Coop { get; }

    /// <summary>Serviço <c>Vr</c> (protocolo 1.13).</summary>
    public Proto.Vr.VrClient Vr { get; }
}
