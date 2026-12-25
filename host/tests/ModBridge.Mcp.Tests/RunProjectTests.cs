using System.Text.Json.Nodes;
using ModBridge.Runtime;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.Mcp.Tests;

/// <summary>
/// <c>rodar_projeto</c>/<c>parar_projeto</c>/<c>ler_logs</c>/<c>estado_do_jogo</c> e o marcador de execução. Os testes com o
/// jogo simulado sobem o bridge real com <c>--mock</c> (como os IntegrationTests); sem o executável
/// (<c>bridge/target/{debug,release}</c> ou <c>MODBRIDGE_BRIDGE_EXE</c>), são pulados.
/// </summary>
public sealed class RunProjectTests
{
    private const string HelloMain = """
        public sealed class Ola : ModScript
        {
            private bool _tick;

            public override Task OnStart(ScriptContext ctx)
            {
                ctx.Log.Info("ola-do-mcp na sessao " + ctx.Session.Id);
                return Task.CompletedTask;
            }

            public override Task OnTick(ScriptContext ctx)
            {
                if (!_tick)
                {
                    _tick = true;
                    ctx.Log.Info("primeiro-tick");
                }

                return Task.CompletedTask;
            }
        }
        """;

    [Fact]
    public void Marker_IsExclusive_TeesTheLog_AndDisappearsOnStop()
    {
        using var project = new TempProject();
        Assert.Null(ProjectRunMarker.TryRead(project.Root));

        using (var marker = new ProjectRunMarker(project.Root, ProjectRunOwners.Studio))
        {
            Assert.True(marker.TryStart("sessao-1"));
            var log = marker.Wrap(new ConsoleLog("teste", ScriptLogLevel.Info, TextWriter.Null));
            log.Info("linha-um");
            log.ForCategory("componente").Warn("linha-dois");
            log.Debug("depuracao-nao-vai-para-o-arquivo");

            var info = ProjectRunMarker.TryRead(project.Root);
            Assert.NotNull(info);
            Assert.Equal(ProjectRunOwners.Studio, info.Owner);
            Assert.Equal("sessao-1", info.SessionId);
            Assert.Equal(Environment.ProcessId, info.ProcessId);

            // Um segundo dono não consegue marcar o mesmo projeto.
            using var other = new ProjectRunMarker(project.Root, ProjectRunOwners.Background);
            Assert.False(other.TryStart("sessao-2"));
            Assert.Equal(ProjectRunOwners.Studio, ProjectRunMarker.TryRead(project.Root)?.Owner);
        }

        Assert.Null(ProjectRunMarker.TryRead(project.Root));
        Assert.False(File.Exists(ProjectRunMarker.MarkerPathOf(project.Root)));
        var lines = ProjectRunMarker.ReadLogTail(project.Root, 50);
        Assert.Contains(lines, l => l.Contains("[projeto] linha-um", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("AVS [componente] linha-dois", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("depuracao", StringComparison.Ordinal));

        // A próxima execução guarda o log desta em execucao.anterior.log.
        using (var again = new ProjectRunMarker(project.Root))
        {
            Assert.True(again.TryStart(null));
            Assert.Equal(ProjectRunOwners.Host, ProjectRunMarker.TryRead(project.Root)?.Owner);
        }

        Assert.True(File.Exists(ProjectRunMarker.PreviousLogPathOf(project.Root)));
        Assert.Contains(ProjectRunMarker.ReadLogTail(project.Root, 50), l => l.Contains("linha-um", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RodarProjeto_RefusesWhenAlreadyRunningInStudio_AndPointsToLerLogs()
    {
        using var project = new TempProject();
        project.Write("Principal/Ola.cs", HelloMain);
        using var studioRun = new ProjectRunMarker(project.Root, ProjectRunOwners.Studio);
        Assert.True(studioRun.TryStart("minecraft-1"));
        studioRun.Wrap(new ConsoleLog("x", ScriptLogLevel.Info, TextWriter.Null)).Info("log-do-studio");
        await using var server = project.Server();

        var (isError, refused) = await McpTest.CallAsync(server.Protocol, "rodar_projeto", new JsonObject { ["mock"] = true, ["segundos"] = 1 });
        Assert.True(isError);
        Assert.True(refused["recusado"]?.GetValue<bool>());
        Assert.Equal(ProjectRunOwners.Studio, refused["rodandoPor"]?.GetValue<string>());
        Assert.Contains("Studio", refused["erro"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("ler_logs", refused["sugestao"]?.GetValue<string>(), StringComparison.Ordinal);

        var (_, info) = await McpTest.CallAsync(server.Protocol, "info_projeto");
        Assert.True(info["execucao"]?["rodando"]?.GetValue<bool>());
        Assert.Equal(ProjectRunOwners.Studio, info["execucao"]?["por"]?.GetValue<string>());

        var (_, logs) = await McpTest.CallAsync(server.Protocol, "ler_logs", new JsonObject { ["ultimas"] = 10 });
        Assert.True(logs["rodando"]?.GetValue<bool>());
        Assert.Contains("Studio", logs["fonte"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(McpTest.Strings(logs["linhas"]), l => l.Contains("log-do-studio", StringComparison.Ordinal));

        // parar_projeto não mexe na execução dos outros e diz como parar.
        var (_, stop) = await McpTest.CallAsync(server.Protocol, "parar_projeto");
        Assert.False(stop["parado"]?.GetValue<bool>());
        Assert.Contains("Shift+F5", stop["mensagem"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.NotNull(ProjectRunMarker.TryRead(project.Root));
    }

    [Fact]
    public async Task LerLogs_WithoutAnyRun_SaysSo()
    {
        using var project = new TempProject();
        await using var server = project.Server();
        var (isError, logs) = await McpTest.CallAsync(server.Protocol, "ler_logs");
        Assert.False(isError);
        Assert.False(logs["rodando"]?.GetValue<bool>());
        Assert.Equal(0, logs["total"]?.GetValue<int>());
        Assert.NotNull(logs["mensagem"]);
    }

    [Fact]
    public async Task GameTools_WithoutBridge_ExplainOrFallBackToCatalog()
    {
        using var project = new TempProject();
        await using var server = project.Server();

        var (stateError, state) = await McpTest.CallAsync(server.Protocol, "estado_do_jogo");
        Assert.True(stateError);
        Assert.Contains("mock=true", state["erro"]?.GetValue<string>(), StringComparison.Ordinal);

        var (chatError, chat) = await McpTest.CallAsync(server.Protocol, "enviar_chat", new JsonObject { ["texto"] = "/kill @e" });
        Assert.True(chatError);
        Assert.Contains("/", chat["erro"]?.GetValue<string>(), StringComparison.Ordinal);

        var (eventsError, events) = await McpTest.CallAsync(server.Protocol, "listar_eventos", new JsonObject { ["filtro"] = "companion" });
        Assert.False(eventsError);
        Assert.Equal("catálogo", events["fonte"]?.GetValue<string>());
        var list = Assert.IsType<JsonArray>(events["eventos"]);
        Assert.Contains(list, e => e!["tipo"]?.GetValue<string>() == "companion.interact");
        Assert.All(list, e => Assert.StartsWith("companion.", e!["tipo"]?.GetValue<string>(), StringComparison.Ordinal));

        var (capsError, caps) = await McpTest.CallAsync(server.Protocol, "listar_capacidades");
        Assert.False(capsError);
        Assert.Contains("player.chat", McpTest.Strings(caps["catalogo"]));
    }

    [Fact]
    public async Task RodarProjeto_InMockBridge_ReturnsLogsAndStopsCleanly()
    {
        SkipWithoutBridge();
        using var project = new TempProject();
        project.Write("Principal/Ola.cs", HelloMain);
        await using var server = project.Server();

        var (isError, run) = await McpTest.CallAsync(server.Protocol, "rodar_projeto", new JsonObject { ["mock"] = true, ["segundos"] = 3 });

        Assert.False(isError, run.ToJsonString());
        Assert.True(run["ok"]?.GetValue<bool>(), run.ToJsonString());
        Assert.True(run["compilou"]?.GetValue<bool>());
        Assert.StartsWith("mock", run["modo"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("mock-1", run["sessao"]?["id"]?.GetValue<string>());
        Assert.False(run["rodando"]?.GetValue<bool>());
        var log = McpTest.Strings(run["log"]);
        Assert.Contains(log, l => l.Contains("ola-do-mcp na sessao mock-1", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("primeiro-tick", StringComparison.Ordinal));
        Assert.Contains(McpTest.Strings(run["componentes"]), c => c.Contains("Ola", StringComparison.Ordinal));
        Assert.Equal(0, run["errosDeScript"]?["total"]?.GetValue<int>());

        // Parou: sem marcador; o log ficou em .state/execucao.log; o estado do mock não sujou o projeto.
        Assert.Null(ProjectRunMarker.TryRead(project.Root));
        Assert.Contains(ProjectRunMarker.ReadLogTail(project.Root, 200), l => l.Contains("ola-do-mcp", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(project.Root, ".state", "state.json")));
    }

    [Fact]
    public async Task RodarProjeto_KeepRunning_ThenGameStateAndStop()
    {
        SkipWithoutBridge();
        using var project = new TempProject();
        project.Write("Principal/Ola.cs", HelloMain);
        await using var server = project.Server();

        var (isError, run) = await McpTest.CallAsync(server.Protocol, "rodar_projeto", new JsonObject
        {
            ["mock"] = true,
            ["segundos"] = 2,
            ["manter_rodando"] = true,
        });
        Assert.False(isError, run.ToJsonString());
        Assert.True(run["rodando"]?.GetValue<bool>());

        var marker = ProjectRunMarker.TryRead(project.Root);
        Assert.NotNull(marker);
        Assert.Equal(ProjectRunOwners.Mcp, marker.Owner);

        // Rodando pelo MCP: o jogo das outras ferramentas é o simulado; rodar de novo é recusado.
        var (stateError, state) = await McpTest.CallAsync(server.Protocol, "estado_do_jogo");
        Assert.False(stateError, state.ToJsonString());
        Assert.Equal("mock-1", state["sessao"]?["id"]?.GetValue<string>());
        Assert.Contains("simulado", state["origem"]?.GetValue<string>(), StringComparison.Ordinal);

        var (againError, again) = await McpTest.CallAsync(server.Protocol, "rodar_projeto", new JsonObject { ["mock"] = true, ["segundos"] = 1 });
        Assert.True(againError);
        Assert.True(again["recusado"]?.GetValue<bool>());

        var (_, info) = await McpTest.CallAsync(server.Protocol, "info_projeto");
        Assert.Equal(ProjectRunOwners.Mcp, info["execucao"]?["por"]?.GetValue<string>());
        Assert.NotNull(info["execucao"]?["execucaoDesteMcp"]);

        var (stopError, stop) = await McpTest.CallAsync(server.Protocol, "parar_projeto");
        Assert.False(stopError, stop.ToJsonString());
        Assert.True(stop["parado"]?.GetValue<bool>());
        Assert.False(stop["rodando"]?.GetValue<bool>());
        Assert.Equal("parar_projeto", stop["parouPorque"]?.GetValue<string>());
        Assert.Null(ProjectRunMarker.TryRead(project.Root));
    }

    [Fact]
    public async Task RodarProjeto_CompileError_ReturnsDiagnosticsAndDoesNotKeepRunning()
    {
        SkipWithoutBridge();
        using var project = new TempProject();
        project.Write("Principal/Ruim.cs", """
            public sealed class Ruim : ModScript
            {
                public override Task OnStart(ScriptContext ctx)
                {
                    ctx.Log.Info(naoExiste);
                    return Task.CompletedTask;
                }
            }
            """);
        await using var server = project.Server();

        var (isError, run) = await McpTest.CallAsync(server.Protocol, "rodar_projeto", new JsonObject { ["mock"] = true, ["segundos"] = 30 });

        Assert.False(isError, run.ToJsonString());
        Assert.False(run["ok"]?.GetValue<bool>());
        Assert.False(run["compilou"]?.GetValue<bool>());
        Assert.False(run["rodando"]?.GetValue<bool>());
        var error = Assert.Single(Assert.IsType<JsonArray>(run["diagnosticos"]), d => d!["codigo"]?.GetValue<string>() == "CS0103")!;
        Assert.StartsWith("Principal/Ruim.cs:", error["local"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(run["segundosRodando"]?.GetValue<double>() < 30, "não deve esperar o tempo pedido quando não compila");
        Assert.Null(ProjectRunMarker.TryRead(project.Root));
    }

    private static void SkipWithoutBridge()
    {
        if (BridgeLocator.FindBridgeExe() is null)
        {
            Assert.Skip("binário do bridge não encontrado: compile bridge/ (cargo build) ou defina MODBRIDGE_BRIDGE_EXE.");
        }
    }
}
