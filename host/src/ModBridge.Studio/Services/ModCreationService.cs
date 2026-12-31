using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows.Threading;
using ModBridge.Authoring;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Coding;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Services;

/// <summary>
/// Painel "Criar mod" (<c>mod/*</c>, formatos no README): da conversa ao mod funcionando no jogo. A conversa e o cartão são do
/// <see cref="ModPlanner"/>; o código é o mesmo agente do painel "Programar" (<see cref="CodingService"/>); o ensaio usa um jogo
/// simulado próprio e o jogo, o <see cref="RunService"/>.
/// <para>
/// Nada roda sem clique: depois de cada correção a execução fica parada até o usuário rodar de novo. Código que mexe no computador
/// (<see cref="CodeSafety"/>) só roda depois do aceite, que vale para aquele texto e só enquanto o Studio está aberto.
/// </para>
/// </summary>
internal sealed class ModCreationService : IAsyncDisposable
{
    /// <summary>Correções automáticas seguidas (o relato do usuário zera a conta).</summary>
    public const int MaxFixes = 3;

    private static readonly TimeSpan s_gatherErrors = TimeSpan.FromSeconds(5); // o primeiro erro raramente vem sozinho

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly JsonRpcHost _rpc;
    private readonly SettingsStore _settings;
    private readonly ProjectService _projects;
    private readonly ExamplesService _examples;
    private readonly CodingService _coding;
    private readonly RunService _run;
    private readonly BridgeService _bridge;
    private readonly RuntimeService _runtime;
    private readonly AiStudioService _ai;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly HashSet<string> _accepted = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _errors = new();
    private readonly ConcurrentDictionary<string, int> _events = new(StringComparer.Ordinal);

    private ModPlanner? _planner;
    private ModPlan? _plan;
    private string _request = string.Empty;
    private bool _talking;
    private ModFile? _mod;
    private string? _modDirectory;
    private ModRunReport? _report;
    private string? _reportFrom;
    private string? _work;
    private CancellationTokenSource? _cancel;
    private ModPlayParams _playChoice = new(null, null);
    private volatile bool _playing;
    private int _failing;
    private int _playNumber;
    private bool _played;

    public ModCreationService(
        JsonRpcHost rpc, SettingsStore settings, ProjectService projects, ExamplesService examples, CodingService coding,
        RunService run, BridgeService bridge, RuntimeService runtime, AiStudioService ai)
    {
        _rpc = rpc;
        _settings = settings;
        _projects = projects;
        _examples = examples;
        _coding = coding;
        _run = run;
        _bridge = bridge;
        _runtime = runtime;
        _ai = ai;
        _coding.Stepped += step =>
        {
            if (_work == "codigo" || _work == "ensaio")
            {
                Step(step);
            }
        };
        _coding.BeforeApply = GuardApply;
        _run.StartGuard = GuardStart;
        _run.ScriptErrorSeen += OnScriptError;
        _run.HostChanged += OnHostChanged;

        rpc.Handle<ModStateDto>("mod/state", _ => AuthoringErrors.Run(StateAsync));
        rpc.Handle<ModStartParams, ModStateDto>("mod/start", (p, _) => AuthoringErrors.Run(() => TalkAsync(p)));
        rpc.Handle<ModTextParams, ModStateDto>("mod/answer", (p, _) => AuthoringErrors.Run(() => AnswerAsync(p)));
        rpc.Handle<ModStateDto>("mod/new", _ => AuthoringErrors.Run(() => TalkingAsync(true)));
        rpc.Handle<ModStateDto>("mod/cancel", _ => AuthoringErrors.Run(() => TalkingAsync(false)));
        rpc.Handle<ModCreateParams, ProjectInfoDto>("mod/create", (p, ct) => AuthoringErrors.Run(() => CreateAsync(p, ct)));
        rpc.Handle<ModPlayParams, ModStateDto>("mod/write", (p, _) => AuthoringErrors.Run(() => WriteAsync(p)));
        rpc.Handle<ModTextParams, ModStateDto>("mod/fix", (p, _) => AuthoringErrors.Run(() => FixAsync(p)));
        rpc.Handle<SafetyReport>("mod/safety", _ => AuthoringErrors.Run(ScanAsync));
        rpc.Handle<ModAcceptParams, object?>("mod/accept", (p, _) => AuthoringErrors.Run(() => AcceptAsync(p)));
        rpc.Handle<ModPlayParams, ModStateDto>("mod/rehearse", (p, _) => AuthoringErrors.Run(() => RehearseAsync(p)));
        rpc.Handle<ModPlayParams, ModStateDto>("mod/play", (p, _) => AuthoringErrors.Run(() => PlayAsync(p)));
        rpc.Handle<ModStateDto>("mod/worked", _ => AuthoringErrors.Run(WorkedAsync));
        rpc.Handle<ModVersionParams, ModStateDto>("mod/restore", (p, _) => AuthoringErrors.Run(() => RestoreAsync(p)));
        rpc.Handle<ModStateDto>("mod/stop", _ => AuthoringErrors.Run(StopAsync)); // vale com a opção desligada: parar sempre pode
    }

