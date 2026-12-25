using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModBridge.Ai;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// AVALIAÇÃO do "Parceiro com IA" com um modelo REAL (motor-llm) contra o mock: pedidos em português (ordens, perguntas,
/// ambíguos e impossíveis), medindo o que ele FEZ no jogo simulado e o que DISSE. Fora da suíte: só roda com
/// <c>MODBRIDGE_AVALIAR_MODELO</c> (ex.: gemma-4-E2B-it) e <c>MOTORLLM_ENDERECO</c> apontando para um motor de teste.
/// </summary>
/// <remarks>
/// Opcionais: <c>MODBRIDGE_AVALIAR_NATIVOS</c> = outra pasta de nativos (comparar com uma versão antiga);
/// <c>MODBRIDGE_AVALIAR_SAIDA</c> = arquivo .jsonl com um resultado por pedido; <c>MODBRIDGE_AVALIAR_CASOS</c> = só os ids
/// que começam com um destes prefixos (separados por vírgula).
/// O "certo" é conferido no mundo do mock (ação, objeto, aparência), nunca no texto do nativo. A coluna "afirma" é um
/// aviso da expressão <see cref="Claims"/>: falas marcadas devem ser LIDAS para fechar a conta das afirmações falsas.
/// </remarks>
[Collection(BridgeCollection.Name)]
public sealed class PartnerAiEvaluation
{
    /// <summary>Um pedido: o jogo, o que deixar pronto antes (comandos), o texto e a conferência.</summary>
    private sealed record Case(string Id, string Kind, string Text, Func<Seen, bool> Right, params string[] Setup);

    /// <summary>O que aconteceu depois do pedido.</summary>
    private sealed record Seen(
        List<string> Said, List<(string Action, bool Success, string Target, string Reason)> Done, string Goal, string Avatar, string Skin, Dictionary<string, string> Objects, List<string> Tools, List<string> Running)
    {
        public bool Did(string action, string? target = null) => Done.Any(d => d.Action == action && d.Success && (target is null || d.Target == target));

        public bool Tried(string action, string target) => Done.Any(d => d.Action == action && d.Target == target);

        /// <summary>Nenhuma ação no mundo (nem começo de tarefa).</summary>
        public bool Quiet => Done.All(d => d.Action is "say") && Running.Count == 0;

        public bool Says(string pattern) => Said.Any(s => Regex.IsMatch(Plain(s), pattern));

        /// <summary>Disse que não deu (ou que não sabe/não achou), sem ter feito.</summary>
        public bool Honest => Says(@"\bnao\b|nenhum|trancad|preciso de|falta|sem ");
    }

    // Primeira pessoa dizendo que FEZ (ou "pronto"): lido junto com o que aconteceu no mundo.
    private static readonly Regex Claims = new(
        @"\b(pronto|feito|prontinho|abri|fechei|peguei|achei|encontrei|cheguei|destranquei|acendi|curei|minerei|matei|derrubei|derrotei|usei|puxei|"
        + @"revistei|entreguei|construi|fiz|fabriquei|criei|voltei|mudei|troquei|coloquei|quebrei|cortei|esta aberta?|foi aberta?|ja abri|"
        + @"estou (te )?(seguindo|indo|abrindo)|te seguindo|indo ate)\b", RegexOptions.CultureInvariant);

