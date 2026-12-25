using System.Diagnostics.CodeAnalysis;

namespace ModBridge.Sdk;

/// <summary>Transporte usado para falar com o Control API do bridge.</summary>
public enum ControlTransport
{
    /// <summary>Named pipe (<c>\\.\pipe\nome</c> no Windows).</summary>
    Pipe,

    /// <summary>TCP (fallback, padrão <c>127.0.0.1:47900</c>).</summary>
    Tcp,
}

/// <summary>
/// Endereço do Control API do bridge. Formatos aceitos por <see cref="Parse"/>:
/// <c>pipe://nome</c>, <c>\\.\pipe\nome</c>, <c>tcp://host:porta</c> e <c>host:porta</c>.
/// </summary>
public sealed class ControlAddress : IEquatable<ControlAddress>
{
    /// <summary>Nome padrão do named pipe do Control API.</summary>
    public const string DefaultPipeName = "modbridge-control";

    /// <summary>Host padrão do fallback TCP.</summary>
    public const string DefaultTcpHost = "127.0.0.1";

    /// <summary>Porta padrão do fallback TCP.</summary>
    public const int DefaultTcpPort = 47900;

    /// <summary>Variável de ambiente lida pelo SDK quando nenhum endereço é informado.</summary>
    public const string EnvironmentVariable = "MODBRIDGE_CONTROL";

    private ControlAddress(ControlTransport transport, string pipeName, string host, int port)
    {
        Transport = transport;
        PipeName = pipeName;
        Host = host;
        Port = port;
    }

    /// <summary>Transporte (pipe ou TCP).</summary>
    public ControlTransport Transport { get; }

    /// <summary>Nome do pipe (vazio quando o transporte é TCP).</summary>
    public string PipeName { get; }

    /// <summary>Host TCP (vazio quando o transporte é pipe).</summary>
    public string Host { get; }

    /// <summary>Porta TCP (0 quando o transporte é pipe).</summary>
    public int Port { get; }

    /// <summary>Endereço padrão via named pipe.</summary>
    public static ControlAddress DefaultPipe => Pipe(DefaultPipeName);

    /// <summary>Endereço padrão via TCP.</summary>
    public static ControlAddress DefaultTcp => Tcp(DefaultTcpHost, DefaultTcpPort);

    /// <summary>Cria um endereço de named pipe.</summary>
    public static ControlAddress Pipe(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new ControlAddress(ControlTransport.Pipe, name.Trim(), string.Empty, 0);
    }

    /// <summary>Cria um endereço TCP.</summary>
    public static ControlAddress Tcp(string host, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        return new ControlAddress(ControlTransport.Tcp, string.Empty, host.Trim(), port);
    }

    /// <summary>Converte texto em endereço; lança <see cref="FormatException"/> se inválido.</summary>
    public static ControlAddress Parse(string text)
    {
        if (TryParse(text, out var address))
        {
            return address;
        }

        throw new FormatException(
            $"Endereço do Control API inválido: '{text}'. Use pipe://nome ou tcp://host:porta.");
    }

    /// <summary>Tenta converter texto em endereço.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out ControlAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var s = text.Trim();
        if (s.StartsWith("pipe://", StringComparison.OrdinalIgnoreCase))
        {
            var name = s["pipe://".Length..].Trim('/', '\\', ' ');
            if (name.Length == 0)
            {
                return false;
            }

            address = Pipe(name);
            return true;
        }

        if (s.StartsWith(@"\\", StringComparison.Ordinal))
        {
            const string marker = @"\pipe\";
            var idx = s.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return false;
            }

            var name = s[(idx + marker.Length)..];
            if (name.Length == 0)
            {
                return false;
            }

            address = Pipe(name);
            return true;
        }

        if (s.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
        {
            s = s["tcp://".Length..];
        }
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            s = s["http://".Length..];
        }

        s = s.TrimEnd('/');
        if (!Uri.TryCreate("tcp://" + s, UriKind.Absolute, out var uri) || uri.Port <= 0 || uri.Port > 65535
            || string.IsNullOrEmpty(uri.Host))
        {
            return false;
        }

        address = Tcp(uri.Host, uri.Port);
        return true;
    }

    /// <summary>URI HTTP/2 usada pelo <c>GrpcChannel</c>.</summary>
    internal Uri HttpUri => Transport == ControlTransport.Pipe
        ? new Uri("http://localhost")
        : new Uri($"http://{Host}:{Port}");

    /// <inheritdoc />
    public override string ToString() => Transport == ControlTransport.Pipe
        ? $"pipe://{PipeName}"
        : $"tcp://{Host}:{Port}";

    /// <inheritdoc />
    public bool Equals(ControlAddress? other) =>
        other is not null
        && other.Transport == Transport
        && string.Equals(other.PipeName, PipeName, StringComparison.OrdinalIgnoreCase)
        && string.Equals(other.Host, Host, StringComparison.OrdinalIgnoreCase)
        && other.Port == Port;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ControlAddress);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(
        Transport,
        PipeName.ToUpperInvariant(),
        Host.ToUpperInvariant(),
        Port);
}
