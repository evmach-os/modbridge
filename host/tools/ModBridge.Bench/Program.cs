using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using ModBridge.Sdk;

// Benchmark de latência do Control API:
//   1) host → bridge (Ping sem sessão);
//   2) host → bridge → jogo (Ping com sessão: o bridge faz LinkPing na thread de rede do jogo, sem esperar tick).
// Imprime p50/p95/p99/max/média e grava um relatório Markdown em docs/benchmarks/<data>-<rótulo>.md.

if (args is ["--state", ..])
{
    return await ModBridge.Bench.StateBench.RunAsync(args[1..]);
}

if (args is ["--reaction", ..])
{
    return await ModBridge.Bench.ReactionBench.RunAsync(args[1..]);
}

if (args is ["--scripts", ..])
{
    return await ModBridge.Bench.ScriptBench.RunAsync(args[1..]);
}

var inv = CultureInfo.InvariantCulture;
BenchOptions opts;
try
{
    opts = BenchOptions.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(BenchOptions.Usage);
    return 2;
}

if (opts.ShowHelp)
{
    Console.WriteLine(BenchOptions.Usage);
    return 0;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};
var ct = cts.Token;

await using var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = opts.Control }, ct);
Console.WriteLine($"Conectado em {client.Address}.");

GameSession? session = null;
if (!opts.NoSession)
{
    try
    {
        session = await client.GetSessionAsync(opts.SessionId, ct);
        Console.WriteLine($"Sessão: {session.Id} ({session.Game} {session.GameVersion}).");
    }
    catch (ModBridgeException ex)
    {
        Console.WriteLine($"Sem sessão de jogo ({ex.Message}); medindo só host → bridge.");
    }
}

var payload = new byte[opts.PayloadBytes];
Random.Shared.NextBytes(payload);

Console.WriteLine($"Aquecendo ({opts.Warmup} pings por série)...");
for (var i = 0; i < opts.Warmup; i++)
{
    await client.PingAsync(null, payload, ct);
    if (session is not null)
    {
        await client.PingAsync(session.Id, payload, ct);
    }
}

Console.WriteLine($"Medindo {opts.Count} pings por série...");
var bridgeSeries = await MeasureAsync(client, null, payload, opts.Count, ct);
Series? gameSeries = null;
Series? linkSeries = null;
if (session is not null)
{
    (gameSeries, linkSeries) = await MeasureWithLinkAsync(client, session.Id, payload, opts.Count, ct);
}

var rows = new List<(string Name, Series Series)> { ("host → bridge", bridgeSeries) };
if (gameSeries is not null)
{
    rows.Add(("host → bridge → jogo", gameSeries));
}

if (linkSeries is not null)
{
    rows.Add(("bridge ↔ jogo (LinkPing, medido no bridge)", linkSeries));
}

Console.WriteLine();
Console.WriteLine($"{"série",-44} {"p50",9} {"p95",9} {"p99",9} {"max",9} {"média",9}  (ms)");
foreach (var (name, s) in rows)
{
    Console.WriteLine(string.Create(inv, $"{name,-44} {s.P50,9:0.000} {s.P95,9:0.000} {s.P99,9:0.000} {s.Max,9:0.000} {s.Mean,9:0.000}"));
}

var target = gameSeries ?? bridgeSeries;
var ok = target.P95 < 5.0;
Console.WriteLine();
Console.WriteLine(string.Create(inv, $"Meta p95 < 5 ms ({(gameSeries is null ? "host → bridge" : "host → bridge → jogo")}): {(ok ? "OK" : "NÃO ATINGIDA")} ({target.P95:0.000} ms)"));

var reportPath = opts.OutputPath ?? DefaultReportPath(opts.Label);
var report = BuildReport(opts, client, session, rows, ok, target);
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
await File.WriteAllTextAsync(reportPath, report, Encoding.UTF8, ct);
Console.WriteLine($"Relatório: {Path.GetFullPath(reportPath)}");
return 0;

