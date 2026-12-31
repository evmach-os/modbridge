using Xunit;

namespace ModBridge.Esp.Tests;

/// <summary>
/// A descrição versionada (conectores/theelderscrolls5skyrimspecialedition/esp) contra o desenho do modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/README.md: form ids fixos, aliases,
/// scripts, e o <c>ModBridge.esp</c> versionado igual ao gerado. Lê o <c>Skyrim.esm</c> só se o jogo estiver instalado.
/// </summary>
public sealed class RepoEspTests
{
    private static readonly string EspDir = FindEspDir();

    private static string FindEspDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "host", "tests", "conectores", "theelderscrolls5skyrimspecialedition", "esp");
            if (File.Exists(Path.Combine(candidate, "ModBridge.esp.toml")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("conectores/theelderscrolls5skyrimspecialedition/esp não encontrado acima da pasta do teste");
    }

    private static string Desc => Path.Combine(EspDir, "ModBridge.esp.toml");

    private static string LockPath => Path.Combine(EspDir, "vanilla.lock.toml");

    private static Plugin Generated() => EspReader.Read(Program.Generate(Desc, LockPath));

    [Fact]
    public void CommittedEsp_MatchesDescription()
    {
        var expected = Program.Generate(Desc, LockPath);
        var actual = File.ReadAllBytes(Path.Combine(EspDir, "ModBridge.esp"));
        Assert.True(expected.AsSpan().SequenceEqual(actual), "ModBridge.esp desatualizado: rode `mb-esp build conectores/theelderscrolls5skyrimspecialedition/esp/ModBridge.esp.toml`");
    }

    [Theory]
    [InlineData("MB_Companion", "NPC_", 0x800)]
    [InlineData("MB_ControlQuest", "QUST", 0x801)]
    [InlineData("MB_Power", "SPEL", 0x802)]
    [InlineData("MB_PowerEffect", "MGEF", 0x803)]
    [InlineData("MB_PowerMenu", "MESG", 0x804)]
    [InlineData("MB_PkgFollow", "PACK", 0x805)]
    [InlineData("MB_PkgWait", "PACK", 0x806)]
    [InlineData("MB_PkgSandbox", "PACK", 0x807)]
    [InlineData("MB_TravelMarker", "STAT", 0x810)]
    [InlineData("MB_OrderFaction", "FACT", 0x811)]
    [InlineData("MB_AvatarTwist", "ARMO", 0x820)]
    [InlineData("MB_AvatarTwistAA", "ARMA", 0x821)]
    [InlineData("MB_AvatarSeedSan", "ARMO", 0x823)]
    [InlineData("MB_AvatarSeedSanAA", "ARMA", 0x824)]
    public void FixedFormIds_MatchDesign(string edid, string type, int localId)
    {
        var record = Generated().FindByEditorId(edid);
        Assert.NotNull(record);
        Assert.Equal(type, record.Type);
        Assert.Equal(0x0200_0000u | (uint)localId, record.FormId);
    }

    [Fact]
    public void AllOwnFormIds_InEslRange()
    {
        var plugin = Generated();
        Assert.Equal(Record.FlagLight, plugin.Header.Flags & Record.FlagLight);
        Assert.All(plugin.AllRecords(), r =>
        {
            Assert.Equal(0x02u, r.FormId >> 24);
            Assert.InRange(r.FormId & 0xFFFFFF, EspBuilder.EslFirst, EspBuilder.EslLast);
        });
    }

    [Fact]
    public void ControlQuest_AliasesAndScripts()
    {
        var quest = Generated().FindByEditorId("MB_ControlQuest")!;
        var names = quest.GetAll("ALID").Select(s => s.AsZString()).ToList();
        Assert.Equal(["Player", "Companion", "Npc1", "Npc2", "Npc3", "Npc4", "Npc5", "Npc6", "Npc7", "Npc8", "CompanionDest"], names);
        Assert.Equal(Enumerable.Range(0, 11).Select(i => (uint)i), quest.GetAll("ALST").Select(s => s.AsU32()));

        var vmad = Vmad.Decode(quest.Get("VMAD")!.Data, isQuest: true);
        Assert.Equal("MB_ControlQuest", Assert.Single(vmad.Scripts).Name);
        Assert.Equal(["MB_Companion", "MB_OrderFaction", "MB_Power"], vmad.Scripts[0].Properties.Select(p => p.Name));
        var aliasScripts = vmad.Aliases!.ToDictionary(a => a.AliasId, a => a.Scripts.Single().Name);
        Assert.Equal("MB_PlayerAlias", aliasScripts[0]);
        Assert.All(Enumerable.Range(1, 9), i => Assert.Equal("MB_SlotAlias", aliasScripts[i]));
        Assert.False(aliasScripts.ContainsKey(10)); // CompanionDest: só o destino da viagem (move_to), sem script

        // Começa com o jogo; prioridade acima do DialogueFollower (50).
        var dnam = quest.Get("DNAM")!.Data;
        Assert.Equal(1, dnam[0] & 1);
        Assert.True(dnam[2] > 50);
    }

    [Fact]
    public void Companion_TemplateEssentialFollower()
    {
        var npc = Generated().FindByEditorId("MB_Companion")!;
        var acbs = npc.Get("ACBS")!.Data;
        var flags = BitConverter.ToUInt32(acbs, 0);
        Assert.NotEqual(0u, flags & 0x2); // essencial
        Assert.Equal(1, BitConverter.ToUInt16(acbs, 16) & 1); // template: usar traços
        Assert.NotNull(npc.Get("TPLT"));
        Assert.Equal("Companheira", npc.Get("FULL")!.AsZString());
        var factions = npc.GetAll("SNAM").Select(s => s.AsU32()).ToList();
        Assert.Contains(0x0005C84Du, factions); // PotentialFollowerFaction
    }

    [Fact]
    public void Avatars_NonPlayableSkinWithAddon()
    {
        var plugin = Generated();
        foreach (var (armo, arma) in new[] { ("MB_AvatarTwist", "MB_AvatarTwistAA"), ("MB_AvatarSeedSan", "MB_AvatarSeedSanAA") })
        {
            var a = plugin.FindByEditorId(armo)!;
            var aa = plugin.FindByEditorId(arma)!;
            Assert.Equal(0x4u, a.Flags & 0x4); // não jogável
            Assert.Equal(aa.FormId, a.Get("MODL")!.AsU32());
            // Slots 30, 31, 32, 33 e 37 → bits 0, 1, 2, 3 e 7.
            Assert.Equal(0x8Fu, a.Get("BOD2")!.AsU32());
            Assert.Equal(0x8Fu, aa.Get("BOD2")!.AsU32());
            Assert.EndsWith(".nif", aa.Get("MOD3")!.AsZString());
            Assert.True(aa.GetAll("MODL").Count() >= 8); // raças adicionais
        }
    }

    [Fact]
    public void PowerMenu_ButtonsInPowerMenuOrder()
    {
        var mesg = Generated().FindByEditorId("MB_PowerMenu")!;
        Assert.Equal(["Ligar", "Desligar", "Dispensar a companheira", "Cancelar"], mesg.GetAll("ITXT").Select(s => s.AsZString()));
    }

    [Fact]
    public void VanillaLock_MatchesInstalledGame()
    {
        var data = Environment.GetEnvironmentVariable("SKYRIM_DATA")
            ?? @"C:\Program Files (x86)\Steam\steamapps\common\Skyrim Special Edition\Data";
        if (!File.Exists(Path.Combine(data, "Skyrim.esm")))
        {
            Assert.Skip("Skyrim SE não instalado (defina SKYRIM_DATA)");
        }

        var doc = Toml.Parse(File.ReadAllText(Desc));
        var fresh = FormLock.Resolve(
            EspBuilder.CollectVanillaReferences(doc),
            new[] { "Skyrim.esm", "Update.esm" }.Select(m => Path.Combine(data, m)));
        Assert.Equal(FormLock.Load(LockPath).Forms, fresh.Forms);
    }
}
