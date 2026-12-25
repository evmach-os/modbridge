using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using ModBridge.Llm;
using ModBridge.Memory;
using ModBridge.Sdk;
using CodigoErro = MotorLlm.Protocolo.V1.CodigoErro;
using ImageFormat = ModBridge.Protocol.V1.ImageFormat;

namespace ModBridge.Ai;

public sealed partial class AiRequest
{
    private const string BrainSourcePrefix = "cérebro:";

    /// <summary>
    /// Teto mínimo de uma resposta em JSON quando o pedido não diz o dele. O do perfil costuma ser o de uma fala curta
    /// (160) e cortaria o JSON no meio. É só um teto: a resposta curta continua curta.
    /// </summary>
    internal const int MinJsonTokens = 1500;

    // ─── envio ────────────────────────────────────────────────────────────────────────────────

    /// <summary>Resolve o perfil, confere o limite, prepara o conteúdo e envia (com reserva).</summary>
    private async Task<(AiResult Result, T? Value)> ExecuteAsync<T>(CallMode mode, string? profileName, string? routeLabel, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var hasTools = _tools is not null || _gameTools is not null;
        var useTools = mode == CallMode.Text && hasTools;
        var kind = mode == CallMode.Json ? "decide" : useTools ? "tools" : "ask";
        if (mode == CallMode.Json && hasTools)
        {
            Env.Log.Debug("IA: a decisão tipada não usa ferramentas; elas foram ignoradas neste pedido.");
        }

        var (primary, prepared) = await StartAsync(profileName ?? _profile, kind, started, acquire: true, ct).ConfigureAwait(false);
        var spec = new CallSpec
        {
            Mode = mode,
            Primary = primary,
            Kind = kind,
            Started = started,
            RouteLabel = routeLabel,
            UseTools = useTools,
        };
        return await RunAsync<T>(prepared, spec, ct).ConfigureAwait(false);
    }

    /// <summary>Perfil + limite + preparo; falha aqui também vai para o rastro.</summary>
    private async Task<(AiProfile Profile, Prepared Prepared)> StartAsync(string? profileName, string kind, long started, bool acquire, CancellationToken ct)
    {
        AiProfile? profile = null;
        try
        {
            profile = Env.Settings.Resolve(profileName);
            if (acquire && !Env.TryAcquireCall(profile))
            {
                throw new AiRateLimitedException(
                    $"O perfil \"{profile.Name}\" passou do limite de {profile.MaxCallsPerMinute} chamadas por minuto.",
                    profile.Name);
            }

            var prepared = await PrepareAsync(profile, preview: false, ct).ConfigureAwait(false);
            return (profile, prepared);
        }
        catch (AiException e) when (!e.Traced)
        {
            Record(kind, profile?.Name ?? profileName ?? Env.Settings.DefaultProfile, profile?.Model ?? "",
                profile is null ? "" : ComposeSystem(profile), null, e.Outcome, null, null, [], null, e.Message, started);
            e.MarkTraced();
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Record(kind, profile?.Name ?? profileName ?? Env.Settings.DefaultProfile, profile?.Model ?? "",
                profile is null ? "" : ComposeSystem(profile), null, "cancelled", null, null, [], null, "cancelado", started);
            throw;
        }
    }