static async Task<Series> MeasureAsync(ModBridgeClient client, string? session, byte[] payload, int count, CancellationToken ct)
{
    var samples = new double[count];
    for (var i = 0; i < count; i++)
    {
        var start = Stopwatch.GetTimestamp();
        await client.PingAsync(session, payload, ct);
        samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    return Series.From(samples);
}

static async Task<(Series RoundTrip, Series Link)> MeasureWithLinkAsync(ModBridgeClient client, string session, byte[] payload, int count, CancellationToken ct)
{
    var rtt = new double[count];
    var link = new double[count];
    for (var i = 0; i < count; i++)
    {
        var start = Stopwatch.GetTimestamp();
        var result = await client.PingAsync(session, payload, ct);
        rtt[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        link[i] = result.LinkRoundTrip.TotalMilliseconds;
    }

    return (Series.From(rtt), Series.From(link));
}

static string DefaultReportPath(string label)
{
    var date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var safe = new string(label.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());
    var name = $"{date}-{safe}.md";
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
    {
        var dir = new DirectoryInfo(start);
        for (var depth = 0; dir is not null && depth < 12; depth++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "docs")) && Directory.Exists(Path.Combine(dir.FullName, "proto")))
            {
                return Path.Combine(dir.FullName, "docs", "benchmarks", name);
            }
        }
    }

    return Path.Combine(Directory.GetCurrentDirectory(), name);
}

static string BuildReport(
    BenchOptions opts,
    ModBridgeClient client,
    GameSession? session,
    List<(string Name, Series Series)> rows,
    bool ok,
    Series target)
{
    var inv = CultureInfo.InvariantCulture;
    var sb = new StringBuilder();
    sb.AppendLine(string.Create(inv, $"# Benchmark de latência — {opts.Label}"));
    sb.AppendLine();
    sb.AppendLine(string.Create(inv, $"Data: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}"));
    sb.AppendLine();
    sb.AppendLine("## Ambiente");
    sb.AppendLine();
    sb.AppendLine("| Item | Valor |");
    sb.AppendLine("| --- | --- |");
    sb.AppendLine($"| SO | {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}) |");
    sb.AppendLine($"| .NET | {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture}) |");
    sb.AppendLine(string.Create(inv, $"| CPUs lógicas | {Environment.ProcessorCount} |"));
    sb.AppendLine($"| Transporte | {client.Address.Transport.ToString().ToLowerInvariant()} (`{client.Address}`) |");
    sb.AppendLine(session is null
        ? "| Sessão | (nenhuma — só host → bridge) |"
        : $"| Sessão | `{session.Id}` — {session.Game} {session.GameVersion} |");
    sb.AppendLine(string.Create(inv, $"| Amostras | {opts.Count} por série (aquecimento: {opts.Warmup}) |"));
    sb.AppendLine(string.Create(inv, $"| Payload | {opts.PayloadBytes} bytes |"));
    sb.AppendLine();
    sb.AppendLine("## Resultados (ms)");
    sb.AppendLine();
    sb.AppendLine("| Série | p50 | p95 | p99 | max | média | min |");
    sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");
    foreach (var (name, s) in rows)
    {
        sb.AppendLine(string.Create(inv, $"| {name} | {s.P50:0.000} | {s.P95:0.000} | {s.P99:0.000} | {s.Max:0.000} | {s.Mean:0.000} | {s.Min:0.000} |"));
    }

    sb.AppendLine();
    sb.AppendLine(string.Create(inv, $"Meta (plano, v0.1): ida e volta host → bridge → jogo com p95 < 5 ms, sem contar a espera pelo tick. Resultado: **{(ok ? "OK" : "NÃO ATINGIDA")}** ({target.P95:0.000} ms)."));
    sb.AppendLine();
    sb.AppendLine("O Ping com sessão é respondido pelo shim na thread de rede do jogo (LinkPing/LinkPong), então mede o caminho");
    sb.AppendLine("host → bridge → jogo → bridge → host sem esperar o tick. A linha \"bridge ↔ jogo\" é o RTT do link medido pelo bridge.");
    return sb.ToString();
}

