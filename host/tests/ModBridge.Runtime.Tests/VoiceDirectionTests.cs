using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using ModBridge.Protocol.V1;
using ModBridge.Runtime.Listening;
using ModBridge.Runtime.Speaking;
using ModBridge.Scripting;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Uma companheira de mentira: guarda os pedaços que o jogo receberia.</summary>
internal sealed class FakeSource : IVoiceSource
{
    public ConcurrentQueue<CompanionVoiceChunk> Chunks { get; } = new();

    public VoicePlace? Place { get; set; }

    public bool PlaysInGame { get; set; } = true;

    public bool OwnerHears { get; set; } = true;

    public int Others { get; set; }

    /// <summary>A partir deste pedaço o jogo recusa.</summary>
    public int FailsAt { get; set; } = int.MaxValue;

    /// <summary>Este pedaço demora demais, uma vez (o jogo travou um instante).</summary>
    public uint? StallsOnceAt { get; set; }

    public Task<VoicePlace?> LocateAsync(CancellationToken ct) => Task.FromResult(Place);

    public Task<(bool Owner, int Listeners)> SendAsync(CompanionVoiceChunk chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!chunk.Cancel && chunk.Seq >= FailsAt)
        {
            throw new InvalidOperationException("o jogo recusou");
        }

        if (!chunk.Cancel && chunk.Seq == StallsOnceAt)
        {
            StallsOnceAt = null;
            throw new OperationCanceledException("o jogo demorou");
        }

        Chunks.Enqueue(chunk);
        var owner = OwnerHears && !chunk.SkipOwner;
        return Task.FromResult((owner, (owner ? 1 : 0) + (chunk.SkipOthers ? 0 : Others)));
    }
}

/// <summary>De onde a voz vem e por onde ela toca (CONTRACTS §25), sem som.</summary>
public sealed class VoiceDirectionTests
{
    private static readonly CompanionVoiceSettings On = new() { Enabled = true, Volume = 100 };

    // Minecraft (y para cima): yaw 0 olha para +z (sul), 90 para -x (oeste). Skyrim (z para cima): 0 = +y (norte), 90 = +x (leste).
    [Theory]
    [InlineData(false, 0, -5, 0, 0, 1, 0)]    // olhando para o sul, o oeste fica à direita
    [InlineData(false, 0, 5, 0, 0, -1, 0)]
    [InlineData(false, 0, 0, 0, 5, 0, 1)]
    [InlineData(false, 90, 0, 0, -5, 1, 0)]   // olhando para o oeste, o norte fica à direita
    [InlineData(false, 180, 5, 0, 0, 1, 0)]   // olhando para o norte, o leste fica à direita
    [InlineData(false, -90, 0, 0, 5, 1, 0)]   // olhando para o leste, o sul fica à direita
    [InlineData(true, 0, 5, 0, 0, 1, 0)]      // olhando para o norte, o leste fica à direita
    [InlineData(true, 0, 0, 5, 0, 0, 1)]
    [InlineData(true, 90, 0, -5, 0, 1, 0)]    // olhando para o leste, o sul fica à direita
    [InlineData(true, 180, -5, 0, 0, 1, 0)]   // olhando para o sul, o oeste fica à direita
    [InlineData(true, 270, 0, 5, 0, 1, 0)]    // olhando para o oeste, o norte fica à direita
    public void Place_FollowsEachGamesAxes(bool zUp, double yaw, double x, double y, double z, double side, double front)
    {
        var place = VoicePlace.From(new Vec3(100, 100, 100), yaw, new Vec3(100 + x, 100 + y, 100 + z), zUp);
        Assert.Equal((side, front, 5.0), (Math.Round(place.Side, 6), Math.Round(place.Front, 6), Math.Round(place.DistanceM, 6)));
        var gain = VoiceDirection.Of(place, On);
        Assert.Equal(Math.Sign(side), Math.Sign(gain.Right - gain.Left)); // à direita soa à direita
    }

