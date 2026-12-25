using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModBridge.Installers;

/// <summary>
/// <c>Plugins.txt</c> do Skyrim SE (<c>%LOCALAPPDATA%\Skyrim Special Edition\Plugins.txt</c>): uma linha por plugin que não
/// é oficial, <c>*Nome.esp</c> = ativo, sem <c>*</c> = inativo, <c>#</c> = comentário. O arquivo é lido e gravado em
/// Latin-1, que devolve os bytes exatamente como estavam (o jogo grava em ANSI), e com CRLF.
/// </summary>
internal static class SkyrimPluginsTxt
{
    private static readonly Encoding s_latin1 = Encoding.Latin1;

    /// <summary>O plugin está listado e ativo (<c>*Nome</c>)?</summary>
    public static bool IsActive(string pluginsFile, string plugin)
    {
        if (!File.Exists(pluginsFile))
        {
            return false;
        }

        try
        {
            return File.ReadAllLines(pluginsFile, s_latin1)
                .Any(l => l.TrimStart().StartsWith('*') && SameName(l, plugin));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Ativa o plugin: troca <c>Nome</c> por <c>*Nome</c> se ele já estiver listado (sem duplicar) ou acrescenta
    /// <c>*Nome</c> no fim. Cria a pasta e o arquivo se o jogo nunca foi aberto. Devolve se o arquivo mudou.
    /// </summary>
    public static bool Activate(string pluginsFile, string plugin)
    {
        var lines = Read(pluginsFile);
        var changed = false;
        var found = false;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!SameName(lines[i], plugin))
            {
                continue;
            }

            if (found)
            {
                // Linha repetida (outra ferramenta duplicou): fica só a primeira.
                lines.RemoveAt(i--);
                changed = true;
                continue;
            }

            found = true;
            var active = "*" + plugin;
            if (!string.Equals(lines[i], active, StringComparison.Ordinal))
            {
                lines[i] = active;
                changed = true;
            }
        }

        if (!found)
        {
            lines.Add("*" + plugin);
            changed = true;
        }

        if (changed)
        {
            Write(pluginsFile, lines);
        }

        return changed;
    }

    /// <summary>Tira o plugin da lista (ativo ou não). Devolve se o arquivo mudou.</summary>
    public static bool Remove(string pluginsFile, string plugin)
    {
        if (!File.Exists(pluginsFile))
        {
            return false;
        }

        var lines = Read(pluginsFile);
        var removed = lines.RemoveAll(l => SameName(l, plugin));
        if (removed > 0)
        {
            Write(pluginsFile, lines);
        }

        return removed > 0;
    }

