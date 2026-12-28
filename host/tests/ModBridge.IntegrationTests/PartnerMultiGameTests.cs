using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Os nativos multi-jogo, compilados e carregados à parte (sem o bridge): a escolha do perfil do jogo
/// (Compartilhado/PartnerGame.cs), as receitas por pasta de jogo, os apelidos das habilidades do Skyrim
/// (Compartilhado/Jogos/Skyrim/SkyrimActs.cs), os argumentos do "!esperar" e a regra de controle
/// (Compartilhado/PartnerControl.cs).
/// </summary>
public sealed class PartnerMultiGameUnitTests
{
    private static readonly Lazy<Assembly> Native = new(() => CompileNative("parceiro"));
    private static readonly Lazy<Assembly> AiNative = new(() => CompileNative("parceiro-ia"));

    [Theory]
    [InlineData("skyrim", "minecraft", "", "Skyrim")]                       // a opção manda
    [InlineData("minecraft", "skyrim", "", "Minecraft")]
    [InlineData("auto", "skyrim", "", "Skyrim")]                            // depois, o jogo da sessão
    [InlineData("auto", "minecraft", "companion.abilities", "Minecraft")]
    [InlineData("auto", "mock", "world.blocks,companion.abilities", "Minecraft")] // jogo de blocos (o mock declara tudo)
    [InlineData("auto", "outro", "companion.abilities", "Skyrim")]           // RPG pelas capacidades
    [InlineData("auto", "outro", "events.quest", "Skyrim")]
    [InlineData("auto", "cyberpunk", "companion.spawn,companion.control", "Cyberpunk")]
    [InlineData("cyberpunk", "mock", "world.blocks", "Cyberpunk")]
    [InlineData("", "outro", "", "Generic")]                                // sem pistas: só o que o jogo declara
    public void Choose_FollowsOptionThenGameThenCapabilities(string option, string game, string caps, string expected)
    {
        var set = new CapabilitySet(caps.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(c => new Capability { Name = c, Version = 1 }));
        var result = (ITuple)Call("PartnerGame", "Choose", option, game, set)!;
        Assert.Equal(expected, result[0]!.ToString());
        Assert.False(string.IsNullOrWhiteSpace((string?)result[1]));
    }

    [Theory]
    [InlineData("C:/p/Planos/skyrim/curar_dono.json", "Skyrim", true)]
    [InlineData("C:/p/Planos/skyrim/curar_dono.json", "Minecraft", false)]
    [InlineData("C:/p/Planos/minecraft/obter_ferro.json", "Minecraft", true)]
    [InlineData("C:/p/Planos/Minecraft/obter_ferro.json", "Skyrim", false)]
    [InlineData("C:/p/Planos/cyberpunk/ronda.json", "Cyberpunk", true)]
    [InlineData("C:/p/Planos/cyberpunk/ronda.json", "Minecraft", false)]
    [InlineData("C:/p/Planos/minecraft/obter_ferro.json", "Cyberpunk", false)]
    [InlineData("C:/p/Planos/comum.json", "Skyrim", true)]                  // direto em Planos/: vale em todos
    [InlineData("C:/p/Planos/minhas/comum.json", "Minecraft", true)]        // subpasta que não é de jogo: também
    [InlineData(null, "Skyrim", true)]                                     // receita em código
    public void OwnsRecipe_ByGameFolder(string? path, string kind, bool expected)
    {
        var enumType = Find("PartnerGameKind");
        var method = Find("PartnerGame").GetMethod("OwnsRecipe", [typeof(string), enumType])!;
        Assert.Equal(expected, (bool)method.Invoke(null, [path, Enum.Parse(enumType, kind)])!);
    }

