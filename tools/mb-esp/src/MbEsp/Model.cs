using System.Text;

namespace ModBridge.Esp;

/// <summary>
/// Modelo binário de um plugin do Skyrim SE (formato TES4, ver UESP "Mod File Format"): cabeçalho <c>TES4</c>,
/// grupos de topo (<c>GRUP</c>) e registros com subregistros. O gravador e o leitor trabalham sobre este modelo; o
/// conhecimento de cada tipo de registro (NPC_, QUST...) fica no <see cref="EspBuilder"/>.
/// </summary>
public sealed class Plugin
{
    /// <summary>Registro <c>TES4</c> (cabeçalho do arquivo).</summary>
    public required Record Header { get; init; }

    /// <summary>Grupos de topo, na ordem do arquivo.</summary>
    public List<Group> Groups { get; } = [];

    /// <summary>Masters, na ordem do <c>MAST</c> (o índice no byte alto do form id).</summary>
    public IReadOnlyList<string> Masters =>
        Header.Subrecords.Where(s => s.Type == "MAST").Select(s => s.AsZString()).ToList();

    /// <summary>Todos os registros (exceto o <c>TES4</c>), em profundidade.</summary>
    public IEnumerable<Record> AllRecords() => Groups.SelectMany(g => g.AllRecords());