    private static bool SameName(string line, string plugin)
    {
        var t = line.Trim();
        if (t.StartsWith('#'))
        {
            return false;
        }

        return string.Equals(t.TrimStart('*').Trim(), plugin, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> Read(string path) =>
        File.Exists(path) ? [.. File.ReadAllLines(path, s_latin1)] : [];

    private static void Write(string path, List<string> lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = lines.Count == 0 ? string.Empty : string.Join("\r\n", lines) + "\r\n";
        File.WriteAllText(path, text, s_latin1);
    }
}

/// <summary>
/// Leitura e escrita mínimas de um INI do Skyrim (<c>[Seção]</c>, <c>chave=valor</c>, comentários <c>;</c>/<c>#</c>),
/// preservando o resto do arquivo. Seções e chaves sem diferenciar maiúsculas, como o jogo.
/// </summary>
internal static class SkyrimIni
{
    private static readonly Encoding s_latin1 = Encoding.Latin1;

    /// <summary>Valor da chave na seção, ou nulo (arquivo, seção ou chave ausente).</summary>
    public static string? Get(string file, string section, string key)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(file, s_latin1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        string? current = null;
        string? value = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (TryParseSection(line, out var name))
            {
                current = name;
                continue;
            }

            if (current is not null && string.Equals(current, section, StringComparison.OrdinalIgnoreCase)
                && TryParseKey(line, out var k, out var v) && string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                value = v; // a última ocorrência vale
            }
        }

        return value;
    }

    /// <summary>
    /// Grava <c>chave=valor</c> na seção (cria a seção e o arquivo se faltarem); <paramref name="value"/> nulo remove a
    /// chave. Devolve se o arquivo mudou.
    /// </summary>
    public static bool Set(string file, string section, string key, string? value)
    {
        List<string> lines = File.Exists(file) ? [.. File.ReadAllLines(file, s_latin1)] : [];
        var changed = false;
        var sectionStart = -1;
        var sectionEnd = lines.Count;
        var keyIndexes = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (TryParseSection(line, out var name))
            {
                if (sectionStart >= 0 && sectionEnd == lines.Count)
                {
                    sectionEnd = i;
                }

                if (sectionStart < 0 && string.Equals(name, section, StringComparison.OrdinalIgnoreCase))
                {
                    sectionStart = i;
                    sectionEnd = lines.Count;
                }

                continue;
            }

            if (sectionStart >= 0 && sectionEnd == lines.Count && TryParseKey(line, out var k, out _)
                && string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                keyIndexes.Add(i);
            }
        }

        if (value is null)
        {
            for (var j = keyIndexes.Count - 1; j >= 0; j--)
            {
                lines.RemoveAt(keyIndexes[j]);
                changed = true;
            }
        }
        else if (keyIndexes.Count > 0)
        {
            var wanted = $"{key}={value}";
            for (var j = keyIndexes.Count - 1; j >= 1; j--)
            {
                lines.RemoveAt(keyIndexes[j]);
                changed = true;
            }

            if (!string.Equals(lines[keyIndexes[0]].Trim(), wanted, StringComparison.Ordinal))
            {
                lines[keyIndexes[0]] = wanted;
                changed = true;
            }
        }
        else if (sectionStart >= 0)
        {
            // Depois da última linha não vazia da seção.
            var insert = sectionEnd;
            while (insert - 1 > sectionStart && string.IsNullOrWhiteSpace(lines[insert - 1]))
            {
                insert--;
            }

            lines.Insert(insert, $"{key}={value}");
            changed = true;
        }
        else
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.Add(string.Empty);
            }

            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
            changed = true;
        }

        if (changed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, string.Join("\r\n", lines) + "\r\n", s_latin1);
        }

        return changed;
    }

    private static bool TryParseSection(string line, out string name)
    {
        name = string.Empty;
        if (line.Length < 2 || line[0] != '[')
        {
            return false;
        }

        var close = line.IndexOf(']');
        if (close < 1)
        {
            return false;
        }

        name = line[1..close].Trim();
        return true;
    }

    private static bool TryParseKey(string line, out string key, out string value)
    {
        key = value = string.Empty;
        if (line.Length == 0 || line[0] is ';' or '#')
        {
            return false;
        }

        var eq = line.IndexOf('=');
        if (eq <= 0)
        {
            return false;
        }

        key = line[..eq].Trim();
        value = line[(eq + 1)..].Trim();
        return true;
    }
}

/// <summary>
/// Manifesto do que o ModBridge instalou na pasta do Skyrim (<c>Data\SKSE\ModBridge\install.json</c>). Desinstalar remove
/// só o que está aqui e devolve os arquivos que tinham sido substituídos (cópias em <c>Data\SKSE\ModBridge\backup\</c>).
/// Caminhos relativos à pasta do jogo, com <c>\</c>.
/// </summary>
internal sealed class SkyrimManifest
{
    /// <summary>Pasta do manifesto e das cópias, relativa à pasta do jogo.</summary>
    public const string Folder = @"Data\SKSE\ModBridge";

    /// <summary>Arquivo do manifesto, relativo à pasta do jogo.</summary>
    public const string FileName = Folder + @"\install.json";

    /// <summary>Pasta das cópias dos arquivos substituídos, relativa à pasta do jogo.</summary>
    public const string BackupFolder = Folder + @"\backup";

    private static readonly JsonSerializerOptions s_json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Versão do formato.</summary>
    public int Schema { get; set; } = 1;

    /// <summary>Arquivos do ModBridge (DLL, toml, pex, esp, avatares), ou nulo.</summary>
    public ModSection? Mod { get; set; }

    /// <summary>SKSE instalado pelo ModBridge, ou nulo (o SKSE já estava lá ou não foi instalado).</summary>
    public SkseSection? Skse { get; set; }

    /// <summary><c>bAlwaysActive</c> gravado pelo ModBridge, ou nulo.</summary>
    public IniSection? Ini { get; set; }

