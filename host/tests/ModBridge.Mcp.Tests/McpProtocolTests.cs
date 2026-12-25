using System.Text.Json.Nodes;
using ModBridge.Mcp.Rpc;
using Xunit;

namespace ModBridge.Mcp.Tests;

/// <summary>O protocolo (JSON-RPC por linhas) e o contrato das ferramentas, por streams em memória.</summary>
public sealed class McpProtocolTests
{
    private const string ValidMain = """
        public sealed class MeuMod : ModScript
        {
            public override Task OnStart(ScriptContext ctx)
            {
                ctx.Log.Info("oi");
                return Task.CompletedTask;
            }
        }
        """;

    [Fact]
    public async Task Stdio_InitializeThenListThenCall_OverInMemoryStreams()
    {
        using var project = new TempProject("projeto-do-teste");
        project.Write("Principal/MeuMod.cs", ValidMain);
        await using var server = project.Server();
        await using var client = new McpTestClient(server.RunAsync);

        // initialize: a versão pedida (conhecida) volta igual; nome, capacidade de ferramentas e instruções.
        var init = await client.RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "teste", ["version"] = "1.0" },
        });
        Assert.Equal("2.0", init["jsonrpc"]?.GetValue<string>());
        var initResult = Assert.IsType<JsonObject>(init["result"]);
        Assert.Equal("2025-06-18", initResult["protocolVersion"]?.GetValue<string>());
        Assert.Equal("modbridge", initResult["serverInfo"]?["name"]?.GetValue<string>());
        Assert.NotNull(initResult["capabilities"]?["tools"]);
        Assert.Contains("info_projeto", initResult["instructions"]?.GetValue<string>() ?? string.Empty, StringComparison.Ordinal);

        // Notificação não tem resposta: a próxima mensagem é a do ping.
        await client.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
        var ping = await client.RequestAsync("ping");
        Assert.IsType<JsonObject>(ping["result"]);

        // tools/list: os 12 nomes do contrato, na ordem, com descrição e esquema.
        var list = await client.RequestAsync("tools/list");
        var tools = Assert.IsType<JsonArray>(list["result"]?["tools"]);
        Assert.Equal(ModBridgeTools.Names, tools.Select(t => t!["name"]!.GetValue<string>()).ToList());
        foreach (var tool in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool!["description"]?.GetValue<string>()));
            Assert.Equal("object", tool["inputSchema"]?["type"]?.GetValue<string>());
        }

        var rodar = tools.Single(t => t!["name"]!.GetValue<string>() == "rodar_projeto")!;
        Assert.NotNull(rodar["inputSchema"]?["properties"]?["segundos"]);
        Assert.NotNull(rodar["inputSchema"]?["properties"]?["mock"]);
        var busca = tools.Single(t => t!["name"]!.GetValue<string>() == "buscar_documentacao")!;
        Assert.Contains("consulta", McpTest.Strings(busca["inputSchema"]?["required"]));

        // tools/call: resultado em texto JSON, sem erro.
        var call = await client.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = "info_projeto",
            ["arguments"] = new JsonObject(),
        });
        var (isError, info) = McpTest.ParseToolResult(call);
        Assert.False(isError, info.ToJsonString());
        Assert.Equal("projeto-do-teste", info["projeto"]?["nome"]?.GetValue<string>());
        var folders = Assert.IsType<JsonArray>(info["componentes"]);
        var principal = Assert.Single(folders, f => f!["pasta"]?.GetValue<string>() == "Principal");
        Assert.Contains("Principal/MeuMod.cs", McpTest.Strings(principal!["arquivos"]));
        Assert.False(info["execucao"]?["rodando"]?.GetValue<bool>());

        // Erros de protocolo: ferramenta e método desconhecidos, JSON inválido.
        var unknownTool = await client.RequestAsync("tools/call", new JsonObject { ["name"] = "nao_existe" });
        Assert.Equal(McpServer.ErrorCodes.InvalidParams, unknownTool["error"]?["code"]?.GetValue<int>());
        var unknownMethod = await client.RequestAsync("nao/existe");
        Assert.Equal(McpServer.ErrorCodes.MethodNotFound, unknownMethod["error"]?["code"]?.GetValue<int>());
        await client.SendRawAsync("{isto não é json");
        var parseError = await client.ReadAsync();
        Assert.Equal(McpServer.ErrorCodes.ParseError, parseError["error"]?["code"]?.GetValue<int>());
        Assert.Null(parseError["id"]);
    }

    [Fact]
    public async Task Stdio_EndOfInput_EndsTheServer()
    {
        using var project = new TempProject();
        await using var server = project.Server();
        var client = new McpTestClient(server.RunAsync);
        await client.RequestAsync("ping");
        await client.DisposeAsync(); // fecha a entrada
        Assert.True(client.ServerTask.IsCompleted, "o servidor deve terminar quando o cliente fecha o stdin");
    }

    [Fact]
    public async Task Initialize_UnknownVersion_AnswersWithLatest()
    {
        var server = new McpServer(new McpServerInfo("x", "X", "1.0", null), []);
        var response = await server.HandleMessageAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "a",
            ["method"] = "initialize",
            ["params"] = new JsonObject { ["protocolVersion"] = "1999-01-01" },
        }, McpTest.Ct);
        Assert.Equal("a", response?["id"]?.GetValue<string>());
        Assert.Equal(McpServer.LatestProtocolVersion, response?["result"]?["protocolVersion"]?.GetValue<string>());
        Assert.Null(response?["result"]?["instructions"]);
    }

    [Fact]
    public async Task ToolFailures_BecomeIsError_WithTimeoutAndDetails()
    {
        var server = new McpServer(new McpServerInfo("x", "X", "1.0", null),
        [
            FakeTool("falha_esperada", TimeSpan.FromSeconds(5), (_, _) =>
                throw new McpToolException("deu ruim", new JsonObject { ["sugestao"] = "faça outra coisa" })),
            FakeTool("demora", TimeSpan.FromMilliseconds(200), async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new JsonObject();
            }),
            FakeTool("quebra", TimeSpan.FromSeconds(5), (_, _) => throw new InvalidOperationException("bug")),
            FakeTool("eco", TimeSpan.FromSeconds(5), (args, _) =>
                Task.FromResult<JsonNode>(new JsonObject { ["n"] = args.GetInt("n", 1, 1, 10), ["s"] = args.GetBool("s", false) })),
        ]);

        var (isError, result) = await McpTest.CallAsync(server, "falha_esperada");
        Assert.True(isError);
        Assert.Equal("deu ruim", result["erro"]?.GetValue<string>());
        Assert.Equal("faça outra coisa", result["sugestao"]?.GetValue<string>());

        (isError, result) = await McpTest.CallAsync(server, "demora");
        Assert.True(isError);
        Assert.Contains("Tempo limite", result["erro"]?.GetValue<string>(), StringComparison.Ordinal);

        (isError, result) = await McpTest.CallAsync(server, "quebra");
        Assert.True(isError);
        Assert.Contains("bug", result["erro"]?.GetValue<string>(), StringComparison.Ordinal);

        // Argumentos tolerantes (número como texto, "sim") e validação de faixa.
        (isError, result) = await McpTest.CallAsync(server, "eco", new JsonObject { ["n"] = "7", ["s"] = "sim" });
        Assert.False(isError);
        Assert.Equal(7, result["n"]?.GetValue<int>());
        Assert.True(result["s"]?.GetValue<bool>());
        (isError, result) = await McpTest.CallAsync(server, "eco", new JsonObject { ["n"] = 99 });
        Assert.True(isError);
        Assert.Contains("entre 1 e 10", result["erro"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelledRequest_GetsNoResponse_AndServerKeepsWorking()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new McpServer(new McpServerInfo("x", "X", "1.0", null),
        [
            FakeTool("espera", TimeSpan.FromMinutes(1), async (_, ct) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }

                return new JsonObject();
            }),
        ]);
        await using var client = new McpTestClient(server.RunAsync);

        await client.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 500,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "espera" },
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), McpTest.Ct);
        await client.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "notifications/cancelled",
            ["params"] = new JsonObject { ["requestId"] = 500, ["reason"] = "teste" },
        });
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), McpTest.Ct);

        // A próxima mensagem é a resposta do ping: o pedido cancelado não responde.
        await client.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 501, ["method"] = "ping" });
        var next = await client.ReadAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(501, next["id"]?.GetValue<int>());
    }

    [Fact]
    public async Task Batch_AnswersEachRequest()
    {
        var server = new McpServer(new McpServerInfo("x", "X", "1.0", null), []);
        var response = await server.HandleMessageAsync(new JsonArray(
            new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "ping" },
            new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" },
            new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list" }), McpTest.Ct);
        var array = Assert.IsType<JsonArray>(response);
        Assert.Equal(2, array.Count);
    }

    [Fact]
    public void CommandLine_ParsesProjectAndIgnoresUnknown()
    {
        var dir = Path.Combine(Path.GetTempPath(), "um projeto");
        var parsed = McpCommandLine.Parse(["mcp", "--project", "\"" + dir + "\"", "--extra"]);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)), parsed.ProjectDirectory);
        Assert.Equal(new[] { "--extra" }, parsed.Warnings);
        Assert.Equal(Path.GetFullPath(dir), Path.GetFullPath(McpCommandLine.Parse(["mcp", "--project=" + dir]).ProjectDirectory));
        Assert.True(McpProgram.IsMcpCommand(["MCP", "--project", dir]));
        Assert.False(McpProgram.IsMcpCommand(["--project", dir]));
        Assert.Throws<ArgumentException>(() => McpCommandLine.Parse(["mcp", "--project"]));
    }

    private static McpTool FakeTool(string name, TimeSpan timeout, Func<ToolArguments, CancellationToken, Task<JsonNode>> handler) => new()
    {
        Name = name,
        Description = "ferramenta de teste",
        InputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
        Timeout = timeout,
        Handler = handler,
    };
}
