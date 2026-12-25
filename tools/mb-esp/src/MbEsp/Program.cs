using System.Text;

namespace ModBridge.Esp;

/// <summary>
/// <c>mb-esp</c>: gera o <c>ModBridge.esp</c> a partir da descrição em texto e confere que o versionado bate.
/// Comandos: <c>build</c>, <c>verify</c>, <c>resolve</c>, <c>dump</c> (ver <c>tools/mb-esp/README.md</c>).
/// </summary>
internal static class Program
{
    private const string DefaultData = @"C:\Program Files (x86)\Steam\steamapps\common\Skyrim Special Edition\Data";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            if (args.Length < 2)
            {
                return Usage();
            }

            var opts = Options.Parse(args[2..]);
            return args[0] switch
            {
                "build" => Build(args[1], opts),
                "verify" => Verify(args[1], opts),
                "resolve" => Resolve(args[1], opts),
                "dump" => DumpFile(args[1], opts),
                _ => Usage(),
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException)
        {
            Console.Error.WriteLine($"mb-esp: erro: {ex.Message}");
            return 1;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("""
            uso:
              mb-esp build   <descrição.toml> [--out <arquivo.esp>] [--lock <vanilla.lock.toml>]
              mb-esp verify  <descrição.toml> [--esp <arquivo.esp>] [--lock <vanilla.lock.toml>] [--data <pasta Data>]
              mb-esp resolve <descrição.toml> [--data <pasta Data do Skyrim>] [--lock <vanilla.lock.toml>]
              mb-esp dump    <plugin.esp|esm> [--type NPC_,QUST] [--edid <trecho>] [--hex]
            """);
        return 2;
    }

    /// <summary>Gera os bytes do plugin a partir da descrição e da trava.</summary>
    public static byte[] Generate(string descPath, string lockPath)
    {
        var doc = Toml.Parse(File.ReadAllText(descPath));
        return EspWriter.Write(EspBuilder.Build(doc, FormLock.Load(lockPath)));
    }

    private static int Build(string desc, Options o)
    {
        var output = o.Get("out") ?? Path.ChangeExtension(desc, null);
        var bytes = Generate(desc, LockPath(desc, o));
        File.WriteAllBytes(output, bytes);
        Console.WriteLine($"mb-esp: {output} ({bytes.Length} bytes, SHA-256 {Sha(bytes)})");
        return 0;
    }

    private static int Verify(string desc, Options o)
    {
        var espPath = o.Get("esp") ?? Path.ChangeExtension(desc, null);
        var lockPath = LockPath(desc, o);
        var ok = true;
        if (o.Get("data") is { } data)
        {
            // Com o jogo instalado, confere também que a trava bate com os masters.
            var doc = Toml.Parse(File.ReadAllText(desc));
            var fresh = FormLock.Resolve(EspBuilder.CollectVanillaReferences(doc), Masters(doc, data)).Serialize();
            if (!File.Exists(lockPath) || Normalize(File.ReadAllText(lockPath)) != Normalize(fresh))
            {
                Console.Error.WriteLine($"mb-esp: {lockPath} não bate com os masters de {data} (rode `mb-esp resolve`)");
                ok = false;
            }
        }

        var expected = Generate(desc, lockPath);
        var actual = File.Exists(espPath) ? File.ReadAllBytes(espPath) : [];
        if (!expected.AsSpan().SequenceEqual(actual))
        {
            var diff = 0;
            while (diff < expected.Length && diff < actual.Length && expected[diff] == actual[diff])
            {
                diff++;
            }

            Console.Error.WriteLine(
                $"mb-esp: {espPath} não bate com {desc} (primeira diferença em 0x{diff:X}; esperado {expected.Length} bytes, " +
                $"achado {actual.Length}). Rode `mb-esp build`.");
            ok = false;
        }

        if (ok)
        {
            Console.WriteLine($"mb-esp: {espPath} confere com a descrição (SHA-256 {Sha(actual)})");
        }

        return ok ? 0 : 1;
    }

    private static int Resolve(string desc, Options o)
    {
        var doc = Toml.Parse(File.ReadAllText(desc));
        var data = o.Get("data") ?? Environment.GetEnvironmentVariable("SKYRIM_DATA") ?? DefaultData;
        var refs = EspBuilder.CollectVanillaReferences(doc);
        var fl = FormLock.Resolve(refs, Masters(doc, data));
        var lockPath = LockPath(desc, o);
        File.WriteAllText(lockPath, fl.Serialize(), new UTF8Encoding(false));
        Console.WriteLine($"mb-esp: {fl.Forms.Count} formas vanilla travadas em {lockPath}");
        foreach (var (edid, form) in fl.Forms)
        {
            Console.WriteLine($"  {edid,-32} {form}");
        }

        return 0;
    }

    private static int DumpFile(string path, Options o)
    {
        var types = o.Get("type") is { } t ? new HashSet<string>(t.Split(',')) : null;
        var plugin = EspReader.Read(path, types);
        var filter = o.Get("edid");
        if (types is null && filter is null)
        {
            Console.Write(Dump.Records([plugin.Header], o.Has("hex")));
        }

        var records = plugin.AllRecords()
            .Where(r => filter is null || (r.EditorId ?? string.Empty).Contains(filter, StringComparison.OrdinalIgnoreCase));
        Console.Write(Dump.Records(records, o.Has("hex")));
        return 0;
    }

    private static IEnumerable<string> Masters(TomlTable doc, string data) =>
        doc.OptTable("plugin")!.List("masters").Cast<string>().Select(m => Path.Combine(data, m));

    private static string LockPath(string desc, Options o) =>
        o.Get("lock") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(desc))!, "vanilla.lock.toml");

    private static string Normalize(string s) => s.Replace("\r\n", "\n");

    private static string Sha(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class Options
    {
        private readonly Dictionary<string, string?> _values = [];

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"argumento inesperado: {args[i]}");
                }

                var key = args[i][2..];
                var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                o._values[key] = hasValue ? args[++i] : null;
            }

            return o;
        }

        public string? Get(string key) => _values.GetValueOrDefault(key);

        public bool Has(string key) => _values.ContainsKey(key);
    }
}
