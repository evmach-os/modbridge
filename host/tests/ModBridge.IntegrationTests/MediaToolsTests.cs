using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Google.Protobuf;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

// Ferramentas de mídia (docs/CONTRACTS.md §15): prints, clipes de áudio, clipes de vídeo e replay buffer.
// - MediaToolsUnitTests: opções, leitura de eventos, ImageStats e compilação dos exemplos (sem bridge);
// - MediaToolsMockTests: o bridge compartilhado (--mock --no-media): erros mapeados e exemplos rodando sem erro;
// - MediaToolsTests: um bridge próprio COM mídia, gravando uma janela de teste (WinForms via PowerShell).

/// <summary>Opções, eventos e ajudantes das ferramentas de mídia, sem bridge.</summary>
public sealed class MediaToolsUnitTests
{
    /// <summary>Projetos de exemplo de mídia (<c>host/examples/midia/</c>).</summary>
    public static IReadOnlyList<string> MidiaExamples { get; } = ["01-Prints", "02-ClipesDeAudio", "03-ReplayDeMomentos"];

    /// <summary>Pasta dos exemplos de mídia copiados para a saída do teste.</summary>
    public static string MidiaExamplesDirectory => Path.Combine(TestUtil.ExamplesDirectory, "midia");

    [Fact]
    public void Names_MatchContract()
    {
        Assert.Equal("media.clips", MediaCapabilities.Clips);
        Assert.Equal(CapabilityNames.MediaScreen, MediaCapabilities.Screen);
        string[] expected = ["media.screenshot", "media.audio_clip", "media.video_clip", "media.replay_saved", "media.error"];
        Assert.True(expected.SequenceEqual(MediaEventTypes.All), string.Join(", ", MediaEventTypes.All));
        Assert.All(MediaEventTypes.All, t => Assert.True(EventTypes.Matches(t, MediaEventTypes.Wildcard), t));
        Assert.Equal("audio_clips", MediaToolNames.AudioClips);
        Assert.Equal("replay", MediaFileKinds.Replay);
    }

