using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ModBridge.Runtime.Tests;

/// <summary>Um servidor deste computador no lugar do GitHub: só entrega o que o teste pôs em <see cref="Files"/>.</summary>
internal class LocalServer : IDisposable
{
    private readonly HttpListener _listener;

    public LocalServer()
    {
        for (var tries = 0; ; tries++)
        {
            Address = new Uri($"http://127.0.0.1:{Random.Shared.Next(20000, 60000)}/");
            _listener = new();
            try
            {
                _listener.Prefixes.Add(Address.AbsoluteUri);
                _listener.Start();
                break;
            }
            catch (HttpListenerException) when (tries < 20)
            {
                // porta ocupada: outra
            }
        }

        _ = Task.Run(ServeAsync);
    }

    public Uri Address { get; }

    /// <summary>Caminho e conteúdo. Com ">" no fim do caminho, o conteúdo é o endereço de um redirecionamento.</summary>
    public Dictionary<string, byte[]> Files { get; } = [];

    public string? UserAgent { get; private set; }

    /// <summary>Os caminhos pedidos, com o que veio depois do "?".</summary>
    public List<string> Asked { get; } = [];

    public DateTimeOffset? LimitUntil { get; set; }

    public void Dispose() => _listener.Close();

    public static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            var (request, response) = (context.Request, context.Response);
            UserAgent = request.UserAgent;
            Asked.Add(request.Url!.PathAndQuery);
            var path = request.Url.AbsolutePath;
            try
            {
                if (LimitUntil is { } until)
                {
                    response.StatusCode = 403;
                    response.Headers["x-ratelimit-reset"] = until.ToUnixTimeSeconds().ToString();
                }
                else if (Files.TryGetValue(path + ">", out var to))
                {
                    response.StatusCode = 302;
                    response.Headers["Location"] = Encoding.ASCII.GetString(to);
                }
                else if (Files.TryGetValue(path, out var bytes))
                {
                    await response.OutputStream.WriteAsync(bytes);
                }
                else
                {
                    response.StatusCode = 404;
                }

                response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                // o teste desistiu do download
            }
        }
    }
}
