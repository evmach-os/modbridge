using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ModBridge.Runtime;

/// <summary>
/// Driver do controle virtual (ViGEmBus, CONTRACTS §9). A instalação é feita pela CLI do bridge
/// (<c>modbridge setup gamepad --yes</c>), que baixa o instalador oficial, confere SHA-256 e assinatura e o
/// executa com elevação (o Windows mostra o UAC). O consentimento é pedido antes, na GUI.
/// </summary>
public static class GamepadDriver
{
    /// <summary>Roda <c>modbridge.exe setup gamepad --yes</c> e devolve o código de saída (0 = ok).</summary>
    /// <param name="cliPath">Caminho do <c>modbridge.exe</c> (nulo = <see cref="BridgeLocator.FindCliExe"/>).</param>
    /// <param name="ct">Cancelamento (encerra a CLI; o instalador elevado, se já aberto, segue sozinho).</param>
    /// <exception cref="FileNotFoundException">A CLI não foi encontrada.</exception>
    public static Task<int> RunSetupAsync(string? cliPath = null, CancellationToken ct = default) =>
        RunSetupAsync(cliPath, null, ct);

    /// <summary>Como <see cref="RunSetupAsync(string, CancellationToken)"/>, repassando cada linha da saída da CLI.</summary>
    /// <param name="cliPath">Caminho do <c>modbridge.exe</c> (nulo = <see cref="BridgeLocator.FindCliExe"/>).</param>
    /// <param name="output">Recebe cada linha do stdout/stderr (pode ser chamado de outra thread).</param>
    /// <param name="ct">Cancelamento.</param>
    /// <exception cref="FileNotFoundException">A CLI não foi encontrada.</exception>
    public static async Task<int> RunSetupAsync(string? cliPath, Action<string>? output, CancellationToken ct = default)
    {
        var exe = BridgeLocator.FindCliExe(cliPath)
                  ?? throw new FileNotFoundException(
                      $"{BridgeLocator.CliExeName} não encontrado (procurado em {BridgeLocator.BridgeExeEnvironmentVariable}, " +
                      $"{Path.Combine(AppContext.BaseDirectory, "bridge")} e bridge/target/ do repositório).",
                      cliPath ?? BridgeLocator.CliExeName);

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
        };
        psi.ArgumentList.Add("setup");
        psi.ArgumentList.Add("gamepad");
        psi.ArgumentList.Add("--yes");

        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => Forward(output, e.Data);
        process.ErrorDataReceived += (_, e) => Forward(output, e.Data);
        if (!process.Start())
        {
            throw new InvalidOperationException($"Não foi possível iniciar {exe}.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException
                                           or AggregateException)
            {
            }

            throw;
        }

        return process.ExitCode;
    }

    private static void Forward(Action<string>? output, string? line)
    {
        if (line is null || output is null)
        {
            return;
        }

        try
        {
            output(line);
        }
        catch (Exception)
        {
            // Callback do app: não deixa derrubar a leitura da saída.
        }
    }
}
