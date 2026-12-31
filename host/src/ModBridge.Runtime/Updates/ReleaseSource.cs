using System.Net;
using System.Text.Json;

namespace ModBridge.Runtime.Updates;

/// <summary>Uma versão publicada.</summary>
/// <param name="Notes">O texto da release: vem de fora, e a tela o mostra só como texto.</param>
/// <param name="Size">O tamanho do pacote, em bytes.</param>
/// <param name="Signed">Tem o arquivo da assinatura (que ainda não foi conferida).</param>
public sealed record Release(ReleaseVersion Version, DateTimeOffset At, string Notes, long Size, bool Signed = false);

/// <summary>
/// As versões publicadas no GitHub: a lista pública e o pacote. Só https e só do repositório do ModBridge; o endereço do pacote é montado aqui, e
/// não lido da resposta. Não manda nada da pessoa: o User-Agent é só "ModBridge".
/// </summary>
public sealed class ReleaseSource : IDisposable
{
    private const string Repository = "evmach-os/modbridge";

    private readonly GitHubFiles _files;

    /// <param name="test">Só nos testes: um servidor deste computador no lugar do GitHub.</param>
    public ReleaseSource(Uri? test = null) => _files = new GitHubFiles(Repository, test);

    /// <inheritdoc cref="GitHubFiles.PublicKey" />
    public string PublicKey { get => _files.PublicKey; init => _files.PublicKey = value; }

    /// <inheritdoc cref="GitHubFiles.Silence" />
    public TimeSpan Silence { get => _files.Silence; init => _files.Silence = value; }

    /// <inheritdoc cref="GitHubFiles.FreeSpace" />
    public Func<string, long> FreeSpace { get => _files.FreeSpace; init => _files.FreeSpace = value; }

    /// <summary>O nome do pacote de uma versão, sem o <c>.zip</c>.</summary>
    public static string PackageName(ReleaseVersion version) => $"ModBridge-{version}-windows-x64";

    /// <summary>As versões publicadas que têm pacote, da mais nova para a mais antiga.</summary>
    public async Task<IReadOnlyList<Release>> ListAsync(CancellationToken ct)
    {
        using var json = await _files.JsonAsync(_files.Releases + "?per_page=30", ct).ConfigureAwait(false);
        return json.RootElement.ValueKind != JsonValueKind.Array ? throw GitHubFiles.Strange()
            : [.. json.RootElement.EnumerateArray().Select(Read).OfType<Release>()
                .Where(r => PublicKey.Length == 0 || r.Signed).OrderByDescending(r => r.Version)];
    }

    /// <summary>Uma versão pelo número, mesmo antiga; nulo se ela não existe ou não tem pacote.</summary>
    public async Task<Release?> FindAsync(ReleaseVersion version, CancellationToken ct)
    {
        try
        {
            using var json = await _files.JsonAsync($"{_files.Releases}/tags/v{version}", ct).ConfigureAwait(false);
            return Read(json.RootElement) is { } release && release.Version == version ? release : null;
        }
        catch (UpdateException ex) when (ex.InnerException is HttpRequestException { StatusCode: HttpStatusCode.NotFound })
        {
            return null;
        }
    }

    /// <summary>
    /// Baixa o pacote, confere o tamanho e a soma, extrai em <paramref name="folder"/> (que é refeita) e confere cada arquivo. Se algo falhar, a
    /// pasta não fica.
    /// </summary>
    /// <param name="progress">Bytes baixados.</param>
    public async Task<PackageList> FetchAsync(Release release, string folder, IProgress<long>? progress, CancellationToken ct)
    {
        var zip = folder + ".zip";
        try
        {
            Remove(folder);
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            if (release.Size is <= 0 or > GitHubFiles.MaxPackage)
            {
                throw new UpdateException("O tamanho do pacote no GitHub não faz sentido.");
            }

            _files.NeedSpace(folder, release.Size * 2);
            var name = PackageName(release.Version) + ".zip";
            var from = _files.Release($"v{release.Version}");
            var expected = await _files.SumAsync(from, name, ct).ConfigureAwait(false);
            var sum = await _files.DownloadAsync(from + name, zip, release.Size, progress, ct).ConfigureAwait(false);
            if (sum != expected)
            {
                throw new UpdateException("O pacote chegou diferente do publicado (a soma SHA-256 não confere) e foi descartado. Tente de novo.");
            }

            return await Task.Run(() => Extract(zip, folder, release.Version, ct), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Remove(folder);
            throw new UpdateException(ex is InvalidDataException ? "O pacote está estragado e foi descartado." : "Não foi possível gravar a versão nova: " + ex.Message, ex);
        }
        catch
        {
            Remove(folder);
            throw;
        }
        finally
        {
            try
            {
                File.Delete(zip);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // o próximo download escreve por cima
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _files.Dispose();

    internal static void Remove(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Uma release sem pacote (a CI ainda está compilando) não conta.
    private static Release? Read(JsonElement e)
    {
        try
        {
            if (e.GetProperty("draft").GetBoolean() || ReleaseVersion.TryParse(e.GetProperty("tag_name").GetString()) is not { IsPublished: true } version)
            {
                return null;
            }

            var assets = e.GetProperty("assets").EnumerateArray().ToDictionary(a => a.GetProperty("name").GetString()!, a => a.GetProperty("size").GetInt64());
            var notes = e.TryGetProperty("body", out var body) ? body.GetString() ?? string.Empty : string.Empty;
            return assets.TryGetValue(PackageName(version) + ".zip", out var size) && assets.ContainsKey(GitHubFiles.Sums)
                ? new Release(version, e.GetProperty("published_at").GetDateTimeOffset(), notes.Length > 20_000 ? notes[..20_000] : notes, size, assets.ContainsKey(PackageSignature.FileName))
                : null;
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    // Tudo numa pasta só, com o nome do pacote.
    private PackageList Extract(string zip, string folder, ReleaseVersion version, CancellationToken ct)
    {
        var count = SafeZip.Extract(zip, folder, PackageName(version) + "/", name => name == PackageList.FileName || PackageList.IsSafeName(name), 200, 2 * GitHubFiles.MaxPackage, bytes => _files.NeedSpace(folder, bytes), ct);
        var list = PackageList.Read(folder)
                   ?? throw new UpdateException($"A versão {version} é de antes da atualização automática: baixe-a pela página das versões e troque à mão.");
        if (list.Version != version || list.FirstWrong(folder) is not null || count != list.Files.Count + 1)
        {
            throw new UpdateException("O conteúdo do pacote não confere com a lista dele e foi descartado.");
        }

        return list;
    }
}
