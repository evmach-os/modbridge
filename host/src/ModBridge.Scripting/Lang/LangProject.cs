using System.Text.Json;
using ModBridge.ScriptEngine;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Lang;

/// <summary>Uma versão de um projeto em Lua ou JavaScript/TypeScript: o motor e os componentes que os arquivos declaram.</summary>
internal sealed class LangProject : IDisposable
{
    /// <summary>Pasta de código comum: os arquivos dela não são componentes.</summary>
    private const string SharedFolder = "Compartilhado/";

    private readonly LangBinder _binder;
    private readonly string _root;

    private LangProject(LangBinder binder, string root)
    {
        _binder = binder;
        _root = root;
    }

    public List<ComponentPlan> Plans { get; } = [];

    /// <summary>Carrega os arquivos. Nulo = erro (em <paramref name="diagnostics"/>).</summary>
    public static LangProject? Load(
        string language,
        string root,
        IReadOnlyList<ScriptSourceFile> sources,
        IScriptLog log,
        Func<GameSession?> session,
        List<ScriptDiagnostic> diagnostics,
        IGameWindow? window = null)
    {
        var files = sources.ToDictionary(s => Path.GetRelativePath(root, s.Path).Replace('\\', '/'), s => s.Text, StringComparer.Ordinal);
        var binder = new LangBinder(log, window) { Session = session };
        try
        {
            binder.Engine = new Engine(language == ProjectLanguages.Lua ? "lua" : "javascript", files, binder, binder.EngineTypes());
        }
        catch (EngineLoadException ex)
        {
            diagnostics.AddRange(ex.Errors.Select(e => new ScriptDiagnostic(
                ScriptDiagnosticSeverity.Error,
                "MB0030",
                e.Message,
                e.File.Length > 0 ? Path.Combine(root, e.File.Replace('/', Path.DirectorySeparatorChar)) : null,
                e.Line,
                e.Column)));
            binder.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException)
        {
            diagnostics.Add(new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "MB0031", $"o motor de Lua e TypeScript não abriu: {ex.Message}", null, 0, 0));
            binder.Dispose();
            return null;
        }

        var project = new LangProject(binder, root);
        var errors = 0;
        for (var i = 0; i < binder.Engine.Components.Count; i++)
        {
            project.Classify(i, binder.Engine.Components[i], diagnostics, ref errors);
        }

        if (errors > 0)
        {
            project.Dispose();
            return null;
        }

