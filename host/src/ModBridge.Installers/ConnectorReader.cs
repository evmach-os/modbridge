using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModBridge.Installers;

/// <summary>
/// Lê e confere o <c>manifest.json</c> de um conector. O arquivo é só dados: nada dele roda, e todo nome de arquivo ou pasta tem de ficar
/// dentro da pasta do jogo. Campo desconhecido é ignorado; campo errado recusa o manifesto inteiro, com o motivo.
/// </summary>
public static partial class ConnectorReader
{
    /// <summary>O formato do manifesto que este ModBridge lê.</summary>
    public const int Format = 1;

    /// <summary>O protocolo que o bridge deste ModBridge fala (o <c>PROTOCOL_MINOR</c> do <c>mb-proto</c>).</summary>
    public const int Protocol = 15;

    /// <summary>Nome do arquivo, na raiz da pasta do conector.</summary>
    public const string FileName = "manifest.json";

    /// <summary>Os jeitos de instalar que este ModBridge conhece.</summary>
    internal static readonly string[] Kinds = ["dll", "fabric", "skse", "none"];

    private const int MaxFile = 256 * 1024;
    private const int MaxArt = 128 * 1024;

    /// <summary>As DLLs do Windows que um jogo costuma carregar da própria pasta: a proxy só pode ter um destes nomes.</summary>
    private static readonly string[] s_proxies = ["dinput8.dll", "hid.dll", "version.dll", "winmm.dll", "dxgi.dll", "d3d9.dll", "d3d11.dll", "xinput1_3.dll", "xinput1_4.dll", "xinput9_1_0.dll"];

    /// <summary>As partes do <c>vr.toml</c> em que um jogo pode guardar uma escolha.</summary>
    private static readonly string[] s_sections = ["comfort"];

    /// <summary>Lê o manifesto de uma pasta. Um dos dois é nulo: o manifesto ou o motivo da recusa.</summary>
    /// <param name="folder">A pasta do conector.</param>
    /// <param name="modBridge">Versão deste ModBridge; <c>0.0.0</c> = de desenvolvimento, que aceita qualquer <c>needs.modbridge</c>.</param>
    public static (ConnectorManifest? Manifest, string? Refusal) Read(string folder, string modBridge)
    {
        try
        {
            var file = new FileInfo(Path.Combine(folder, FileName));
            if (!file.Exists)
            {
                return (null, $"Falta o {FileName}.");
            }

            if (file.Length > MaxFile)
            {
                return (null, $"O {FileName} é grande demais.");
            }

            using var json = JsonDocument.Parse(File.ReadAllBytes(file.FullName), new JsonDocumentOptions { MaxDepth = 16 });
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, $"O {FileName} precisa ser um objeto.");
            }

