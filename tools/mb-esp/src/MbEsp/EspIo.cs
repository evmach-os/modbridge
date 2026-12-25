using System.IO.Compression;

namespace ModBridge.Esp;

/// <summary>
/// Gravador de plugin. Determinístico: nada de data/hora, os carimbos de controle de versão ficam como estão no modelo
/// (o <see cref="EspBuilder"/> usa 0) e a ordem é a do modelo. Não comprime registros.
/// </summary>
public static class EspWriter
{
    public static byte[] Write(Plugin plugin)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Sig.Text, leaveOpen: true))
        {
            WriteRecord(w, plugin.Header);
            foreach (var group in plugin.Groups)
            {
                WriteGroup(w, group);
            }
        }

        return ms.ToArray();
    }

    private static void WriteGroup(BinaryWriter w, Group group)
    {
        using var body = new MemoryStream();
        using (var bw = new BinaryWriter(body, Sig.Text, leaveOpen: true))
        {
            foreach (var child in group.Children)
            {
                switch (child)
                {
                    case Record r:
                        WriteRecord(bw, r);
                        break;
                    case Group g:
                        WriteGroup(bw, g);
                        break;
                }
            }
        }

        w.Write(Sig.FromString("GRUP"));
        w.Write((uint)(body.Length + 24));
        w.Write(group.Label);
        w.Write(group.GroupType);
        w.Write(group.Stamp);
        w.Write(group.Unknown);
        w.Write(body.ToArray());
    }

    private static void WriteRecord(BinaryWriter w, Record record)
    {
        if ((record.Flags & Record.FlagCompressed) != 0)
        {
            throw new InvalidDataException($"{record}: o gravador não comprime registros");
        }

        var data = EncodeSubrecords(record.Subrecords);
        w.Write(Sig.FromString(record.Type));
        w.Write((uint)data.Length);
        w.Write(record.Flags);
        w.Write(record.FormId);
        w.Write(record.VersionControl);
        w.Write(record.FormVersion);
        w.Write(record.Unknown);
        w.Write(data);
    }

    /// <summary>Subregistros em sequência; acima de 65535 bytes usa o <c>XXXX</c> (tamanho real em u32).</summary>
    public static byte[] EncodeSubrecords(IEnumerable<Subrecord> subrecords)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Sig.Text);
        foreach (var s in subrecords)
        {
            if (s.Data.Length > ushort.MaxValue)
            {
                w.Write(Sig.FromString("XXXX"));
                w.Write((ushort)4);
                w.Write((uint)s.Data.Length);
                w.Write(Sig.FromString(s.Type));
                w.Write((ushort)0);
            }
            else
            {
                w.Write(Sig.FromString(s.Type));
                w.Write((ushort)s.Data.Length);
            }

            w.Write(s.Data);
        }

        w.Flush();
        return ms.ToArray();
    }
}

/// <summary>
/// Leitor de ESM/ESP do Skyrim SE (só leitura). Lê o arquivo todo; registros comprimidos são descomprimidos (zlib).
/// Com <c>types</c>, só os grupos de topo desses tipos são decodificados (com <c>skipGroups</c>, todos menos esses) (o <c>Skyrim.esm</c> tem ~250 MB, a maior
/// parte células e mundo).
/// </summary>
public static class EspReader
{
    public static Plugin Read(string path, IReadOnlySet<string>? types = null, IEnumerable<string>? skipGroups = null) =>
        Read(File.ReadAllBytes(path), types, skipGroups);

    public static Plugin Read(byte[] bytes, IReadOnlySet<string>? types = null, IEnumerable<string>? skipGroups = null)
    {
        var pos = 0;
        var header = ReadRecord(bytes, ref pos);
        if (header.Type != "TES4")
        {
            throw new InvalidDataException($"não é um plugin TES4 (começa com {header.Type})");
        }

        var skip = new HashSet<string>(skipGroups ?? []);
        var plugin = new Plugin { Header = header };
        while (pos < bytes.Length)
        {
            var sig = Sig.ToString(BitConverter.ToUInt32(bytes, pos));
            if (sig != "GRUP")
            {
                throw new InvalidDataException($"esperado GRUP no topo em 0x{pos:X}, achado {sig}");
            }

            var size = (int)BitConverter.ToUInt32(bytes, pos + 4);
            var label = Sig.ToString(BitConverter.ToUInt32(bytes, pos + 8));
            if ((types is not null && !types.Contains(label)) || skip.Contains(label))
            {
                pos += size;
                continue;
            }

            plugin.Groups.Add(ReadGroup(bytes, ref pos));
        }

        return plugin;
    }

    private static Group ReadGroup(byte[] b, ref int pos)
    {
        var start = pos;
        var size = (int)BitConverter.ToUInt32(b, pos + 4);
        var group = new Group
        {
            Label = BitConverter.ToUInt32(b, pos + 8),
            GroupType = BitConverter.ToInt32(b, pos + 12),
            Stamp = BitConverter.ToUInt32(b, pos + 16),
            Unknown = BitConverter.ToUInt32(b, pos + 20),
        };
        pos += 24;
        var end = start + size;
        while (pos < end)
        {
            var sig = Sig.ToString(BitConverter.ToUInt32(b, pos));
            group.Children.Add(sig == "GRUP" ? ReadGroup(b, ref pos) : ReadRecord(b, ref pos));
        }

        if (pos != end)
        {
            throw new InvalidDataException($"grupo em 0x{start:X} passou do tamanho declarado");
        }

        return group;
    }

    private static Record ReadRecord(byte[] b, ref int pos)
    {
        var type = Sig.ToString(BitConverter.ToUInt32(b, pos));
        var dataSize = (int)BitConverter.ToUInt32(b, pos + 4);
        var record = new Record
        {
            Type = type,
            Flags = BitConverter.ToUInt32(b, pos + 8),
            FormId = BitConverter.ToUInt32(b, pos + 12),
            VersionControl = BitConverter.ToUInt32(b, pos + 16),
            FormVersion = BitConverter.ToUInt16(b, pos + 20),
            Unknown = BitConverter.ToUInt16(b, pos + 22),
        };
        pos += 24;
        var data = new ReadOnlySpan<byte>(b, pos, dataSize);
        pos += dataSize;

        byte[] raw;
        if ((record.Flags & Record.FlagCompressed) != 0)
        {
            var decompressedSize = (int)BitConverter.ToUInt32(data);
            raw = new byte[decompressedSize];
            using var z = new ZLibStream(new MemoryStream(data[4..].ToArray()), CompressionMode.Decompress);
            z.ReadExactly(raw);
        }
        else
        {
            raw = data.ToArray();
        }

        record.Subrecords.AddRange(DecodeSubrecords(raw));
        return record;
    }

    public static IEnumerable<Subrecord> DecodeSubrecords(byte[] raw)
    {
        var list = new List<Subrecord>();
        var p = 0;
        uint? bigSize = null;
        while (p < raw.Length)
        {
            var type = Sig.ToString(BitConverter.ToUInt32(raw, p));
            int size = BitConverter.ToUInt16(raw, p + 4);
            p += 6;
            if (type == "XXXX")
            {
                bigSize = BitConverter.ToUInt32(raw, p);
                p += size;
                continue;
            }

            if (bigSize is { } big)
            {
                size = (int)big;
                bigSize = null;
            }

            list.Add(new Subrecord(type, raw[p..(p + size)]));
            p += size;
        }

        return list;
    }
}
