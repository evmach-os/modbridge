using System.Runtime.InteropServices;

namespace ModBridge.Runtime.Speaking;

/// <summary>
/// Prepara a fala para o jogo (CONTRACTS §25): baixa a taxa para no máximo <see cref="MaxRate"/> e codifica em IMA ADPCM
/// (4 bits por amostra). Cada pedaço traz o próprio estado e se decodifica sozinho.
/// </summary>
internal sealed class VoiceEncoder(int inputRate)
{
    public const int MaxRate = 24_000;
    private const int HeaderBytes = 4;
    private const int Taps = 24; // de cada lado, na taxa de saída

    private static readonly int[] s_index = [-1, -1, -1, -1, 2, 4, 6, 8];
    private static readonly int[] s_step =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173,
        190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
        2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818,
        18500, 20350, 22385, 24623, 27086, 29794, 32767,
    ];

    private readonly double _step = inputRate > MaxRate ? inputRate / (double)MaxRate : 1;
    private readonly List<short> _input = [];
    private readonly List<short> _ready = [];
    private long _dropped; // amostras de entrada já descartadas
    private long _made;    // amostras de saída já feitas
    private int _value;
    private int _index;

    /// <summary>A taxa que vai para o jogo.</summary>
    public int Rate { get; } = Math.Min(inputRate, MaxRate);

    /// <summary>Amostras prontas para codificar.</summary>
    public int Ready => _ready.Count;

    /// <summary>Acrescenta PCM de 16 bits mono. <paramref name="last"/> = não vem mais nada.</summary>
    public void Add(ReadOnlySpan<byte> pcm, bool last = false)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        if (_step == 1)
        {
            _ready.AddRange(samples);
            return;
        }

        _input.AddRange(samples);
        var reach = (int)Math.Ceiling(Taps * _step);
        while (true)
        {
            var at = _made * _step;
            var center = (long)at;
            if (center >= _dropped + _input.Count || (!last && center + reach >= _dropped + _input.Count))
            {
                break;
            }

            _ready.Add(Filter(at, center, reach));
            _made++;
        }

        var keep = (long)(_made * _step) - reach - 1;
        if (keep > _dropped)
        {
            var count = (int)Math.Min(keep - _dropped, _input.Count);
            _input.RemoveRange(0, count);
            _dropped += count;
        }
    }

    // Passa-baixas (sinc com janela de Hann) lido na posição: tira o que a taxa menor não representa.
    private short Filter(double at, long center, int reach)
    {
        double sum = 0, weights = 0;
        for (var i = Math.Max(center - reach, _dropped); i <= center + reach && i < _dropped + _input.Count; i++)
        {
            var x = (i - at) / _step;
            if (Math.Abs(x) >= Taps)
            {
                continue;
            }

            var angle = Math.PI * x * 0.92;
            var weight = (Math.Abs(angle) < 1e-9 ? 1 : Math.Sin(angle) / angle) * (0.5 + (0.5 * Math.Cos(Math.PI * x / Taps)));
            sum += _input[(int)(i - _dropped)] * weight;
            weights += weight;
        }

        return (short)Math.Clamp(Math.Round(sum / weights), short.MinValue, short.MaxValue);
    }

    /// <summary>Codifica até <paramref name="count"/> amostras prontas (vazio = nada pronto).</summary>
    public byte[] Take(int count)
    {
        count = Math.Min(count, _ready.Count);
        if (count == 0)
        {
            return [];
        }

        var piece = new byte[HeaderBytes + ((count + 1) / 2)];
        piece[0] = (byte)_value;
        piece[1] = (byte)(_value >> 8);
        piece[2] = (byte)_index;
        for (var i = 0; i < (count + 1) / 2 * 2; i++)
        {
            piece[HeaderBytes + (i / 2)] |= (byte)(Encode(i < count ? _ready[i] : _value) << (4 * (i % 2)));
        }

        _ready.RemoveRange(0, count);
        return piece;
    }

    private int Encode(int sample)
    {
        var step = s_step[_index];
        var diff = sample - _value;
        var code = diff < 0 ? 8 : 0;
        diff = Math.Abs(diff);
        var delta = step >> 3;
        for (int bit = 4, part = step; bit > 0; bit >>= 1, part >>= 1)
        {
            if (diff >= part)
            {
                code |= bit;
                diff -= part;
                delta += part;
            }
        }

        _value = Math.Clamp((code & 8) != 0 ? _value - delta : _value + delta, short.MinValue, short.MaxValue);
        _index = Math.Clamp(_index + s_index[code & 7], 0, s_step.Length - 1);
        return code;
    }

    /// <summary>O caminho de volta, igual ao do mod (testes).</summary>
    internal static short[] Decode(ReadOnlySpan<byte> piece)
    {
        int value = (short)(piece[0] | (piece[1] << 8)), index = Math.Clamp((int)piece[2], 0, s_step.Length - 1);
        var samples = new short[(piece.Length - HeaderBytes) * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var code = (piece[HeaderBytes + (i / 2)] >> (4 * (i % 2))) & 0xF;
            var step = s_step[index];
            var delta = (step >> 3) + ((code & 4) != 0 ? step : 0) + ((code & 2) != 0 ? step >> 1 : 0) + ((code & 1) != 0 ? step >> 2 : 0);
            value = Math.Clamp((code & 8) != 0 ? value - delta : value + delta, short.MinValue, short.MaxValue);
            index = Math.Clamp(index + s_index[code & 7], 0, s_step.Length - 1);
            samples[i] = (short)value;
        }

        return samples;
    }
}
