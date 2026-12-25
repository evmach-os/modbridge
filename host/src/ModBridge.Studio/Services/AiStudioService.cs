using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Llm;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// IA local na janela do Studio (IA-CONTRACTS §6): perfis da seção <c>ai</c> do manifesto do projeto aberto
/// (<c>ai/profiles</c>, <c>ai/saveProfiles</c>), teste de perfil (<c>ai/test</c>), rastro das chamadas (<c>ai/trace</c>,
/// notificações em lotes a cada 250 ms) e os cérebros do projeto em execução (<c>run/brains</c>,
/// <c>run/brainControl</c>, notificação <c>run/brainCycle</c>) — pela execução do Studio (F5) ou, sem ela, pelo projeto
/// ativo em segundo plano (agente).
/// </summary>
internal sealed class AiStudioService : IDisposable
{
    private const int DefaultTraceCount = 100;
    private const int MaxTraceCount = 200;

    private static readonly JsonDocumentOptions s_manifestRead = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly JsonWriterOptions s_manifestWrite = new()
    {
        Indented = true,
        // Mantém acentos legíveis no manifesto (system prompts em pt-BR).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly JsonRpcHost _rpc;
    private readonly AiService _ai;
    private readonly ProjectService _projects;
    private readonly BridgeService _bridge;
    private readonly RunService _run;
    private readonly RuntimeService _runtime;
    private readonly ConsoleSink _console;
    private readonly NotificationBatcher<AiCallRecord> _trace;
    private readonly object _brainLock = new();
    private ProjectHost? _brainHost;
    private bool _disposed;

    public AiStudioService(
        JsonRpcHost rpc,
        AiService ai,
        ProjectService projects,
        BridgeService bridge,
        RunService run,
        RuntimeService runtime,
        ConsoleSink console)
    {
        _rpc = rpc;
        _ai = ai;
        _projects = projects;
        _bridge = bridge;
        _run = run;
        _runtime = runtime;
        _console = console;

        // Rastro: o registro vem da thread de quem chamou a IA; a conversão (inclusive a imagem em base64) fica no lote.
        _trace = new NotificationBatcher<AiCallRecord>(
            rpc,
            "ai/trace",
            intervalMs: 250,
            maxQueued: 300,
            maxPerBatch: 50,
            (records, dropped) => new AiTraceBatchDto(records.Select(ToCallDto).ToList(), dropped));
        _ai.CallRecorded += _trace.Add;

        // Cérebros: segue o host em execução (F5 tem prioridade; sem ele, o do projeto ativo).
        _run.HostChanged += _ => RehookBrains();
        _runtime.AgentHostChanged += _ => RehookBrains();
        RehookBrains();
    }

    public void Dispose()
    {
        lock (_brainLock)
        {
            _disposed = true;
        }

        _ai.CallRecorded -= _trace.Add;
        HookBrains(null);
        _trace.Flush();
        _trace.Dispose();
    }

    // ------------------------------------------------------------------ perfis (seção "ai" do manifesto)

    /// <summary>Perfis do projeto aberto (sem projeto: o padrão, <c>fromProject</c> falso).</summary>
    public AiProfilesDto GetProfiles()
    {
        var project = _projects.Current;
        if (project is null)
        {
            return ToProfilesDto(AiSettings.Default, fromProject: false, warning: null);
        }

        // Relê do disco (o manifesto pode ter mudado fora do Studio) sem mexer no projeto aberto.
        try
        {
            return ToProfilesDto(ScriptProject.Load(project.Directory).Manifest.Ai, fromProject: true, warning: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ToProfilesDto(
                project.Manifest.Ai,
                fromProject: true,
                warning: $"Não foi possível ler a seção \"ai\" do {ScriptProject.ManifestFileName}: {JsonRpcHost.Describe(ex)}");
        }
    }

    /// <summary>Grava a seção <c>ai</c> do manifesto do projeto aberto (o resto do manifesto é preservado).</summary>
    public AiProfilesDto SaveProfiles(AiProfilesDto dto)
    {
        var project = _projects.Current
            ?? throw new StudioException(
                $"Abra um projeto para salvar os perfis: eles ficam na seção \"ai\" do {ScriptProject.ManifestFileName}.");

        var settings = ToSettings(dto);
        try
        {
            WriteAiSection(project.ManifestPath, settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new StudioException($"Não foi possível salvar o {ScriptProject.ManifestFileName}: {ex.Message}");
        }

        project.ReloadManifest();
        _console.Info("ia", $"Perfis de IA salvos no {ScriptProject.ManifestFileName} ({settings.Profiles.Count} perfil(is); padrão: {settings.DefaultProfile}).");
        return GetProfiles();
    }

    /// <summary>O modelo de um pedido dos painéis Programar e Blender: um perfil do projeto, com o modelo trocado se o usuário quiser.</summary>
    public ModBridge.Authoring.Agents.AgentModelChoice ChooseModel(string? profile, string? model)
    {
        if (!_ai.Status.Enabled)
        {
            throw new StudioException("A IA está desligada: ligue-a em \"IA e modelos\".");
        }

        var settings = CurrentSettings();
        return new(
            settings.Resolve(string.IsNullOrWhiteSpace(profile) ? null : profile.Trim()),
            string.IsNullOrWhiteSpace(model) ? null : model.Trim(),
            settings.Address);
    }

    /// <summary>Endereço do motor-llm do projeto aberto (nulo = o padrão), para a geração 3D.</summary>
    public string? MotorAddress =>
        _ai.Status.Enabled ? CurrentSettings().Address : throw new StudioException("A IA está desligada: ligue-a em \"IA e modelos\".");

    /// <summary>Perfis atuais do projeto aberto (ou o padrão), para o teste.</summary>
    private AiSettings CurrentSettings()
    {
        var project = _projects.Current;
        if (project is null)
        {
            return AiSettings.Default;
        }

        try
        {
            return ScriptProject.Load(project.Directory).Manifest.Ai;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return project.Manifest.Ai;
        }
    }

    private static AiProfilesDto ToProfilesDto(AiSettings settings, bool fromProject, string? warning)
    {
        var profiles = settings.Profiles
            .OrderBy(p => string.Equals(p.Key, AiSettings.DefaultProfileName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => ToProfileDto(p.Key, p.Value))
            .ToList();
        return new AiProfilesDto(settings.DefaultProfile, settings.Address, settings.Trace, profiles, fromProject, warning);
    }

    private static AiProfileDto ToProfileDto(string name, AiProfile p) => new(
        name,
        p.Model,
        p.Device,
        p.Preload,
        p.SystemPrompt,
        p.MaxTokens,
        p.Temperature,
        p.Think,
        p.Priority,
        p.ImageTokens,
        p.ContextTokens,
        p.ConversationTokens,
        p.Fallback.ToList(),
        (int)Math.Round(p.Timeout.TotalMilliseconds),
        p.MaxCallsPerMinute);

    /// <summary>
    /// DTO → <see cref="AiSettings"/> pelo mesmo caminho do manifesto (JSON da seção <c>ai</c> + <see cref="AiSettings.Parse"/>):
    /// a validação e os padrões são os da camada de IA.
    /// </summary>
    private static AiSettings ToSettings(AiProfilesDto dto)
    {
        var profiles = dto.Profiles ?? [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            var name = (profile.Name ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                throw new StudioException("Todo perfil precisa de um nome.");
            }

            if (!names.Add(name))
            {
                throw new StudioException($"Perfil repetido: \"{name}\".");
            }
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            var defaultProfile = string.IsNullOrWhiteSpace(dto.DefaultProfile) ? AiSettings.DefaultProfileName : dto.DefaultProfile.Trim();
            w.WriteString("defaultProfile", defaultProfile);
            if (string.IsNullOrWhiteSpace(dto.Address))
            {
                w.WriteNull("address");
            }
            else
            {
                w.WriteString("address", dto.Address.Trim());
            }

            w.WriteBoolean("trace", dto.Trace);
            w.WriteStartObject("profiles");
            foreach (var p in profiles)
            {
                w.WriteStartObject(p.Name.Trim());
                w.WriteString("model", (p.Model ?? string.Empty).Trim());
                if (!string.IsNullOrWhiteSpace(p.Device))
                {
                    w.WriteString("device", p.Device.Trim());
                }

                if (p.Preload)
                {
                    w.WriteBoolean("preload", true);
                }

                if (!string.IsNullOrEmpty(p.SystemPrompt))
                {
                    w.WriteString("system", p.SystemPrompt);
                }

                if (p.MaxTokens is { } maxTokens)
                {
                    w.WriteNumber("maxTokens", maxTokens);
                }

                if (p.Temperature is { } temperature)
                {
                    w.WriteNumber("temperature", temperature);
                }

                if (p.Think is { } think)
                {
                    w.WriteBoolean("think", think);
                }

                if (p.Priority != 0)
                {
                    w.WriteNumber("priority", p.Priority);
                }

                if (p.ImageTokens > 0)
                {
                    w.WriteNumber("imageTokens", p.ImageTokens);
                }

                if (p.ContextTokens > 0)
                {
                    w.WriteNumber("contextTokens", p.ContextTokens);
                }

                if (p.ConversationTokens >= 0)
                {
                    w.WriteNumber("conversationTokens", p.ConversationTokens);
                }

                var fallback = (p.Fallback ?? []).Select(f => (f ?? string.Empty).Trim()).Where(f => f.Length > 0).ToList();
                if (fallback.Count > 0)
                {
                    w.WriteStartArray("fallback");
                    foreach (var f in fallback)
                    {
                        w.WriteStringValue(f);
                    }

                    w.WriteEndArray();
                }

                if (p.TimeoutMs > 0)
                {
                    w.WriteNumber("timeoutMs", p.TimeoutMs);
                }

                if (p.MaxCallsPerMinute > 0)
                {
                    w.WriteNumber("maxCallsPerMinute", p.MaxCallsPerMinute);
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        try
        {
            return AiSettings.Parse(doc.RootElement);
        }
        catch (AiException ex)
        {
            throw new StudioException(ex.Message);
        }
    }

    /// <summary>
    /// Troca (ou acrescenta) a propriedade <c>ai</c> do manifesto, mantendo as outras propriedades na ordem em que
    /// estavam (inclusive as que o Studio não conhece). Comentários do JSON se perdem.
    /// </summary>
    internal static void WriteAiSection(string manifestPath, AiSettings settings)
    {
        var original = File.ReadAllBytes(manifestPath);
        var bom = original.Length >= 3 && original[0] == 0xEF && original[1] == 0xBB && original[2] == 0xBF;
        var json = bom ? new ReadOnlyMemory<byte>(original, 3, original.Length - 3) : new ReadOnlyMemory<byte>(original);
        using var manifest = JsonDocument.Parse(json, s_manifestRead);
        if (manifest.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new StudioException($"O {ScriptProject.ManifestFileName} não é um objeto JSON.");
        }

        using var ai = JsonDocument.Parse(SerializeAiSection(settings));
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, s_manifestWrite))
        {
            w.WriteStartObject();
            var written = false;
            foreach (var property in manifest.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "ai", StringComparison.OrdinalIgnoreCase))
                {
                    if (!written)
                    {
                        w.WritePropertyName("ai");
                        ai.RootElement.WriteTo(w);
                        written = true;
                    }

                    continue;
                }

                property.WriteTo(w);
            }

            if (!written)
            {
                w.WritePropertyName("ai");
                ai.RootElement.WriteTo(w);
            }

            w.WriteEndObject();
        }

        var text = Encoding.UTF8.GetString(buffer.WrittenSpan) + Environment.NewLine;
        var temp = manifestPath + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(bom));
        File.Move(temp, manifestPath, overwrite: true);
    }

    /// <summary>
    /// O objeto <c>ai</c> escrito por <see cref="AiSettings.WriteTo"/>. Aceita as duas leituras do contrato: o
    /// <c>WriteTo</c> escreve só o valor (objeto) ou a propriedade inteira (<c>"ai": {...}</c>).
    /// </summary>
    private static ReadOnlyMemory<byte> SerializeAiSection(AiSettings settings)
    {
        var buffer = new ArrayBufferWriter<byte>();
        try
        {
            using var w = new Utf8JsonWriter(buffer);
            settings.WriteTo(w);
            w.Flush();
        }
        catch (InvalidOperationException)
        {
            // Escreveu o nome da propriedade na raiz: embrulha num objeto e tira o valor de "ai".
            var wrapped = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(wrapped))
            {
                w.WriteStartObject();
                settings.WriteTo(w);
                w.WriteEndObject();
            }

            using var doc = JsonDocument.Parse(wrapped.WrittenMemory);
            return Encoding.UTF8.GetBytes(doc.RootElement.GetProperty("ai").GetRawText());
        }

        using (var doc = JsonDocument.Parse(buffer.WrittenMemory))
        {
            // Escreveu {"ai": {...}} inteiro: usa só o valor.
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && !root.TryGetProperty("profiles", out _)
                && root.TryGetProperty("ai", out var inner)
                && inner.ValueKind == JsonValueKind.Object)
            {
                return Encoding.UTF8.GetBytes(inner.GetRawText());
            }
        }

        return buffer.WrittenMemory.ToArray();
    }

