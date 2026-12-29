using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModBridge.Runtime.Updates;

/// <summary>Uma versão publicada.</summary>
/// <param name="Notes">O texto da release: vem de fora, e a tela o mostra só como texto.</param>
/// <param name="Size">O tamanho do pacote, em bytes.</param>
/// <param name="Signed">Tem o arquivo da assinatura (que ainda não foi conferida).</param>
public sealed record Release(ReleaseVersion Version, DateTimeOffset At, string Notes, long Size, bool Signed = false);

/// <summary>Não deu para ver ou baixar uma versão. A mensagem é para a pessoa.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>O GitHub pediu para esperar até aqui.</summary>
    public DateTimeOffset? RetryAt { get; init; }
}

/// <summary>
/// As versões publicadas no GitHub: a lista pública e o pacote. Só https e só do repositório do ModBridge; o endereço do pacote é montado aqui, e
/// não lido da resposta. Não manda nada da pessoa: o User-Agent é só "ModBridge".
/// </summary>
public sealed class ReleaseSource : IDisposable
{
    private const string Repository = "evmach-os/modbridge";
    private const string Sums = "SHA256SUMS.txt";
    private const long MaxPackage = 1L << 30;
    private const int MaxText = 4 << 20;

    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private readonly string _api;
    private readonly string _downloads;
    private readonly Uri? _test;

    /// <param name="test">Só nos testes: um servidor deste computador no lugar do GitHub.</param>
    public ReleaseSource(Uri? test = null)
    {
        if (test is { IsLoopback: false })
        {
            throw new ArgumentException("O servidor de teste tem de ser deste computador.", nameof(test));
        }

        _test = test;
        _api = (test is null ? "https://api.github.com/" : test.AbsoluteUri) + $"repos/{Repository}/releases";
        _downloads = (test is null ? "https://github.com/" : test.AbsoluteUri) + $"{Repository}/releases/download/";
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ModBridge");
    }

    /// <summary>A chave que confere a assinatura; vazia = sem conferir (ver <see cref="PackageSignature"/>).</summary>
    public string PublicKey { get; init; } = PackageSignature.PublicKey;

    /// <summary>Sem resposta por este tempo, desiste.</summary>
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>O espaço livre no disco desta pasta.</summary>
    public Func<string, long> FreeSpace { get; init; } = folder => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;

    /// <summary>O nome do pacote de uma versão, sem o <c>.zip</c>.</summary>
    public static string PackageName(ReleaseVersion version) => $"ModBridge-{version}-windows-x64";

    /// <summary>As versões publicadas que têm pacote, da mais nova para a mais antiga.</summary>
    public async Task<IReadOnlyList<Release>> ListAsync(CancellationToken ct)
    {
        using var json = await JsonAsync(_api + "?per_page=30", ct).ConfigureAwait(false);
        return json.RootElement.ValueKind != JsonValueKind.Array ? throw Strange()
            : [.. json.RootElement.EnumerateArray().Select(Read).OfType<Release>()
                .Where(r => PublicKey.Length == 0 || r.Signed).OrderByDescending(r => r.Version)];
    }

    /// <summary>Uma versão pelo número, mesmo antiga; nulo se ela não existe ou não tem pacote.</summary>
    public async Task<Release?> FindAsync(ReleaseVersion version, CancellationToken ct)
    {
        try
        {
            using var json = await JsonAsync($"{_api}/tags/v{version}", ct).ConfigureAwait(false);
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
            if (release.Size is <= 0 or > MaxPackage)
            {
                throw new UpdateException("O tamanho do pacote no GitHub não faz sentido.");
            }

            NeedSpace(folder, release.Size * 2);
            var name = PackageName(release.Version) + ".zip";
            var from = $"{_downloads}v{release.Version}/";
            var expected = await SumAsync(from, name, ct).ConfigureAwait(false);
            var sum = await DownloadAsync(from + name, zip, release.Size, progress, ct).ConfigureAwait(false);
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
    public void Dispose() => _http.Dispose();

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
            return assets.TryGetValue(PackageName(version) + ".zip", out var size) && assets.ContainsKey(Sums)
                ? new Release(version, e.GetProperty("published_at").GetDateTimeOffset(), notes.Length > 20_000 ? notes[..20_000] : notes, size, assets.ContainsKey(PackageSignature.FileName))
                : null;
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private async Task<string> SumAsync(string from, string name, CancellationToken ct)
    {
        var bytes = await BytesAsync(from + Sums, ct).ConfigureAwait(false);
        if (PublicKey.Length > 0)
        {
            string signature;
            try
            {
                signature = Encoding.ASCII.GetString(await BytesAsync(from + PackageSignature.FileName, ct).ConfigureAwait(false));
            }
            catch (UpdateException ex) when (ex.InnerException is HttpRequestException { StatusCode: HttpStatusCode.NotFound })
            {
                throw new UpdateException("Esta versão não tem a assinatura do ModBridge e não foi instalada.");
            }

            if (!PackageSignature.IsValid(PublicKey, bytes, signature))
            {
                throw new UpdateException("A assinatura desta versão não é do ModBridge. Ela não foi instalada.");
            }
        }

        return Encoding.UTF8.GetString(bytes).Split('\n')
                   .Select(l => l.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries))
                   .FirstOrDefault(p => p.Length == 2 && p[1].TrimStart('*') == name && PackageList.IsHash(p[0]))?[0].ToLowerInvariant()
               ?? throw new UpdateException("A lista de somas desta versão não traz o pacote. Ela não foi instalada.");
    }

    private async Task<string> DownloadAsync(string address, string file, long size, IProgress<long>? progress, CancellationToken ct)
    {
        using var response = await GetAsync(address, ct).ConfigureAwait(false);
        await using var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var total = 0L;
        await ReadAsync(response, async part =>
        {
            total += part.Length;
            if (total > size)
            {
                throw WrongSize();
            }

            sum.AppendData(part.Span);
            await target.WriteAsync(part, ct).ConfigureAwait(false);
            progress?.Report(total);
        }, ct).ConfigureAwait(false);
        return total == size ? Convert.ToHexStringLower(sum.GetHashAndReset()) : throw WrongSize();
    }

    private static UpdateException WrongSize() => new("O pacote chegou com outro tamanho e foi descartado. Tente de novo.");

    // Tudo numa pasta só, com o nome do pacote: nenhum caminho do .zip vira caminho no disco sem passar pela lista de nomes aceitos.
    private PackageList Extract(string zip, string folder, ReleaseVersion version, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zip);
        var root = PackageName(version) + "/";
        var files = archive.Entries.Where(e => e.FullName != root).Select(e => (Entry: e, Path: e.FullName.Replace('\\', '/'))).ToList();
        if (files.Count is 0 or > 200 || files.Any(f => !f.Path.StartsWith(root, StringComparison.Ordinal) || (f.Path[root.Length..] is var name && name != PackageList.FileName && !PackageList.IsSafeName(name))))
        {
            throw new UpdateException("O pacote tem arquivos onde não devia e foi descartado.");
        }

        var length = files.Sum(f => f.Entry.Length);
        if (length > 2 * MaxPackage)
        {
            throw new UpdateException("O pacote é grande demais e foi descartado.");
        }

        NeedSpace(folder, length);
        Directory.CreateDirectory(folder);
        foreach (var (entry, path) in files)
        {
            ct.ThrowIfCancellationRequested();
            using var source = entry.Open();
            using var target = new FileStream(Path.Combine(folder, path[root.Length..]), FileMode.CreateNew, FileAccess.Write);
            source.CopyTo(target, 1 << 20);
            target.Flush(flushToDisk: true);
        }

        var list = PackageList.Read(folder)
                   ?? throw new UpdateException($"A versão {version} é de antes da atualização automática: baixe-a pela página das versões e troque à mão.");
        if (list.Version != version || list.FirstWrong(folder) is not null || files.Count != list.Files.Count + 1)
        {
            throw new UpdateException("O conteúdo do pacote não confere com a lista dele e foi descartado.");
        }

        return list;
    }

