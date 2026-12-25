using ModBridge.Llm;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.Ai.Tests.LlmClient;

/// <summary>Utilidades dos testes do cliente do motor-llm contra o <see cref="FakeMotor"/>.</summary>
internal static class LlmTestHelpers
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sobe um <see cref="FakeMotor"/> (pula fora do Windows: o transporte é named pipe).</summary>
    public static async Task<FakeMotor> StartFakeAsync(FakeMotorOptions? options = null)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o FakeMotor usa named pipe (Kestrel no Windows).");
        return await FakeMotor.StartAsync(options);
    }

    /// <summary>Espera a condição (o motor falso trata algumas mensagens em segundo plano: FecharSessao, Cancelar…).</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        var limit = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow > limit) Assert.Fail($"tempo esgotado esperando: {what}");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>Uma imagem BGRA pequena (preta).</summary>
    public static LlmImage SmallImage() => LlmImage.FromBgra(new byte[16 * 16 * 4], 16, 16);

    /// <summary>Um WAV mínimo (PCM 16 bits, mono, 16 kHz, 50 ms de silêncio).</summary>
    public static byte[] TinyWav()
    {
        var samples = new byte[1600];
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream))
        {
            w.Write("RIFF"u8);
            w.Write(36 + samples.Length);
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write(16);
            w.Write((short)1);
            w.Write((short)1);
            w.Write(16000);
            w.Write(32000);
            w.Write((short)2);
            w.Write((short)16);
            w.Write("data"u8);
            w.Write(samples.Length);
            w.Write(samples);
        }
        return stream.ToArray();
    }
}

/// <summary><see cref="IProgress{T}"/> síncrono (o <c>Progress&lt;T&gt;</c> posta no pool e chega fora de ordem).</summary>
internal sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
