using System.Diagnostics.CodeAnalysis;
using System.IO.MemoryMappedFiles;
using Google.Protobuf;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Leitor do estado que o jogo publica em <c>Local\ModBridge.State.&lt;instância&gt;</c> (CONTRACTS §8.3). Só Windows.
/// Nunca espera pelo jogo. Thread-safe (as leituras são serializadas).
/// </summary>
/// <param name="mappingName">Nome do mapeamento.</param>
/// <param name="vr">Lê a área do quadro de VR (protocolo 1.13) em vez da do estado.</param>
internal sealed class StateReader(string mappingName, bool vr = false) : IDisposable
{
    public const string Prefix = @"Local\ModBridge.State.";
    private const uint Magic = 0x5453424D;
    private const uint Layout = 1;
    private const int Header = 64;
    private const int SlotHeader = 64;
    private const int VrOffset = 40;
    private const int Attempts = 64;
    private static readonly TimeSpan s_retry = TimeSpan.FromSeconds(1);

    private readonly object _lock = new();
    private MemoryMappedFile? _file;
    private MemoryMappedViewAccessor? _view;
    private unsafe byte* _base;
    private int _slots;
    private int _slotSize;
    private long _nextOpen;
    private byte[] _copy = [];
    private bool _disposed;

    /// <summary>Copia o último estado. Falso: sem mapeamento, sem estado válido ou escritor rápido demais.</summary>
    /// <param name="parser">O tipo do que está gravado.</param>
    /// <param name="state">Estado inteiro (<c>full</c>).</param>
    /// <param name="validUs">Última vez em que o jogo conferiu que este estado ainda vale (Unix epoch, µs).</param>
    public unsafe bool TryRead<T>(MessageParser<T> parser, [NotNullWhen(true)] out T? state, out long validUs)
        where T : class, IMessage<T>
    {
        state = null;
        validUs = 0;
        lock (_lock)
        {
            if (_disposed || !Open())
            {
                return false;
            }

            var spin = default(SpinWait);
            for (var i = 0; i < Attempts; i++, spin.SpinOnce(-1))
            {
                validUs = Volatile.Read(ref *(long*)(_base + 32));
                if (validUs == 0 || Volatile.Read(ref *(ulong*)(_base + 16)) == 0)
                {
                    // O jogo fechou ou a conexão caiu. Se ele fechou, solta o mapeamento.
                    Close();
                    return false;
                }

                var latest = Volatile.Read(ref *(uint*)(_base + 24));
                if (latest >= _slots)
                {
                    continue;
                }

                var slot = _base + Header + (latest * SlotHeader);
                var seq = Volatile.Read(ref *(ulong*)slot);
                var length = Volatile.Read(ref *(uint*)(slot + 24));
                if (seq == 0 || length > _slotSize)
                {
                    continue;
                }

                if (_copy.Length < length)
                {
                    _copy = new byte[Math.Max(length, 64 * 1024)];
                }

                new ReadOnlySpan<byte>(_base + Header + (_slots * SlotHeader) + (latest * (long)_slotSize), (int)length).CopyTo(_copy);
                Interlocked.MemoryBarrier();
                if (Volatile.Read(ref *(ulong*)slot) != seq)
                {
                    continue; // mudou no meio da cópia
                }

                state = parser.ParseFrom(_copy, 0, (int)length);
                return true;
            }

            return false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            Close();
        }
    }

    private unsafe bool Open()
    {
        if (_view is not null)
        {
            return true;
        }

        var now = Environment.TickCount64;
        if (!OperatingSystem.IsWindows() || now < _nextOpen)
        {
            return false;
        }

        _nextOpen = now + (long)s_retry.TotalMilliseconds;
        try
        {
            _file = MemoryMappedFile.OpenExisting(mappingName, MemoryMappedFileRights.Read);
            _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Close();
            return false;
        }

        byte* p = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        _base = p + _view.PointerOffset;
        long at = 0;
        var valid = HasHeader(0);
        if (valid && vr)
        {
            at = Volatile.Read(ref *(uint*)(_base + VrOffset));
            valid = at != 0 && at % 8 == 0 && HasHeader(at); // 0 = o jogo não publica VR
            _base += valid ? at : 0;
        }

        if (valid)
        {
            uint slots = *(uint*)(_base + 8), size = *(uint*)(_base + 12);
            valid = slots is > 0 and <= 16 && size is > 0 and <= 1 << 28
                    && at + Header + (slots * (SlotHeader + (long)size)) <= _view.Capacity;
            _slots = (int)slots;
            _slotSize = (int)size;
        }

        if (!valid)
        {
            Close();
        }

        return valid;
    }

    private unsafe bool HasHeader(long at) =>
        at + Header <= _view!.Capacity && Volatile.Read(ref *(uint*)(_base + at)) == Magic && *(uint*)(_base + at + 4) == Layout;

    private unsafe void Close()
    {
        if (_base != null)
        {
            _base = null;
            _view!.SafeMemoryMappedViewHandle.ReleasePointer();
        }

        _view?.Dispose();
        _file?.Dispose();
        _view = null;
        _file = null;
    }
}