    /// <summary>
    /// Envia o conteúdo já preparado: confere o modelo de cada perfil da cadeia (reserva), chama o motor com prazo,
    /// traduz os erros para <see cref="AiException"/> e registra no rastro (sucesso ou falha).
    /// </summary>
    private async Task<(AiResult Result, T? Value)> RunAsync<T>(Prepared prepared, CallSpec spec, CancellationToken ct)
    {
        var env = Env;
        var primary = spec.Primary;
        var timeout = _timeout ?? primary.Timeout;
        using var timeoutCts = new CancellationTokenSource();
        if (HasLimit(timeout))
        {
            timeoutCts.CancelAfter(timeout);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var token = linked.Token;
        var current = primary;
        var system = spec.SystemOverride ?? ComposeSystem(primary);
        var model = primary.Model;
        var failures = new List<string>();
        try
        {
            if (spec.UseTools && _tools is not null && _gameTools is not null)
            {
                throw new AiException("Use WithTools ou WithGameTools no mesmo pedido, não os dois.", "error", primary.Name);
            }

            var schema = spec.Mode == CallMode.Json ? spec.Schema ?? AiJson.SchemaFor(typeof(T)) : "";
            var needs = new Needs(prepared.Images.Count > 0, spec.UseTools, spec.Mode == CallMode.Json, prepared.Audio.Count > 0);
            IReadOnlyList<AiProfile> chain = spec.AllowFallback ? BuildChain(env.Settings, primary) : new[] { primary };
            var motor = env.Motor;
            var models = await env.GetModelsForCheckAsync(motor, token).ConfigureAwait(false);
            LlmException? lastMotorError = null;
            foreach (var profile in chain)
            {
                current = profile;
                system = spec.SystemOverride ?? ComposeSystem(profile);
                model = ModelNameFor(profile, models);
                if (CheckModel(models, profile, needs) is { } reason)
                {
                    failures.Add($"{profile.Name}: {reason}");
                    env.Log.Debug($"IA: perfil \"{profile.Name}\" pulado ({reason}).");
                    continue;
                }

                var records = new List<AiToolCallRecord>();
                try
                {
                    var outcome = await CallMotorAsync<T>(motor, profile, prepared, spec, schema, system, records, token).ConfigureAwait(false);
                    var fellBack = !string.Equals(profile.Name, primary.Name, StringComparison.Ordinal);
                    var toolCalls = Snapshot(records);
                    if (fellBack)
                    {
                        env.Log.Info($"IA: o perfil \"{primary.Name}\" não serviu ({string.Join("; ", failures)}); respondeu \"{profile.Name}\".");
                    }

                    // Chamada escrita como texto que não deu para ler: não vira fala, mas aparece no rastro.
                    var traced = outcome.Text.Length == 0 && !string.IsNullOrWhiteSpace(outcome.Unrecognized)
                        ? "(chamada não reconhecida) " + outcome.Unrecognized
                        : outcome.Text;
                    var traceId = Record(spec.Kind, profile.Name, model, system, prepared, fellBack ? "fallback" : "ok",
                        traced, NullIfEmpty(outcome.Thinking), toolCalls, outcome.Metrics, null, spec.Started);
                    var result = new AiResult(
                        outcome.Text,
                        outcome.Thinking,
                        profile.Name,
                        model,
                        outcome.FinishReason,
                        toolCalls,
                        outcome.Metrics,
                        Stopwatch.GetElapsedTime(spec.Started),
                        fellBack ? "fallback" : "ok",
                        fellBack ? primary.Name : null,
                        spec.RouteLabel,
                        prepared.ContextText,
                        traceId);
                    return (result, outcome.Value);
                }
                catch (LlmException e) when (e is not LlmUnavailableException && IsFallbackCode(e.Code))
                {
                    failures.Add(DescribeFailure(profile, model, e));
                    lastMotorError = e;
                    env.InvalidateModels();
                    env.Log.Debug($"IA: perfil \"{profile.Name}\" falhou ({e.Message}); tentando a reserva.");
                }
            }

            current = primary;
            system = spec.SystemOverride ?? ComposeSystem(primary);
            model = ModelNameFor(primary, models);
            throw Exhausted(primary, failures, lastMotorError);
        }
        catch (Exception e)
        {
            var failure = Translate(e, current, ct, timeoutCts, timeout, out var outcome);
            if (failure is not AiException { Traced: true })
            {
                Record(spec.Kind, current.Name, model, system, prepared, outcome, null, null, [], null, failure.Message, spec.Started);
                if (failure is AiException ai)
                {
                    ai.MarkTraced();
                }
            }

            if (ReferenceEquals(failure, e))
            {
                ExceptionDispatchInfo.Throw(e);
            }

            throw failure;
        }
    }

    /// <summary>Uma chamada ao motor com um perfil (avulsa ou na conversa; texto, JSON ou ferramentas).</summary>
    private async Task<CallOutcome<T>> CallMotorAsync<T>(
        MotorLlmClient motor,
        AiProfile profile,
        Prepared prepared,
        CallSpec spec,
        string schema,
        string system,
        List<AiToolCallRecord> records,
        CancellationToken ct)
    {
        var conversation = spec.UseConversation ? _conversation : null;
        var parameters = spec.ParamsOverride ?? ComposeParams(profile, inConversation: conversation is not null);
        if (spec.Mode == CallMode.Json && spec.ParamsOverride is null && _maxTokens is null && _params?.MaxTokens is null
            && parameters.MaxTokens is > 0 and < MinJsonTokens)
        {
            parameters = parameters with { MaxTokens = MinJsonTokens };
        }

        var images = BuildImages(prepared, profile);
        IReadOnlyList<LlmAudio>? audio = prepared.Audio.Count > 0 ? prepared.Audio : null;
        var model = string.IsNullOrWhiteSpace(profile.Model) ? null : profile.Model.Trim();
        var toolbox = spec.UseTools ? BuildToolbox(records) : null;
        if (audio is not null && toolbox is not null)
        {
            throw new AiNotSupportedException("Áudio junto com ferramentas ainda não é aceito pelo motor-llm.", profile.Name);
        }

        if (conversation is null)
        {
            if (toolbox is not null)
            {
                var withTools = await motor.AskWithToolsAsync(
                        prepared.UserText, toolbox, system: system, parameters: parameters, images: images, model: model, ct: ct)
                    .ConfigureAwait(false);
                return FromReply<T>(withTools, default);
            }

            var reply = await motor.SendAsync(
                    prepared.UserText, system: system, parameters: parameters, images: images, jsonSchema: schema, model: model, audio: audio, ct: ct)
                .ConfigureAwait(false);
            return FromReply(reply, spec.Mode == CallMode.Json ? ReadJson<T>(reply) : default);
        }

        var primaryProfile = string.Equals(profile.Name, spec.Primary.Name, StringComparison.Ordinal);
        var sessionName = Env.ConversationSessionName(conversation, primaryProfile ? null : profile.Name);
        // Compactação: o resumo das trocas que já saíram da sessão entra no system da sessão nova (ver TrimConversationAsync).
        var journal = Env.Journal(conversation);
        await journal.WaitAsync(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        var sessionSystem = journal.Summary is { Length: > 0 } summary
            ? system + "\n\n[Resumo da conversa até agora]\n" + summary
            : system;
        for (var attempt = 0; ; attempt++)
        {
            var session = motor.Session(sessionName, sessionSystem, defaults: null, model: model);
            try
            {
                if (toolbox is not null)
                {
                    var withTools = await session.AskWithToolsAsync(prepared.UserText, toolbox, parameters: parameters, images: images, ct: ct)
                        .ConfigureAwait(false);
                    journal.Add(prepared.Prompt, AnswerForJournal(withTools));
                    await TrimConversationAsync(session, withTools, profile, conversation).ConfigureAwait(false);
                    return FromReply<T>(withTools, default);
                }

                if (spec.Mode == CallMode.Json)
                {
                    // o esquema vai nos parâmetros do pedido (vale na sessão, com imagem e áudio)
                    var json = await session.SendAsync(
                            prepared.UserText, parameters: parameters with { JsonSchema = schema }, images: images, audio: audio, ct: ct)
                        .ConfigureAwait(false);
                    journal.Add(prepared.Prompt, json.Text);
                    await TrimConversationAsync(session, json, profile, conversation).ConfigureAwait(false);
                    return FromReply(json, ReadJson<T>(json));
                }

                var reply = await session.SendAsync(prepared.UserText, parameters: parameters, images: images, audio: audio, ct: ct)
                    .ConfigureAwait(false);
                journal.Add(prepared.Prompt, reply.Text);
                await TrimConversationAsync(session, reply, profile, conversation).ConfigureAwait(false);
                return FromReply<T>(reply, default);
            }
            catch (LlmException e) when (e.Code == CodigoErro.ContextoExcedido && attempt == 0)
            {
                Env.Log.Info($"IA: a conversa \"{conversation}\" passou do contexto do modelo; recomeçando só com a mensagem atual.");
                journal.StartCompaction(Env, conversation, profile.Name, _memories.Count > 0 ? _memories[0].Memory : null);
                await session.CloseAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Lê o JSON da resposta; se ela foi cortada pelo teto de tokens, o erro diz isso (e não só "JSON inválido").</summary>
    private static T ReadJson<T>(LlmReply reply)
    {
        try
        {
            return AiJson.Deserialize<T>(reply.Text);
        }
        catch (JsonException e) when (reply.Truncated)
        {
            throw new JsonException(
                $"cortada no limite de {reply.Metrics.GeneratedTokens} tokens (aumente o maxTokens do perfil ou do pedido). {e.Message}", e);
        }
    }

    /// <summary>
    /// Conversa passou de <see cref="AiProfile.ConversationTokens"/>: fecha a sessão no motor, e o próximo pedido
    /// recomeça do system (a resposta atual já saiu). Nunca lança.
    /// </summary>
    private async Task TrimConversationAsync(LlmSession session, LlmReply reply, AiProfile profile, string conversation)
    {
        var used = reply.Metrics.PromptTokens + reply.Metrics.GeneratedTokens;
        if (profile.ConversationTokens <= 0 || used < profile.ConversationTokens)
        {
            return;
        }

        Env.Log.Info($"IA: a conversa \"{conversation}\" chegou a {used} tokens (teto {profile.ConversationTokens}); compactando — a próxima mensagem recomeça do system com o resumo.");
        Env.Journal(conversation).StartCompaction(Env, conversation, profile.Name, _memories.Count > 0 ? _memories[0].Memory : null);
        try
        {
            await session.CloseAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // fechar é higiene: se falhar, o motor ainda expira a sessão sozinho
        }
    }

    // ─── streaming ────────────────────────────────────────────────────────────────────────────

    private async IAsyncEnumerable<LlmDelta> StreamCoreAsync([EnumeratorCancellation] CancellationToken ct)
    {
        const string kind = "stream";
        var started = Stopwatch.GetTimestamp();
        var (primary, prepared) = await StartAsync(_profile, kind, started, acquire: true, ct).ConfigureAwait(false);
        var env = Env;
        var timeout = _timeout ?? primary.Timeout;
        using var timeoutCts = new CancellationTokenSource();
        if (HasLimit(timeout))
        {
            timeoutCts.CancelAfter(timeout);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var token = linked.Token;
        var current = primary;
        var system = ComposeSystem(primary);
        var model = primary.Model;
        var failures = new List<string>();
        LlmException? lastMotorError = null;

        Exception Fail(Exception error)
        {
            var failure = Translate(error, current, ct, timeoutCts, timeout, out var outcome);
            if (failure is AiException { Traced: true })
            {
                return failure;
            }

            Record(kind, current.Name, model, system, prepared, outcome, null, null, [], null, failure.Message, started);
            if (failure is AiException ai)
            {
                ai.MarkTraced();
            }

            return failure;
        }

        var (motor, models, setupError) = await OpenMotorAsync(token).ConfigureAwait(false);
        if (setupError is null && (_tools is not null || _gameTools is not null))
        {
            setupError = new AiNotSupportedException("StreamAsync não usa ferramentas: use SendAsync.", primary.Name);
        }

        if (setupError is not null || motor is null)
        {
            ExceptionDispatchInfo.Throw(Fail(setupError ?? new AiException("O motor-llm não está disponível.", "unavailable", primary.Name)));
            yield break;
        }

        var needs = new Needs(prepared.Images.Count > 0, false, false, prepared.Audio.Count > 0);
        var chain = BuildChain(env.Settings, primary);
        var contextRetried = false;
        for (var i = 0; i < chain.Count; i++)
        {
            var profile = chain[i];
            current = profile;
            system = ComposeSystem(profile);
            model = ModelNameFor(profile, models);
            if (CheckModel(models, profile, needs) is { } reason)
            {
                failures.Add($"{profile.Name}: {reason}");
                continue;
            }

            var images = BuildImages(prepared, profile);
            var parameters = ComposeParams(profile, inConversation: _conversation is not null);
            var modelArg = string.IsNullOrWhiteSpace(profile.Model) ? null : profile.Model.Trim();
            LlmSession? session = null;
            IAsyncEnumerable<LlmDelta> stream;
            if (_conversation is null)
            {
                stream = motor.StreamAsync(
                    prepared.UserText,
                    system: system,
                    parameters: parameters,
                    images: images,
                    jsonSchema: "",
                    model: modelArg,
                    audio: prepared.Audio.Count > 0 ? prepared.Audio : null,
                    ct: token);
            }
            else
            {
                var primaryProfile = string.Equals(profile.Name, primary.Name, StringComparison.Ordinal);
                session = motor.Session(env.ConversationSessionName(_conversation, primaryProfile ? null : profile.Name), system, defaults: null, model: modelArg);
                stream = session.StreamAsync(
                    prepared.UserText,
                    parameters: parameters,
                    images: images,
                    audio: prepared.Audio.Count > 0 ? prepared.Audio : null,
                    ct: token);
            }

            var enumerator = stream.GetAsyncEnumerator(token);
            var any = false;
            var finished = false;
            var tryNext = false;
            var retryContext = false;
            try
            {
                while (true)
                {
                    var (has, error) = await TryMoveAsync(enumerator).ConfigureAwait(false);
                    if (error is not null)
                    {
                        if (!any && error is LlmException le && le is not LlmUnavailableException)
                        {
                            if (le.Code == CodigoErro.ContextoExcedido && session is not null && !contextRetried)
                            {
                                contextRetried = true;
                                retryContext = true;
                                break;
                            }

                            if (IsFallbackCode(le.Code))
                            {
                                failures.Add(DescribeFailure(profile, model, le));
                                lastMotorError = le;
                                env.InvalidateModels();
                                tryNext = true;
                                break;
                            }
                        }

                        finished = true;
                        ExceptionDispatchInfo.Throw(Fail(error));
                    }

                    if (!has)
                    {
                        finished = true;
                        ExceptionDispatchInfo.Throw(Fail(new AiException("O motor-llm encerrou a resposta sem terminar.", "error", profile.Name)));
                    }

                    var delta = enumerator.Current;
                    if (delta.Final is { } final)
                    {
                        finished = true;
                        var fellBack = !string.Equals(profile.Name, primary.Name, StringComparison.Ordinal);
                        if (fellBack)
                        {
                            env.Log.Info($"IA: o perfil \"{primary.Name}\" não serviu ({string.Join("; ", failures)}); respondeu \"{profile.Name}\".");
                        }

                        Record(kind, profile.Name, model, system, prepared, fellBack ? "fallback" : "ok",
                            final.Text, NullIfEmpty(final.Thinking), [], final.Metrics, null, started);
                        yield return delta;
                        yield break;
                    }

                    any = true;
                    yield return delta;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
                if (!finished && !tryNext && !retryContext)
                {
                    // quem lia parou antes do fim (break ou cancelamento)
                    Record(kind, profile.Name, model, system, prepared, "cancelled", null, null, [], null, "a leitura parou antes do fim", started);
                }
            }

            if (retryContext && session is not null)
            {
                env.Log.Info($"IA: a conversa \"{_conversation}\" passou do contexto do modelo; recomeçando só com a mensagem atual.");
                await session.CloseAsync(token).ConfigureAwait(false);
                i--;
            }
        }

        current = primary;
        system = ComposeSystem(primary);
        model = ModelNameFor(primary, models);
        ExceptionDispatchInfo.Throw(Fail(Exhausted(primary, failures, lastMotorError)));
    }

    private async Task<(MotorLlmClient? Motor, IReadOnlyList<LlmModel>? Models, Exception? Error)> OpenMotorAsync(CancellationToken ct)
    {
        try
        {
            var motor = Env.Motor;
            var models = await Env.GetModelsForCheckAsync(motor, ct).ConfigureAwait(false);
            return (motor, models, null);
        }
        catch (Exception e)
        {
            return (null, null, e);
        }
    }

    private static async Task<(bool Has, Exception? Error)> TryMoveAsync(IAsyncEnumerator<LlmDelta> enumerator)
    {
        try
        {
            return (await enumerator.MoveNextAsync().ConfigureAwait(false), null);
        }
        catch (Exception e)
        {
            return (false, e);
        }
    }

    // ─── preparo ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Monta o conteúdo do pedido uma vez: contexto do jogo, memórias dos personagens, blocos com rótulo, print (regra:
    /// sem captura, segue sem imagem com o bloco <c>[Tela]</c> com o motivo), imagens, áudio e o texto final.
    /// </summary>
    private async Task<Prepared> PrepareAsync(AiProfile profile, bool preview, CancellationToken ct)
    {
        if (_deferred is not null)
        {
            throw _deferred;
        }

        var env = Env;
        var prompt = PromptText;
        var blocks = new List<string>();
        var gameContext = "";
        if (_wantsContext)
        {
            var options = new GameContextOptions();
            try
            {
                foreach (var configure in _contextConfigure)
                {
                    configure(options);
                }
            }
            catch (Exception e)
            {
                throw new AiException($"Erro ao configurar o contexto do jogo: {e.Message}", "error", profile.Name, e);
            }

            if (options.MaxTokens <= 0)
            {
                options.MaxTokens = profile.ContextTokens;
            }

            gameContext = await GameContextBuilder.BuildAsync(env.Session, env.Memory, _contextParts, options, env.Log, ct).ConfigureAwait(false);
            if (gameContext.Length > 0)
            {
                blocks.Add("[Contexto do jogo]\n" + gameContext);
            }
        }

        foreach (var (memory, about) in _memories)
        {
            var remembered = DescribeMemory(memory, about, prompt, profile);
            if (remembered.Length > 0)
            {
                blocks.Add($"[Memória de {CleanLabel(memory.Name, "personagem")}]\n{remembered}");
            }
        }

        foreach (var (label, text) in _blocks)
        {
            blocks.Add($"[{label}]\n{text}");
        }

        var images = new List<PreparedImage>();
        byte[]? firstImage = null;
        if (_screen)
        {
            if (preview)
            {
                blocks.Add("[Tela]\n(print será anexado)");
            }
            else
            {
                var (bytes, reason) = await CaptureScreenAsync(ct).ConfigureAwait(false);
                if (bytes is not null)
                {
                    images.Add(new PreparedImage(null, bytes, _screenTokens));
                    firstImage = bytes;
                    blocks.Add("[Tela]\nprint da tela do jogo em anexo.");
                }
                else if (_screenRequired)
                {
                    throw new AiScreenUnavailableException(reason ?? "motivo desconhecido");
                }
                else
                {
                    blocks.Add("[Tela]\nindisponível: " + reason);
                    env.WarnThrottled(Source, "tela", $"IA: print da tela indisponível ({reason}); o pedido segue sem imagem.");
                }
            }
        }

        var audio = new List<LlmAudio>();
        if (!preview)
        {
            foreach (var image in _images)
            {
                if (image.Image is not null)
                {
                    images.Add(new PreparedImage(image.Image, null, 0));
                    continue;
                }

                var bytes = image.Bytes ?? await ReadFileAsync(image.Path!, "a imagem", profile.Name, ct).ConfigureAwait(false);
                images.Add(new PreparedImage(null, bytes, image.Tokens));
                firstImage ??= bytes;
            }

            foreach (var clip in _audio)
            {
                var wav = clip.Wav
                          ?? (string.IsNullOrWhiteSpace(clip.Path)
                              ? throw new AiException("O clipe de áudio não tem dados nem arquivo.", "error", profile.Name)
                              : await ReadFileAsync(clip.Path, "o áudio", profile.Name, ct).ConfigureAwait(false));
                audio.Add(LlmAudio.FromWav(wav));
            }
        }

        if (prompt.Length == 0 && blocks.Count == 0 && _images.Count == 0 && _audio.Count == 0 && !_screen)
        {
            throw new AiException("O pedido de IA está vazio: use Prompt(\"...\").", "error", profile.Name);
        }

        var contextText = string.Join("\n\n", blocks);
        var userText = blocks.Count == 0
            ? prompt
            : prompt.Length == 0 ? contextText : contextText + "\n\n[Pedido]\n" + prompt;
        return new Prepared(
            gameContext,
            contextText,
            prompt,
            userText,
            images,
            audio,
            firstImage is { Length: > 0 and <= AiTrace.MaxImageBytes } ? firstImage : null);
    }

    /// <summary>Print JPEG (qualidade 80, até 1280 px) da janela do jogo da sessão; nulo + motivo se não deu.</summary>
    private async Task<(byte[]? Bytes, string Reason)> CaptureScreenAsync(CancellationToken ct)
    {
        var env = Env;
        var session = env.Session;
        if (!session.Capabilities.Has(CapabilityNames.MediaScreen))
        {
            return (null, "a sessão não tem media.screen");
        }

        try
        {
            var options = ScreenshotOptions.ForSession(session) with
            {
                Format = ImageFormat.Jpeg,
                JpegQuality = 80,
                MaxWidth = 1280,
                IncludeData = true,
                SaveFile = _screenSave,
            };
            var shot = await env.Client.Media.CaptureScreenshotAsync(options, ct).ConfigureAwait(false);
            return shot.HasData ? (shot.Data, "") : (null, "o print veio vazio");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return (null, e.Message);
        }
    }

    private static async Task<byte[]> ReadFileAsync(string path, string what, string profile, CancellationToken ct)
    {
        try
        {
            return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new AiException($"Não foi possível ler {what} \"{path}\": {e.Message}", "error", profile, e);
        }
    }

    /// <summary>Lembranças tentadas, em ordem, até a memória caber no teto do perfil (0 = só resumo, fatos e relação).</summary>
    private static readonly int[] MemoryEpisodeSteps = [8, 4, 2, 1, 0];

    /// <summary>
    /// O texto do bloco <c>[Memória de …]</c>: <see cref="CharacterMemory.Describe"/> com a relação com
    /// <paramref name="about"/> e as lembranças ligadas ao <paramref name="prompt"/>, dentro do
    /// <see cref="AiProfile.ContextTokens"/> (≈ 4 caracteres por token): menos lembranças e, no fim, corte. Quebras de
    /// linha viram <c>\n</c>, como no resto do texto. Erro da memória = bloco omitido (aviso no log, no máximo 1/min).
    /// </summary>
    private string DescribeMemory(CharacterMemory memory, string? about, string prompt, AiProfile profile)
    {
        var maxChars = profile.ContextTokens > 0 ? (long)profile.ContextTokens * 4 : long.MaxValue;
        var query = prompt.Length == 0 ? null : prompt;
        try
        {
            var text = "";
            foreach (var episodes in MemoryEpisodeSteps)
            {
                text = (memory.Describe(about, query, episodes) ?? "").ReplaceLineEndings("\n").Trim();
                if (text.Length <= maxChars)
                {
                    return text;
                }
            }

            Env.Log.Debug($"IA: a memória de {memory.Name} passou do teto de {profile.ContextTokens} tokens do perfil \"{profile.Name}\" e foi cortada.");
            return Shorten(text, maxChars);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Env.WarnThrottled(Source, "memória", $"IA: a memória de {memory.Name} ficou fora do pedido ({e.Message}).");
            return "";
        }
    }

    /// <summary>Corta em até <paramref name="maxChars"/> caracteres (numa quebra de linha, quando dá), terminando em "…".</summary>
    internal static string Shorten(string text, long maxChars)
    {
        if (text.Length <= maxChars)
        {
            return text;
        }

        var limit = (int)Math.Max(1, maxChars - 1);
        var cut = text.LastIndexOf('\n', limit - 1);
        var head = cut >= limit / 2 ? text[..cut] : text[..limit];
        return head.TrimEnd() + "…";
    }

    // ─── montagem ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// System do perfil (ou o de <see cref="WithSystem"/>) + cada <see cref="AppendSystem"/> + (com ferramentas)
    /// <see cref="ToolsHint"/> e a dica da memória (<see cref="GameToolset.MemoryHint"/>), separados por linha em branco.
    /// </summary>
    private string ComposeSystem(AiProfile profile)
    {
        var parts = new List<string>();
        var basis = _systemReplace ?? profile.SystemPrompt;
        if (!string.IsNullOrWhiteSpace(basis))
        {
            parts.Add(basis.Trim());
        }

        parts.AddRange(_systemAppend);
        if (_tools is not null || _gameTools is not null)
        {
            // Modelos pequenos às vezes escrevem a chamada como fala; a instrução curta reduz isso (e o cliente ainda
            // recupera a chamada escrita como texto — LlmToolbox.TryParseTextCall).
            parts.Add(ToolsHint);
            if (_gameTools?.MemoryHint() is { } memoryHint)
            {
                parts.Add(memoryHint);
            }
        }

        return string.Join("\n\n", parts);
    }

    /// <summary>Instrução acrescentada ao system quando o pedido tem ferramentas.</summary>
    internal const string ToolsHint =
        "Para agir no jogo, chame uma das ferramentas disponíveis. Para falar, responda só com a fala, " +
        "sem escrever nomes de ferramentas nem argumentos no texto.";

    /// <summary>Parâmetros: os do perfil, sobrepostos campo a campo por <see cref="Params"/> e pelos atalhos.</summary>
    private LlmParams ComposeParams(AiProfile profile, bool inConversation)
    {
        var p = new LlmParams
        {
            MaxTokens = profile.MaxTokens,
            Temperature = profile.Temperature,
            Think = profile.Think,
            Priority = profile.Priority != 0 ? profile.Priority : null,
        };
        if (_params is { } o)
        {
            p = p with
            {
                MaxTokens = o.MaxTokens ?? p.MaxTokens,
                Temperature = o.Temperature ?? p.Temperature,
                TopK = o.TopK ?? p.TopK,
                TopP = o.TopP ?? p.TopP,
                Seed = o.Seed ?? p.Seed,
                Think = o.Think ?? p.Think,
                Stop = o.Stop ?? p.Stop,
                Priority = o.Priority ?? p.Priority,
                Replace = o.Replace ?? p.Replace,
            };
        }

        if (_maxTokens is { } maxTokens)
        {
            p = p with { MaxTokens = maxTokens };
        }

        if (_temperature is { } temperature)
        {
            p = p with { Temperature = temperature };
        }

        if (_think is { } think)
        {
            p = p with { Think = think };
        }

        if (_priority is { } priority)
        {
            p = p with { Priority = priority };
        }

        if (_replace)
        {
            p = p with { Replace = true };
        }

        // "substituir" só existe numa sessão do motor
        return inConversation || p.Replace is null ? p : p with { Replace = null };
    }

    private static IReadOnlyList<LlmImage>? BuildImages(Prepared prepared, AiProfile profile)
    {
        if (prepared.Images.Count == 0)
        {
            return null;
        }

        var list = new List<LlmImage>(prepared.Images.Count);
        foreach (var image in prepared.Images)
        {
            list.Add(image.Image ?? LlmImage.FromEncoded(image.Bytes!, image.Tokens > 0 ? image.Tokens : Math.Max(0, profile.ImageTokens)));
        }

        return list;
    }

    private LlmToolbox? BuildToolbox(List<AiToolCallRecord> records)
    {
        if (_gameTools is not null)
        {
            return _gameTools.ToToolbox(r =>
            {
                lock (records)
                {
                    records.Add(r);
                }
            });
        }

        return _tools;
    }

    private static IReadOnlyList<AiToolCallRecord> Snapshot(List<AiToolCallRecord> records)
    {
        lock (records)
        {
            return records.ToList();
        }
    }

    /// <summary>O perfil e a reserva dele, na ordem (perfis desconhecidos na reserva viram aviso).</summary>
    private List<AiProfile> BuildChain(AiSettings settings, AiProfile primary)
    {
        var chain = new List<AiProfile> { primary };
        foreach (var name in primary.Fallback ?? [])
        {
            if (chain.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)))
            {
                continue;
            }

            try
            {
                chain.Add(settings.Resolve(name));
            }
            catch (AiException)
            {
                Env.WarnThrottled(Source, "reserva-desconhecida", $"IA: o perfil \"{primary.Name}\" tem na reserva \"{name}\", que não existe.");
            }
        }

        return chain;
    }

    /// <summary>O modelo do perfil serve para o pedido? Nulo = serve (ou não deu para saber).</summary>
    private static string? CheckModel(IReadOnlyList<LlmModel>? models, AiProfile profile, Needs needs)
    {
        if (models is null || models.Count == 0)
        {
            return null;
        }

        var named = !string.IsNullOrWhiteSpace(profile.Model);
        var model = named ? AiEnvironment.FindModel(models, profile.Model) : models.FirstOrDefault(m => m.IsDefault);
        if (model is null)
        {
            // Modelo online fora da lista: o motor só lista os online com o aceite (e os adicionados nele), mas atende
            // qualquer provedor:modelo. Quem decide é o motor: sem o aceite ele recusa (consentimento_online) e a reserva
            // entra; com o aceite, o pedido vai.
            if (named && AiMotors.IsOnlineModel(profile.Model))
            {
                return null;
            }

            return named ? $"o modelo \"{profile.Model.Trim()}\" não existe no motor-llm" : null;
        }

        if (model.State == "Erro")
        {
            return string.IsNullOrWhiteSpace(model.Error) ? $"o modelo {model.Name} está com erro" : $"o modelo {model.Name} está com erro ({model.Error})";
        }

        if (model.State == "Ausente")
        {
            return $"o modelo {model.Name} não foi baixado";
        }

        if (model.IsLoading)
        {
            // Carregar um modelo leva de segundos a mais de um minuto: esperar dentro do pedido só estoura o prazo (o
            // cérebro ficava 45 s calado). Falha na hora; a reserva do perfil (se houver) ou o Fallback do script responde.
            return $"o modelo {model.Name} ainda está carregando no motor-llm";
        }

        if (needs.Image && !model.Image)
        {
            return $"o modelo {model.Name} não aceita imagem";
        }

        if (needs.Tools && !model.Tools)
        {
            return $"o modelo {model.Name} não aceita ferramentas";
        }

        if (needs.Json && !model.Json)
        {
            return $"o modelo {model.Name} não responde JSON com esquema";
        }

        if (needs.Audio && !model.Audio)
        {
            return $"o modelo {model.Name} não aceita áudio";
        }

        return null;
    }

    private string ModelNameFor(AiProfile profile, IReadOnlyList<LlmModel>? models)
    {
        if (!string.IsNullOrWhiteSpace(profile.Model))
        {
            return AiEnvironment.FindModel(models, profile.Model)?.Name ?? profile.Model.Trim();
        }

        return models?.FirstOrDefault(m => m.IsDefault)?.Name ?? Env.CachedDefaultModel ?? "";
    }

    // ─── erros e rastro ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Erros do motor que passam à reserva (o mesmo pedido pode servir em outro modelo). Modelos online: sem o aceite
    /// (<c>ConsentimentoOnline</c>) e falha do provedor (<c>ProvedorOnline</c>: sem chave, chave inválida, cota, limite,
    /// fora do ar) também — a reserva local responde.
    /// </summary>
    private static bool IsFallbackCode(CodigoErro code) =>
        code is CodigoErro.ModeloInexistente or CodigoErro.ModeloIndisponivel or CodigoErro.SemMemoria or CodigoErro.SemSuporteAMidia
            or CodigoErro.ConsentimentoOnline or CodigoErro.ProvedorOnline;

    /// <summary>Uma falha do perfil na reserva, numa frase (a do aceite online é a do ModBridge, que diz o que fazer).</summary>
    private static string DescribeFailure(AiProfile profile, string model, LlmException e) => e switch
    {
        LlmOnlineConsentRequiredException => AiOnlineConsentRequiredException.Describe(profile.Name, model),
        { Code: CodigoErro.ProvedorOnline, Reason.Length: > 0 } => $"{profile.Name}: {e.Message} ({e.Reason})",
        _ => $"{profile.Name}: {e.Message}",
    };

    private static AiException Exhausted(AiProfile primary, List<string> failures, LlmException? lastMotorError)
    {
        var message = failures.Count == 0
            ? $"Nenhum perfil serviu para o pedido (perfil \"{primary.Name}\")."
            : $"Nenhum perfil serviu para o pedido: {string.Join("; ", failures)}.";
        if (lastMotorError is LlmOnlineConsentRequiredException)
        {
            return new AiOnlineConsentRequiredException(message, primary.Name, lastMotorError);
        }

        return lastMotorError is null || lastMotorError.Code == CodigoErro.SemSuporteAMidia
            ? new AiNotSupportedException(message, primary.Name, lastMotorError)
            : new AiException(message, "error", primary.Name, lastMotorError);
    }

    /// <summary>Erro qualquer → <see cref="AiException"/> (cancelamento de quem chamou passa direto).</summary>
    private static Exception Translate(
        Exception e,
        AiProfile profile,
        CancellationToken ct,
        CancellationTokenSource timeoutCts,
        TimeSpan timeout,
        out string outcome)
    {
        switch (e)
        {
            case AiException ai:
                outcome = ai.Outcome;
                return ai;
            case OperationCanceledException when ct.IsCancellationRequested:
                outcome = "cancelled";
                return e;
            case OperationCanceledException when timeoutCts.IsCancellationRequested:
                outcome = "timeout";
                return new AiTimeoutException(
                    $"A IA não respondeu em {FormatTime(timeout)} (perfil \"{profile.Name}\"); a geração foi cancelada no motor.",
                    profile.Name,
                    e);
            case LlmUnavailableException unavailable:
                outcome = "unavailable";
                return new AiUnavailableException(unavailable.Message, profile.Name, unavailable);
            case LlmOnlineConsentRequiredException consent:
                outcome = "error";
                return new AiOnlineConsentRequiredException(
                    "A IA não respondeu: " + AiOnlineConsentRequiredException.Describe(profile.Name, profile.Model) + ".",
                    profile.Name,
                    consent);
            case LlmException media when media.Code == CodigoErro.SemSuporteAMidia:
                outcome = "error";
                return new AiNotSupportedException(media.Message, profile.Name, media);
            case LlmException llm:
                outcome = "error";
                return new AiException(llm.Message, "error", profile.Name, llm);
            case JsonException json:
                outcome = "error";
                return new AiException($"A resposta da IA não veio no formato pedido: {json.Message}", "error", profile.Name, json);
            default:
                outcome = "error";
                return new AiException($"Erro inesperado na chamada de IA: {e.Message}", "error", profile.Name, e);
        }
    }

    /// <summary>Registra a chamada no rastro (se ligado); devolve o número dela (0 = rastro desligado).</summary>
    private long Record(
        string kind,
        string profile,
        string model,
        string system,
        Prepared? prepared,
        string outcome,
        string? response,
        string? thinking,
        IReadOnlyList<AiToolCallRecord> tools,
        LlmMetrics? metrics,
        string? error,
        long started)
    {
        var env = Env;
        if (!AiTrace.Enabled || !env.Settings.Trace)
        {
            return 0;
        }

        var id = AiTrace.NextId();
        AiTrace.Add(new AiCallRecord(
            id,
            DateTimeOffset.Now,
            Source,
            env.Session.Id,
            profile,
            model ?? "",
            TraceKind(kind),
            system,
            prepared?.ContextText ?? "",
            prepared?.Prompt ?? PromptText,
            prepared?.Images.Count ?? 0,
            prepared?.FirstImage,
            response,
            thinking,
            tools,
            metrics,
            Stopwatch.GetElapsedTime(started),
            outcome,
            error,
            _tag));
        return id;
    }

    private string TraceKind(string kind) =>
        Source.StartsWith(BrainSourcePrefix, StringComparison.Ordinal) && kind is "ask" or "decide" or "tools" ? "brain" : kind;

    /// <summary>A resposta para o diário da conversa: a fala e, se houve, as ferramentas usadas.</summary>
    private static string AnswerForJournal(LlmReply reply)
    {
        var tools = reply.ToolCalls.Count == 0 ? "" : " [usou: " + string.Join(", ", reply.ToolCalls.Select(c => c.Name).Distinct()) + "]";
        return (reply.Text ?? "").Trim() + tools;
    }

    private static CallOutcome<T> FromReply<T>(LlmReply reply, T? value) =>
        new(reply.Text ?? "", reply.Thinking ?? "", reply.FinishReason ?? "", reply.Metrics, value) { Unrecognized = reply.Unrecognized };

    private static bool HasLimit(TimeSpan timeout) =>
        timeout > TimeSpan.Zero && timeout != System.Threading.Timeout.InfiniteTimeSpan;

    private static string FormatTime(TimeSpan t) =>
        t.TotalSeconds >= 1
            ? t.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s"
            : t.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms";

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    // ─── tipos internos ───────────────────────────────────────────────────────────────────────

    /// <summary>O que o modelo precisa aceitar.</summary>
    private readonly record struct Needs(bool Image, bool Tools, bool Json, bool Audio);

    /// <summary>O conteúdo montado uma vez (vale para a reserva, a votação e o roteador).</summary>
    private sealed record Prepared(
        string GameContextText,
        string ContextText,
        string Prompt,
        string UserText,
        IReadOnlyList<PreparedImage> Images,
        IReadOnlyList<LlmAudio> Audio,
        byte[]? FirstImage);

    private sealed record PreparedImage(LlmImage? Image, byte[]? Bytes, int Tokens);

    private sealed record CallOutcome<T>(string Text, string Thinking, string FinishReason, LlmMetrics? Metrics, T? Value)
    {
        /// <summary>Texto com forma de chamada que não deu para executar (só para o rastro).</summary>
        public string? Unrecognized { get; init; }
    }

    /// <summary>Como enviar (modo, perfil, reserva, conversa, ferramentas, system/parâmetros/esquema próprios).</summary>
    private sealed class CallSpec
    {
        public required CallMode Mode { get; init; }

        public required AiProfile Primary { get; init; }

        public required string Kind { get; init; }

        public required long Started { get; init; }

        public string? RouteLabel { get; init; }

        public bool AllowFallback { get; init; } = true;

        public bool UseConversation { get; init; } = true;

        public bool UseTools { get; init; }

        public string? SystemOverride { get; init; }

        public LlmParams? ParamsOverride { get; init; }

        public string? Schema { get; init; }
    }
}
