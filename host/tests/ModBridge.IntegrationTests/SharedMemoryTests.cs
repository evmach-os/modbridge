using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// FrameReader/AudioReader contra escritores de teste que seguem docs/CONTRACTS.md seção 8 byte a byte
/// (mapeamentos com nomes únicos, sem o bridge).
/// </summary>
public sealed class SharedMemoryTests
{
    private static void RequireWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("memória compartilhada nomeada só no Windows");
        }
    }

    private static string UniqueName(string kind) => $@"Local\ModBridge.Test.{kind}.{Guid.NewGuid():N}";

    // ------------------------------------------------------------------ quadros

    [Fact]
    public void FrameReader_NoMapping_ReturnsFalse()
    {
        RequireWindows();
        using var reader = new FrameReader(UniqueName("Frames"));

        Assert.False(reader.TryOpen());
        Assert.False(reader.TryReadLatest(out _));
        Assert.Equal(0UL, reader.PeekLatestSeq());
    }

    [Fact]
    public void FrameReader_NoFrameYet_ReturnsFalse()
    {
        RequireWindows();
        var name = UniqueName("Frames");
        using var writer = new FrameTestWriter(name, slotCount: 3, slotSize: 64 * 32 * 4);
        using var reader = new FrameReader(name);

        Assert.True(reader.TryOpen());
        Assert.Equal(3, reader.SlotCount);
        Assert.False(reader.TryReadLatest(out _));
    }

    [Fact]
    public void FrameReader_ReadsLatestFrame()
    {
        RequireWindows();
        var name = UniqueName("Frames");
        using var writer = new FrameTestWriter(name, slotCount: 3, slotSize: 64 * 32 * 4);
        using var reader = new FrameReader(name);

        var first = Pattern(64 * 32 * 4, 1);
        var second = Pattern(64 * 32 * 4, 2);
        writer.WriteFrame(64, 32, first, timestampUs: 1_000);
        var seq2 = writer.WriteFrame(64, 32, second, timestampUs: 2_000);

        Assert.True(reader.TryReadLatest(out var frame));
        Assert.Equal(seq2, frame.Seq);
        Assert.Equal(64, frame.Width);
        Assert.Equal(32, frame.Height);
        Assert.Equal(64 * 4, frame.Stride);
        Assert.Equal(FrameFormat.Bgra8, frame.Format);
        Assert.Equal(2_000, frame.TimestampUs);
        Assert.Equal(second, frame.Data);
        Assert.Equal(seq2, reader.LastSeq);
        Assert.Equal(64 * 4, frame.GetRow(31).Length);
    }

    [Fact]
    public void FrameReader_SlotBeingWritten_IsNotReturned()
    {
        RequireWindows();
        var name = UniqueName("Frames");
        using var writer = new FrameTestWriter(name, slotCount: 3, slotSize: 1024);
        using var reader = new FrameReader(name) { MaxAttempts = 4 };

        writer.WriteFrame(16, 16, Pattern(1024, 7));
        // Simula o escritor no meio da cópia: slot.seq = 0 com write_seq já apontando para ele.
        writer.SetSlotSeq(writer.LatestSlot, 0);

        Assert.False(reader.TryReadLatest(out _));
    }

    [Fact]
    public void FrameReader_TornRead_IsDiscarded()
    {
        RequireWindows();
        var name = UniqueName("Frames");
        using var writer = new FrameTestWriter(name, slotCount: 3, slotSize: 1024);
        using var reader = new FrameReader(name) { MaxAttempts = 4 };

        writer.WriteFrame(16, 16, Pattern(1024, 3));
        // write_seq diz N+1 mas o slot ainda tem N: o leitor não pode devolver dado inconsistente.
        writer.SetWriteSeq(writer.Seq + 1);

        Assert.False(reader.TryReadLatest(out _));
    }

    [Fact]
    public async Task FrameReader_WaitNext_ReturnsNewFrame()
    {
        RequireWindows();
        var name = UniqueName("Frames");
        using var writer = new FrameTestWriter(name, slotCount: 3, slotSize: 4096);
        using var reader = new FrameReader(name);
        writer.WriteFrame(32, 32, Pattern(4096, 1));
        Assert.True(reader.TryReadLatest(out var first));

        var pending = reader.WaitNextAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        var payload = Pattern(4096, 9);
        var seq = writer.WriteFrame(32, 32, payload);

        var next = await pending;
        Assert.Equal(seq, next.Seq);
        Assert.True(next.Seq > first.Seq);
        Assert.Equal(payload, next.Data);
    }

    [Fact]
    public async Task FrameReader_WaitNext_TimesOut()
    {
        RequireWindows();
        var name = UniqueName("Frames");
        using var writer = new FrameTestWriter(name, slotCount: 3, slotSize: 1024);
        using var reader = new FrameReader(name);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            reader.WaitNextAsync(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void FrameReader_ReopensWhenSlotSizeChanges()
    {
        RequireWindows();
        var name = UniqueName("Frames");
        const uint big = 8192;
        const uint small = 2048;
        using var writer = new FrameTestWriter(name, slotCount: 3, slotSize: big);
        using var reader = new FrameReader(name);

        writer.WriteFrame(32, 32, Pattern((int)big / 2, 1));
        Assert.True(reader.TryReadLatest(out _));
        Assert.Equal((int)big, reader.SlotSize);

        // O bridge mudou o layout (slot_size menor): o leitor tem de perceber e reabrir.
        writer.ChangeLayout(3, small);
        var payload = Pattern((int)small, 5);
        var seq = writer.WriteFrame(16, 32, payload);

        Assert.True(reader.TryReadLatest(out var frame));
        Assert.Equal(seq, frame.Seq);
        Assert.Equal(payload, frame.Data);
        Assert.Equal((int)small, reader.SlotSize);
        Assert.True(reader.ReopenCount >= 1);
    }

    // ------------------------------------------------------------------ áudio

    [Fact]
    public void AudioReader_ReadsSequentialBytes()
    {
        RequireWindows();
        var name = UniqueName("Audio");
        using var writer = new AudioTestWriter(name, sampleRate: 48_000, channels: 2, format: 1, capacity: 1024);
        using var reader = new AudioReader(name);

        Assert.True(reader.TryOpen());
        Assert.Equal(48_000, reader.SampleRate);
        Assert.Equal(2, reader.Channels);
        Assert.Equal(AudioSampleFormat.F32Le, reader.Format);
        Assert.Equal(8, reader.BlockAlign);

        var data = Pattern(64, 3);
        writer.Write(data);
        var buffer = new byte[256];
        var n = reader.Read(buffer);

        Assert.Equal(64, n);
        Assert.Equal(data, buffer[..n]);
        Assert.Equal(0, reader.Read(buffer));
    }

    [Fact]
    public void AudioReader_RoundsDownToBlock()
    {
        RequireWindows();
        var name = UniqueName("Audio");
        using var writer = new AudioTestWriter(name, 48_000, 2, 1, 1024);
        using var reader = new AudioReader(name);
        reader.TryOpen();
        writer.Write(Pattern(64, 1));

        Assert.Equal(0, reader.Read(new byte[7]));
        Assert.Equal(8, reader.Read(new byte[15]));
    }

    [Fact]
    public void AudioReader_HandlesWrapAround()
    {
        RequireWindows();
        var name = UniqueName("Audio");
        using var writer = new AudioTestWriter(name, 48_000, 2, 1, capacity: 256);
        using var reader = new AudioReader(name);
        reader.TryOpen();
        var buffer = new byte[512];

        writer.Write(Pattern(200, 1));
        Assert.Equal(200, reader.Read(buffer));

        var wrapped = Pattern(104, 2);
        writer.Write(wrapped);
        var n = reader.Read(buffer);
        Assert.Equal(104, n);
        Assert.Equal(wrapped, buffer[..n]);
        Assert.Equal(0, reader.OverrunCount);
    }

    [Fact]
    public void AudioReader_HandlesOverrun()
    {
        RequireWindows();
        var name = UniqueName("Audio");
        using var writer = new AudioTestWriter(name, 48_000, 2, 1, capacity: 256);
        using var reader = new AudioReader(name);
        reader.TryOpen();

        var all = Pattern(600, 4);
        writer.Write(all.AsSpan(0, 200));
        writer.Write(all.AsSpan(200, 200));
        writer.Write(all.AsSpan(400, 200));

        var buffer = new byte[1024];
        var n = reader.Read(buffer);

        Assert.Equal(256, n);
        Assert.Equal(all[^256..], buffer[..n]);
        Assert.Equal(1, reader.OverrunCount);
        Assert.Equal(344UL, reader.BytesDropped);
        Assert.Equal(600UL, reader.ReadPosition);
    }

    [Fact]
    public void AudioReader_StartAtOldest_ReadsExistingData()
    {
        RequireWindows();
        var name = UniqueName("Audio");
        using var writer = new AudioTestWriter(name, 48_000, 2, 1, capacity: 256);
        var data = Pattern(96, 6);
        writer.Write(data);

        using var latest = new AudioReader(name);
        Assert.Equal(0, latest.Read(new byte[256]));

        using var oldest = new AudioReader(name, startAtOldest: true);
        var buffer = new byte[256];
        var n = oldest.Read(buffer);
        Assert.Equal(96, n);
        Assert.Equal(data, buffer[..n]);
    }

    [Fact]
    public void AudioReader_ReadSamples_ConvertsS16()
    {
        RequireWindows();
        var name = UniqueName("Audio");
        using var writer = new AudioTestWriter(name, 16_000, channels: 1, format: 2, capacity: 256);
        using var reader = new AudioReader(name);
        reader.TryOpen();

        short[] samples = [0, 16384, -32768, 32767];
        writer.Write(MemoryMarshal.AsBytes(samples.AsSpan()));

        var output = new float[8];
        var n = reader.ReadSamples(output);

        Assert.Equal(4, n);
        Assert.Equal(0f, output[0]);
        Assert.Equal(0.5f, output[1]);
        Assert.Equal(-1f, output[2]);
        Assert.InRange(output[3], 0.999f, 1f);
    }

    [Fact]
    public void AudioReader_ReadSamples_F32()
    {
        RequireWindows();
        var name = UniqueName("Audio");
        using var writer = new AudioTestWriter(name, 48_000, channels: 2, format: 1, capacity: 1024);
        using var reader = new AudioReader(name);
        reader.TryOpen();

        float[] samples = [0.25f, -0.25f, 1f, -1f];
        writer.Write(MemoryMarshal.AsBytes(samples.AsSpan()));

        var output = new float[16];
        var n = reader.ReadSamples(output);

        Assert.Equal(4, n);
        Assert.Equal(samples, output[..n]);
    }

    private static byte[] Pattern(int length, int seed)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
        {
            data[i] = unchecked((byte)((i * 31) + (seed * 17)));
        }

        return data;
    }
}

