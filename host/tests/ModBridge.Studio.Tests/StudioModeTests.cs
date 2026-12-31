using ModBridge.Studio.Services;
using ModBridge.Studio.Settings;
using Xunit;

namespace ModBridge.Studio.Tests;

/// <summary>Os dois modos (argumentos do atalho) e o mod de cada jogo.</summary>
public sealed class StudioModeTests
{
    [Theory]
    [InlineData("--jogar", "jogar")]
    [InlineData("--studio", "studio")]
    [InlineData("--STUDIO", "studio")]
    [InlineData("--tray", null)]
    public void Atalho_diz_o_modo(string argument, string? mode) => Assert.Equal(mode, StartupOptions.Parse([argument]).Mode);

    [Fact]
    public void Abrir_projeto_e_sempre_no_Studio() =>
        Assert.Equal(StudioMode.Studio, StartupOptions.Parse(["--jogar", "--project", Path.GetTempPath()]).Mode);

    [Fact]
    public void Atalho_do_jogo_passa_inteiro_para_a_instancia_aberta()
    {
        var parsed = StartupOptions.Parse(["--play", "cyberpunk", "--jogar"]);
        Assert.Equal("cyberpunk", parsed.Play);
        Assert.Equal(parsed, StartupOptions.Parse(parsed.ToArgs()));
    }

    [Fact]
    public void Pasta_escolhida_num_ajuste_antigo_continua_valendo()
    {
        var file = Path.Combine(Path.GetTempPath(), $"modbridge-ajustes-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, """{ "darkSouls3Directory": " D:\\Jogos\\DS3 ", "gameDirectories": { "re4": "E:\\RE4" }, "deOutraVersao": 1 }""");
            var store = new SettingsStore(file);
            Assert.Equal(@"D:\Jogos\DS3", store.Current.GetGameDirectory("darksouls3"));
            Assert.Equal(@"E:\RE4", store.Current.GetGameDirectory("re4"));
            store.Update(s => s.SetGameDirectory("darksouls3", null));
            Assert.Null(new SettingsStore(file).Current.GetGameDirectory("darksouls3"));

            // Quem volta para a versão antiga acha a escolha no campo dela; e o que ela gravar vale na próxima atualização.
            store.Update(s => s.SetGameDirectory("darksouls3", @"F:\DS3"));
            Assert.Contains("""
                "darkSouls3Directory": "F:\\DS3"
                """.Trim(), File.ReadAllText(file));
            File.WriteAllText(file, File.ReadAllText(file).Replace("""
                "darkSouls3Directory": "F:\\DS3"
                """.Trim(), """
                "darkSouls3Directory": "G:\\DS3"
                """.Trim()));
            Assert.Equal(@"G:\DS3", new SettingsStore(file).Current.GetGameDirectory("darksouls3"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string Folder(string name) => Path.Combine(Path.GetTempPath(), "mods-teste", name);

    private static StudioSettings Settings() => new()
    {
        ActiveProject = Folder("geral"),
        GameMods = { ["cyberpunk"] = Folder("rua"), ["skyrim"] = "" },
    };

    [Fact]
    public void Cada_jogo_usa_o_mod_escolhido_e_sem_escolha_o_ativo()
    {
        Assert.Equal(Folder("rua"), GameMods.For(Settings(), "Cyberpunk"));
        Assert.Null(GameMods.For(Settings(), "skyrim"));
        Assert.Equal(Folder("geral"), GameMods.For(Settings(), "minecraft"));
    }

    [Fact]
    public void Com_dois_jogos_abertos_o_que_ja_roda_continua()
    {
        Assert.Equal(Folder("rua"), GameMods.Wanted(Settings(), ["minecraft", "cyberpunk"], "cyberpunk"));
        Assert.Equal(Folder("geral"), GameMods.Wanted(Settings(), ["minecraft", "cyberpunk"], "minecraft"));
        Assert.Equal(Folder("geral"), GameMods.Wanted(Settings(), [], null));
    }

    [Fact]
    public void Um_link_so_traz_convite()
    {
        const string invite = "modbridge://convite/abcdefghijklmnopqrstuv0123/AAAAAAAAAAAAAAAAAAAAAA/v0.8.0";
        var parsed = StartupOptions.Parse([invite]);
        Assert.Equal(new StartupOptions(false, null, Invite: invite), parsed);
        Assert.Equal(parsed, StartupOptions.Parse(parsed.ToArgs()));
        foreach (string[] args in new[] { [invite, "--play", "skyrim"], ["--project", "C:\\x", invite], ["modbridge://outra-coisa"], new[] { "MODBRIDGE://convite/x --play skyrim" } })
        {
            Assert.True(StartupOptions.IsLink(args));
            Assert.Equal(new StartupOptions(false, null), StartupOptions.Parse(args));
        }
    }
}
