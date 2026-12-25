using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModBridge.Mcp.Rpc;

/// <summary>Nome, versão e instruções do servidor (resposta do <c>initialize</c>).</summary>
/// <param name="Name">Nome técnico (ex.: <c>modbridge</c>).</param>
/// <param name="Title">Nome para humanos.</param>
/// <param name="Version">Versão.</param>
/// <param name="Instructions">Como usar as ferramentas (vai para o contexto da IA; nulo = nenhuma).</param>
public sealed record McpServerInfo(string Name, string Title, string Version, string? Instructions);

/// <summary>
/// O mínimo do Model Context Protocol sobre stdio, feito à mão: JSON-RPC 2.0, uma mensagem JSON por linha (UTF-8, sem
/// quebras dentro), com <c>initialize</c>, <c>notifications/initialized</c>, <c>ping</c>, <c>tools/list</c>,
/// <c>tools/call</c> e <c>notifications/cancelled</c> (listas vazias para <c>resources/*</c> e <c>prompts/list</c>).
/// Os pedidos rodam em paralelo (um <c>parar_projeto</c> pode chegar durante um <c>rodar_projeto</c>); as respostas são
/// escritas uma de cada vez. Erros de ferramenta voltam como resultado com <c>isError</c>; protocolo errado volta como
/// erro JSON-RPC. Nada além das respostas é escrito na saída.
/// </summary>
public sealed class McpServer
{
    /// <summary>Versão mais nova do protocolo que este servidor conhece (resposta quando o cliente pede outra).</summary>
    public const string LatestProtocolVersion = "2025-11-25";

