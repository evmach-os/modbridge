using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Input virtual do bridge (serviço <c>Input</c>): teclado e mouse via SendInput e controle Xbox 360 via
/// ViGEmBus. Independe do jogo (capacidades <c>input.*</c>).
/// </summary>
public sealed class InputApi
{
    private readonly ModBridgeClient _client;

    internal InputApi(ModBridgeClient client)
    {
        _client = client;
    }

    /// <summary>Envia ações de teclado cruas (<c>input.keyboard</c>).</summary>
    public async Task<CommandReply> SendKeysAsync(SendKeysRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reply = await _client.InvokeAsync(
            o => _client.Raw.Input.SendKeysAsync(request, o),
            CapabilityNames.InputKeyboard,
            ct).ConfigureAwait(false);
        return CommandReplies.EnsureOk(reply, CapabilityNames.InputKeyboard);
    }

    /// <summary>Toca uma tecla (ex.: <c>"W"</c>, <c>"SPACE"</c>, <c>"F3"</c>).</summary>
    public Task<CommandReply> TapKeyAsync(
        string key,
        TimeSpan hold = default,
        string? focusWindow = null,
        CancellationToken ct = default) =>
        SendKeysAsync(KeyRequest(key, KeyActionType.Tap, hold, focusWindow), ct);

    /// <summary>Pressiona (sem soltar) uma tecla.</summary>
    public Task<CommandReply> PressKeyAsync(string key, string? focusWindow = null, CancellationToken ct = default) =>
        SendKeysAsync(KeyRequest(key, KeyActionType.Press, TimeSpan.Zero, focusWindow), ct);

    /// <summary>Solta uma tecla.</summary>
    public Task<CommandReply> ReleaseKeyAsync(string key, string? focusWindow = null, CancellationToken ct = default) =>
        SendKeysAsync(KeyRequest(key, KeyActionType.Release, TimeSpan.Zero, focusWindow), ct);

    /// <summary>Digita texto Unicode.</summary>
    public Task<CommandReply> TypeTextAsync(string text, string? focusWindow = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SendKeysAsync(new SendKeysRequest { Text = text, FocusWindow = focusWindow ?? string.Empty }, ct);
    }

    /// <summary>Envia ações de mouse cruas (<c>input.mouse</c>).</summary>
    public async Task<CommandReply> SendMouseAsync(SendMouseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reply = await _client.InvokeAsync(
            o => _client.Raw.Input.SendMouseAsync(request, o),
            CapabilityNames.InputMouse,
            ct).ConfigureAwait(false);
        return CommandReplies.EnsureOk(reply, CapabilityNames.InputMouse);
    }

    /// <summary>Move o mouse relativamente (pixels).</summary>
    public Task<CommandReply> MoveMouseAsync(int dx, int dy, CancellationToken ct = default) =>
        SendMouseAsync(MouseRequest(new MouseAction { Type = MouseActionType.MoveRelative, X = dx, Y = dy }), ct);

    /// <summary>Move o mouse para coordenadas de tela.</summary>
    public Task<CommandReply> MoveMouseToAsync(int x, int y, CancellationToken ct = default) =>
        SendMouseAsync(MouseRequest(new MouseAction { Type = MouseActionType.MoveAbsolute, X = x, Y = y }), ct);

    /// <summary>Clica (<c>"left"</c>, <c>"right"</c>, <c>"middle"</c>, <c>"x1"</c>, <c>"x2"</c>).</summary>
    public Task<CommandReply> ClickAsync(string button = "left", TimeSpan hold = default, CancellationToken ct = default) =>
        SendMouseAsync(
            MouseRequest(new MouseAction
            {
                Type = MouseActionType.ButtonTap,
                Button = button,
                HoldMs = hold <= TimeSpan.Zero ? 0 : (long)hold.TotalMilliseconds,
            }),
            ct);

    /// <summary>Roda a roda do mouse (positivo = para cima).</summary>
    public Task<CommandReply> ScrollAsync(int clicks, CancellationToken ct = default) =>
        SendMouseAsync(MouseRequest(new MouseAction { Type = MouseActionType.Wheel, Wheel = clicks }), ct);

    /// <summary>
    /// Define o estado completo do controle virtual (<c>input.gamepad</c>). Com <paramref name="hold"/> &gt; 0 e
    /// <paramref name="releaseAfter"/>, volta ao neutro depois.
    /// </summary>
    public async Task<CommandReply> SendGamepadAsync(
        GamepadState state,
        uint padIndex = 0,
        TimeSpan hold = default,
        bool releaseAfter = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        var request = new SendGamepadRequest
        {
            PadIndex = padIndex,
            State = state,
            HoldMs = hold <= TimeSpan.Zero ? 0 : (long)hold.TotalMilliseconds,
            ReleaseAfter = releaseAfter,
        };
        var reply = await _client.InvokeAsync(
            o => _client.Raw.Input.SendGamepadAsync(request, o),
            CapabilityNames.InputGamepad,
            ct).ConfigureAwait(false);
        return CommandReplies.EnsureOk(reply, CapabilityNames.InputGamepad);
    }

    /// <summary>Estado do input virtual (inclui o motivo quando o controle virtual está indisponível).</summary>
    public Task<InputStatus> GetStatusAsync(CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Input.GetInputStatusAsync(new GetInputStatusRequest(), o), null, ct);

    private static SendKeysRequest KeyRequest(string key, KeyActionType type, TimeSpan hold, string? focusWindow)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var request = new SendKeysRequest { FocusWindow = focusWindow ?? string.Empty };
        request.Actions.Add(new KeyAction
        {
            Key = key,
            Type = type,
            HoldMs = hold <= TimeSpan.Zero ? 0 : (long)hold.TotalMilliseconds,
        });
        return request;
    }

    private static SendMouseRequest MouseRequest(MouseAction action)
    {
        var request = new SendMouseRequest();
        request.Actions.Add(action);
        return request;
    }
}
