// Nível 2 dos reflexos ("Escolher", APRENDIZADO-3-NIVEIS §9.2) sobre o motor-llm. Mora no ModBridge.Scripting (pasta Ai/,
// ao lado do ScriptAi, que monta o ambiente de IA dos scripts) e não no ModBridge.Ai: a interface IReflexChooser é do
// Scripting e o Scripting já referencia o Ai — o contrário seria um ciclo de projetos. A parte que depende do ambiente
// de IA (a sessão do cérebro) está no ModBridge.Ai (AiEnvironment.FindConversationSession).

using System.Diagnostics;
using System.Runtime.CompilerServices;
using ModBridge.Ai;
using ModBridge.Llm;
using CodigoErro = MotorLlm.Protocolo.V1.CodigoErro;

namespace ModBridge.Scripting;

/// <summary>
/// <see cref="IReflexChooser"/> sobre o motor-llm: o <see cref="MotorLlmClient"/> do ambiente de IA (o mesmo endereço,
/// perfis e sessões dos cérebros). Um por <see cref="AiEnvironment"/>: o runner obtém com
/// <c>ReflexChoosers.For(ctx.AiEnvironment)</c> — o mesmo caminho por onde os cérebros LLM recebem o ambiente; a fábrica
/// é registrada ao carregar o assembly (<see cref="MotorReflexChooserRegistration"/>). Mora no contexto padrão e não
/// guarda nada do script.
/// </summary>
/// <remarks>
/// <para>
/// <b>Modelo</b> (de <see cref="IsAvailable"/>, do pedido e da gestão): o informado; senão o do perfil de IA padrão do
/// projeto (<c>ai.profiles</c>); senão o padrão do motor (no <c>Escolher</c>, vazio = o da sessão, senão o padrão).
/// </para>
/// <para>
/// <b>Sessão</b> (<see cref="ReflexChoiceRequest.SessionId"/>): o nome do cérebro (<c>sessionOfBrain</c> do
/// <c>ChooseBuilder.Motor</c>) vira a sessão do motor da conversa dele (<see cref="AiEnvironment.FindConversationSession"/>,
/// <c>mb:&lt;sessão&gt;:&lt;cérebro&gt;</c>) se ela já conversou com o motor; senão vai vazio. Um id já resolvido
/// (<c>mb:…</c>) passa como está. Sessão que o motor não conhece mais (<c>SESSAO_INEXISTENTE</c>): a escolha é refeita
/// sem ela, no prazo que sobrou, e ela fica de fora por 30 s.
/// </para>
/// <para>
/// <b>Disponível</b> = a última lista de modelos (consultada em segundo plano a cada 5 s; <see cref="IsAvailable"/> nunca
/// bloqueia) tem o modelo com as capacidades <c>escolher</c> e <c>aprendizado</c>, fora de erro. Motor fechado no meio
/// → indisponível até a próxima consulta; erro do motor no <c>Escolher</c> → pausa de 10 s.
/// </para>
/// </remarks>
public sealed class MotorReflexChooser : IReflexChooser
{
    private static readonly TimeSpan ModelsFor = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PauseAfterError = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SkipMissingSessionFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);
    private static readonly IReadOnlyDictionary<string, double> NoProbabilities = new Dictionary<string, double>(StringComparer.Ordinal);

    private readonly AiEnvironment _env;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _missingSessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _warnedAt = new(StringComparer.Ordinal);
    private IReadOnlyList<LlmModel>? _models;
    private long _modelsAtTicks;
    private long _pausedUntilTicks;
    private int _refreshing;

    /// <summary>Cria o chooser do ambiente (prefira <c>ReflexChoosers.For</c>, que guarda um por ambiente).</summary>
    /// <param name="environment">O ambiente de IA do host de scripts.</param>
    public MotorReflexChooser(AiEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _env = environment;
    }

    /// <summary>A fábrica registrada em <c>ReflexChoosers</c> (nulo sem ambiente).</summary>
    /// <param name="environment">O ambiente de IA.</param>
    public static IReflexChooser? Create(AiEnvironment? environment) => environment is null ? null : new MotorReflexChooser(environment);

    // ─── disponibilidade ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Motor vivo e o modelo (<paramref name="model"/>, senão o do perfil padrão, senão o padrão do motor) com as
    /// capacidades <c>escolher</c> e <c>aprendizado</c>. Responde pela última consulta (nunca bloqueia; a primeira
    /// chamada devolve falso e dispara a consulta em segundo plano).
    /// </summary>
    /// <param name="model">O modelo do <c>ChooseBuilder.Motor</c>; nulo = o do perfil padrão do projeto.</param>
    public bool IsAvailable(string? model)
    {
        RefreshIfStale();
        return IsAvailableNow(model);
    }

    /// <summary>Como <see cref="IsAvailable"/>, mas consulta o motor agora (Studio, testes, aquecimento).</summary>
    /// <param name="model">O modelo; nulo = o do perfil padrão do projeto.</param>
    /// <param name="ct">Cancela a consulta.</param>
    public async Task<bool> IsAvailableAsync(string? model, CancellationToken ct = default)
    {
        await RefreshAsync(ct).ConfigureAwait(false);
        return IsAvailableNow(model);
    }

    /// <summary>
    /// A sessão do motor do cérebro <paramref name="brainOrSession"/> (a da conversa com esse nome), se ela já conversou
    /// com o motor neste ambiente; um id <c>mb:…</c> passa como está. Nulo = sem sessão (o <c>Escolher</c> vai sem).
    /// </summary>
    /// <param name="brainOrSession">O nome do cérebro (<c>sessionOfBrain</c>) ou um id de sessão já resolvido.</param>
    public string? SessionOfBrain(string? brainOrSession)
    {
        if (string.IsNullOrWhiteSpace(brainOrSession))
        {
            return null;
        }

        var value = brainOrSession.Trim();
        var session = value.StartsWith("mb:", StringComparison.Ordinal) ? value : _env.FindConversationSession(value);
        if (session is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (_missingSessions.TryGetValue(session, out var until))
            {
                if (DateTime.UtcNow < until)
                {
                    return null;
                }

                _missingSessions.Remove(session);
            }
        }

        return session;
    }

    // ─── escolher e resultado ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Pede o <c>Escolher</c> ao motor. Nulo = sem resposta útil (motor fechado, erro do motor, menos de 2 opções ou uma
    /// escolha fora da lista) — o reflexo segue só com o nível 1; o motivo vai para o log da IA (com freio). Prazo vencido
    /// (no motor ou aqui) = <see cref="ReflexChoice.Late"/> verdadeiro, sem decisão.
    /// </summary>
    /// <param name="request">O pedido (opções já filtradas).</param>
    /// <param name="ct">Cancela a espera (lança <see cref="OperationCanceledException"/>).</param>
    public async Task<ReflexChoice?> ChooseAsync(ReflexChoiceRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var options = (request.Options ?? [])
            .Where(o => o is not null && !string.IsNullOrWhiteSpace(o.Name))
            .Select(o => new LlmChoiceOption(o.Name.Trim(), o.Description ?? ""))
            .DistinctBy(o => o.Name, StringComparer.Ordinal)
            .ToList();
        if (options.Count < 2 || string.IsNullOrWhiteSpace(request.Task))
        {
            _env.Log.Debug($"IA: nível 2 não chamado para \"{request.Task}\" (menos de 2 opções válidas).");
            return null;
        }

        MotorLlmClient motor;
        try
        {
            motor = _env.Motor;
        }
        catch (Exception e)
        {
            Warn("endereco", $"IA: nível 2 sem motor ({e.Message}).");
            return null;
        }

        var started = Stopwatch.GetTimestamp();
        var hasDeadline = request.Deadline > TimeSpan.Zero && request.Deadline != Timeout.InfiniteTimeSpan;
        var model = MotorModelName(request.Model);
        var session = SessionOfBrain(request.SessionId);
        for (var attempt = 0; ; attempt++)
        {
            var deadline = request.Deadline;
            if (hasDeadline)
            {
                deadline -= Stopwatch.GetElapsedTime(started);
                if (deadline <= TimeSpan.Zero)
                {
                    return LateChoice(started);
                }
            }

            LlmChoice choice;
            try
            {
                choice = await motor.ChooseAsync(request.Task, request.Situation ?? "", options, ToLlm(request.Exploration), deadline,
                    model, session, request.Role, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (LlmUnavailableException e)
            {
                MarkUnavailable();
                Warn("indisponivel", $"IA: o nível 2 ficou sem o motor-llm ({e.Message}); só o nível 1 até ele voltar.");
                return null;
            }
            catch (LlmException e) when (e.Code == CodigoErro.SessaoInexistente && session is not null && attempt == 0)
            {
                // o motor não conhece mais a sessão do cérebro (reiniciou?): refaz sem ela, no prazo que sobrou
                SkipSession(session);
                _env.Log.Debug($"IA: nível 2 sem a sessão {session} ({e.Message}); escolhendo sem ela.");
                session = null;
                continue;
            }
            catch (LlmException e)
            {
                Pause();
                Warn("erro", $"IA: o Escolher do motor-llm falhou ({e.Message}); o nível 2 pausa por {PauseAfterError.TotalSeconds:0} s.");
                return null;
            }
            catch (ArgumentException e)
            {
                Warn("pedido", $"IA: pedido inválido para o nível 2 ({e.Message}).");
                return null;
            }

            if (!choice.Late && !options.Exists(o => string.Equals(o.Name, choice.Chosen, StringComparison.Ordinal)))
            {
                Warn("fora-da-lista", $"IA: o motor-llm escolheu \"{choice.Chosen}\", que não está entre as opções; escolha ignorada.");
                motor.ReportOutcome(choice.DecisionId, 0, final: true, executed: false, note: "opção fora da lista (ignorada)",
                    log: m => _env.Log.Debug("IA: " + m));
                return null;
            }

            return new ReflexChoice(choice.DecisionId, choice.Chosen, choice.Explored, choice.Probabilities, choice.LlmProbabilities,
                choice.Experiences, choice.QueueMs, choice.ComputeMs, choice.Late);
        }
    }

    /// <summary>
    /// Manda a recompensa da decisão (<c>Resultado</c>). Dispara e esquece: nunca lança; canal fora (motor fechado ou
    /// reiniciado) = descartado, com aviso no log da IA (com freio).
    /// </summary>
    /// <param name="decisionId">A decisão (<see cref="ReflexChoice.DecisionId"/>).</param>
    /// <param name="reward">Parcial (prévia) ou o total, no final.</param>
    /// <param name="final">Fecha a decisão (o motor aprende se executada).</param>
    /// <param name="executed">Falso = a escolha foi ignorada (atrasou, foi cancelada): não aprende.</param>
    /// <param name="parts">O porquê, em partes.</param>
    /// <param name="note">Nota livre.</param>
    public void Report(string decisionId, double reward, bool final, bool executed, IReadOnlyList<ReflexRewardPart> parts, string? note)
    {
        try
        {
            _env.Motor.ReportOutcome(decisionId, reward, final, executed, ToLlm(parts), note, m => Warn("resultado", "IA: " + m));
        }
        catch (Exception e)
        {
            Warn("resultado", $"IA: o resultado do nível 2 foi descartado ({e.Message}).");
        }
    }

    // ─── gestão da tarefa no motor ─────────────────────────────────────────────────────────────

    /// <summary>Manda as recompensas recalculadas e o motor reaprende a camada da tarefa (rpc <c>Reprocessar</c>).</summary>
    /// <param name="model">O modelo; nulo = o do perfil padrão do projeto (senão o padrão do motor).</param>
    /// <param name="task">A tarefa.</param>
    /// <param name="items">As recompensas novas por decisão.</param>
    /// <param name="ct">Cancela a chamada.</param>
    /// <exception cref="LlmUnavailableException">O motor está fechado.</exception>
    /// <exception cref="LlmException">Erro do motor (inclusive um motor sem o aprendizado).</exception>
    public async Task ReprocessAsync(string? model, string task, IReadOnlyList<ReflexReprocessItem> items, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        ArgumentNullException.ThrowIfNull(items);
        var rewards = items
            .Where(i => i is not null && !string.IsNullOrWhiteSpace(i.DecisionId))
            .Select(i => new LlmReprocessItem(i.DecisionId, i.Reward, ToLlm(i.Parts) ?? []))
            .ToList();
        await _env.Motor.ReprocessAsync(task, rewards, MotorModelName(model), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// O arquivo da tarefa no motor (rpc <c>ExportarTarefa</c>), para pontos de restauração. Nulo = nada a guardar: motor
    /// fechado, sem o aprendizado, tarefa desconhecida ou vazia (o motivo vai para o log da IA). Só o cancelamento lança.
    /// </summary>
    /// <param name="model">O modelo; nulo = o do perfil padrão do projeto (senão o padrão do motor).</param>
    /// <param name="task">A tarefa.</param>
    /// <param name="ct">Cancela a chamada.</param>
    public async Task<byte[]?> ExportAsync(string? model, string task, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        try
        {
            var file = await _env.Motor.ExportLearningTaskAsync(task, MotorModelName(model), ct).ConfigureAwait(false);
            return file.Content.Length == 0 ? null : file.Content;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is LlmException or AiException)
        {
            Warn("exportar", $"IA: a tarefa \"{task}\" do motor-llm não foi exportada ({e.Message}).");
            return null;
        }
    }

    /// <summary>Volta o arquivo da tarefa (rpc <c>ImportarTarefa</c>), vindo de <see cref="ExportAsync"/>.</summary>
    /// <param name="model">O modelo; nulo = o do perfil padrão do projeto (senão o padrão do motor).</param>
    /// <param name="task">A tarefa.</param>
    /// <param name="data">O conteúdo exportado.</param>
    /// <param name="ct">Cancela a chamada.</param>
    /// <exception cref="LlmUnavailableException">O motor está fechado.</exception>
    /// <exception cref="LlmException">Erro do motor (inclusive um motor sem o aprendizado).</exception>
    public async Task ImportAsync(string? model, string task, byte[] data, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        ArgumentNullException.ThrowIfNull(data);
        await _env.Motor.ImportLearningTaskAsync(task, data, MotorModelName(model), ct).ConfigureAwait(false);
    }

    /// <summary>Zera a tarefa no motor (rpc <c>ZerarTarefa</c>); o modelo de linguagem não muda.</summary>
    /// <param name="model">O modelo; nulo = o do perfil padrão do projeto (senão o padrão do motor).</param>
    /// <param name="task">A tarefa.</param>
    /// <param name="ct">Cancela a chamada.</param>
    /// <exception cref="LlmUnavailableException">O motor está fechado.</exception>
    /// <exception cref="LlmException">Erro do motor (inclusive um motor sem o aprendizado).</exception>
    public async Task ResetAsync(string? model, string task, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        await _env.Motor.ResetLearningTaskAsync(task, MotorModelName(model), ct).ConfigureAwait(false);
    }

    // ─── auxiliares ────────────────────────────────────────────────────────────────────────────

    private bool IsAvailableNow(string? model)
    {
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _pausedUntilTicks))
        {
            return false;
        }

        var target = FindModel(Volatile.Read(ref _models), ExplicitModel(model));
        return target is { Choose: true, Learning: true } && target.State is not ("Erro" or "Ausente");
    }

    /// <summary>Consulta a lista de modelos em segundo plano se a última tem mais de 5 s (uma de cada vez).</summary>
    private void RefreshIfStale()
    {
        var at = Interlocked.Read(ref _modelsAtTicks);
        if (at != 0 && DateTime.UtcNow.Ticks - at < ModelsFor.Ticks)
        {
            return;
        }

        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // RefreshAsync já trata; nada escapa do segundo plano
            }
            finally
            {
                Volatile.Write(ref _refreshing, 0);
            }
        });
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        IReadOnlyList<LlmModel>? models;
        try
        {
            models = await _env.GetModelsAsync(refresh: true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            models = null;
            if (Volatile.Read(ref _models) is not null)
            {
                _env.Log.Debug($"IA: nível 2 indisponível — a lista de modelos do motor-llm falhou ({e.Message}).");
            }
        }

        Volatile.Write(ref _models, models);
        Interlocked.Exchange(ref _modelsAtTicks, DateTime.UtcNow.Ticks);
    }

    /// <summary>O motor caiu no meio: indisponível até a próxima consulta (em 5 s).</summary>
    private void MarkUnavailable()
    {
        Volatile.Write(ref _models, null);
        Interlocked.Exchange(ref _modelsAtTicks, DateTime.UtcNow.Ticks);
    }

    private void Pause() => Interlocked.Exchange(ref _pausedUntilTicks, (DateTime.UtcNow + PauseAfterError).Ticks);

    private void SkipSession(string session)
    {
        lock (_gate)
        {
            _missingSessions[session] = DateTime.UtcNow + SkipMissingSessionFor;
        }
    }

    /// <summary>O modelo pedido, senão o do perfil padrão do projeto; nulo = o padrão do motor.</summary>
    private string? ExplicitModel(string? model)
    {
        if (!string.IsNullOrWhiteSpace(model))
        {
            return model.Trim();
        }

        try
        {
            var profile = _env.Settings.Resolve(null).Model;
            return string.IsNullOrWhiteSpace(profile) ? null : profile.Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>O nome do modelo como o motor conhece (o perfil pode usar outra caixa); nulo = o padrão do motor.</summary>
    private string? MotorModelName(string? model)
    {
        var name = ExplicitModel(model);
        return name is null ? null : FindModel(Volatile.Read(ref _models), name)?.Name ?? name;
    }

    private static LlmModel? FindModel(IReadOnlyList<LlmModel>? models, string? name)
    {
        if (models is null || models.Count == 0)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(name)
            ? models.FirstOrDefault(m => m.IsDefault)
            : models.FirstOrDefault(m => string.Equals(m.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static ReflexChoice LateChoice(long started) => new("", "", false, NoProbabilities, NoProbabilities, 0,
        (int)Math.Min(int.MaxValue, Stopwatch.GetElapsedTime(started).TotalMilliseconds), 0, true);

    private static LlmExploration ToLlm(ReflexExploration exploration) => exploration switch
    {
        ReflexExploration.Off => LlmExploration.Off,
        ReflexExploration.Training => LlmExploration.Training,
        _ => LlmExploration.Auto,
    };

    private static List<LlmRewardPart>? ToLlm(IReadOnlyList<ReflexRewardPart>? parts) =>
        parts?.Where(p => p is not null).Select(p => new LlmRewardPart(p.Impact ?? "", p.Value, p.Detail ?? "")).ToList();

    /// <summary>Aviso no máximo uma vez por minuto por assunto; os repetidos vão para o debug. Nunca lança.</summary>
    private void Warn(string topic, string message)
    {
        bool warn;
        var now = DateTime.UtcNow;
        lock (_gate)
        {
            warn = !_warnedAt.TryGetValue(topic, out var at) || now - at >= WarnEvery;
            if (warn)
            {
                _warnedAt[topic] = now;
            }
        }

        try
        {
            if (warn)
            {
                _env.Log.Warning(message);
            }
            else
            {
                _env.Log.Debug(message);
            }
        }
        catch (Exception)
        {
            // o log não derruba o reflexo
        }
    }
}

/// <summary>
/// Registra o <see cref="MotorReflexChooser"/> como a fábrica do nível 2 (<c>ReflexChoosers.Register</c>) ao carregar o
/// assembly, antes de qualquer código do Scripting rodar — assim o primeiro <c>ReflexChoosers.For(ctx.AiEnvironment)</c>
/// do runner já o encontra. Um <c>Register</c> posterior (ex.: um teste com um chooser falso, ou <c>null</c> para
/// desligar o nível 2) troca a fábrica.
/// </summary>
internal static class MotorReflexChooserRegistration
{
#pragma warning disable CA2255 // de propósito: a fábrica tem de estar registrada antes do 1º ReflexChoosers.For
    [ModuleInitializer]
    internal static void Register() => ReflexChoosers.Register(MotorReflexChooser.Create);
#pragma warning restore CA2255
}
