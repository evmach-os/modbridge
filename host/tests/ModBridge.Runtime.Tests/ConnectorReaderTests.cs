using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModBridge.Installers;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>O manifesto do conector: o que vale, o que é recusado e com que motivo.</summary>
public sealed class ConnectorReaderTests : IDisposable
{
    private const string Good = """
        {
          "format": 1, "id": "jogodeteste", "name": "Jogo de Teste", "connector": "1.0.0",
          "needs": { "modbridge": "0.9.0", "protocol": 15 },
          "find": { "steam": "123", "folder": "Jogo de Teste", "exe": "jogo.exe" },
          "versions": [{ "stamp": "69A8F652-E405000", "label": "1.0" }, { "label": "1.1" }],
          "install": { "kind": "dll", "to": "bin/x64", "proxy": "dinput8.dll", "files": ["dinput8.dll", "modbridge_teste.dll", "modbridge-ajuda.exe"] },
          "saves": { "pattern": "*.sav" },
          "supports": { "vr": true },
          "choices": [{ "key": "scenes", "name": "Cenas", "values": ["3d", { "value": "screen", "name": "Numa tela" }] }, { "key": "key_knife", "name": "Faca", "usualKey": 70, "group": "Comandos" }],
          "notice": "Um aviso.",
          "screen": { "note": "n", "dlss": "d", "frames": "f" }
        }
        """;

    private readonly string _root = TestUtil.NewTempDirectory("conector");

    public void Dispose() => TestUtil.TryDelete(_root);

    private (ConnectorManifest? Manifest, string? Refusal) Read(string text, string version = "0.9.5")
    {
        File.WriteAllText(Path.Combine(_root, ConnectorReader.FileName), text);
        return ConnectorReader.Read(_root, version);
    }

    /// <summary>O manifesto bom, com um campo trocado (<c>install.files[1]</c>); valor nulo tira o campo.</summary>
    private static string With(string field, string? json)
    {
        var root = JsonNode.Parse(Good)!;
        var steps = field.Replace("[", ".[").Split('.');
        var at = root;
        foreach (var step in steps[..^1])
        {
            at = step.StartsWith('[') ? at[int.Parse(step.Trim('[', ']'))]! : at[step] ?? (at[step] = new JsonObject());
        }

        if (steps[^1].StartsWith('['))
        {
            at.AsArray()[int.Parse(steps[^1].Trim('[', ']'))] = JsonNode.Parse(json!);
        }
        else if (json is null)
        {
            at.AsObject().Remove(steps[^1]);
        }
        else
        {
            at[steps[^1]] = JsonNode.Parse(json);
        }

        return root.ToJsonString();
    }

    [Fact]
    public void AGoodOne_IsRead_AndUnknownFieldsAreIgnored()
    {
        var (m, refusal) = Read(With("futuro", """{ "qualquer": [1, 2] }"""));
        Assert.Null(refusal);
        Assert.Equal(("jogodeteste", "jogodeteste"), (m!.Id, m.Game)); // sem `game`, vale o `id`
        Assert.Equal((Path.Combine("bin", "x64"), "dinput8.dll", "modbridge_teste.dll"), (m.To, m.Proxy, m.Mod));
        Assert.Equal(["modbridge-ajuda.exe"], m.Programs);
        Assert.True(m.Vr);
        Assert.False(m.Coop);
        Assert.Equal(["3d", "screen"], m.Choices[0].Options.Select(o => o.Value));
        Assert.Equal((true, "70"), (m.Choices[1].AnyKey, m.Choices[1].Options[0].Value));
        Assert.Equal("Jogar", m.Screen.Play);
    }

    [Fact]
    public void AVrInProgress_IsSaid_AndNeedsAVr()
    {
        Assert.False(Read(Good).Manifest!.VrInProgress);
        Assert.True(Read(With("supports.vrInProgress", "true")).Manifest!.VrInProgress);
        Assert.Contains("vrInProgress", Read(With("supports", """{ "vrInProgress": true }""")).Refusal);
    }