        return project;
    }

    public void Dispose()
    {
        Plans.Clear();
        _binder.Dispose();
    }

    private void Classify(int index, EngineComponent c, List<ScriptDiagnostic> diagnostics, ref int errors)
    {
        var path = Path.Combine(_root, c.File.Replace('/', Path.DirectorySeparatorChar));
        var location = new ScriptTypeLocation(path, 1, 1);
        var name = Path.GetFileNameWithoutExtension(c.File);
        var functions = c.Functions.ToHashSet(StringComparer.Ordinal);
        var fields = new Fields(c.Fields);
        var problems = 0;

        // Num cérebro, onStart e onStop são dele.
        var isBrain = fields.Has("brain");
        var isReflex = fields.Has("reflex");
        var isMain = !isBrain && functions.Overlaps(["onStart", "onTick", "onEvent", "onStop"]);
        var isConnection = functions.Overlaps(["onConnected", "onDisconnected"]);
        var events = fields.Texts("event");
        var action = fields.Text("action");

        if (!isMain && !isConnection && !isBrain && !isReflex && !fields.Has("event") && !fields.Has("action"))
        {
            if (!c.File.StartsWith(SharedFolder, StringComparison.OrdinalIgnoreCase))
            {
                Report(ScriptDiagnosticSeverity.Warning, "MB0006",
                    $"{c.File} não declara nenhum componente: use event, action, brain, reflex, onStart/onTick/onEvent/onStop ou onConnected/onDisconnected (código comum vai em {SharedFolder})");
            }

            return;
        }

        var patterns = new List<EventPattern>();
        if (fields.Has("event"))
        {
            Need("handle", "event");
            foreach (var pattern in events)
            {
                if (pattern.Length == 0)
                {
                    Report(ScriptDiagnosticSeverity.Warning, "MB0002", $"{c.File}: event com tipo vazio nunca dispara");
                    continue;
                }

                if (!EventCatalog.IsKnown(pattern))
                {
                    Report(ScriptDiagnosticSeverity.Warning, "MB0002", $"{c.File}: tipo de evento desconhecido '{pattern}' (fora do catálogo; confira o nome)");
                }

                patterns.Add(new EventPattern(pattern, fields.Text("entityId") is { Length: > 0 } id ? id : null));
            }
        }

        var concurrency = ActionConcurrency.Replace;
        if (fields.Has("action"))
        {
            Need("run", "action");
            if (string.IsNullOrEmpty(action))
            {
                Report(ScriptDiagnosticSeverity.Error, "MB0102", $"{c.File}: action com nome vazio");
            }

            if (fields.Text("concurrency") is { } text && !Enum.TryParse(text, ignoreCase: true, out concurrency))
            {
                Report(ScriptDiagnosticSeverity.Error, "MB0102",
                    $"{c.File}: concurrency \"{text}\" não existe; use {string.Join(", ", Enum.GetNames<ActionConcurrency>().Select(n => n.ToLowerInvariant()))}");
            }
        }

        var file = new LangFile(_binder, index, c.File, functions);
        BrainSpec? brain = null;
        IBrainDriver? brainDriver = null;
        if (isBrain)
        {
            Need("act", "brain");
            Need("perceive", "brain");
            if (string.IsNullOrEmpty(fields.Text("brain")))
            {
                Report(ScriptDiagnosticSeverity.Error, "MB0102", $"{c.File}: brain com nome vazio");
            }

            string? schema = null;
            if (fields.Find("decision") is { } decision && decision.ValueKind != JsonValueKind.String)
            {
                try
                {
                    schema = LangSchema.Build(decision);
                }
                catch (ArgumentException ex)
                {
                    Report(ScriptDiagnosticSeverity.Error, "MB0102", $"{c.File}: decision: {ex.Message}");
                }

                if (functions.Contains("tools"))
                {
                    Report(ScriptDiagnosticSeverity.Warning, "MB0010", $"{c.File}: tools é ignorado quando há decision; ferramentas só valem na resposta em texto");
                }
            }

            foreach (var pattern in fields.Texts("wakeOn").Where(p => p.Length > 0 && !EventCatalog.IsKnown(p)))
            {
                Report(ScriptDiagnosticSeverity.Warning, "MB0009", $"{c.File}: wakeOn com tipo de evento desconhecido '{pattern}' (fora do catálogo; confira o nome)");
            }

            ReflectionOptions? reflection = null;
            if (fields.Find("reflection") is { ValueKind: JsonValueKind.Object } options)
            {
                try
                {
                    reflection = options.Deserialize<ReflectionOptions>(_binder.Json);
                }
                catch (JsonException ex)
                {
                    Report(ScriptDiagnosticSeverity.Error, "MB0102", $"{c.File}: reflection: {ex.Message}");
                }
            }

            brain = new BrainSpec
            {
                Name = fields.Text("brain") ?? string.Empty,
                TypeName = c.File,
                File = path,
                Profile = fields.Text("profile") is { Length: > 0 } profile ? profile : null,
                EveryMs = Math.Max(0, fields.Number("everyMs") ?? 3000),
                WakeOn = [.. fields.Texts("wakeOn").Where(p => p.Length > 0)],
                MaxCallsPerMinute = Math.Max(0, fields.Number("maxCallsPerMinute") ?? 30),
                StartEnabled = fields.Flag("startEnabled") ?? true,
                DryRun = fields.Flag("dryRun") ?? false,
                Description = fields.Text("description"),
            };
            brainDriver = new LangBrain(file, fields.Text("system") ?? string.Empty, schema, reflection);
        }

        ReflexSpec? reflex = null;
        if (isReflex)
        {
            Need("configure", "reflex");
            if (string.IsNullOrEmpty(fields.Text("reflex")))
            {
                Report(ScriptDiagnosticSeverity.Error, "MB0102", $"{c.File}: reflex com nome vazio");
            }

            reflex = new ReflexSpec
            {
                Name = fields.Text("reflex") ?? string.Empty,
                TypeName = c.File,
                File = path,
                TickMs = Math.Clamp(fields.Number("tickMs") ?? 150, ReflexSpec.MinTickMs, ReflexSpec.MaxTickMs),
                Task = fields.Text("task") is { Length: > 0 } task ? task : null,
            };
        }

        errors += problems;
        if (problems > 0)
        {
            return;
        }

        var hasAction = fields.Has("action");
        var sync = hasAction && (fields.Flag("sync") ?? c.File.StartsWith("Acoes/Sincronas/", StringComparison.OrdinalIgnoreCase));
        Plans.Add(new ComponentPlan
        {
            Type = typeof(LangComponent),
            Key = c.File,
            DisplayName = name,
            File = path,
            Location = location,
            IsMain = isMain,
            IsHandler = patterns.Count > 0,
            IsConnection = isConnection,
            IsSyncAction = sync,
            IsAsyncAction = hasAction && !sync,
            Patterns = [.. patterns],
            ActionName = hasAction ? action : null,
            ActionDescription = hasAction ? fields.Text("description") : null,
            Concurrency = concurrency,
            Brain = brain,
            Reflex = reflex,
            Instance = new LangComponent(file, brainDriver),
        });

        void Need(string function, string field)
        {
            if (!functions.Contains(function))
            {
                Report(ScriptDiagnosticSeverity.Error, "MB0006", $"{c.File}: tem {field} mas falta a função {function}");
            }
        }

        void Report(ScriptDiagnosticSeverity severity, string id, string message)
        {
            diagnostics.Add(new ScriptDiagnostic(severity, id, message, path, 1, 1));
            if (severity == ScriptDiagnosticSeverity.Error)
            {
                problems++;
            }
        }
    }

    /// <summary>Campos que um arquivo declara.</summary>
    internal readonly struct Fields(JsonElement json)
    {
        public bool Has(string name) => Find(name) is not null;

        public JsonElement? Find(string name) =>
            json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

        public string? Text(string name) => Find(name) is { ValueKind: JsonValueKind.String } v ? v.GetString()!.Trim() : null;

        public bool? Flag(string name) => Find(name)?.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

        public int? Number(string name) => Find(name) is { ValueKind: JsonValueKind.Number } v ? (int)v.GetDouble() : null;

        /// <summary>Um texto ou uma lista de textos.</summary>
        public IReadOnlyList<string> Texts(string name) => Find(name) switch
        {
            { ValueKind: JsonValueKind.String } v => [v.GetString()!.Trim()],
            { ValueKind: JsonValueKind.Array } v => v.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!.Trim()).ToList(),
            _ => [],
        };
    }
}

