using System.Security.Cryptography;
using System.Text.Json;

namespace ModBridge.Installers;

/// <summary>
/// O que o ModBridge pôs na pasta das DLLs do jogo (<c>modbridge-install.json</c>), com o hash de cada arquivo. Só o que está aqui, com um
/// dos hashes anotados, pode ser trocado ou apagado. É gravado <b>antes</b> da cópia, com <see cref="Pending"/>: se ela parar no
/// meio, a próxima instalação ou remoção ainda sabe o que é nosso.
/// </summary>
internal sealed class DllManifest
{
    /// <summary>Nome do manifesto, ao lado das DLLs.</summary>
    public const string FileName = "modbridge-install.json";

    /// <summary>Manifesto do <c>modbridge-conectores/conectores/cyberpunk2077/scripts/deploy-dev.ps1</c>: <c>{ "arquivo.dll": "HASH" }</c>.</summary>
    public const string DevFileName = "modbridge-dev.json";

    /// <summary>Final das cópias temporárias.</summary>
    public const string TempSuffix = ".modbridge-tmp";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Versão do formato.</summary>
    public int Schema { get; set; } = 1;

    /// <summary>Versão do ModBridge que instalou.</summary>
    public string? Version { get; set; }

    /// <summary>Quando (UTC).</summary>
    public DateTime InstalledAt { get; set; }

    /// <summary>Versão do executável do jogo naquele dia.</summary>
    public string? GameVersion { get; set; }

    /// <summary>A cópia começou e não terminou.</summary>
    public bool Pending { get; set; }

    /// <summary>Arquivos.</summary>
    public List<Entry> Files { get; set; } = [];

    /// <summary>Veio do <c>deploy-dev.ps1</c>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FromDev { get; private set; }

    /// <summary>Um arquivo nosso.</summary>
    public sealed class Entry
    {
        /// <summary>Nome, sem pasta.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>SHA-256 do que foi copiado.</summary>
        public string Sha256 { get; set; } = string.Empty;

        /// <summary>Hashes de versões nossas que ainda podem estar lá (atualização que parou no meio).</summary>
        public List<string> Older { get; set; } = [];

        /// <summary>O conteúdo é nosso?</summary>
        public bool Owns(string hash) => Same(Sha256, hash) || Older.Any(o => Same(o, hash));

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A entrada de um arquivo, ou nulo.</summary>
    public Entry? Find(string name) => Files.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Lê o nosso manifesto; sem ele, o do <c>deploy-dev.ps1</c>. Nulo = nenhum que dê para ler.</summary>
    public static DllManifest? Load(string bin)
    {
        var own = Read(Path.Combine(bin, FileName), text => JsonSerializer.Deserialize<DllManifest>(text, s_json));
        var dev = Read(Path.Combine(bin, DevFileName), text => new DllManifest
        {
            FromDev = true,
            InstalledAt = File.GetLastWriteTimeUtc(Path.Combine(bin, DevFileName)),
            Files = [.. (JsonSerializer.Deserialize<Dictionary<string, string>>(text) ?? []).Select(p => new Entry { Name = p.Key, Sha256 = p.Value })],
        });
        if (own is null || dev is null)
        {
            return own ?? dev;
        }

        // Os dois: a troca do manifesto de desenvolvimento pelo nosso parou no meio.
        foreach (var file in dev.Files)
        {
            if (own.Find(file.Name) is { } mine)
            {
                mine.Older.Add(file.Sha256);
            }
            else
            {
                own.Files.Add(file);
            }
        }

        return own;
    }

    /// <summary>Grava de uma vez (arquivo temporário e troca).</summary>
    public void Save(string bin)
    {
        var path = Path.Combine(bin, FileName);
        var temp = path + TempSuffix;
        File.WriteAllText(temp, JsonSerializer.Serialize(this, s_json));
        File.Move(temp, path, overwrite: true);
    }

    private static DllManifest? Read(string path, Func<string, DllManifest?> parse)
    {
        try
        {
            if (!File.Exists(path) || parse(File.ReadAllText(path)) is not { } manifest)
            {
                return null;
            }

            // Só nomes simples de DLL: o manifesto decide o que é apagado e não pode apontar para fora da pasta.
            manifest.Files = [.. (manifest.Files ?? []).Where(f => f is { Name.Length: > 0, Sha256.Length: 64 } && IsPlainDll(f.Name))];
            foreach (var file in manifest.Files)
            {
                file.Older ??= [];
            }

            return manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Nome de DLL sem pasta?</summary>
    internal static bool IsPlainDll(string name) =>
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>SHA-256 lido agora, sem cache: decide o que pode ser trocado ou apagado.</summary>
    public static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
