using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModBridge.Scripting;

/// <summary>
/// Mods já compilados, em disco: com o mesmo código e o mesmo ModBridge, o projeto liga sem acordar o Roslyn (que custa segundos
/// e centenas de MB). A chave é o conteúdo de tudo o que entra na compilação; qualquer mudança compila de novo. Só guarda o que
/// compilou. Falha de disco nunca impede nada: compila normalmente.
/// </summary>
internal sealed class ScriptCompileCache
{
    private const string Format = "modbridge-compilado/1";
    private const string Extension = ".mod";
    private const int KeepFiles = 24;

    private readonly string _directory;

    public ScriptCompileCache(string directory) => _directory = Path.GetFullPath(directory);

    /// <summary>A chave de uma compilação.</summary>
    public static string KeyFor(IEnumerable<ScriptSourceFile> files, IEnumerable<string> additionalReferences)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            sha.AppendData(BitConverter.GetBytes(bytes.Length)); // com o tamanho antes, "ab"+"c" não vira "a"+"bc"
            sha.AppendData(bytes);
        }

        Add(Format);
        Add(Environment.Version.ToString());
        foreach (var assembly in ScriptCompiler.RequiredAssemblies)
        {
            Add(assembly.ManifestModule.ModuleVersionId.ToString()); // outra compilação do ModBridge = outra chave
        }

        foreach (var reference in additionalReferences)
        {
            var info = new FileInfo(reference);
            Add($"{info.FullName}|{(info.Exists ? $"{info.Length}|{info.LastWriteTimeUtc.Ticks}" : "-")}");
        }

        foreach (var usings in ScriptCompiler.DefaultUsings)
        {
            Add(usings);
        }

        // O caminho faz parte: vai nas mensagens de erro e nas pilhas de exceção.
        foreach (var file in files)
        {
            Add(file.Path);
            Add(file.Text);
        }

        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>A compilação guardada, ou nulo.</summary>
    public ScriptCompileResult? Read(string key)
    {
        var path = PathFor(key);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var started = System.Diagnostics.Stopwatch.StartNew();
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length <= SHA256.HashSizeInBytes
                || !SHA256.HashData(bytes.AsSpan(SHA256.HashSizeInBytes)).AsSpan().SequenceEqual(bytes.AsSpan(0, SHA256.HashSizeInBytes)))
            {
                File.Delete(path); // cortado no meio ou mexido
                return null;
            }

            using var reader = new BinaryReader(new MemoryStream(bytes, SHA256.HashSizeInBytes, bytes.Length - SHA256.HashSizeInBytes));
            var header = JsonSerializer.Deserialize<Header>(reader.ReadString())!;
            var pe = reader.ReadBytes(reader.ReadInt32());
            var pdb = reader.ReadBytes(reader.ReadInt32());
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow); // usado agora: é o último a sair
            return new ScriptCompileResult(header.AssemblyName, pe, pdb, header.Diagnostics, started.Elapsed, header.Types);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Guarda uma compilação que deu certo.</summary>
    public void Write(string key, ScriptCompileResult result)
    {
        if (!result.Success)
        {
            return;
        }

        try
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(JsonSerializer.Serialize(new Header(result.AssemblyName, result.Diagnostics, result.TypeLocations)));
                writer.Write(result.PeImage!.Length);
                writer.Write(result.PeImage);
                writer.Write(result.PdbImage?.Length ?? 0);
                writer.Write(result.PdbImage ?? []);
            }

            var content = stream.ToArray();
            LearningStores.WriteAtomic(PathFor(key), [.. SHA256.HashData(content), .. content]);
            foreach (var old in new DirectoryInfo(_directory).EnumerateFiles("*" + Extension).OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepFiles))
            {
                old.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem lugar para guardar: na próxima vez compila de novo.
        }
    }

    private string PathFor(string key) => Path.Combine(_directory, key + Extension);

    private sealed record Header(string AssemblyName, IReadOnlyList<ScriptDiagnostic> Diagnostics, IReadOnlyDictionary<string, ScriptTypeLocation> Types);
}
