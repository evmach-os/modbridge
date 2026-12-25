using System.Text.Json;
using ModBridge.Authoring.Avatars;
using ModBridge.Esp;
using ModBridge.Installers;
using Xunit;

namespace ModBridge.Authoring.Tests;

/// <summary>Avatares do usuário no ModBridge.esp e na pasta do jogo (falsa: nada toca a instalação real).</summary>
public sealed class AvatarStoreTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("mb-avatares-").FullName;
    private readonly AvatarStore _store;
    private readonly string _game;
    private bool _running;

    public AvatarStoreTests()
    {
        _store = new AvatarStore(Path.Combine(_base, "dados"));
        _game = Path.Combine(_base, "Steam", "steamapps", "common", "Skyrim Special Edition");
    }

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private UserAvatar Save(string name, string sex = "female", bool physics = false, bool free = true)
    {
        var built = Path.Combine(_base, "saida-" + Guid.NewGuid().ToString("N"));
        Write(Path.Combine(built, "meshes", "modbridge", "avatar", name, name + ".nif"), "nif " + name);
        Write(Path.Combine(built, "textures", "modbridge", "avatar", name, "skin.dds"), "dds");
        if (physics)
        {
            Write(Path.Combine(built, "meshes", "modbridge", "avatar", name, name + ".physics.json"), "{\"fisica\":1}");
        }

        Write(Path.Combine(built, "mb-avatar", name + ".json"), JsonSerializer.Serialize(new
        {
            slots = new[] { 30, 31, 32, 33, 37 },
            modelo_meta = new { authors = new[] { "Fulana" }, copyrightInformation = "CC0", licenseUrl = "https://exemplo", allowRedistribution = free },
        }));
        return _store.Save(name, sex, built);
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string? Text(ModBridge.Esp.Record record, string type) => record.Get(type)?.AsZString();

    [Fact]
    public void Esp_without_user_avatars_is_the_one_in_the_package()
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "games", "skyrim", "esp", "ModBridge.esp")))
        {
            repo = repo.Parent;
        }

        Assert.Equal(File.ReadAllBytes(Path.Combine(repo!.FullName, "games", "skyrim", "esp", "ModBridge.esp")), AvatarStore.BuildEsp([]));
    }

    [Fact]
    public void User_avatars_enter_the_appearance_list_without_renumbering_anything()
    {
        var before = EspReader.Read(AvatarStore.BuildEsp([])).AllRecords().ToDictionary(r => r.EditorId!, r => r.FormId);

        var ana = Save("ana");
        var beto = Save("beto", "male");

        Assert.Equal((0x840u, 0x843u), (ana.FormId, beto.FormId));
        var esp = EspReader.Read(File.ReadAllBytes(_store.EspFile));
        var after = esp.AllRecords().ToDictionary(r => r.EditorId!, r => r.FormId);
        Assert.All(before, r => Assert.Equal(r.Value, after[r.Key]));
        Assert.Equal(before.Count + 4, after.Count);
        // Abaixo de 0x840 é tudo do pacote (inclusive a base masculina, 0x830).
        Assert.All(after.Where(r => !before.ContainsKey(r.Key)), r => Assert.True((r.Value & 0xFFF) >= AvatarStore.FirstUserId));
        // A lista do plugin: todo ARMO com o nome "Avatar <nome>".
        var names = esp.AllRecords().Where(r => r.Type == "ARMO").Select(r => Text(r, "FULL")).ToList();
        Assert.Contains("Avatar ana", names);
        Assert.Contains("Avatar beto", names);
        Assert.Contains("Avatar lucy", names);

        var female = esp.FindByEditorId("MB_UserAvatar_anaAA")!;
        Assert.Equal(@"modbridge\avatar\ana\ana.nif", Text(female, "MOD2"));
        Assert.Equal(@"modbridge\avatar\ana\ana.nif", Text(female, "MOD3"));
        var male = esp.FindByEditorId("MB_UserAvatar_betoAA")!;
        Assert.Equal(@"modbridge\avatar\beto\beto.nif", Text(male, "MOD2"));
        Assert.Null(Text(male, "MOD3"));
    }

    [Fact]
    public void Ids_survive_a_new_send_and_are_never_reused()
    {
        Save("ana");
        Save("beto");
        Assert.Equal(0x840u, Save("ana").FormId);
        _store.Remove("ana");
        Assert.Equal(0x846u, Save("caio").FormId);
        Assert.Equal(0x849u, Save("ana").FormId);
        Assert.Equal(["ana", "beto", "caio"], _store.List().Select(a => a.Name));
    }

    [Fact]
    public void Physics_next_to_the_nif_is_kept_until_a_new_one_comes()
    {
        var physics = Path.Combine(_store.DataRoot, "meshes", "modbridge", "avatar", "ana", "ana.physics.json");
        Save("ana", physics: true);
        File.WriteAllText(physics, "ajustado à mão");
        Save("ana");
        Assert.Equal("ajustado à mão", File.ReadAllText(physics));
        Save("ana", physics: true);
        Assert.Equal("{\"fisica\":1}", File.ReadAllText(physics));
    }

    [Theory]
    [InlineData("Ana Júlia", "ana_julia")]
    [InlineData("  ..\\..\\x ", "x")]
    public void Name_is_made_safe(string text, string expected) => Assert.Equal(expected, AvatarStore.CheckName(text));

    [Theory]
    [InlineData("Lucy")]
    [InlineData("Lucy Traje")]
    [InlineData("default")]
    [InlineData("///")]
    public void Bundled_and_empty_names_are_refused(string text) => Assert.Throws<AuthoringException>(() => AvatarStore.CheckName(text));

    [Fact]
    public async Task Install_waits_for_the_game_to_close_and_uninstall_gives_everything_back()
    {
        var installer = NewInstaller();
        Save("ana", physics: true, free: false);
        Assert.Contains("NÃO distribua", File.ReadAllText(Path.Combine(_store.DataRoot, "meshes", "modbridge", "avatar", "ana", "CREDITOS.txt")), StringComparison.Ordinal);

        Assert.False((await installer.InstallAvatarsAsync(_store.DataRoot, _store.EspFile, ct: Ct)).Success); // sem o mod
        var target = Assert.Single(installer.Detect().Targets);
        Assert.True((await installer.InstallAsync(target, Path.Combine(_base, "dist"), Ct)).Success);

        _running = true;
        var refused = await installer.InstallAvatarsAsync(_store.DataRoot, _store.EspFile, ct: Ct);
        Assert.False(refused.Success);
        Assert.Contains("aberto", refused.Message, StringComparison.Ordinal);
        var nif = Path.Combine(_game, "Data", "Meshes", "modbridge", "avatar", "ana", "ana.nif");
        Assert.False(File.Exists(nif));

        _running = false;
        var done = await installer.InstallAvatarsAsync(_store.DataRoot, _store.EspFile, ct: Ct);
        Assert.True(done.Success, done.Message);
        Assert.True(File.Exists(nif));
        Assert.True(File.Exists(Path.ChangeExtension(nif, ".physics.json")));
        Assert.Equal(File.ReadAllBytes(_store.EspFile), File.ReadAllBytes(Path.Combine(_game, "Data", "ModBridge.esp")));
        Assert.Equal(InstallState.Installed, installer.Detect().State); // os avatares não contam como "desatualizado"

        // Tirar da lista tira do jogo; remover o mod leva os avatares e deixa o que é do jogo.
        Save("beto");
        _store.Remove("ana");
        Assert.True((await installer.InstallAvatarsAsync(_store.DataRoot, _store.EspFile, ct: Ct)).Success);
        Assert.False(Directory.Exists(Path.GetDirectoryName(nif)));
        Assert.True((await installer.UninstallAsync(target, Ct)).Success);
        Assert.Equal(["Skyrim.esm"], Directory.EnumerateFiles(Path.Combine(_game, "Data"), "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    private UserItem SaveItem(string title, double weight = 1.5)
    {
        var name = AvatarStore.CheckItemName(title);
        var built = Path.Combine(_base, "saida-" + Guid.NewGuid().ToString("N"));
        Write(Path.Combine(built, "meshes", "modbridge", "objeto", name, name + ".nif"), "nif " + name);
        Write(Path.Combine(built, "textures", "modbridge", "objeto", name, name + "_0_d.dds"), "dds");
        Write(Path.Combine(built, "mb-avatar", $"objeto-{name}.json"), """{"tamanho_m":[0.4,0.3,0.2],"limites":[-14,-11,0,14,11,14]}""");
        return _store.SaveItem(title, weight, built);
    }

    [Fact]
    public void Objetos_dividem_os_ids_com_os_avatares_sem_repetir_nenhum()
    {
        Save("ana");
        var cup = SaveItem("Caneca \"do\" João");
        Assert.Equal(("caneca_do_joao", 0x843u, "ModBridge.esp|0x000843"), (cup.Name, cup.FormId, cup.FormKey));
        Assert.Equal(0x844u, Save("beto").FormId);
        Assert.Equal(0x843u, SaveItem("caneca do joão", 2).FormId); // mandar de novo atualiza
        var esp = EspReader.Read(File.ReadAllBytes(_store.EspFile));
        var misc = Assert.Single(esp.AllRecords(), r => r.Type == "MISC");
        Assert.Equal(@"modbridge\objeto\caneca_do_joao\caneca_do_joao.nif", Text(misc, "MODL"));
        Assert.Equal(["EDID", "OBND", "FULL", "MODL", "DATA"], misc.Subrecords.Select(f => f.Type)); // a ordem do Skyrim.esm
        Assert.Equal(2f, BitConverter.ToSingle(misc.Get("DATA")!.Data, 4));

        Assert.Equal(2, _store.List().Count); // os avatares continuam lá
        _store.RemoveItem("caneca_do_joao");
        Assert.Empty(_store.Items());
        Assert.Equal(0x847u, SaveItem("Caneca do João").FormId);
        Assert.Throws<AuthoringException>(() => AvatarStore.CheckItemName("///"));
    }

    [Fact]
    public async Task Objeto_entra_e_sai_da_pasta_do_jogo()
    {
        var installer = NewInstaller();
        SaveItem("Caneca");
        Assert.True((await installer.InstallAsync(Assert.Single(installer.Detect().Targets), Path.Combine(_base, "dist"), Ct)).Success);
        Assert.True((await installer.InstallAvatarsAsync(_store.DataRoot, _store.EspFile, ct: Ct)).Success);
        var nif = Path.Combine(_game, "Data", "Meshes", "modbridge", "objeto", "caneca", "caneca.nif");
        Assert.True(File.Exists(nif));
        _store.RemoveItem("caneca");
        Assert.True((await installer.InstallAvatarsAsync(_store.DataRoot, _store.EspFile, ct: Ct)).Success);
        Assert.False(File.Exists(nif));
    }

    [Theory]
    [InlineData(0, 10, 21.4)]
    [InlineData(90, 11.4, 20)]
    [InlineData(180, 10, 18.6)]
    public void Dropar_cai_na_frente_do_jogador(double yaw, double x, double y)
    {
        var p = DropPoint.InFront(10, 20, 5, yaw, [0.4, 0.3, 0.2]);
        Assert.Equal((x, y, 6.0), (Math.Round(p.X, 3), Math.Round(p.Y, 3), p.Z));
    }

    [Fact]
    public void A_cena_guardada_e_trocada_no_novo_envio_e_nao_se_mistura_entre_avatar_e_objeto()
    {
        var store = new AvatarStore(Path.Combine(_base, "casa"));
        var cena = Path.Combine(_base, "cena.blend");
        Write(cena, "um");
        store.KeepBlend(item: false, "ana", cena);
        Write(cena, "dois");
        store.KeepBlend(item: false, "ana", cena);
        store.KeepBlend(item: true, "ana", cena);
        Assert.Equal("dois", File.ReadAllText(store.BlendFile(false, "ana")));
        Assert.NotEqual(store.BlendFile(false, "ana"), store.BlendFile(true, "ana"));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(store.BlendFile(true, "ana"))!).Length);
        Assert.True(File.Exists(cena));
    }

    private SkyrimInstaller NewInstaller()
    {
        Write(Path.Combine(_game, "SkyrimSE.exe"), "1.7.104.0");
        Write(Path.Combine(_game, "steam_api64.dll"), "x");
        Write(Path.Combine(_game, "skse64_loader.exe"), "x");
        Write(Path.Combine(_game, "skse64_1_7_104.dll"), "0, 2, 3, 1");
        Write(Path.Combine(_game, "Data", "Skyrim.esm"), "vanilla");
        Write(Path.Combine(_base, "dist", "Data", "SKSE", "Plugins", "ModBridge.dll"), "0.5.0.0");
        Write(Path.Combine(_base, "dist", "Data", "ModBridge.esp"), "esp do pacote");
        return new SkyrimInstaller(new SkyrimInstallerOptions
        {
            SteamDirectoryLocator = () => Path.Combine(_base, "Steam"),
            FileVersionReader = p => File.Exists(p) ? File.ReadAllText(p) : null,
            BundledPayloadLocator = () => Path.Combine(_base, "dist"),
            BundledSkseLocator = () => null,
            LocalAppDataDirectory = Path.Combine(_base, "local"),
            DocumentsDirectory = Path.Combine(_base, "documentos"),
            DownloadDirectories = [],
            GameRunning = () => _running,
        });
    }

    [Fact]
    public void Conversao_usa_as_opcoes_dos_avatares_de_exemplo()
    {
        var args = AvatarSender.BuildArguments("m.glb", "lucy", "female", "saida", 0x826);
        Assert.Contains("--tronco-uniforme", args);
        var skirts = args.Select((a, i) => (a, i)).Where(x => x.a == "--skirt").Select(x => args[x.i + 1]).ToList();
        Assert.Equal(["saia=FBLR:saia", "abas=BLR:abas"], skirts);
        Assert.Equal("0x826", args[args.ToList().IndexOf("--form-id") + 1]);
        Assert.Equal("skin", args[args.ToList().IndexOf("--boca") + 1]);
        Assert.DoesNotContain("--boca", AvatarSender.BuildArguments("m.glb", "lucy", "female", "saida", 0x826, mouth: false));
    }
}
