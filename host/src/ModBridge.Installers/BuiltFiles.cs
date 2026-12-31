using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModBridge.Installers;

/// <summary>
/// O que só pode ser montado no computador da pessoa, porque usa partes do próprio jogo: a ferramenta do conector faz um arquivo para cada
/// modelo dele, na instalação (<see cref="ConnectorBuild"/>). O que montamos fica anotado ao lado das DLLs, com o hash; só isso pode ser
/// trocado ou apagado. Uma falha aqui não impede o resto da instalação.
/// </summary>
internal sealed class BuiltFiles
{
    /// <summary>A anotação. O nome é o das versões que já estão instaladas.</summary>
    public const string FileName = "modbridge-people.json";

    private const string Prefix = "modbridge_";
    private static readonly TimeSpan s_limit = TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly ConcurrentDictionary<(string Path, long Size, DateTime Changed), string> s_hashes = new();

    /// <summary>De que ferramenta, modelos e jogo eles vieram. Mudou = montar de novo.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>A última montagem falhou: só repete quando a pessoa instalar de novo.</summary>
    public bool Failed { get; set; }

    /// <summary>A pasta de destino não existia.</summary>
    public bool OwnFolder { get; set; }

    /// <summary>Os arquivos.</summary>
    public List<DllManifest.Entry> Files { get; set; } = [];

    /// <summary>Monta um arquivo: a ferramenta e o que dizer a ela. Nulo = certo; senão, o motivo.</summary>
    public delegate string? Builder(string tool, IReadOnlyList<string> arguments);

    /// <summary>Onde tudo isto acontece.</summary>
    /// <param name="Build">O que montar.</param>
    /// <param name="Game">A pasta do jogo.</param>
    /// <param name="Bin">A das DLLs.</param>
    public sealed record Place(ConnectorBuild Build, string Game, string Bin)
    {
        internal string Folder => Path.Combine(Game, Build.To);

        internal string Note => Path.Combine(Bin, FileName);

        internal string NameOf(string who) => Prefix + who + Build.Extension;
    }

    private static List<string> Models(Place at, string payload)
    {
        var from = Path.Combine(payload, at.Build.From);
        return File.Exists(Path.Combine(payload, at.Build.Tool)) && Directory.Exists(from)
            ? [.. Directory.EnumerateFiles(from, "*" + at.Build.Models).Order(StringComparer.OrdinalIgnoreCase)]
            : [];
    }

    private static BuiltFiles? Load(Place at)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<BuiltFiles>(File.ReadAllText(at.Note), s_json);

            // O arquivo pode ter sido mexido: nenhum nome sai da pasta.
            saved?.Files.RemoveAll(f => Path.GetFileName(f.Name) != f.Name || !f.Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase));
            return saved;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Save(Place at)
    {
        var temp = at.Note + DllManifest.TempSuffix;
        File.WriteAllText(temp, JsonSerializer.Serialize(this, s_json));
        File.Move(temp, at.Note, overwrite: true);
    }

    private static string KeyOf(Place at, string payload, string? gameVersion)
    {
        var text = new StringBuilder(gameVersion).Append(at.Build.Expansion is { } more ? Directory.Exists(Path.Combine(at.Game, more)) ? "|ep1" : "|base" : string.Empty);
        foreach (var path in Models(at, payload).Prepend(Path.Combine(payload, at.Build.Tool)))
        {
            var file = new FileInfo(path);
            text.Append('|').Append(file.Name).Append(s_hashes.GetOrAdd((path, file.Length, file.LastWriteTimeUtc), k => DllManifest.Hash(k.Path)));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>O que já está no jogo, pelo nome do modelo.</summary>
    public static IReadOnlyList<string> Ready(Place at) =>
        [.. (Load(at)?.Files ?? []).Where(f => File.Exists(Path.Combine(at.Folder, f.Name)))
            .Select(f => Path.GetFileNameWithoutExtension(f.Name)[Prefix.Length..])];

    /// <summary>Falta montar, ou o que está lá é de outra versão?</summary>
    public static bool Stale(Place at, string payload, string? gameVersion)
    {
        var models = Models(at, payload);
        if (models.Count == 0)
        {
            return false;
        }

        var saved = Load(at);
        return saved?.Key != KeyOf(at, payload, gameVersion) || (!saved.Failed && Ready(at).Count < models.Count);
    }

    /// <summary>Monta e troca os arquivos. Devolve o aviso para a pessoa, ou nulo.</summary>
    public static string? Install(Place at, string payload, string? gameVersion, Builder? build)
    {
        var models = Models(at, payload);
        if (models.Count == 0)
        {
            return null;
        }

        var folder = at.Folder;
        var before = Load(at);
        var next = new BuiltFiles
        {
            Key = KeyOf(at, payload, gameVersion),
            OwnFolder = before?.OwnFolder ?? !Directory.Exists(folder),
            Files = before?.Files ?? [],
        };
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var model in models)
            {
                var who = Path.GetFileNameWithoutExtension(model).ToLowerInvariant();
                var path = Path.Combine(folder, at.NameOf(who));
                var old = next.Files.Find(f => string.Equals(f.Name, at.NameOf(who), StringComparison.OrdinalIgnoreCase));
                if (File.Exists(path) && old?.Owns(DllManifest.Hash(path)) != true)
                {
                    throw new IOException($"{at.NameOf(who)} já existe e não é o que montamos.");
                }

                // Sem o final certo o jogo não abre a cópia pela metade.
                var temp = path + DllManifest.TempSuffix;
                var arguments = at.Build.Arguments.Select(a => a switch { "{game}" => at.Game, "{name}" => who, "{source}" => model, "{output}" => temp, _ => a }).ToList();
                if ((build ?? Run)(Path.Combine(payload, at.Build.Tool), arguments) is { } why)
                {
                    File.Delete(temp);
                    throw new IOException(why);
                }

                var entry = new DllManifest.Entry
                {
                    Name = at.NameOf(who),
                    Sha256 = DllManifest.Hash(temp),
                    Older = old is null ? [] : [old.Sha256, .. old.Older],
                };
                next.Files.RemoveAll(f => f == old);
                next.Files.Add(entry);
                next.Save(at);
                File.Move(temp, path, overwrite: true);
                entry.Older = [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            next.Failed = true;
            next.Save(at);
            return at.Build.Failed + " " + ex.Message;
        }

        next.Save(at);
        return null;
    }

    /// <summary>Tira os arquivos que montamos e não mudaram.</summary>
    public static void Remove(Place at)
    {
        if (Load(at) is not { } saved)
        {
            return;
        }

        var folder = at.Folder;
        foreach (var file in saved.Files)
        {
            var path = Path.Combine(folder, file.Name);
            File.Delete(path + DllManifest.TempSuffix);
            if (File.Exists(path) && file.Owns(DllManifest.Hash(path)))
            {
                File.Delete(path);
            }
        }

        if (saved.OwnFolder && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }

        File.Delete(at.Note);
    }

    private static string? Run(string tool, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var arg in arguments)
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
