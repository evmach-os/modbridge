using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Installers;
using ModBridge.Runtime.Updates;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Os mods que o ModBridge baixa: catálogo, reserva pelas tags, pacote conferido, troca cortada em cada passo e volta.</summary>
public sealed class ConnectorUpdateTests : IDisposable
{
    private const string Id = "jogodeteste";

    private readonly string _dir = TestUtil.NewTempDirectory("conectores");
    private readonly FakeConnectors _github = new();

    private ConnectorStore Store => new(Path.Combine(_dir, "conectores"));

    public void Dispose()
    {
        _github.Dispose();
        TestUtil.TryDelete(_dir);
    }

    private ConnectorUpdater New(string running = "0.10.0", bool betas = false, ConnectorCatalog? known = null) =>
        new(new ConnectorSource(_github.Address), Store, running, betas, known ?? ConnectorCatalog.Load(Path.Combine(Store.Root, ConnectorCatalog.FileName)) ?? ConnectorCatalog.Empty);

    private static Task<ConnectorManifest> Prepare(ConnectorUpdater updater, IProgress<(long, long)>? progress = null) => updater.PrepareAsync(Id, () => false, progress, TestUtil.Ct);

    // ------------------------------------------------------------------ o que existe

    [Fact]
    public async Task ACatalog_IsReadAndKept_AndNothingAboutThePersonLeaves()
    {
        _github.Publish("1.0.0");
        _github.Catalog(3);
        using var updater = New();
        Assert.True(updater.IsDue);
        await updater.CheckAsync(TestUtil.Ct);

        var game = Assert.Single(updater.Catalog.Games);
        Assert.Equal((Id, "Jogo de Teste", "1.0.0"), (game.Id, game.Name, updater.Offer(game)?.Version));
        Assert.False(updater.IsDue);
        Assert.Equal("ModBridge", _github.UserAgent);
        Assert.Equal(["/raw/evmach-os/modbridge-conectores/catalogo/catalogo.json"], _github.Asked);

        // Guardado como chegou, com o manifesto: sem internet, o jogo continua na lista.
        _github.Dispose();
        using var offline = New();
        var kept = Assert.Single(offline.Catalog.Games);
        Assert.Equal((3, "1.0.0"), (offline.Catalog.Number, offline.Offer(kept)?.Version));
        Assert.Equal("Jogo de Teste", ConnectorReader.FromCatalog(kept.Versions[0].Manifest, "0.10.0")?.Name);
        await Assert.ThrowsAsync<UpdateException>(() => offline.CheckAsync(TestUtil.Ct));
        Assert.Single(offline.Catalog.Games);
    }

