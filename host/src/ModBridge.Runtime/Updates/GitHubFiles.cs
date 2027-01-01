using System.Buffers;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModBridge.Runtime.Updates;

/// <summary>Não deu para ver ou baixar uma versão. A mensagem é para a pessoa.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>O GitHub pediu para esperar até aqui.</summary>
    public DateTimeOffset? RetryAt { get; init; }
}

/// <summary>
/// O único lugar que baixa e confere algo do GitHub: o programa, o catálogo, os conectores e, do repositório da NVIDIA, o DLSS. Só https, só do repositório pedido, e cada endereço é
/// montado aqui, e não lido de uma resposta. Não manda nada da pessoa: o User-Agent é só "ModBridge".
/// </summary>
public sealed class GitHubFiles : IDisposable
{
    /// <summary>A lista de somas de uma release.</summary>
    public const string Sums = "SHA256SUMS.txt";

    /// <summary>O maior pacote que se aceita.</summary>
    public const long MaxPackage = 1L << 30;

    private const int MaxText = 4 << 20;

    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15) })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private readonly string _downloads;
    private readonly string _raw;
    private readonly Uri? _test;

    /// <param name="repository"><c>dono/nome</c>.</param>
    /// <param name="test">Só nos testes: um servidor deste computador no lugar do GitHub.</param>
    public GitHubFiles(string repository, Uri? test = null)
    {
        if (test is { IsLoopback: false })
        {
            throw new ArgumentException("O servidor de teste tem de ser deste computador.", nameof(test));
        }

        _test = test;
        Releases = (test is null ? "https://api.github.com/" : test.AbsoluteUri) + $"repos/{repository}/releases";
        _downloads = (test is null ? "https://github.com/" : test.AbsoluteUri) + $"{repository}/releases/download/";
        _raw = (test is null ? "https://raw.githubusercontent.com/" : test.AbsoluteUri + "raw/") + $"{repository}/";
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ModBridge");
    }

    /// <summary>O endereço da lista de releases.</summary>
    public string Releases { get; }

    /// <summary>A chave que confere a assinatura; vazia = sem conferir (ver <see cref="PackageSignature"/>).</summary>
    public string PublicKey { get; set; } = PackageSignature.PublicKey;

    /// <summary>Sem resposta por este tempo, desiste.</summary>
    public TimeSpan Silence { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>O espaço livre no disco desta pasta.</summary>
    public Func<string, long> FreeSpace { get; set; } = folder => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;

    /// <summary>De onde vêm os arquivos de uma release, com a barra no fim.</summary>
    public string Release(string tag) => $"{_downloads}{tag}/";

    /// <summary>Um arquivo de um ramo do repositório.</summary>
    public string Raw(string branch, string file) => $"{_raw}{branch}/{file}";

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    /// <summary>Lê um arquivo que a assinatura cobre (a lista de somas ou o catálogo). Sem chave, não confere: ver <see cref="PackageSignature"/>.</summary>
    public async Task<byte[]> SignedAsync(string address, CancellationToken ct)
    {
        var bytes = await BytesAsync(address, ct).ConfigureAwait(false);
        if (PublicKey.Length > 0)
        {
            string signature;
            try
            {
                signature = Encoding.ASCII.GetString(await BytesAsync(address + PackageSignature.Extension, ct).ConfigureAwait(false));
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

        return bytes;
    }

    /// <summary>A soma de um arquivo na lista da release. Com a chave, a lista só vale assinada.</summary>
    /// <param name="from">O endereço da release (<see cref="Release"/>).</param>
    /// <param name="name">O arquivo.</param>
    public async Task<string> SumAsync(string from, string name, CancellationToken ct)
    {
        var bytes = await SignedAsync(from + Sums, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(bytes).Split('\n')
                   .Select(l => l.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries))
                   .FirstOrDefault(p => p.Length == 2 && p[1].TrimStart('*') == name && PackageList.IsHash(p[0]))?[0].ToLowerInvariant()
               ?? throw new UpdateException("A lista de somas desta versão não traz o pacote. Ela não foi instalada.");
    }

    /// <summary>Baixa um arquivo com o tamanho já sabido e devolve a soma SHA-256 dele.</summary>
    public async Task<string> DownloadAsync(string address, string file, long size, IProgress<long>? progress, CancellationToken ct)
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

    /// <summary>Lança se não couber no disco.</summary>
    public void NeedSpace(string folder, long bytes)
    {
        var free = FreeSpace(folder);
        if (free < bytes + (64 << 20))
        {
            throw new UpdateException($"Falta espaço no disco: a versão nova precisa de {(bytes >> 20) + 64} MB livres, e há {free >> 20} MB.");
        }
    }

    /// <summary>Lê um JSON.</summary>
    public async Task<JsonDocument> JsonAsync(string address, CancellationToken ct)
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

    internal static UpdateException Strange(Exception? ex = null) => new("O GitHub respondeu algo que o ModBridge não entendeu.", ex);

    /// <summary>Lê um arquivo pequeno.</summary>
    public async Task<byte[]> BytesAsync(string address, CancellationToken ct)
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