            return (Read(new Field(json.RootElement, string.Empty), folder, modBridge), null);
        }
        catch (TooNewException ex)
        {
            return (null, ex.Message);
        }
        catch (RefusedException ex)
        {
            return (null, "Manifesto recusado: " + char.ToLowerInvariant(ex.Message[0]) + ex.Message[1..]);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return (null, $"O {FileName} não é um JSON válido.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, $"Não foi possível ler o {FileName}: {ex.Message}");
        }
    }

    /// <summary>O manifesto que veio no catálogo, sem pasta; nulo = não vale aqui.</summary>
    internal static ConnectorManifest? FromCatalog(string json, string modBridge)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return Read(new Field(document.RootElement, string.Empty), string.Empty, modBridge);
        }
        catch (Exception ex) when (ex is RefusedException or TooNewException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static ConnectorManifest Read(Field root, string folder, string modBridge)
    {
        // O formato e o que ele precisa vêm antes: num manifesto mais novo, o resto pode ter mudado.
        var format = root.Number("format", 1, int.MaxValue);
        var needs = Needs(root.Child("needs"), format, format > Format ? string.Empty : root.Child("install").Text("kind", 20));
        if (needs.WhyNot(modBridge) is { } tooNew)
        {
            throw new TooNewException(tooNew);
        }

        var version = root.Text("connector", 40, ConnectorShape());
        var id = NotReserved(root, "id", root.Text("id", 64, IdShape()));
        var game = NotReserved(root, "game", root.Text("game", 32, GameShape(), id));

        var install = root.Child("install");
        var dll = needs.Kind == "dll" ? Dll(install) : (Proxy: string.Empty, Mod: string.Empty, Programs: []);
        var supports = root.Child("supports");
        var texts = root.Child("texts");
        return new ConnectorManifest
        {
            Id = id,
            Game = game,
            Name = root.Text("name", 80),
            Version = version,
            Kind = needs.Kind,
            Source = folder,
            Find = Find(root.Child("find"), dll.Proxy.Length > 0 ? install.Path("to", oneName: false) : string.Empty),
            StartsAtRoot = install.Flag("startsAtRoot"),
            Versions = root.List("versions", 32, (list, name) =>
            {
                var v = list.Child(name);
                return new ConnectorVersion(v.Text("label", 40), v.Has("stamp") ? v.Text("stamp", 20, StampShape()) : null);
            }),
            Proxy = dll.Proxy,
            Mod = dll.Mod,
            Programs = dll.Programs,
            AsksBeforeInstall = install.Flag("asks"),
            NoPackage = install.Optional("noPackage", 300),
            SavePattern = root.Child("saves").Text("pattern", 20, PatternShape(), dll.Proxy.Length > 0 ? null : string.Empty),
            Vr = supports.Flag("vr"),
            VrInProgress = InProgress(supports),
            Coop = supports.Flag("coop"),
            Progress = supports.Number("progress", 0, 4, 0),
            Abilities = supports.Has("abilities") ? supports.List("abilities", 200, (list, name) => list.Text(name, 60, AbilityShape())) : [],
            Words = root.Has("words") ? root.List("words", 20, (list, name) => list.Text(name, 40)) : [],
            Gallery = root.Flag("gallery"),
            Choices = Choices(root),
            Notice = root.Text("notice", 1000, missing: dll.Proxy.Length > 0 ? null : string.Empty),
            NoticeTitle = texts.Optional("noticeTitle", 80),
            InstalledText = texts.Optional("installed", 300),
            RemovedText = texts.Optional("removed", 300),
            KeptText = texts.Optional("kept", 300),
            Screen = Screen(root.Child("screen"), folder, dll.Proxy.Length > 0 ? null : string.Empty),
        };
    }

    /// <summary>Um aviso sobre um VR que o jogo não tem seria erro de quem escreveu o manifesto.</summary>
    private static bool InProgress(Field supports) => supports.Flag("vrInProgress")
        && (supports.Flag("vr") ? true : throw supports.Wrong("vrInProgress", "só vale com \"vr\": true"));

    private static (string Proxy, string Mod, IReadOnlyList<string> Programs) Dll(Field install)
    {
        var proxy = install.FileName("proxy", ".dll");
        if (!s_proxies.Contains(proxy, StringComparer.OrdinalIgnoreCase))
        {
            throw install.Wrong("proxy", "não é uma DLL do Windows que um jogo carrega da própria pasta");
        }

        var files = install.List("files", 16, (f, name) => f.FileName(name, ".dll", ".exe"));
        var ours = files.Where(f => !Same(f, proxy)).ToList();
        if (ours.Count == files.Count)
        {
            throw install.Wrong("files", $"precisa ter a {proxy}");
        }

        // Só nomes nossos: um manifesto não pode pôr na pasta do jogo um arquivo que se passe por outro.
        if (ours.Find(f => !f.StartsWith("modbridge", StringComparison.OrdinalIgnoreCase)) is { } strange)
        {
            throw install.Wrong("files", $"\"{strange}\" não começa com \"modbridge\"");
        }

        var dlls = ours.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).ToList();
        return dlls.Count == 1 && ours.Distinct(StringComparer.OrdinalIgnoreCase).Count() == ours.Count
            ? (proxy, dlls[0], [.. ours.Where(f => !Same(f, dlls[0]))])
            : throw install.Wrong("files", "precisa ter uma DLL do ModBridge, e nenhum nome repetido");
    }

    /// <summary>O que um conector pede. No manifesto, o formato e o jeito de instalar moram fora de <c>needs</c>.</summary>
    internal static ConnectorNeeds Needs(Field needs, int? format = null, string? kind = null) => new(
        format ?? needs.Number("format", 1, int.MaxValue),
        needs.Number("protocol", 1, int.MaxValue, 1),
        needs.Text("modbridge", 20, VersionShape(), "0.0.0"),
        kind ?? needs.Text("kind", 20));

    /// <summary>Como achar o jogo.</summary>
    internal static GameFind Find(Field find, string to) => find.Has("appData")
        ? new GameFind(string.Empty, string.Empty, string.Empty, to, find.Path("appData", oneName: true))
        : new GameFind(find.Text("steam", 12, DigitsShape()), find.Path("folder", oneName: true), find.FileName("exe", ".exe"), to);

    private static GameScreen Screen(Field screen, string folder, string? missing)
    {
        var screenDefaults = new GameScreen(string.Empty, string.Empty, string.Empty);
        return new GameScreen(
            screen.Text("note", 1000, missing: missing),
            screen.Text("dlss", 1000, missing: missing),
            screen.Text("frames", 1000, missing: missing),
            screen.Optional("play", 40) ?? screenDefaults.Play,
            screen.Optional("installAndPlay", 40) ?? screenDefaults.InstallAndPlay,
            screen.Optional("dlssFill", 1000),
            screen.Flag("fill"),
            !screen.Has("latency") || screen.Flag("latency"),
            screen.Optional("removing", 300),
            screen.Has("art") ? Art(screen, folder) : null);
    }

    /// <summary>O desenho vira <c>data:</c>: numa <c>img</c>, um SVG não roda código nem busca nada fora.</summary>
    private static string Art(Field screen, string folder)
    {
        if (folder.Length == 0)
        {
            // Do catálogo: a CI pôs o desenho dentro do próprio manifesto.
            return screen.Text("art", 2 * MaxArt, DataShape());
        }

        var name = screen.FileName("art", ".svg", ".png");

        var file = new FileInfo(Path.Combine(folder, name));
        if (!file.Exists || file.Length > MaxArt)
        {
            throw screen.Wrong("art", file.Exists ? "aponta para um desenho grande demais" : "aponta para um arquivo que não existe");
        }

        var type = name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? "svg+xml" : "png";
        return $"data:image/{type};base64,{Convert.ToBase64String(File.ReadAllBytes(file.FullName))}";
    }

    private static IReadOnlyList<GameChoice> Choices(Field root)
    {
        if (!root.Has("choices"))
        {
            return [];
        }

        var choices = root.List("choices", 60, (list, name) =>
        {
            var c = list.Child(name);
            var key = c.Text("key", 32, KeyShape());
            var label = c.Text("name", 80);
            var hint = c.Optional("hint", 500) ?? string.Empty;
            var group = c.Optional("group", 80);
            var section = c.Optional("section", 20);
            if (section is not null && !s_sections.Contains(section, StringComparer.Ordinal))
            {
                throw c.Wrong("section", "não é uma parte das escolhas que um jogo pode usar");
            }

            if (c.Has("usualKey"))
            {
                return new GameChoice(key, label, hint, [new(c.Number("usualKey", 1, 254).ToString(System.Globalization.CultureInfo.InvariantCulture), string.Empty)], AnyKey: true, group, section);
            }

            var options = c.List("values", 40, (values, n) =>
            {
                if (values.IsText(n))
                {
                    var plain = values.Text(n, 32, ValueShape());
                    return new GameChoiceOption(plain, plain);
                }

                var v = values.Child(n);
                return new GameChoiceOption(v.Text("value", 32, ValueShape()), v.Text("name", 80));
            });
            return new GameChoice(key, label, hint, options, Group: group, Section: section);
        });
        return choices.DistinctBy(c => c.Key).Count() == choices.Count ? choices : throw root.Wrong("choices", "tem uma escolha repetida");
    }

    /// <summary>O manifesto pode estar certo; este ModBridge é que é antigo para ele.</summary>
    private sealed class TooNewException(string reason) : Exception(reason);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>O nome vira pasta: <c>con</c> e parecidos são do Windows.</summary>
    internal static string NotReserved(Field at, string field, string name) =>
        Field.ReservedShape().IsMatch(name) ? throw at.Wrong(field, "é um nome que o Windows não deixa usar") : name;

    [GeneratedRegex(@"\A[a-z0-9]+\z")]
    internal static partial Regex IdShape();

    [GeneratedRegex(@"\A[a-z0-9]+(-[a-z0-9]+)*\z")]
    internal static partial Regex GameShape();

    [GeneratedRegex(@"\A\d+\.\d+\.\d+\z")]
    private static partial Regex VersionShape();

    [GeneratedRegex(@"\A\d{1,6}\.\d{1,6}\.\d{1,6}(-beta\.\d{1,6})?\z")]
    internal static partial Regex ConnectorShape();

    [GeneratedRegex(@"\A[0-9]+\z")]
    private static partial Regex DigitsShape();

    [GeneratedRegex(@"\A[0-9A-F]{8}-[0-9A-F]{1,8}\z")]
    private static partial Regex StampShape();

    [GeneratedRegex(@"\Adata:image/(svg\+xml|png);base64,[A-Za-z0-9+/=]+\z")]
    private static partial Regex DataShape();

    [GeneratedRegex(@"\A\*\.[A-Za-z0-9]+\z")]
    private static partial Regex PatternShape();

    [GeneratedRegex(@"\A[a-z_]+(\.[a-z_]+)+\z")]
    private static partial Regex AbilityShape();

    [GeneratedRegex(@"\A[a-z][a-z0-9_]*\z")]
    private static partial Regex KeyShape();

    [GeneratedRegex(@"\A[A-Za-z0-9_.-]+\z")]
    private static partial Regex ValueShape();
}
