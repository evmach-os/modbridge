using Xunit;

namespace ModBridge.Esp.Tests;

/// <summary>Testes do gerador do <c>ModBridge.esp</c>: escrita/leitura, form ids fixos, ESL, VMAD e a descrição do repositório.</summary>
public sealed class EspTests
{
    private const string Minimal = """
        [plugin]
        author = "teste"
        masters = ["Skyrim.esm", "Update.esm"]

        [[faction]]
        id = 0x811
        edid = "T_Faction"
        flags = ["hidden"]
        ranks = [0, 1]

        [[quest]]
        id = 0x801
        edid = "T_Quest"
        flags = ["start_game_enabled"]
        priority = 70
        script = "T_QuestScript"
        properties = { Fac = { form = "T_Faction" }, Count = { int = 3 }, Rate = { float = 0.5 }, On = { bool = true }, Name = { string = "olá" }, Slot = { alias = 1 } }

        [[quest.alias]]
        id = 0
        name = "Player"
        forced = "Skyrim.esm|0x000014"
        script = "T_PlayerAlias"

        [[quest.alias]]
        id = 1
        name = "Slot"
        flags = ["optional"]
        packages = ["Sandbox"]
        """;

    private static FormLock Lock(params (string Edid, string Form)[] forms)
    {
        var fl = new FormLock();
        foreach (var (edid, form) in forms)
        {
            fl.Forms[edid] = LockedForm.Parse(form);
        }

        return fl;
    }

    private static Plugin BuildMinimal() =>
        EspBuilder.Build(Toml.Parse(Minimal), Lock(("Sandbox", "Skyrim.esm|0x01C254|PACK")));

    [Fact]
    public void Header_IsEslWithMastersAndVersion()
    {
        var bytes = EspWriter.Write(BuildMinimal());
        var plugin = EspReader.Read(bytes);

        Assert.Equal("TES4", plugin.Header.Type);
        Assert.Equal(Record.FlagLight, plugin.Header.Flags & Record.FlagLight);
        var hedr = plugin.Header.Get("HEDR")!.Data;
        Assert.Equal(1.71f, BitConverter.ToSingle(hedr, 0));
        // 2 registros + 2 grupos; próximo id livre depois do maior (0x811).
        Assert.Equal(4, BitConverter.ToInt32(hedr, 4));
        Assert.Equal(0x812u, BitConverter.ToUInt32(hedr, 8));
        Assert.Equal(["Skyrim.esm", "Update.esm"], plugin.Masters);
    }

    [Fact]
    public void FormIds_UseOwnMasterIndexAndFixedIds()
    {
        var plugin = EspReader.Read(EspWriter.Write(BuildMinimal()));

        Assert.Equal(0x02000801u, plugin.FindByEditorId("T_Quest")!.FormId);
        Assert.Equal(0x02000811u, plugin.FindByEditorId("T_Faction")!.FormId);
        // Grupos na ordem do jogo: FACT antes de QUST.
        Assert.Equal(["FACT", "QUST"], plugin.Groups.Select(g => g.LabelType));
        // Referência vanilla resolvida pela trava; literal do jogador.
        var quest = plugin.FindByEditorId("T_Quest")!;
        Assert.Equal(0x0001C254u, quest.GetAll("ALPC").Single().AsU32());
        Assert.Equal(0x14u, quest.Get("ALFR")!.AsU32());
    }

    [Fact]
    public void Writer_IsDeterministicAndRoundTrips()
    {
        var a = EspWriter.Write(BuildMinimal());
        var b = EspWriter.Write(BuildMinimal());
        Assert.Equal(a, b);

        // Ler e gravar de novo dá os mesmos bytes.
        Assert.Equal(a, EspWriter.Write(EspReader.Read(a)));
    }

    [Fact]
    public void Vmad_QuestScriptsAndAliasScripts()
    {
        var quest = EspReader.Read(EspWriter.Write(BuildMinimal())).FindByEditorId("T_Quest")!;
        var vmad = Vmad.Decode(quest.Get("VMAD")!.Data, isQuest: true);

        var script = Assert.Single(vmad.Scripts);
        Assert.Equal("T_QuestScript", script.Name);
        var props = script.Properties.ToDictionary(p => p.Name);
        Assert.Equal(new VmadObject(0x02000811u), props["Fac"].Value);
        Assert.Equal(3, props["Count"].Value);
        Assert.Equal(0.5f, props["Rate"].Value);
        Assert.Equal(true, props["On"].Value);
        Assert.Equal("olá", props["Name"].Value);
        Assert.Equal(new VmadObject(0x02000801u, 1), props["Slot"].Value);

        var alias = Assert.Single(vmad.Aliases!);
        Assert.Equal(0, alias.AliasId);
        Assert.Equal(0x02000801u, alias.QuestFormId);
        Assert.Equal("T_PlayerAlias", Assert.Single(alias.Scripts).Name);
        Assert.Equal(0, vmad.FragmentCount);
    }

    [Fact]
    public void Vmad_EncodeDecodeRoundTrip()
    {
        var vmad = new Vmad();
        var s = new VmadScript("X");
        s.Properties.Add(new VmadProperty("A", VmadType.Object, new VmadObject(0x02000800u)));
        vmad.Scripts.Add(s);
        var bytes = vmad.Encode();

        var back = Vmad.Decode(bytes, isQuest: false);
        Assert.Equal(bytes, back.Encode());
    }

    [Fact]
    public void BigSubrecord_UsesXxxx()
    {
        var r = new Record { Type = "STAT", FormId = 0x02000810 };
        r.Add("MODL", new byte[70_000]);
        var raw = EspWriter.EncodeSubrecords(r.Subrecords);
        var back = EspReader.DecodeSubrecords(raw).Single();
        Assert.Equal("MODL", back.Type);
        Assert.Equal(70_000, back.Data.Length);
    }

    [Fact]
    public void Errors_OutOfEslRangeAndUnknownVanilla()
    {
        var outOfRange = Minimal.Replace("id = 0x811", "id = 0x1000");
        Assert.Throws<InvalidDataException>(() => EspBuilder.Build(Toml.Parse(outOfRange), Lock(("Sandbox", "Skyrim.esm|0x01C254|PACK"))));

        var ex = Assert.Throws<InvalidDataException>(() => EspBuilder.Build(Toml.Parse(Minimal), new FormLock()));
        Assert.Contains("Sandbox", ex.Message);

        var wrongType = Lock(("Sandbox", "Skyrim.esm|0x01C254|NPC_"));
        Assert.Throws<InvalidDataException>(() => EspBuilder.Build(Toml.Parse(Minimal), wrongType));
    }

    [Fact]
    public void CollectVanillaReferences_ListsLockNames()
    {
        var refs = EspBuilder.CollectVanillaReferences(Toml.Parse(Minimal));
        Assert.Equal(["Sandbox"], refs);
    }

    [Fact]
    public void Text_RejectsCharactersOutsideWindows1252()
    {
        Assert.Throws<InvalidDataException>(() => new BinWriter().ZString("ok \u20AC"));
        Assert.Equal([0x6F, 0xE1, 0x00], new BinWriter().ZString("oá").ToArray());
    }
}