    private void NeedSpace(string folder, long bytes)
    {
        var free = FreeSpace(folder);
        if (free < bytes + (64 << 20))
        {
            throw new UpdateException($"Falta espaço no disco: a versão nova precisa de {(bytes >> 20) + 64} MB livres, e há {free >> 20} MB.");
        }
    }

    private async Task<JsonDocument> JsonAsync(string address, CancellationToken ct)
    {
        try
        {
            return JsonDocument.Parse(await BytesAsync(address, ct).ConfigureAwait(false));
        }
        catch (JsonException ex)
        {
            throw Strange(ex);
        }
    }

    private static UpdateException Strange(Exception? ex = null) => new("O GitHub respondeu algo que o ModBridge não entendeu.", ex);

    private async Task<byte[]> BytesAsync(string address, CancellationToken ct)
    {
        using var response = await GetAsync(address, ct).ConfigureAwait(false);
        using var all = new MemoryStream();
        await ReadAsync(response, part =>
        {
            all.Write(part.Span);
            return all.Length > MaxText ? throw Strange() : ValueTask.CompletedTask;
        }, ct).ConfigureAwait(false);
        return all.ToArray();
    }

    private async Task ReadAsync(HttpResponseMessage response, Func<ReadOnlyMemory<byte>, ValueTask> take, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 17);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            while (true)
            {
                var read = await Patient(token => stream.ReadAsync(buffer, token).AsTask(), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }

                await take(buffer.AsMemory(0, read)).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Segue os redirecionamentos aqui para conferir cada endereço.
    private async Task<HttpResponseMessage> GetAsync(string address, CancellationToken ct)
    {
        var uri = new Uri(address);
        for (var hop = 0; hop < 5; hop++)
        {
            if (!IsAllowed(uri))
            {
                throw new UpdateException("O download foi mandado para fora do GitHub e parou.");
            }

            var response = await Patient(token => _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token), ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
                {
                    uri = new Uri(uri, next);
                    continue;
                }

                throw Refused(response);
            }
        }

        throw Strange();
    }

    private bool IsAllowed(Uri uri) => _test is not null
        ? uri.Authority == _test.Authority
        : uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && (uri.Host is "api.github.com" or "github.com" || uri.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal));

    private static UpdateException Refused(HttpResponseMessage response)
    {
        var inner = new HttpRequestException(response.ReasonPhrase, null, response.StatusCode);
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
        {
            return new UpdateException($"O GitHub respondeu {(int)response.StatusCode}. Tente mais tarde.", inner);
        }

        DateTimeOffset? at = response.Headers.RetryAfter?.Delta is { } wait ? DateTimeOffset.UtcNow + wait
            : response.Headers.TryGetValues("x-ratelimit-reset", out var reset) && long.TryParse(reset.First(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
              && seconds < 253_402_300_799 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        return new UpdateException("O GitHub pediu para esperar um pouco. Tente mais tarde.", inner) { RetryAt = at };
    }

    private async Task<T> Patient<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Silence);
        try
        {
            return await action(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException("Não foi possível falar com o GitHub. Confira a internet.", ex);
        }
    }
}
