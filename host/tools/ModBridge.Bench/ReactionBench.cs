using System.Globalization;
using ModBridge.Sdk;

namespace ModBridge.Bench;

/// <summary>
/// Tempo de resposta do parceiro que já está rodando (nativo "parceiro"): manda "!ficar" e "!seguir" no chat do jogo e lê, no log do
/// projeto (<c>.state/execucao.log</c>), quando ele entendeu a ordem e quando a mandou ao jogo. Vale igual em qualquer jogo.
/// </summary>
internal static class ReactionBench
{
    public static async Task<int> RunAsync(string[] args)
    {
        int count = 24, gapMs = 900;
        string control = string.Empty, log = string.Empty;
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--control":
                    control = args[i + 1];
                    break;
                case "--log":
                    log = args[i + 1];
                    break;
                case "--count":
                    count = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
                case "--gap":
                    gapMs = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
            }
        }

        if (!File.Exists(log))
        {
            Console.Error.WriteLine("uso: --reaction --log <projeto/.state/execucao.log> [--control endereço] [--count N] [--gap ms]");
            return 2;
        }

        await using var client = await ModBridgeClient.ConnectAsync(new ModBridgeClientOptions { Address = control });
        var session = await client.GetSessionAsync(null);
        var sent = new List<DateTime>();
        for (var i = 0; i < count; i++)
        {
            sent.Add(DateTime.Now);
            await session.Player.ChatAsync(i % 2 == 0 ? "!ficar" : "!seguir");
            await Task.Delay(gapMs + (i * 37 % 100)); // fora de compasso com o ciclo do mod
        }

        List<(DateTime At, string Text)> lines = [];
        await using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream))
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.Length > 24 && DateTime.TryParseExact(line[..23], "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                {
                    lines.Add((at, line));
                }
            }
        }

        Console.WriteLine($"{session.Game}: {count} ordens");
        Print("chat -> entendeu", Times("[CycleMode] modo escolhido"));
        Print("chat -> agiu no jogo", Times("modo escolhido pelo dono"));
        return 0;

        List<double> Times(string mark)
        {
            var result = new List<double>();
            for (var i = 0; i < sent.Count; i++)
            {
                var until = i + 1 < sent.Count ? sent[i + 1] : DateTime.MaxValue;
                var hit = lines.FirstOrDefault(l => l.At >= sent[i].AddMilliseconds(-1) && l.At < until && l.Text.Contains(mark, StringComparison.Ordinal));
                if (hit.Text is not null)
                {
                    result.Add((hit.At - sent[i]).TotalMilliseconds);
                }
            }

            return result;
        }

        void Print(string title, List<double> values)
        {
            values.Sort();
            double At(double p) => values[(int)Math.Min(values.Count - 1, p * values.Count)];
            Console.WriteLine(values.Count == 0
                ? $"{title}: nenhuma reação"
                : string.Create(CultureInfo.InvariantCulture, $"{title}: {values.Count}/{count}, mediana {At(0.5):0} ms, p95 {At(0.95):0}, pior {values[^1]:0}"));
        }
    }
}