/// <summary>Estatísticas de uma série de amostras (ms).</summary>
internal sealed record Series(double P50, double P95, double P99, double Max, double Mean, double Min, int Count)
{
    public static Series From(double[] samples)
    {
        if (samples.Length == 0)
        {
            return new Series(0, 0, 0, 0, 0, 0, 0);
        }

        var sorted = samples.ToArray();
        Array.Sort(sorted);
        return new Series(
            Percentile(sorted, 0.50),
            Percentile(sorted, 0.95),
            Percentile(sorted, 0.99),
            sorted[^1],
            sorted.Average(),
            sorted[0],
            sorted.Length);
    }

    /// <summary>Percentil por interpolação linear entre vizinhos.</summary>
    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 1)
        {
            return sorted[0];
        }

        var rank = p * (sorted.Length - 1);
        var lo = (int)Math.Floor(rank);
        var hi = (int)Math.Ceiling(rank);
        return sorted[lo] + ((sorted[hi] - sorted[lo]) * (rank - lo));
    }
}

/// <summary>Argumentos do benchmark.</summary>
internal sealed class BenchOptions
{
    public const string Usage = """
        ModBridge.Bench — latência do Control API (Ping).

        Uso: ModBridge.Bench [opções]

          --count <N>          Pings medidos por série (padrão 2000)
          --warmup <N>         Pings de aquecimento por série (padrão 200)
          --label <rótulo>     Rótulo do relatório (padrão "local")
          --out <arquivo.md>   Caminho do relatório (padrão docs/benchmarks/<data>-<rótulo>.md)
          --control <end.>     pipe://nome ou tcp://host:porta
          --session <id>       Sessão de jogo (padrão: a única conectada)
          --no-session         Mede só host → bridge
          --payload <bytes>    Payload do Ping (padrão 0)
        """;

    public int Count { get; private set; } = 2000;

    public int Warmup { get; private set; } = 200;

    public string Label { get; private set; } = "local";

    public string? OutputPath { get; private set; }

    public string? Control { get; private set; }

    public string? SessionId { get; private set; }

    public bool NoSession { get; private set; }

    public int PayloadBytes { get; private set; }

    public bool ShowHelp { get; private set; }

    public static BenchOptions Parse(string[] args)
    {
        var o = new BenchOptions();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--count":
                    o.Count = Int(args, ref i, 1);
                    break;
                case "--warmup":
                    o.Warmup = Int(args, ref i, 0);
                    break;
                case "--label":
                    o.Label = Str(args, ref i);
                    break;
                case "--out":
                    o.OutputPath = Str(args, ref i);
                    break;
                case "--control":
                    o.Control = Str(args, ref i);
                    break;
                case "--session":
                    o.SessionId = Str(args, ref i);
                    break;
                case "--no-session":
                    o.NoSession = true;
                    break;
                case "--payload":
                    o.PayloadBytes = Int(args, ref i, 0);
                    break;
                case "--help":
                case "-h":
                    o.ShowHelp = true;
                    break;
                default:
                    throw new ArgumentException($"Argumento desconhecido: {args[i]}");
            }
        }

        return o;
    }

    private static string Str(string[] args, ref int i)
    {
        if (i + 1 >= args.Length)
        {
            throw new ArgumentException($"{args[i]} precisa de um valor.");
        }

        return args[++i];
    }

    private static int Int(string[] args, ref int i, int min)
    {
        var name = args[i];
        var s = Str(args, ref i);
        if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < min)
        {
            throw new ArgumentException($"{name}: número inválido '{s}'.");
        }

        return n;
    }
}