    [Fact]
    public void ScreenshotOptions_Defaults_PngWithFileAndBytes()
    {
        var request = new ScreenshotOptions().ToRequest();
        Assert.Equal(ImageFormat.Png, request.Format);
        Assert.True(request.SaveFile);
        Assert.True(request.IncludeData);
        Assert.Equal(0u, request.MaxWidth);
        Assert.Equal(0u, request.MaxHeight);
        Assert.Equal(string.Empty, request.Session);
        Assert.Equal(string.Empty, request.WindowTitle);

        var jpeg = (ScreenshotOptions.Jpeg(70) with { MaxWidth = 640, WindowTitle = "Bloco" }).ToRequest();
        Assert.Equal(ImageFormat.Jpeg, jpeg.Format);
        Assert.Equal(70u, jpeg.JpegQuality);
        Assert.Equal(640u, jpeg.MaxWidth);
        Assert.Equal("Bloco", jpeg.WindowTitle);

        Assert.Equal("Notepad", ScreenshotOptions.ForWindow("Notepad").ToRequest().WindowTitle);
        Assert.Throws<ArgumentException>(() => new ScreenshotOptions { IncludeData = false, SaveFile = false }.ToRequest());
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotOptions.Jpeg(101).ToRequest());
    }

    [Fact]
    public void AudioClipOptions_Defaults_GameOnlyFixedThreeSeconds()
    {
        var options = new AudioClipOptions();
        Assert.False(options.SystemAudio);
        Assert.Equal(AudioClipMode.Fixed, options.Mode);
        Assert.Equal(TimeSpan.FromMilliseconds(3000), options.ClipLength);
        Assert.False(options.IncludeData);

        var request = options.ToRequest();
        Assert.False(request.SystemAudio);
        Assert.Equal(AudioClipMode.Fixed, request.Mode);
        Assert.Equal(3000u, request.ClipMs);
        Assert.Equal(-45f, request.SilenceThresholdDb);
        Assert.False(request.IncludeData);
        Assert.Equal(0u, request.ProcessId);

        Assert.Equal(1500u, AudioClipOptions.Fixed(TimeSpan.FromMilliseconds(1500)).ToRequest().ClipMs);
        Assert.Throws<ArgumentOutOfRangeException>(() => (options with { ClipLength = TimeSpan.FromSeconds(-1) }).ToRequest());
    }

    [Fact]
    public void AudioClipOptions_SilenceSplit_Defaults300MsMinus45Db()
    {
        var split = AudioClipOptions.SilenceSplit();
        Assert.Equal(AudioClipMode.Silence, split.Mode);
        Assert.Equal(TimeSpan.FromMilliseconds(300), split.SilenceDuration);
        Assert.Equal(-45f, split.SilenceThresholdDb);
        Assert.Equal(TimeSpan.FromSeconds(15), split.ClipLength);
        Assert.Equal(TimeSpan.FromMilliseconds(250), split.MinClipLength);
        Assert.False(split.SystemAudio);

        var request = (split with { Session = "mock-1", IncludeData = true }).ToRequest();
        Assert.Equal(AudioClipMode.Silence, request.Mode);
        Assert.Equal(300u, request.SilenceMs);
        Assert.Equal(15000u, request.ClipMs);
        Assert.Equal(250u, request.MinClipMs);
        Assert.True(request.IncludeData);
        Assert.Equal("mock-1", request.Session);
        Assert.False(request.SystemAudio);

        var custom = AudioClipOptions.SilenceSplit(TimeSpan.FromMilliseconds(500), -30f).ToRequest();
        Assert.Equal(500u, custom.SilenceMs);
        Assert.Equal(-30f, custom.SilenceThresholdDb);
        Assert.Throws<ArgumentOutOfRangeException>(() => (split with { SilenceThresholdDb = 3f }).ToRequest());
    }

    [Fact]
    public void VideoClipOptions_Defaults_HdFifteenFpsWithAudio()
    {
        var options = new VideoClipOptions();
        Assert.Equal(1280u, options.MaxWidth);
        Assert.Equal(720u, options.MaxHeight);
        Assert.Equal(15u, options.Fps);
        Assert.True(options.IncludeAudio);
        Assert.Equal(10u, options.ClipSeconds);
        Assert.Equal(30u, options.ReplaySeconds);

        var request = options.ToRequest();
        Assert.Equal(1280u, request.MaxWidth);
        Assert.Equal(720u, request.MaxHeight);
        Assert.Equal(15u, request.Fps);
        Assert.True(request.IncludeAudio);
        Assert.Equal(10u, request.ClipSeconds);
        Assert.Equal(30u, request.ReplaySeconds);

        var replay = VideoClipOptions.ReplayOnly(20).ToRequest();
        Assert.Equal(0u, replay.ClipSeconds);
        Assert.Equal(20u, replay.ReplaySeconds);
        var clips = VideoClipOptions.ClipsOnly(5).ToRequest();
        Assert.Equal(5u, clips.ClipSeconds);
        Assert.Equal(0u, clips.ReplaySeconds);
        Assert.Equal("Jogo", VideoClipOptions.ForWindow("Jogo").ToRequest().WindowTitle);
    }

    [Fact]
    public void VideoClipOptions_RejectsAboveLimits()
    {
        var options = new VideoClipOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => (options with { Fps = 30 }).ToRequest());
        Assert.Throws<ArgumentOutOfRangeException>(() => (options with { MaxWidth = 1920 }).ToRequest());
        Assert.Throws<ArgumentOutOfRangeException>(() => (options with { MaxHeight = 1080 }).ToRequest());
        Assert.Throws<ArgumentException>(() => (options with { ClipSeconds = 0, ReplaySeconds = 0 }).ToRequest());

        // Zero = padrão do bridge (1280x720, 15 fps): aceito.
        var zeros = (options with { Fps = 0, MaxWidth = 0, MaxHeight = 0 }).ToRequest();
        Assert.Equal(0u, zeros.Fps);
    }

    [Fact]
    public void AudioClipEvent_ParsesAllFields()
    {
        var wav = BuildWav(8000, Sine(800, 8000, 0.5));
        var e = MediaEvent(
            MediaEventTypes.AudioClip,
            "mock-1",
            ("path", @"C:\midia\audio\2026-12-19_15-04-05.123.wav"),
            ("duration_ms", 1234L),
            ("reason", "silence"),
            ("rms_db", -23.5),
            ("peak_db", -3.25),
            ("sample_rate", 48000),
            ("channels", 2),
            ("size_bytes", 118_000L),
            ("data", wav));

        Assert.True(e.IsMediaEvent());
        var clip = e.ToAudioClip();
        Assert.NotNull(clip);
        Assert.Equal(@"C:\midia\audio\2026-12-19_15-04-05.123.wav", clip.Path);
        Assert.Equal("mock-1", clip.Session);
        Assert.Equal(TimeSpan.FromMilliseconds(1234), clip.Duration);
        Assert.Equal(AudioClipReasons.Silence, clip.Reason);
        Assert.Equal(-23.5, clip.RmsDb);
        Assert.Equal(-3.25, clip.PeakDb);
        Assert.Equal(48000, clip.SampleRate);
        Assert.Equal(2, clip.Channels);
        Assert.Equal(118_000L, clip.SizeBytes);
        Assert.True(clip.HasData);
        Assert.Equal(Convert.ToBase64String(wav), Convert.ToBase64String(clip.Data!));
        Assert.Same(e, clip.Event);

        var file = e.ToMediaFile();
        Assert.NotNull(file);
        Assert.Equal(MediaFileKinds.AudioClip, file.Kind);
        Assert.Null(e.ToMediaError());
        Assert.Null(e.ToVideoFile());

        var withoutData = MediaEvent(MediaEventTypes.AudioClip, string.Empty, ("path", "a.wav"), ("duration_ms", 3000L), ("reason", "fixed"));
        var plain = withoutData.ToAudioClip();
        Assert.NotNull(plain);
        Assert.False(plain.HasData);
        Assert.Null(plain.Data);
        Assert.Equal(string.Empty, plain.Session);
        Assert.Equal(AudioClipReasons.Fixed, plain.Reason);
    }

    [Fact]
    public void VideoAndReplayEvents_ParseAsMediaFiles()
    {
        var clipEvent = MediaEvent(
            MediaEventTypes.VideoClip,
            "mock-1",
            ("path", @"C:\midia\video\a.mp4"),
            ("duration_ms", 10_000L),
            ("width", 1280),
            ("height", 720),
            ("fps", 15),
            ("has_audio", true),
            ("size_bytes", 5_000_000L));
        var clip = clipEvent.ToVideoFile();
        Assert.NotNull(clip);
        Assert.Equal(MediaFileKinds.VideoClip, clip.Kind);
        Assert.True(clip.IsVideo);
        Assert.Equal(TimeSpan.FromSeconds(10), clip.Duration);
        Assert.Equal(1280, clip.Width);
        Assert.Equal(720, clip.Height);
        Assert.Equal(15.0, clip.Fps);
        Assert.True(clip.HasAudio);
        Assert.Equal(5_000_000L, clip.SizeBytes);
        Assert.Null(clip.Label);
        Assert.Null(clipEvent.ToAudioClip());

        var replayEvent = MediaEvent(
            MediaEventTypes.ReplaySaved,
            string.Empty,
            ("path", @"C:\midia\replay\b.mp4"),
            ("duration_ms", 20_000L),
            ("width", 1280),
            ("height", 720),
            ("fps", 15),
            ("has_audio", false),
            ("size_bytes", 9_000_000L),
            ("label", "vitória"));
        var replay = replayEvent.ToMediaFile();
        Assert.NotNull(replay);
        Assert.Equal(MediaFileKinds.Replay, replay.Kind);
        Assert.Equal("vitória", replay.Label);
        Assert.False(replay.HasAudio);
        Assert.Equal(string.Empty, replay.Session);

        var shotEvent = MediaEvent(
            MediaEventTypes.Screenshot,
            "mock-1",
            ("path", @"C:\midia\screenshots\c.png"),
            ("width", 800),
            ("height", 600),
            ("format", "png"),
            ("size_bytes", 12_345L));
        var shot = shotEvent.ToMediaFile();
        Assert.NotNull(shot);
        Assert.Equal(MediaFileKinds.Screenshot, shot.Kind);
        Assert.Equal("png", shot.Format);
        Assert.Equal(TimeSpan.Zero, shot.Duration);
        Assert.False(shot.IsVideo);
        Assert.Null(shotEvent.ToVideoFile());
    }

    [Fact]
    public void ErrorEvent_AndNonMediaEvents()
    {
        var error = MediaEvent(MediaEventTypes.Error, string.Empty, ("tool", "video"), ("message", "sem encoder H.264"))
            .ToMediaError();
        Assert.NotNull(error);
        Assert.Equal(MediaToolNames.Video, error.Tool);
        Assert.Equal("sem encoder H.264", error.Message);

        var died = MediaEvent(EventTypes.EntityDied, "mock-1", ("cause", "fall"));
        Assert.False(died.IsMediaEvent());
        Assert.Null(died.ToAudioClip());
        Assert.Null(died.ToMediaFile());
        Assert.Null(died.ToMediaError());
        Assert.Null(died.GetBytes("cause"));
    }

    [Fact]
    public void ProtoConversions_ScreenshotAndMediaFile()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];
        var shot = ScreenshotResult.FromProto(new Screenshot
        {
            Path = @"C:\midia\screenshots\x.png",
            Data = ByteString.CopyFrom(png),
            Width = 320,
            Height = 200,
            Format = ImageFormat.Png,
            TimestampUs = 1_766_000_000_000_000,
            SizeBytes = (ulong)png.Length,
        });
        Assert.True(shot.HasFile);
        Assert.True(shot.HasData);
        Assert.True(ScreenshotResult.IsPng(shot.Data));
        Assert.False(ScreenshotResult.IsJpeg(shot.Data));
        Assert.Equal("image/png", shot.MimeType);
        Assert.Equal(".png", shot.Extension);
        Assert.Equal(320, shot.Width);
        Assert.Equal(png.Length, shot.SizeBytes);
        Assert.Equal(Convert.ToBase64String(png), shot.ToBase64());
        Assert.True(ScreenshotResult.IsJpeg(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));

        var empty = ScreenshotResult.FromProto(new Screenshot { Format = ImageFormat.Jpeg });
        Assert.False(empty.HasData);
        Assert.False(empty.HasFile);
        Assert.Equal("image/jpeg", empty.MimeType);

        var file = MediaFileInfo.FromProto(
            new MediaFile
            {
                Path = @"C:\midia\replay\r.mp4",
                Kind = "replay",
                StartUs = 1_766_000_000_000_000,
                DurationMs = 15_000,
                Width = 1280,
                Height = 720,
                SizeBytes = 4_000_000,
                HasAudio = true,
            },
            "chefe derrotado");
        Assert.Equal(MediaFileKinds.Replay, file.Kind);
        Assert.Equal(TimeSpan.FromSeconds(15), file.Duration);
        Assert.Equal("chefe derrotado", file.Label);
        Assert.NotNull(file.StartTime);
        Assert.True(file.HasAudio);
        Assert.Null(MediaFileInfo.FromProto(new MediaFile { Kind = "replay" }).Label);
    }

    [Fact]
    public void ImageStats_FromBgra_BrightnessContrastAndColor()
    {
        var white = ImageStats.FromBgra(Solid(8, 4, 255, 255, 255), 8, 4);
        Assert.Equal(1.0, white.Brightness, 6);
        Assert.Equal(0.0, white.Contrast, 6);
        Assert.True(white.IsBright());
        Assert.True(white.IsUniform());
        Assert.Equal(1.0, white.BrightFraction, 6);
        Assert.Equal(32, white.SampledPixels);

        var black = ImageStats.FromBgra(Solid(8, 4, 0, 0, 0), 8, 4);
        Assert.Equal(0.0, black.Brightness, 6);
        Assert.True(black.IsDark());
        Assert.Equal(1.0, black.DarkFraction, 6);

        var red = ImageStats.FromBgra(Solid(4, 4, 255, 0, 0), 4, 4);
        Assert.Equal(255.0, red.AverageRed, 6);
        Assert.Equal(0.0, red.AverageGreen, 6);
        Assert.Equal(0.0, red.AverageBlue, 6);
        Assert.Equal(0.2126, red.Brightness, 4);

        // Metade de cima branca, metade de baixo preta: brilho 0,5 e contraste 0,5.
        var half = Solid(4, 4, 0, 0, 0);
        Solid(4, 2, 255, 255, 255).CopyTo(half, 0);
        var halfStats = ImageStats.FromBgra(half, 4, 4);
        Assert.Equal(0.5, halfStats.Brightness, 6);
        Assert.Equal(0.5, halfStats.Contrast, 6);
        Assert.False(halfStats.IsUniform());

        // Stride com preenchimento (bytes 0xFF depois de cada linha): o preenchimento não conta.
        const int width = 3, height = 2, stride = 16;
        var padded = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            padded.AsSpan((y * stride) + (width * 4), stride - (width * 4)).Fill(0xFF);
        }

        Assert.Equal(0.0, ImageStats.FromBgra(padded, width, height, stride).Brightness, 6);
        Assert.Throws<ArgumentException>(() => ImageStats.FromBgra(new byte[10], 4, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageStats.FromBgra(padded, width, height, stride: 8));
    }

    [Fact]
    public void ImageStats_FromFrame_AndAutoStep()
    {
        var frame = new Frame(1, 0, 8, 4, 32, FrameFormat.Bgra8, Solid(8, 4, 255, 255, 255));
        Assert.Equal(1.0, ImageStats.FromFrame(frame).Brightness, 6);
        Assert.Throws<NotSupportedException>(
            () => ImageStats.FromFrame(new Frame(1, 0, 8, 4, 32, FrameFormat.Unknown, new byte[128])));

        Assert.Equal(1, ImageStats.AutoStep(100, 100));
        Assert.Equal(4, ImageStats.AutoStep(1280, 720));
        var big = ImageStats.FromBgra(Solid(1280, 720, 10, 20, 30), 1280, 720);
        Assert.InRange(big.SampledPixels, 1, ImageStats.AutoSampleTarget);
        Assert.Equal(10.0, big.AverageRed, 6);
    }

    [Fact]
    public void MidiaExamples_CompileWithoutErrors()
    {
        var root = MidiaExamplesDirectory;
        Assert.True(Directory.Exists(root), $"exemplos de mídia não copiados para {root}");
        var compiler = new ScriptCompiler();
        foreach (var name in MidiaExamples)
        {
            var dir = Path.Combine(root, name);
            Assert.True(ScriptProject.IsProject(dir), $"{name} não é um projeto");
            Assert.True(File.Exists(Path.Combine(dir, "LEIAME.md")), $"{name} sem LEIAME.md");

            var project = ScriptProject.Load(dir);
            Assert.False(string.IsNullOrWhiteSpace(project.Manifest.Name));
            var sources = project.GetSourceFiles().Select(p => new ScriptSourceFile(p, File.ReadAllText(p))).ToList();
            Assert.NotEmpty(sources);

            var result = compiler.CompileFiles(sources);
            Assert.True(result.Success, $"{name}:{Environment.NewLine}{string.Join(Environment.NewLine, result.Diagnostics)}");
        }
    }

    // ------------------------------------------------------------------ ajudantes

    internal static GameEvent MediaEvent(string type, string session, params (string Key, object? Value)[] data)
    {
        var raw = new Event
        {
            Type = type,
            Session = session,
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        foreach (var (key, value) in data)
        {
            raw.Data[key] = Value.From(value);
        }

        return new GameEvent(raw);
    }

    /// <summary>Imagem BGRA de uma cor só (stride = largura × 4).</summary>
    internal static byte[] Solid(int width, int height, byte r, byte g, byte b)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return pixels;
    }

    /// <summary>Senoide de 440 Hz, PCM 16 bits.</summary>
    internal static short[] Sine(int count, int sampleRate, double amplitude)
    {
        var samples = new short[count];
        for (var i = 0; i < count; i++)
        {
            samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / sampleRate) * amplitude * short.MaxValue);
        }

        return samples;
    }

    /// <summary>WAV PCM 16 bits mono.</summary>
    internal static byte[] BuildWav(int sampleRate, short[] samples)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + (samples.Length * 2));
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1); // PCM
            writer.Write((short)1); // mono
            writer.Write(sampleRate);
            writer.Write(sampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(samples.Length * 2);
            foreach (var sample in samples)
            {
                writer.Write(sample);
            }
        }

        return stream.ToArray();
    }
}

