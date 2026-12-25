using System.Buffers;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace ModBridge.Sdk;

/// <summary>Formato das amostras de áudio.</summary>
public enum AudioSampleFormat : ushort
{
    /// <summary>Desconhecido.</summary>
    Unknown = 0,

    /// <summary>float 32 bits little-endian.</summary>
    F32Le = 1,

    /// <summary>int 16 bits little-endian.</summary>
    S16Le = 2,
}

/// <summary>
/// Leitor do buffer circular de áudio <c>Local\ModBridge.Audio</c> (docs/CONTRACTS.md, seção 8.2). Só Windows.
/// Mantém a própria posição de leitura; se o escritor passar mais de <see cref="Capacity"/> bytes à frente
/// (overrun), pula para os dados mais antigos ainda válidos e conta em <see cref="OverrunCount"/>.
/// Thread-safe (as leituras são serializadas).
/// </summary>
public sealed class AudioReader : IDisposable
{
    /// <summary>Nome padrão do mapeamento.</summary>
    public const string DefaultMappingName = @"Local\ModBridge.Audio";

    /// <summary>Magic do cabeçalho ("MBAU").</summary>
    public const uint Magic = 0x5541424D;

    /// <summary>Versão do layout suportada.</summary>
    public const uint LayoutVersion = 1;

    private const int HeaderSize = 64;
    private const int OffMagic = 0;
    private const int OffVersion = 4;
    private const int OffSampleRate = 8;
    private const int OffChannels = 12;
    private const int OffFormat = 14;
    private const int OffCapacity = 16;
    private const int OffWritePos = 24;
    private const int OffLastWrite = 32;

    private readonly object _lock = new();
    private readonly bool _startAtOldest;
    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _view;
    private unsafe byte* _base;
    private ulong _capacity;
    private ulong _readPos;
    private bool _disposed;

    /// <summary>Cria o leitor (o mapeamento é aberto na primeira leitura ou em <see cref="TryOpen"/>).</summary>
    /// <param name="mappingName">Nome do mapeamento (nulo = <see cref="DefaultMappingName"/>).</param>
    /// <param name="startAtOldest">
    /// Falso (padrão): começa a ler do que for escrito a partir de agora. Verdadeiro: começa pelos dados mais
    /// antigos ainda no buffer.
    /// </param>
    /// <exception cref="PlatformNotSupportedException">Fora do Windows.</exception>
    public AudioReader(string? mappingName = null, bool startAtOldest = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("AudioReader só funciona no Windows.");
        }