/// <summary>Escritor de quadros de teste (layout de docs/CONTRACTS.md, seção 8.1).</summary>
internal sealed class FrameTestWriter : IDisposable
{
    private const uint Magic = 0x5246424D;
    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _view;
    private uint _slotCount;
    private uint _slotSize;

    public FrameTestWriter(string name, uint slotCount, uint slotSize, long? totalSize = null)
    {
        var size = totalSize ?? (64 + (slotCount * 64L) + (slotCount * (long)slotSize));
        _mmf = MemoryMappedFile.CreateNew(name, size, MemoryMappedFileAccess.ReadWrite);
        _view = _mmf.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);
        ChangeLayout(slotCount, slotSize);
    }

    public ulong Seq { get; private set; }

    public uint LatestSlot => _view.ReadUInt32(24);

    /// <summary>Reescreve o cabeçalho global (simula o bridge recriando o layout).</summary>
    public void ChangeLayout(uint slotCount, uint slotSize)
    {
        _slotCount = slotCount;
        _slotSize = slotSize;
        _view.Write(0, Magic);
        _view.Write(4, 1u);
        _view.Write(8, slotCount);
        _view.Write(12, slotSize);
        for (uint i = 0; i < slotCount; i++)
        {
            _view.Write(64 + (i * 64L), 0UL);
        }
    }

    public ulong WriteFrame(int width, int height, byte[] data, long? timestampUs = null)
    {
        if ((uint)data.Length > _slotSize)
        {
            throw new ArgumentException("quadro maior que o slot");
        }

        var slot = Seq == 0 ? 0u : (LatestSlot + 1) % _slotCount;
        var header = 64 + (slot * 64L);
        var dataOffset = 64 + (_slotCount * 64L) + (slot * (long)_slotSize);
        var next = Seq + 1;

        _view.Write(header, 0UL);
        _view.WriteArray(dataOffset, data, 0, data.Length);
        _view.Write(header + 8, timestampUs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000);
        _view.Write(header + 16, (uint)width);
        _view.Write(header + 20, (uint)height);
        _view.Write(header + 24, (uint)(width * 4));
        _view.Write(header + 28, 1u);
        _view.Write(header + 32, (uint)data.Length);
        _view.Write(header, next);
        _view.Write(24, slot);
        _view.Write(16, next);
        Seq = next;
        return next;
    }

    public void SetSlotSeq(uint slot, ulong seq) => _view.Write(64 + (slot * 64L), seq);

    public void SetWriteSeq(ulong seq) => _view.Write(16, seq);

    public void Dispose()
    {
        _view.Dispose();
        _mmf.Dispose();
    }
}

