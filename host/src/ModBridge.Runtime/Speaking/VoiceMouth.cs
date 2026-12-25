using System.Runtime.InteropServices;

namespace ModBridge.Runtime.Speaking;

/// <summary>
/// A boca que acompanha a voz (CONTRACTS §25, protocolo 1.11): um byte a cada 40 ms de PCM. Os 4 bits de baixo são a
/// abertura (0 a 15, pela força da voz) e os 4 de cima o formato (pela vogal que o som lembra).
/// </summary>
internal sealed class VoiceMouth(int sampleRate)
{
    public const int FrameMs = 40;

    private const double Silence = 180; // ~ -45 dBFS

    // Onde ficam as ressonâncias das vogais: a primeira (abertura) e a segunda (língua à frente).
    private static readonly double[] s_low = [270, 350];
    private static readonly double[] s_middle = [450, 550];
    private static readonly double[] s_open = [700, 850];
    private static readonly double[] s_front = [1900, 2200, 2600];

    private double _peak = 2500;

    /// <summary>A trilha de um pedaço (PCM s16le mono).</summary>
    public byte[] Track(ReadOnlySpan<byte> pcm)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm[..(pcm.Length & ~1)]);
        var size = Math.Max(1, sampleRate * FrameMs / 1000);
        var track = new byte[(samples.Length + size - 1) / size];
        for (var i = 0; i < track.Length; i++)
        {
            var frame = samples.Slice(i * size, Math.Min(size, samples.Length - (i * size)));
            track[i] = Frame(frame);
        }

        return track;
    }

    private byte Frame(ReadOnlySpan<short> frame)
    {
        var sum = 0.0;
        foreach (var s in frame)
        {
            sum += (double)s * s;
        }

        var rms = Math.Sqrt(sum / frame.Length);
        if (rms < Silence)
        {
            return 0;
        }

        _peak = Math.Max(rms, _peak * 0.995); // uma fala baixa também abre a boca
        var opening = (int)Math.Round(15 * Math.Pow(Math.Min(1, rms / _peak), 0.6));
        return (byte)(Math.Clamp(opening, 1, 15) | (Shape(frame) << 4));
    }

    // 1 A, 2 E, 3 I, 4 O, 5 U.
    private int Shape(ReadOnlySpan<short> frame)
    {
        var (low, middle, open, front) = (Band(frame, s_low), Band(frame, s_middle), Band(frame, s_open), Band(frame, s_front));
        var body = low + middle + open;
        if (body <= 0)
        {
            return 0;
        }

        var isFront = front > body * 0.12;
        return open >= middle && open >= low ? 1
            : middle >= low ? (isFront ? 2 : 4)
            : isFront ? 3 : 5;
    }

    // Energia perto de algumas frequências (Goertzel).
    private double Band(ReadOnlySpan<short> frame, double[] frequencies)
    {
        var best = 0.0;
        foreach (var f in frequencies)
        {
            if (f * 2 >= sampleRate)
            {
                continue;
            }

            var k = 2 * Math.Cos(2 * Math.PI * f / sampleRate);
            var (a, b) = (0.0, 0.0);
            foreach (var s in frame)
            {
                (a, b) = (s + (k * a) - b, a);
            }

            best = Math.Max(best, (a * a) + (b * b) - (k * a * b));
        }

        return best;
    }
}
