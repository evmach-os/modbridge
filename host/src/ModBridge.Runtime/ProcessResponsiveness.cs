using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ModBridge.Runtime;

/// <summary>
/// O Windows 11 desacelera programas sem janela à vista: núcleos econômicos e relógio grosso, o que atrasa cada ciclo do mod. Com o
/// jogo na frente o ModBridge está sempre assim; aqui ele pede para ficar de fora. Não muda a prioridade: o jogo continua na frente.
/// </summary>
public static class ProcessResponsiveness
{
    private const int ProcessPowerThrottling = 4;
    private const uint ExecutionSpeed = 0x1;
    private const uint IgnoreTimerResolution = 0x4;

    /// <summary>Pede para este processo não ser desacelerado. Falso se o Windows não aceitou (versão antiga).</summary>
    public static bool Keep(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        // Controlado e desligado = nunca desacelerar; deixar de fora = o Windows decide.
        var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed | IgnoreTimerResolution, StateMask = 0 };
        try
        {
            return SetProcessInformation(process.SafeHandle, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or EntryPointNotFoundException)
        {
            return false; // já fechou, ou Windows sem isto
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(SafeHandle process, int kind, ref PowerThrottlingState state, uint size);
}