    [Theory]
    [InlineData("format", "2")]
    [InlineData("needs.protocol", "99")]
    [InlineData("needs.modbridge", "\"0.10.0\"")]
    [InlineData("install.kind", "\"nuvem\"")]
    public void ANewerOne_AsksToUpdate(string field, string value) =>
        Assert.StartsWith("Atualize o ModBridge para jogar com este mod", Read(With(field, value)).Refusal);

    [Fact]
    public void ANewerFormat_IsSaidEvenWhenTheRestChanged() =>
        Assert.StartsWith("Atualize o ModBridge", Read("""{ "format": 7, "tudo": "diferente" }""").Refusal);

    [Fact]
    public void ADevelopmentBuild_AcceptsAnyNeededVersion() => Assert.Null(Read(With("needs.modbridge", "\"9.0.0\""), "0.0.0").Refusal);

    [Theory]
    [InlineData("install.to", "\"..\"")]
    [InlineData("install.to", "\"bin/../..\"")]
    [InlineData("install.to", "\"C:/Windows\"")]
    [InlineData("install.to", "\"/Windows\"")]
    [InlineData("install.to", "\"\\\\\\\\servidor\\\\pasta\"")]
    [InlineData("install.to", "\"bin/nul\"")]
    [InlineData("install.to", "\"bin./x\"")]
    [InlineData("install.files[1]", "\"../modbridge_teste.dll\"")]
    [InlineData("install.files[1]", "\"modbridge_teste.dll:oculto.dll\"")]
    [InlineData("install.files[1]", "\"steam_api64.dll\"")]
    [InlineData("install.files[1]", "\"modbridge.bat\"")]
    [InlineData("install.proxy", "\"steam_api64.dll\"")]
    [InlineData("install.files", "[\"modbridge_teste.dll\"]")]
    [InlineData("install.files", "[\"dinput8.dll\"]")]
    [InlineData("find.exe", "\"..\\\\outro.exe\"")]
    [InlineData("find.exe", "\"jogo.cmd\"")]
    [InlineData("find.folder", "\"../..\"")]
    [InlineData("find.folder", "\"a/b\"")]
    [InlineData("find.steam", "\"1 --aberto\"")]
    [InlineData("id", "\"../saves\"")]
    [InlineData("id", "\"Jogo Novo\"")]
    [InlineData("game", "\"..\"")]
    [InlineData("game", "\"con\"")]
    [InlineData("game", "7")]
    [InlineData("saves.pattern", "\"*\"")]
    [InlineData("saves.pattern", "\"..\\\\*.sav\"")]
    [InlineData("screen.art", "\"../faixa.svg\"")]
    [InlineData("screen.art", "\"naotem.svg\"")]
    [InlineData("choices[0].key", "\"a = 1\"")]
    [InlineData("choices[0].values", "[\"3d\\\"\\nvr = true\"]")]
    [InlineData("choices[0].section", "\"vr\"")]
    [InlineData("choices[1].usualKey", "999")]
    [InlineData("choices[1].key", "\"scenes\"")]
    [InlineData("supports.vr", "\"sim\"")]
    [InlineData("supports.progress", "9")]
    [InlineData("supports.vrInProgress", "\"sim\"")]
    [InlineData("versions", "[]")]
    [InlineData("versions[0].stamp", "\"abc\"")]
    [InlineData("name", null)]
    [InlineData("notice", null)]
    [InlineData("find", null)]
    [InlineData("install.kind", null)]
    [InlineData("format", "\"1\"")]
    [InlineData("needs", "15")]
    public void AWrongOrHostileField_IsRefused_NamingIt(string field, string? value)
    {
        var (manifest, refusal) = Read(With(field, value));
        Assert.Null(manifest);
        Assert.StartsWith("Manifesto recusado: o campo `", refusal);
        Assert.Contains(field.Split('.', '[')[0], refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("7")]
    [InlineData("{ \"format\": 1,")]
    public void NotAManifest_IsRefused(string text) => Assert.NotNull(Read(text).Refusal);

    [Fact]
    public void AHugeFile_IsRefused() => Assert.Contains("grande demais", Read(new string(' ', 300 * 1024) + Good).Refusal);

    [Fact]
    public void OneRefused_DoesNotStopTheOthers_AndNoOneTakesAnotherGame()
    {
        void Put(string folder, string text)
        {
            Directory.CreateDirectory(Path.Combine(_root, folder));
            File.WriteAllText(Path.Combine(_root, folder, ConnectorReader.FileName), text);
        }

        Put("jogodeteste", Good);
        Put("outrapasta", Good);
        Put("quebrado", "{");
        Put("repetido", With("id", "\"repetido\"").Replace("\"id\"", "\"game\": \"jogodeteste\", \"id\""));
        Put("tomador", With("id", "\"tomador\"").Replace("\"id\"", "\"game\": \"mock\", \"id\""));
        var (good, refused) = Connectors.Load(_root, "0.9.5");
        Assert.Equal("jogodeteste", Assert.Single(good).Id);
        Assert.Equal(["outrapasta", "quebrado", "repetido", "tomador"], refused.Select(r => r.Folder));
        Assert.Contains("já existe", refused[^1].Reason);
    }

    [Fact]
    public void SeveralVersions_EachByItsStampOrItsNumber()
    {
        var game = new ConnectorInstaller(Read(Good).Manifest!);
        Assert.Equal(("1.0", "1.1", null, null), (game.KnownAs("1.0"), game.KnownAs("1.1.0.0"), game.KnownAs("1.2"), game.KnownAs(null)));
    }

    [Fact]
    public void ADrawing_ComesAsData()
    {
        File.WriteAllText(Path.Combine(_root, "faixa.svg"), "<svg/>");
        Assert.StartsWith("data:image/svg+xml;base64,", Read(With("screen.art", "\"faixa.svg\"")).Manifest!.Screen.Art);
    }

    [Fact]
    public void TheProtocol_IsTheOneTheBridgeSpeaks()
    {
        var text = File.ReadAllText(Path.Combine(Repository, "bridge", "crates", "mb-proto", "src", "lib.rs"));
        Assert.Equal(ConnectorReader.Protocol, int.Parse(Regex.Match(text, @"PROTOCOL_MINOR: u32 = (\d+)").Groups[1].Value));
    }

    private static string Repository => GameInstallers.FindRepositoryRoot(AppContext.BaseDirectory)!;

    /// <summary>
    /// O nome de um jogo mora no conector dele, e não no código do programa nem no do bridge. Pode aparecer em comentário e em teste, como exemplo
    /// do que já foi provado. O que ainda aparece está contado em <c>nomes-de-jogos.txt</c>: os números só diminuem, e nenhum arquivo entra na lista.
    /// </summary>
    [Fact]
    public void TheProgramAndTheBridge_DoNotNameAGame()
    {
        Assert.True(Connectors.All.Count >= 7);
        var words = Connectors.All.SelectMany(c => new[] { c.Id, c.Game, c.Name, c.Name.Replace(" ", ""), c.Folder, c.Executable, c.Mod, c.Steam }.Concat(c.Words))
            .Where(n => n.Length > 0 && n != "VRC").Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length);
        var names = new Regex(string.Join('|', words.Select(n => $@"(?<![a-z0-9]){Regex.Escape(n)}(?![a-z])").Append("remake")), RegexOptions.IgnoreCase);
        Assert.Matches(names, "[\"re4\"] =");
        Assert.Matches(names, "mb_adapter_darksouls3::factory");

        var allowed = File.ReadAllLines(Path.Combine(Repository, "host", "tests", "ModBridge.Runtime.Tests", "nomes-de-jogos.txt"))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split(' ', 2)).ToDictionary(p => p[1], p => int.Parse(p[0]));
        var found = new List<string>();
        foreach (var file in Sources())
        {
            var text = File.ReadAllText(file).ReplaceLineEndings("\n");
            if (file.EndsWith(".rs", StringComparison.Ordinal) && text.IndexOf("#[cfg(test)]\nmod ", StringComparison.Ordinal) is > 0 and var tests)
            {
                text = text[..tests];
            }
            else if (file.EndsWith("Cargo.toml", StringComparison.Ordinal) && text.IndexOf("dev-dependencies]", StringComparison.Ordinal) is > 0 and var dev)
            {
                text = text[..dev]; // os testes do bridge ainda usam o jogo de mentira de um conector
            }

            var lines = text.Split('\n').Select((l, i) => (Text: l.Trim(), Number: i + 1)).Where(l => !IsComment(l.Text) && names.IsMatch(Regex.Replace(l.Text, @"\s//.*$", string.Empty))).ToList();
            var name = Path.GetRelativePath(Repository, file).Replace('\\', '/');
            if (lines.Count > allowed.GetValueOrDefault(name))
            {
                found.Add($"{name}: {lines.Count}, e o limite é {allowed.GetValueOrDefault(name)}\n" + string.Join('\n', lines.Select(l => $"    {l.Number}: {l.Text}")));
            }
        }

