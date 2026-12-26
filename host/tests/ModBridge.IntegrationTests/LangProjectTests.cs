using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Scripting.Lang;
using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Projetos em Lua e TypeScript contra o bridge com o mock: os mesmos cenários nas duas linguagens.</summary>
[Collection(BridgeCollection.Name)]
public sealed class LangProjectTests(BridgeFixture fixture)
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    private BridgeFixture Bridge
    {
        get
        {
            fixture.SkipIfUnavailable();
            return fixture;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Components_RunAgainstTheGame(string ext)
    {
        await using var p = new Project(Bridge, ext);
        p.Write("Compartilhado/util",
            """
            local M = {}
            function M.tag(t) return "[" .. t .. "]" end
            return M
            """,
            """
            export const tag = (t: string): string => `[${t}]`;
            """);
        p.Write("Principal/main",
            """
            local util = require("Compartilhado.util")
            return {
              onStart = function(ctx)
                ctx.log.info("inicio", util.tag(ctx.name), ctx.session.game ~= "")
                local players = ctx.session.player.getPlayers()
                ctx.log.info("jogadores:" .. #players)
                ctx.session.player:setMovement({ forward = 1, sprint = true })
                ctx.session.player.stop()
                ctx.state.set("vezes", ctx.state.get("vezes", 0) + 1)
                ctx.log.info("vezes:" .. math.tointeger(ctx.state.get("vezes")))
              end,
              onTick = function(ctx)
                if ctx.time.every("um", 60000) then ctx.log.info("tique") end
              end,
              onStop = function(ctx) ctx.log.info("parou") end,
            }
            """,
            """
            import { tag } from "../Compartilhado/util";
            export default {
              async onStart(ctx: any) {
                ctx.log.info("inicio", tag(ctx.name), ctx.session.game !== "");
                const players = await ctx.session.player.getPlayers();
                ctx.log.info("jogadores:" + players.length);
                await ctx.session.player.setMovement({ forward: 1, sprint: true });
                await ctx.session.player.stop();
                ctx.state.set("vezes", ctx.state.get("vezes", 0) + 1);
                ctx.log.info("vezes:" + ctx.state.get("vezes"));
              },
              onTick(ctx: any) {
                if (ctx.time.every("um", 60000)) ctx.log.info("tique");
              },
              onStop(ctx: any) { ctx.log.info("parou"); },
            };
            """);
        p.Write("Eventos/companion.interact/oi",
            """
            return event("companion.interact", function(ctx, e)
              ctx.log.info("evento:" .. e.sourceId .. ">" .. e.targetId .. ":" .. e.data.texto)
            end)
            """,
            """
            export default event("companion.interact", async (ctx: any, e: any) => {
              ctx.log.info(`evento:${e.sourceId}>${e.targetId}:${e.data.texto}`);
            });
            """);
        p.Write("Acoes/Sincronas/soma",
            """
            return action("soma", function(ctx, args)
              ctx.log.info("soma:" .. (args.a + args.b))
              ctx.fire(function(ctx)
                ctx.sleep(1)
                ctx.log.info("solta:" .. ctx.name)
              end)
            end)
            """,
            """
            export default action("soma", (ctx: any, args: any) => {
              ctx.log.info("soma:" + (args.a + args.b));
              ctx.fire(async (ctx: any) => {
                await ctx.sleep(1);
                ctx.log.info("solta:" + ctx.name);
              });
            });
            """);
        p.Write("Acoes/Assincronas/chama",
            """
            return {
              action = "chama", concurrency = "queue", description = "chama a outra",
              run = function(ctx, args)
                ctx.actions.run("soma", { a = 20, b = 22 })
                ctx.log.info("chamou")
              end,
            }
            """,
            """
            export default {
              action: "chama", concurrency: "queue", description: "chama a outra",
              async run(ctx: any, args: any) {
                await ctx.actions.run("soma", { a: 20, b: 22 });
                ctx.log.info("chamou");
              },
            };
            """);
        p.Write("Conexoes/con",
            """
            return {
              onConnected = function(ctx) ctx.log.info("conectou") end,
              onDisconnected = function(ctx, reason) ctx.log.info("saiu:" .. reason) end,
            }
            """,
            """
            export default {
              onConnected(ctx: any) { ctx.log.info("conectou"); },
              onDisconnected(ctx: any, reason: string) { ctx.log.info("saiu:" + reason); },
            };
            """);

        var host = await p.StartAsync();
        Assert.Equal(
            ["async-action", "connection", "event", "main", "sync-action"],
            host.LastBuild!.Components.Select(c => c.Kind).Order(StringComparer.Ordinal));
        await p.WaitAsync("inicio [main] true");
        await p.WaitAsync("vezes:1");
        await p.WaitAsync("conectou");
        Assert.Contains(p.Log.Messages, m => m.Contains("jogadores:", StringComparison.Ordinal) && !m.Contains("jogadores:0", StringComparison.Ordinal));
        await p.WaitAsync("tique");

        await host.RunActionAsync("chama", null, Ct);
        await p.WaitAsync("soma:42");
        await p.WaitAsync("chamou");
        await p.WaitAsync("solta:soma");

        host.DispatchEvent(new GameEvent(new Event
        {
            Type = EventTypes.CompanionInteract,
            Session = Bridge.Session.Id,
            Source = new EntityRef { Id = "eu" },
            Target = new EntityRef { Id = "lia" },
            Data = { ["texto"] = Value.From("olá") },
        }));
        await p.WaitAsync("evento:eu>lia:olá");

        // O estado passa para a versão nova; a velha se despede.
        Assert.True((await host.ReloadAsync(Ct)).Success);
        await p.WaitAsync("vezes:2");
        Assert.True(p.Log.Contains("parou"));
        Assert.True(p.Log.Contains("saiu:reload"));
        Assert.Empty(p.Log.Errors);
    }

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Errors_KeepTheOldVersion_AndPointToTheLine(string ext)
    {
        await using var p = new Project(Bridge, ext);
        p.Write("Acoes/Assincronas/a",
            "return action(\"a\", function(ctx)\n  ctx.sleep(1)\n  ctx.session.npcs.moveTo(\"x\")\nend)",
            "export default action(\"a\", async (ctx: any) => {\n  await ctx.sleep(1);\n  await ctx.session.npcs.moveTo(\"x\");\n});");
        p.Write("Acoes/Sincronas/espera",
            "return action(\"espera\", function(ctx) ctx.session.player.jump() end)",
            "export default action(\"espera\", async (ctx: any) => { await ctx.session.player.jump(); });");
        p.Write("Acoes/Assincronas/estado",
            "return action(\"estado\", function(ctx) ctx.state.set(\"f\", { a = function() end }) end)",
            "export default action(\"estado\", (ctx: any) => { ctx.state.set(\"f\", { a: () => 1 }); });");
        p.Write("Acoes/Assincronas/laco",
            "return action(\"laco\", function(ctx) while true do end end)",
            "export default action(\"laco\", (ctx: any) => { while (true) {} });");
        var host = await p.StartAsync();

        await host.RunActionAsync("a", null, Ct);
        await p.WaitAsync($"a.{ext}:3: moveTo: falta");
        await host.RunActionAsync("espera", null, Ct);
        await p.WaitAsync("aqui o script não pode esperar");
        await host.RunActionAsync("estado", null, Ct);
        await p.WaitAsync("uma função não sobrevive à recarga");

        // Três estouros de tempo seguidos desligam o arquivo.
        for (var i = 0; i < 4; i++)
        {
            await host.RunActionAsync("laco", null, Ct);
        }

        await p.WaitAsync("foi desligado");

        // Erro de sintaxe: a versão atual continua.
        p.Write("Principal/ruim", "return {\n  onStart = function(ctx\n}", "export default {\n  onStart(ctx {\n};");
        var build = await host.ReloadAsync(Ct);
        Assert.False(build.Success);
        Assert.Equal(1, host.Version);
        Assert.Contains(build.Diagnostics, d => d.Severity == ScriptDiagnosticSeverity.Error && d.Line >= 2 && d.FilePath!.EndsWith("ruim." + ext, StringComparison.Ordinal));

        // Salvar de novo religa.
        File.Delete(p.PathOf("Principal/ruim"));
        Assert.True((await host.ReloadAsync(Ct)).Success);
    }

    [Fact]
    public async Task TwoLanguages_AreRefused()
    {
        await using var p = new Project(Bridge, "lua");
        p.Write("Principal/a", "return { onStart = function() end }", "");
        TestUtil.WriteFile(p.Directory, "Principal/B.cs", "public sealed class B : ModScript { }");
        var build = await p.Host.StartAsync(Ct);
        Assert.False(build.Success);
        var error = Assert.Single(build.Diagnostics);
        Assert.Equal("MB0021", error.Id);
        Assert.Contains("a.lua", error.Message, StringComparison.Ordinal);
        Assert.Contains("B.cs", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Functions_BecomeCallbacks_AndObjectsAreReleased(string ext)
    {
        await using var p = new Project(Bridge, ext);
        p.Write("Acoes/Assincronas/a",
            """
            return action("a", function(ctx)
              local n = 0
              local b = ctx.commands.run(ctx.commands.sequence({
                ctx.commands["do"](function(ctx) ctx.sleep(1); n = n + 1 end),
                ctx.commands.waitUntil(function(ctx) n = n + 1; return n >= 3 end),
              }), "x")
              ctx.log.info("estado:" .. b.waitFinished() .. ":" .. n)
              ctx.log.info("mesmo:" .. tostring(ctx.commands.get("x") == nil))
            end)
            """,
            """
            export default action("a", async (ctx: any) => {
              let n = 0;
              const b = ctx.commands.run(ctx.commands.sequence([
                ctx.commands.do(async (ctx: any) => { await ctx.sleep(1); n++; }),
                ctx.commands.waitUntil(async (ctx: any) => { n++; return n >= 3; }),
              ]), "x");
              ctx.log.info("estado:" + (await b.waitFinished()) + ":" + n);
              ctx.log.info("mesmo:" + (ctx.commands.get("x") === null));
            });
            """);
        var host = await p.StartAsync();
        await host.RunActionAsync("a", null, Ct);
        await p.WaitAsync("estado:succeeded:3");
        Assert.Empty(p.Log.Errors);
    }

    [Fact]
    public void InputGuard_OnlyTheGame_AndNoSystemShortcuts()
    {
        var window = new FakeWindow { Front = true, Cursor = true };
        var guard = new InputGuard(window);
        guard.Check(7, Keys(("W", KeyActionType.Tap)));
        guard.Check(7, Keys(("LALT", KeyActionType.Tap)));

        foreach (var key in new[] { "WIN", "vk_lwin", "KEY_RWIN", "super", "Print_Screen", "KEYVKLWIN" })
        {
            Refused(guard, Keys((key, KeyActionType.Tap)));
        }

        // Atalho montado num pedido só, em dois, e na ordem trocada.
        Refused(guard, Keys(("ALT", KeyActionType.Press), ("TAB", KeyActionType.Tap)));
        guard.Check(7, Keys(("TAB", KeyActionType.Tap)));
        guard.Check(7, Keys(("ctrl", KeyActionType.Press)));
        Refused(guard, Keys(("esc", KeyActionType.Tap)));
        guard.Check(7, Keys(("CTRL", KeyActionType.Release), ("ESC", KeyActionType.Press)));
        Refused(guard, Keys(("ALT", KeyActionType.Tap)));
        guard.Check(7, Keys(("ESC", KeyActionType.Release)));

        Refused(guard, new SendKeysRequest { Text = "oi", FocusWindow = "Bloco de Notas" });
        Refused(guard, new GamepadState { Buttons = { "guide" } });
        guard.Check(7, new GamepadState { Buttons = { "A" } });
        Refused(guard, new SendMouseRequest
        {
            Actions = { new MouseAction { Type = MouseActionType.MoveAbsolute }, new MouseAction { Type = MouseActionType.ButtonTap } },
        });
        window.Cursor = false;
        Refused(guard, new SendMouseRequest { Actions = { new MouseAction { Type = MouseActionType.ButtonTap } } });

        window.Front = false;
        Refused(guard, Keys(("W", KeyActionType.Tap)));
        Refused(guard, new SendKeysRequest { Text = "oi" });
        guard.Check(7, Keys(("W", KeyActionType.Release)));
        window.Front = true;
        Assert.Throws<InvalidOperationException>(() => guard.Check(0, Keys(("W", KeyActionType.Tap))));

        static SendKeysRequest Keys(params (string Key, KeyActionType Type)[] keys)
        {
            var request = new SendKeysRequest();
            request.Actions.AddRange(keys.Select(k => new KeyAction { Key = k.Key, Type = k.Type }));
            return request;
        }

        static void Refused(InputGuard guard, object request) => Assert.Throws<InvalidOperationException>(() => guard.Check(7, request));
    }

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Input_IsRefusedInAProject(string ext)
    {
        await using var p = new Project(Bridge, ext);
        p.Write("Acoes/Assincronas/a",
            "return action(\"a\", function(ctx) ctx.input.tapKey(\"W\") end)",
            "export default action(\"a\", async (ctx: any) => { await ctx.input.tapKey(\"W\"); });");
        var host = await p.StartAsync();
        await host.RunActionAsync("a", null, Ct);
        await p.WaitAsync("só funcionam com a janela do jogo na frente");
    }

    private sealed class FakeWindow : IGameWindow
    {
        public bool Front { get; set; }

        public bool Cursor { get; set; }

        public bool IsFront(uint processId) => Front;

        public bool IsUnderCursor(uint processId) => Cursor;
    }

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Templates_LoadAndRunWithoutErrors(string ext)
    {
        await using var p = new Project(Bridge, ext);
        var language = ext == "lua" ? ProjectLanguages.Lua : ProjectLanguages.TypeScript;
        foreach (var kind in ProjectTemplates.Kinds)
        {
            var text = ProjectTemplates.Create(kind, "Meu" + kind.Replace("-", "", StringComparison.Ordinal), "player.chat", language);
            TestUtil.WriteFile(p.Directory, $"{ProjectTemplates.FolderFor(kind, "player.chat")}/Meu{kind.Replace("-", "", StringComparison.Ordinal)}.{ext}", text);
        }

        var project = ScriptProject.Load(p.Directory);
        Assert.Equal(language, project.Language);
        Assert.Empty(ScriptProjectCheck.Check(project, project.GetSourceFiles().ToDictionary(f => f, File.ReadAllText)));

        await p.StartAsync();
        await p.WaitAsync("iniciado no jogo mock");
        await p.WaitAsync("conectado: mock");
        await p.Host.RunActionAsync("meusyncaction", ct: Ct);
        await p.WaitAsync("meusyncaction: olá");
        Assert.DoesNotContain(p.Log.Messages, m => m.Contains("erro em", StringComparison.Ordinal) && !m.Contains("cérebro", StringComparison.Ordinal));
    }

    [Fact]
    public void Check_UsesTheEditorText_AndPointsAtTheLine()
    {
        var dir = TestUtil.NewTempDirectory("lang-check");
        try
        {
            var project = ScriptProject.Create(dir, "x", null, "lua");
            Assert.True(File.Exists(Path.Combine(dir, ".modbridge", "types", "modbridge.lua")));
            Assert.True(File.Exists(Path.Combine(dir, ".luarc.json")));
            Assert.Equal(ProjectLanguages.Lua, ScriptProject.Load(dir).Language);
            Assert.Empty(project.GetSourceFiles()); // as anotações geradas não são código do projeto

            var file = Path.Combine(dir, "Principal", "a.lua");
            var found = Assert.Single(ScriptProjectCheck.Check(project, new Dictionary<string, string> { [file] = "local x = 1\nreturn {" }));
            Assert.Equal(("MB0030", file, 2), (found.Id, found.FilePath, found.Line));

            var twice = new Dictionary<string, string>
            {
                [file] = "return action('ir', function() end)",
                [Path.Combine(dir, "Principal", "b.lua")] = "return action('ir', function() end)",
            };
            Assert.Contains(ScriptProjectCheck.Check(project, twice), d => d.Id == "MB0005");

            // As regras de pasta e de perfil valem como no C#.
            string[] Ids(string path, string text) =>
                [.. ScriptProjectCheck.Check(project, new Dictionary<string, string> { [Path.Combine(dir, path)] = text }).Select(d => d.Id)];
            Assert.Equal(["MB0001"], Ids("Eventos/entity.died/a.lua", "return event('player.chat', function() end)"));
            Assert.Empty(Ids("Eventos/entity.todos/a.lua", "return event('entity.*', function() end)"));
            Assert.Equal(["MB0003"], Ids("Acoes/Sincronas/a.lua", "return action('ir', function() end, { sync = false })"));
            Assert.Empty(Ids("Acoes/Sincronas/a.lua", "return action('ir', function() end)"));
            const string Brain = "return { brain = 'b', profile = 'PERFIL', perceive = function() end, act = function() end }";
            Assert.Equal(["MB0007"], Ids("Principal/a.lua", Brain.Replace("PERFIL", "padrao")));
            Assert.Equal(["MB0008"], Ids("Cerebros/a.lua", Brain.Replace("PERFIL", "nao-existe")));
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    /// <summary>Cancelar de dentro de uma ação síncrona: a tarefa cancelada não pode entrar no motor pela thread que já está nele.</summary>
    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task SyncAction_CancelsARunningOne_WithoutStoppingTheEngine(string ext)
    {
        await using var p = new Project(Bridge, ext);
        p.Write("Acoes/Assincronas/ronda",
            """
            return action("ronda", function(ctx)
              ctx.log.info("ronda:andando")
              while true do ctx.sleep(20) end
            end)
            """,
            """
            export default action("ronda", async (ctx) => {
              ctx.log.info("ronda:andando");
              while (true) await ctx.sleep(20);
            });
            """);
        p.Write("Acoes/Sincronas/parar",
            """
            return action("parar", function(ctx)
              ctx.actions.cancel("ronda")
              ctx.log.info("parar:pediu")
            end)
            """,
            """
            export default action("parar", (ctx) => {
              ctx.actions.cancel("ronda");
              ctx.log.info("parar:pediu");
            });
            """);
        await p.StartAsync();
        for (var i = 1; i <= 20; i++)
        {
            var round = p.Host.RunActionAsync("ronda", null, Ct); // só acaba quando alguém cancela
            Assert.True(await TestUtil.PollAsync(() => p.Log.Messages.Count(m => m.Contains("ronda:andando", StringComparison.Ordinal)) == i, s_limit, Ct), $"a ronda não começou na volta {i}");
            await p.Host.RunActionAsync("parar", null, Ct).WaitAsync(s_limit, Ct);
            Assert.True(await TestUtil.PollAsync(() => p.Log.Messages.Count(m => m.Contains("parar:pediu", StringComparison.Ordinal)) == i, s_limit, Ct), $"o motor parou na volta {i}");
            await round.WaitAsync(s_limit, Ct).ContinueWith(t => Assert.False(t.Exception?.InnerException is TimeoutException, "a ronda não foi cancelada"), Ct);
        }
    }

    private static string MotorSection(string address) => $$"""
        "ai": { "address": {{System.Text.Json.JsonSerializer.Serialize(address)}}, "profiles": { "rapido": { "model": "Qwen3.5-0.8B", "maxTokens": 40 } } }
        """;

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Brain_PerceivesDecidesAndActs(string ext)
    {
        await using var motor = await FakeMotor.StartAsync();
        motor.Responder = _ => new FakeReply("""{ "acao": "fugir", "forca": 2 }""");
        await using var p = new Project(Bridge, ext, MotorSection(motor.AddressText));
        p.Write("Cerebros/guarda",
            """
            return {
              brain = "guarda", everyMs = 100, profile = "rapido",
              system = function(ctx) return "sistema-do-script" end,
              decision = { acao = { "atacar", "fugir" }, forca = "integer", alvo = "string?" },
              onStart = function(ctx) ctx.log.info("cerebro ligado") end,
              shouldThink = function(ctx, cycle) return cycle.number <= 2 end,
              perceive = function(ctx, p, cycle) p.note("visao", "vejo " .. cycle.brainName) end,
              act = function(ctx, d, cycle)
                ctx.sleep(5)
                ctx.log.info("agiu:" .. d.acao .. ":" .. math.tointeger(d.forca))
              end,
            }
            """,
            """
            export default component({
              brain: "guarda", everyMs: 100, profile: "rapido",
              system: () => "sistema-do-script",
              decision: { acao: ["atacar", "fugir"], forca: "integer", alvo: "string?" },
              onStart(ctx) { ctx.log.info("cerebro ligado"); },
              shouldThink: (ctx, cycle) => cycle.number <= 2,
              perceive(ctx, p, cycle) { p.note("visao", "vejo " + cycle.brainName); },
              async act(ctx, d, cycle) {
                await ctx.sleep(5);
                ctx.log.info(`agiu:${d.acao}:${d.forca}`);
              },
            });
            """);
        await p.StartAsync();
        await p.WaitAsync("cerebro ligado");
        await p.WaitAsync("agiu:fugir:2");

        var request = motor.Requests[0];
        Assert.Contains("sistema-do-script", request.System, StringComparison.Ordinal);
        Assert.Contains("vejo guarda", request.Text, StringComparison.Ordinal);
        Assert.Contains("\"atacar\"", request.JsonSchema, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Brain_WithTools_CallsTheScript_AndFallsBackWithoutAi(string ext)
    {
        await using var motor = await FakeMotor.StartAsync();
        motor.Responder = r => r.ToolResults.Count > 0
            ? new FakeReply("resposta:" + r.ToolResults[0].Content)
            : new FakeReply("", [("somar", """{ "a": 2, "b": 3 }""")]);
        await using var p = new Project(Bridge, ext, MotorSection(motor.AddressText));
        p.Write("Cerebros/contas",
            """
            return {
              brain = "contas", everyMs = 100, system = "contas",
              perceive = function(ctx, p) p.note("pergunta", "quanto e 2+3?") end,
              tools = function(ctx)
                return ctx.emptyTools().add("somar", "soma", { a = "integer", b = "integer" }, function(ctx, a) return "=" .. math.tointeger(a.a + a.b) end)
              end,
              fallback = function(ctx, cycle, error) return "reserva" end,
              act = function(ctx, text) ctx.log.info("disse " .. text) end,
            }
            """,
            """
            export default component({
              brain: "contas", everyMs: 100, system: "contas",
              perceive(ctx, p) { p.note("pergunta", "quanto e 2+3?"); },
              tools: (ctx) => ctx.emptyTools().add("somar", "soma", { a: "integer", b: "integer" }, async (ctx, a) => "=" + (a.a + a.b)),
              fallback: () => "reserva",
              act(ctx, text) { ctx.log.info("disse " + text); },
            });
            """);
        await p.StartAsync();
        await p.WaitAsync("disse resposta:=5");

        await motor.StopAsync();
        await p.WaitAsync("disse reserva");
    }

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Reflex_SensesAndRunsTheAction(string ext)
    {
        await using var p = new Project(Bridge, ext);
        p.Write("Reflexos/defesa",
            """
            return {
              reflex = "defesa", tickMs = 50,
              configure = function(ctx, r)
                r.sense(function(ctx) return { ameaca = "lobo", vida = 5 } end)
                r.category("ameaca", function(ctx, s) return s.ameaca end)
                r.action("fugir", "foge").duration(100).run(function(ctx, s) ctx.log.info("reflexo:" .. s.ameaca) end)
              end,
            }
            """,
            """
            export default component({
              reflex: "defesa", tickMs: 50,
              configure(ctx, r) {
                r.sense(async () => ({ ameaca: "lobo", vida: 5 }));
                r.category("ameaca", (ctx, s) => s.ameaca);
                r.action("fugir", "foge").duration(100).run((ctx, s) => ctx.log.info("reflexo:" + s.ameaca));
              },
            });
            """);
        await p.StartAsync();
        await p.WaitAsync("reflexo:lobo");
    }

    [Theory]
    [InlineData("lua")]
    [InlineData("ts")]
    public async Task Coop_MessagesReachTheSameModOnTheOtherSide(string ext)
    {
        var host = Bridge;
        var guest = new BridgeFixture();
        await guest.InitializeAsync();
        try
        {
            var udp = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
            var port = (uint)((System.Net.IPEndPoint)udp.Client.LocalEndPoint!).Port;
            udp.Dispose();

            await using var a = new Project(host, ext);
            await using var b = new Project(guest, ext);
            foreach (var p in new[] { a, b })
            {
                p.Write("Eventos/recado",
                    """
                    return event("coop.message", function(ctx, e)
                      ctx.log.info("recado:" .. e.data.name .. ":" .. e.data.value.texto .. ":" .. e.data.player)
                      if e.data.name == "oi" then ctx.coop.send("volta", { texto = "recebi" }, e.data.peer) end
                    end)
                    """,
                    """
                    export default event("coop.message", async (ctx, e) => {
                      ctx.log.info(`recado:${e.data.name}:${e.data.value.texto}:${e.data.player}`);
                      if (e.data.name === "oi") await ctx.coop.send("volta", { texto: "recebi" }, e.data.peer);
                    });
                    """);
                p.Write("Acoes/mandar",
                    """return action("mandar", function(ctx) ctx.coop.send("oi", { texto = "ola" }) end)""",
                    """export default action("mandar", async (ctx) => { await ctx.coop.send("oi", { texto: "ola" }); });""");
            }

            await a.StartAsync();
            await b.StartAsync();
            var room = await host.Client.Coop.HostAsync(new CoopHostRequest { Session = host.Session.Id, PlayerName = "Ana", Port = port, Address = "127.0.0.1", MaxPlayers = 2 }, Ct);
            try
            {
                // O pedido de entrada só existe como aviso: escuta antes de pedir.
                using var watching = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                watching.CancelAfter(s_limit);
                await using var updates = host.Client.Coop.WatchAsync(watching.Token).GetAsyncEnumerator(watching.Token);
                Assert.True(await updates.MoveNextAsync()); // a situação atual
                var join = guest.Client.Coop.JoinAsync(new CoopJoinRequest { Session = guest.Session.Id, PlayerName = "Bia", Invite = room.Invite }, Ct);
                while (updates.Current.UpdateCase != CoopUpdate.UpdateOneofCase.JoinAsked)
                {
                    Assert.True(await updates.MoveNextAsync());
                }

                await host.Client.Coop.ApproveAsync(updates.Current.JoinAsked.Peer, true, ct: Ct);
                await join.WaitAsync(s_limit, Ct);
                Assert.True(await TestUtil.PollAsync(async () => (await host.Client.Coop.GetRoomAsync(Ct)).Peers.Count(q => q.Ready) == 2, s_limit, Ct));

                // Convidado → host, e a resposta só para quem mandou.
                await b.Host.RunActionAsync("mandar", ct: Ct);
                await a.WaitAsync("recado:oi:ola:Bia");
                await b.WaitAsync("recado:volta:recebi:Ana");
            }
            finally
            {
                await guest.Client.Coop.LeaveAsync(ct: Ct);
                await host.Client.Coop.LeaveAsync(ct: Ct);
            }
        }
        finally
        {
            await guest.DisposeAsync();
        }
    }

    private sealed class Project : IAsyncDisposable
    {
        private readonly string _ext;
        private readonly CancellationTokenSource _stop = new();
        private Task _ticks = Task.CompletedTask;

        public Project(BridgeFixture bridge, string ext, string? section = null)
        {
            _ext = ext;
            Directory = TestUtil.NewTempDirectory("lang-" + ext);
            var manifest = ScriptProject.Create(Directory, "lang").ManifestPath;
            if (section is not null)
            {
                File.WriteAllText(manifest, $$"""{ "formatVersion": 1, "name": "lang", "description": "", "sdkVersion": "0.1", "tickMs": 50, "session": "", {{section}} }""");
            }

            Host = new ProjectHost(bridge.Client, bridge.Session, new ProjectHostOptions
            {
                ProjectDirectory = Directory,
                WatchForChanges = false,
                PersistState = false,
                Log = Log,
            });
        }

        public string Directory { get; }

        public CapturingLog Log { get; } = new("lang");

        public ProjectHost Host { get; }

        public string PathOf(string name) => Path.Combine(Directory, name.Replace('/', Path.DirectorySeparatorChar) + "." + _ext);

        public void Write(string name, string lua, string ts) => TestUtil.WriteFile(Directory, name + "." + _ext, _ext == "lua" ? lua : ts);

        public async Task<ProjectHost> StartAsync()
        {
            var build = await Host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            _ticks = Host.RunTickLoopAsync(TimeSpan.FromMilliseconds(20), 0, _stop.Token);
            return Host;
        }

        public async Task WaitAsync(string text) =>
            Assert.True(await TestUtil.PollAsync(() => Log.Contains(text), s_limit, Ct), $"faltou \"{text}\" em:{Environment.NewLine}{string.Join(Environment.NewLine, Log.Messages)}");

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _ticks;
            await Host.DisposeAsync();
            _stop.Dispose();
            TestUtil.TryDelete(Directory);
        }
    }
}
