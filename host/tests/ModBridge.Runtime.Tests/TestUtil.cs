using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModBridge.Scripting;
using Xunit;

namespace ModBridge.Runtime.Tests;

/// <summary>Utilidades dos testes do runtime/instaladores.</summary>
internal static class TestUtil
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Pasta temporária nova (apague com <see cref="TryDelete"/>).</summary>
    public static string NewTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), "modbridge-runtime-tests", $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void TryDelete(string? dir)
    {
        if (dir is null || !Directory.Exists(dir))
        {
            return;
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>Cria um jar falso (zip) com <c>fabric.mod.json</c> (se <paramref name="modId"/> não for nulo).</summary>
    public static string CreateFakeJar(string directory, string fileName, string? modId, string? version)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            if (modId is not null)
            {
                var entry = zip.CreateEntry("fabric.mod.json");
                using var writer = new StreamWriter(entry.Open());
                writer.Write(JsonSerializer.Serialize(new { schemaVersion = 1, id = modId, version }));
            }

            var cls = zip.CreateEntry("com/evmach/modbridge/ModBridgeMod.class");
            using var stream = cls.Open();
            stream.WriteByte(0xCA);
        }

        return path;
    }

    /// <summary>Escreve um <c>launcher_profiles.json</c> com os perfis dados (id → (nome, lastVersionId, gameDir)).</summary>
    public static void WriteLauncherProfiles(string minecraftDir, params (string Key, string Name, string LastVersionId, string? GameDir)[] profiles)
    {
        var map = new Dictionary<string, object?>();
        foreach (var (key, name, lastVersionId, gameDir) in profiles)
        {
            var profile = new Dictionary<string, object?>
            {
                ["name"] = name,
                ["type"] = "custom",
                ["lastVersionId"] = lastVersionId,
                ["icon"] = "Furnace",
            };
            if (gameDir is not null)
            {
                profile["gameDir"] = gameDir;
            }

            map[key] = profile;
        }

        var root = new Dictionary<string, object?>
        {
            ["profiles"] = map,
            ["settings"] = new Dictionary<string, object?> { ["enableSnapshots"] = false },
            ["version"] = 3,
        };
        Directory.CreateDirectory(minecraftDir);
        File.WriteAllText(Path.Combine(minecraftDir, "launcher_profiles.json"), JsonSerializer.Serialize(root));
    }

    /// <summary>Cria <c>versions/&lt;id&gt;/&lt;id&gt;.json</c>.</summary>
    public static void CreateVersion(string minecraftDir, string versionId)
    {
        var dir = Path.Combine(minecraftDir, "versions", versionId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, versionId + ".json"), "{\"id\":\"" + versionId + "\"}");
    }

    /// <summary>Porta TCP livre no loopback.</summary>
    public static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Espera a condição (checando a cada 50 ms) ou falha com o diagnóstico.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string what, Func<string>? diagnostics = null)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > timeout)
            {
                Assert.Fail($"tempo esgotado ({timeout.TotalSeconds:0} s) esperando: {what}"
                            + (diagnostics is null ? string.Empty : Environment.NewLine + diagnostics()));
            }

            await Task.Delay(50, Ct);
        }
    }
}

/// <summary>Log que guarda as linhas (thread-safe).</summary>
internal sealed class CapturingLog : IScriptLog
{
    private readonly List<string> _lines;
    private readonly string _category;

    public CapturingLog(string category = "teste")
        : this(category, [])
    {
    }

    private CapturingLog(string category, List<string> lines)
    {
        _category = category;
        _lines = lines;
    }

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return _lines.ToList();
            }
        }
    }

    public string Text => string.Join(Environment.NewLine, Lines);

    public void Write(ScriptLogLevel level, string message)
    {
        lock (_lines)
        {
            _lines.Add($"{level} [{_category}] {message}");
        }
    }

    public IScriptLog ForCategory(string category) => new CapturingLog(category, _lines);
}