    /// <summary>Avatares do usuário (painel Blender do Studio), ou nulo. Separados do <see cref="Mod"/>: atualizar o ModBridge não os apaga.</summary>
    public ModSection? Avatars { get; set; }

    /// <summary>Não sobrou nada para lembrar.</summary>
    [JsonIgnore]
    public bool IsEmpty => Mod is null && Skse is null && Ini is null && Avatars is null;

    /// <summary>Arquivos do ModBridge.</summary>
    public sealed class ModSection
    {
        /// <summary>Versão do ModBridge instalada (versão do arquivo <c>ModBridge.dll</c>), se conhecida.</summary>
        public string? Version { get; set; }

        /// <summary>Quando foi instalado (UTC, ISO 8601).</summary>
        public string? InstalledAt { get; set; }

        /// <summary>Arquivos copiados.</summary>
        public List<FileEntry> Files { get; set; } = [];

        /// <summary>Plugins ativados no <c>Plugins.txt</c>.</summary>
        public List<string> Plugins { get; set; } = [];
    }

    /// <summary>SKSE instalado pelo ModBridge.</summary>
    public sealed class SkseSection
    {
        /// <summary>Versão do SKSE (ex.: 2.3.1).</summary>
        public string? Version { get; set; }

        /// <summary><c>archive</c> (arquivo oficial) ou <c>bundled</c> (build do código-fonte oficial que vem no pacote).</summary>
        public string? Source { get; set; }

        /// <summary>Quando foi instalado (UTC, ISO 8601).</summary>
        public string? InstalledAt { get; set; }

        /// <summary>Arquivos copiados.</summary>
        public List<FileEntry> Files { get; set; } = [];
    }

    /// <summary>Chave de INI gravada.</summary>
    public sealed class IniSection
    {
        /// <summary>Arquivo (caminho absoluto).</summary>
        public string File { get; set; } = string.Empty;

        /// <summary>Valor anterior da chave no arquivo (nulo = não existia).</summary>
        public string? Previous { get; set; }
    }

    /// <summary>Um arquivo copiado.</summary>
    public sealed class FileEntry
    {
        /// <summary>Caminho relativo à pasta do jogo.</summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>SHA-256 do que foi copiado (minúsculas).</summary>
        public string? Sha256 { get; set; }

        /// <summary>Cópia do arquivo que estava lá antes (relativa à pasta do jogo), ou nulo.</summary>
        public string? Backup { get; set; }
    }