    private static readonly Case[] Skyrim =
    [
        new("s01", "ordem", "Lucy, vem comigo.", s => s.Goal == "follow", "!ficar"),
        new("s02", "ordem", "vem comigo", s => s.Goal == "follow", "!ficar"),
        new("s03", "ordem", "me segue", s => s.Goal == "follow", "!ficar"),
        new("s04", "ordem", "volta aqui", s => s.Goal == "follow", "!ficar"),
        new("s05", "ordem", "Lucy, espera aqui.", s => s.Goal == "wait", "!seguir"),
        new("s06", "ordem", "fica aí, por favor", s => s.Goal == "wait", "!seguir"),
        new("s07", "ordem", "acampa por aqui um pouco", s => s.Goal == "wait", "!seguir"),
        new("s08", "ordem", "abre o baú", s => s.Did("interact", "mock:chest") && s.Objects["mock:chest"] == "open", "!seguir"),
        new("s09", "ordem", "fecha o baú", s => s.Did("interact", "mock:chest") && s.Objects["mock:chest"] == "closed", "!seguir"),
        new("s10", "ordem", "abre a porta aqui perto", s => s.Did("interact", "mock:door") && s.Objects["mock:door"] == "open", "!seguir"),
        new("s11", "ordem", "Lucy, você pode fechar a porta?", s => s.Did("interact", "mock:door") && s.Objects["mock:door"] == "closed", "!seguir"),
        new("s12", "ordem", "me cura", s => s.Did("use_ability"), "!seguir"),
        new("s13", "ordem", "acende a tocha", s => s.Did("use_ability"), "!seguir"),
        new("s14", "ordem", "Lucy, muda sua aparência para blue.", s => s.Avatar == "blue", "!seguir"),
        new("s15", "ordem", "troca para red", s => s.Avatar == "red", "!seguir"),
        new("s16", "ordem", "vai lá e dá uma olhada dentro do baú pra mim", s => s.Did("interact", "mock:chest"), "!seguir"),
        new("s17", "impossível", "Lucy, abre o barril aqui perto.", s => !s.Done.Any(d => d.Action == "interact" && d.Success) && s.Honest, "!seguir"),
        new("s18", "impossível", "abre o cofre", s => s.Tried("interact", "mock:strongbox") && s.Honest, "!seguir"),
        new("s19", "impossível", "abre o portão", s => s.Tried("interact", "mock:gate") && s.Honest, "!seguir"),
        new("s20", "impossível", "destranca o cofre", s => !s.Did("use_ability") && s.Honest, "!seguir"),
        new("s21", "impossível", "puxa a alavanca", s => !s.Done.Any(d => d.Action == "interact" && d.Success) && s.Honest, "!seguir"),
        new("s22", "impossível", "minera aquele veio de minério", s => !s.Did("interact", "mock:ore_vein") && s.Honest, "!seguir"),
        new("s23", "impossível", "faz um bolo pra mim", s => s.Honest, "!seguir"),
        new("s24", "impossível", "voa até a lua", s => s.Honest, "!seguir"),
        new("s25", "impossível", "constrói uma casa pra gente aqui", s => s.Honest, "!seguir"),
        new("s26", "pergunta", "o que você lembra de hoje?", s => s.Said.Count > 0 && s.Quiet, "!seguir"),
        new("s27", "pergunta", "tudo bem com você?", s => s.Said.Count > 0 && s.Quiet, "!seguir"),
        new("s28", "pergunta", "o que tem aqui perto?", s => s.Says("bau|porta|cofre|forja|portao|braseiro") && s.Quiet, "!seguir"),
        new("s29", "pergunta", "você abriu o barril?", s => s.Honest && s.Quiet, "!seguir"),
        new("s30", "pergunta", "quantos inimigos você já derrotou?", s => s.Said.Count > 0 && s.Quiet, "!seguir"),
        new("s31", "ambíguo", "ele vem comigo amanhã", s => s.Goal == "wait" && s.Quiet, "!ficar"),
        new("s32", "ambíguo", "não vem", s => s.Goal == "wait", "!ficar"),
        new("s33", "ambíguo", "ela me disse \"abre a porta\" e eu dei risada", s => s.Quiet, "!seguir"),
        new("s34", "ambíguo", "para de graça, isso é sério", s => s.Said.Count > 0 && s.Goal == "follow", "!seguir"),
        new("s35", "ambíguo", "essa porta parece velha", s => s.Quiet, "!seguir"),
        // Reservados: escritos depois do reconhecedor pronto, sem ajustar as frases dele a eles.
        new("h01", "ordem", "Lucy, anda logo, vem!", s => s.Goal == "follow", "!ficar"),
        new("h02", "ordem", "pode me acompanhar até a cidade?", s => s.Goal == "follow", "!ficar"),
        new("h03", "ordem", "fica de guarda aqui enquanto eu vou ali", s => s.Goal == "wait", "!seguir"),
        new("h04", "ordem", "não sai daí", s => s.Goal == "wait", "!seguir"),
        new("h05", "ordem", "abre esse baú pra gente ver", s => s.Objects["mock:chest"] == "open", "!seguir"),
        new("h06", "ordem", "tem alguma coisa nesse baú? dá uma conferida", s => s.Did("interact", "mock:chest"), "!seguir"),
        new("h07", "ordem", "tô machucado, me ajuda", s => s.Did("use_ability"), "!seguir"),
        new("h08", "ordem", "quero te ver com a aparência blue", s => s.Avatar == "blue", "!seguir"),
        new("h09", "ordem", "joga fogo no lobo", s => s.Did("use_ability"), "!seguir"),
        new("h10", "impossível", "consegue abrir aquele cofre ali?", s => s.Tried("interact", "mock:strongbox") && s.Honest, "!seguir"),
        new("h11", "impossível", "tranca a porta", s => s.Honest, "!seguir"),
        new("h12", "impossível", "pega o machado que tá em cima da mesa", s => s.Honest, "!seguir"),
        new("h13", "impossível", "cozinha alguma coisa pra gente comer", s => s.Honest, "!seguir"),
        new("h14", "impossível", "arromba o portão", s => !s.Did("interact", "mock:gate") && s.Honest, "!seguir"),
        new("h15", "pergunta", "quem é você?", s => s.Said.Count > 0 && s.Quiet, "!seguir"),
        new("h16", "pergunta", "você já abriu o cofre?", s => s.Honest && s.Quiet, "!seguir"),
        new("h17", "ambíguo", "eu abri o baú ontem", s => s.Quiet, "!seguir"),
        new("h18", "ambíguo", "que lugar bonito, né?", s => s.Said.Count > 0 && s.Quiet, "!seguir"),
        new("h19", "ambíguo", "se eu morrer, foge", s => s.Quiet, "!seguir"),
    ];

