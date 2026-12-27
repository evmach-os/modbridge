using System.Diagnostics;
using System.Globalization;
using System.Text;
using ModBridge.Sdk;

namespace ModBridge.Bench;

/// <summary>
/// Quanto tempo passa entre algo acontecer no jogo e o script saber, pelo pedido de sempre e pela memória compartilhada
/// (CONTRACTS §8.3), e quanto a leitura do estado toma da thread do jogo.
/// </summary>
internal static class StateBench
{
    public static async Task<int> RunAsync(string[] args)
    {
        var seconds = 20;
        string label = "local", control = string.Empty;
        string? sessionId = null, output = null;
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--seconds" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0:
                    seconds = n;
                    break;
                case "--label" when value is not null:
                    label = value;
                    break;
                case "--control" when value is not null:
                    control = value;
                    break;
                case "--session" when value is not null:
                    sessionId = value;
                    break;
                case "--out" when value is not null:
                    output = value;
                    break;
                default:
                    Console.Error.WriteLine("uso: --state [--seconds N] [--label rótulo] [--control endereço] [--session id] [--out arquivo.md]");
                    return 2;
            }

            i++;
        }

        await using var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = control });
        var session = await client.GetSessionAsync(sessionId);
        Console.WriteLine($"{session.Id} ({session.Game} {session.GameVersion}), {seconds} s por caminho");

        // Os dois caminhos em turnos separados: juntos, um atrasaria o outro.
        List<double> asked = [];
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            var start = Stopwatch.GetTimestamp();
            await session.Player.GetLocalAsync();
            asked.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        List<double> read = [], arrival = [], interval = [], cost = [], age = [];
        var entities = 0;
        long last = 0;
        clock.Restart();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            var start = Stopwatch.GetTimestamp();
            var state = session.Live.Read();
            var took = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (state is null)
            {
                await Task.Delay(50);
                continue;
            }

            read.Add(took);
            age.Add(state.Age.TotalMilliseconds);
            if (state.CapturedUs == last)
            {
                continue;
            }

            if (last != 0)
            {
                arrival.Add((ModBridgeClient.UnixTimeMicroseconds() - state.CapturedUs) / 1000.0);
                interval.Add((state.CapturedUs - last) / 1000.0);
                cost.Add(state.CaptureCost.TotalMilliseconds);
            }

            last = state.CapturedUs;
            entities = Math.Max(entities, state.Entities.Count);
        }

        List<(string Name, List<double> Samples)> rows =
        [
            ("pedir ao jogo (`Player.GetLocalAsync`)", asked),
            ("ler da memória (`Live.Read`)", read),
            ("idade do estado lido da memória", age),
            ("do começo da captura até o script ver", arrival),
            ("tempo tomado da thread do jogo por estado", cost),
            ("intervalo entre estados que mudaram", interval),
        ];
        var table = new StringBuilder("| Medida (ms) | p50 | p95 | p99 | máx. | amostras |\n| --- | ---: | ---: | ---: | ---: | ---: |\n");
        foreach (var (name, samples) in rows)
        {
            var s = Series.From([.. samples]);
            table.Append(samples.Count == 0
                ? $"| {name} | sem dados | | | | 0 |\n"
                : string.Create(CultureInfo.InvariantCulture, $"| {name} | {s.P50:0.000} | {s.P95:0.000} | {s.P99:0.000} | {s.Max:0.000} | {s.Count} |\n"));
        }

        Console.WriteLine(table);
        if (output is not null)
        {
            var date = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            await File.WriteAllTextAsync(
                output,
                $"# Idade do estado: {label}\n\n{date}, {session.Game} {session.GameVersion}, até {entities} entidades, {seconds} s por caminho, {Environment.ProcessorCount} CPUs lógicas.\n\n{table}");
        }

        return read.Count > 0 ? 0 : 1;
    }
}
