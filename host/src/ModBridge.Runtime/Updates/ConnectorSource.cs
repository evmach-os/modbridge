using System.Net;
using System.Text.Json;
using ModBridge.Installers;

namespace ModBridge.Runtime.Updates;

/// <summary>
/// Os conectores publicados: o catálogo e os pacotes. Só do repositório oficial. O catálogo diz que versões existem e a soma de cada uma; os
/// endereços são montados aqui. Sem catálogo que preste, as releases que seguem o padrão das tags servem de reserva, com a mesma conferência.
/// </summary>
/// <param name="test">Só nos testes: um servidor deste computador no lugar do GitHub.</param>
public sealed class ConnectorSource(Uri? test = null) : IDisposable
{
    /// <summary>O repositório oficial.</summary>
    public const string Repository = "evmach-os/modbridge-conectores";

    /// <summary>O ramo em que a CI de lá grava o catálogo.</summary>
    public const string Branch = "catalogo";

    private const int MaxFiles = 4000;
    private const int MaxCard = 256 * 1024;

    /// <summary>Quem baixa e confere.</summary>
    internal GitHubFiles Files { get; } = new(Repository, test);

    /// <summary>Lê o catálogo ou, na falta dele, a reserva.</summary>
    /// <param name="betas">Na reserva, ver também as versões de teste.</param>
    /// <exception cref="UpdateException">Nenhum dos dois.</exception>
    public async Task<ConnectorCatalog> CatalogAsync(bool betas, CancellationToken ct)
    {
        try
        {
            return ConnectorCatalog.Parse(await Files.SignedAsync(Files.Raw(Branch, ConnectorCatalog.FileName), ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is InvalidDataException || (ex is UpdateException && ex.InnerException is not HttpRequestException { StatusCode: null } and not IOException and not OperationCanceledException))
        {
            // O GitHub respondeu, mas o catálogo falta ou está estragado.
            return await FromReleasesAsync(betas, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Baixa uma versão, confere o tamanho e a soma, extrai em <paramref name="folder"/> (que é refeita), confere cada arquivo e o manifesto. Se
    /// algo falhar, a pasta não fica.
    /// </summary>
    /// <param name="id">O jogo.</param>
    /// <param name="version">A versão, do catálogo.</param>
    /// <param name="running">Versão deste ModBridge, para o manifesto dizer se serve.</param>
    /// <param name="progress">Bytes baixados.</param>
    public async Task<ConnectorManifest> FetchAsync(string id, CatalogVersion version, string folder, string running, IProgress<long>? progress, CancellationToken ct)
    {
        var zip = folder + ".zip";
        try
        {
            ReleaseSource.Remove(folder);
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            Files.NeedSpace(folder, version.Size * 2);
            var sum = await Files.DownloadAsync(Files.Release(ConnectorCatalog.Tag(id, version.Version)) + ConnectorCatalog.Package(id, version.Version), zip, version.Size, progress, ct).ConfigureAwait(false);
            if (sum != version.Sha256)
            {
                throw new UpdateException("O pacote chegou diferente do publicado (a soma SHA-256 não confere) e foi descartado. Tente de novo.");
            }

            return await Task.Run(() => Open(id, version.Version, zip, folder, running, ct), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ReleaseSource.Remove(folder);
            throw new UpdateException(ex is InvalidDataException ? "O pacote está estragado e foi descartado." : "Não foi possível gravar o conector: " + ex.Message, ex);
        }
        catch
        {
            ReleaseSource.Remove(folder);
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
    public void Dispose() => Files.Dispose();

    /// <summary>Extrai um pacote já baixado e confere cada arquivo e o manifesto.</summary>
    internal ConnectorManifest Open(string id, string version, string zip, string folder, string running, CancellationToken ct)
    {
        var count = SafeZip.Extract(zip, folder, string.Empty, name => name == PackageList.FileName || PackageList.IsSafePath(name), MaxFiles, GitHubFiles.MaxPackage, bytes => Files.NeedSpace(folder, bytes), ct);
        var list = PackageList.Read(folder, id);
        if (list is null || list.Version.ToString() != version || list.FirstWrong(folder) is not null || count != list.Files.Count + 1)
        {
            throw new UpdateException("O conteúdo do pacote não confere com a lista dele e foi descartado.");
        }

        var (manifest, refusal) = ConnectorReader.Read(folder, running);
        return manifest is null ? throw new UpdateException(refusal!)
            : manifest.Id != id || manifest.Version != version ? throw new UpdateException("O manifesto do pacote é de outro jogo ou de outra versão. Ele foi descartado.")
            : manifest;
    }

    // A mais nova de cada jogo (e a mais nova de teste, para quem as recebe), cada uma pela ficha que a release traz.
    private async Task<ConnectorCatalog> FromReleasesAsync(bool betas, CancellationToken ct)
    {
        using var json = await Files.JsonAsync(Files.Releases + "?per_page=100", ct).ConfigureAwait(false);
        if (json.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw GitHubFiles.Strange();
        }

        var newest = json.RootElement.EnumerateArray().Select(Tag).OfType<(string Id, string Version)>()
            .Select(t => (t.Id, Version: ReleaseVersion.Parse(t.Version))).Where(t => betas || !t.Version.IsBeta)
            .GroupBy(t => (t.Id, t.Version.IsBeta)).Select(g => g.MaxBy(t => t.Version)).OrderBy(t => t.Id, StringComparer.Ordinal).ThenByDescending(t => t.Version);
        var games = new List<CatalogGame>();
        var refused = new List<RefusedConnector>();
        foreach (var (id, version) in newest)
        {
            try
            {
                var from = Files.Release(ConnectorCatalog.Tag(id, version.ToString()));
                var name = ConnectorCatalog.Card(id, version.ToString());
                var expected = await Files.SumAsync(from, name, ct).ConfigureAwait(false);
                var bytes = await Files.BytesAsync(from + name, ct).ConfigureAwait(false);
                var card = bytes.Length <= MaxCard && PackageList.HashOf(bytes) == expected ? ConnectorCatalog.Parse(bytes) : throw new InvalidDataException("A ficha não confere com a soma.");
                if (card.Games is not [{ } game] || game.Id != id || game.Versions is not [{ } only] || only.Version != version.ToString())
                {
                    throw new InvalidDataException("A ficha é de outro jogo ou de outra versão.");
                }

                var at = games.FindIndex(g => g.Id == id);
                if (at < 0)
                {
                    games.Add(game);
                }
                else
                {
                    games[at] = games[at] with { Versions = [.. games[at].Versions, only] };
                }
            }
            catch (Exception ex) when (ex is InvalidDataException || (ex is UpdateException && ex.InnerException is null or HttpRequestException { StatusCode: HttpStatusCode.NotFound }))
            {
                refused.Add(new RefusedConnector(id, ex.Message)); // a CI ainda está publicando, ou a ficha não vale
            }
        }

        return new ConnectorCatalog(0, games, refused);
    }

    private static (string Id, string Version)? Tag(JsonElement release) =>
        release.ValueKind == JsonValueKind.Object && release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.False
        && release.TryGetProperty("tag_name", out var tag) && tag.ValueKind == JsonValueKind.String ? ConnectorCatalog.ParseTag(tag.GetString()) : null;
}
