using System.Diagnostics;
using System.IO;
using ModBridge.Installers;
using ModBridge.Runtime;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>O headset na tela Jogar, igual para todo jogo com VR.</summary>
internal sealed partial class RuntimeService
{
    private static readonly TimeSpan s_headsetLimit = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Há um headset conectado? Pergunta ao programa de VR num processo à parte. Só ao Virtual Desktop: perguntar aos outros abriria o
    /// programa deles na tela.
    /// </summary>
    public async Task<VrHeadsetDto> FindHeadsetAsync(CancellationToken ct)
    {
        var unknown = new VrHeadsetDto("unknown", null);
        if (OpenXrRuntimes.Active() is not { Exists: true, Asks: true } || BridgeLocator.FindBridgeExe() is not { } exe)
        {
            return unknown;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(s_headsetLimit);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(exe, "--vr-headset")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8,
            },
        };
        try
        {
            process.Start();
            var lines = (await process.StandardOutput.ReadToEndAsync(limit.Token)).Split('\n', StringSplitOptions.TrimEntries);
            return lines[0] switch
            {
                "connected" => new VrHeadsetDto("connected", lines.ElementAtOrDefault(2)),
                "missing" => new VrHeadsetDto("missing", null),
                _ => unknown,
            };
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.ComponentModel.Win32Exception or IOException)
        {
            try
            {
                process.Kill();
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // nem chegou a abrir, ou já fechou
            }

            return unknown;
        }
    }
}
