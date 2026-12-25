using System.Diagnostics.CodeAnalysis;

namespace ModBridge.Llm;

/// <summary>Como chegar ao motor-llm: named pipe (o padrão, mais rápido) ou TCP local.</summary>
public sealed class LlmAddress
{
    /// <summary>Nome do pipe do motor (<c>\\.\pipe\motor-llm</c>).</summary>
    public const string DefaultPipeName = "motor-llm";

    /// <summary>Porta TCP do motor (só 127.0.0.1).</summary>
    public const int DefaultTcpPort = 47950;

    /// <summary>Variável de ambiente que escolhe o endereço: <c>pipe://nome</c> ou <c>tcp://host:porta</c>.</summary>
    public const string EnvironmentVariable = "MOTORLLM_ENDERECO";

    private LlmAddress(string? pipeName, string host, int port)
    {
        PipeName = pipeName;
        Host = host;
        Port = port;
    }

    /// <summary>Nome do pipe; <c>null</c> = TCP.</summary>
    public string? PipeName { get; }

    /// <summary>Host do TCP (vazio no pipe).</summary>
    public string Host { get; }

    /// <summary>Porta do TCP (0 no pipe).</summary>
    public int Port { get; }

    /// <summary>É um named pipe (e não TCP).</summary>
    public bool IsPipe => PipeName is not null;

    /// <summary>O URI que o gRPC usa (no pipe, o host é simbólico).</summary>
    internal Uri HttpUri => IsPipe ? new Uri("http://motor-llm.pipe") : new Uri($"http://{Host}:{Port}");

    /// <summary>O pipe padrão do motor (<c>pipe://motor-llm</c>).</summary>
    public static LlmAddress DefaultPipe => Pipe(DefaultPipeName);

    /// <summary>O TCP padrão do motor (<c>tcp://127.0.0.1:47950</c>).</summary>
    public static LlmAddress DefaultTcp => Tcp("127.0.0.1", DefaultTcpPort);

    /// <summary>Um named pipe local pelo nome (sem <c>\\.\pipe\</c>).</summary>
    public static LlmAddress Pipe(string name) => new(name, "", 0);

    /// <summary>Um endereço TCP.</summary>
    public static LlmAddress Tcp(string host, int port) => new(null, host, port);

    /// <summary>O endereço da variável <see cref="EnvironmentVariable"/>, se houver.</summary>
    public static LlmAddress? FromEnvironment() =>
        TryParse(Environment.GetEnvironmentVariable(EnvironmentVariable), out var a) ? a : null;

    /// <summary>Lê <c>pipe://nome</c> ou <c>tcp://host:porta</c>.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out LlmAddress? address)
    {
        address = null;
        var s = text?.Trim() ?? "";
        if (s.StartsWith("pipe://", StringComparison.OrdinalIgnoreCase))
        {
            var name = s["pipe://".Length..].Trim('/', '\\', ' ');
            if (name.Length > 0) address = Pipe(name);
        }
        else if (s.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase)
                 && Uri.TryCreate("http://" + s["tcp://".Length..], UriKind.Absolute, out var u) && u.Port > 0)
        {
            address = Tcp(u.Host, u.Port);
        }
        return address is not null;
    }

    /// <summary>O endereço no formato de <see cref="TryParse"/> (<c>pipe://nome</c> ou <c>tcp://host:porta</c>).</summary>
    public override string ToString() => IsPipe ? $"pipe://{PipeName}" : $"tcp://{Host}:{Port}";
}