        MappingName = string.IsNullOrEmpty(mappingName) ? DefaultMappingName : mappingName;
        _startAtOldest = startAtOldest;
    }

    /// <summary>Nome do mapeamento.</summary>
    public string MappingName { get; }

    /// <summary>Taxa de amostragem (Hz).</summary>
    public int SampleRate { get; private set; }

    /// <summary>Canais.</summary>
    public int Channels { get; private set; }

    /// <summary>Formato das amostras.</summary>
    public AudioSampleFormat Format { get; private set; }

    /// <summary>Bytes por amostra de um canal (4 para f32, 2 para s16).</summary>
    public int BytesPerSample => Format == AudioSampleFormat.S16Le ? 2 : 4;

    /// <summary>Bytes de um quadro de áudio (<c>channels * bytes_por_amostra</c>).</summary>
    public int BlockAlign => Math.Max(1, Channels) * BytesPerSample;

    /// <summary>Capacidade do buffer circular (bytes).</summary>
    public long Capacity => (long)_capacity;

    /// <summary>Posição de leitura no fluxo (bytes desde o início da captura).</summary>
    public ulong ReadPosition
    {
        get
        {
            lock (_lock)
            {
                return _readPos;
            }
        }
    }

    /// <summary>Overruns detectados (o escritor deu a volta no leitor).</summary>
    public long OverrunCount { get; private set; }

    /// <summary>Bytes descartados por overrun.</summary>
    public ulong BytesDropped { get; private set; }

    /// <summary>Quantas vezes o mapeamento foi reaberto por mudança de formato.</summary>
    public int ReopenCount { get; private set; }

    /// <summary>Intervalo de verificação de <see cref="ReadAsync"/>.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(2);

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

    /// <summary>Tenta abrir o mapeamento (falso se o bridge ainda não criou ou o cabeçalho é inválido).</summary>
    public bool TryOpen()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _view is not null || OpenCore(resetPosition: true);
        }
    }

    /// <summary><c>write_pos</c> atual (total de bytes escritos pelo bridge).</summary>
    public unsafe ulong WritePosition
    {
        get
        {
            lock (_lock)
            {
                return _disposed || !EnsureOpen() ? 0 : Volatile.Read(ref *(ulong*)(_base + OffWritePos));
            }
        }
    }

    /// <summary>Momento da última escrita do bridge.</summary>
    public unsafe DateTimeOffset LastWriteTime
    {
        get
        {
            lock (_lock)
            {
                if (_disposed || !EnsureOpen())
                {
                    return DateTimeOffset.MinValue;
                }

                var us = Volatile.Read(ref *(long*)(_base + OffLastWrite));
                return DateTimeOffset.UnixEpoch.AddTicks(us * 10);
            }
        }
    }

    /// <summary>Bytes disponíveis para leitura (limitado à capacidade).</summary>
    public long Available
    {
        get
        {
            var w = WritePosition;
            lock (_lock)
            {
                if (w <= _readPos)
                {
                    return 0;
                }

                return (long)Math.Min(w - _readPos, _capacity);
            }
        }
    }

    /// <summary>
    /// Lê até <c>destination.Length</c> bytes (arredondado para baixo a múltiplos de <see cref="BlockAlign"/>).
    /// Não bloqueia; devolve 0 se não houver dados.
    /// </summary>
    public unsafe int Read(Span<byte> destination)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!EnsureOpen() || !CheckLayout())
            {
                return 0;
            }

            var block = (ulong)BlockAlign;
            var cap = _capacity;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var w = Volatile.Read(ref *(ulong*)(_base + OffWritePos));
                if (w < _readPos)
                {
                    // O escritor recomeçou o fluxo.
                    _readPos = w;
                }

                if (w - _readPos > cap)
                {
                    var newPos = AlignUp(w - cap, block);
                    BytesDropped += newPos - _readPos;
                    OverrunCount++;
                    _readPos = newPos;
                }

                var available = w - _readPos;
                var n = (int)Math.Min(available, (ulong)destination.Length);
                n -= (int)((ulong)n % block);
                if (n <= 0)
                {
                    return 0;
                }

                CopyFromRing(_readPos, destination[..n]);
                Interlocked.MemoryBarrier();
                var w2 = Volatile.Read(ref *(ulong*)(_base + OffWritePos));
                if (w2 - _readPos > cap)
                {
                    // Os dados copiados foram sobrescritos durante a cópia: trata como overrun e tenta de novo.
                    continue;
                }

                _readPos += (ulong)n;
                return n;
            }

            return 0;
        }
    }

    /// <summary>
    /// Lê amostras intercaladas como float em [-1, 1] (converte s16 se preciso). Devolve a quantidade de
    /// amostras (múltiplo de <see cref="Channels"/>).
    /// </summary>
    public int ReadSamples(Span<float> destination)
    {
        if (!TryOpen())
        {
            return 0;
        }

        if (Format == AudioSampleFormat.F32Le)
        {
            var bytes = Read(MemoryMarshal.AsBytes(destination));
            return bytes / sizeof(float);
        }

        if (Format != AudioSampleFormat.S16Le)
        {
            return 0;
        }

        var maxBytes = destination.Length * sizeof(short);
        var rented = ArrayPool<byte>.Shared.Rent(Math.Max(1, maxBytes));
        try
        {
            var read = Read(rented.AsSpan(0, maxBytes));
            var shorts = MemoryMarshal.Cast<byte, short>(rented.AsSpan(0, read));
            for (var i = 0; i < shorts.Length; i++)
            {
                destination[i] = shorts[i] / 32768f;
            }

            return shorts.Length;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Espera dados e lê (pelo menos um quadro de áudio).</summary>
    /// <exception cref="TimeoutException">Nada chegou dentro de <paramref name="timeout"/>.</exception>
    public async Task<int> ReadAsync(Memory<byte> destination, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var n = Read(destination.Span);
            if (n > 0)
            {
                return n;
            }

            if (timeout is { } t && Stopwatch.GetElapsedTime(start) >= t)
            {
                throw new TimeoutException($"Nenhum áudio em '{MappingName}' dentro de {t.TotalMilliseconds:0} ms.");
            }

            await Task.Delay(PollInterval, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Descarta o que não foi lido e passa a ler só o que vier depois.</summary>
    public unsafe void SkipToLatest()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (EnsureOpen())
            {
                _readPos = Volatile.Read(ref *(ulong*)(_base + OffWritePos));
            }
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

    private static ulong AlignUp(ulong value, ulong block) =>
        block <= 1 ? value : (value + block - 1) / block * block;

    private bool EnsureOpen() => _view is not null || OpenCore(resetPosition: true);

    private unsafe void CopyFromRing(ulong position, Span<byte> destination)
    {
        var cap = _capacity;
        var start = (long)(position % cap);
        var first = (int)Math.Min((ulong)destination.Length, cap - (ulong)start);
        var data = _base + HeaderSize;
        new ReadOnlySpan<byte>(data + start, first).CopyTo(destination);
        if (first < destination.Length)
        {
            new ReadOnlySpan<byte>(data, destination.Length - first).CopyTo(destination[first..]);
        }
    }

    /// <summary>Confere o cabeçalho; reabre se formato/capacidade mudaram.</summary>
    private unsafe bool CheckLayout()
    {
        var magic = Volatile.Read(ref *(uint*)(_base + OffMagic));
        var capacity = Volatile.Read(ref *(uint*)(_base + OffCapacity));
        var channels = *(ushort*)(_base + OffChannels);
        var format = *(ushort*)(_base + OffFormat);
        if (magic == Magic && capacity == _capacity && channels == Channels && format == (ushort)Format)
        {
            return true;
        }

        Close();
        ReopenCount++;
        return OpenCore(resetPosition: true);
    }

    private unsafe bool OpenCore(bool resetPosition)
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
            if (view.Capacity < HeaderSize)
            {
                throw new InvalidDataException("mapeamento menor que o cabeçalho");
            }

            var magic = Volatile.Read(ref *(uint*)(p + OffMagic));
            var version = Volatile.Read(ref *(uint*)(p + OffVersion));
            var sampleRate = Volatile.Read(ref *(uint*)(p + OffSampleRate));
            var channels = *(ushort*)(p + OffChannels);
            var format = *(ushort*)(p + OffFormat);
            var capacity = Volatile.Read(ref *(uint*)(p + OffCapacity));
            if (magic != Magic || version != LayoutVersion || channels == 0 || capacity == 0
                || (format != (ushort)AudioSampleFormat.F32Le && format != (ushort)AudioSampleFormat.S16Le)
                || HeaderSize + (long)capacity > view.Capacity)
            {
                throw new InvalidDataException("cabeçalho de áudio inválido ou incompleto");
            }

            _mmf = mmf;
            _view = view;
            _base = p;
            _capacity = capacity;
            SampleRate = (int)sampleRate;
            Channels = channels;
            Format = (AudioSampleFormat)format;
            if (resetPosition)
            {
                var w = Volatile.Read(ref *(ulong*)(p + OffWritePos));
                _readPos = _startAtOldest ? AlignUp(w > capacity ? w - capacity : 0, (ulong)BlockAlign) : w;
            }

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
    }
}