    [Theory]
    [InlineData("heal,flames", "cura", "heal")]
    [InlineData("heal,flames", "Curar", "heal")]
    [InlineData("heal,flames", "fogo", "flames")]
    [InlineData("heal,flames", "flames", "flames")]
    [InlineData("heal,flames", "raio", null)]
    [InlineData("Healing_Hands,Firebolt", "cura", "Healing_Hands")]        // o nome do jogo manda
    [InlineData("Healing_Hands,Firebolt", "fogo", "Firebolt")]
    [InlineData("", "cura", null)]                                          // jogo sem habilidades
    public void AbilityFor_UsesTheDeclaredNameOrAnAlias(string declared, string wanted, string? expected)
    {
        IReadOnlyList<string> list = declared.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var method = Find("SkyrimActs").GetMethod("AbilityFor", [typeof(IReadOnlyList<string>), typeof(string)])!;
        Assert.Equal(expected, (string?)method.Invoke(null, [list, wanted]));
    }

    [Theory]
    [InlineData("", false, 0)]
    [InlineData("passear", true, 0)]
    [InlineData("passear 8", true, 8)]
    [InlineData("12", false, 12)]
    [InlineData("acampar 500", true, 64)]                                    // raio no máximo 64 m
    public void WaitArgs_ReadSandboxAndRadius(string rest, bool sandbox, double radius)
    {
        var result = (ITuple)Call("SkyrimCommands", "WaitArgs", rest)!;
        Assert.Equal(sandbox, (bool)result[0]!);
        Assert.Equal(radius, (double)result[1]!);
    }

    // Cyberpunk: um nome da história só passa depois que o jogador falou nele.
    [Theory]
    [InlineData("Bora pro bar?", "", "Bora pro bar?")]
    [InlineData("A chuva tá forte. O Jackie ia gostar.", "", "A chuva tá forte.")]
    [InlineData("O Jackie ia gostar.", "jackie", "O Jackie ia gostar.")]
    [InlineData("Cuidado com o Relic na sua cabeça.", "jackie", "Disso eu não sei nada. Me conta você.")]
    [InlineData("A Arasaka manda em tudo aqui.", "", "A Arasaka manda em tudo aqui.")] // qualquer morador conhece
    public void Cyberpunk_DoesNotTellTheStoryFirst(string line, string known, string expected)
    {
        var clean = AiNative.Value.GetType("CyberpunkMind", throwOnError: true)!.GetMethod("Clean")!;
        Assert.Equal(expected, clean.Invoke(null, [line, known.Split(',', StringSplitOptions.RemoveEmptyEntries)]));
    }

    [Fact]
    public void Cyberpunk_ReturnsOnlyAfterTheSceneIsReallyOver()
    {
        var start = DateTimeOffset.UtcNow;
        bool Clear(bool inScene, double seconds) => (bool)Call("CyberpunkScenes", "Clear", inScene, start.AddSeconds(seconds))!;
        Assert.False(Clear(true, 0));
        Assert.False(Clear(false, 1));
        Assert.False(Clear(true, 3));   // só a pausa entre duas falas
        Assert.False(Clear(false, 4));
        Assert.True(Clear(false, 8.5));
    }

    [Fact]
    public void ControlRule_ReleaseAndRestoreAreIdempotent()
    {
        Assert.False((bool)Property("PartnerControl", "GameHolds")!);
        Assert.True((bool)Call("PartnerControl", "Release", "dialogue")!);   // a primeira vez avisa
        Assert.False((bool)Call("PartnerControl", "Release", "dialogue")!);  // de novo (evento + estado): não
        Assert.True((bool)Property("PartnerControl", "GameHolds")!);
        Assert.Equal("dialogue", Property("PartnerControl", "Cause"));
        Assert.Equal("um diálogo", Call("PartnerControl", "Describe", "dialogue"));
        Assert.True((bool)Call("PartnerControl", "Restore")!);
        Assert.False((bool)Call("PartnerControl", "Restore")!);
        Assert.False((bool)Property("PartnerControl", "GameHolds")!);
        Assert.True((bool)Call("Partner", "TakeFollowRequest")!);           // ao soltar: seguir de novo (o host decide)
    }

