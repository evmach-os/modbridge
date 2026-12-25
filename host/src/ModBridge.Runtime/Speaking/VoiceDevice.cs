using System.Runtime.InteropServices;

namespace ModBridge.Runtime.Speaking;

/// <summary>Uma saída de som.</summary>
/// <param name="Id">Identificador estável (o do Windows).</param>
/// <param name="Name">Nome para mostrar.</param>
public sealed record VoiceDeviceInfo(string Id, string Name);

/// <summary>Onde a voz toca (nos testes, uma de mentira).</summary>
public interface IVoiceDevice
{
    /// <summary>As saídas conectadas.</summary>
    IReadOnlyList<VoiceDeviceInfo> List();

    /// <summary>Abre uma saída (vazio = a padrão). Lança <see cref="VoiceDeviceException"/>.</summary>
    /// <param name="deviceId">Id de <see cref="List"/>.</param>
    /// <param name="sampleRate">Amostras por segundo do PCM (16 bits, mono).</param>
    /// <param name="gain">Lido a cada pedaço: mudar o volume ou a posição vale na hora, sem estalo.</param>
    IVoicePlayback Open(string deviceId, int sampleRate, Func<VoiceGain> gain);
}

/// <summary>O volume em cada ouvido, 0 a 1.</summary>
public readonly record struct VoiceGain(float Left, float Right);

/// <summary>Uma fala tocando. <see cref="IDisposable.Dispose"/> cala na hora.</summary>
public interface IVoicePlayback : IDisposable
{
    /// <summary>Acrescenta áudio (volta na hora).</summary>
    void Write(ReadOnlySpan<byte> pcm);

    /// <summary>Não vem mais nada: termina quando o último som sair.</summary>
    Task FinishAsync(CancellationToken ct);

    /// <summary>O volume mudou fora do ritmo dos pedaços (a saída daqui o lê sozinha).</summary>
    void VolumeChanged()
    {
    }
}

/// <summary>A saída de som não abriu.</summary>
public sealed class VoiceDeviceException(string message) : Exception(message);

/// <summary>A saída do Windows (waveOut: converte a taxa e o formato sozinha).</summary>
public sealed class WindowsVoiceDevice : IVoiceDevice
{
    public IReadOnlyList<VoiceDeviceInfo> List()
    {
        var list = new List<VoiceDeviceInfo>();
        for (var i = 0u; i < Native.waveOutGetNumDevs(); i++)
        {
            if (Native.waveOutGetDevCapsW(i, out var caps, (uint)Marshal.SizeOf<Native.Caps>()) == 0)
            {
                list.Add(new VoiceDeviceInfo(IdOf(i) is { Length: > 0 } id ? id : caps.Name, caps.Name));
            }
        }

        return list;
    }

    public IVoicePlayback Open(string deviceId, int sampleRate, Func<VoiceGain> gain)
    {
        var device = Native.Mapper;
        if (deviceId.Length > 0)
        {
            var at = List().ToList().FindIndex(d => d.Id == deviceId);
            if (at < 0)
            {
                throw new VoiceDeviceException("A saída de som escolhida está desconectada.");
            }

            device = (uint)at;
        }

        return new Playback(device, sampleRate, gain);
    }

