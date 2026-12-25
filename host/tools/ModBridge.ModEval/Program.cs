using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Authoring;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Coding;
using ModBridge.Scripting;
using ModBridge.Studio.Services;

namespace ModBridge.ModEval;

/// <summary>
/// Mede "Criar mod" com os pedidos fixos: conversa, monta, escreve, ensaia no jogo simulado e corrige até três vezes, sem ninguém
/// editar. O ensaio não prova que o mod faz o que foi pedido: cada projeto fica guardado para rodar no jogo, e a pessoa marca
/// <c>"funcionou"</c> no resultado. Depois, <c>--resumo</c> dá a linha do <c>mod-models.js</c>.
/// Precisa do motor-llm aberto e do modb-bridge compilado. Código que mexe no computador nunca roda aqui: fica para revisar.
/// </summary>
internal static class Program
{
    private const int MaxFixes = 3;

    private const string Usage = """
        Uso:
          ModBridge.ModEval --modelo <nome> --nivel baixo|medio|alto|online [--so s01,m03] [--saida <pasta>] [--bridge <exe>]
                            [--pedidos <pedidos.json>] [--exemplos <pasta>]
          ModBridge.ModEval --resumo <resultado.json>

        O modelo online exige o aceite já dado no Studio (IA e modelos). Os pedidos já medidos no mesmo resultado são pulados.
        """;

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            options[args[i]] = args[i + 1];
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        try
        {
            if (options.TryGetValue("--resumo", out var file))
            {
                return Summarize(file);
            }

            if (args.Length % 2 != 0 || !options.TryGetValue("--modelo", out var model) || options.GetValueOrDefault("--nivel") is not ("baixo" or "medio" or "alto" or "online"))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }

            return await MeasureAsync(model, options, cancel.Token);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Parado. Rode de novo com os mesmos parâmetros para continuar.");
            return 1;
        }
        catch (Exception ex) when (ex is AuthoringException or IOException or JsonException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> MeasureAsync(string model, Dictionary<string, string> options, CancellationToken ct)
    {
        var requests = Load<RequestFile>(options.GetValueOrDefault("--pedidos") ?? FindUp(Path.Combine("tests", "pedidos-mods", "pedidos.json")));
        var examples = ExampleCatalog.Scan(options.GetValueOrDefault("--exemplos") ?? FindUp("examples"))
            .Select(e => new ModExample(e.Id, e.Group, e.Name, string.IsNullOrWhiteSpace(e.Description) ? e.Summary : e.Description, e.Directory))
            .ToList();
        var name = string.Concat(model.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_'));
        var output = Path.GetFullPath(Path.Combine(options.GetValueOrDefault("--saida") ?? "medicao-mods", name));
        Directory.CreateDirectory(output);
        var resultPath = Path.Combine(output, "resultado.json");
        var result = File.Exists(resultPath) ? Load<ResultFile>(resultPath) : new ResultFile { Modelo = model, Nivel = options["--nivel"] };
        var only = options.GetValueOrDefault("--so")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var choice = new AgentModelChoice(new AiProfile(), model);

        foreach (var request in requests.Pedidos.Where(r => only is null || only.Contains(r.Id, StringComparer.OrdinalIgnoreCase)))
        {
            if (result.Pedidos.Any(r => r.Id == request.Id))
            {
                continue;
            }

            Console.WriteLine($"== {request.Id} ({request.Nivel}, {request.Jogo}): {request.Pedido}");
            var clock = Stopwatch.StartNew();
            var item = new ResultItem { Id = request.Id, Nivel = request.Nivel, Confere = request.Confere };
            try
            {
                await RunOneAsync(request, requests.RespostaPadrao, examples, choice, output, options.GetValueOrDefault("--bridge"), item, ct);
            }
            catch (OnlineConsentException)
            {
                throw; // sem o aceite nenhum pedido vai adiante
            }
            catch (AuthoringException ex)
            {
                item.Erro = ex.Message;
            }

            item.Segundos = (int)clock.Elapsed.TotalSeconds;
            result.Pedidos.Add(item);
            File.WriteAllText(resultPath, JsonSerializer.Serialize(result, s_json), new UTF8Encoding(false)); // a cada pedido: dá para parar e continuar
            Console.WriteLine($"   compilou: {item.Compilou}; ensaio sem erros: {item.EnsaioOk}; correções: {item.Correcoes}; {item.Segundos} s{(item.Erro is null ? string.Empty : "; " + item.Erro)}");
        }

        Console.WriteLine();
        Console.WriteLine($"Resultado: {resultPath}");
        Console.WriteLine("Agora rode cada projeto no jogo, confira a lista \"confere\" e marque \"funcionou\": true ou false. Depois: --resumo.");
        return 0;
    }

    private static async Task RunOneAsync(
        Request request, string answer, IReadOnlyList<ModExample> examples, AgentModelChoice choice, string output, string? bridge, ResultItem item, CancellationToken ct)
    {
        ModCard? card;
        await using (var planner = new ModPlanner(examples, GameAbilities.Bundled, Report))
        {
            var plan = await planner.StartAsync(request.Pedido, request.Jogo, choice, ct);
            while (plan.Card is null)
            {
                item.Perguntas++;
                plan = await planner.AnswerAsync(answer, ct);
            }

            card = plan.Card;
        }

        item.Cartao = card;
        var example = examples.FirstOrDefault(e => e.Id == card.ExampleId);
        var directory = ModProjectFactory.Create(card, output, request.Id, example?.Directory);
        item.Pasta = directory;
        var project = ScriptProject.Load(directory);
        var edits = new EditSession(new ProjectSandbox(directory), new DiskProjectWriter());
        await using var agent = new CodingAgent(project, edits, Report);
        var prompt = ModProjectFactory.BuildPrompt(card, request.Pedido);
        while (true)
        {
            var written = await agent.RunAsync(prompt, choice, ct);
            if (written.Changes.Count == 0 || written.Build is null or { Errors.Count: > 0 })
            {
                item.Erro = written.Changes.Count == 0 ? "a IA não mudou nada" : "não compila";
                return;
            }

            edits.Apply(request.Id);
            item.Compilou = true;
            var safety = CodeSafety.ScanProject(directory, project.GetSourceFiles());
            if (safety.NeedsConsent)
            {
                item.Erro = "mexe no computador, não foi ensaiado: " + string.Join("; ", safety.Findings.Select(f => $"{f.File}:{f.Line} ({f.Category})"));
                return;
            }

            var report = await ModRehearsal.RunAsync(directory, card.Tests, bridge, Report, ct);
            item.EnsaioOk = report.Ok;
            item.ErrosDoEnsaio = report.Errors;
            if (report.Ok || item.Correcoes >= MaxFixes)
            {
                return;
            }

            item.Correcoes++;
            prompt = $"O mod \"{card.Name}\" compilou, mas deu erro no ensaio. Ache a causa e corrija.\n{report.ForModel()}";
        }
    }

    private static int Summarize(string file)
    {
        var result = Load<ResultFile>(file);
        var unmarked = result.Pedidos.Where(p => p.Funcionou is null && p.Compilou).Select(p => p.Id).ToList();
        if (unmarked.Count > 0)
        {
            Console.WriteLine($"Faltam marcar: {string.Join(", ", unmarked)} (contam como não funcionou).");
        }

        if (result.Pedidos.Count < 20)
        {
            Console.WriteLine($"Medição incompleta: {result.Pedidos.Count} de 20 pedidos.");
        }

        int Worked(string level) => result.Pedidos.Count(p => p.Nivel == level && p.Funcionou == true);
        var simple = Worked("simples");
        Console.WriteLine($"Simples {simple}/10, médios {Worked("medio")}/7, difíceis {Worked("dificil")}/3. {(simple >= 8 ? "Atinge" : "Não atinge")} o mínimo de 8 simples.");
        Console.WriteLine("Linha para host/src/ModBridge.Studio/wwwroot/js/mod-models.js:");
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  {{ model: '{result.Modelo}', tier: '{result.Nivel}', simple: {simple}, medium: {Worked("medio")}, hard: {Worked("dificil")} }},"));
        return 0;
    }

    private static void Report(AgentStep step)
    {
        if (step.Kind is "compile" or "error" or "done" or "status")
        {
            Console.WriteLine("   " + step.Text.ReplaceLineEndings(" "));
        }
    }

    private static T Load<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path), s_json) ?? throw new JsonException($"{path} está vazio.");

    /// <summary>Procura o caminho nas pastas acima (roda de host/ ou da pasta de saída).</summary>
    private static string FindUp(string relative)
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                foreach (var candidate in new[] { Path.Combine(dir.FullName, relative), Path.Combine(dir.FullName, "host", relative) })
                {
                    if (File.Exists(candidate) || Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        throw new IOException($"Não achei {relative}: rode de dentro do repositório ou informe o caminho.");
    }

    private sealed class RequestFile
    {
        public string RespostaPadrao { get; set; } = string.Empty;

        public List<Request> Pedidos { get; set; } = [];
    }

    private sealed record Request(string Id, string Nivel, string Jogo, string Pedido, IReadOnlyList<string> Confere);

    private sealed class ResultFile
    {
        public string Modelo { get; set; } = string.Empty;

        public string Nivel { get; set; } = string.Empty;

        public List<ResultItem> Pedidos { get; set; } = [];
    }

    private sealed class ResultItem
    {
        public string Id { get; set; } = string.Empty;

        public string Nivel { get; set; } = string.Empty;

        /// <summary>Marcado por quem testou no jogo.</summary>
        public bool? Funcionou { get; set; }

        public IReadOnlyList<string> Confere { get; set; } = [];

        public bool Compilou { get; set; }

        public bool EnsaioOk { get; set; }

        public int Correcoes { get; set; }

        public int Perguntas { get; set; }

        public int Segundos { get; set; }

        public string? Erro { get; set; }

        public IReadOnlyList<string>? ErrosDoEnsaio { get; set; }

        public string? Pasta { get; set; }

        public ModCard? Cartao { get; set; }
    }
}