    [Fact]
    public void Gain_FadesWithDistance_ButNeverDisappears()
    {
        static float Loudest(VoiceGain g) => Math.Max(g.Left, g.Right);
        var near = Loudest(VoiceDirection.Of(new VoicePlace(0, 1, 2), On));
        var far = Loudest(VoiceDirection.Of(new VoicePlace(0, 1, 15), On));
        var gone = Loudest(VoiceDirection.Of(new VoicePlace(1, 0, 5_000), On));
        Assert.Equal(1f, near);
        Assert.InRange(far, 0.36f, 0.6f);
        Assert.InRange(gone, 0.35f, 0.36f);
        Assert.Equal(0.35f, Loudest(VoiceDirection.Of(new VoicePlace(0, -1, 5_000), On)), 3);

        // Sem posição, ou com a opção desligada: centro. Colada em quem ouve: quase no centro.
        Assert.Equal(new VoiceGain(1, 1), VoiceDirection.Of(null, On));
        Assert.Equal(new VoiceGain(0.5f, 0.5f), VoiceDirection.Of(new VoicePlace(1, 0, 9), On with { Directional = false, Volume = 50 }));
        Assert.InRange(VoiceDirection.Of(new VoicePlace(1, 0, 0.1), On).Left, 0.9f, 1f);
        Assert.Equal(default, VoicePlace.From(new Vec3(1, 1, 1), 0, new Vec3(1, 1, 1), true));
    }

    [Fact]
    public async Task Direction_FollowsHerWhileSheSpeaks()
    {
        var her = new FakeSource { Place = new VoicePlace(1, 0, 3) };
        using var direction = new VoiceDirection(her, () => On);
        await TestUtil.WaitUntilAsync(() => direction.Gain.Left < 0.3f, TimeSpan.FromSeconds(5), "ouvir à direita", () => $"{direction.Gain}");
        her.Place = new VoicePlace(-1, 0, 3);
        await TestUtil.WaitUntilAsync(() => direction.Gain.Right < 0.3f, TimeSpan.FromSeconds(5), "ouvir à esquerda", () => $"{direction.Gain}");
    }

