using System.Globalization;

namespace ModBridge.Host;

/// <summary>Argumentos de linha de comando do host.</summary>
internal sealed class HostOptions
{
    public string? ScriptsDirectory { get; private set; }

    /// <summary>Pasta de um projeto (<c>--project</c>); também vale quando <c>--scripts</c> aponta para um projeto.</summary>
    public string? ProjectDirectory { get; private set; }

    public string? SessionId { get; private set; }

    public string? Control { get; private set; }

    public int TickMs { get; private set; } = 50;

    /// <summary><c>--tick-ms</c> foi informado (no modo projeto, senão vale o <c>tickMs</c> do manifesto).</summary>
    public bool TickMsSpecified { get; private set; }

    public bool PrintEvents { get; private set; }

    public bool Once { get; private set; }

    public long OnceTicks { get; private set; } = 100;

    public bool NoWatch { get; private set; }

    public bool PersistState { get; private set; } = true;

    public bool Verbose { get; private set; }

    public bool ShowHelp { get; private set; }

    public const string Usage = """
        ModBridge.Host — carrega scripts C# e os recarrega ao salvar.

        Uso: ModBridge.Host [opções]

          --project <pasta>     Roda um projeto (pasta com modbridge.project.json): todos os .cs compilados juntos,
                                ações principais, de evento, síncronas, assíncronas e de conexão
          --scripts <pasta>     Pasta dos scripts avulsos (padrão: host/scripts, procurada a partir do app e do
                                diretório atual). Se a pasta for um projeto, usa o modo projeto
          --session <id>        Sessão de jogo (padrão: a do manifesto do projeto, senão a única conectada)
          --control <endereço>  pipe://nome ou tcp://host:porta (padrão: MODBRIDGE_CONTROL, depois pipe e TCP)
          --tick-ms <ms>        Intervalo de tick (padrão: tickMs do projeto, ou 50)
          --print-events        Imprime todos os eventos recebidos
          --once [N]            Roda N ticks (padrão 100) e sai; código 1 se houve erro de script ou de compilação
          --no-watch            Não recarrega ao salvar
          --no-state            Não salva/restaura o estado em <scripts>/.state (ou <projeto>/.state)
          --verbose             Log de depuração
          --help                Esta ajuda
        """;

    public static HostOptions Parse(string[] args)
    {
        var o = new HostOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--scripts":
                    o.ScriptsDirectory = Next(args, ref i, arg);
                    break;
                case "--project":
                    o.ProjectDirectory = Next(args, ref i, arg);
                    break;
                case "--session":
                    o.SessionId = Next(args, ref i, arg);
                    break;
                case "--control":
                    o.Control = Next(args, ref i, arg);
                    break;
                case "--tick-ms":
                    o.TickMs = ParseInt(Next(args, ref i, arg), arg, min: 1);
                    o.TickMsSpecified = true;
                    break;
                case "--print-events":
                    o.PrintEvents = true;
                    break;
                case "--once":
                    o.Once = true;
                    if (i + 1 < args.Length && long.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    {
                        if (n < 1)
                        {
                            throw new ArgumentException("--once precisa de N >= 1.");
                        }

                        o.OnceTicks = n;
                        i++;
                    }

                    break;
                case "--no-watch":
                    o.NoWatch = true;
                    break;
                case "--no-state":
                    o.PersistState = false;
                    break;
                case "--verbose":
                case "-v":
                    o.Verbose = true;
                    break;
                case "--help":
                case "-h":
                case "/?":
                    o.ShowHelp = true;
                    break;
                default:
                    throw new ArgumentException($"Argumento desconhecido: {arg}");
            }
        }

        if (o.ProjectDirectory is not null && o.ScriptsDirectory is not null)
        {
            throw new ArgumentException("Use --project ou --scripts, não os dois.");
        }

        return o;
    }

    private static string Next(string[] args, ref int i, string name)
    {
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"{name} precisa de um valor.");
        }

        i++;
        return args[i];
    }

    private static int ParseInt(string value, string name, int min)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < min)
        {
            throw new ArgumentException($"{name}: número inválido '{value}'.");
        }

        return n;
    }
}