    public async ValueTask DisposeAsync()
    {
        _playing = false;
        _run.StartGuard = null;
        _cancel?.Cancel();
        if (_planner is { } planner)
        {
            await planner.DisposeAsync();
        }
    }

    // ------------------------------------------------------------------ conversa e cartão

    private Task<ModStateDto> TalkAsync(ModStartParams p) => WorkAsync("conversa", async ct =>
    {
        var choice = _ai.ChooseModel(p.Profile, p.Model);
        var examples = await Task.Run(_examples.ModExamples, ct);
        await DropPlannerAsync();
        _talking = true;
        _request = (p.Request ?? string.Empty).Trim();
        _planner = new ModPlanner(examples, Games(), Step);
        try
        {
            _plan = await _planner.StartAsync(_request, p.Game, choice, ct);
        }
        catch
        {
            await DropPlannerAsync(); // sem aceite, motor fechado ou parado: o próximo pedido começa do zero
            throw;
        }
    });

    private Task<ModStateDto> AnswerAsync(ModTextParams p) => WorkAsync("conversa", async ct =>
    {
        var planner = _planner ?? throw new AuthoringException("Descreva primeiro o mod que você quer.");
        _plan = await planner.AnswerAsync(p.Text ?? string.Empty, ct);
        _request += "\n" + p.Text!.Trim();
    });

    private async Task<ModStateDto> TalkingAsync(bool talking)
    {
        EnsureEnabled();
        EnsureIdle();
        await DropPlannerAsync();
        _talking = talking;
        return await StateAsync();
    }

    private async Task DropPlannerAsync()
    {
        var old = _planner;
        _planner = null;
        _plan = null;
        if (old is not null)
        {
            await old.DisposeAsync();
        }
    }

    /// <summary>O que cada jogo faz; o conectado agora diz o que tem de verdade.</summary>
    private Dictionary<string, GameAbilities> Games()
    {
        var games = GameAbilities.Bundled.ToDictionary(g => g.Key, g => g.Value, StringComparer.OrdinalIgnoreCase);
        if (_bridge.Session is { } session && games.TryGetValue(session.Game, out var game) && session.Capabilities.Names.Any())
        {
            games[session.Game] = game.WithLive(session.Capabilities.Names);
        }

        return games;
    }

    // ------------------------------------------------------------------ montagem, código e versões

    private async Task<ProjectInfoDto> CreateAsync(ModCreateParams p, CancellationToken ct)
    {
        EnsureEnabled();
        EnsureIdle();
        var card = _plan?.Card ?? throw new AuthoringException("Aprove primeiro o cartão do mod.");
        if (!card.CanBuild)
        {
            throw new AuthoringException($"O ModBridge ainda não funciona no {card.GameTitle}: não dá para montar este mod.");
        }

        _work = "criacao";
        try
        {
            return await CreateAsync(card, p.Directory, p.Language, ct);
        }
        finally
        {
            _work = null;
        }
    }

