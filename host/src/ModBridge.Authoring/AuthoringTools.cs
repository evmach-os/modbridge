using System.Diagnostics;
using System.Text;

namespace ModBridge.Authoring;

/// <summary>
/// Onde estão as ferramentas de autoria (<c>tools/mb-blender</c> e <c>tools/mb-avatar</c>): ao lado do app (o build e o publish as
/// copiam para <c>&lt;app&gt;/tools</c>) ou, rodando do repositório, na pasta <c>tools</c> dele. <c>MODBRIDGE_TOOLS</c> troca a pasta.
/// </summary>
public static class AuthoringTools
{
    /// <summary>Variável de ambiente com a pasta <c>tools</c> (desenvolvimento e testes).</summary>
    public const string EnvironmentVariable = "MODBRIDGE_TOOLS";

    /// <summary>Pasta do add-on do Blender (com <c>iniciar.py</c>).</summary>
    public static string Blender => Find("mb-blender", "iniciar.py");

    /// <summary>Pasta do mb-avatar (de onde roda <c>python -m mb_avatar</c>).</summary>
    public static string Avatar => Find("mb-avatar", Path.Combine("mb_avatar", "__main__.py"));

    private static string Find(string tool, string marker)
    {
        var custom = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(Path.Combine(custom, tool, marker)))
        {
            return Path.GetFullPath(Path.Combine(custom, tool));
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tools", tool);
            if (File.Exists(Path.Combine(candidate, marker)))
            {
                return candidate;
            }
        }

        throw new AuthoringException($"A ferramenta {tool} não veio com esta instalação do ModBridge (pasta tools\\{tool}).");
    }
}

/// <summary>Roda uma ferramenta de linha de comando sem janela, entregando cada linha da saída.</summary>
internal static class ProcessRunner
{
    /// <summary>Código de saída e as últimas linhas (para a mensagem de erro). Cancelar encerra o processo e os filhos dele.</summary>
    public static async Task<(int Code, IReadOnlyList<string> Tail)> RunAsync(
        string file, IEnumerable<string> args, string? workingDirectory, Action<string>? line, CancellationToken ct)
    {
        var info = new ProcessStartInfo(file)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? string.Empty,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        var tail = new Queue<string>();
        void Receive(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            lock (tail)
            {
                tail.Enqueue(text.TrimEnd());
                if (tail.Count > 15)
                {
                    tail.Dequeue();
                }
            }

            line?.Invoke(text.TrimEnd());
        }

        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => Receive(e.Data);
        process.ErrorDataReceived += (_, e) => Receive(e.Data);
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new AuthoringException($"Não foi possível abrir {Path.GetFileName(file)}: {ex.Message}", ex);
        }

        process.StandardInput.Close();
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
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Já terminou.
            }

            throw;
        }

        lock (tail)
        {
            return (process.ExitCode, tail.ToList());
        }
    }
}