/// <summary>Ferramentas de mídia contra o bridge compartilhado (<c>--mock --no-media</c>).</summary>
[Collection(BridgeCollection.Name)]
public sealed class MediaToolsMockTests
{
    private readonly BridgeFixture _bridge;

    public MediaToolsMockTests(BridgeFixture bridge)
    {
        _bridge = bridge;
    }

    public static TheoryData<string> MidiaExampleNames
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in MediaToolsUnitTests.MidiaExamples)
            {
                data.Add(name);
            }

            return data;
        }
    }

    private BridgeFixture Bridge
    {
        get
        {
            _bridge.SkipIfUnavailable();
            return _bridge;
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NoMedia_ToolsFailWithSdkExceptions()
    {
        var bridge = Bridge;
        var media = bridge.Client.Media;
        var caps = await bridge.Client.GetCapabilitiesAsync(BridgeFixture.MockSessionId, Ct);
        Assert.False(caps.Has(MediaCapabilities.Clips), "com --no-media não deveria haver media.clips");

        await AssertUnavailableAsync(() => media.CaptureScreenshotPngAsync(bridge.Session, ct: Ct));
        await AssertUnavailableAsync(() => media.StartAudioClipsAsync(AudioClipOptions.ForSession(bridge.Session), Ct));
        await AssertUnavailableAsync(() => media.StartVideoClipsAsync(VideoClipOptions.ForSession(bridge.Session), Ct));
        await AssertUnavailableAsync(() => media.SaveReplayAsync(5, "teste", Ct));
    }

    [Theory]
    [MemberData(nameof(MidiaExampleNames))]
    public async Task MidiaExample_RunsAgainstMock_WithoutErrors(string name)
    {
        var bridge = Bridge;
        var source = Path.Combine(MediaToolsUnitTests.MidiaExamplesDirectory, name);
        Assert.True(ScriptProject.IsProject(source), $"exemplo não copiado para {source}");
        var dir = TestUtil.NewTempDirectory("midia-" + name);
        TestUtil.CopyDirectory(source, dir);
        var log = new CapturingLog(name);
        var errors = new List<string>();
        try
        {
            await using var host = new ProjectHost(bridge.Client, bridge.Session, new ProjectHostOptions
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
            var kinds = build.Components.Select(c => c.Kind).Distinct().ToHashSet();
            foreach (var expected in ExpectedKinds(name))
            {
                Assert.Contains(expected, kinds);
            }

            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);
            await Task.Delay(1000, Ct);

            // Eventos sintéticos: exercitam os handlers mesmo sem mídia no bridge.
            foreach (var e in SyntheticEvents(bridge.Session.Id))
            {
                host.DispatchEvent(e);
            }

            // Todas as ações, sem argumentos (precisam funcionar só com os padrões e sem mídia).
            foreach (var action in host.ListActions())
            {
                await host.RunActionAsync(action.Name, null, Ct).WaitAsync(TimeSpan.FromSeconds(15), Ct);
            }

            await Task.Delay(2000, Ct);
            var expectations = ExpectedLogs(name, bridge.Session.Capabilities);
            foreach (var text in expectations)
            {
                Assert.True(
                    await TestUtil.PollAsync(() => log.Contains(text), TimeSpan.FromSeconds(5), Ct),
                    $"{name}: log sem \"{text}\"{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}");
            }

            run.Cancel();
            await ticks;
            await pump;
            await host.StopAsync(Ct);

            Assert.True(
                host.ErrorCount == 0,
                $"{name}: {host.ErrorCount} erro(s) de script{Environment.NewLine}{string.Join(Environment.NewLine, errors)}"
                + $"{Environment.NewLine}{string.Join(Environment.NewLine, log.Errors)}");
        }
        finally
        {
            TestUtil.TryDelete(dir);
        }
    }

    private static async Task AssertUnavailableAsync(Func<Task> call)
    {
        var ex = await Assert.ThrowsAnyAsync<ModBridgeException>(call);
        Assert.True(
            ex is ModBridgeUnavailableException or CapabilityMissingException,
            $"esperava UNAVAILABLE/UNIMPLEMENTED com --no-media, veio {ex.GetType().Name}: {ex.Message}");
    }

    private static string[] ExpectedKinds(string example) => example switch
    {
        "01-Prints" => ["main", "event", "async-action"],
        "02-ClipesDeAudio" => ["connection", "event"],
        "03-ReplayDeMomentos" => ["connection", "event", "async-action"],
        _ => [],
    };

    /// <summary>O que cada exemplo deve escrever no log (a degradação sem mídia e o parse dos eventos).</summary>
    private static List<string> ExpectedLogs(string example, CapabilitySet caps)
    {
        var texts = new List<string>();
        switch (example)
        {
            case "01-Prints" when !caps.Has(MediaCapabilities.Screen):
                texts.Add("não tem media.screen");
                break;
            case "02-ClipesDeAudio":
                texts.Add("KB de WAV no evento"); // o handler leu os bytes do evento sintético
                if (!caps.Has(MediaCapabilities.Clips))
                {
                    texts.Add("não tem media.clips");
                }

                break;
            case "03-ReplayDeMomentos" when !caps.Has(MediaCapabilities.Clips):
                texts.Add("não tem media.clips");
                texts.Add("replay desligado");
                break;
        }

        return texts;
    }

    private static IEnumerable<GameEvent> SyntheticEvents(string session)
    {
        var wav = MediaToolsUnitTests.BuildWav(8000, MediaToolsUnitTests.Sine(4000, 8000, 0.25));
        yield return MediaToolsUnitTests.MediaEvent(
            MediaEventTypes.AudioClip,
            session,
            ("path", @"C:\midia\audio\sintetico.wav"),
            ("duration_ms", 500L),
            ("reason", AudioClipReasons.Silence),
            ("rms_db", -15.0),
            ("peak_db", -9.0),
            ("sample_rate", 8000),
            ("channels", 1),
            ("size_bytes", (long)wav.Length),
            ("data", wav));
        yield return MediaToolsUnitTests.MediaEvent(MediaEventTypes.Error, session, ("tool", MediaToolNames.AudioClips), ("message", "teste"));
        yield return MediaToolsUnitTests.MediaEvent(MediaEventTypes.Error, session, ("tool", MediaToolNames.Video), ("message", "teste"));
        yield return MediaToolsUnitTests.MediaEvent(EventTypes.EntityDied, session, ("cause", "teste"));
        yield return MediaToolsUnitTests.MediaEvent(EventTypes.PlayerChat, session, ("message", "salva esse clip!"));
        yield return MediaToolsUnitTests.MediaEvent(
            "entity.parameters_changed",
            session,
            ("changed", new Dictionary<string, object?> { ["VRCEmote"] = 3 }));
    }
}

/// <summary>
/// Ferramentas de mídia de verdade: um bridge próprio SEM <c>--no-media</c> (pasta de mídia temporária via
/// <c>MODBRIDGE_MEDIA_DIR</c>) gravando uma janela de teste. Pulados sem binário, sem área de trabalho interativa ou
/// sem a capacidade no Windows atual.
/// </summary>
public sealed class MediaToolsTests : IClassFixture<MediaBridgeFixture>
{
    private readonly MediaBridgeFixture _fx;

    public MediaToolsTests(MediaBridgeFixture fx)
    {
        _fx = fx;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MediaApi Media => _fx.Client.Media;

    [Fact]
    public async Task Screenshot_Png_ReturnsBytesSavesFileAndEmitsEvent()
    {
        _fx.RequireCapability(MediaCapabilities.Screen);
        var window = _fx.RequireWindow();
        await using var events = await MediaEventCollector.StartAsync(_fx.Client, Ct);

        var shot = await Media.CaptureScreenshotAsync(ScreenshotOptions.ForWindow(window.Title), Ct);

        Assert.Equal(ImageFormat.Png, shot.Format);
        Assert.True(ScreenshotResult.IsPng(shot.Data), "os bytes não começam com a assinatura PNG");
        Assert.True(shot.Width > 0 && shot.Height > 0, $"tamanho inválido: {shot.Width}x{shot.Height}");
        Assert.True(shot.HasFile, "o print deveria ter sido salvo");
        Assert.True(File.Exists(shot.Path), $"arquivo não existe: {shot.Path}");
        Assert.True(ScreenshotResult.IsPng(ReadShared(shot.Path)), $"{shot.Path} não é PNG");
        Assert.Contains(_fx.MediaDirMarker, shot.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("screenshots", shot.Path, StringComparison.OrdinalIgnoreCase);

        var e = await events.WaitForAsync(x => x.Is(MediaEventTypes.Screenshot), TimeSpan.FromSeconds(10), Ct);
        Assert.True(e is not null, $"nenhum media.screenshot{Environment.NewLine}{events.Describe()}");
        var file = e.ToMediaFile();
        Assert.NotNull(file);
        Assert.Equal(Path.GetFileName(shot.Path), Path.GetFileName(file.Path));
        Assert.Equal(shot.Width, file.Width);
    }

    [Fact]
    public async Task Screenshot_JpegScaled_WithoutFile()
    {
        _fx.RequireCapability(MediaCapabilities.Screen);
        var window = _fx.RequireWindow();

        var shot = await Media.CaptureScreenshotAsync(
            ScreenshotOptions.Jpeg(80) with { WindowTitle = window.Title, MaxWidth = 160, SaveFile = false },
            Ct);

        Assert.Equal(ImageFormat.Jpeg, shot.Format);
        Assert.True(ScreenshotResult.IsJpeg(shot.Data), "os bytes não começam com a assinatura JPEG");
        Assert.InRange(shot.Width, 1, 160);
        Assert.False(shot.HasFile, $"não deveria salvar arquivo: {shot.Path}");
    }

    [Fact]
    public async Task Screenshot_MockSessionWithoutWindow_FailsWithSdkException()
    {
        _fx.RequireCapability(MediaCapabilities.Screen);

        // O mock não tem janela: o bridge pode recusar (erro mapeado do SDK) — nunca derrubar o cliente.
        try
        {
            await Media.CaptureScreenshotAsync(new ScreenshotOptions { Session = BridgeFixture.MockSessionId, SaveFile = false }, Ct);
        }
        catch (ModBridgeException ex)
        {
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        }

        // O bridge continua respondendo.
        await Media.GetMediaToolsStatusAsync(Ct);
    }

    [Fact]
    public async Task VideoClips_TwoSeconds_ProduceMp4AndEvent_AndReplaySaves()
    {
        _fx.RequireCapability(MediaCapabilities.Clips);
        var window = _fx.RequireWindow();
        await using var events = await MediaEventCollector.StartAsync(_fx.Client, Ct);

        var status = await Media.StartVideoClipsAsync(
            VideoClipOptions.ForWindow(window.Title) with { ClipSeconds = 2, ReplaySeconds = 10, IncludeAudio = false, Fps = 10 },
            Ct);
        try
        {
            Assert.True(status.VideoActive, "StartVideoClips deveria deixar o vídeo ativo");

            var clipEvent = await events.WaitForAsync(x => x.Is(MediaEventTypes.VideoClip), TimeSpan.FromSeconds(25), Ct);
            Assert.True(clipEvent is not null, $"nenhum media.video_clip em 25 s{Environment.NewLine}{events.Describe()}{Environment.NewLine}{_fx.RecentOutput}");
            var clip = clipEvent.ToVideoFile();
            Assert.NotNull(clip);
            Assert.Equal(MediaFileKinds.VideoClip, clip.Kind);
            AssertMp4(clip.Path);
            Assert.InRange(clip.Duration.TotalMilliseconds, 1000.0, 5000.0);
            Assert.InRange(clip.Width, 1, (int)VideoClipOptions.MaxWidthLimit);
            Assert.InRange(clip.Height, 1, (int)VideoClipOptions.MaxHeightLimit);
            Assert.InRange(clip.Fps, 0.0, (double)VideoClipOptions.MaxFpsLimit);
            Assert.False(clip.HasAudio, "IncludeAudio = false, mas o clipe tem áudio");
            Assert.Contains(_fx.MediaDirMarker, clip.Path, StringComparison.OrdinalIgnoreCase);

            var running = await Media.GetMediaToolsStatusAsync(Ct);
            Assert.True(running.VideoActive);
            Assert.True(running.ReplaySecondsBuffered >= 1, $"replay buffer com {running.ReplaySecondsBuffered} s");

            var replay = await Media.SaveReplayAsync(5, "teste-replay", Ct);
            Assert.Equal(MediaFileKinds.Replay, replay.Kind);
            Assert.Equal("teste-replay", replay.Label);
            Assert.True(replay.Duration > TimeSpan.Zero, "replay sem duração");
            AssertMp4(replay.Path);

            var replayEvent = await events.WaitForAsync(x => x.Is(MediaEventTypes.ReplaySaved), TimeSpan.FromSeconds(10), Ct);
            Assert.True(replayEvent is not null, $"nenhum media.replay_saved{Environment.NewLine}{events.Describe()}");
            Assert.Equal("teste-replay", replayEvent.ToMediaFile()?.Label);
        }
        finally
        {
            await StopQuietlyAsync(() => Media.StopVideoClipsAsync(CancellationToken.None));
        }

        var stopped = await Media.GetMediaToolsStatusAsync(Ct);
        Assert.False(stopped.VideoActive, "StopVideoClips deveria desligar o vídeo");
    }

    [Fact]
    public async Task RecordVideoClips_YieldsClip_AndStopsWhenLoopEnds()
    {
        _fx.RequireCapability(MediaCapabilities.Clips);
        var window = _fx.RequireWindow();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        MediaFileInfo? first = null;
        try
        {
            var options = VideoClipOptions.ClipsOnly(2) with { WindowTitle = window.Title, IncludeAudio = false };
            await foreach (var clip in Media.RecordVideoClipsAsync(options, cts.Token))
            {
                first = clip;
                break;
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            // Tempo esgotado: a asserção abaixo explica.
        }

        Assert.True(first is not null, $"RecordVideoClipsAsync não entregou clipe em 30 s{Environment.NewLine}{_fx.RecentOutput}");
        AssertMp4(first.Path);
        var status = await Media.GetMediaToolsStatusAsync(Ct);
        Assert.False(status.VideoActive, "sair do await foreach deveria parar a gravação");
    }

    [Fact]
    public async Task AudioClips_SystemAudio_ProduceWav_OrSkipWithoutDevice()
    {
        _fx.RequireCapability(MediaCapabilities.Clips);
        await using var events = await MediaEventCollector.StartAsync(_fx.Client, Ct);

        MediaToolsStatus status;
        try
        {
            status = await Media.StartAudioClipsAsync(
                new AudioClipOptions { SystemAudio = true, ClipLength = TimeSpan.FromSeconds(1), IncludeData = true },
                Ct);
        }
        catch (ModBridgeException ex) when (ex is ModBridgeUnavailableException or ModBridgeNotFoundException
                                                or ModBridgeFailedPreconditionException)
        {
            Assert.Skip($"sem dispositivo de áudio para o loopback do sistema: {ex.Message}");
            return;
        }

        try
        {
            Assert.True(status.AudioClipsActive, "StartAudioClips deveria deixar os clipes ativos");
            var clipEvent = await events.WaitForAsync(x => x.Is(MediaEventTypes.AudioClip), TimeSpan.FromSeconds(10), Ct);
            if (clipEvent is null)
            {
                var error = events.Events.Select(x => x.ToMediaError()).FirstOrDefault(x => x?.Tool == MediaToolNames.AudioClips);
                Assert.Skip(error is not null
                    ? $"clipes do áudio do sistema indisponíveis: {error.Message}"
                    : "nenhum clipe em 10 s (o loopback do sistema pode não entregar pacotes sem nada tocando).");
                return;
            }

            var clip = clipEvent.ToAudioClip();
            Assert.NotNull(clip);
            Assert.Equal(AudioClipReasons.Fixed, clip.Reason);
            Assert.InRange(clip.Duration.TotalMilliseconds, 500.0, 2500.0);
            Assert.True(clip.SampleRate > 0 && clip.Channels > 0, $"formato inválido: {clip.SampleRate} Hz, {clip.Channels} canais");
            Assert.True(File.Exists(clip.Path), $"WAV não existe: {clip.Path}");
            Assert.Contains(_fx.MediaDirMarker, clip.Path, StringComparison.OrdinalIgnoreCase);
            AssertWav(ReadShared(clip.Path));
            Assert.True(clip.HasData, "IncludeData = true, mas o evento veio sem bytes");
            AssertWav(clip.Data!);
        }
        finally
        {
            await StopQuietlyAsync(() => Media.StopAudioClipsAsync(CancellationToken.None));
        }
    }

    [Fact]
    public async Task Status_UsesMediaDirFromEnvironment()
    {
        _fx.SkipIfUnavailable();
        var status = await Media.GetMediaToolsStatusAsync(Ct);
        Assert.Contains(_fx.MediaDirMarker, status.OutputDir, StringComparison.OrdinalIgnoreCase);
        Assert.True(status.DiskLimitBytes > 0, "limite de disco deveria vir de bridge.json (padrão 2048 MB)");
    }

    // ------------------------------------------------------------------ ajudantes

    private static void AssertMp4(string path)
    {
        Assert.True(File.Exists(path), $"MP4 não existe: {path}");
        var header = ReadShared(path, 12);
        Assert.True(
            header.Length >= 8 && Encoding.ASCII.GetString(header, 4, 4) == "ftyp",
            $"{path} não começa com a caixa ftyp de um MP4");
    }

    private static void AssertWav(byte[] bytes)
    {
        Assert.True(
            bytes.Length >= 12 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(bytes, 8, 4) == "WAVE",
            "não é um WAV (RIFF/WAVE)");
    }

    /// <summary>Lê um arquivo que o bridge ainda pode ter aberto (compartilhando leitura e escrita).</summary>
    private static byte[] ReadShared(string path, int max = int.MaxValue)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = (int)Math.Min(stream.Length, max);
        var buffer = new byte[length];
        var read = stream.ReadAtLeast(buffer, length, throwOnEndOfStream: false);
        return read == length ? buffer : buffer[..read];
    }

    private static async Task StopQuietlyAsync(Func<Task> stop)
    {
        try
        {
            await stop();
        }
        catch (ModBridgeException)
        {
        }
    }
}

/// <summary>Junta os eventos <c>media.*</c> numa fila, para esperar por eles sem perder nenhum.</summary>
internal sealed class MediaEventCollector : IAsyncDisposable
{
    private readonly EventSubscription _subscription;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<GameEvent> _events = new();
    private readonly Task _pump;

    private MediaEventCollector(EventSubscription subscription)
    {
        _subscription = subscription;
        _pump = PumpAsync();
    }

    public IReadOnlyList<GameEvent> Events => _events.ToArray();

    public static async Task<MediaEventCollector> StartAsync(ModBridgeClient client, CancellationToken ct)
    {
        var subscription = await client.Events.OpenAsync(EventFilter.ForTypes(MediaEventTypes.Wildcard), ct);
        return new MediaEventCollector(subscription);
    }

    public async Task<GameEvent?> WaitForAsync(Func<GameEvent, bool> match, TimeSpan timeout, CancellationToken ct)
    {
        GameEvent? found = null;
        await TestUtil.PollAsync(() => (found = _events.FirstOrDefault(match)) is not null, timeout, ct, TimeSpan.FromMilliseconds(100));
        return found;
    }

    public string Describe()
    {
        var events = Events;
        return events.Count == 0
            ? "(nenhum evento media.*)"
            : string.Join(Environment.NewLine, events.Select(e => e.ToString()));
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            await _pump.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
        }

        await _subscription.DisposeAsync();
        _cts.Dispose();
    }

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var e in _subscription.ReadAllAsync(_cts.Token))
            {
                _events.Enqueue(e);
            }
        }
        catch (ModBridgeException)
        {
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception) when (_cts.IsCancellationRequested)
        {
            // Encerrando: qualquer falha da stream é esperada.
        }
    }
}

