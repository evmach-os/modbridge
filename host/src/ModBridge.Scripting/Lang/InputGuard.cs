using System.Runtime.InteropServices;
using ModBridge.Protocol.V1;

namespace ModBridge.Scripting.Lang;

/// <summary>A janela do jogo, como o <see cref="InputGuard"/> a consulta.</summary>
internal interface IGameWindow
{
    /// <summary>A janela na frente é do processo?</summary>
    bool IsFront(uint processId);

    /// <summary>O ponteiro do mouse está sobre uma janela do processo?</summary>
    bool IsUnderCursor(uint processId);
}

/// <summary>
/// Teclado, mouse e controle virtuais nos scripts em Lua e JavaScript: só com a janela do jogo na frente, sem a tecla
/// Windows nem atalhos do sistema. Sem isso, um script abriria programas pelo teclado.
/// </summary>
internal sealed class InputGuard(IGameWindow window)
{
    private const string Where = "teclado, mouse e controle virtuais só funcionam com a janela do jogo na frente";

    private static readonly HashSet<string> s_never = new(StringComparer.Ordinal)
    {
        "WIN", "LWIN", "RWIN", "SUPER", "META", "APPS", "CONTEXTMENU", "PRINTSCREEN", "PRTSC", "SNAPSHOT",
    };

    private static readonly HashSet<string> s_alt = new(StringComparer.Ordinal) { "ALT", "LALT", "LMENU", "LEFTALT", "RALT", "RMENU", "RIGHTALT", "ALTGR" };

    private static readonly HashSet<string> s_control = new(StringComparer.Ordinal)
    {
        "CTRL", "CONTROL", "LCTRL", "LCONTROL", "LEFTCTRL", "RCTRL", "RCONTROL", "RIGHTCTRL",
    };

    // Alt+Tab, Alt+Esc, Alt+F4, Alt+Espaço, Ctrl+Esc, Ctrl+Shift+Esc, Ctrl+Alt+Del, Ctrl+Alt+Tab.
    private static readonly HashSet<string> s_withModifier = new(StringComparer.Ordinal)
    {
        "TAB", "ESC", "ESCAPE", "F4", "SPACE", "SPACEBAR", "DEL", "DELETE",
    };

    private readonly object _lock = new();
    private readonly HashSet<string> _held = new(StringComparer.Ordinal);

    /// <summary>Confere um pedido; exceção = recusado.</summary>
    public void Check(uint processId, object request)
    {
        switch (request)
        {
            case SendKeysRequest keys:
                NoFocus(keys.FocusWindow);
                lock (_lock)
                {
                    // Soltar tecla vale sempre: senão ela ficaria presa ao sair do jogo.
                    if (keys.Text.Length > 0 || keys.Actions.Any(a => a.Type != KeyActionType.Release))
                    {
                        Front(processId);
                    }

                    CheckKeys(keys);
                }

                break;
            case SendMouseRequest mouse:
                NoFocus(mouse.FocusWindow);
                if (mouse.Actions.All(a => a.Type == MouseActionType.ButtonRelease))
                {
                    break;
                }

                Front(processId);
                CheckMouse(processId, mouse);
                break;
            case GamepadState pad:
                if (pad.Buttons.Any(b => string.Equals(b.Trim(), "GUIDE", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException("o botão GUIDE abre a barra do Windows e não está disponível em scripts Lua e JavaScript");
                }

                Front(processId);
                break;
            default:
                throw new InvalidOperationException($"pedido de entrada desconhecido: {request.GetType().Name}");
        }
    }

    private void Front(uint processId)
    {
        if (processId == 0)
        {
            throw new InvalidOperationException(Where + ", e este jogo não informa qual é a janela dele");
        }

        if (!window.IsFront(processId))
        {
            throw new InvalidOperationException(Where);
        }
    }

    private static void NoFocus(string title)
    {
        if (title.Length > 0)
        {
            throw new InvalidOperationException("focusWindow não está disponível em scripts Lua e JavaScript: " + Where);
        }
    }

    private void CheckKeys(SendKeysRequest request)
    {
        // Num conjunto à parte: um pedido recusado não muda o que está pressionado.
        var held = new HashSet<string>(_held, StringComparer.Ordinal);
        foreach (var action in request.Actions)
        {
            var key = Normalize(action.Key);
            if (action.Type == KeyActionType.Release)
            {
                held.Remove(key);
                continue;
            }

            if (s_never.Contains(key))
            {
                throw new InvalidOperationException($"a tecla {action.Key} é do sistema e não está disponível em scripts Lua e JavaScript");
            }

            var modifier = s_alt.Contains(key) || s_control.Contains(key);
            if ((s_withModifier.Contains(key) && held.Any(h => s_alt.Contains(h) || s_control.Contains(h))) || (modifier && held.Any(s_withModifier.Contains)))
            {
                throw new InvalidOperationException($"{string.Join("+", held.Append(key))} é um atalho do sistema e não está disponível em scripts Lua e JavaScript");
            }

            if (action.Type == KeyActionType.Press)
            {
                held.Add(key);
            }
        }

        _held.Clear();
        _held.UnionWith(held);
    }

    private void CheckMouse(uint processId, SendMouseRequest request)
    {
        var moved = false;
        foreach (var action in request.Actions)
        {
            if (action.Type is MouseActionType.MoveAbsolute or MouseActionType.MoveRelative)
            {
                moved = true;
            }
            else if (action.Type != MouseActionType.ButtonRelease)
            {
                if (moved)
                {
                    throw new InvalidOperationException("mova o mouse num pedido e clique em outro: antes do clique o ModBridge confere se o ponteiro está no jogo");
                }

                if (!window.IsUnderCursor(processId))
                {
                    throw new InvalidOperationException("o ponteiro do mouse está fora da janela do jogo");
                }
            }
        }
    }

    /// <summary>Mesma leitura do bridge (<c>keyboard.rs</c>): sem separadores, em maiúsculas e sem <c>VK</c>/<c>KEY</c>.</summary>
    internal static string Normalize(string key)
    {
        if (key == " ")
        {
            return "SPACE";
        }

        var text = new string([.. key.Trim().Where(c => c is not ('_' or '-' or ' '))]).ToUpperInvariant();
        for (var again = true; again;)
        {
            again = false;
            foreach (var prefix in (string[])["VK", "KEY"])
            {
                if (text.Length > prefix.Length && text.StartsWith(prefix, StringComparison.Ordinal))
                {
                    text = text[prefix.Length..];
                    again = true;
                }
            }
        }

        return text;
    }
}

/// <summary>A janela do jogo no Windows.</summary>
internal sealed partial class WindowsGameWindow : IGameWindow
{
    private const uint Root = 2; // GA_ROOT

    public bool IsFront(uint processId) => OperatingSystem.IsWindows() && Owner(GetForegroundWindow()) == processId;

    public bool IsUnderCursor(uint processId) =>
        OperatingSystem.IsWindows() && GetCursorPos(out var p) && Owner(GetAncestor(WindowFromPoint(p), Root)) == processId;

    private static uint Owner(nint window)
    {
        if (window == 0)
        {
            return 0;
        }

        _ = GetWindowThreadProcessId(window, out var pid);
        return pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