    // ------------------------------------------------------------------ teste de perfil

    /// <summary>
    /// "Testar perfil": com sessão de jogo, um <see cref="AiEnvironment"/> temporário (reserva, rastro, print e contexto
    /// como nos scripts); sem sessão, direto no motor com o modelo/system/parâmetros do perfil (sem print, sem contexto,
    /// sem rastro).
    /// </summary>
    public async Task<AiTestResultDto> TestAsync(AiTestParams p, CancellationToken ct)
    {
        var prompt = (p.Prompt ?? string.Empty).Trim();
        if (prompt.Length == 0)
        {
            throw new StudioException("Escreva o texto do teste.");
        }

        var settings = CurrentSettings();
        var profileName = string.IsNullOrWhiteSpace(p.Profile) ? null : p.Profile.Trim();
        var client = _bridge.Client;
        var session = _bridge.Session;
        return client is not null && session is not null
            ? await Task.Run(() => TestWithSessionAsync(client, session, settings, profileName, prompt, p, ct), ct)
            : await Task.Run(() => TestWithoutSessionAsync(settings, profileName, prompt, p, ct), ct);
    }

    private async Task<AiTestResultDto> TestWithSessionAsync(
        ModBridge.Sdk.ModBridgeClient client,
        ModBridge.Sdk.GameSession session,
        AiSettings settings,
        string? profileName,
        string prompt,
        AiTestParams p,
        CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var environment = new AiEnvironment(client, session, settings, new ConsoleAiLog(_console));
        try
        {
            var request = environment.For(profileName, source: "studio:teste").Prompt(prompt).Tag("teste");
            if (p.WithContext)
            {
                request = request.WithContext();
            }

            if (p.WithScreen)
            {
                request = request.WithScreen();
            }

            var result = await request.SendAsync(ct);
            return new AiTestResultDto(
                result.Text,
                result.Profile,
                result.Model,
                (long)result.Elapsed.TotalMilliseconds,
                result.Outcome,
                null,
                result.TraceId,
                result.FallbackFrom is null ? null : $"Reserva: o perfil \"{result.FallbackFrom}\" não serviu.");
        }
        catch (AiException ex)
        {
            return new AiTestResultDto(
                null,
                profileName ?? settings.DefaultProfile,
                null,
                watch.ElapsedMilliseconds,
                OutcomeOf(ex),
                ex.Message,
                null,
                null,
                ConsentRequired: ex is AiOnlineConsentRequiredException);
        }
        finally
        {
            switch ((object)environment)
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync();
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }
    }

