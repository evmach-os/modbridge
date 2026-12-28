using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModBridge.Installers;

/// <summary>
/// Íris e Kael no jogo. Os pacotes usam partes do corpo do próprio jogo, então não vêm prontos: o <c>mb-archive</c> os monta aqui,
/// na instalação, em <c>archive\pc\mod</c>. O que montamos fica em <c>bin\x64\modbridge-people.json</c>, com o hash; só isso pode
/// ser trocado ou apagado. Uma falha aqui não impede o resto da instalação.
/// </summary>
internal sealed class CyberpunkPeople
{
    /// <summary>Anotação do que foi montado, em <c>bin\x64</c>.</summary>
    public const string FileName = "modbridge-people.json";

    private const string Tool = "mb-archive.exe";
    private static readonly TimeSpan s_limit = TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly ConcurrentDictionary<(string Path, long Size, DateTime Changed), string> s_hashes = new();

    /// <summary>De que ferramenta, modelos e jogo eles vieram. Mudou = montar de novo.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>A última montagem falhou: só repete quando a pessoa instalar de novo.</summary>
    public bool Failed { get; set; }

    /// <summary>A pasta <c>archive\pc\mod</c> não existia.</summary>
    public bool OwnFolder { get; set; }

    /// <summary>Os pacotes.</summary>
    public List<CyberpunkManifest.Entry> Files { get; set; } = [];

    /// <summary>Monta um pacote: ferramenta, jogo, nome, modelo e destino. Nulo = certo; senão, o motivo.</summary>
    public delegate string? Builder(string tool, string game, string who, string model, string output);

    private static string Folder(string game) => Path.Combine(game, "archive", "pc", "mod");

    private static string Note(string game) => Path.Combine(game, "bin", "x64", FileName);

    private static string Archive(string who) => $"modbridge_{who}.archive";

    private static string Source(string payload) => Path.Combine(payload, "pessoas");

    private static List<string> Models(string payload) =>
        File.Exists(Path.Combine(Source(payload), Tool))
            ? [.. Directory.EnumerateFiles(Source(payload), "*.glb").Order(StringComparer.OrdinalIgnoreCase)]
            : [];

    private static CyberpunkPeople? Load(string game)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<CyberpunkPeople>(File.ReadAllText(Note(game)), s_json);

            // O arquivo pode ter sido mexido: nenhum nome sai da pasta.
            saved?.Files.RemoveAll(f => Path.GetFileName(f.Name) != f.Name || !f.Name.StartsWith("modbridge_", StringComparison.OrdinalIgnoreCase));
            return saved;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Save(string game)
    {
        var temp = Note(game) + CyberpunkManifest.TempSuffix;
        File.WriteAllText(temp, JsonSerializer.Serialize(this, s_json));
        File.Move(temp, Note(game), overwrite: true);
    }

    private static string KeyOf(string payload, string game, string? gameVersion)
    {
        var text = new StringBuilder(gameVersion).Append(Directory.Exists(Path.Combine(game, "archive", "pc", "ep1")) ? "|ep1" : "|base");
        foreach (var path in Models(payload).Prepend(Path.Combine(Source(payload), Tool)))
        {
            var file = new FileInfo(path);
            text.Append('|').Append(file.Name).Append(s_hashes.GetOrAdd((path, file.Length, file.LastWriteTimeUtc), k => CyberpunkManifest.Hash(k.Path)));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Quem já está no jogo (<c>iris</c>, <c>kael</c>).</summary>
    public static IReadOnlyList<string> Ready(string game) =>
        [.. (Load(game)?.Files ?? []).Where(f => File.Exists(Path.Combine(Folder(game), f.Name)))
            .Select(f => Path.GetFileNameWithoutExtension(f.Name)["modbridge_".Length..])];

    /// <summary>Falta montar, ou o que está lá é de outra versão?</summary>
    public static bool Stale(string payload, string game, string? gameVersion)
    {
        var models = Models(payload);
        if (models.Count == 0)
        {
            return false;
        }

        var saved = Load(game);
        return saved?.Key != KeyOf(payload, game, gameVersion) || (!saved.Failed && Ready(game).Count < models.Count);
    }

    /// <summary>Monta e troca os pacotes. Devolve o aviso para a pessoa, ou nulo.</summary>
    public static string? Install(string payload, string game, string? gameVersion, Builder? build)
    {
        var models = Models(payload);
        if (models.Count == 0)
        {
            return null;
        }

        var folder = Folder(game);
        var before = Load(game);
        var next = new CyberpunkPeople
        {
            Key = KeyOf(payload, game, gameVersion),
            OwnFolder = before?.OwnFolder ?? !Directory.Exists(folder),
            Files = before?.Files ?? [],
        };
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var model in models)
            {
                var who = Path.GetFileNameWithoutExtension(model).ToLowerInvariant();
                var path = Path.Combine(folder, Archive(who));
                var old = next.Files.Find(f => string.Equals(f.Name, Archive(who), StringComparison.OrdinalIgnoreCase));
                if (File.Exists(path) && old?.Owns(CyberpunkManifest.Hash(path)) != true)
                {
                    throw new IOException($"{Archive(who)} já existe e não é o que montamos.");
                }

                // Sem o final .archive o jogo não abre a cópia pela metade.
                var temp = path + CyberpunkManifest.TempSuffix;
                if ((build ?? Run)(Path.Combine(Source(payload), Tool), game, who, model, temp) is { } why)
                {
                    File.Delete(temp);
                    throw new IOException(why);
                }

                var entry = new CyberpunkManifest.Entry
                {
                    Name = Archive(who),
                    Sha256 = CyberpunkManifest.Hash(temp),
                    Older = old is null ? [] : [old.Sha256, .. old.Older],
                };
                next.Files.RemoveAll(f => f == old);
                next.Files.Add(entry);
                next.Save(game);
                File.Move(temp, path, overwrite: true);
                entry.Older = [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            next.Failed = true;
            next.Save(game);
            return "Íris e Kael ficaram de fora desta vez, e no lugar vem gente da cidade: " + ex.Message;
        }

        next.Save(game);
        return null;
    }

    /// <summary>Tira os pacotes que montamos e não mudaram.</summary>
    public static void Remove(string game)
    {
        if (Load(game) is not { } saved)
        {
            return;
        }

        var folder = Folder(game);
        foreach (var file in saved.Files)
        {
            var path = Path.Combine(folder, file.Name);
            File.Delete(path + CyberpunkManifest.TempSuffix);
            if (File.Exists(path) && file.Owns(CyberpunkManifest.Hash(path)))
            {
                File.Delete(path);
            }
        }

        if (saved.OwnFolder && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }

        File.Delete(Note(game));
    }

    private static string? Run(string tool, string game, string who, string model, string output)
    {
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var arg in new[] { "--game", game, "person", who, model, output })
        {
            start.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return "a montagem não abriu.";
            }

            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(s_limit))
            {
                process.Kill();
                process.WaitForExit();
                return "a montagem demorou demais.";
            }

            return process.ExitCode == 0 ? null : error.GetAwaiter().GetResult().Trim();
        }
        catch (Win32Exception ex)
        {
            return ex.Message;
        }
    }
}