    /// <summary>Versões aceitas (o cliente pedindo uma delas recebe a mesma).</summary>
    public static IReadOnlyList<string> SupportedProtocolVersions { get; } =
        ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    /// <summary>Códigos de erro JSON-RPC usados.</summary>
    public static class ErrorCodes
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
    }

    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly McpServerInfo _info;
    private readonly List<McpTool> _tools;
    private readonly Dictionary<string, McpTool> _byName;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, Task> _running = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private Stream? _output;
    private long _taskCounter;
    private string _protocolVersion = LatestProtocolVersion;

    /// <summary>Cria o servidor.</summary>
    /// <param name="info">Identificação do servidor.</param>
    /// <param name="tools">Ferramentas, na ordem em que aparecem no <c>tools/list</c>.</param>
    /// <param name="log">Diagnóstico (nunca na saída do protocolo); nulo = nada.</param>
    public McpServer(McpServerInfo info, IEnumerable<McpTool> tools, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(tools);
        _info = info;
        _tools = tools.ToList();
        _byName = new Dictionary<string, McpTool>(StringComparer.Ordinal);
        foreach (var tool in _tools)
        {
            if (!_byName.TryAdd(tool.Name, tool))
            {
                throw new ArgumentException($"Ferramenta repetida: {tool.Name}", nameof(tools));
            }
        }

        _log = log ?? (_ => { });
    }

    /// <summary>Ferramentas registradas.</summary>
    public IReadOnlyList<McpTool> Tools => _tools;

    /// <summary>Versão do protocolo combinada no <c>initialize</c>.</summary>
    public string ProtocolVersion => Volatile.Read(ref _protocolVersion);

    /// <summary>
    /// Lê mensagens de <paramref name="input"/> (uma por linha) e escreve as respostas em <paramref name="output"/> até o
    /// fim da entrada (o cliente fechou) ou <paramref name="ct"/>. No fim, cancela o que ainda estiver rodando e espera
    /// um pouco essas tarefas terminarem.
    /// </summary>
    public async Task RunAsync(Stream input, Stream output, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
        using var reader = new StreamReader(input, s_utf8, detectEncodingFromByteOrderMarks: true, bufferSize: 16 * 1024, leaveOpen: true);
        while (!ct.IsCancellationRequested)
        {
            string? line;
            try
            {
                // WaitAsync: a leitura do stdin de verdade não se cancela sozinha.
                line = await reader.ReadLineAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException ex)
            {
                _log("entrada fechada: " + ex.Message);
                break;
            }

            if (line is null)
            {
                _log("fim da entrada (o cliente fechou o stdin).");
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var text = line;
            var taskId = Interlocked.Increment(ref _taskCounter);
            var task = Task.Run(() => ProcessLineAsync(text, ct), CancellationToken.None);
            _running[taskId] = task;
            _ = task.ContinueWith(
                finished => _running.TryRemove(taskId, out var removed),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        foreach (var cts in _inFlight.Values)
        {
            TryCancel(cts);
        }

        try
        {
            await Task.WhenAll(_running.Values.ToArray()).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log("algumas chamadas não terminaram bem ao encerrar: " + ex.Message);
        }
    }

    /// <summary>
    /// Trata uma mensagem já lida (objeto ou lote) e devolve a resposta (nulo para notificações). Usado pelo laço e
    /// pelos testes.
    /// </summary>
    public async Task<JsonNode?> HandleMessageAsync(JsonNode? message, CancellationToken ct = default)
    {
        if (message is JsonArray batch)
        {
            if (batch.Count == 0)
            {
                return Error(null, ErrorCodes.InvalidRequest, "Lote vazio.");
            }

            var tasks = batch.Select(item => HandleSingleAsync(item, ct)).ToArray();
            var responses = await Task.WhenAll(tasks).ConfigureAwait(false);
            var array = new JsonArray();
            foreach (var response in responses)
            {
                if (response is not null)
                {
                    array.Add(response);
                }
            }

            return array.Count == 0 ? null : array;
        }

        return await HandleSingleAsync(message, ct).ConfigureAwait(false);
    }

    private async Task ProcessLineAsync(string line, CancellationToken ct)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(line);
        }
        catch (JsonException ex)
        {
            _log("mensagem não é JSON: " + ex.Message);
            await WriteAsync(Error(null, ErrorCodes.ParseError, "JSON inválido: " + ex.Message)).ConfigureAwait(false);
            return;
        }

        JsonNode? response;
        try
        {
            response = await HandleMessageAsync(message, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log("falha inesperada: " + ex);
            response = Error(IdOf(message as JsonObject), ErrorCodes.InternalError, "Erro interno: " + ex.Message);
        }

        if (response is not null)
        {
            await WriteAsync(response).ConfigureAwait(false);
        }
    }

    private async Task<JsonNode?> HandleSingleAsync(JsonNode? message, CancellationToken ct)
    {
        if (message is not JsonObject obj)
        {
            return Error(null, ErrorCodes.InvalidRequest, "Pedido inválido: esperado um objeto JSON-RPC.");
        }

        var isNotification = !obj.ContainsKey("id");
        var id = IdOf(obj);
        var method = StringOf(obj["method"]);
        if (method is null)
        {
            // Resposta do cliente a um pedido nosso (não fazemos nenhum) ou lixo: ignora respostas, recusa o resto.
            if (obj.ContainsKey("result") || obj.ContainsKey("error") || isNotification)
            {
                return null;
            }

            return Error(id, ErrorCodes.InvalidRequest, "Pedido inválido: falta 'method'.");
        }

        var parameters = obj["params"] as JsonObject;
        JsonNode? response;
        switch (method)
        {
            case "initialize":
                response = Result(id, Initialize(parameters));
                break;
            case "notifications/initialized":
            case "initialized":
                return null;
            case "notifications/cancelled":
                CancelRequest(parameters);
                return null;
            case "ping":
                response = Result(id, new JsonObject());
                break;
            case "tools/list":
                response = Result(id, ListTools());
                break;
            case "tools/call":
                response = await CallToolAsync(id, parameters, ct).ConfigureAwait(false);
                break;
            case "resources/list":
                response = Result(id, new JsonObject { ["resources"] = new JsonArray() });
                break;
            case "resources/templates/list":
                response = Result(id, new JsonObject { ["resourceTemplates"] = new JsonArray() });
                break;
            case "prompts/list":
                response = Result(id, new JsonObject { ["prompts"] = new JsonArray() });
                break;
            case "logging/setLevel":
                response = Result(id, new JsonObject());
                break;
            default:
                if (isNotification)
                {
                    return null; // notificação desconhecida: ignora
                }

                response = Error(id, ErrorCodes.MethodNotFound, $"Método não suportado: {method}");
                break;
        }

        return isNotification ? null : response;
    }

    private JsonObject Initialize(JsonObject? parameters)
    {
        var requested = StringOf(parameters?["protocolVersion"]);
        var version = requested is not null && SupportedProtocolVersions.Contains(requested, StringComparer.Ordinal)
            ? requested
            : LatestProtocolVersion;
        Volatile.Write(ref _protocolVersion, version);

        var client = parameters?["clientInfo"] as JsonObject;
        _log($"initialize: cliente {StringOf(client?["name"]) ?? "?"} {StringOf(client?["version"]) ?? string.Empty}, protocolo pedido {requested ?? "?"}, combinado {version}.");

        var result = new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = _info.Name,
                ["title"] = _info.Title,
                ["version"] = _info.Version,
            },
        };
        if (!string.IsNullOrWhiteSpace(_info.Instructions))
        {
            result["instructions"] = _info.Instructions;
        }

        return result;
    }

    private JsonObject ListTools()
    {
        var tools = new JsonArray();
        foreach (var tool in _tools)
        {
            var entry = new JsonObject
            {
                ["name"] = tool.Name,
            };
            if (!string.IsNullOrWhiteSpace(tool.Title))
            {
                entry["title"] = tool.Title;
            }

            entry["description"] = tool.Description;
            entry["inputSchema"] = tool.InputSchema.DeepClone();
            entry["annotations"] = new JsonObject
            {
                ["title"] = tool.Title ?? tool.Name,
                ["readOnlyHint"] = tool.ReadOnly,
                ["destructiveHint"] = false,
                ["idempotentHint"] = tool.ReadOnly,
                ["openWorldHint"] = false,
            };
            tools.Add(entry);
        }

        return new JsonObject { ["tools"] = tools };
    }

    private async Task<JsonNode?> CallToolAsync(JsonNode? id, JsonObject? parameters, CancellationToken ct)
    {
        var name = StringOf(parameters?["name"]);
        if (name is null || !_byName.TryGetValue(name, out var tool))
        {
            return Error(id, ErrorCodes.InvalidParams, $"Ferramenta desconhecida: {name ?? "(sem nome)"}. Veja tools/list.");
        }

        var rawArgs = parameters?["arguments"];
        if (rawArgs is not null and not JsonObject)
        {
            return Error(id, ErrorCodes.InvalidParams, "'arguments' precisa ser um objeto.");
        }

        var args = new ToolArguments((rawArgs as JsonObject)?.DeepClone() as JsonObject);
        var key = KeyOf(id);
        using var clientCancel = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, clientCancel.Token);
        linked.CancelAfter(tool.Timeout);
        if (key is not null)
        {
            _inFlight[key] = clientCancel;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var value = await tool.Handler(args, linked.Token).ConfigureAwait(false);
            _log($"{tool.Name}: ok em {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms.");
            return Result(id, ToolResult(value, isError: false));
        }
        catch (McpToolException ex)
        {
            _log($"{tool.Name}: {ex.Message}");
            var payload = new JsonObject { ["erro"] = ex.Message };
            if (ex.Details is not null)
            {
                foreach (var (k, v) in ex.Details)
                {
                    payload[k] = v?.DeepClone();
                }
            }

            return Result(id, ToolResult(payload, isError: true));
        }
        catch (OperationCanceledException) when (clientCancel.IsCancellationRequested || ct.IsCancellationRequested)
        {
            // Cancelado pelo cliente (notifications/cancelled) ou servidor encerrando: sem resposta.
            _log($"{tool.Name}: cancelado.");
            return null;
        }
        catch (OperationCanceledException)
        {
            var seconds = tool.Timeout.TotalSeconds;
            _log($"{tool.Name}: tempo limite ({seconds:0} s).");
            return Result(id, ToolResult(
                new JsonObject
                {
                    ["erro"] = $"Tempo limite esgotado ({seconds:0} s) em {tool.Name}.",
                    ["sugestao"] = "Tente de novo; se repetir, veja ler_logs e se o bridge/jogo está respondendo.",
                },
                isError: true));
        }
        catch (Exception ex)
        {
            _log($"{tool.Name}: falha inesperada: {ex}");
            return Result(id, ToolResult(
                new JsonObject { ["erro"] = $"Falha inesperada em {tool.Name}: {ex.GetType().Name}: {ex.Message}" },
                isError: true));
        }
        finally
        {
            if (key is not null)
            {
                _inFlight.TryRemove(key, out _);
            }
        }
    }

    private static JsonObject ToolResult(JsonNode value, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject
        {
            ["type"] = "text",
            ["text"] = McpJson.ToText(value),
        }),
        ["isError"] = isError,
    };

    private void CancelRequest(JsonObject? parameters)
    {
        var key = KeyOf(parameters?["requestId"]);
        if (key is not null && _inFlight.TryGetValue(key, out var cts))
        {
            _log($"cancelando o pedido {key} ({StringOf(parameters?["reason"]) ?? "sem motivo"}).");
            TryCancel(cts);
        }
    }

    private async Task WriteAsync(JsonNode message)
    {
        var output = _output;
        if (output is null)
        {
            return;
        }

        var bytes = s_utf8.GetBytes(McpJson.ToText(message) + "\n");
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await output.WriteAsync(bytes).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _log("não deu para escrever a resposta (saída fechada): " + ex.Message);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static JsonObject Result(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    };

    private static JsonNode? IdOf(JsonObject? obj) => obj?["id"];

    /// <summary>Chave do id para cancelamento (número e texto com o mesmo valor são ids diferentes).</summary>
    private static string? KeyOf(JsonNode? id) => id switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => "s:" + s,
        JsonValue v => "n:" + v.ToJsonString(),
        _ => null,
    };

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;

    private static void TryCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