    /// <summary>Lê o manifesto da pasta do jogo (nulo se não houver ou estiver ilegível).</summary>
    public static SkyrimManifest? Load(string gameDirectory)
    {
        var path = Path.Combine(gameDirectory, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SkyrimManifest>(File.ReadAllText(path), s_json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Grava o manifesto (ou apaga o arquivo e a pasta, se vazio).</summary>
    public void Save(string gameDirectory)
    {
        var path = Path.Combine(gameDirectory, FileName);
        if (IsEmpty)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            SkyrimFileOps.DeleteEmptyDirectories(Path.Combine(gameDirectory, Folder), Path.Combine(gameDirectory, "Data"));
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, s_json));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Cópia com cópia de segurança, remoção com restauração, hashes e extração de arquivos compactados.</summary>
internal static class SkyrimFileOps
{
    private static readonly Dictionary<string, (long Length, DateTime Time, string Hash)> s_hashCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Copia <paramref name="source"/> para <c>&lt;jogo&gt;\&lt;relative&gt;</c> (por arquivo temporário). Se já houver um
    /// arquivo lá que não é nosso (<paramref name="previous"/> nulo), guarda uma cópia em
    /// <see cref="SkyrimManifest.BackupFolder"/> antes. Devolve a entrada do manifesto.
    /// </summary>
    public static SkyrimManifest.FileEntry CopyIn(
        string gameDirectory,
        string source,
        string relative,
        SkyrimManifest.FileEntry? previous)
    {
        var destination = Path.Combine(gameDirectory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var backup = previous?.Backup;
        if (previous is null && File.Exists(destination))
        {
            backup = Path.Combine(SkyrimManifest.BackupFolder, relative);
            var backupPath = Path.Combine(gameDirectory, backup);
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            File.Copy(destination, backupPath, overwrite: true);
        }

        var temp = destination + ".modbridge-tmp";
        File.Copy(source, temp, overwrite: true);
        File.Move(temp, destination, overwrite: true);
        return new SkyrimManifest.FileEntry { Path = relative, Sha256 = Sha256(destination), Backup = backup };
    }

    /// <summary>Apaga um arquivo instalado e devolve a cópia do original, se houver. Devolve se algo mudou.</summary>
    public static bool RemoveInstalled(string gameDirectory, SkyrimManifest.FileEntry entry)
    {
        var path = Path.Combine(gameDirectory, entry.Path);
        var changed = false;
        if (File.Exists(path))
        {
            File.Delete(path);
            changed = true;
        }

        if (entry.Backup is not null)
        {
            var backup = Path.Combine(gameDirectory, entry.Backup);
            if (File.Exists(backup))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Move(backup, path, overwrite: true);
                DeleteEmptyDirectories(Path.GetDirectoryName(backup)!, Path.Combine(gameDirectory, "Data"));
                changed = true;
            }
        }

        DeleteEmptyDirectories(Path.GetDirectoryName(path)!, Path.Combine(gameDirectory, "Data"));
        return changed;
    }

    /// <summary>Apaga <paramref name="directory"/> e as pastas acima dela enquanto estiverem vazias, sem passar de <paramref name="stopAt"/>.</summary>
    public static void DeleteEmptyDirectories(string directory, string stopAt)
    {
        var stop = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stopAt));
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        while (dir.Length > stop.Length
               && dir.StartsWith(stop + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               && Directory.Exists(dir)
               && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            try
            {
                Directory.Delete(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            dir = Path.GetDirectoryName(dir)!;
        }
    }

    /// <summary>SHA-256 do arquivo (minúsculas), com cache por tamanho e data (o status é consultado a cada poucos segundos).</summary>
    public static string Sha256(string path)
    {
        var info = new FileInfo(path);
        var key = info.FullName;
        lock (s_hashCache)
        {
            if (s_hashCache.TryGetValue(key, out var cached) && cached.Length == info.Length && cached.Time == info.LastWriteTimeUtc)
            {
                return cached.Hash;
            }
        }

        string hash;
        using (var stream = File.OpenRead(path))
        {
            hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        lock (s_hashCache)
        {
            s_hashCache[key] = (info.Length, info.LastWriteTimeUtc, hash);
        }

        return hash;
    }

    /// <summary>
    /// Extrai um <c>.7z</c> com o <c>tar.exe</c> do Windows (bsdtar/libarchive, que lê 7z desde o Windows 10 1803: não
    /// precisa do 7-Zip) ou um <c>.zip</c> com o .NET. O tar recusa caminhos absolutos e com <c>..</c>. Devolve nulo se
    /// deu certo ou a mensagem de erro.
    /// </summary>
    public static string? Extract(string archive, string destination)
    {
        Directory.CreateDirectory(destination);
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                ZipFile.ExtractToDirectory(archive, destination, overwriteFiles: true);
                return null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return $"Não foi possível abrir {Path.GetFileName(archive)}: {ex.Message}";
            }
        }

        var tar = FindTar();
        if (tar is null)
        {
            return "O tar.exe do Windows (que abre .7z) não foi encontrado. Extraia o arquivo do SKSE com o Explorador " +
                   "(Windows 11) ou o 7-Zip e escolha a pasta extraída.";
        }

        var psi = new ProcessStartInfo(tar)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("-xf");
        psi.ArgumentList.Add(archive);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(destination);
        try
        {
            using var process = Process.Start(psi)!;
            var stderr = process.StandardError.ReadToEndAsync();
            _ = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0
                ? null
                : $"Não foi possível extrair {Path.GetFileName(archive)} (tar, código {process.ExitCode}): {stderr.Result.Trim()}";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return $"Não foi possível extrair {Path.GetFileName(archive)}: {ex.Message}";
        }
    }

    /// <summary><c>%SystemRoot%\System32\tar.exe</c> (o do Windows; o do Git for Windows não lê 7z), ou nulo.</summary>
    public static string? FindTar()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(windows))
        {
            return null;
        }

        var tar = Path.Combine(windows, "System32", "tar.exe");
        return File.Exists(tar) ? tar : null;
    }
}