    private async Task<ProjectInfoDto> CreateAsync(ModCard card, string? parent, string? language, CancellationToken ct)
    {
        // Os exemplos são em C#: em outra linguagem o mod começa vazio.
        if (ProjectLanguages.Normalize(language) is ProjectLanguages.Lua or ProjectLanguages.TypeScript)
        {
            card = card with { ExampleId = null, ExampleName = null };
        }

        var source = card.ExampleId is null ? null : _examples.SourceFor(card.ExampleId, aiActive: true);
        var target = await Task.Run(
            () => ModProjectFactory.Create(card, _examples.EnsureOutside(parent), ProjectService.ToFolderName(card.Name), source, language), ct);
        var mod = new ModFile { Request = _request, Card = card };
        Save(target, mod);
        await Task.Run(
            () => Versions(target).Save(card.ExampleName is null ? "Ponto de partida: projeto vazio" : $"Ponto de partida: exemplo {card.ExampleName}"), ct);
        await _run.StopAsync("outro projeto foi aberto");
        var info = await _projects.OpenAsync(target, ct);
        await DropPlannerAsync();
        _talking = false;
        return info;
    }

    private Task<ModStateDto> WriteAsync(ModPlayParams p) => WorkAsync("codigo", ct =>
    {
        var mod = RequireMod();
        return CodeAsync(ModProjectFactory.BuildPrompt(mod.Card, mod.Request, _projects.Current?.Language), "Primeira versão", p.Profile, p.Model, ct);
    });