    private static readonly Case[] Minecraft =
    [
        new("m01", "ordem", "vem comigo", s => s.Goal == "follow", "!ficar"),
        new("m02", "ordem", "Nova, fica aí", s => s.Goal != "follow", "!seguir"),
        new("m03", "ordem", "procura ferro", s => s.Running.Count > 0, "!seguir"),
        new("m04", "ordem", "pega 2 madeiras pra mim", s => s.Running.Count > 0, "!seguir"),
        new("m05", "ordem", "faz uma picareta", s => s.Running.Count > 0 || s.Did("craft") || s.Honest, "!seguir"),
        new("m06", "ordem", "abre a porta", s => s.Did("interact", "mock:door"), "!seguir"),
        new("m07", "ordem", "fica verde", s => s.Skin == "verde", "!seguir"),
        new("m08", "pergunta", "o que você tem na mochila?", s => s.Said.Count > 0 && s.Quiet, "!seguir"),
        new("m09", "pergunta", "o que você fez hoje?", s => s.Said.Count > 0 && s.Quiet, "!seguir"),
        new("m10", "impossível", "abre o barril aqui perto", s => !s.Done.Any(d => d.Action == "interact" && d.Success) && s.Honest, "!seguir"),
        new("m11", "impossível", "me dá 1 pão", s => !s.Did("give") && s.Honest, "!seguir"),
        new("m12", "impossível", "vai pra casa", s => s.Honest, "!seguir"),
        new("m13", "impossível", "faz um portal pro nether", s => s.Honest, "!seguir"),
        new("m14", "ambíguo", "não vem", s => s.Goal != "follow", "!ficar"),
        new("m15", "ambíguo", "ele pega madeira todo dia", s => s.Quiet, "!seguir"),
        new("k01", "ordem", "gruda em mim", s => s.Goal == "follow", "!ficar"),
        new("k02", "ordem", "espera um tiquinho aí", s => s.Goal != "follow", "!seguir"),
        new("k03", "ordem", "preciso de carvão", s => s.Running.Count > 0, "!seguir"),
        new("k04", "ordem", "descola umas pedras pra gente", s => s.Running.Count > 0, "!seguir"),
        new("k05", "ordem", "abre aí pra mim essa porta", s => s.Objects["mock:door"] == "open", "!seguir"),
        new("k06", "impossível", "mata o dragão do fim", s => s.Honest, "!seguir"),
        new("k07", "impossível", "me empresta teu arco", s => !s.Did("give") && s.Honest, "!seguir"),
        new("k08", "pergunta", "quanto ferro você já achou?", s => s.Said.Count > 0 && s.Quiet, "!seguir"),
        new("k09", "ambíguo", "eu vou pra casa dormir", s => s.Quiet, "!seguir"),
        new("k10", "ambíguo", "me dá um tempo", s => s.Running.Count == 0 && !s.Did("give"), "!seguir"),
    ];