    private static byte[] Tone(int rate, double seconds, double hz = 440)
    {
        var pcm = new byte[(int)(rate * seconds) * 2];
        var samples = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)(12_000 * Math.Sin(2 * Math.PI * hz * i / rate));
        }

        return pcm;
    }

    [Theory]
    [InlineData(48_000, 24_000)]
    [InlineData(44_100, 24_000)]
    [InlineData(24_000, 24_000)]
    [InlineData(16_000, 16_000)]
    public void Codec_KeepsTheSound_WhateverTheRate(int rate, int expected)
    {
        var encoder = new VoiceEncoder(rate);
        var pcm = Tone(rate, 1);
        for (var at = 0; at < pcm.Length; at += 3_334)
        {
            encoder.Add(pcm.AsSpan(at, Math.Min(3_334, pcm.Length - at))); // chega em pedaços quaisquer
        }

        encoder.Add([], last: true);
        Assert.Equal(expected, encoder.Rate);
        var heard = new List<short>();
        while (encoder.Take(expected / 5) is { Length: > 0 } piece)
        {
            Assert.InRange(piece.Length, 5, 12_004);
            heard.AddRange(VoiceEncoder.Decode(piece)); // cada um sozinho
        }

        Assert.InRange(heard.Count, expected - 2, expected + 2);
        double signal = 0, noise = 0;
        for (var i = expected / 10; i < expected * 9 / 10; i++)
        {
            var original = 12_000 * Math.Sin(2 * Math.PI * 440 * i / expected);
            signal += original * original;
            noise += (heard[i] - original) * (heard[i] - original);
        }

        Assert.True(10 * Math.Log10(signal / noise) > 25, $"{10 * Math.Log10(signal / noise):0.0} dB");
    }

    [Fact]
    public void Codec_DropsWhatTheLowerRateCannotCarry()
    {
        var encoder = new VoiceEncoder(48_000);
        encoder.Add(Tone(48_000, 0.5, 16_000), last: true); // viraria um apito de 8 kHz
        var heard = VoiceEncoder.Decode(encoder.Take(12_000));
        Assert.True(heard.Skip(2_000).Take(8_000).Max(s => Math.Abs((int)s)) < 300);
    }

    private static async Task<CompanionVoiceTests.FakeDevice> SayAsync(FakeSource her, CompanionVoiceSettings settings, double seconds = 1)
    {
        var device = new CompanionVoiceTests.FakeDevice();
        using var playback = new GamePlayback(her, () => settings, 24_000, () => device.Open("", 24_000, () => default));
        playback.Write(Tone(24_000, seconds));
        await playback.FinishAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        return device;
    }

    [Fact]
    public async Task Game_GetsOrderedPieces_AndNothingPlaysHere()
    {
        var her = new FakeSource { Others = 1 };
        var device = await SayAsync(her, On with { Volume = 70 });
        Assert.Empty(device.Opened);
        Assert.Equal([0u, 1u, 2u, 3u, 4u], her.Chunks.Select(c => c.Seq));
        Assert.All(her.Chunks, c => Assert.Equal((her.Chunks.First().Utterance, 0.7f, false, false, false), (c.Utterance, c.Volume, c.SkipOwner, c.SkipOthers, c.Cancel)));
        Assert.Equal([false, false, false, false, true], her.Chunks.Select(c => c.End));
        Assert.All(her.Chunks, c => Assert.Equal(2_404, c.Data.Length));
    }

    [Fact]
    public async Task Game_StallsForAMoment_TheOwnerHearsHere_AndTheOthersKeepHearingInTheGame()
    {
        var her = new FakeSource { Others = 1, StallsOnceAt = 2 };
        var device = await SayAsync(her, On);
        Assert.Single(device.Opened);                                   // o dono, neste computador
        Assert.DoesNotContain(her.Chunks, c => c.Cancel);
        Assert.Equal(5, her.Chunks.Count);                              // nenhum pedaço se perdeu
        Assert.Equal([0u, 1u, 0u, 1u, 2u], her.Chunks.Select(c => c.Seq)); // fala nova a partir do que falhou
        Assert.Equal([false, false, true, true, true], her.Chunks.Select(c => c.SkipOwner));
        Assert.Equal(2, her.Chunks.Select(c => c.Utterance).Distinct().Count());
        Assert.True(her.Chunks.Last().End);
    }

    [Fact]
    public async Task Game_OthersHearOnlyWhenAllowed_AndTheCentredOwnerHearsHere()
    {
        var alone = new FakeSource { Others = 1 };
        Assert.Empty((await SayAsync(alone, On with { OthersHear = false }, 0.4)).Opened);
        Assert.All(alone.Chunks, c => Assert.True(c.SkipOthers));

        var centred = new FakeSource { Others = 1 };
        Assert.Equal(19_200, Assert.Single((await SayAsync(centred, On with { Directional = false }, 0.4)).Opened).Bytes);
        Assert.All(centred.Chunks, c => Assert.True(c.SkipOwner && !c.SkipOthers));
    }

    [Fact]
    public async Task Game_WhenTheOwnerCannotHearThere_ItPlaysHere()
    {
        // Longe demais: o amigo ouve pelo jogo, o dono ouve aqui, a fala inteira.
        var far = new FakeSource { OwnerHears = false, Others = 1 };
        Assert.Equal(48_000, Assert.Single((await SayAsync(far, On)).Opened).Bytes);
        Assert.True(far.Chunks.Last().End);

        // Ninguém ouve pelo jogo: não manda o resto.
        var nobody = new FakeSource { OwnerHears = false };
        Assert.Equal(48_000, Assert.Single((await SayAsync(nobody, On)).Opened).Bytes);
        Assert.Single(nobody.Chunks);

        // O jogo recusa logo de cara.
        var refused = new FakeSource { FailsAt = 0 };
        Assert.Equal(48_000, Assert.Single((await SayAsync(refused, On)).Opened).Bytes);

        // Falha no meio: aqui sai só o que faltava, depois do que o jogo já tinha (0,4 s de silêncio + 0,6 s de voz).
        var half = new FakeSource { FailsAt = 2 };
        Assert.InRange(Assert.Single((await SayAsync(half, On)).Opened).Bytes, 42_000, 48_000);
    }
}