    [Fact]
    public void SkyrimSkills_OnlyUseProtocolPrimitives_AndGateTheMissingOnes()
    {
        var specs = (System.Collections.IEnumerable)Find("PartnerSkills").GetField("Skyrim", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var names = specs.Cast<object>().Select(s => (string)s.GetType().GetProperty("Name")!.GetValue(s)!).ToList();
        Assert.Equal(
            ["seguir", "esperar", "vaguear", "ir_ate", "interagir", "saquear_corpo", "usar_habilidade", "curar_jogador",
             "mudar_aparencia", "entregar", "equipar", "falar", "minerar_veio", "forjar", "acender_tocha", "abrir_fechadura"],
            names);

        // As que dependem de uma primitiva que falta no contrato têm o TODO(fase-8, skyrim) com o nome dela.
        var source = File.ReadAllText(Path.Combine(BuiltInNativesTests.NativesDirectory, "parceiro", "Compartilhado", "Jogos", "Skyrim", "SkyrimActs.cs"));
        foreach (var missing in new[] { "ore_vein", "forge", "torch", "unlock" })
        {
            Assert.Contains(missing, source);
        }

        Assert.True(source.Split("TODO(fase-8, skyrim)").Length - 1 >= 4);
    }

    internal static Assembly CompileNative(string id)
    {
        var dir = Path.Combine(BuiltInNativesTests.NativesDirectory, id);
        var project = ScriptProject.Load(dir);
        var sources = project.GetSourceFiles().Select(p => new ScriptSourceFile(p, File.ReadAllText(p))).ToList();
        var result = new ScriptCompiler().CompileFiles(sources);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var context = new AssemblyLoadContext($"{id}-multijogo-{Guid.NewGuid():N}");
        return context.LoadFromStream(new MemoryStream(result.PeImage!));
    }

    private static object? Call(string type, string method, params object?[] args) =>
        Find(type).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == method && m.GetParameters().Length == args.Length)
            .Invoke(null, args);

    private static object? Property(string type, string property) =>
        Find(type).GetProperty(property, BindingFlags.Public | BindingFlags.Static)!.GetValue(null);

    private static Type Find(string name) => Native.Value.GetType(name, throwOnError: true)!;
}