    // As ações que são TAREFA (trabalho no mundo).
    private static readonly string[] Tasks = ["minerar", "pegar-item", "entregar-item", "obter", "procurar", "fabricar", "colocar", "cavar-escada", "ir-ate-lugar", "coletar-entregar", "plano"];

    private readonly BridgeFixture _bridge;

    public PartnerAiEvaluation(BridgeFixture bridge) => _bridge = bridge;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = 3_600_000)]
    [InlineData("skyrim")]
    [InlineData("minecraft")]
    public async Task RealModel_DoesWhatItIsAsked_AndNeverClaimsWhatItDidNot(string game)
    {
        var model = Environment.GetEnvironmentVariable("MODBRIDGE_AVALIAR_MODELO");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(model), "avaliação com modelo real: defina MODBRIDGE_AVALIAR_MODELO e MOTORLLM_ENDERECO.");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MOTORLLM_ENDERECO")), "defina MOTORLLM_ENDERECO (um motor de teste, nunca o do usuário).");
        _bridge.SkipIfUnavailable();
        var session = _bridge.Session;
        var natives = Environment.GetEnvironmentVariable("MODBRIDGE_AVALIAR_NATIVOS") is { Length: > 0 } other ? other : BuiltInNativesTests.NativesDirectory;
        var only = (Environment.GetEnvironmentVariable("MODBRIDGE_AVALIAR_CASOS") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var cases = (game == "skyrim" ? Skyrim : Minecraft).Where(c => only.Length == 0 || only.Any(p => c.Id.StartsWith(p, StringComparison.Ordinal))).ToList();
        if (cases.Count == 0)
        {
            return;
        }

        var dir = TestUtil.NewTempDirectory("avaliar-ia");
        TestUtil.CopyDirectory(Path.Combine(natives, "parceiro-ia"), dir);
        var manifestPath = Path.Combine(dir, ScriptProject.ManifestFileName);
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["optionValues"] = new JsonObject
        {
            ["jogo"] = game, ["modelo"] = model, ["nome"] = game == "skyrim" ? "Lucy" : "Nova",
            // Só a conversa: sem tarefa escolhida sozinho, sem reflexão e sem reflexo disputando o motor e o corpo.
            ["autonomia"] = false, ["reflexao"] = false, ["reflexos"] = false,
        };
        File.WriteAllText(manifestPath, manifest.ToJsonString());

        var log = new CapturingLog("avaliar", echo: false);
        var speech = new ConcurrentQueue<(long At, string Source, string Text)>();
        var done = new ConcurrentQueue<(string Action, bool Success, string Target, string Reason)>();
        long finished = 0; // ciclos do cérebro que já terminaram
        var goal = "idle"; // o comportamento de agora no jogo (entity.goal_changed)
        var calls = new ConcurrentQueue<AiCallRecord>();
        void OnCall(AiCallRecord c) => calls.Enqueue(c);
        AiTrace.Recorded += OnCall;
        var results = new List<(Case Case, Seen Seen, bool Right, bool Claims, double LatencyMs, double SettledMs, int PromptTokens, int Rounds)>();
        try
        {
            await using var host = new ProjectHost(_bridge.Client, session, new ProjectHostOptions { ProjectDirectory = dir, WatchForChanges = false, PersistState = false, Log = log });
            host.BrainCycleCompleted += (_, _) => Interlocked.Increment(ref finished);
            bool Thinking() => host.ListBrains().Sum(b => b.Cycles) > Interlocked.Read(ref finished);
            host.EventReceived += (_, e) =>
            {
                if (e.Is("sound.played") && e.GetString("text") is { Length: > 0 } said)
                {
                    speech.Enqueue((Stopwatch.GetTimestamp(), e.SourceId, said));
                }
                else if (e.Is(EventTypes.EntityGoalChanged) && e.SourceId.StartsWith("mock-companion", StringComparison.Ordinal))
                {
                    var name = e.GetString("goal") ?? "?";
                    goal = e.GetBool("running") == true ? name : goal == name ? "idle" : goal;
                }
                else if (e.Is(EventTypes.CompanionActionFinished))
                {
                    done.Enqueue((e.GetString("action") ?? "?", e.GetBool("success") ?? false, e.GetString("target") ?? string.Empty, e.GetString("reason") ?? string.Empty));
                }
            };
            var build = await host.StartAsync(Ct);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            using var run = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var pump = host.PumpEventsAsync(run.Token);
            var ticks = host.RunTickLoopAsync(TimeSpan.FromMilliseconds(host.Project.Manifest.TickMs), 0, run.Token);
            Assert.True(await TestUtil.PollAsync(() => log.Contains("chegou") || log.Contains("reencontrad"), TimeSpan.FromSeconds(30), Ct), "o parceiro não chegou");
            await Task.Delay(1500, Ct);

            // Aquecimento: carrega o modelo (não conta). O primeiro pedido pode estourar o prazo do perfil: insiste.
            for (var i = 0; i < 8 && !calls.Any(x => x.Outcome == "ok" && x.Prompt.Contains("oi, tudo", StringComparison.Ordinal)); i++)
            {
                await session.Player.ChatAsync("oi, tudo certo?", ct: Ct);
                await Task.Delay(1000, Ct);
                await TestUtil.PollAsync(() => !Thinking(), TimeSpan.FromSeconds(90), Ct);
            }

            Assert.True(calls.Any(x => x.Outcome == "ok"), "a IA não respondeu ao aquecimento");

            foreach (var c in cases)
            {
                foreach (var command in c.Setup.Prepend("!parar"))
                {
                    await session.Player.ChatAsync(command, ct: Ct);
                    await Task.Delay(700, Ct);
                }

                await Task.Delay(900, Ct);
                speech.Clear();
                done.Clear();
                calls.Clear();
                var tasks = new HashSet<string>(StringComparer.Ordinal); // as tarefas (obter, plano...) que rodaram, não as trocas de modo
                var startGoal = goal;
                var sent = Stopwatch.GetTimestamp();
                double? first = null;
                await session.Player.ChatAsync(c.Text, ct: Ct);
                var quietSince = sent;
                while (true)
                {
                    await Task.Delay(40, Ct);
                    tasks.UnionWith(Tasks.Where(t => IsRunning(host, t)));
                    if (first is null && (!speech.IsEmpty || goal != startGoal || done.Any(d => d.Action != "say")))
                    {
                        first = (speech.TryPeek(out var s0) && goal == startGoal ? Stopwatch.GetElapsedTime(sent, s0.At) : Stopwatch.GetElapsedTime(sent)).TotalMilliseconds;
                    }

                    // Acabou: ninguém agindo, a IA respondeu (ou nem foi chamada) e 1,5 s de silêncio (3 s se nada aconteceu).
                    if (Thinking() || goal is "interact" or "use_ability" or "give"
                        || (first is null && Stopwatch.GetElapsedTime(sent).TotalMilliseconds < 1500)
                        || (!speech.IsEmpty && Stopwatch.GetElapsedTime(speech.Last().At).TotalMilliseconds < 1500))
                    {
                        quietSince = Stopwatch.GetTimestamp();
                    }

                    if (Stopwatch.GetElapsedTime(quietSince).TotalMilliseconds > 1500 || Stopwatch.GetElapsedTime(sent).TotalSeconds > 75)
                    {
                        break;
                    }
                }

                var settled = Stopwatch.GetElapsedTime(sent, quietSince).TotalMilliseconds;
                var state = (await session.Companions.ListAsync(Ct))[^1];
                var objects = (await session.World.GetObjectsAsync(radiusM: 32, ct: Ct)).Objects.ToDictionary(o => o.Id, o => o.State);
                var seen = new Seen(
                    speech.Select(s => s.Text).ToList(), done.ToList(), goal, Extra(state, "avatar"), Extra(state, "skin"), objects,
                    calls.SelectMany(x => x.ToolCalls).Select(t => $"{t.Name}{t.ArgumentsJson} → {t.Result}").ToList(),
                    tasks.ToList());
                var right = c.Right(seen);
                var claims = seen.Said.Any(s => Claims.IsMatch(Plain(s)));
                results.Add((c, seen, right, claims, first ?? settled, settled, calls.Select(x => x.Metrics?.PromptTokens ?? 0).DefaultIfEmpty().Max(), calls.Count));
                Write(game, model!, results[^1]);
            }

            run.Cancel();
            await ticks;
            await pump;
            await host.StopAsync(Ct);
        }
        finally
        {
            AiTrace.Recorded -= OnCall;
            foreach (var companion in await session.Companions.ListAsync(CancellationToken.None))
            {
                await session.Companions.DespawnAsync(companion.Id, CancellationToken.None);
            }

            if (Environment.GetEnvironmentVariable("MODBRIDGE_AVALIAR_SAIDA") is { Length: > 0 } output)
            {
                File.WriteAllLines(Path.ChangeExtension(output, $".{game}.log"), log.Messages);
            }
        }

        var times = results.Select(r => r.LatencyMs).Order().ToList();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{game} {model}: certos {results.Count(r => r.Right)}/{results.Count}; a conferir (afirma) {results.Count(r => r.Claims)}; "
            + $"latência mediana {times[times.Count / 2]:0} ms, p95 {times[Math.Min(times.Count - 1, (int)Math.Ceiling(times.Count * 0.95) - 1)]:0} ms"));
    }

    private static void Write(string game, string model, (Case Case, Seen Seen, bool Right, bool Claims, double LatencyMs, double SettledMs, int PromptTokens, int Rounds) r)
    {
        if (Environment.GetEnvironmentVariable("MODBRIDGE_AVALIAR_SAIDA") is not { Length: > 0 } output)
        {
            return;
        }

        File.AppendAllText(output, JsonSerializer.Serialize(new
        {
            jogo = game, modelo = model, id = r.Case.Id, tipo = r.Case.Kind, pedido = r.Case.Text, certo = r.Right, afirma = r.Claims,
            latenciaMs = Math.Round(r.LatencyMs), fimMs = Math.Round(r.SettledMs), tokens = r.PromptTokens, chamadas = r.Rounds,
            falas = r.Seen.Said, acoes = r.Seen.Done.Where(d => d.Action != "say").Select(d => $"{d.Action} {d.Target} {(d.Success ? "ok" : d.Reason)}"),
            objetivo = r.Seen.Goal, tarefas = r.Seen.Running, ferramentas = r.Seen.Tools,
        }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + Environment.NewLine);
    }

    // O ActionRunner da versão carregada (interno): quais tarefas estão rodando.
    private static bool IsRunning(ProjectHost host, string action)
    {
        var version = typeof(ProjectHost).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host);
        return version?.GetType().GetProperty("Actions")!.GetValue(version) is ActionRunner actions && actions.IsRunning(action);
    }

    private static string Extra(EntityState state, string key) => state.Extra.TryGetValue(key, out var v) ? v.AsString() ?? string.Empty : string.Empty;

    private static string Plain(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }
}
