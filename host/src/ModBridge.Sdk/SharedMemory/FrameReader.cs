using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.MemoryMappedFiles;

namespace ModBridge.Sdk;

/// <summary>Formato de pixel de um quadro.</summary>
public enum FrameFormat : uint
{
    /// <summary>Desconhecido.</summary>
    Unknown = 0,

    /// <summary>BGRA, 8 bits por canal.</summary>
    Bgra8 = 1,
}

/// <summary>Um quadro copiado da memória compartilhada.</summary>
/// <param name="Seq">Número de sequência do quadro (crescente).</param>
/// <param name="TimestampUs">Momento da captura (Unix epoch, µs).</param>
/// <param name="Width">Largura em pixels.</param>
/// <param name="Height">Altura em pixels.</param>
/// <param name="Stride">Bytes por linha.</param>
/// <param name="Format">Formato de pixel.</param>
/// <param name="Data">Pixels (cópia própria; <c>data_len</c> bytes).</param>
public sealed record Frame(
    ulong Seq,
    long TimestampUs,
    int Width,
    int Height,
    int Stride,
    FrameFormat Format,
    byte[] Data)
{
    /// <summary>Pixels como <see cref="Memory{T}"/>.</summary>
    public Memory<byte> Memory => Data;

    /// <summary>Momento da captura.</summary>
    public DateTimeOffset Timestamp => DateTimeOffset.UnixEpoch.AddTicks(TimestampUs * 10);

    /// <summary>Bytes de uma linha (sem o preenchimento além de <c>width * 4</c>).</summary>
    public ReadOnlySpan<byte> GetRow(int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        var start = y * Stride;
        var length = Math.Min(Stride, Width * 4);
        return Data.AsSpan(start, Math.Min(length, Math.Max(0, Data.Length - start)));
    }
}

/// <summary>
/// Leitor do ring buffer de quadros <c>Local\ModBridge.Frames</c> (docs/CONTRACTS.md, seção 8.1), com leitura
/// em seqlock. Só Windows. Reabre o mapeamento sozinho quando o bridge muda <c>slot_size</c>.
/// Thread-safe (as leituras são serializadas).
/// </summary>
public sealed class FrameReader : IDisposable
{
    /// <summary>Nome padrão do mapeamento.</summary>
    public const string DefaultMappingName = @"Local\ModBridge.Frames";

    /// <summary>Magic do cabeçalho ("MBFR").</summary>
    public const uint Magic = 0x5246424D;

    /// <summary>Versão do layout suportada.</summary>
    public const uint LayoutVersion = 1;

    private const int HeaderSize = 64;
    private const int SlotHeaderSize = 64;
    private const int OffMagic = 0;
    private const int OffVersion = 4;
    private const int OffSlotCount = 8;
    private const int OffSlotSize = 12;
    private const int OffWriteSeq = 16;
    private const int OffLatestSlot = 24;
    private const int SlotOffSeq = 0;
    private const int SlotOffTimestamp = 8;
    private const int SlotOffWidth = 16;
    private const int SlotOffHeight = 20;
    private const int SlotOffStride = 24;
    private const int SlotOffFormat = 28;
    private const int SlotOffDataLen = 32;

    private readonly object _lock = new();
    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _view;
    private unsafe byte* _base;
    private long _capacity;
    private uint _slotCount;
    private uint _slotSize;
    private ulong _lastSeq;
    private bool _disposed;

    /// <summary>Cria o leitor (o mapeamento é aberto na primeira leitura ou em <see cref="TryOpen"/>).</summary>
    /// <param name="mappingName">Nome do mapeamento (nulo = <see cref="DefaultMappingName"/>).</param>
    /// <exception cref="PlatformNotSupportedException">Fora do Windows.</exception>
    public FrameReader(string? mappingName = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("FrameReader só funciona no Windows.");
        }

