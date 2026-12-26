using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ModBridge.Mcp.Rpc;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.Mcp.Tests;

/// <summary>Projeto temporário (criado com <see cref="ScriptProject.Create"/>), apagado no fim.</summary>
internal sealed class TempProject : IDisposable
{
    public TempProject(string name = "teste-mcp", string? language = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "modbridge-mcp-tests", Guid.NewGuid().ToString("N"));
        ScriptProject.Create(Root, name, null, language);
    }

    public string Root { get; }

    /// <summary>Grava um arquivo (caminho relativo com <c>/</c>) e devolve o caminho completo.</summary>
    public string Write(string relativePath, string text)
    {
        var path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ReplaceLineEndings("\n"), new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// Servidor MCP do projeto isolado da máquina: Studio "fechado" e bridge do jogo num pipe que não existe (as
    /// ferramentas que olham o jogo caem no "sem jogo conectado" depressa).
    /// </summary>
    public ModBridgeMcpServer Server() =>
        new(new McpProjectContext(Root)
        {
            StudioReader = () => new StudioSnapshot(false, null, true, null),
            ControlAddressOverride = "pipe://modbridge-mcp-tests-sem-bridge-" + Guid.NewGuid().ToString("N")[..8],
        });

    public void Dispose()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}

/// <summary>Utilitários dos testes do MCP.</summary>
internal static class McpTest
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Chama uma ferramenta direto no protocolo (sem streams) e devolve (isError, resultado em JSON).</summary>
    public static async Task<(bool IsError, JsonObject Result)> CallAsync(McpServer server, string tool, JsonObject? arguments = null)
    {
        var response = await server.HandleMessageAsync(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
                ["params"] = new JsonObject
                {
                    ["name"] = tool,
                    ["arguments"] = arguments ?? new JsonObject(),
                },
            },
            Ct);
        var obj = Assert.IsType<JsonObject>(response);
        Assert.Null(obj["error"]);
        return ParseToolResult(obj);
    }

    /// <summary>Lê o resultado de um <c>tools/call</c> (o texto do primeiro bloco é JSON).</summary>
    public static (bool IsError, JsonObject Result) ParseToolResult(JsonObject response)
    {
        var result = Assert.IsType<JsonObject>(response["result"]);
        var isError = result["isError"]?.GetValue<bool>() ?? false;
        var content = Assert.IsType<JsonArray>(result["content"]);
        var block = Assert.IsType<JsonObject>(content[0]);
        Assert.Equal("text", block["type"]?.GetValue<string>());
        var text = block["text"]!.GetValue<string>();
        return (isError, Assert.IsType<JsonObject>(JsonNode.Parse(text)));
    }

    /// <summary>Linha e coluna (1-based) da primeira ocorrência de <paramref name="marker"/>.</summary>
    public static (int Line, int Column) Find(string text, string marker)
    {
        text = text.ReplaceLineEndings("\n");
        var index = text.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(index >= 0, $"'{marker}' não encontrado");
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return (line, index - lineStart + 1);
    }

    /// <summary>Textos de um array JSON.</summary>
    public static List<string> Strings(JsonNode? node) =>
        node is JsonArray array
            ? array.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString() ?? string.Empty).ToList()
            : [];
}

/// <summary>
/// Stream em memória de mão única: o que é escrito sai na leitura, na ordem; <see cref="Complete"/> = fim da entrada.
/// Dois deles fazem o par stdin/stdout do servidor nos testes.
/// </summary>
internal sealed class InMemoryPipe : Stream
{
    private readonly Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>();
    private byte[] _current = [];
    private int _offset;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public void Complete() => _channel.Writer.TryComplete();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (_offset >= _current.Length)
        {
            if (!await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return 0;
            }

            if (_channel.Reader.TryRead(out var next))
            {
                _current = next;
                _offset = 0;
            }
        }

        var count = Math.Min(buffer.Length, _current.Length - _offset);
        _current.AsMemory(_offset, count).CopyTo(buffer);
        _offset += count;
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _channel.Writer.TryWrite(buffer.ToArray());
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Write(buffer, offset, count);
        return Task.CompletedTask;
    }

    public override void Write(byte[] buffer, int offset, int count) => _channel.Writer.TryWrite(buffer.AsSpan(offset, count).ToArray());

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>Cliente MCP mínimo dos testes: fala com o servidor por dois <see cref="InMemoryPipe"/>, uma mensagem por linha.</summary>
internal sealed class McpTestClient : IAsyncDisposable
{
    private readonly InMemoryPipe _toServer = new();
    private readonly InMemoryPipe _fromServer = new();
    private readonly StreamReader _reader;
    private readonly Task _server;
    private int _nextId;

    public McpTestClient(Func<Stream, Stream, CancellationToken, Task> runServer)
    {
        _reader = new StreamReader(_fromServer, new UTF8Encoding(false));
        _server = runServer(_toServer, _fromServer, CancellationToken.None);
    }

    public Task ServerTask => _server;

    public Task SendAsync(JsonObject message) => SendRawAsync(message.ToJsonString());

    public async Task SendRawAsync(string line)
    {
        Assert.DoesNotContain('\n', line);
        await _toServer.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
    }

    /// <summary>Próxima mensagem do servidor (falha se não vier no tempo).</summary>
    public async Task<JsonObject> ReadAsync(TimeSpan? timeout = null)
    {
        var line = await _reader.ReadLineAsync().WaitAsync(timeout ?? TimeSpan.FromSeconds(60));
        Assert.NotNull(line);
        return Assert.IsType<JsonObject>(JsonNode.Parse(line));
    }

    /// <summary>Manda um pedido e espera a resposta com o mesmo id (as outras mensagens são ignoradas).</summary>
    public async Task<JsonObject> RequestAsync(string method, JsonObject? parameters = null, TimeSpan? timeout = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        await SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters ?? new JsonObject(),
        });
        while (true)
        {
            var message = await ReadAsync(timeout);
            if (message["id"] is JsonValue value && value.TryGetValue<int>(out var got) && got == id)
            {
                return message;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _toServer.Complete();
        try
        {
            await _server.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
        }

        _fromServer.Complete();
        _reader.Dispose();
    }
}
