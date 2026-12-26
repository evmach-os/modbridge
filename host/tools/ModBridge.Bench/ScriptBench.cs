using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ModBridge.ScriptEngine;
using ModBridge.Scripting;
using ModBridge.Sdk;

namespace ModBridge.Bench;

/// <summary>
/// <c>ModBridge.Bench --scripts [endereço]</c>: a mesma chamada ao jogo em C#, Lua e TypeScript, mais a pausa sozinha, a carga
/// e a memória do motor.
/// </summary>
internal static class ScriptBench
{
    private const int Count = 2000;
    private const int Loads = 100;

    private const string Lua = """
        return { run = function(ctx, a) for i = 1, a.count do ctx.call(a.name) end end }
        """;

    private const string TypeScript = """
        interface Args { count: number; name: string }
        export default { async run(ctx: any, a: Args): Promise<void> { for (let i = 0; i < a.count; i++) await ctx.call(a.name); } };
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        await using var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = args.FirstOrDefault() });
        var session = await client.GetSessionAsync();
        Console.WriteLine($"{session.Id}; {Count} chamadas por série; {Loads} cargas");
        Console.WriteLine($"{"série",-34} {"p50",8} {"p95",8} {"p99",8}  ms");

        var host = new Host(session);
        var direct = new double[Count];
        for (var round = 0; round < 2; round++) // a primeira aquece
        {
            for (var i = 0; i < Count; i++)
            {
                var t = Stopwatch.GetTimestamp();
                await session.Player.GetPlayersAsync();
                direct[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            }
        }

        Print("C#: jogador", direct);
        await ProjectAsync(client, session);
        foreach (var (label, language, file, text) in new[] { ("Lua", "lua", "a.lua", Lua), ("TypeScript", "javascript", "a.ts", TypeScript) })
        {
            var files = new Dictionary<string, string> { [file] = text };
            using (var engine = new Engine(language, files, host))
            {
                foreach (var (what, name) in new[] { ("jogador", "players"), ("só a pausa", "nothing") })
                {
                    var request = JsonSerializer.SerializeToUtf8Bytes(new object?[] { null, new { count = Count, name } });
                    await engine.RunAsync(0, "run", request);
                    host.Times.Clear();
                    await engine.RunAsync(0, "run", request);
                    Print($"{label}: {what}", [.. host.Times.Zip(host.Times.Skip(1), (a, b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds)]);
                }

                Console.WriteLine($"{label}: memória do motor {engine.Memory / 1024.0:0} KB");
            }

            var before = Process.GetCurrentProcess().PrivateMemorySize64;
            var loads = new double[Loads];
            for (var i = 0; i < Loads; i++)
            {
                var t = Stopwatch.GetTimestamp();
                using var engine = new Engine(language, files, host);
                loads[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            }

            Print($"{label}: carregar", loads);
            var after = Process.GetCurrentProcess().PrivateMemorySize64;
            Console.WriteLine($"{label}: o processo cresceu {(after - before) / 1048576.0:0.0} MB em {Loads} cargas");
        }

        return 0;
    }

    /// <summary>O caminho inteiro de um projeto, pela API gerada: média por chamada.</summary>
    private static async Task ProjectAsync(ModBridgeClient client, GameSession session)
    {
        foreach (var (label, language, text) in new[]
        {
            ("Lua", "lua", $"return action('medir', function(ctx) for i = 1, {Count} do ctx.session.player.getPlayers() end end)"),
            ("TypeScript", "typescript", $"export default action('medir', async (ctx) => {{ for (let i = 0; i < {Count}; i++) await ctx.session.player.getPlayers(); }});"),
        })
        {
            var dir = Directory.CreateTempSubdirectory("mb-bench-").FullName;
            try
            {
                ScriptProject.Create(dir, "bench", null, language);
                var file = Path.Combine(dir, "Acoes", "Assincronas", "medir" + ProjectLanguages.DefaultExtension(language));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, text);
                await using var host = new ProjectHost(client, session, new ProjectHostOptions { ProjectDirectory = dir, WatchForChanges = false, PersistState = false });
                await host.StartAsync();
                await host.RunActionAsync("medir", null);
                var t = Stopwatch.GetTimestamp();
                await host.RunActionAsync("medir", null);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{label + ": projeto, média",-34} {Stopwatch.GetElapsedTime(t).TotalMilliseconds / Count,8:0.000}"));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static void Print(string label, double[] samples)
    {
        Array.Sort(samples);
        double At(double p) => samples[(int)(p * (samples.Length - 1))];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{label,-34} {At(0.5),8:0.000} {At(0.95),8:0.000} {At(0.99),8:0.000}"));
    }

    private sealed class Host(GameSession session) : IEngineHost
    {
        public List<long> Times { get; } = [];

        public async Task<ReadOnlyMemory<byte>> CallAsync(ulong task, string name, JsonElement args, CancellationToken ct)
        {
            Times.Add(Stopwatch.GetTimestamp());
            if (name == "nothing")
            {
                return "1"u8.ToArray();
            }

            var players = await session.Player.GetPlayersAsync(ct);
            return JsonSerializer.SerializeToUtf8Bytes(players.Select(p => new { id = p.Id, name = p.Name }));
        }

        public ReadOnlyMemory<byte> CallSync(string name, JsonElement args) => default;

        public void Unhandled(ulong task, EngineError error) => Console.WriteLine($"sem await: {error.Message}");
    }
}