    private async Task<AiTestResultDto> TestWithoutSessionAsync(
        AiSettings settings,
        string? profileName,
        string prompt,
        AiTestParams p,
        CancellationToken ct)
    {
        AiProfile profile;
        try
        {
            profile = settings.Resolve(profileName);
        }
        catch (AiException ex)
        {
            throw new StudioException(ex.Message);
        }

        var note = p.WithScreen || p.WithContext
            ? "Sem sessão de jogo: o teste foi sem print e sem contexto, direto no motor (sem reserva e sem rastro)."
            : "Sem sessão de jogo: teste direto no motor (sem reserva e sem rastro).";
        var model = string.IsNullOrWhiteSpace(profile.Model) ? null : profile.Model;
        var modelLabel = model ?? _ai.Status.DefaultModel ?? "padrão do motor";
        var parameters = new LlmParams
        {
            MaxTokens = profile.MaxTokens,
            Temperature = profile.Temperature,
            Think = profile.Think,
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (profile.Timeout > TimeSpan.Zero)
        {
            timeout.CancelAfter(profile.Timeout);
        }

        var watch = Stopwatch.StartNew();
        try
        {
            var motor = AiMotors.Get(settings.Address);
            var reply = await motor.SendAsync(prompt, system: profile.SystemPrompt, parameters: parameters, model: model, ct: timeout.Token);
            return new AiTestResultDto(reply.Text, profile.Name, modelLabel, watch.ElapsedMilliseconds, "ok", null, null, note);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            return new AiTestResultDto(
                null, profile.Name, modelLabel, watch.ElapsedMilliseconds, "timeout",
                $"O motor não respondeu em {profile.Timeout.TotalSeconds:0} s (timeout do perfil).", null, note);
        }
        catch (LlmUnavailableException)
        {
            return new AiTestResultDto(
                null, profile.Name, modelLabel, watch.ElapsedMilliseconds, "unavailable",
                "O motor-llm está fechado. Abra-o (\"Abrir motor-llm\") e tente de novo.", null, note);
        }
        catch (LlmOnlineConsentRequiredException)
        {
            return new AiTestResultDto(
                null, profile.Name, modelLabel, watch.ElapsedMilliseconds, "error",
                "A IA não respondeu: " + AiOnlineConsentRequiredException.Describe(profile.Name, model ?? string.Empty) + ".",
                null, note, ConsentRequired: true);
        }
        catch (LlmException ex)
        {
            var reason = ex.Code == MotorLlm.Protocolo.V1.CodigoErro.ProvedorOnline && ex.Reason.Length > 0 ? $" ({ex.Reason})" : string.Empty;
            return new AiTestResultDto(null, profile.Name, modelLabel, watch.ElapsedMilliseconds, "error", ex.Message + reason, null, note);
        }
    }

    private static string OutcomeOf(AiException ex) => ex switch
    {
        AiUnavailableException => "unavailable",
        AiTimeoutException => "timeout",
        AiRateLimitedException => "rateLimited",
        _ => "error",
    };

    /// <summary>Log da camada de IA → Console (categoria <c>ia</c>).</summary>
    private sealed class ConsoleAiLog(ConsoleSink console) : IAiLog
    {
        public void Debug(string m) => console.Debug("ia", m);

        public void Info(string m) => console.Info("ia", m);

        public void Warning(string m) => console.Warn("ia", m);

        public void Error(string m, Exception? ex = null) =>
            console.Error("ia", ex is null ? m : $"{m}: {JsonRpcHost.Describe(ex)}");
    }

    // ------------------------------------------------------------------ rastro

    /// <summary>Últimas chamadas (mais antigas primeiro).</summary>
    public IReadOnlyList<AiCallDto> GetTrace(int? max)
    {
        var count = Math.Clamp(max ?? DefaultTraceCount, 1, MaxTraceCount);
        return AiTrace.Recent(count).Select(ToCallDto).OrderBy(c => c.Id).ToList();
    }

    public void ClearTrace() => AiTrace.Clear();

    internal static AiCallDto ToCallDto(AiCallRecord r) => new(
        r.Id,
        r.Time.ToUnixTimeMilliseconds(),
        r.Source ?? string.Empty,
        r.SessionId ?? string.Empty,
        r.Profile ?? string.Empty,
        r.Model ?? string.Empty,
        r.Kind ?? string.Empty,
        r.System ?? string.Empty,
        r.Context ?? string.Empty,
        r.Prompt ?? string.Empty,
        r.ImageCount,
        ToDataUrl(r.Image),
        r.Response,
        r.Thinking,
        (r.ToolCalls ?? []).Select(t => new AiToolCallDto(
            t.Name,
            t.ArgumentsJson,
            t.Result,
            t.Executed,
            (long)t.Elapsed.TotalMilliseconds,
            t.Error)).ToList(),
        r.Metrics?.PromptTokens,
        r.Metrics?.GeneratedTokens,
        r.Metrics is null ? null : (long)Math.Round(r.Metrics.TimeToFirstTokenMs),
        (long)r.Elapsed.TotalMilliseconds,
        r.Outcome ?? string.Empty,
        r.Error,
        r.Tag,
        r.Provider,
        r.CostUsd);

    /// <summary>Imagem → <c>data:</c> URL (JPEG; PNG se for PNG). Nula/vazia → nulo.</summary>
    internal static string? ToDataUrl(byte[]? image)
    {
        if (image is null || image.Length == 0)
        {
            return null;
        }

        var png = image.Length > 4 && image[0] == 0x89 && image[1] == 0x50 && image[2] == 0x4E && image[3] == 0x47;
        return (png ? "data:image/png;base64," : "data:image/jpeg;base64,") + Convert.ToBase64String(image);
    }

    // ------------------------------------------------------------------ cérebros

    /// <summary>Cérebros do projeto em execução (F5; sem ela, o projeto ativo). Nada rodando = lista vazia.</summary>
    public IReadOnlyList<BrainInfoDto> ListBrains()
    {
        var host = CurrentHost();
        return host is null ? [] : ListBrains(host);
    }

    /// <summary>Iniciar/parar/acordar/"só registrar" um cérebro. Devolve a lista atualizada.</summary>
    public IReadOnlyList<BrainInfoDto> ControlBrain(string name, string action)
    {
        var host = CurrentHost()
            ?? throw new StudioException("Nenhum projeto em execução: execute (F5) ou rode o projeto ativo para controlar os cérebros.");
        name = (name ?? string.Empty).Trim();
        action = (action ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new StudioException("Informe o cérebro.");
        }

        if (action is not ("start" or "stop" or "wake" or "dryRunOn" or "dryRunOff"))
        {
            throw new StudioException($"Ação desconhecida: {action}. Use start, stop, wake, dryRunOn ou dryRunOff.");
        }

        try
        {
            host.ControlBrain(name, action);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            throw new StudioException(ex.Message);
        }

        return ListBrains(host);
    }

    private ProjectHost? CurrentHost() => _run.Host ?? _runtime.AgentHost;

    private static IReadOnlyList<BrainInfoDto> ListBrains(ProjectHost host)
    {
        var root = host.Project.Directory;
        return host.ListBrains()
            .Select(b => new BrainInfoDto(
                b.Name,
                b.TypeName,
                FullPath(root, b.File),
                b.Profile,
                b.EveryMs,
                (b.WakeOn ?? []).ToList(),
                b.Running,
                b.DryRun,
                b.Cycles,
                b.LastCycleAt?.ToUnixTimeMilliseconds(),
                b.LastOutcome,
                b.LastDecision,
                b.Description))
            .OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? FullPath(string root, string? file)
    {
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        try
        {
            return Path.IsPathRooted(file) ? Path.GetFullPath(file) : Path.GetFullPath(Path.Combine(root, file));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return file;
        }
    }

    private void RehookBrains() => HookBrains(CurrentHost());

    /// <summary>Assina <c>BrainCycleCompleted</c> do host em execução (e sai do anterior).</summary>
    private void HookBrains(ProjectHost? host)
    {
        ProjectHost? previous;
        lock (_brainLock)
        {
            if (_disposed && host is not null)
            {
                host = null;
            }

            previous = _brainHost;
            if (ReferenceEquals(previous, host))
            {
                return;
            }

            _brainHost = host;
        }

        if (previous is not null)
        {
            previous.BrainCycleCompleted -= OnBrainCycle;
        }

        if (host is not null)
        {
            host.BrainCycleCompleted += OnBrainCycle;
        }
    }

    private void OnBrainCycle(object? sender, BrainCycleInfo c)
    {
        try
        {
            _rpc.Notify("run/brainCycle", new BrainCycleDto(
                c.Brain,
                c.Number,
                c.TriggerKind,
                c.EventType,
                c.Outcome,
                c.Decision,
                (long)c.ThinkTime.TotalMilliseconds,
                (long)c.ActTime.TotalMilliseconds,
                c.Error,
                c.TraceId,
                DateTimeOffset.Now.ToUnixTimeMilliseconds()));
        }
        catch (Exception ex)
        {
            StudioDiagnostics.Write("run/brainCycle", ex);
        }
    }
}
