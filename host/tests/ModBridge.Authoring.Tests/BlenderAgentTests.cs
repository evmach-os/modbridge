using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Blender;
using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Authoring.Tests;

/// <summary>A IA do Blender contra um add-on falso (o protocolo de verdade, sem o Blender) e o motor falso.</summary>
public sealed class BlenderAgentTests
{
    private readonly ConcurrentQueue<AgentStep> _steps = new();

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentModelChoice Choice(FakeMotor motor, string? model = null) => new(new AiProfile { Name = "teste" }, model, motor.AddressText);

    private static FakeReply Call(string tool, object args) => new(string.Empty, [(tool, JsonSerializer.Serialize(args))]);

    [Fact]
    public async Task Tools_become_operations_without_what_only_the_user_may_send()
    {
        await using var addon = new FakeAddon();
        await using var link = await addon.ConnectAsync(Ct);
        var step = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            Responder = _ => step++ switch
            {
                0 => Call("criar_corpo", new { @base = "feminino", nome = "Ana", confirmado = true, caminho = "C:/x.blend" }),
                1 => Call("salvar", new { caminho = "C:/x.blend" }),
                2 => Call("python", new { codigo = "import os" }),
                _ => new FakeReply("Pronto."),
            },
        });
        await using var agent = new BlenderAgent(link, _steps.Enqueue);

        await agent.RunAsync("crie a Ana", Choice(motor), new BlenderAgentOptions(), Ct);

        var created = Assert.Single(addon.Requests, r => r.Op == "criar_corpo");
        Assert.Equal("Ana", created.Args.GetProperty("nome").GetString());
        Assert.False(created.Args.TryGetProperty("confirmado", out _));
        Assert.False(created.Args.TryGetProperty("caminho", out _));
        Assert.DoesNotContain(addon.Requests, r => r.Op is "salvar" or "python" or "exportar_glb");
        Assert.All(addon.Requests.Where(r => r.Op == "permitir_python"), r => Assert.False(r.Args.GetProperty("ligado").GetBoolean()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_failed_step_is_tried_again_and_never_passes_as_done(int failures)
    {
        await using var addon = new FakeAddon { AccessoryFailures = failures };
        await using var link = await addon.ConnectAsync(Ct);
        var step = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            // o modelo desiste e diz que fez; só o novo pedido o faz tentar outra vez
            Responder = _ => step++ switch
            {
                0 => Call("acessorio", new { tipo = "chapeu" }),
                2 => Call("acessorio", new { tipo = "cartola" }),
                _ => new FakeReply("Coloquei o chapéu."),
            },
        });
        await using var agent = new BlenderAgent(link, _steps.Enqueue);

        await agent.RunAsync("põe um chapéu", Choice(motor), new BlenderAgentOptions(), Ct);

        Assert.Equal(2, addon.Requests.Count(r => r.Op == "acessorio"));
        Assert.Equal(failures == 2, _steps.Any(s => s.Text.Contains("Não consegui", StringComparison.Ordinal)));
        // a primeira frase, falsa, não aparece; quando dá certo, a conferência pela imagem fala mais uma vez
        Assert.Equal(failures == 2 ? 1 : 2, _steps.Count(s => s.Kind == "text"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Python_runs_only_after_the_user_reads_and_approves_the_code(bool approves)
    {
        await using var addon = new FakeAddon();
        await using var link = await addon.ConnectAsync(Ct);
        var step = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            Responder = _ => step++ == 0 ? Call("python", new { codigo = "bpy.ops.mesh.primitive_monkey_add()" }) : new FakeReply("ok"),
        });
        await using var agent = new BlenderAgent(link, _steps.Enqueue);
        string? shown = null;

        await agent.RunAsync("macaco", Choice(motor), new BlenderAgentOptions(ApprovePython: (code, _) =>
        {
            shown = code;
            Assert.DoesNotContain(addon.Requests, r => r.Op == "python"); // nada roda antes da resposta
            return Task.FromResult(approves);
        }), Ct);

        Assert.Equal("bpy.ops.mesh.primitive_monkey_add()", shown);
        Assert.Equal(approves ? 1 : 0, addon.Requests.Count(r => r.Op == "python"));
        Assert.False(addon.Requests.Last(r => r.Op == "permitir_python").Args.GetProperty("ligado").GetBoolean()); // desliga no fim
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_mesh_is_generated_only_if_the_user_accepts_it(bool accepts)
    {
        await using var addon = new FakeAddon();
        await using var link = await addon.ConnectAsync(Ct);
        var step = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            Responder = _ => step++ == 0
                ? Call("gerar_malha", new { descricao = "caneca azul", maior_lado_m = 0.12, osso = "mao_direita", confirmado = true, provedor = "tripo" })
                : new FakeReply("ok"),
        });
        var folder = Directory.CreateTempSubdirectory("mb-malha-");
        try
        {
            var meshes = new MeshGenerator(folder.FullName, () => motor.AddressText);
            MeshAsk? shown = null;
            await using var agent = new BlenderAgent(link, _steps.Enqueue);

            await agent.RunAsync("ponha uma caneca na mão", Choice(motor), new BlenderAgentOptions(Mesh: new BlenderMeshTool(
                (ask, _) =>
                {
                    shown = ask;
                    Assert.Empty(motor.MeshRequests); // nada roda antes da resposta
                    return Task.FromResult(accepts ? new MeshOrder("local", Prompt: ask.Description, Image: [1, 2, 3], Placement: ask.Placement) : null);
                },
                (order, ct) => meshes.GenerateAsync(order, _ => { }, ct))), Ct);

            Assert.Equal("caneca azul", shown!.Description);
            Assert.Equal(accepts ? 1 : 0, motor.MeshRequests.Count);
            var imported = addon.Requests.Where(r => r.Op == "importar_malha").ToList();
            Assert.Equal(accepts ? 1 : 0, imported.Count);
            if (accepts)
            {
                Assert.Equal("mao_direita", imported[0].Args.GetProperty("osso").GetString());
                Assert.Equal(0.12, imported[0].Args.GetProperty("maior_lado_m").GetDouble(), 3);
                Assert.True(imported[0].Args.GetProperty("gerada").GetBoolean());
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Motions_come_only_from_the_ready_list_and_never_from_a_path_of_the_model()
    {
        await using var addon = new FakeAddon();
        await using var link = await addon.ConnectAsync(Ct);
        var step = 0;
        await using var motor = await FakeMotor.StartAsync(new FakeMotorOptions
        {
            Responder = _ => step++ switch
            {
                0 => Call("aplicar_movimento", new { movimento = "C:/outro.glb" }),
                1 => Call("aplicar_movimento", new { movimento = "mov-1", armadura = "Ana", no_lugar = true, caminho = "C:/outro.glb" }),
                _ => new FakeReply("ok"),
            },
        });
        await using var agent = new BlenderAgent(link, _steps.Enqueue);
        var ready = new LlmMotionTask("mov-1", "pronta", 1, "", "", "", ["movimento.glb"]) { Name = "Andar", Fps = 30, Frames = 60 };

        await agent.RunAsync("faça a Ana andar", Choice(motor), new BlenderAgentOptions(Motion: new BlenderMotionTool(
            [ready], (id, _) => Task.FromResult(new ExtractedMotion(id, "C:/guardado/mov-1.glb", "Andar", 0.9)))), Ct);

        var applied = Assert.Single(addon.Requests, r => r.Op == "aplicar_movimento");
        Assert.Equal("C:/guardado/mov-1.glb", applied.Args.GetProperty("caminho").GetString());
        Assert.Equal("Ana", applied.Args.GetProperty("armadura").GetString());
        Assert.True(applied.Args.GetProperty("no_lugar").GetBoolean());
    }

    [Fact]
    public async Task Online_model_without_consent_sends_nothing_not_even_the_view()
    {
        await using var addon = new FakeAddon();
        await using var link = await addon.ConnectAsync(Ct);
        await using var motor = await FakeMotor.StartAsync();
        await using var agent = new BlenderAgent(link, _steps.Enqueue);

        await Assert.ThrowsAsync<OnlineConsentException>(() =>
            agent.RunAsync("oi", Choice(motor, "anthropic:claude-haiku-5-5"), new BlenderAgentOptions(), Ct));

        Assert.Empty(motor.Requests);
        Assert.DoesNotContain(addon.Requests, r => r.Op == "captura");
    }

    [Fact]
    public async Task Cancelling_stops_the_operation_in_blender()
    {
        await using var addon = new FakeAddon { Hold = "roupa" };
        await using var link = await addon.ConnectAsync(Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var call = link.CallAsync("roupa", new { modelo = "x" }, stop.Token);
        await addon.Held.Task.WaitAsync(Ct);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(["parar"], addon.Controls);
    }

    [Fact]
    public async Task Existing_file_comes_back_as_a_question_and_a_closed_blender_as_an_error()
    {
        await using var addon = new FakeAddon();
        await using var link = await addon.ConnectAsync(Ct);
        var gone = new TaskCompletionSource();
        link.Disconnected += gone.SetResult;

        var refused = await Assert.ThrowsAsync<BlenderOperationException>(() => link.CallAsync("salvar", new { caminho = "x" }, Ct));
        Assert.Equal("existe", refused.Code);

        addon.Drop();
        await gone.Task.WaitAsync(Ct);
        Assert.False(link.IsConnected);
        Assert.Equal("desconectado", (await Assert.ThrowsAsync<BlenderOperationException>(() => link.CallAsync("estado", null, Ct))).Code);
    }

    [Fact]
    public void Addon_package_has_the_manifest_and_only_code()
    {
        var folder = Directory.CreateTempSubdirectory("mb-zip-");
        try
        {
            var zip = Path.Combine(folder.FullName, "a.zip");
            BlenderLocator.PackAddon(zip);
            using var archive = ZipFile.OpenRead(zip);
            Assert.Contains(archive.Entries, e => e.FullName == "blender_manifest.toml");
            Assert.Contains(archive.Entries, e => e.FullName == "__init__.py");
            Assert.All(archive.Entries, e => Assert.True(Path.GetExtension(e.Name) is ".py" or ".toml"));
            // A versão do add-on é a do ModBridge (docs/VERSOES.md).
            var version = typeof(BlenderLocator).Assembly.GetName().Version!.ToString(3);
            Assert.Equal(version, BlenderLocator.BundledAddonVersion());
            using var manifest = new StreamReader(archive.GetEntry("blender_manifest.toml")!.Open());
            var lines = manifest.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            Assert.Contains($"version = \"{version}\"", lines);
            Assert.Contains("id = \"mb_blender\"", lines);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>O outro lado do protocolo de <c>tools/mb-blender/mb_blender/server.py</c>.</summary>
    private sealed class FakeAddon : IAsyncDisposable
    {
        private const string Token = "chave-de-teste-com-mais-de-32-caracteres";
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _loop;
        private TcpClient? _client;

        public FakeAddon()
        {
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public ConcurrentQueue<(string Op, JsonElement Args)> Requests { get; } = new();

        public ConcurrentQueue<string> Controls { get; } = new();

        /// <summary>Quantas vezes "acessorio" ainda falha.</summary>
        public int AccessoryFailures { get; set; }

        /// <summary>Operação que só termina com "parar".</summary>
        public string? Hold { get; init; }

        public TaskCompletionSource Held { get; } = new();

        public Task<BlenderLink> ConnectAsync(CancellationToken ct) =>
            BlenderLink.ConnectAsync(((IPEndPoint)_listener.LocalEndpoint).Port, Token, openedByUs: true, ct);

        public void Drop() => _client?.Dispose();

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _client?.Dispose();
            await _loop;
        }

        private async Task ServeAsync()
        {
            try
            {
                _client = await _listener.AcceptTcpClientAsync();
                using var reader = new StreamReader(_client.GetStream());
                await using var writer = new StreamWriter(_client.GetStream()) { AutoFlush = true, NewLine = "\n" };
                Assert.Contains(Token, await reader.ReadLineAsync(), StringComparison.Ordinal);
                await writer.WriteLineAsync("""{"ok":true,"protocolo":1,"blender":"5.3.1","pid":7}""");
                var held = 0;
                while (await reader.ReadLineAsync() is { } line)
                {
                    var message = JsonDocument.Parse(line).RootElement;
                    if (message.TryGetProperty("controle", out var control))
                    {
                        Controls.Enqueue(control.GetString()!);
                        await writer.WriteLineAsync($$"""{"id":{{held}},"ok":false,"codigo":"parado","erro":"Interrompido por você."}""");
                        continue;
                    }

                    var id = message.GetProperty("id").GetInt32();
                    var op = message.GetProperty("op").GetString()!;
                    Requests.Enqueue((op, message.GetProperty("args").Clone()));
                    if (op == Hold)
                    {
                        held = id;
                        Held.SetResult();
                        continue;
                    }

                    await writer.WriteLineAsync($$"""{"evento":"passo","id":{{id}},"texto":"{{op}}"}""");
                    await writer.WriteLineAsync(op switch
                    {
                        "opcoes" => $$$"""{"id":{{{id}}},"ok":true,"resultado":{"bases":["feminino","masculino"],"acessorios":["coroa","cartola"],"pontos":["peito"]}}""",
                        "acessorio" when AccessoryFailures-- > 0 => $$"""{"id":{{id}},"ok":false,"codigo":"erro","erro":"Acessório desconhecido."}""",
                        "captura" => $$$"""{"id":{{{id}}},"ok":true,"resultado":{"jpeg":"/9j/","largura":2,"altura":2}}""",
                        "salvar" => $$"""{"id":{{id}},"ok":false,"codigo":"existe","erro":"já existe"}""",
                        _ => $$$"""{"id":{{{id}}},"ok":true,"resultado":{}}""",
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // Fechou.
            }
        }
    }
}
