using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ModBridge.Coop.Meeting;

/// <summary>
/// O serviço que apresenta computadores em redes diferentes. Funciona sem conta. Só leva a sala e os sinais; o jogo vai direto de um
/// computador ao outro, ou pelo relé.
/// </summary>
public sealed class MeetingClient : IDisposable
{
    private const string Route = "comunidade/api/v1/public/jogo/";
    private const int Largest = 256 * 1024;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    /// <param name="server">O endereço do serviço (ver <see cref="Clean"/>).</param>
    /// <param name="handler">Outro transporte, nos testes.</param>
    public MeetingClient(Uri server, HttpMessageHandler? handler = null)
    {
        // Um redirecionamento levaria a credencial da sala a outro lugar.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(server, Route), Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = Largest,
        };
    }

    /// <summary>O endereço escrito pela pessoa: https, ou http só neste computador (testes). Nulo = não serve.</summary>
    public static Uri? Clean(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            ? new Uri(uri.GetLeftPart(UriPartial.Authority) + "/")
            : null;

    /// <summary>Abre a sala.</summary>
    public Task<MeetingEntryDto> OpenAsync(string game, uint size, string name, string fingerprint, bool friendsEnter, CancellationToken ct) =>
        CallAsync<MeetingEntryDto>(HttpMethod.Post, "salas", null, new { jogo = game, maximo = size, apelido = name, impressao = fingerprint, amigosEntramDireto = friendsEnter }, ct);

    /// <summary>Reabre a mesma sala depois de o serviço reiniciar.</summary>
    public Task<MeetingRoomDto> ResumeAsync(string access, string resume, CancellationToken ct) =>
        CallAsync<MeetingRoomDto>(HttpMethod.Post, "salas/retomar", access, new { retomada = resume }, ct);

    /// <summary>Olha a sala de um link.</summary>
    public Task<MeetingPreviewDto> PreviewAsync(string code, CancellationToken ct) => CallAsync<MeetingPreviewDto>(HttpMethod.Post, "previa", null, new { codigo = code }, ct);

    /// <summary>Pede para entrar.</summary>
    public Task<MeetingEntryDto> AskAsync(string code, string name, string fingerprint, CancellationToken ct) =>
        CallAsync<MeetingEntryDto>(HttpMethod.Post, "entradas", null, new { codigo = code, apelido = name, impressao = fingerprint }, ct);

    /// <summary>Espera novidades por até <paramref name="wait"/> segundos. É também o sinal de vida.</summary>
    public Task<MeetingNewsDto> NewsAsync(string room, string access, long since, int wait, CancellationToken ct) =>
        CallAsync<MeetingNewsDto>(HttpMethod.Get, $"salas/{room}/novidades?desde={since}&espera={wait}", access, null, ct, TimeSpan.FromSeconds(wait));

    /// <summary>Aceita ou recusa alguém.</summary>
    public Task<MeetingRoomDto> ApproveAsync(string room, string access, string person, bool accept, CancellationToken ct) =>
        CallAsync<MeetingRoomDto>(HttpMethod.Put, $"salas/{room}/pessoas/{person}", access, new { aprovar = accept }, ct);

    /// <summary>Tira alguém, ou sai.</summary>
    public Task RemoveAsync(string room, string access, string person, CancellationToken ct) => CallAsync<object>(HttpMethod.Delete, $"salas/{room}/pessoas/{person}", access, null, ct);

    /// <summary>Encerra a sala.</summary>
    public Task CloseAsync(string room, string access, CancellationToken ct) => CallAsync<object>(HttpMethod.Delete, $"salas/{room}", access, null, ct);

    /// <summary>Um link novo.</summary>
    public Task<MeetingLinkDto> LinkAsync(string room, string access, CancellationToken ct) => CallAsync<MeetingLinkDto>(HttpMethod.Post, $"salas/{room}/links", access, new { }, ct);

    /// <summary>Manda um sinal a outra vaga.</summary>
    public Task SignalAsync(string room, string access, uint slot, string data, CancellationToken ct) =>
        CallAsync<object>(HttpMethod.Post, $"salas/{room}/sinais", access, new { para = slot, dados = data }, ct);

    /// <summary>Pede um bilhete do relé. O anterior deixa de valer.</summary>
    public Task<MeetingRelayDto> RelayAsync(string room, string access, CancellationToken ct) => CallAsync<MeetingRelayDto>(HttpMethod.Post, $"salas/{room}/rele", access, new { }, ct);

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();

    private async Task<T> CallAsync<T>(HttpMethod method, string path, string? access, object? body, CancellationToken ct, TimeSpan held = default)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Content = body is null ? null : JsonContent.Create(body, options: s_json);
        if (access is not null)
        {
            request.Headers.Add("X-Sala-Acesso", access);
        }

        using var late = CancellationTokenSource.CreateLinkedTokenSource(ct);
        late.CancelAfter(Longest + held);
        try
        {
            using var response = await _http.SendAsync(request, late.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted && typeof(T) == typeof(object))
            {
                return default!;
            }

            var envelope = await response.Content.ReadFromJsonAsync<Envelope>(s_json, late.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode && envelope is { IsSuccess: true, Value: { } value } && value.Deserialize<T>(s_json) is { } read)
            {
                return read;
            }

            var code = envelope?.Code ?? "";
            throw new MeetingException(code, MeetingErrors.Text(code), response.Headers.RetryAfter?.Delta);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new MeetingException("", MeetingErrors.Text("")); // sem o texto original: ele traz o endereço
        }
    }

    // `value` de um erro tem outro formato (ou nenhum): só é lido quando deu certo.
    private sealed record Envelope(bool IsSuccess, JsonElement? Value, string? Code);
}
