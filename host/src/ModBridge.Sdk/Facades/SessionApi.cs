using Grpc.Core;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>Base das fachadas ligadas a uma sessão (Player, World, Npcs, Companions, Perception).</summary>
public abstract class SessionApi
{
    private protected SessionApi(GameSession session)
    {
        Session = session;
    }

    /// <summary>Sessão dona da fachada.</summary>
    public GameSession Session { get; }

    private protected RawClients Raw => Session.Client.Raw;

    private protected string SessionId => Session.Id;

    private protected Task<T> CallAsync<T>(
        Func<CallOptions, AsyncUnaryCall<T>> call,
        string? capability,
        CancellationToken ct) => Session.Client.InvokeAsync(call, capability, ct);

    private protected async Task<CommandReply> CommandAsync(
        Func<CallOptions, AsyncUnaryCall<CommandReply>> call,
        string? capability,
        CancellationToken ct)
    {
        var reply = await Session.Client.InvokeAsync(call, capability, ct).ConfigureAwait(false);
        return CommandReplies.EnsureOk(reply, capability);
    }

    private protected static long ToMs(TimeSpan value) =>
        value <= TimeSpan.Zero ? 0 : (long)Math.Ceiling(value.TotalMilliseconds);

    private protected static void CopyExtra(
        Google.Protobuf.Collections.MapField<string, Value> target,
        IReadOnlyDictionary<string, object?>? extra)
    {
        if (extra is null)
        {
            return;
        }

        foreach (var kv in extra)
        {
            target[kv.Key] = Value.From(kv.Value);
        }
    }
}

/// <summary>Ajudantes para <see cref="CommandReply"/>.</summary>
public static class CommandReplies
{
    /// <summary>Lança a exceção do SDK se o código não for OK; devolve a resposta caso contrário.</summary>
    public static CommandReply EnsureOk(CommandReply reply, string? capability = null)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.Code != ResultCode.Ok)
        {
            throw ModBridgeErrors.FromResultCode(reply.Code, reply.Message, capability);
        }

        return reply;
    }
}