/// <summary>
/// O nativo "Parceiro sem IA" no perfil do SKYRIM (opção "jogo" = skyrim) contra o bridge real com o mock, que simula o
/// protocolo 1.9 (CONTRACTS §22.7): a companheira chega, espera, abre o baú (interact), cura o jogador (use_ability
/// heal no jogador), guarda a missão e o lugar na memória do personagem e respeita a regra de controle no diálogo.
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class PartnerSkyrimProfileTests
{
    private readonly BridgeFixture _bridge;

    public PartnerSkyrimProfileTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SkyrimProfile_RunsTheCompanionAgainstTheMock()
    {
        _bridge.SkipIfUnavailable();
        var session = _bridge.Session;
        Assert.SkipUnless(
            session.Capabilities.HasAll(CapabilityNames.CompanionInteract, CapabilityNames.CompanionAbilities, CapabilityNames.EventsQuest),
            "o mock não declara as capacidades do protocolo 1.9 (bridge antigo?).");

        var dir = TestUtil.NewTempDirectory("nativo-skyrim");
        TestUtil.CopyDirectory(Path.Combine(BuiltInNativesTests.NativesDirectory, "parceiro"), dir);
        var manifestPath = Path.Combine(dir, ScriptProject.ManifestFileName);
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["optionValues"] = new JsonObject { ["jogo"] = "skyrim" };
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        var before = (await session.Companions.ListAsync(Ct)).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var log = new CapturingLog("skyrim");
        var errors = new List<string>();
        try
        {
            await using var host = new ProjectHost(_bridge.Client, session, new ProjectHostOptions
            {
                ProjectDirectory = dir,
                WatchForChanges = false,
                PersistState = false,
                Log = log,
            });
            host.ScriptError += (_, e) =>
            {
                lock (errors)
                {
                    errors.Add($"{e.Script} {e.Phase}: {e.ExceptionType}: {e.Message}");
                }
            };

            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);

            await WaitForAsync(log, "perfil do jogo: Skyrim");
            await WaitForAsync(log, "chegou", "reencontrad");
            Assert.True(TestUtil.CountMessages(log, "planos (Skyrim)") > 0, "as habilidades do Skyrim não foram registradas");

            // esperar (wait), o baú (interact) e a cura no jogador (use_ability heal).
            await session.Player.ChatAsync("!esperar passear 5", ct: Ct);
            await WaitForAsync(log, "esperar passeando: ok");
            await session.Player.ChatAsync("!abrir mock:chest", ct: Ct);
            await WaitForAsync(log, "usar o objeto: ok", "usar o objeto: não deu");
            Assert.True(TestUtil.CountMessages(log, "usar o objeto: ok") > 0, string.Join(Environment.NewLine, log.Messages.TakeLast(15)));
            await session.Player.ChatAsync("!curar", ct: Ct);
            await WaitForAsync(log, "curar: ok", "curar: não deu");

            // sem "!": as ordens comuns, com o alvo achado pelo host (world.objects) — e o que não há, dito como é.
            await session.Player.ChatAsync("fecha o baú", ct: Ct);
            await WaitForAsync(log, "Fechei o baú.");
            await session.Player.ChatAsync("abre o barril aqui perto", ct: Ct);
            await WaitForAsync(log, "Não achei nenhum barril");
            await session.Player.ChatAsync("vem comigo", ct: Ct);
            await WaitForAsync(log, "modo escolhido: seguir");
            await Task.Delay(1500, Ct); // o "seguir" sai no próximo pensamento e substituiria o ataque

            // o combate é do jogo: a vitória conta pelo entity.died, uma vez só.
            var me = (await session.Companions.ListAsync(Ct)).Single(c => !before.Contains(c.Id));
            var wolf = await session.World.SpawnEntityAsync("mock:wolf", me.Position!, ct: Ct);
            await session.Companions.AttackAsync(me.Id, wolf.Id, Ct);
            await WaitForAsync(log, "1 nesta execução, 1 neste mundo");

            // memória do personagem: a missão e o lugar.
            await session.Player.ChatAsync("/mb quest mock:q1 0", ct: Ct);
            await WaitForAsync(log, "missão \"q1\": started"); // o mock dá o nome "q1" à missão "mock:q1"
            await session.Player.ChatAsync("/mb location mock:inn interior", ct: Ct);
            await WaitForAsync(log, "primeira vez");

            // a regra de controle: o diálogo segura a companheira por 1 s; nenhuma ordem sai, e depois ela volta.
            await session.Player.ChatAsync("/mb dialogue Que dia bonito", ct: Ct);
            await WaitForAsync(log, "o jogo pegou", "o jogo está com"); // pelo evento ou pelo estado (o que chegar antes)
            await WaitForAsync(log, "o jogo soltou");

            run.Cancel();
            await ticks;
            await pump;
            await host.StopAsync(Ct);
            Assert.True(host.ErrorCount == 0, string.Join(Environment.NewLine, errors.Concat(log.Errors)));
            Assert.Contains(log.Messages, m => m.Contains("fica com você no jogo", StringComparison.Ordinal)); // no Skyrim ela fica
        }
        finally
        {
            // No perfil do Skyrim a companheira fica no mundo ao parar: o teste limpa o mock para os outros.
            foreach (var companion in await session.Companions.ListAsync(Ct))
            {
                if (!before.Contains(companion.Id))
                {
                    try
                    {
                        await session.Companions.DespawnAsync(companion.Id, Ct);
                    }
                    catch (ModBridgeException)
                    {
                    }
                }
            }
        }
    }

    // Espera (até 15 s) uma mensagem do log com um dos textos.
    private static async Task WaitForAsync(CapturingLog log, params string[] texts)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < until)
        {
            if (texts.Any(t => TestUtil.CountMessages(log, t) > 0))
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail($"o log não mostrou \"{string.Join("\" nem \"", texts)}\":{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages.TakeLast(25))}");
    }
}
