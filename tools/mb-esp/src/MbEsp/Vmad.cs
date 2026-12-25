namespace ModBridge.Esp;

/// <summary>
/// <c>VMAD</c> (scripts Papyrus anexados a um registro), versão 5, formato de objeto 2. Cobre o que o ModBridge usa:
/// scripts com propriedades (objeto, texto, int, float, bool) e, na quest, os scripts dos aliases (sem fragmentos).
/// </summary>
public sealed class Vmad
{
    public const short Version = 5;
    public const short ObjectFormat = 2;

    public List<VmadScript> Scripts { get; } = [];

    /// <summary>Só em QUST: scripts por alias (id do alias → scripts).</summary>
    public List<VmadAlias>? Aliases { get; set; }

    /// <summary>Só na leitura: arquivo e número de fragmentos de quest (o gravador não gera fragmentos).</summary>
    public string? FragmentFile { get; private set; }

    public int FragmentCount { get; private set; }

    public byte[] Encode()
    {
        var w = new BinWriter();
        w.I16(Version).I16(ObjectFormat);
        WriteScripts(w, Scripts);
        if (Aliases is not null)
        {
            // Fragmentos de quest: versão 2, nenhum fragmento, nome do arquivo de fragmentos vazio.
            w.U8(2).U16(0).WString(string.Empty);
            w.U16((ushort)Aliases.Count);
            foreach (var alias in Aliases)
            {
                WriteObject(w, new VmadObject(alias.QuestFormId, (short)alias.AliasId));
                w.I16(Version).I16(ObjectFormat);
                WriteScripts(w, alias.Scripts);
            }
        }

        return w.ToArray();
    }

    private static void WriteScripts(BinWriter w, List<VmadScript> scripts)
    {
        w.U16((ushort)scripts.Count);
        foreach (var s in scripts)
        {
            w.WString(s.Name).U8(0).U16((ushort)s.Properties.Count);
            foreach (var p in s.Properties)
            {
                w.WString(p.Name).U8((byte)p.Type).U8(1);
                switch (p.Type)
                {
                    case VmadType.Object:
                        WriteObject(w, (VmadObject)p.Value);
                        break;
                    case VmadType.String:
                        w.WString((string)p.Value);
                        break;
                    case VmadType.Int:
                        w.I32((int)p.Value);
                        break;
                    case VmadType.Float:
                        w.F32((float)p.Value);
                        break;
                    case VmadType.Bool:
                        w.U8((bool)p.Value ? (byte)1 : (byte)0);
                        break;
                    default:
                        throw new InvalidDataException($"tipo de propriedade VMAD não suportado: {p.Type}");
                }
            }
        }
    }

    private static void WriteObject(BinWriter w, VmadObject o) => w.U16(0).I16(o.AliasId).U32(o.FormId);

    /// <summary>Decodifica um VMAD (para os testes e o <c>dump</c>). <paramref name="isQuest"/> lê os aliases.</summary>
    public static Vmad Decode(byte[] data, bool isQuest)
    {
        var r = new BinaryReader(new MemoryStream(data), Sig.Text);
        var version = r.ReadInt16();
        var format = r.ReadInt16();
        if (version < 4 || format != 2)
        {
            throw new InvalidDataException($"VMAD versão {version}/formato {format} não suportado");
        }

        var vmad = new Vmad();
        vmad.Scripts.AddRange(ReadScripts(r));
        if (isQuest && r.BaseStream.Position < r.BaseStream.Length)
        {
            r.ReadByte();
            var fragments = r.ReadUInt16();
            vmad.FragmentFile = ReadWString(r);
            for (var i = 0; i < fragments; i++)
            {
                // índice do estágio, desconhecido, entrada do diário, desconhecido, script, função.
                r.ReadUInt16();
                r.ReadInt16();
                r.ReadInt32();
                r.ReadByte();
                ReadWString(r);
                ReadWString(r);
            }

            vmad.FragmentCount = fragments;

            var count = r.ReadUInt16();
            vmad.Aliases = [];
            for (var i = 0; i < count; i++)
            {
                var obj = ReadObject(r);
                r.ReadInt16();
                r.ReadInt16();
                var alias = new VmadAlias(obj.FormId, obj.AliasId);
                alias.Scripts.AddRange(ReadScripts(r));
                vmad.Aliases.Add(alias);
            }
        }

        if (r.BaseStream.Position != r.BaseStream.Length)
        {
            throw new InvalidDataException($"VMAD com {r.BaseStream.Length - r.BaseStream.Position} bytes sobrando");
        }

        return vmad;
    }

    private static List<VmadScript> ReadScripts(BinaryReader r)
    {
        var list = new List<VmadScript>();
        var count = r.ReadUInt16();
        for (var i = 0; i < count; i++)
        {
            var script = new VmadScript(ReadWString(r));
            r.ReadByte();
            var props = r.ReadUInt16();
            for (var j = 0; j < props; j++)
            {
                var name = ReadWString(r);
                var type = (VmadType)r.ReadByte();
                r.ReadByte();
                object value = type switch
                {
                    VmadType.Object => ReadObject(r),
                    VmadType.String => ReadWString(r),
                    VmadType.Int => r.ReadInt32(),
                    VmadType.Float => r.ReadSingle(),
                    VmadType.Bool => r.ReadByte() != 0,
                    VmadType.ObjectArray => Enumerable.Range(0, r.ReadInt32()).Select(_ => ReadObject(r)).ToArray(),
                    VmadType.StringArray => Enumerable.Range(0, r.ReadInt32()).Select(_ => ReadWString(r)).ToArray(),
                    VmadType.IntArray => Enumerable.Range(0, r.ReadInt32()).Select(_ => r.ReadInt32()).ToArray(),
                    VmadType.FloatArray => Enumerable.Range(0, r.ReadInt32()).Select(_ => r.ReadSingle()).ToArray(),
                    VmadType.BoolArray => Enumerable.Range(0, r.ReadInt32()).Select(_ => r.ReadByte() != 0).ToArray(),
                    _ => throw new InvalidDataException($"tipo de propriedade VMAD desconhecido: {(int)type}"),
                };
                script.Properties.Add(new VmadProperty(name, type, value));
            }

            list.Add(script);
        }

        return list;
    }

    private static VmadObject ReadObject(BinaryReader r)
    {
        r.ReadUInt16();
        var alias = r.ReadInt16();
        var formId = r.ReadUInt32();
        return new VmadObject(formId, alias);
    }

    private static string ReadWString(BinaryReader r)
    {
        var len = r.ReadUInt16();
        return Sig.Text.GetString(r.ReadBytes(len));
    }
}

public enum VmadType : byte
{
    Object = 1,
    String = 2,
    Int = 3,
    Float = 4,
    Bool = 5,
    ObjectArray = 11,
    StringArray = 12,
    IntArray = 13,
    FloatArray = 14,
    BoolArray = 15,
}

/// <summary>Objeto do VMAD: form id e, se apontar para um alias da quest, o id do alias (senão -1).</summary>
public sealed record VmadObject(uint FormId, short AliasId = -1);

public sealed record VmadProperty(string Name, VmadType Type, object Value);

public sealed class VmadScript(string name)
{
    public string Name { get; } = name;

    public List<VmadProperty> Properties { get; } = [];
}

public sealed class VmadAlias(uint questFormId, int aliasId)
{
    public uint QuestFormId { get; } = questFormId;

    public int AliasId { get; } = aliasId;

    public List<VmadScript> Scripts { get; } = [];
}
