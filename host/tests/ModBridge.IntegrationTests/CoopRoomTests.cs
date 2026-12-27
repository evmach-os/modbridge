using ModBridge.Coop;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>A sala vista do SDK (CONTRACTS §26). O jogo simulado não tem co-op: aqui não se abre sala nenhuma.</summary>
[Collection(BridgeCollection.Name)]
public sealed class CoopRoomTests(BridgeFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Peek_AndDescribe_SayWhyNot()
    {
        fixture.SkipIfUnavailable();
        var client = fixture.Session.Client;
        await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(() => client.Coop.PeekAsync("MB1-nada", Ct));
        var refused = await Assert.ThrowsAnyAsync<ModBridgeException>(() => client.Coop.DescribeAsync(CoopRoomCard.Write(new()), Ct));
        Assert.Contains("nenhuma sala", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hands_ComeFromVrStatus()
    {
        fixture.SkipIfUnavailable();
        var active = fixture.Session.Capabilities.Has(CapabilityNames.VrStatus) && (await fixture.Session.Vr.GetStatusAsync(Ct)).Active;
        Assert.Equal(active, await new SessionGame(fixture.Session).HasHandsAsync(Ct));
    }

    [Theory]
    [InlineData("loot_remove", CapabilityNames.CoopCombat)]
    [InlineData("experience", CapabilityNames.CoopCombat)]
    [InlineData("stream", CapabilityNames.CoopPose)]
    public void EachPrimitive_NeedsItsCapability(string action, string capability)
    {
        var request = action switch
        {
            "loot_remove" => new CoopRequest { LootRemove = new CoopLootRemove() },
            "experience" => new CoopRequest { Experience = new CoopExperience() },
            _ => new CoopRequest { Stream = new CoopStream() },
        };
        Assert.Equal(capability, CoopGameApi.CapabilityFor(request));
    }
}