        Assert.True(found.Count == 0, "Ponha no manifesto do conector, e não no código:\n" + string.Join('\n', found));
    }

    /// <summary>O ModBridge sai sem mods. O que o pacote leva é conferido por tools/conferir-pacote.ps1, na montagem e no .exe publicado.</summary>
    [Fact]
    public void NoConnector_GoesInThePackage()
    {
        var include = new Regex(@"(Include|Link|Source)=""[^""]*(conectores|games(?![\\/]skyrim[\\/]esp)|adapters|mods)[\\/]", RegexOptions.IgnoreCase);
        Assert.Matches(include, "<None Include=\"..\\..\\..\\conectores\\**\\*\" />");
        var projects = Directory.GetFiles(Path.Combine(Repository, "host", "src"), "*.csproj", SearchOption.AllDirectories);
        Assert.True(projects.Length > 10);
        Assert.Empty(projects.Where(p => include.IsMatch(File.ReadAllText(p))).Select(Path.GetFileName));

        Assert.Contains("'conferir-pacote.ps1') $BundleDir", File.ReadAllText(Path.Combine(Repository, "tools", "publish.ps1")));
        Assert.Contains("conferir-pacote.ps1 $dentro", File.ReadAllText(Path.Combine(Repository, ".github", "workflows", "versao.yml")));
    }

    private static bool IsComment(string line) => new[] { "//", "*", "/*", "<!--", "#", "description" }.Any(s => line.StartsWith(s, StringComparison.Ordinal));

    private static IEnumerable<string> Sources()
    {
        string[] kinds = [".cs", ".js", ".css", ".html", ".xaml", ".csproj", ".rs", ".toml"];
        string[] skip = ["bin", "obj", "target", "tests", "examples", "monaco", "node_modules"];
        var pending = new Stack<string>(new[] { "host/src", "bridge/bridge-app", "bridge/crates" }.Select(p => Path.Combine(Repository, p)));
        var count = 0;
        while (pending.TryPop(out var folder))
        {
            foreach (var sub in Directory.EnumerateDirectories(folder).Where(d => !skip.Contains(Path.GetFileName(d))))
            {
                pending.Push(sub);
            }

            foreach (var file in Directory.EnumerateFiles(folder).Where(f => kinds.Contains(Path.GetExtension(f)) && Path.GetFileName(f) != "tests.rs"))
            {
                count++;
                yield return file;
            }
        }

        Assert.True(count > 300, $"só achei {count} arquivos");
    }
}