/// <summary>Escritor de áudio de teste (layout de docs/CONTRACTS.md, seção 8.2).</summary>
internal sealed class AudioTestWriter : IDisposable
{
    private const uint Magic = 0x5541424D;
    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _view;
    private readonly uint _capacity;
    private ulong _writePos;

    public AudioTestWriter(string name, uint sampleRate, ushort channels, ushort format, uint capacity)
    {
        _capacity = capacity;
        var size = 64L + capacity;
        _mmf = MemoryMappedFile.CreateNew(name, size, MemoryMappedFileAccess.ReadWrite);
        _view = _mmf.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);
        _view.Write(0, Magic);
        _view.Write(4, 1u);
        _view.Write(8, sampleRate);
        _view.Write(12, channels);
        _view.Write(14, format);
        _view.Write(16, capacity);
        _view.Write(24, 0UL);
        _view.Write(32, 0L);
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        var data = bytes.ToArray();
        var start = (long)(_writePos % _capacity);
        var first = (int)Math.Min(data.Length, _capacity - start);
        _view.WriteArray(64 + start, data, 0, first);
        if (first < data.Length)
        {
            _view.WriteArray(64, data, first, data.Length - first);
        }

        _writePos += (ulong)data.Length;
        _view.Write(32, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000);
        _view.Write(24, _writePos);
    }

    public void Dispose()
    {
        _view.Dispose();
        _mmf.Dispose();
    }
}