        MappingName = string.IsNullOrEmpty(mappingName) ? DefaultMappingName : mappingName;
    }

    /// <summary>Nome do mapeamento.</summary>
    public string MappingName { get; }

    /// <summary>O mapeamento está aberto?</summary>
    public bool IsOpen
    {
        get
        {
            lock (_lock)
            {
                return _view is not null;
            }
        }
    }

    /// <summary>Bytes mapeados (0 se fechado).</summary>
    public long MappedBytes => Volatile.Read(ref _capacity);

    /// <summary>Sequência do último quadro devolvido.</summary>
    public ulong LastSeq => Volatile.Read(ref _lastSeq);

    /// <summary>Quantas vezes o mapeamento foi reaberto por mudança de layout.</summary>
    public int ReopenCount { get; private set; }

    /// <summary>Quantidade de slots do layout atual (0 se fechado).</summary>
    public int SlotCount => (int)_slotCount;

    /// <summary>Bytes de dados por slot do layout atual (0 se fechado).</summary>
    public int SlotSize => (int)_slotSize;

    /// <summary>Tentativas do seqlock antes de desistir de uma leitura.</summary>
    public int MaxAttempts { get; set; } = 64;

    /// <summary>Intervalo de verificação de <see cref="WaitNextAsync"/>.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(1);

    /// <summary>Tenta abrir o mapeamento (falso se o bridge ainda não criou ou o cabeçalho é inválido).</summary>
    public bool TryOpen()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _view is not null || OpenCore();
        }
    }

    /// <summary>Último <c>write_seq</c> publicado (0 = nenhum quadro ou mapeamento ausente).</summary>
    public unsafe ulong PeekLatestSeq()
    {
        lock (_lock)
        {
            if (_disposed || !EnsureOpen())
            {
                return 0;
            }

            return Volatile.Read(ref *(ulong*)(_base + OffWriteSeq));
        }
    }

    /// <summary>Copia o quadro mais recente (mesmo que já tenha sido lido antes).</summary>
    /// <returns>Falso se não há quadro, o mapeamento não existe ou o escritor não deixou ler a tempo.</returns>
    public unsafe bool TryReadLatest([NotNullWhen(true)] out Frame? frame)
    {
        frame = null;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!EnsureOpen())
            {
                return false;
            }

            var spinner = default(SpinWait);
            for (var attempt = 0; attempt < MaxAttempts; attempt++)
            {
                if (!CheckLayout())
                {
                    return false;
                }

                var n = Volatile.Read(ref *(ulong*)(_base + OffWriteSeq));
                if (n == 0)
                {
                    return false;
                }

                var i = Volatile.Read(ref *(uint*)(_base + OffLatestSlot));
                if (i >= _slotCount)
                {
                    spinner.SpinOnce();
                    continue;
                }

                var slot = _base + HeaderSize + ((long)i * SlotHeaderSize);
                var s1 = Volatile.Read(ref *(ulong*)(slot + SlotOffSeq));
                if (s1 != n)
                {
                    spinner.SpinOnce();
                    continue;
                }

                var timestamp = *(long*)(slot + SlotOffTimestamp);
                var width = *(uint*)(slot + SlotOffWidth);
                var height = *(uint*)(slot + SlotOffHeight);
                var stride = *(uint*)(slot + SlotOffStride);
                var format = *(uint*)(slot + SlotOffFormat);
                var dataLen = *(uint*)(slot + SlotOffDataLen);
                if (dataLen > _slotSize || dataLen > int.MaxValue)
                {
                    spinner.SpinOnce();
                    continue;
                }

                var data = GC.AllocateUninitializedArray<byte>((int)dataLen);
                var src = _base + HeaderSize + ((long)_slotCount * SlotHeaderSize) + ((long)i * _slotSize);
                new ReadOnlySpan<byte>(src, (int)dataLen).CopyTo(data);

                Interlocked.MemoryBarrier();
                var s2 = Volatile.Read(ref *(ulong*)(slot + SlotOffSeq));
                if (s2 != n)
                {
                    spinner.SpinOnce();
                    continue;
                }

                Volatile.Write(ref _lastSeq, n);
                frame = new Frame(n, timestamp, (int)width, (int)height, (int)stride, (FrameFormat)format, data);
                return true;
            }

            return false;
        }
    }

    /// <summary>Copia o próximo quadro ainda não lido (sequência maior que <see cref="LastSeq"/>).</summary>
    public bool TryReadNext([NotNullWhen(true)] out Frame? frame)
    {
        var after = LastSeq;
        var latest = PeekLatestSeq();
        if (latest < after)
        {
            // O bridge reiniciou a captura (sequência voltou).
            after = 0;
        }

        if (latest > after && TryReadLatest(out frame) && frame.Seq > after)
        {
            return true;
        }

        frame = null;
        return false;
    }

    /// <summary>Espera um quadro novo (sequência maior que a do último lido).</summary>
    /// <exception cref="TimeoutException">Nenhum quadro novo dentro de <paramref name="timeout"/>.</exception>
    public async Task<Frame> WaitNextAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (TryReadNext(out var frame))
            {
                return frame;
            }

            if (timeout is { } t && Stopwatch.GetElapsedTime(start) >= t)
            {
                throw new TimeoutException($"Nenhum quadro novo em '{MappingName}' dentro de {t.TotalMilliseconds:0} ms.");
            }

            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Fecha e reabre o mapeamento (ex.: depois que o bridge recriou a captura).</summary>
    public bool Reopen()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Close();
            ReopenCount++;
            return OpenCore();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close();
        }
    }

    private bool EnsureOpen() => _view is not null || OpenCore();

    /// <summary>Confere o cabeçalho; reabre se slot_count/slot_size mudaram.</summary>
    private unsafe bool CheckLayout()
    {
        var magic = Volatile.Read(ref *(uint*)(_base + OffMagic));
        var slotCount = Volatile.Read(ref *(uint*)(_base + OffSlotCount));
        var slotSize = Volatile.Read(ref *(uint*)(_base + OffSlotSize));
        if (magic == Magic && slotCount == _slotCount && slotSize == _slotSize)
        {
            return true;
        }

        Close();
        ReopenCount++;
        return OpenCore();
    }

    private unsafe bool OpenCore()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        MemoryMappedFile? mmf = null;
        MemoryMappedViewAccessor? view = null;
        var acquired = false;
        try
        {
            mmf = MemoryMappedFile.OpenExisting(MappingName, MemoryMappedFileRights.Read);
            view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            byte* p = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            acquired = true;
            p += view.PointerOffset;
            var capacity = view.Capacity;
            if (capacity < HeaderSize)
            {
                throw new InvalidDataException("mapeamento menor que o cabeçalho");
            }

            var magic = Volatile.Read(ref *(uint*)(p + OffMagic));
            var version = Volatile.Read(ref *(uint*)(p + OffVersion));
            var slotCount = Volatile.Read(ref *(uint*)(p + OffSlotCount));
            var slotSize = Volatile.Read(ref *(uint*)(p + OffSlotSize));
            var required = HeaderSize + ((long)slotCount * SlotHeaderSize) + ((long)slotCount * slotSize);
            if (magic != Magic || version != LayoutVersion || slotCount == 0 || slotCount > 64 || slotSize == 0
                || required > capacity)
            {
                throw new InvalidDataException("cabeçalho de quadros inválido ou incompleto");
            }

            _mmf = mmf;
            _view = view;
            _base = p;
            _capacity = capacity;
            _slotCount = slotCount;
            _slotSize = slotSize;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException)
        {
            if (acquired)
            {
                view!.SafeMemoryMappedViewHandle.ReleasePointer();
            }

            view?.Dispose();
            mmf?.Dispose();
            return false;
        }
    }

    private unsafe void Close()
    {
        if (_view is not null && _base != null)
        {
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
        }

        _view?.Dispose();
        _mmf?.Dispose();
        _view = null;
        _mmf = null;
        _base = null;
        _capacity = 0;
        _slotCount = 0;
        _slotSize = 0;
    }
}
