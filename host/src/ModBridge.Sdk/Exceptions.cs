using Grpc.Core;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>Erro base do SDK. Falhas gRPC do Control API viram subclasses desta exceção.</summary>
public class ModBridgeException : Exception
{
    /// <summary>Cria a exceção.</summary>
    public ModBridgeException(string message, Exception? innerException = null, StatusCode? statusCode = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    /// <summary>Status gRPC de origem, quando houver.</summary>
    public StatusCode? StatusCode { get; }
}

/// <summary>Sessão, entidade ou recurso inexistente (<c>NOT_FOUND</c>).</summary>
public sealed class ModBridgeNotFoundException : ModBridgeException
{
    /// <summary>Cria a exceção.</summary>
    public ModBridgeNotFoundException(string message, Exception? innerException = null)
        : base(message, innerException, Grpc.Core.StatusCode.NotFound)
    {
    }
}

/// <summary>Bridge, sessão ou lado do jogo indisponível (<c>UNAVAILABLE</c>).</summary>
public sealed class ModBridgeUnavailableException : ModBridgeException
{
    /// <summary>Cria a exceção.</summary>
    public ModBridgeUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException, Grpc.Core.StatusCode.Unavailable)
    {
    }
}

/// <summary>A sessão não declarou a capacidade exigida pelo comando (<c>UNIMPLEMENTED</c>).</summary>
public sealed class CapabilityMissingException : ModBridgeException
{
    /// <summary>Cria a exceção.</summary>
    public CapabilityMissingException(string? capability, string? message = null, Exception? innerException = null)
        : base(
            message ?? (capability is null
                ? "Capacidade ausente na sessão."
                : $"Capacidade '{capability}' ausente na sessão."),
            innerException,
            Grpc.Core.StatusCode.Unimplemented)
    {
        Capability = capability;
    }

    /// <summary>Nome da capacidade ausente, quando conhecido (ex.: <c>player.movement</c>).</summary>
    public string? Capability { get; }
}

/// <summary>O comando expirou (<c>DEADLINE_EXCEEDED</c>).</summary>
public sealed class ModBridgeTimeoutException : ModBridgeException
{
    /// <summary>Cria a exceção.</summary>
    public ModBridgeTimeoutException(string message, Exception? innerException = null)
        : base(message, innerException, Grpc.Core.StatusCode.DeadlineExceeded)
    {
    }
}

/// <summary>Argumento inválido (<c>INVALID_ARGUMENT</c>).</summary>
public sealed class ModBridgeInvalidArgumentException : ModBridgeException
{
    /// <summary>Cria a exceção.</summary>
    public ModBridgeInvalidArgumentException(string message, Exception? innerException = null)
        : base(message, innerException, Grpc.Core.StatusCode.InvalidArgument)
    {
    }
}

/// <summary>
/// Pré-condição falhou (<c>FAILED_PRECONDITION</c>), ex.: <c>session</c> vazio com zero ou várias sessões.
/// </summary>
public sealed class ModBridgeFailedPreconditionException : ModBridgeException
{
    /// <summary>Cria a exceção.</summary>
    public ModBridgeFailedPreconditionException(string message, Exception? innerException = null)
        : base(message, innerException, Grpc.Core.StatusCode.FailedPrecondition)
    {
    }
}

/// <summary>Converte erros gRPC e <see cref="ResultCode"/> em exceções do SDK (docs/CONTRACTS.md, seção 7).</summary>
public static class ModBridgeErrors
{
    /// <summary>Mapeia um <see cref="RpcException"/> para a exceção correspondente do SDK.</summary>
    /// <param name="exception">Erro gRPC.</param>
    /// <param name="capability">Capacidade usada pelo comando (preenche <see cref="CapabilityMissingException.Capability"/>).</param>
    /// <param name="ct">Token da chamada; <c>CANCELLED</c> com token cancelado vira <see cref="OperationCanceledException"/>.</param>
    public static Exception FromRpc(RpcException exception, string? capability = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var detail = string.IsNullOrWhiteSpace(exception.Status.Detail)
            ? exception.StatusCode.ToString()
            : exception.Status.Detail;

        return exception.StatusCode switch
        {
            Grpc.Core.StatusCode.NotFound => new ModBridgeNotFoundException(detail, exception),
            Grpc.Core.StatusCode.Unavailable => new ModBridgeUnavailableException(detail, exception),
            Grpc.Core.StatusCode.Unimplemented =>
                new CapabilityMissingException(capability ?? GuessCapability(detail), detail, exception),
            Grpc.Core.StatusCode.DeadlineExceeded => new ModBridgeTimeoutException(detail, exception),
            Grpc.Core.StatusCode.InvalidArgument => new ModBridgeInvalidArgumentException(detail, exception),
            Grpc.Core.StatusCode.FailedPrecondition => new ModBridgeFailedPreconditionException(detail, exception),
            Grpc.Core.StatusCode.Cancelled when ct.IsCancellationRequested =>
                new OperationCanceledException(detail, exception, ct),
            _ => new ModBridgeException(detail, exception, exception.StatusCode),
        };
    }

    /// <summary>Mapeia um <see cref="ResultCode"/> diferente de OK para exceção.</summary>
    public static ModBridgeException FromResultCode(ResultCode code, string? message, string? capability = null)
    {
        var detail = string.IsNullOrWhiteSpace(message) ? code.ToString() : message;
        return code switch
        {
            ResultCode.NotFound => new ModBridgeNotFoundException(detail),
            ResultCode.Unsupported => new CapabilityMissingException(capability ?? GuessCapability(detail), detail),
            ResultCode.InvalidArgument => new ModBridgeInvalidArgumentException(detail),
            ResultCode.Timeout => new ModBridgeTimeoutException(detail),
            ResultCode.Unavailable => new ModBridgeUnavailableException(detail),
            _ => new ModBridgeException(detail, null, Grpc.Core.StatusCode.Internal),
        };
    }

    private static string? GuessCapability(string? detail)
    {
        if (string.IsNullOrEmpty(detail))
        {
            return null;
        }

        string? best = null;
        foreach (var name in CapabilityNames.All)
        {
            if (detail.Contains(name, StringComparison.OrdinalIgnoreCase)
                && (best is null || name.Length > best.Length))
            {
                best = name;
            }
        }

        return best;
    }
}
