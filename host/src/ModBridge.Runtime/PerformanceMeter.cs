using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ModBridge.Runtime;

/// <summary>Os arquivos da pasta <c>desempenho</c>: o registro dos quadros lentos, que o bridge grava, e as medidas guardadas.</summary>
/// <param name="directory">A pasta (nulo = a da pasta de dados).</param>
public sealed class PerformanceFiles(string? directory = null)
{
    /// <summary>Com este arquivo na pasta, o bridge não grava o registro (o mesmo nome de <c>measure/log.rs</c>).</summary>
    public const string OffFileName = "registro-desligado";

    /// <summary>A pasta.</summary>
    public string Directory { get; } = directory ?? ModBridgeHome.PathOf("desempenho");

    private string Measures => Path.Combine(Directory, "medidas");

    /// <summary>O registro dos quadros lentos está ligado? Vale na hora, também para um jogo já aberto.</summary>
    public bool RegisterOn
    {
        get => !File.Exists(Path.Combine(Directory, OffFileName));
        set
        {
            var mark = Path.Combine(Directory, OffFileName);
            if (value)
            {
                File.Delete(mark);
                return;
            }

            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(mark, "");
        }
    }

    /// <summary>O registro de um dia (nulo = nenhum quadro lento, ou nenhum jogo, nesse dia).</summary>
    public string? RegisterOf(DateTime day)
    {
        var file = Path.Combine(Directory, $"quadros-lentos-{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.csv");
        return File.Exists(file) ? file : null;
    }

    /// <summary>O texto do registro de um dia. O bridge pode estar gravando nele.</summary>
    public string? ReadRegister(DateTime day)
    {
        if (RegisterOf(day) is not { } file)
        {
            return null;
        }

        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>As medidas guardadas, da mais nova para a mais velha. Um arquivo estragado fica de fora.</summary>
    public IReadOnlyList<(string Id, JsonElement Result)> Kept()
    {
        if (!System.IO.Directory.Exists(Measures))
        {
            return [];
        }

        var all = new List<(string, JsonElement)>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Measures, "*.json").OrderDescending(StringComparer.Ordinal))
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(file));
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                {
                    all.Add((Path.GetFileNameWithoutExtension(file), json.RootElement.Clone()));
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
            }
        }

        return all;
    }

    /// <summary>Apaga uma medida guardada.</summary>
    /// <param name="id">O de <see cref="Kept"/>.</param>
    public void Forget(string id)
    {
        if (id.Length == 0 || id != Path.GetFileName(id) || id.Contains(':'))
        {
            throw new ArgumentException("Medida desconhecida.", nameof(id));
        }

        File.Delete(Path.Combine(Measures, id + ".json"));
    }
}

/// <summary>
/// O <c>modbridge medir</c> rodando ao lado, para a tela Desempenho: ao vivo, que não guarda nada, ou uma gravação. Um só por vez.
/// Fechar a entrada dele termina a medida; por isso ele nunca fica aberto depois do programa, nem perde uma gravação.
/// </summary>
/// <param name="told">Recebe cada linha (<c>kind</c>: <c>now</c> ou <c>result</c>), de outra thread, e se era de uma gravação.</param>
/// <param name="ended">Acabou: se era uma gravação, e o erro, se houve. Não vem quando foi <see cref="StopAsync"/> do ao vivo.</param>
/// <param name="cliPath">O <c>modbridge.exe</c> (nulo = procurar).</param>
/// <param name="control">Onde está o bridge que se usa agora (nulo = o de sempre).</param>
/// <param name="home">A pasta de dados (nulo = a do programa).</param>
public sealed class PerformanceMeter(
    Action<JsonElement, bool> told, Action<bool, string?> ended, string? cliPath = null, Func<string?>? control = null, string? home = null) : IDisposable
{
    /// <summary>Quanto esperar o resultado depois de mandar parar.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _turn = new(1, 1);
    private volatile Running? _running;

    private sealed record Running(Process Process, bool Recording, Task Done)
    {
        public bool Dropped { get; set; }
    }

    /// <summary>Há uma gravação em andamento?</summary>
    public bool Recording => _running is { Recording: true };

    /// <summary>Há algo medindo?</summary>
    public bool Active => _running is not null;

    /// <summary>Começa. Uma gravação toma o lugar do ao vivo; o contrário, não.</summary>
    /// <exception cref="FileNotFoundException">O <c>modbridge.exe</c> não foi encontrado.</exception>
    public async Task StartAsync(bool recording, CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct);
        try
        {
            if (_running is { } now)
            {
                if (now.Recording || !recording)
                {
                    return;
                }

                await EndAsync(now);
            }

            Begin(recording);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>Termina. Numa gravação, espera o resultado ser guardado.</summary>
    /// <param name="onlyLive">Não mexe numa gravação.</param>
    public async Task StopAsync(bool onlyLive = false)
    {
        await _turn.WaitAsync();
        try
        {
            if (_running is { } now && !(onlyLive && now.Recording))
            {
                await EndAsync(now);
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    private void Begin(bool recording)
    {
        var exe = BridgeLocator.FindCliExe(cliPath)
                  ?? throw new FileNotFoundException($"{BridgeLocator.CliExeName} não encontrado. Instale o ModBridge de novo.");
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
        };
        start.Environment[ModBridgeHome.EnvironmentVariable] = home ?? ModBridgeHome.Directory;
        if (control?.Invoke() is { Length: > 0 } address)
        {
            start.Environment["MODBRIDGE_CONTROL"] = address;
        }

        foreach (var argument in (string[])["medir", "--ao-vivo", "--segundos", "0", .. recording ? (string[])["--guardar"] : []])
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start) ?? throw new InvalidOperationException("O medidor não abriu.");
        var begun = new TaskCompletionSource<Running>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new Running(process, recording, Task.Run(async () => await FollowAsync(await begun.Task)));
        _running = running;
        begun.SetResult(running);
    }

    private async Task FollowAsync(Running running)
    {
        var process = running.Process;
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (!running.Dropped && Read(line) is { } said)
                {
                    told(said, running.Recording);
                }
            }

            await process.WaitForExitAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
        }

        var text = (await error).Trim();
        var code = process.HasExited ? process.ExitCode : -1;
        Interlocked.CompareExchange(ref _running, null, running);
        process.Dispose();
        if (!running.Dropped)
        {
            ended(running.Recording, code == 0 ? null : text.Length > 0 ? text : $"O medidor parou (código {code}).");
        }
    }

    private static JsonElement? Read(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            return json.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task EndAsync(Running running)
    {
        // Do ao vivo, o resultado não interessa a ninguém.
        running.Dropped = !running.Recording;
        Close(running);
        if (await Task.WhenAny(running.Done, Task.Delay(Patience)) == running.Done)
        {
            return;
        }

        try
        {
            running.Process.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
        }

        await running.Done;
    }

    private static void Close(Running running)
    {
        try
        {
            running.Process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
        }
    }

    /// <summary>O programa vai fechar: uma gravação ainda guarda o resultado dela sozinha.</summary>
    public void Dispose()
    {
        if (_running is { } now)
        {
            now.Dropped = true;
            Close(now);
        }
    }
}
