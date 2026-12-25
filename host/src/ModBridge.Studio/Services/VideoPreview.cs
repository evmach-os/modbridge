using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Web.WebView2.Core;

namespace ModBridge.Studio.Services;

/// <summary>
/// Mostra ao painel UM vídeo do computador, o que o usuário escolheu, num endereço que só existe dentro do WebView2
/// (<c>https://video.modbridge/&lt;chave&gt;</c>). Nada vai para a rede, e outro arquivo da pasta não é alcançável.
/// </summary>
internal sealed class VideoPreview
{
    private const string Origin = "https://video.modbridge/";

    /// <summary>Quanto vai por resposta: o player pede o resto em seguida, a partir de onde parou.</summary>
    private const int Chunk = 4 << 20;

    private volatile Shared? _shared;

    /// <summary>Liga o endereço a um WebView2 (uma vez por instância dele).</summary>
    public void Attach(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += async (_, e) =>
        {
            if (!e.Request.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            using var deferral = e.GetDeferral();
            try
            {
                e.Response = await RespondAsync(core.Environment, e.Request);
            }
            catch (Exception ex)
            {
                // O arquivo saiu do lugar, ou o WebView2 fechou no meio: sem prévia, o resto do diálogo funciona.
                StudioDiagnostics.Write("prévia do vídeo", ex);
            }
        };
    }

    /// <summary>Passa a servir este vídeo (e só ele).</summary>
    /// <returns>O endereço para o elemento <c>video</c>.</returns>
    public string Share(string path)
    {
        var shared = new Shared(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), path);
        _shared = shared;
        return Origin + shared.Key;
    }

    /// <summary>Deixa de servir.</summary>
    public void Clear() => _shared = null;

    /// <summary>O pedaço pedido por um cabeçalho <c>Range</c> (<c>bytes=a-b</c>, <c>bytes=a-</c> ou <c>bytes=-n</c>); nulo = fora do arquivo.</summary>
    internal static (long Start, int Count)? Slice(string? range, long length)
    {
        long start = 0, end = length - 1;
        if (range is { Length: > 6 } && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var parts = range[6..].Split(',')[0].Split('-', 2);
            var from = Parse(parts[0]);
            var to = parts.Length > 1 ? Parse(parts[1]) : null;
            (start, end) = (from, to) switch
            {
                ({ } a, { } b) => (a, Math.Min(b, end)),
                ({ } a, null) => (a, end),
                (null, { } n) => (Math.Max(0, length - n), end),
                _ => (start, end),
            };
        }

        return start < 0 || start > end || start >= length ? null : (start, (int)Math.Min(Chunk, end - start + 1));

        static long? Parse(string text) => long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private async Task<CoreWebView2WebResourceResponse> RespondAsync(CoreWebView2Environment environment, CoreWebView2WebResourceRequest request)
    {
        if (_shared is not { } shared || new Uri(request.Uri).AbsolutePath.Trim('/') != shared.Key || !File.Exists(shared.Path))
        {
            return environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
        }

        await using var file = new FileStream(shared.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
        var length = file.Length;
        var range = request.Headers.Contains("Range") ? request.Headers.GetHeader("Range") : null;
        if (Slice(range, length) is not { } slice)
        {
            return environment.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{length}");
        }

        var data = new byte[slice.Count];
        file.Position = slice.Start;
        await file.ReadExactlyAsync(data);
        var type = Path.GetExtension(shared.Path).Equals(".webm", StringComparison.OrdinalIgnoreCase) ? "video/webm" : "video/mp4";
        return environment.CreateWebResourceResponse(
            new MemoryStream(data),
            206,
            "Partial Content",
            $"Content-Type: {type}\r\nContent-Length: {slice.Count}\r\nContent-Range: bytes {slice.Start}-{slice.Start + slice.Count - 1}/{length}\r\nAccept-Ranges: bytes\r\nCache-Control: no-store");
    }

    private sealed record Shared(string Key, string Path);
}