    private Task<ModStateDto> FixAsync(ModTextParams p) => WorkAsync("codigo", ct =>
    {
        var mod = RequireMod();
        var text = p.Text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            throw new AuthoringException("Descreva o que você viu, ou o que quer mudar.");
        }

        if (_playing)
        {
            SetReport(GameReport(), "no jogo"); // o que aconteceu até agora ajuda a achar a causa
        }

        mod.Fixes = 0; // com o relato do usuário a conta recomeça
        mod.Worked = false;
        Save(_modDirectory!, mod);
        var prompt = $"O usuário testou o mod \"{mod.Card.Name}\" e quer que ele mude:\n{text}\n\nO mod aprovado: {mod.Card.Summary}"
                     + (_report is null ? string.Empty : $"\n\nO que o ModBridge registrou {_reportFrom}:\n{_report.ForModel()}");
        return CodeAsync(prompt, text, p.Profile, p.Model, ct);
    });

    /// <summary>
    /// Um pedido à IA de programação. O que compila é gravado e vira versão; o que não compila fica como proposta no "Programar".
    /// </summary>
    private async Task CodeAsync(string prompt, string title, string? profile, string? model, CancellationToken ct)
    {
        var directory = _modDirectory!;
        EnsureNotInBackground(directory);
        await StopRunAsync(directory);
        var result = await _coding.ExecuteAsync(prompt, profile, model, ct);
        if (result is null)
        {
            return; // parado pelo usuário
        }

        if (!PathUtil.SamePath(_projects.Root, directory))
        {
            throw new AuthoringException("O projeto mudou enquanto a IA trabalhava: nada foi gravado.");
        }

        if (result.Changes.Count == 0)
        {
            Step(new AgentStep("error", "A IA terminou sem mudar o código. Descreva de outro jeito ou use um modelo maior.", Ok: false));
            return;
        }

        var build = result.Build ?? await _coding.CompileAsync(ct);
        if (build.Errors.Count > 0)
        {
            Step(new AgentStep("error", "O código ainda não compila, então não foi gravado: as propostas ficaram no painel Programar. Peça de novo com outras palavras ou use um modelo maior.", Ok: false));
            return;
        }

        // De novo na hora de gravar: com o projeto rodando, a gravação recarregaria o mod sem clique.
        EnsureNotInBackground(directory);
        await StopRunAsync(directory);
        var short_ = title.ReplaceLineEndings(" ");
        short_ = short_.Length <= 80 ? short_ : short_[..80] + "…";
        var versions = Versions(directory);
        await Task.Run(() => versions.Current() ?? versions.Save("Suas mudanças antes de: " + short_), CancellationToken.None);
        var batch = await _coding.ApplyAsync(short_);
        var version = await Task.Run(() => versions.Save(short_), CancellationToken.None);
        _report = null;
        _played = false;
        FilesChanged(directory, batch.Files);
        Step(new AgentStep("done", $"Versão {version.Number} pronta: {string.Join(", ", batch.Files)}."));
    }

    private Task<ModStateDto> RestoreAsync(ModVersionParams p) => WorkAsync("versao", async _ =>
    {
        var mod = RequireMod();
        var directory = _modDirectory!;
        EnsureNotInBackground(directory);
        await StopRunAsync(directory);
        await _coding.DiscardAsync(); // as propostas foram feitas em cima do código que está saindo
        var changed = await Task.Run(() => Versions(directory).Restore(p.Number), CancellationToken.None);
        mod.Fixes = 0;
        mod.Worked = false;
        Save(directory, mod);
        _report = null;
        _played = false;
        FilesChanged(directory, changed);
        Step(new AgentStep("done", $"O mod voltou para a versão {p.Number}."));
    });

    private ModVersions Versions(string directory) => new(new ProjectSandbox(directory), new CodingService.ProjectWriter(_projects));

    // ------------------------------------------------------------------ segurança

    private async Task<SafetyReport> ScanAsync()
    {
        var project = _projects.Current ?? throw new AuthoringException("Abra o projeto do mod primeiro.");
        return await Task.Run(() => CodeSafety.ScanProject(project.SourceDirectory, project.GetSourceFiles()));
    }

    private async Task<object?> AcceptAsync(ModAcceptParams p)
    {
        var report = await ScanAsync();
        if (report.Signature != p.Signature)
        {
            throw new AuthoringException("O código mudou depois do aviso: confira de novo.");
        }

        _accepted.Add(report.Signature);
        return null;
    }

    /// <summary>Antes do F5: um mod criado aqui passa pelo mesmo aviso, e não começa enquanto a IA mexe nele.</summary>
    private void GuardStart(ScriptProject project)
    {
        if (LoadMod(project.Directory) is null)
        {
            return;
        }

        if (_work is "codigo" or "versao")
        {
            throw new StudioException("A IA está mexendo neste mod: espere terminar ou clique em Parar na tela Criar com IA.");
        }

        RequireConsent(CodeSafety.ScanProject(project.SourceDirectory, project.GetSourceFiles()));
    }

    /// <summary>"Aplicar" no painel Programar com o mod rodando o recarregaria na hora, sem o aviso.</summary>
    private void GuardApply(string directory)
    {
        if (_run.RunningProjectDirectory is { } running && PathUtil.SamePath(running, directory) && LoadMod(directory) is not null)
        {
            throw new AuthoringException("O mod está rodando: pare a execução antes de aplicar a mudança.");
        }
    }

    private void RequireConsent(SafetyReport report)
    {
        if (report.NeedsConsent && !_accepted.Contains(report.Signature))
        {
            throw new RpcException("Este mod mexe no computador, fora do jogo: confira o aviso antes de rodar.", "safety");
        }
    }

    // ------------------------------------------------------------------ ensaio e jogo

    private Task<ModStateDto> RehearseAsync(ModPlayParams p) => WorkAsync("ensaio", async ct =>
    {
        var mod = RequireMod();
        var directory = _modDirectory!;
        RequireConsent(await ScanAsync());
        _report = null;
        var report = await Task.Run(() => ModRehearsal.RunAsync(directory, mod.Card.Tests, null, Step, ct), ct);
        SetReport(report, "no ensaio");
        mod.Rehearsed |= report.Ok;
        Save(directory, mod);
        Step(new AgentStep("done", report.Ok
            ? "Ensaio sem erros. O jogo simulado não mostra se ficou como você quer: rode no jogo."
            : $"O ensaio achou {report.Errors.Count} erro(s).", string.Join('\n', report.Errors.Concat(report.Log)), report.Ok));
        if (!report.Ok)
        {
            await AutoFixAsync(mod, report, p, ct);
        }
    });

    private Task<ModStateDto> PlayAsync(ModPlayParams p) => WorkAsync("inicio", async ct =>
    {
        var mod = RequireMod();
        var directory = _modDirectory!;
        EnsureNotInBackground(directory);
        RequireConsent(await ScanAsync());
        var session = await _bridge.EnsureSessionAsync(_projects.Current!.Manifest.Session, ct);
        if (!session.Game.Equals(mod.Card.Game, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthoringException($"Este mod é do {mod.Card.GameTitle}, mas o jogo conectado é {session.Game}. Abra o {mod.Card.GameTitle} ou escolha a sessão dele no painel Execução.");
        }

        await StopRunAsync(directory);
        _errors.Clear();
        _events.Clear();
        _report = null;
        _failing = 0;
        _playNumber++;
        _playChoice = p;
        _playing = true;
        try
        {
            await _run.StartAsync(ct);
        }
        catch
        {
            _playing = false;
            throw;
        }

        _played = true;
        if (_run.Host?.LastBuild is { Success: false } build)
        {
            foreach (var diagnostic in build.Diagnostics.Where(d => d.Severity == ScriptDiagnosticSeverity.Error).Take(12))
            {
                _errors.Enqueue(diagnostic.ToString());
            }

            Fail();
            return;
        }

        Step(new AgentStep("status", "O mod está rodando no jogo. Teste, e diga aqui se funcionou como você queria."));
    });

    private void OnScriptError(ScriptErrorEventArgs e)
    {
        if (!_playing)
        {
            return;
        }

        var text = ModRehearsal.Describe(e);
        if (_errors.Count < 12 && !_errors.Contains(text))
        {
            _errors.Enqueue(text);
        }

        Fail();
    }

    private void Fail()
    {
        if (Interlocked.Exchange(ref _failing, 1) == 0)
        {
            _ = _ui.InvokeAsync(StopAndFixAsync);
        }
    }

    /// <summary>O mod deu erro no jogo: junta os erros, para, e pede a correção. Rodar de novo é com o usuário.</summary>
    private async Task StopAndFixAsync()
    {
        var play = _playNumber;
        try
        {
            await Task.Delay(s_gatherErrors);
            while (_playing && _work is not null && play == _playNumber)
            {
                await Task.Delay(500); // o próprio início ainda terminando, ou um ensaio
            }

            if (!_playing || play != _playNumber)
            {
                return; // o usuário parou ou rodou de novo
            }

            await WorkAsync("codigo", async ct =>
            {
                var mod = RequireMod();
                var report = GameReport();
                await StopRunAsync(_modDirectory!);
                SetReport(report, "no jogo");
                Step(new AgentStep("error", $"O mod deu erro no jogo e foi parado ({report.Errors.Count} erro(s)).", string.Join('\n', report.Errors), Ok: false));
                await AutoFixAsync(mod, report, _playChoice, ct);
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Sem pedido do front-end esperando resposta: o erro vai para o registro do painel.
            Step(new AgentStep("error", JsonRpcHost.Describe(ex), Ok: false));
        }
    }

    private async Task AutoFixAsync(ModFile mod, ModRunReport report, ModPlayParams choice, CancellationToken ct)
    {
        if (mod.Fixes >= MaxFixes)
        {
            Step(new AgentStep("error", $"A IA já corrigiu {MaxFixes} vezes e o erro continua. Descreva o que você viu, volte para uma versão anterior ou use um modelo maior.", Ok: false));
            return;
        }

        mod.Fixes++;
        Save(_modDirectory!, mod);
        Step(new AgentStep("status", $"Pedindo a correção à IA ({mod.Fixes} de {MaxFixes})."));
        var where = _reportFrom;
        await CodeAsync(
            $"O mod \"{mod.Card.Name}\" compilou, mas deu erro {where}. Ache a causa e corrija.\n{report.ForModel()}",
            $"Correção {mod.Fixes}: erro {where}", choice.Profile, choice.Model, ct);
        if (_report is null)
        {
            Step(new AgentStep("status", "Corrigido. Nada roda sozinho: ensaie ou rode de novo quando quiser."));
        }
    }

    private void OnHostChanged(ProjectHost? host)
    {
        if (!_playing)
        {
            return;
        }

        if (host is not null)
        {
            host.EventReceived += (_, e) => _events.AddOrUpdate(e.Type, 1, (_, n) => n + 1);
            return;
        }

        // Parou (Shift+F5, sessão caiu ou a correção vai começar): o relato fica para a pergunta "funcionou?".
        _ = _ui.InvokeAsync(async () =>
        {
            if (_playing)
            {
                SetReport(GameReport(), "no jogo");
                _playing = false;
                await NotifyAsync();
            }
        });
    }

    private ModRunReport GameReport() => new(
        _errors.IsEmpty,
        _run.Host?.LastBuild?.Success ?? true,
        [.. _errors],
        new SortedDictionary<string, int>(_events.ToDictionary(e => e.Key, e => e.Value)),
        ProjectRunMarker.ReadLogTail(_modDirectory!, 60),
        []);

    private void SetReport(ModRunReport report, string from)
    {
        _report = report;
        _reportFrom = from;
    }

    private async Task<ModStateDto> WorkedAsync()
    {
        EnsureEnabled();
        var mod = RequireMod();
        mod.Worked = true;
        mod.Fixes = 0;
        Save(_modDirectory!, mod);
        return await StateAsync();
    }

    private async Task<ModStateDto> StopAsync()
    {
        _cancel?.Cancel();
        _coding.Stop();
        if (_playing && _modDirectory is { } directory)
        {
            await StopRunAsync(directory);
        }

        return await StateAsync();
    }

    /// <summary>Para a execução deste projeto pelo Studio, se houver.</summary>
    private async Task StopRunAsync(string directory)
    {
        if (_run.RunningProjectDirectory is { } running && PathUtil.SamePath(running, directory))
        {
            await _run.StopAsync("tela Criar com IA");
        }

        _playing = false;
    }

    /// <summary>
    /// O projeto ativo recarrega sozinho em segundo plano: uma mudança da IA entraria no jogo sem clique. Melhor recusar.
    /// </summary>
    private void EnsureNotInBackground(string directory)
    {
        if (InBackground(directory))
        {
            throw new RpcException(
                "Este mod é o projeto ativo e roda sozinho em segundo plano: a mudança entraria no jogo sem o seu clique. Tire-o de projeto ativo enquanto a IA trabalha nele.",
                "active");
        }
    }

    private bool InBackground(string directory)
    {
        var status = _runtime.GetStatus();
        return status.ActiveProject is { } active && PathUtil.SamePath(active, directory) && (status.AutoRun || status.AgentState != "off");
    }

    // ------------------------------------------------------------------ estado

    /// <summary>Um trabalho por vez, com Parar e o aviso de começo e fim para o painel.</summary>
    private async Task<ModStateDto> WorkAsync(string name, Func<CancellationToken, Task> action)
    {
        EnsureEnabled();
        EnsureIdle();
        using var cancel = new CancellationTokenSource();
        _work = name;
        _cancel = cancel;
        try
        {
            await NotifyAsync();
            await action(cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Step(new AgentStep("status", "Parado por você."));
        }
        finally
        {
            _work = null;
            _cancel = null;
            await NotifyAsync();
        }

        return await StateAsync();
    }

    private void EnsureEnabled()
    {
        if (!_settings.Current.ModCreationEnabled)
        {
            throw new StudioException("\"Criar mod conversando\" está desligado nas Configurações.");
        }
    }

    private void EnsureIdle()
    {
        if (_work is not null)
        {
            throw new AuthoringException("Espere o trabalho atual terminar ou clique em Parar.");
        }
    }

    private async Task<ModStateDto> StateAsync()
    {
        var enabled = _settings.Current.ModCreationEnabled;
        var games = GameAbilities.Bundled.Values.Where(g => g.Supported).Select(g => new ModGameDto(g.Game, g.Title)).ToList();
        var mod = CurrentMod();
        if (_talking || mod is null)
        {
            return new ModStateDto(
                enabled, _work, games, _plan?.Question, _plan?.Card, null, mod?.Card.Name,
                [], null, null, null, false, false, false, false, 0, MaxFixes, false);
        }

        var directory = _modDirectory!;
        var (versions, current) = await Task.Run(() =>
        {
            try
            {
                var store = Versions(directory);
                return (store.List(), store.Current()?.Number);
            }
            catch (AuthoringException ex)
            {
                // O painel continua útil sem a lista; gravar e voltar mostram o mesmo erro.
                StudioDiagnostics.Write("versões do mod", ex);
                return ((IReadOnlyList<ModVersion>)[], (int?)null);
            }
        });
        return new ModStateDto(
            enabled, _work, games, null, mod.Card, directory, mod.Card.Name,
            versions, current, _report, _reportFrom, _playing, _played, mod.Rehearsed, mod.Worked, mod.Fixes, MaxFixes, InBackground(directory));
    }

    private ModFile RequireMod() =>
        CurrentMod() ?? throw new AuthoringException("O projeto aberto não foi criado por aqui. Comece um mod novo, ou use o painel Programar.");

    /// <summary>O mod do projeto aberto (nulo = nenhum projeto, ou um que não nasceu neste painel).</summary>
    private ModFile? CurrentMod()
    {
        var root = _projects.Root;
        if (root is null)
        {
            _mod = null;
            _modDirectory = null;
            return null;
        }

        if (!PathUtil.SamePath(root, _modDirectory))
        {
            _modDirectory = root;
            _mod = LoadMod(root);
            _report = null;
            _played = false;
            _playing = false;
        }

        return _mod;
    }

    private static string FileOf(string directory) => Path.Combine(directory, ".studio", "mod.json");

    private static ModFile? LoadMod(string directory)
    {
        try
        {
            var path = FileOf(directory);
            var mod = File.Exists(path) ? JsonSerializer.Deserialize<ModFile>(File.ReadAllText(path), s_json) : null;
            return mod?.Card is { Name: not null, Game: not null, Does: not null, CannotDo: not null, Capabilities: not null, Tests: not null } ? mod : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            StudioDiagnostics.Write("mod.json", ex);
            return null;
        }
    }

    private static void Save(string directory, ModFile mod)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileOf(directory))!);
            File.WriteAllText(FileOf(directory), JsonSerializer.Serialize(mod, s_json), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AuthoringException($"Não foi possível guardar o andamento do mod: {ex.Message}", ex);
        }
    }

    private void Step(AgentStep step) => _rpc.Notify("mod/step", step);

    private async Task NotifyAsync() => _rpc.Notify("mod/changed", await StateAsync());

    private void FilesChanged(string directory, IReadOnlyList<string> files) => _rpc.Notify("mod/files", new ModFilesDto(
        files.Select(f => Path.Combine(directory, f.Replace('/', Path.DirectorySeparatorChar))).ToList()));

    /// <summary>O andamento, em <c>.studio/mod.json</c>: fechar e abrir o Studio continua de onde parou.</summary>
    private sealed class ModFile
    {
        public string Request { get; set; } = string.Empty;

        public required ModCard Card { get; set; }

        public bool Rehearsed { get; set; }

        public bool Worked { get; set; }

        public int Fixes { get; set; }
    }
}
