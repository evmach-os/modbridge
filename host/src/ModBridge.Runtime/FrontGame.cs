using System.Runtime.InteropServices;
using ModBridge.Protocol.V1;

namespace ModBridge.Runtime;

/// <summary>Com mais de um jogo aberto: qual está na frente (pela ordem das janelas, mesmo com o Studio por cima).</summary>
public static class FrontGame
{
    /// <summary>A sessão cuja janela está mais à frente; nula = nenhuma tem janela visível.</summary>
    public static SessionInfo? Of(IReadOnlyList<SessionInfo> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (!OperatingSystem.IsWindows() || sessions.All(s => s.ProcessId == 0))
        {
            return null;
        }

        SessionInfo? front = null;
        _ = EnumWindows(
            (window, data) =>
            {
                // Minimizado não está na frente; as janelas vêm da de cima para a de baixo.
                if (!IsWindowVisible(window) || IsIconic(window))
                {
                    return true;
                }

                _ = GetWindowThreadProcessId(window, out var pid);
                front = pid == 0 ? null : sessions.FirstOrDefault(s => s.ProcessId == pid);
                return front is null;
            },
            0);
        return front;
    }

    private delegate bool EnumProc(nint window, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumProc proc, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