/// <summary>
/// Bridge próprio COM mídia (sem <c>--no-media</c>), com <c>--mock</c>, <c>MODBRIDGE_HOME</c> e
/// <c>MODBRIDGE_MEDIA_DIR</c> temporários, e uma janela de teste para gravar. Mesma descoberta do executável do
/// <see cref="BridgeFixture"/>.
/// </summary>
public sealed class MediaBridgeFixture : IAsyncLifetime
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentQueue<string> _output = new();
    private readonly TaskCompletionSource<string> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Process? _process;
    private string? _homeDir;
    private ModBridgeClient? _client;
    private string? _windowSkipReason;

    /// <summary>Motivo para pular todos os testes (nulo = bridge disponível).</summary>
    public string? SkipReason { get; private set; }

    /// <summary>Nome único da pasta de mídia (aparece nos caminhos dos arquivos gerados).</summary>
    public string MediaDirMarker { get; } = "media-" + Guid.NewGuid().ToString("N");

    /// <summary>Raiz da pasta de mídia (<c>MODBRIDGE_MEDIA_DIR</c>).</summary>
    public string MediaDir { get; private set; } = string.Empty;

    /// <summary>Capacidades do bridge (com as da sessão mock).</summary>
    public CapabilitySet Capabilities { get; private set; } = CapabilitySet.Empty;

    /// <summary>Janela de teste (nula se não deu para abrir).</summary>
    public TestWindow? Window { get; private set; }

    /// <summary>Cliente conectado.</summary>
    public ModBridgeClient Client => _client ?? throw new InvalidOperationException(SkipReason ?? "bridge não iniciado");

    /// <summary>Últimas linhas do bridge (diagnóstico).</summary>
    public string RecentOutput => string.Join(Environment.NewLine, _output.TakeLast(60));

    public void SkipIfUnavailable()
    {
        if (SkipReason is not null)
        {
            Assert.Skip(SkipReason);
        }
    }

    /// <summary>Pula o teste se o bridge não declarou a capacidade (ex.: Windows sem encoder H.264).</summary>
    public void RequireCapability(string capability)
    {
        SkipIfUnavailable();
        if (!Capabilities.Has(capability))
        {
            Assert.Skip($"o bridge não declarou {capability} neste Windows (capacidades: {Capabilities}).");
        }
    }

    /// <summary>A janela de teste, ou pula o teste.</summary>
    public TestWindow RequireWindow()
    {
        SkipIfUnavailable();
        var window = Window;
        if (window is null)
        {
            Assert.Skip(_windowSkipReason ?? "sem janela de teste.");
            throw new InvalidOperationException("inalcançável");
        }

        if (!window.IsAlive)
        {
            Assert.Skip("a janela de teste fechou.");
        }

        return window;
    }

    public async ValueTask InitializeAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            SkipReason = "ferramentas de mídia só no Windows.";
            return;
        }

        var exe = FindBridgeExecutable();
        if (exe is null)
        {
            SkipReason = "binário do bridge não encontrado: compile bridge/ (cargo build) ou defina MODBRIDGE_BRIDGE_EXE.";
            return;
        }

        var controlPort = FreeTcpPort();
        var gameLinkPort = FreeTcpPort();
        var pipeName = $"modbridge-media-test-{Guid.NewGuid():N}";
        var root = Path.Combine(Path.GetTempPath(), "modbridge-tests");
        _homeDir = Path.Combine(root, "media-home-" + Guid.NewGuid().ToString("N"));
        MediaDir = Path.Combine(root, MediaDirMarker);
        Directory.CreateDirectory(_homeDir);
        Directory.CreateDirectory(MediaDir);

        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[]
                 {
                     "--mock", "--no-prompt", "--no-vrchat",
                     "--control-tcp", $"127.0.0.1:{controlPort}",
                     "--gamelink", $"127.0.0.1:{gameLinkPort}",
                     "--control-pipe", pipeName,
                 })
        {
            psi.ArgumentList.Add(arg);
        }

        psi.Environment["MODBRIDGE_HOME"] = _homeDir;
        psi.Environment["MODBRIDGE_MEDIA_DIR"] = MediaDir;
        psi.Environment.Remove("MODBRIDGE_CONTROL");

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => OnLine(e.Data, "out");
        process.ErrorDataReceived += (_, e) => OnLine(e.Data, "err");
        process.Exited += (_, _) => _ready.TrySetException(
            new InvalidOperationException($"o bridge (com mídia) saiu antes de ficar pronto.{Environment.NewLine}{RecentOutput}"));
        if (!process.Start())
        {
            throw new InvalidOperationException($"não foi possível iniciar {exe}");
        }

        _process = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        string readyLine;
        try
        {
            readyLine = await _ready.Task.WaitAsync(ReadyTimeout);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(
                $"o bridge (com mídia) não escreveu MODBRIDGE_READY em {ReadyTimeout.TotalSeconds:0} s.{Environment.NewLine}{RecentOutput}");
        }

        var address = ParseReadyAddress(readyLine, pipeName, controlPort);
        _client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions
        {
            Address = address,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            DefaultCallTimeout = TimeSpan.FromSeconds(20),
        });
        Capabilities = await _client.GetCapabilitiesAsync();

        Window = await TestWindow.StartAsync($"ModBridge Midia Teste {Guid.NewGuid():N}", TimeSpan.FromSeconds(20));
        if (Window is null)
        {
            _windowSkipReason = "a janela de teste (WinForms via PowerShell) não apareceu em 20 s: sem área de trabalho interativa?";
        }
    }

    public async ValueTask DisposeAsync()
    {
        var client = _client;
        if (client is not null)
        {
            foreach (var stop in new Func<Task>[] { () => client.Media.StopVideoClipsAsync(), () => client.Media.StopAudioClipsAsync() })
            {
                try
                {
                    await stop();
                }
                catch (Exception ex) when (ex is ModBridgeException or OperationCanceledException)
                {
                }
            }

            await client.DisposeAsync();
        }

        Window?.Dispose();

        if (_process is { } p)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await p.WaitForExitAsync(cts.Token);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException
                                           or System.ComponentModel.Win32Exception)
            {
            }
            finally
            {
                p.Dispose();
            }
        }

        foreach (var dir in new[] { _homeDir, MediaDir })
        {
            if (!string.IsNullOrEmpty(dir))
            {
                TestUtil.TryDelete(dir);
            }
        }
    }

    private void OnLine(string? line, string stream)
    {
        if (line is null)
        {
            return;
        }

        _output.Enqueue($"[{stream}] {line}");
        while (_output.Count > 400 && _output.TryDequeue(out _))
        {
        }

        if (stream == "out" && line.StartsWith("MODBRIDGE_READY", StringComparison.Ordinal))
        {
            _ready.TrySetResult(line);
        }
    }

    /// <summary>Endereço do Control API a partir da linha <c>MODBRIDGE_READY</c> (pipe se houver, senão TCP).</summary>
    private static string ParseReadyAddress(string line, string requestedPipe, int controlPort)
    {
        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(part => part.Split('=', 2))
            .Where(kv => kv.Length == 2)
            .ToDictionary(kv => kv[0], kv => kv[1], StringComparer.Ordinal);

        var pipe = fields.GetValueOrDefault("control_pipe", requestedPipe);
        if (pipe.StartsWith(@"\\", StringComparison.Ordinal))
        {
            pipe = pipe[(pipe.LastIndexOf('\\') + 1)..];
        }

        if (!string.IsNullOrEmpty(pipe) && pipe != "-")
        {
            return $"pipe://{pipe}";
        }

        return $"tcp://{fields.GetValueOrDefault("control_tcp", $"127.0.0.1:{controlPort}")}";
    }

    private static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string? FindBridgeExecutable()
    {
        var env = Environment.GetEnvironmentVariable("MODBRIDGE_BRIDGE_EXE");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return File.Exists(env) ? Path.GetFullPath(env) : null;
        }

        var exeName = OperatingSystem.IsWindows() ? "modbridge-bridge.exe" : "modbridge-bridge";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; dir is not null && depth < 12; depth++, dir = dir.Parent)
        {
            if (!Directory.Exists(Path.Combine(dir.FullName, "bridge")) || !Directory.Exists(Path.Combine(dir.FullName, "proto")))
            {
                continue;
            }

            foreach (var profile in new[] { "debug", "release" })
            {
                var candidate = Path.Combine(dir.FullName, "bridge", "target", profile, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        return null;
    }
}

/// <summary>
/// Janela de teste para gravar: um formulário WinForms aberto por <c>powershell.exe</c> (o projeto de testes não
/// tem WinForms), com título único e cor de fundo mudando a cada 100 ms (o vídeo tem movimento).
/// </summary>
public sealed class TestWindow : IDisposable
{
    private readonly Process _process;

    private TestWindow(Process process, string title, IntPtr handle)
    {
        _process = process;
        Title = title;
        Handle = handle;
    }

    /// <summary>Título exato da janela.</summary>
    public string Title { get; }

    /// <summary>HWND.</summary>
    public IntPtr Handle { get; }

    /// <summary>PID do PowerShell dono da janela.</summary>
    public int ProcessId => _process.Id;

    /// <summary>A janela ainda existe?</summary>
    public bool IsAlive
    {
        get
        {
            try
            {
                return !_process.HasExited && IsWindow(Handle);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>Abre a janela e espera ela aparecer; nulo se não aparecer em <paramref name="timeout"/>.</summary>
    public static async Task<TestWindow?> StartAsync(string title, TimeSpan timeout, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var script = $$"""
            Add-Type -AssemblyName System.Windows.Forms
            Add-Type -AssemblyName System.Drawing
            $form = New-Object System.Windows.Forms.Form
            $form.Text = '{{title}}'
            $form.ClientSize = New-Object System.Drawing.Size(640, 360)
            $form.StartPosition = 'CenterScreen'
            $form.TopMost = $true
            $label = New-Object System.Windows.Forms.Label
            $label.Text = 'ModBridge - teste de midia'
            $label.AutoSize = $true
            $label.Font = New-Object System.Drawing.Font('Segoe UI', 24)
            $label.Location = New-Object System.Drawing.Point(20, 20)
            $form.Controls.Add($label)
            $script:step = 0
            $timer = New-Object System.Windows.Forms.Timer
            $timer.Interval = 100
            $timer.Add_Tick({
                $script:step = ($script:step + 15) % 256
                $form.BackColor = [System.Drawing.Color]::FromArgb($script:step, 255 - $script:step, 96)
            })
            $timer.Start()
            [System.Windows.Forms.Application]::Run($form)
            """;

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-Sta", "-ExecutionPolicy", "Bypass",
                     "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                 })
        {
            psi.ArgumentList.Add(arg);
        }

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }

        if (process is null)
        {
            return null;
        }

        // Drena a saída para o PowerShell nunca travar escrevendo.
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < timeout && !ct.IsCancellationRequested)
        {
            if (process.HasExited)
            {
                process.Dispose();
                return null;
            }

            var handle = FindWindow(null, title);
            if (handle != IntPtr.Zero && IsWindowVisible(handle))
            {
                // Deixa a janela pintar antes da primeira captura.
                await Task.Delay(750, CancellationToken.None);
                return new TestWindow(process, title, handle);
            }

            await Task.Delay(100, CancellationToken.None);
        }

        Kill(process);
        return null;
    }

    /// <inheritdoc />
    public void Dispose() => Kill(_process);

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string windowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);
}
