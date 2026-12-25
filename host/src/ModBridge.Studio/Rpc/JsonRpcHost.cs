using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace ModBridge.Studio.Rpc;

/// <summary>Erro de RPC com código opcional (vai para o front-end como <c>{id, error:{message, code}}</c>).</summary>
internal sealed class RpcException : Exception
{
    public RpcException(string message, string? code = null)
        : base(message)
    {
        Code = code;
    }

    public string? Code { get; }
}

internal sealed record RpcResponse(long Id, object? Result);

internal sealed record RpcErrorBody(string Message, string? Code);

internal sealed record RpcErrorResponse(long Id, RpcErrorBody Error);

internal sealed record RpcNotification(string Method, object? Params);

/// <summary>
/// JSON-RPC simples sobre <c>window.chrome.webview.postMessage</c> / <c>WebMessageReceived</c>.
/// <list type="bullet">
/// <item>Pedido do front-end: <c>{id, method, params}</c> → resposta <c>{id, result}</c> ou <c>{id, error:{message, code}}</c>.</item>
/// <item>Notificação (sem <c>id</c>), nos dois sentidos: <c>{method, params}</c>.</item>
/// <item><c>$/cancel {id}</c> cancela um pedido em andamento (o handler recebe o <see cref="CancellationToken"/>).</item>
/// </list>
/// Os handlers rodam na thread da UI, em ordem de chegada (cada mensagem é adiada com
/// <see cref="Dispatcher.InvokeAsync(Action, DispatcherPriority)"/>: nada roda dentro do evento do WebView2, o que permite
/// diálogos modais nos handlers). Trabalho pesado deve ir para <see cref="Task.Run(Func{Task})"/> dentro do handler.
/// </summary>
internal sealed class JsonRpcHost
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private delegate Task<object?> RequestHandler(JsonElement parameters, CancellationToken ct);

    private delegate void NotificationHandler(JsonElement parameters);

    private readonly Dispatcher _dispatcher;
    private readonly string _expectedOrigin;
    private readonly Dictionary<string, RequestHandler> _requests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NotificationHandler> _notifications = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, CancellationTokenSource> _inflight = new();
    private CoreWebView2? _web;

    public JsonRpcHost(Dispatcher dispatcher, string expectedOrigin)
    {
        _dispatcher = dispatcher;
        _expectedOrigin = expectedOrigin;
    }

    /// <summary>Falha num handler de notificação ou na serialização (para o log do Studio).</summary>
    public event Action<string, Exception>? HandlerFailed;

    /// <summary>Liga ao WebView2 (chamar na thread da UI).</summary>
    public void Attach(CoreWebView2 web)
    {
        Detach();
        _web = web;
        web.WebMessageReceived += OnWebMessageReceived;
    }

    /// <summary>Desliga do WebView2 e cancela os pedidos em andamento.</summary>
    public void Detach()
    {
        var web = _web;
        _web = null;
        if (web is not null)
        {
            try
            {
                web.WebMessageReceived -= OnWebMessageReceived;
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
            }
        }

        foreach (var cts in _inflight.Values)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    // ------------------------------------------------------------------ registro (tipado)

    /// <summary>Pedido com parâmetros.</summary>
    public void Handle<TParams, TResult>(string method, Func<TParams, CancellationToken, Task<TResult>> handler)
    {
        _requests[method] = async (parameters, ct) =>
        {
            var typed = ReadParams<TParams>(parameters, method);
            return await handler(typed, ct);
        };
    }

    /// <summary>Pedido sem parâmetros.</summary>
    public void Handle<TResult>(string method, Func<CancellationToken, Task<TResult>> handler)
    {
        _requests[method] = async (_, ct) => await handler(ct);
    }

    /// <summary>Notificação do front-end (sem resposta).</summary>
    public void On<TParams>(string method, Action<TParams> handler)
    {
        _notifications[method] = parameters => handler(ReadParams<TParams>(parameters, method));
    }

    // ------------------------------------------------------------------ envio

    /// <summary>Notificação para o front-end. Pode ser chamada de qualquer thread.</summary>
    public void Notify(string method, object? parameters)
    {
        string json;
        try
        {
            json = JsonSerializer.Serialize(new RpcNotification(method, parameters), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            HandlerFailed?.Invoke(method, ex);
            return;
        }

        Post(json);
    }

    private void SendResult(long id, object? result)
    {
        string json;
        try
        {
            json = JsonSerializer.Serialize(new RpcResponse(id, result), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            SendError(id, "Falha ao serializar a resposta: " + ex.Message, "internal");
            return;
        }

        Post(json);
    }

    private void SendError(long id, string message, string? code)
    {
        Post(JsonSerializer.Serialize(new RpcErrorResponse(id, new RpcErrorBody(message, code)), JsonOptions));
    }

    private void Post(string json)
    {
        if (_dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.InvokeAsync(() => Post(json));
            return;
        }

        var web = _web;
        if (web is null)
        {
            return;
        }

        try
        {
            web.PostWebMessageAsJson(json);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException or ArgumentException)
        {
            // Página recarregando ou WebView2 fechando: a mensagem se perde (o front-end ressincroniza no app/init).
        }
    }

    // ------------------------------------------------------------------ recebimento

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string json;
        try
        {
            if (!e.Source.StartsWith(_expectedOrigin, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            json = e.WebMessageAsJson;
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or InvalidOperationException)
        {
            return;
        }

        // Nunca roda handler dentro do evento do WebView2 (reentrância / diálogos modais). A fila do Dispatcher
        // mantém a ordem de chegada.
        _dispatcher.InvokeAsync(() => Process(json), DispatcherPriority.Normal);
    }

    private void Process(string json)
    {
        long? id = null;
        string? method = null;
        JsonElement parameters = default;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (root.TryGetProperty("id", out var idElement)
                && idElement.ValueKind == JsonValueKind.Number
                && idElement.TryGetInt64(out var idValue))
            {
                id = idValue;
            }

            if (root.TryGetProperty("method", out var methodElement) && methodElement.ValueKind == JsonValueKind.String)
            {
                method = methodElement.GetString();
            }

            if (root.TryGetProperty("params", out var paramsElement))
            {
                parameters = paramsElement.Clone();
            }
        }
        catch (JsonException ex)
        {
            HandlerFailed?.Invoke("(mensagem inválida)", ex);
            return;
        }

        if (string.IsNullOrEmpty(method))
        {
            return;
        }

        if (id is { } requestId)
        {
            _ = RunRequestAsync(requestId, method, parameters);
        }
        else
        {
            RunNotification(method, parameters);
        }
    }

    private void RunNotification(string method, JsonElement parameters)
    {
        if (method == "$/cancel")
        {
            if (parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("id", out var idElement)
                && idElement.ValueKind == JsonValueKind.Number
                && idElement.TryGetInt64(out var id)
                && _inflight.TryGetValue(id, out var cts))
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            return;
        }

        if (!_notifications.TryGetValue(method, out var handler))
        {
            return;
        }

        try
        {
            handler(parameters);
        }
        catch (Exception ex)
        {
            HandlerFailed?.Invoke(method, ex);
        }
    }

    private async Task RunRequestAsync(long id, string method, JsonElement parameters)
    {
        if (!_requests.TryGetValue(method, out var handler))
        {
            SendError(id, $"Método desconhecido: {method}", "methodNotFound");
            return;
        }

        using var cts = new CancellationTokenSource();
        _inflight[id] = cts;
        try
        {
            var result = await handler(parameters, cts.Token);
            SendResult(id, result);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            SendError(id, "Cancelado.", "cancelled");
        }
        catch (Exception ex)
        {
            SendError(id, Describe(ex), ex is RpcException rpc ? rpc.Code : null);
        }
        finally
        {
            _inflight.TryRemove(id, out _);
        }
    }

    // ------------------------------------------------------------------ util

    private static T ReadParams<T>(JsonElement parameters, string method)
    {
        if (parameters.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            throw new RpcException($"{method}: parâmetros ausentes.", "invalidParams");
        }

        try
        {
            return parameters.Deserialize<T>(JsonOptions)
                ?? throw new RpcException($"{method}: parâmetros inválidos.", "invalidParams");
        }
        catch (JsonException ex)
        {
            throw new RpcException($"{method}: parâmetros inválidos ({ex.Message}).", "invalidParams");
        }
    }

    /// <summary>Mensagem para o usuário (desembrulha AggregateException/TargetInvocationException).</summary>
    public static string Describe(Exception ex)
    {
        while (true)
        {
            switch (ex)
            {
                case AggregateException { InnerExceptions.Count: 1 } aggregate:
                    ex = aggregate.InnerExceptions[0];
                    continue;
                case System.Reflection.TargetInvocationException { InnerException: { } inner }:
                    ex = inner;
                    continue;
            }

            return string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        }
    }
}