    /// <summary>Procura um registro pelo EditorID (<c>EDID</c>).</summary>
    public Record? FindByEditorId(string editorId) =>
        AllRecords().FirstOrDefault(r => string.Equals(r.EditorId, editorId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Procura um registro pelo form id completo (com o índice do master).</summary>
    public Record? FindByFormId(uint formId) => AllRecords().FirstOrDefault(r => r.FormId == formId);
}

/// <summary>Grupo (<c>GRUP</c>). Nos grupos de topo, o rótulo é o tipo dos registros.</summary>
public sealed class Group
{
    public required uint Label { get; init; }

    /// <summary>0 = topo (rótulo = tipo); os outros tipos (células, mundo, diálogo) só aparecem na leitura.</summary>
    public int GroupType { get; init; }

    public uint Stamp { get; init; }

    public uint Unknown { get; init; }

    /// <summary>Filhos: <see cref="Record"/> ou <see cref="Group"/>.</summary>
    public List<object> Children { get; } = [];

    /// <summary>Rótulo como texto (para grupos de topo).</summary>
    public string LabelType => Sig.ToString(Label);

    public IEnumerable<Record> AllRecords()
    {
        foreach (var child in Children)
        {
            if (child is Record r)
            {
                yield return r;
            }
            else if (child is Group g)
            {
                foreach (var inner in g.AllRecords())
                {
                    yield return inner;
                }
            }
        }
    }
}

/// <summary>Registro: cabeçalho de 24 bytes + subregistros.</summary>
public sealed class Record
{
    /// <summary>Flag de registro comprimido (zlib).</summary>
    public const uint FlagCompressed = 0x0004_0000;

    /// <summary>Flag ESL ("light master") no <c>TES4</c>.</summary>
    public const uint FlagLight = 0x0000_0200;

    /// <summary>Flag "is marker" (STAT/marcadores).</summary>
    public const uint FlagMarker = 0x0080_0000;

    public required string Type { get; init; }

    public uint Flags { get; set; }

    public uint FormId { get; set; }

    /// <summary>Carimbo de controle de versão (timestamp + id do usuário). O gravador usa 0 (determinístico).</summary>
    public uint VersionControl { get; set; }

    /// <summary>Versão do formulário: 44 no Skyrim SE.</summary>
    public ushort FormVersion { get; set; } = 44;

    public ushort Unknown { get; set; }

    public List<Subrecord> Subrecords { get; } = [];

    /// <summary>EditorID (<c>EDID</c>), se houver.</summary>
    public string? EditorId => Get("EDID")?.AsZString();

    /// <summary>Primeiro subregistro do tipo.</summary>
    public Subrecord? Get(string type) => Subrecords.FirstOrDefault(s => s.Type == type);

    /// <summary>Todos os subregistros do tipo, na ordem.</summary>
    public IEnumerable<Subrecord> GetAll(string type) => Subrecords.Where(s => s.Type == type);

    public Record Add(string type, byte[] data)
    {
        Subrecords.Add(new Subrecord(type, data));
        return this;
    }

    public Record Add(string type, Action<BinWriter> write)
    {
        var w = new BinWriter();
        write(w);
        return Add(type, w.ToArray());
    }

    public Record AddZString(string type, string value) => Add(type, w => w.ZString(value));

    public Record AddFormId(string type, uint formId) => Add(type, w => w.U32(formId));

    public override string ToString() => $"{Type} {FormId:X8} {EditorId}";
}

/// <summary>Subregistro: tipo de 4 letras + dados.</summary>
public sealed record Subrecord(string Type, byte[] Data)
{
    /// <summary>Texto terminado em zero (Windows-1252/Latin-1 nos plugins não localizados).</summary>
    public string AsZString()
    {
        var end = Array.IndexOf(Data, (byte)0);
        return Sig.Text.GetString(Data, 0, end < 0 ? Data.Length : end);
    }

    public uint AsU32(int offset = 0) => BitConverter.ToUInt32(Data, offset);

    public override string ToString() => $"{Type} ({Data.Length} bytes)";
}

/// <summary>Assinaturas de 4 letras e a codificação de texto dos plugins.</summary>
public static class Sig
{
    /// <summary>
    /// Codificação dos textos de um plugin não localizado. O jogo usa Windows-1252; o Latin-1 coincide nas letras
    /// acentuadas do português (só difere em 0x80–0x9F, que o gravador recusa).
    /// </summary>
    public static readonly Encoding Text = Encoding.Latin1;

    public static uint FromString(string sig)
    {
        if (sig.Length != 4)
        {
            throw new ArgumentException($"assinatura deve ter 4 letras: '{sig}'");
        }

        return (uint)(sig[0] | sig[1] << 8 | sig[2] << 16 | sig[3] << 24);
    }

    public static string ToString(uint sig) =>
        new([(char)(sig & 0xFF), (char)(sig >> 8 & 0xFF), (char)(sig >> 16 & 0xFF), (char)(sig >> 24 & 0xFF)]);
}

/// <summary>Gravador little-endian simples (subregistros).</summary>
public sealed class BinWriter
{
    private readonly MemoryStream _ms = new();
    private readonly BinaryWriter _w;

    public BinWriter()
    {
        _w = new BinaryWriter(_ms, Sig.Text, leaveOpen: true);
    }

    public long Length => _ms.Length;

    public BinWriter U8(byte v) { _w.Write(v); return this; }
    public BinWriter I8(sbyte v) { _w.Write(v); return this; }
    public BinWriter U16(ushort v) { _w.Write(v); return this; }
    public BinWriter I16(short v) { _w.Write(v); return this; }
    public BinWriter U32(uint v) { _w.Write(v); return this; }
    public BinWriter I32(int v) { _w.Write(v); return this; }
    public BinWriter U64(ulong v) { _w.Write(v); return this; }
    public BinWriter F32(float v) { _w.Write(v); return this; }
    public BinWriter Bytes(byte[] v) { _w.Write(v); return this; }
    public BinWriter Zeros(int count) { _w.Write(new byte[count]); return this; }

    /// <summary>Texto + terminador zero.</summary>
    public BinWriter ZString(string value)
    {
        _w.Write(EncodeText(value));
        _w.Write((byte)0);
        return this;
    }

    /// <summary>Texto com tamanho u16 na frente (VMAD), sem terminador.</summary>
    public BinWriter WString(string value)
    {
        var bytes = EncodeText(value);
        if (bytes.Length > ushort.MaxValue)
        {
            throw new InvalidDataException("texto longo demais para wstring");
        }

        _w.Write((ushort)bytes.Length);
        _w.Write(bytes);
        return this;
    }

    public byte[] ToArray()
    {
        _w.Flush();
        return _ms.ToArray();
    }

    /// <summary>Codifica e recusa o que o Windows-1252 do jogo mostraria diferente.</summary>
    public static byte[] EncodeText(string value)
    {
        foreach (var ch in value)
        {
            if (ch > 0xFF || ch is >= '\u0080' and <= '\u009F')
            {
                throw new InvalidDataException($"caractere fora do Windows-1252/Latin-1 em \"{value}\": U+{(int)ch:X4}");
            }
        }

        return Sig.Text.GetBytes(value);
    }
}
