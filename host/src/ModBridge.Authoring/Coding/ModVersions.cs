using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ModBridge.Authoring.Coding;

/// <summary>Uma versão guardada do mod.</summary>
/// <param name="Number">Número (1 = a primeira).</param>
/// <param name="Title">O que mudou.</param>
/// <param name="CreatedAt">Quando.</param>
public sealed record ModVersion(int Number, string Title, DateTimeOffset CreatedAt);

/// <summary>
/// As versões do mod em <c>.studio/versoes/&lt;n&gt;</c> (cópia dos arquivos que a IA pode mexer) e o índice <c>versoes.json</c>.
/// Sobrevivem a fechar o Studio, ao contrário do "Desfazer" da <see cref="EditSession"/>. Voltar guarda antes o que está no disco.
/// O manifesto e os arquivos grandes demais para a IA ficam fora: nunca são trocados nem apagados.
/// </summary>
public sealed class ModVersions
{
    private const int MaxVersions = 50;
    private const string Manifest = "modbridge.project.json";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ProjectSandbox _sandbox;
    private readonly IProjectWriter _writer;
    private readonly string _root;

    /// <summary>As versões do projeto dentro da cerca.</summary>
    public ModVersions(ProjectSandbox sandbox, IProjectWriter writer)
    {
        _sandbox = sandbox;
        _writer = writer;
        _root = Path.Combine(sandbox.Root, ".studio", "versoes");
    }

    private string IndexPath => Path.Combine(_root, "versoes.json");

    /// <summary>Da mais nova para a mais antiga.</summary>
    public IReadOnlyList<ModVersion> List()
    {
        try
        {
            return File.Exists(IndexPath)
                ? (JsonSerializer.Deserialize<List<ModVersion>>(File.ReadAllText(IndexPath), s_json) ?? []).OrderByDescending(v => v.Number).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new AuthoringException($"Não foi possível ler as versões do mod: {ex.Message}", ex);
        }
    }

    /// <summary>A versão igual ao que está no disco agora (a mais nova), ou nulo se o projeto mudou depois da última.</summary>
    public ModVersion? Current()
    {
        var now = Snapshot(_sandbox.Root);
        return List().FirstOrDefault(v => Same(now, Snapshot(Folder(v.Number))));
    }

    /// <summary>Guarda o que está no disco como uma versão nova.</summary>
    public ModVersion Save(string title)
    {
        var versions = List().ToList();
        var version = new ModVersion(versions.Count == 0 ? 1 : versions[0].Number + 1, title, DateTimeOffset.Now);
        try
        {
            var folder = Folder(version.Number);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true); // sobra de uma gravação que não chegou ao índice
            }

            Directory.CreateDirectory(folder);
            foreach (var (path, text) in Snapshot(_sandbox.Root))
            {
                var target = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, text, new UTF8Encoding(false));
            }

            versions.Insert(0, version);
            foreach (var old in versions.Skip(MaxVersions).ToList())
            {
                versions.Remove(old);
                if (Directory.Exists(Folder(old.Number)))
                {
                    Directory.Delete(Folder(old.Number), recursive: true);
                }
            }

            var temp = IndexPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(versions, s_json), new UTF8Encoding(false));
            File.Move(temp, IndexPath, overwrite: true);
            return version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AuthoringException($"Não foi possível guardar a versão do mod: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Volta o projeto para a versão. O que está no disco e ainda não é versão vira uma antes, então dá para voltar atrás. Quem chama
    /// para a execução e descarta as propostas.
    /// </summary>
    /// <returns>Os arquivos que mudaram (relativos).</returns>
    public IReadOnlyList<string> Restore(int number)
    {
        if (List().All(v => v.Number != number) || !Directory.Exists(Folder(number)))
        {
            throw new AuthoringException($"A versão {number} não existe mais.");
        }

        // Lida antes de guardar a atual: guardar pode aposentar a mais antiga, que pode ser justamente esta.
        var wanted = Snapshot(Folder(number));
        if (Current() is null)
        {
            Save($"Antes de voltar para a versão {number}");
        }

        var now = Snapshot(_sandbox.Root);
        var changed = new List<string>();
        try
        {
            foreach (var (path, text) in wanted.Where(f => !now.TryGetValue(f.Key, out var current) || current != f.Value))
            {
                _writer.Write(_sandbox.ResolveWrite(path), text);
                changed.Add(path);
            }

            foreach (var path in now.Keys.Where(p => !wanted.ContainsKey(p)))
            {
                _writer.Delete(_sandbox.ResolveWrite(path));
                changed.Add(path);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            throw new AuthoringException($"A volta parou no meio ({ex.Message}). O estado anterior está guardado na lista de versões: tente de novo.", ex);
        }

        return changed;
    }

    private string Folder(int number) => Path.Combine(_root, number.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static bool Same(SortedDictionary<string, string> a, SortedDictionary<string, string> b) =>
        a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out var other) && other == f.Value);

    private static SortedDictionary<string, string> Snapshot(string root)
    {
        var files = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root))
        {
            return files;
        }

        try
        {
            var listed = new ProjectSandbox(root).List();
            if (listed.Count >= ProjectSandbox.MaxListed)
            {
                // A lista vem cortada: comparar com ela apagaria arquivo que só ficou de fora.
                throw new AuthoringException($"O projeto tem arquivos demais para guardar versões (máx. {ProjectSandbox.MaxListed}).");
            }

            foreach (var path in listed)
            {
                var full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
                if (!path.Equals(Manifest, StringComparison.OrdinalIgnoreCase) && new FileInfo(full).Length <= ProjectSandbox.MaxFileBytes)
                {
                    files[path] = File.ReadAllText(full);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AuthoringException($"Não foi possível ler os arquivos do mod: {ex.Message}", ex);
        }

        return files;
    }
}
