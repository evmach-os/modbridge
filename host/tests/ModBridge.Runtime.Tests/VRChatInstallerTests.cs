using System.Text;
using ModBridge.Installers;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>
/// VRChat (sem mod, via OSC): detecção contra uma Steam falsa numa pasta temporária (o registro do Windows não é
/// usado: o localizador da pasta da Steam é trocado no construtor) e o status <see cref="InstallState.NotRequired"/>.
/// </summary>
public sealed class VRChatInstallerTests : IDisposable
{
    private static readonly DateTimeOffset s_t0 = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);

    private readonly string _root;
    private readonly string _steam;
    private readonly string _library;

    public VRChatInstallerTests()
    {
        _root = TestUtil.NewTempDirectory("vrchat");
        _steam = Path.Combine(_root, "Steam");
        _library = Path.Combine(_root, "SteamLibrary");
        Directory.CreateDirectory(Path.Combine(_steam, "steamapps"));
        Directory.CreateDirectory(Path.Combine(_library, "steamapps"));
    }

    public void Dispose() => TestUtil.TryDelete(_root);

    private const string OscHint = "Sem mod. Ative o OSC no Menu de Ação → Opções → OSC";

    private static ConnectorManifest Connector => Connectors.Find("vrchat")!;

    private NoModInstaller NewInstaller() => new(Connector, () => _steam);

    [Fact]
    public void Detect_VRChatInSecondLibrary_NotRequired_WithOscHint()
    {
        WriteLibraryFolders((_steam, false), (_library, true));
        var exe = CreateVrChat(_library);

        var installer = NewInstaller();
        var status = installer.Detect();

        Assert.Equal(InstallState.NotRequired, status.State);
        Assert.Equal("Sem mod. Ative o OSC no Menu de Ação → Opções → OSC", status.Message);
        Assert.Equal(OscHint, status.Message);
        Assert.Empty(status.Targets);
        Assert.True(status.IsReady);
        Assert.False(status.IsModInstalled);
        Assert.Null(status.InstalledPath);
        Assert.Equal(Path.GetFullPath(exe), installer.FindGameExecutable(), ignoreCase: true);
    }

    [Fact]
    public void Detect_VRChatInSteamFolder_WithoutLibraryFile_NotRequired()
    {
        CreateVrChat(_steam);

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.NotRequired, status.State);
    }

    [Fact]
    public void Detect_SteamWithoutVRChat_NotDetected_WithStoreLink()
    {
        WriteLibraryFolders((_steam, false), (_library, false));

        var status = NewInstaller().Detect();

        Assert.Equal(InstallState.NotDetected, status.State);
        Assert.Equal("https://store.steampowered.com/app/438100/", status.HelpUrl);
        Assert.Contains("não encontrado", status.Message);
        Assert.Contains("2 pasta(s)", status.Message);
        Assert.False(status.IsReady);
        Assert.Null(NewInstaller().FindGameExecutable());
    }

    [Fact]
    public void Detect_NoSteam_NotDetected_SuggestsWinget()
    {
        var installer = new NoModInstaller(Connector, () => null);

        var status = installer.Detect();

        Assert.Equal(InstallState.NotDetected, status.State);
        Assert.Equal("https://store.steampowered.com/app/438100/", status.HelpUrl);
        Assert.Contains("winget install Valve.Steam", status.Message);
        Assert.Null(installer.FindGameExecutable());
    }

    [Fact]
    public void Detect_SteamFolderThatDoesNotExist_CountsAsNoSteam()
    {
        var status = new NoModInstaller(Connector, () => Path.Combine(_root, "nao-existe")).Detect();

        Assert.Equal(InstallState.NotDetected, status.State);
        Assert.Contains("Steam", status.Message);
    }

    [Fact]
    public void Detect_ExplicitDirectory_GameFolderOrSteamLibrary()
    {
        var exe = CreateVrChat(_library);
        var gameFolder = Path.GetDirectoryName(exe)!;
        var installer = new NoModInstaller(Connector, () => null);

        Assert.Equal(InstallState.NotRequired, installer.Detect(gameFolder).State);
        Assert.Equal(InstallState.NotRequired, installer.Detect(_library).State);

        var empty = Path.Combine(_root, "vazia");
        Directory.CreateDirectory(empty);
        var missing = installer.Detect(empty);
        Assert.Equal(InstallState.NotDetected, missing.State);
        Assert.Contains("VRChat.exe", missing.Message);
        Assert.Equal("https://store.steampowered.com/app/438100/", missing.HelpUrl);
    }

    [Fact]
    public void ParseLibraryFolders_NewFormat_VRChatLibraryFirst()
    {
        var vdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"		"C:\\Program Files (x86)\\Steam"
                    "label"		""
                    "contentid"		"123"
                    "apps"
                    {
                        "228980"		"1234"
                    }
                }
                // comentário
                "1"
                {
                    "path"		"D:\\Jogos\\Steam \"Lib\""
                    "apps"
                    {
                        "438100"		"98765"
                    }
                }
            }
            """;

        var libraries = SteamLibraries.Parse(vdf, "438100");

        Assert.Equal(new[] { "D:\\Jogos\\Steam \"Lib\"", "C:\\Program Files (x86)\\Steam" }, libraries.ToArray());
    }

    [Fact]
    public void ParseLibraryFolders_OldFormat_ReadsNumberedEntriesOnly()
    {
        var vdf = """
            "LibraryFolders"
            {
                "TimeNextStatsReport"		"1700000000"
                "ContentStatsID"		"-4242"
                "1"		"E:\\SteamLibrary"
                "2"		"F:\\Outra"
            }
            """;

        var libraries = SteamLibraries.Parse(vdf, "438100");

        Assert.Equal(new[] { "E:\\SteamLibrary", "F:\\Outra" }, libraries.ToArray());
    }

    [Fact]
    public void ParseLibraryFolders_Garbage_IsEmpty()
    {
        Assert.Empty(SteamLibraries.Parse(string.Empty));
        Assert.Empty(SteamLibraries.Parse("{ } } \"x\""));
        Assert.Empty(SteamLibraries.Parse("\"libraryfolders\" { \"0\" { \"path\" "));
    }

    [Fact]
    public async Task InstallAndUninstall_DoNothing_AndSucceed()
    {
        var installer = NewInstaller();
        var target = new GameInstallTarget("vrchat", "VRChat", _library, null);
        var before = Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Length;

        var install = await installer.InstallAsync(target, string.Empty, TestUtil.Ct);
        var uninstall = await installer.UninstallAsync(target, TestUtil.Ct);

        Assert.True(install.Success);
        Assert.Contains("nada a instalar", install.Message);
        Assert.Null(install.InstalledPath);
        Assert.True(uninstall.Success);
        Assert.Contains("nada a instalar", uninstall.Message);
        Assert.Equal(before, Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void GameInstallers_IncludeVRChat()
    {
        var installer = Assert.IsType<NoModInstaller>(GameInstallers.Find("VRChat"));

        Assert.Equal("vrchat", installer.GameId);
        Assert.Equal("VRChat", installer.DisplayName);
        Assert.Contains(GameInstallers.All, i => i.GameId == "minecraft");
    }

    [Fact]
    public void StatusMonitor_NotRequired_CountsAsReady_AndTalksAboutOsc()
    {
        var install = new InstallSnapshot(
            "vrchat",
            "VRChat",
            new GameInstallStatus(InstallState.NotRequired, OscHint, [], null));
        var session = new SessionSnapshot("vrchat-1", "vrchat", null, Array.Empty<string>(), s_t0);

        var closed = Assert.Single(GameStatusMonitor.Compute([install], [], null));
        Assert.Equal(GameLinkState.ModInstalled, closed.State);
        Assert.False(closed.ModInstalled); // não há mod no disco: só o estado conta como "pronto"
        Assert.Equal("VRChat: sem mod (OSC) — jogo fechado", closed.Summary);

        var connected = Assert.Single(GameStatusMonitor.Compute([install], [session], _ => false));
        Assert.Equal(GameLinkState.Connected, connected.State);
        Assert.Equal("vrchat-1", connected.SessionId);
        Assert.Equal("VRChat: conectado via OSC", connected.Summary);

        var running = Assert.Single(GameStatusMonitor.Compute([install], [session], id => id == "vrchat-1"));
        Assert.Equal(GameLinkState.ScriptsRunning, running.State);
        Assert.Equal("VRChat: conectado via OSC — scripts rodando", running.Summary);
    }

    [Fact]
    public void StatusMonitor_VRChatNotFound_AndSessionWithoutInstaller()
    {
        var notFound = new InstallSnapshot(
            "vrchat",
            "VRChat",
            new GameInstallStatus(InstallState.NotDetected, "não encontrado", [], "https://store.steampowered.com/app/438100/"));

        var s = Assert.Single(GameStatusMonitor.Compute([notFound], [], null));
        Assert.Equal(GameLinkState.ModNotInstalled, s.State);
        Assert.Equal("VRChat: jogo não encontrado", s.Summary);

        // Sessão do VRChat sem instalador na lista (ex.: monitor com outra lista): nome conhecido e "via OSC".
        var session = new SessionSnapshot("vrchat-2", "vrchat", null, Array.Empty<string>(), s_t0);
        var orphan = Assert.Single(GameStatusMonitor.Compute([], [session], null));
        Assert.Equal("VRChat", orphan.DisplayName);
        Assert.Equal("VRChat: conectado via OSC", orphan.Summary);
    }

    // ------------------------------------------------------------------ ajudantes

    private static string EscapeVdf(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Escreve <c>Steam/steamapps/libraryfolders.vdf</c> no formato atual da Steam.</summary>
    private void WriteLibraryFolders(params (string Path, bool HasVrChat)[] libraries)
    {
        var sb = new StringBuilder();
        sb.Append("\"libraryfolders\"\n{\n");
        for (var i = 0; i < libraries.Length; i++)
        {
            var (path, hasVrChat) = libraries[i];
            sb.Append('\t').Append('"').Append(i).Append("\"\n\t{\n");
            sb.Append("\t\t\"path\"\t\t\"").Append(EscapeVdf(path)).Append("\"\n");
            sb.Append("\t\t\"label\"\t\t\"\"\n");
            sb.Append("\t\t\"apps\"\n\t\t{\n");
            sb.Append("\t\t\t\"228980\"\t\t\"1234\"\n");
            if (hasVrChat)
            {
                sb.Append("\t\t\t\"438100\"\t\t\"98765\"\n");
            }

            sb.Append("\t\t}\n\t}\n");
        }

        sb.Append("}\n");
        File.WriteAllText(Path.Combine(_steam, "steamapps", "libraryfolders.vdf"), sb.ToString());
    }

    /// <summary>Cria <c>&lt;biblioteca&gt;/steamapps/common/VRChat/VRChat.exe</c> (arquivo falso).</summary>
    private static string CreateVrChat(string library)
    {
        var dir = Path.Combine(library, "steamapps", "common", "VRChat");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "VRChat.exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        return exe;
    }
}
