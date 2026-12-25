using Google.Protobuf;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>Protocolo 1.10: a voz da companheira pelo jogo (CONTRACTS §25), com o bridge real e o mock.</summary>
[Collection(BridgeCollection.Name)]
public sealed class CompanionVoiceGameTests(BridgeFixture bridge)
{
    private static CompanionVoiceChunk Piece(ulong utterance, uint seq, Action<CompanionVoiceChunk>? edit = null)
    {
        var chunk = new CompanionVoiceChunk { Utterance = utterance, Seq = seq, Data = ByteString.CopyFrom(new byte[2_404]), SampleRate = 24_000, Volume = 0.8f };
        edit?.Invoke(chunk);
        return chunk;
    }

    [Fact]
    public async Task Voice_GoesThroughTheBridge_AndIsValidated()
    {
        Assert.True(ProtocolInfo.Minor >= 10);
        bridge.SkipIfUnavailable();
        var session = bridge.Session;
        Assert.True(session.Capabilities.Has(CapabilityNames.CompanionVoice));
        Assert.Equal("ima_adpcm", session.Capabilities.GetParam(CapabilityNames.CompanionVoice, "codec")?.AsString());
        var her = await session.Companions.SpawnAsync("Voz", ct: TestContext.Current.CancellationToken);
        try
        {
            var source = new CompanionVoiceSource(session, her.Id);
            Assert.True(source.PlaysInGame);
            Assert.Equal((true, 1), await source.SendAsync(Piece(7, 0), TestContext.Current.CancellationToken));
            Assert.Equal((false, 0), await source.SendAsync(Piece(8, 0, c => c.SkipOwner = true), TestContext.Current.CancellationToken));
            await source.SendAsync(Piece(8, 1, c => (c.Data, c.End) = (ByteString.Empty, true)), TestContext.Current.CancellationToken);
            await source.SendAsync(new CompanionVoiceChunk { Utterance = 8, Cancel = true }, TestContext.Current.CancellationToken);

            var unknown = await Assert.ThrowsAsync<ModBridgeUnavailableException>(() => source.SendAsync(Piece(9, 3), TestContext.Current.CancellationToken));
            Assert.Contains("voice_unknown", unknown.Message, StringComparison.Ordinal);
            await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(() => source.SendAsync(Piece(9, 0, c => c.SampleRate = 48_000), TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ModBridgeInvalidArgumentException>(
                () => source.SendAsync(Piece(9, 0, c => c.Data = ByteString.CopyFrom(new byte[13_000])), TestContext.Current.CancellationToken));

            // Nasce ao lado do dono: dá para dizer de onde a voz vem.
            var place = await source.LocateAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(place);
            Assert.InRange(place.Value.DistanceM, 0.1, 30);
            Assert.Null(await new CompanionVoiceSource(session, "ninguem").LocateAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            await session.Companions.DespawnAsync(her.Id, TestContext.Current.CancellationToken);
        }
    }
}