    [Fact]
    public async Task AnOlderCatalog_IsRefused()
    {
        _github.Publish("1.0.0");
        _github.Catalog(5);
        using var updater = New();
        await updater.CheckAsync(TestUtil.Ct);
        _github.Catalog(4);
        Assert.Contains("mais antigo", (await Assert.ThrowsAsync<UpdateException>(() => updater.CheckAsync(TestUtil.Ct))).Message);
        Assert.Equal(5, updater.Catalog.Number);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ quebrado")]
    [InlineData("""{ "format": 9, "games": [] }""")]
    public async Task WithoutAGoodCatalog_TheTagsServe(string? catalog)
    {
        _github.Publish("1.0.0");
        _github.Publish("1.1.0");
        _github.Publish("1.2.0-beta.1");
        _github.Tag("outra-coisa");
        _github.Tag("v0.9.2");
        _github.Tag("semficha-v1.0.0");
        if (catalog is not null)
        {
            _github.Files[FakeConnectors.CatalogPath] = Encoding.UTF8.GetBytes(catalog);
        }

        using var updater = New();
        await updater.CheckAsync(TestUtil.Ct);
        Assert.Equal("1.1.0", updater.Offer(Assert.Single(updater.Catalog.Games))?.Version);
        Assert.Equal("1.1.0", (await Prepare(updater)).Version);
        Assert.DoesNotContain(_github.Asked, a => a.Contains("1.2.0"));
    }

    [Fact]
    public async Task ACard_ThatDoesNotMatchItsSum_IsRefused()
    {
        _github.Publish("1.0.0");
        _github.Files[FakeConnectors.Release("1.0.0") + $"{Id}-1.0.0.json"][^3]++;
        using var updater = New();
        await updater.CheckAsync(TestUtil.Ct);
        Assert.Empty(updater.Catalog.Games);
    }

    [Fact]
    public async Task ATestVersion_IsOnlyForWhoUsesATestModBridge()
    {
        _github.Publish("1.0.0");
        _github.Publish("1.1.0-beta.2");
        _github.Publish("1.1.0-beta.10");
        _github.Catalog(1);
        foreach (var (betas, expected) in new[] { (false, "1.0.0"), (true, "1.1.0-beta.10") })
        {
            using var updater = New(betas: betas);
            await updater.CheckAsync(TestUtil.Ct);
            Assert.Equal(expected, updater.Offer(updater.Catalog.Games[0])?.Version);
        }
    }

    [Fact]
    public async Task AVersion_ThatNeedsANewerModBridge_IsNotOffered()
    {
        _github.Publish("1.0.0", needs: "0.10.0");
        _github.Publish("2.0.0", needs: "0.11.0");
        _github.Catalog(1);
        using var updater = New();
        await updater.CheckAsync(TestUtil.Ct);
        Assert.Equal("1.0.0", updater.Offer(updater.Catalog.Games[0])?.Version);

        // O ModBridge de antes não lê o catálogo; um que lesse não receberia nada daqui.
        using var old = New("0.9.2");
        Assert.Equal((null, true), (old.Offer(old.Catalog.Games[0])?.Version, old.Newest(old.Catalog.Games[0]).WhyNot!.StartsWith("Atualize o ModBridge")));
        Assert.Contains("Atualize o ModBridge", (await Assert.ThrowsAsync<UpdateException>(() => Prepare(old))).Message);
    }

    [Theory]
    [InlineData("id", "\"../fora\"")]
    [InlineData("game", "\"con\"")]
    [InlineData("versions[0].version", "\"1.0\"")]
    [InlineData("versions[0].file", "\"https://exemplo.com/x.zip\"")]
    [InlineData("versions[0].sha256", "\"abc\"")]
    [InlineData("versions[0].size", "0")]
    [InlineData("versions[0].at", "\"ontem\"")]
    public void AGame_WithAWrongField_StaysOut_AndTheOthersWork(string field, string value)
    {
        _github.Publish("1.0.0");
        var bad = _github.Game();
        var at = field.StartsWith("versions") ? bad["versions"]![0]!.AsObject() : bad;
        at[field.Split('.')[^1]] = JsonNode.Parse(value);
        var good = _github.Game();
        good["id"] = "outrojogo";
        good["game"] = "outrojogo";
        good["versions"]![0]!["file"] = "modbridge-outrojogo-1.0.0.zip";
        var catalog = ConnectorCatalog.Parse(Encoding.UTF8.GetBytes(new JsonObject { ["format"] = 1, ["number"] = 1, ["games"] = new JsonArray(bad, good) }.ToJsonString()));
        Assert.Equal("outrojogo", Assert.Single(catalog.Games).Id);
        Assert.Contains("O campo `games[0]", Assert.Single(catalog.Refused).Reason);
    }

    // ------------------------------------------------------------------ baixar

    [Fact]
    public async Task Prepare_DownloadsChecksAndPutsInPlace()
    {
        _github.Publish("1.0.0");
        _github.Catalog(1);
        using var updater = New();
        await updater.CheckAsync(TestUtil.Ct);
        var seen = new List<(long Done, long Total)>();
        var manifest = await Prepare(updater, new Direct(seen.Add));
        Assert.Equal((Id, "1.0.0"), (manifest.Id, manifest.Version));
        Assert.Equal((seen[^1].Total, true), (seen[^1].Done, seen[^1].Total > 0));
        Assert.Equal("dll 1.0.0", File.ReadAllText(Path.Combine(Store.Current(Id), "mod", "bin", "modbridge_teste.dll")));
        Assert.Null(updater.Offer(updater.Catalog.Games[0]));
        Assert.Equal([Store.Current(Id)], Directory.GetDirectories(Store.Root));
        Assert.Empty(Directory.GetFiles(Store.Root, "*.zip"));

        var (good, refused) = Connectors.Load(Store.Root, "0.10.0");
        Assert.Equal(("1.0.0", 0), (Assert.Single(good).Version, refused.Count));
    }

    [Theory]
    [InlineData("corrompido", "soma")]
    [InlineData("curto", "tamanho")]
    [InlineData("comprido", "tamanho")]
    [InlineData("não é zip", "estragado")]
    [InlineData("caminho para fora", "onde não devia")]
    [InlineData("caminho com barra invertida", "onde não devia")]
    [InlineData("caminho absoluto", "onde não devia")]
    [InlineData("nome do Windows", "onde não devia")]
    [InlineData("arquivo a mais", "não confere")]
    [InlineData("arquivo trocado", "não confere")]
    [InlineData("sem lista", "não confere")]
    [InlineData("lista de outra versão", "não confere")]
    [InlineData("lista de outro jogo", "não confere")]
    [InlineData("manifesto de outro jogo", "outro jogo")]
    [InlineData("manifesto de outra versão", "outra versão")]
    [InlineData("manifesto errado", "Manifesto recusado")]
    [InlineData("manifesto que pede mais", "Atualize o ModBridge")]
    [InlineData("para fora do GitHub", "fora do GitHub")]
    public async Task ABadPackage_IsRefusedWithTheReason_AndTheOldOneStays(string flaw, string reason)
    {
        _github.Publish("1.0.0");
        _github.Catalog(1);
        using (var first = New())
        {
            await first.CheckAsync(TestUtil.Ct);
            await Prepare(first);
        }

        _github.Publish("1.1.0", flaw: flaw);
        _github.Catalog(2);
        using var updater = New();
        await updater.CheckAsync(TestUtil.Ct);
        Assert.Contains(reason, (await Assert.ThrowsAsync<UpdateException>(() => Prepare(updater))).Message);
        Assert.Equal("1.0.0", Store.VersionOf(Id)?.ToString());
        Assert.Null(Store.FirstWrong(Id));
        Assert.Equal([Store.Current(Id)], Directory.GetDirectories(Store.Root));
        Assert.Empty(Directory.GetFiles(_dir, "fora*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task WithTheGameOpen_NothingChanges()
    {
        _github.Publish("1.0.0");
        _github.Catalog(1);
        using var updater = New();
        await updater.CheckAsync(TestUtil.Ct);
        Assert.Contains("Feche", (await Assert.ThrowsAsync<UpdateException>(() => updater.PrepareAsync(Id, () => true, null, TestUtil.Ct))).Message);

        // Abriu durante o download: baixa, mas não troca.
        var asked = 0;
        await Assert.ThrowsAsync<UpdateException>(() => updater.PrepareAsync(Id, () => asked++ > 0, null, TestUtil.Ct));
        Assert.Null(Store.VersionOf(Id));
        await Assert.ThrowsAsync<UpdateException>(() => updater.BackAsync(Id, () => true, TestUtil.Ct));
    }

    [Fact]
    public async Task Cancel_LeavesNothing()
    {
        _github.Publish("1.0.0");
        _github.Catalog(1);
        using var updater = New();
        await updater.CheckAsync(TestUtil.Ct);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.PrepareAsync(Id, () => false, new Direct(_ => cancel.Cancel()), cancel.Token));
        Assert.Empty(Directory.GetDirectories(Store.Root));
        Assert.Empty(Directory.GetFiles(Store.Root, "*.zip"));
    }

    // ------------------------------------------------------------------ trocar e voltar

    [Fact]
    public async Task Back_ReturnsToTheKeptOne_AndForwardAgain_EvenOffline()
    {
        using var updater = await WithTwo();
        _github.Dispose();
        await updater.BackAsync(Id, () => false, TestUtil.Ct);
        Assert.Equal(("1.0.0", "1.1.0"), (Store.VersionOf(Id)?.ToString(), Store.PreviousOf(Id)?.ToString()));
        Assert.Equal("1.1.0", updater.Offer(updater.Catalog.Games[0])?.Version);
        await updater.BackAsync(Id, () => false, TestUtil.Ct);
        Assert.Equal("1.1.0", Store.VersionOf(Id)?.ToString());
    }

    [Fact]
    public async Task Back_RefusesAKeptOneThatChanged()
    {
        using var updater = await WithTwo();
        File.WriteAllText(Path.Combine(Store.Previous(Id), "mod", "bin", "modbridge_teste.dll"), "mexida");
        await Assert.ThrowsAsync<UpdateException>(() => updater.BackAsync(Id, () => false, TestUtil.Ct));
        Assert.Equal("1.1.0", Store.VersionOf(Id)?.ToString());
    }

    /// <summary>A luz acaba antes de cada mudança de nome: ao abrir de novo, sempre há um conector inteiro.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACutAnywhere_NeverLeavesTheGameWithoutAConnector(bool back)
    {
        for (var cut = 0; cut < 6; cut++)
        {
            TestUtil.TryDelete(Store.Root);
            using var updater = await WithTwo();
            if (!back)
            {
                _github.Publish("1.2.0");
                _github.Catalog(100 + cut);
                await updater.CheckAsync(TestUtil.Ct);
            }

            var steps = 0;
            updater.Store.Step = _ =>
            {
                if (steps++ == cut)
                {
                    throw new InvalidOperationException("acabou a luz");
                }
            };
            var ended = false;
            try
            {
                await (back ? updater.BackAsync(Id, () => false, TestUtil.Ct) : Prepare(updater));
                ended = true;
            }
            catch (InvalidOperationException)
            {
                // cortado
            }

            Store.Recover();
            Assert.Null(Store.FirstWrong(Id));
            var (now, kept) = (Store.VersionOf(Id)?.ToString(), Store.PreviousOf(Id)?.ToString());
            Assert.True((now, kept) is ("1.1.0", "1.0.0") or ("1.0.0", "1.1.0") or ("1.2.0", "1.1.0"), $"corte {cut}: {now} e {kept}");
            Assert.Equal(2, Directory.GetDirectories(Store.Root).Length);
            if (ended)
            {
                return;
            }
        }

        Assert.Fail("a troca nunca terminou");
    }

    // ------------------------------------------------------------------ quem já tinha o mod

    /// <summary>O ModBridge antigo trazia os mods dentro. O novo não traz: o jogo continua com o que tem, com ou sem internet, e nada some.</summary>
    [Fact]
    public async Task AModPutByAnOlderModBridge_KeepsWorkingOffline_AndIsReplacedOnlyWhenAsked()
    {
        var bin = Path.Combine(_dir, "Steam", "steamapps", "common", "Jogo de Teste", "bin");
        void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        Write(Path.Combine(bin, "jogo.exe"), "1.0");
        var old = Path.Combine(_dir, "pacote antigo");
        Write(Path.Combine(old, "bin", "dinput8.dll"), "proxy antiga");
        Write(Path.Combine(old, "bin", "modbridge_teste.dll"), "dll antiga");
        Assert.Null(new DllPackage("dinput8.dll", "modbridge_teste.dll", "bin", null, []).Install(bin, old, "1.0", TestUtil.Ct, "0.9.2"));
        TestUtil.TryDelete(old);

        // Sem internet: só a cópia do catálogo que vem no programa.
        _github.Publish("1.0.0");
        _github.Catalog(1);
        var known = ConnectorCatalog.Parse(_github.Files[FakeConnectors.CatalogPath]);
        var opened = new List<System.Diagnostics.ProcessStartInfo>();
        ConnectorInstaller Installer(string? payload) => new(
            payload is null ? ConnectorReader.FromCatalog(known.Games[0].Versions[0].Manifest, "0.10.0")! : ConnectorReader.Read(Store.Current(Id), "0.10.0").Manifest!,
            new DllGameInstallerOptions
            {
                SteamDirectoryLocator = () => Path.Combine(_dir, "Steam"), FileVersionReader = f => File.Exists(f) ? File.ReadAllText(f) : null, BundledPayloadLocator = () => payload,
                HomeDirectory = Path.Combine(_dir, "dados"), GameStartedAt = _ => null, ProcessStarter = opened.Add,
            });

        var status = Installer(null).Detect();
        Assert.Equal((InstallState.Installed, "0.9.2", null), (status.State, status.InstalledVersion, status.BundledVersion));
        Assert.True(Installer(null).Launch().Success);
        Assert.Single(opened);
        Assert.Equal("dll antiga", File.ReadAllText(Path.Combine(bin, "modbridge_teste.dll")));

        // Com internet, e só porque a pessoa pediu.
        using var updater = New(known: known);
        await updater.CheckAsync(TestUtil.Ct);
        Assert.Equal("1.0.0", updater.Offer(updater.Catalog.Games[0])?.Version);
        await Prepare(updater);
        Assert.Equal("dll antiga", File.ReadAllText(Path.Combine(bin, "modbridge_teste.dll")));
        var fresh = Installer(Path.Combine(Store.Current(Id), ConnectorManifest.FilesFolder));
        Assert.Equal(InstallState.Outdated, fresh.Detect().State);
        Assert.True((await fresh.InstallAsync(fresh.Detect().Targets[0], Path.Combine(Store.Current(Id), ConnectorManifest.FilesFolder), TestUtil.Ct)).Success);
        Assert.Equal((InstallState.Installed, "1.0.0"), (fresh.Detect().State, fresh.Detect().InstalledVersion));
    }

    /// <summary>Um jogo sem pacote para baixar diz o motivo, e quem o compila continua com o seu.</summary>
    [Fact]
    public void AGame_WithoutAPackage_SaysWhy() => Assert.Contains("SKSE", Connectors.Find("skyrim")?.NoPackage);

    private async Task<ConnectorUpdater> WithTwo()
    {
        var updater = New();
        foreach (var (version, number) in new[] { ("1.0.0", 1), ("1.1.0", 2) })
        {
            _github.Clear();
            _github.Publish(version);
            _github.Catalog(number);
            await updater.CheckAsync(TestUtil.Ct);
            await Prepare(updater);
        }

        return updater;
    }

    private sealed class Direct(Action<(long, long)> action) : IProgress<(long, long)>
    {
        public void Report((long, long) value) => action(value);
    }

    private sealed class FakeConnectors : LocalServer
    {
        public const string CatalogPath = "/raw/evmach-os/modbridge-conectores/catalogo/catalogo.json";

        private readonly List<object> _releases = [];
        private readonly List<JsonObject> _versions = [];

        public static string Release(string version) => $"/evmach-os/modbridge-conectores/releases/download/{Id}-v{version}/";

        public void Clear() => _versions.Clear();

        public void Tag(string tag)
        {
            _releases.Add(new { tag_name = tag, draft = false });
            Files["/repos/evmach-os/modbridge-conectores/releases"] = JsonSerializer.SerializeToUtf8Bytes(_releases);
        }

        public JsonObject Game() => new()
        {
            ["id"] = Id, ["game"] = Id, ["name"] = "Jogo de Teste", ["versions"] = new JsonArray([.. _versions.Select(v => v.DeepClone())]),
        };

        public void Catalog(long number) =>
            Files[CatalogPath] = Encoding.UTF8.GetBytes(new JsonObject { ["format"] = 1, ["number"] = number, ["games"] = new JsonArray(Game()) }.ToJsonString());

        public void Publish(string version, string needs = "0.10.0", string flaw = "")
        {
            var manifest = $$"""
                { "format": 1, "id": "{{(flaw == "manifesto de outro jogo" ? "outro" : Id)}}", "name": "Jogo de Teste", "connector": "{{(flaw == "manifesto de outra versão" ? "9.0.0" : version)}}",
                  "needs": { "modbridge": "{{(flaw == "manifesto que pede mais" ? "9.0.0" : needs)}}", "protocol": 15 }, "find": { "steam": "123", "folder": "Jogo de Teste", "exe": "jogo.exe" },
                  "versions": [{ "label": "1.0" }], "install": { "kind": "dll", "to": "bin", "proxy": "{{(flaw == "manifesto errado" ? "kernel32.dll" : "dinput8.dll")}}", "files": ["dinput8.dll", "modbridge_teste.dll"] },
                  "saves": { "pattern": "*.sav" }, "notice": "n", "screen": { "note": "n", "dlss": "d", "frames": "f" } }
                """;
            var files = new Dictionary<string, string>
            {
                ["manifest.json"] = manifest, ["mod/bin/dinput8.dll"] = "proxy", ["mod/bin/modbridge_teste.dll"] = "dll " + version,
            };
            var list = $"# {(flaw == "lista de outro jogo" ? "outro" : Id)} {(flaw == "lista de outra versão" ? "0.1.0" : version)}\n"
                + string.Concat(files.Select(f => $"{Sha(Encoding.UTF8.GetBytes(f.Value))}  {f.Key}\n"));
            if (flaw != "sem lista")
            {
                files["PACOTE.txt"] = list;
            }

            switch (flaw)
            {
                case "caminho para fora": files["mod/../../fora.txt"] = "x"; break;
                case "caminho com barra invertida": files[@"mod\..\..\fora.txt"] = "x"; break;
                case "caminho absoluto": files["C:/fora.txt"] = "x"; break;
                case "nome do Windows": files["mod/con.txt"] = "x"; break;
                case "arquivo a mais": files["mod/a-mais.txt"] = "x"; break;
                case "arquivo trocado": files["mod/bin/dinput8.dll"] = "outra"; break;
            }

            using var memory = new MemoryStream();
            using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (path, text) in files)
                {
                    using var stream = archive.CreateEntry(path).Open();
                    stream.Write(Encoding.UTF8.GetBytes(text));
                }
            }

            var bytes = flaw == "não é zip" ? new byte[500] : memory.ToArray();
            var name = $"modbridge-{Id}-{version}.zip";
            var entry = new JsonObject
            {
                ["version"] = version, ["at"] = "2026-12-30T12:00:00Z", ["file"] = name, ["size"] = bytes.Length, ["sha256"] = Sha(bytes),
                ["needs"] = new JsonObject { ["format"] = 1, ["protocol"] = 15, ["modbridge"] = needs, ["kind"] = "dll" }, ["notes"] = "Mudou\n* isto", ["manifest"] = JsonNode.Parse(manifest),
            };
            _versions.Add(entry);

            var root = Release(version);
            Files[root + name] = flaw switch
            {
                "corrompido" => [.. bytes[..^1], (byte)(bytes[^1] ^ 1)],
                "curto" => bytes[..^10],
                "comprido" => [.. bytes, 1, 2, 3],
                _ => bytes,
            };
            if (flaw == "para fora do GitHub")
            {
                Files[root + name + ">"] = Encoding.ASCII.GetBytes("https://exemplo.com/" + name);
            }

            var card = Encoding.UTF8.GetBytes(new JsonObject
            {
                ["format"] = 1, ["games"] = new JsonArray(new JsonObject { ["id"] = Id, ["game"] = Id, ["name"] = "Jogo de Teste", ["versions"] = new JsonArray(entry.DeepClone()) }),
            }.ToJsonString());
            Files[root + $"{Id}-{version}.json"] = card;
            Files[root + "SHA256SUMS.txt"] = Encoding.UTF8.GetBytes($"{Sha(bytes)}  {name}\n{Sha(card)}  {Id}-{version}.json\n");
            Tag($"{Id}-v{version}");
        }
    }
}
