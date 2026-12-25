using System.Text.Json.Nodes;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// O "Parceiro sem IA" pensa um plano de trás para frente, EXPLICA e PERGUNTA antes de começar (plano comprido), aceita
/// "não"/"sim" no chat e volta quando o dono chama — contra o bridge real com o mock.
/// </summary>
[Collection(BridgeCollection.Name)]
public sealed class PartnerThoughtPlanTests
{
    private readonly BridgeFixture _bridge;

    public PartnerThoughtPlanTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LongPlan_IsExplainedAndAsked_NoDropsIt_YesStarts_AndCallingBringsHimBack()
    {
        _bridge.SkipIfUnavailable();
        var session = _bridge.Session;
        Assert.SkipUnless(
            session.Capabilities.HasAll(CapabilityNames.WorldBlocks, CapabilityNames.CompanionDig, CapabilityNames.CompanionCraft),
            "o mock não declara world.blocks/companion.dig/companion.craft.");

        var dir = TestUtil.NewTempDirectory("nativo-plano");
        TestUtil.CopyDirectory(Path.Combine(BuiltInNativesTests.NativesDirectory, "parceiro"), dir);
        var manifestPath = Path.Combine(dir, ScriptProject.ManifestFileName);
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["optionValues"] = new JsonObject { ["jogo"] = "minecraft" };
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        var before = (await session.Companions.ListAsync(Ct)).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var log = new CapturingLog("plano");
        try
        {
            await using var host = new ProjectHost(_bridge.Client, session, new ProjectHostOptions
            {
                ProjectDirectory = dir,
                WatchForChanges = false,
                PersistState = false,
                Log = log,
            });
            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);
            await WaitForAsync(log, 1, "modo escolhido pelo dono"); // chegou e já atende

            // De mochila vazia: madeira → picareta de madeira → pedra → picareta de pedra → ferro.
            await session.Player.ChatAsync("!obter ferro 2", ct: Ct);
            await WaitForAsync(log, 1, "Posso ir?");
            var question = log.Messages.First(m => m.Contains("Posso ir?", StringComparison.Ordinal));
            Assert.Contains("juntar 3 de madeira", question, StringComparison.Ordinal);
            Assert.Contains("fazer uma picareta de pedra", question, StringComparison.Ordinal);
            Assert.Contains("minerar 2 de ferro", question, StringComparison.Ordinal);

            await session.Player.ChatAsync("não", ct: Ct);
            await WaitForAsync(log, 1, "(não) ao plano que propus", "o dono não quis");
            await WaitForAsync(log, 1, "o dono não quis");

            // Outra ordem com a pergunta no ar vale; e o "sim" começa.
            await session.Player.ChatAsync("!obter ferro 2", ct: Ct);
            await WaitForAsync(log, 2, "Posso ir?");
            await session.Player.ChatAsync("sim", ct: Ct);
            await WaitForAsync(log, 1, "(sim) ao plano que propus");

            await session.Player.ChatAsync("!vem", ct: Ct);
            await WaitForAsync(log, 1, "vir até o dono", "vem: ", "chegou perto", "Cheguei", "cancelad");

            run.Cancel();
            await ticks;
            await pump;
            await host.StopAsync(Ct);
            Assert.True(host.ErrorCount == 0, string.Join(Environment.NewLine, log.Errors));
        }
        finally
        {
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

    private static async Task WaitForAsync(CapturingLog log, int times, params string[] texts)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < until)
        {
            if (texts.Any(t => TestUtil.CountMessages(log, t) >= times))
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Fail($"o log não mostrou \"{string.Join("\" nem \"", texts)}\" ({times}x):{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages.TakeLast(25))}");
    }
}