/// <summary>Chama as funções de um arquivo, com a regra dos três estouros de tempo.</summary>
internal sealed class LangFile(LangBinder binder, int index, string file, IReadOnlySet<string> functions)
{
    /// <summary>Estouros de tempo seguidos que desligam o arquivo até ele ser salvo de novo.</summary>
    private const int MaxTimeouts = 3;

    private int _timeouts;

    public LangBinder Binder => binder;

    public bool Has(string function) => functions.Contains(function);

    /// <summary>Roda até o fim; função que o arquivo não tem não faz nada.</summary>
    public async Task<JsonElement> RunAsync(string function, ScriptContext ctx, CancellationToken ct, params object?[] args)
    {
        if (!Ready(function))
        {
            return default;
        }

        try
        {
            // Sem voltar para a linha de quem chamou: a resposta do jogo chega de qualquer uma.
            var result = await Engine.RunAsync(index, function, binder.Arguments(ctx, args), ct).ConfigureAwait(false);
            Volatile.Write(ref _timeouts, 0);
            return result;
        }
        catch (EngineException ex)
        {
            Count(ex, ctx);
            throw;
        }
    }

    /// <summary>Roda uma função que não pode esperar.</summary>
    public JsonElement RunNow(string function, ScriptContext ctx, params object?[] args)
    {
        if (!Ready(function))
        {
            return default;
        }

        try
        {
            var result = Engine.RunNow(index, function, binder.Arguments(ctx, args));
            Volatile.Write(ref _timeouts, 0);
            return result;
        }
        catch (EngineException ex)
        {
            Count(ex, ctx);
            throw;
        }
    }

    private Engine Engine => binder.Engine ?? throw new OperationCanceledException("a versão do script já parou");

    private bool Ready(string function) => Has(function) && Volatile.Read(ref _timeouts) < MaxTimeouts;

    private void Count(EngineException ex, ScriptContext ctx)
    {
        if (ex.Error.Kind != "timeout")
        {
            Volatile.Write(ref _timeouts, 0);
        }
        else if (Interlocked.Increment(ref _timeouts) == MaxTimeouts)
        {
            ctx.Log.Error($"{file} passou do tempo {MaxTimeouts} vezes seguidas e foi desligado; corrija e salve o arquivo para ligar de novo.");
        }
    }
}

/// <summary>Um arquivo de script visto pelo <see cref="ProjectHost"/> como uma classe C# de componente.</summary>
internal sealed class LangComponent(LangFile file, IBrainDriver? brain)
    : ReflexBrain<LangSense>, IModScript, IEventHandler, ISyncAction, IAsyncAction, IConnectionHandler
{
    private readonly LangFile _file = file;

    /// <summary>O cérebro que o arquivo declara.</summary>
    public IBrainDriver? Brain { get; } = brain;

    protected override void Configure(ReflexBuilder<LangSense> r, ScriptContext ctx) => _file.RunNow("configure", ctx, r);

    public Task OnStart(ScriptContext ctx) => _file.RunAsync("onStart", ctx, ctx.CancellationToken);

    public Task OnTick(ScriptContext ctx) => _file.Has("onTick") ? _file.RunAsync("onTick", ctx, ctx.CancellationToken) : Task.CompletedTask;

    public Task OnEvent(ScriptContext ctx, GameEvent e) => _file.Has("onEvent") ? _file.RunAsync("onEvent", ctx, ctx.CancellationToken, e) : Task.CompletedTask;

    public Task OnStop(ScriptContext ctx) => _file.RunAsync("onStop", ctx, ctx.CancellationToken);

    public Task HandleAsync(ScriptContext ctx, GameEvent e) => _file.RunAsync("handle", ctx, ctx.CancellationToken, e);

    public void Run(ScriptContext ctx, ActionArgs args) => _file.RunNow("run", ctx, args);

    public Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct) => _file.RunAsync("run", ctx, ct, args);

    public Task OnConnectedAsync(ScriptContext ctx) => _file.RunAsync("onConnected", ctx, ctx.CancellationToken);

    public Task OnDisconnectedAsync(ScriptContext ctx, string reason) => _file.RunAsync("onDisconnected", ctx, ctx.CancellationToken, reason);
}