    private static string IdOf(uint device)
    {
        if (Native.waveOutMessage((nint)device, Native.QueryInstanceIdSize, out nuint size, 0) != 0 || size is 0 or > 4096)
        {
            return "";
        }

        var buffer = Marshal.AllocHGlobal((nint)size);
        try
        {
            return Native.waveOutMessage((nint)device, Native.QueryInstanceId, buffer, size) == 0 ? Marshal.PtrToStringUni(buffer) ?? "" : "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private sealed class Playback : IVoicePlayback
    {
        private const int Buffers = 4;
        private static readonly int s_header = Marshal.SizeOf<Native.Header>();
        private static readonly int s_flags = (int)Marshal.OffsetOf<Native.Header>(nameof(Native.Header.Flags));

        private readonly AutoResetEvent _wake = new(false);
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _lock = new();
        private readonly MemoryStream _pending = new();
        private readonly Func<VoiceGain> _gain;
        private readonly int _bufferBytes;
        private readonly Thread _thread;
        private nint _wave;
        private int _read;
        private VoiceGain? _last;
        private bool _finished;
        private volatile bool _stop;

        public Playback(uint device, int rate, Func<VoiceGain> gain)
        {
            _gain = gain;
            _bufferBytes = rate * 60 / 1000 * 2; // 60 ms
            var format = new Native.Format { Tag = 1, Channels = 2, Rate = (uint)rate, BytesPerSecond = (uint)rate * 4, BlockAlign = 4, Bits = 16 };
            var error = Native.waveOutOpen(out _wave, device, ref format, _wake.SafeWaitHandle.DangerousGetHandle(), 0, Native.CallbackEvent);
            if (error != 0)
            {
                _wake.Dispose();
                throw new VoiceDeviceException(error == 2 ? "Nenhuma saída de som conectada." : $"A saída de som não abriu (erro {error} do Windows).");
            }

            _thread = new Thread(Pump) { IsBackground = true, Name = "ModBridge voz", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void Write(ReadOnlySpan<byte> pcm)
        {
            lock (_lock)
            {
                _pending.Position = _pending.Length;
                _pending.Write(pcm);
            }

            Wake();
        }

        public Task FinishAsync(CancellationToken ct)
        {
            lock (_lock)
            {
                _finished = true;
            }

            Wake();
            return _done.Task.WaitAsync(ct);
        }

        public void Dispose()
        {
            _stop = true;
            Wake();
            if (Thread.CurrentThread != _thread)
            {
                _thread.Join(TimeSpan.FromSeconds(2));
            }
        }

        private void Wake()
        {
            try
            {
                _wake.Set();
            }
            catch (ObjectDisposedException)
            {
                // já terminou
            }
        }

        private void Pump()
        {
            var headers = new nint[Buffers];
            var data = new nint[Buffers];
            var busy = new bool[Buffers];
            var chunk = new byte[_bufferBytes];
            var stereo = new byte[_bufferBytes * 2];
            try
            {
                for (var i = 0; i < Buffers; i++)
                {
                    headers[i] = Marshal.AllocHGlobal(s_header);
                    data[i] = Marshal.AllocHGlobal(stereo.Length);
                }

                while (!_stop)
                {
                    for (var i = 0; i < Buffers; i++)
                    {
                        if (busy[i] && (Marshal.ReadInt32(headers[i], s_flags) & Native.HeaderDone) != 0)
                        {
                            _ = Native.waveOutUnprepareHeader(_wave, headers[i], (uint)s_header);
                            busy[i] = false;
                        }

                        if (busy[i] || Take(chunk, stereo) is not (> 0 and var bytes))
                        {
                            continue;
                        }

                        Marshal.Copy(stereo, 0, data[i], bytes);
                        Marshal.StructureToPtr(new Native.Header { Data = data[i], Length = (uint)bytes }, headers[i], false);
                        if (Native.waveOutPrepareHeader(_wave, headers[i], (uint)s_header) != 0 || Native.waveOutWrite(_wave, headers[i], (uint)s_header) != 0)
                        {
                            _done.TrySetException(new VoiceDeviceException("A saída de som parou de responder."));
                            return;
                        }

                        busy[i] = true;
                    }

                    if (!busy.Contains(true) && Drained())
                    {
                        return;
                    }

                    _wake.WaitOne(100);
                }
            }
            finally
            {
                _ = Native.waveOutReset(_wave); // cala na hora e devolve os pedaços
                for (var i = 0; i < Buffers; i++)
                {
                    if (busy[i])
                    {
                        _ = Native.waveOutUnprepareHeader(_wave, headers[i], (uint)s_header);
                    }
                }

                _ = Native.waveOutClose(_wave);
                _wave = 0;
                for (var i = 0; i < Buffers; i++)
                {
                    Marshal.FreeHGlobal(headers[i]);
                    Marshal.FreeHGlobal(data[i]);
                }

                _done.TrySetResult();
                _wake.Dispose();
            }
        }

        private bool Drained()
        {
            lock (_lock)
            {
                return _finished && _read >= _pending.Length;
            }
        }

        private int Take(byte[] chunk, byte[] stereo)
        {
            int count;
            lock (_lock)
            {
                // Espera completar um pedaço, a não ser que o áudio já tenha acabado.
                var left = (int)_pending.Length - _read;
                if (left <= 1 || (left < chunk.Length && !_finished))
                {
                    if (_finished)
                    {
                        _read = (int)_pending.Length;
                    }

                    return 0;
                }

                count = Math.Min(left, chunk.Length) & ~1;
                _pending.GetBuffer().AsSpan(_read, count).CopyTo(chunk);
                _read += count;
            }

            var gain = _gain();
            VoicePcm.ToStereo(chunk.AsSpan(0, count), stereo, _last ?? gain, gain);
            _last = gain;
            return count * 2;
        }
    }

    private static class Native
    {
        public const uint Mapper = 0xFFFFFFFF;
        public const uint CallbackEvent = 0x00050000;
        public const int HeaderDone = 1;
        public const uint QueryInstanceId = 0x0811;
        public const uint QueryInstanceIdSize = 0x0812;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        public struct Caps
        {
            public ushort Manufacturer;
            public ushort Product;
            public uint DriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Name;
            public uint Formats;
            public ushort Channels;
            public ushort Reserved;
            public uint Support;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct Format
        {
            public ushort Tag;
            public ushort Channels;
            public uint Rate;
            public uint BytesPerSecond;
            public ushort BlockAlign;
            public ushort Bits;
            public ushort Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Header
        {
            public nint Data;
            public uint Length;
            public uint Recorded;
            public nint User;
            public uint Flags;
            public uint Loops;
            public nint Next;
            public nint Reserved;
        }

        [DllImport("winmm.dll")]
        public static extern uint waveOutGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint waveOutGetDevCapsW(nuint device, out Caps caps, uint size);

        [DllImport("winmm.dll")]
        public static extern uint waveOutMessage(nint device, uint message, out nuint first, nuint second);

        [DllImport("winmm.dll")]
        public static extern uint waveOutMessage(nint device, uint message, nint first, nuint second);

        [DllImport("winmm.dll")]
        public static extern uint waveOutOpen(out nint wave, uint device, ref Format format, nint callback, nuint instance, uint flags);

        [DllImport("winmm.dll")]
        public static extern uint waveOutPrepareHeader(nint wave, nint header, uint size);

        [DllImport("winmm.dll")]
        public static extern uint waveOutUnprepareHeader(nint wave, nint header, uint size);

        [DllImport("winmm.dll")]
        public static extern uint waveOutWrite(nint wave, nint header, uint size);

        [DllImport("winmm.dll")]
        public static extern uint waveOutReset(nint wave);

        [DllImport("winmm.dll")]
        public static extern uint waveOutClose(nint wave);
    }
}

/// <summary>PCM de 16 bits.</summary>
internal static class VoicePcm
{
    /// <summary>Mono → estéreo, com o volume de cada ouvido indo de <paramref name="from"/> a <paramref name="to"/> ao longo do pedaço (sem degrau não há estalo).</summary>
    public static void ToStereo(ReadOnlySpan<byte> mono, Span<byte> stereo, VoiceGain from, VoiceGain to)
    {
        var input = MemoryMarshal.Cast<byte, short>(mono);
        var output = MemoryMarshal.Cast<byte, short>(stereo);
        for (var i = 0; i < input.Length; i++)
        {
            var t = (i + 1f) / input.Length;
            output[2 * i] = Scale(input[i], from.Left + ((to.Left - from.Left) * t));
            output[(2 * i) + 1] = Scale(input[i], from.Right + ((to.Right - from.Right) * t));
        }
    }

    private static short Scale(short sample, float gain) => (short)(sample * Math.Clamp(gain, 0, 1));
}
