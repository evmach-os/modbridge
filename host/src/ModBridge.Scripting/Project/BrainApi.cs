using System.Reflection;
using System.Text;
using ModBridge.Ai;
using ModBridge.Llm;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// Cérebro: a classe (derivada de <see cref="Brain{TDecision}"/>) percebe o jogo a cada ciclo, pede uma decisão à IA
/// local (motor-llm) e age. Fica na pasta <c>Cerebros/</c>.
/// <code>
/// [Brain("guarda", EveryMs = 3000, WakeOn = ["player.chat"])]
/// public sealed class Guarda : Brain&lt;Guarda.Decisao&gt; { ... }
/// </code>
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class BrainAttribute(string name) : Attribute
{
    /// <summary>Nome único do cérebro no projeto (aparece no Studio, no log e no rastro como <c>cérebro:&lt;nome&gt;</c>).</summary>
    public string Name { get; } = name ?? string.Empty;

    /// <summary>Perfil de IA (seção <c>ai.profiles</c> do manifesto). Nulo = o perfil padrão do projeto.</summary>
    public string? Profile { get; init; }

    /// <summary>Ritmo dos ciclos em ms (padrão 3000). 0 = só por evento (<see cref="WakeOn"/>) ou manual.</summary>
    public int EveryMs { get; init; } = 3000;

    /// <summary>Eventos que disparam um ciclo na hora (aceita curinga: <c>"entity.*"</c>, <c>"*"</c>).</summary>
    public string[] WakeOn { get; init; } = [];

    /// <summary>Máximo de chamadas à IA por minuto (padrão 30; 0 = sem limite). Passou: o ciclo é <c>rateLimited</c>.</summary>
    public int MaxCallsPerMinute { get; init; } = 30;

    /// <summary>Começa sozinho quando o projeto carrega (padrão sim)? Falso: só com <c>ctx.Brains.Start(nome)</c> ou pelo Studio.</summary>
    public bool StartEnabled { get; init; } = true;

    /// <summary>Só registra: decide (e aparece no rastro) mas não chama <c>ActAsync</c>; ferramentas viram simulação.</summary>
    public bool DryRun { get; init; }

    /// <summary>Descrição curta (aparece no Studio).</summary>
    public string? Description { get; init; }
}

/// <summary>Marca de cérebro (implementada por <see cref="Brain{TDecision}"/>). Não implemente direto.</summary>
public interface IBrain
{
}

/// <summary>
/// Base de um cérebro com decisão tipada (<typeparamref name="TDecision"/>: um <c>record</c>, enum ou
/// <see cref="string"/>). A cada ciclo o runner chama <see cref="ShouldThink"/>, <see cref="Perceive"/> (monta o que
/// a IA vai ver), pede a decisão ao perfil de IA e chama <see cref="ActAsync"/> com ela. Sem o motor (ou com erro de
/// IA), usa <see cref="Fallback"/>. Erros vão para o log e não derrubam nada. Campos são perdidos a cada recarga: o
/// que precisa sobreviver vai em <c>ctx.State</c>.
/// </summary>
/// <typeparam name="TDecision">Tipo da decisão (JSON no esquema do tipo; <see cref="string"/> = texto livre).</typeparam>
public abstract class Brain<TDecision> : IBrain, IBrainDriver
{
    private ScriptContext? _context;
    private bool? _hasFallback;
    private bool? _hasTools;
    private bool? _hasSpeech;

    /// <summary>Contexto do cérebro (definido pelo runner antes do primeiro ciclo).</summary>
    /// <exception cref="InvalidOperationException">Usado antes de o cérebro começar (ex.: no construtor).</exception>
    protected ScriptContext Context =>
        _context ?? throw new InvalidOperationException(
            "Context só existe depois que o cérebro começa (use em OnStartAsync, Perceive, ActAsync...).");

    /// <summary>System do cérebro, somado ao system do perfil de IA. Nunca chame de "System" (esconderia o namespace).</summary>
    protected virtual string SystemPrompt => string.Empty;

    /// <summary>
    /// Monta a percepção do ciclo (síncrono): contexto do jogo, print, notas, fatos, prompt... Ex.:
    /// <c>p.Context().Screen().Prompt("O que fazer agora?")</c>. <c>p.Skip()</c> pula a IA neste ciclo.
    /// </summary>
    protected abstract void Perceive(Perception p, BrainCycle cycle);

    /// <summary>
    /// Age com a decisão (da IA ou do <see cref="Fallback"/>). Nunca é cancelado por um evento novo, só quando o
    /// cérebro ou o projeto para (<paramref name="ct"/>).
    /// </summary>
    protected abstract Task ActAsync(TDecision decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct);

    /// <summary>
    /// Ferramentas de jogo que a IA pode usar no ciclo (ex.: <c>GameToolset.ForCompanion(ctx.Session, id)</c>). Só
    /// valem com decisão em texto (<see cref="Brain"/>); com decisão tipada são ignoradas (MB0010).
    /// </summary>
    protected virtual GameToolset? Tools(ScriptContext ctx) => null;

    /// <summary>Pensar neste ciclo? Falso = ciclo <c>skipped</c> (a IA nem é chamada).</summary>
    protected virtual bool ShouldThink(ScriptContext ctx, BrainCycle cycle) => true;

    /// <summary>
    /// Um evento de <c>WakeOn</c> chegou: ele deve acordar o cérebro? Falso = o evento é ignorado (não interrompe a IA
    /// que está pensando nem vira ciclo). Use para filtrar quem importa — ex.: <c>entity.damaged</c> só do jogador, e não
    /// de qualquer bicho que leve dano por perto. Roda na thread dos eventos: seja rápido e não chame o jogo aqui.
    /// </summary>
    protected virtual bool ShouldWake(ScriptContext ctx, GameEvent e) => true;

    /// <summary>
    /// Decisão quando a IA não responde (motor fechado, modelo indisponível, tempo esgotado...). Nulo = não age
    /// (ciclo <c>noAction</c>). Sem sobrescrever, o cérebro não age.
    /// </summary>
    protected virtual TDecision? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) => default;

    /// <summary>Quando o cérebro começa (ao carregar o projeto ou por <c>ctx.Brains.Start</c>).</summary>
    protected virtual Task OnStartAsync(ScriptContext ctx, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Quando o cérebro para (parada, recarga ou <c>ctx.Brains.Stop</c>).</summary>
    protected virtual Task OnStopAsync(ScriptContext ctx) => Task.CompletedTask;

    /// <summary>
    /// Nível 4 "Refletir" (NIVEL-4-E-PLANOS §9.2): não nulo = a IA confere de vez em quando se os planos
    /// (<c>ctx.Plans</c>) estão dando certo e decide seguir, reforçar, ajustar, replanejar, desistir ou perguntar. Nulo
    /// (padrão) = sem nível 4. Lido quando o cérebro começa.
    /// </summary>
    protected virtual ReflectionOptions? Reflection => null;

    /// <summary>Estado atual em texto para o nível 4 (mochila, mão, vida, arredores...). Roda na thread da reflexão.</summary>
    protected virtual string DescribeForReflection(ScriptContext ctx) => string.Empty;

    /// <summary>
    /// O nível 4 mudou o plano e quer avisar o jogador (ajustou, replanejou ou desistiu). Fale no jogo do seu jeito (chat,
    /// balão do NPC...). Sem sobrescrever, a frase só vai para o log. Perguntas não vêm aqui: o plano entra em
    /// <c>WaitingAnswer</c> e o projeto fala a pergunta no evento <c>PlanEventKind.WaitingAnswer</c> de <c>ctx.Plans.Changed</c>
    /// (a resposta do dono vira <c>run.Answer(true/false)</c>).
    /// </summary>
    protected virtual Task OnReflectionSaidAsync(ReflectionSpeech speech, ScriptContext ctx, CancellationToken ct) => Task.CompletedTask;

    // ------------------------------------------------------------------ runner (interno)

    ReflectionOptions? IBrainDriver.GetReflection() => Reflection;

    string IBrainDriver.DescribeForReflection(ScriptContext ctx) => DescribeForReflection(ctx) ?? string.Empty;

    bool IBrainDriver.HandlesReflectionSpeech =>
        HasOverride(nameof(OnReflectionSaidAsync), [typeof(ReflectionSpeech), typeof(ScriptContext), typeof(CancellationToken)], ref _hasSpeech);

    Task IBrainDriver.ReflectionSaidAsync(ReflectionSpeech speech, ScriptContext ctx, CancellationToken ct) =>
        OnReflectionSaidAsync(speech, ctx, ct) ?? Task.CompletedTask;

    Type IBrainDriver.DecisionType => typeof(TDecision);

    bool IBrainDriver.UsesTools => typeof(TDecision) == typeof(string) && HasOverride(nameof(Tools), [typeof(ScriptContext)], ref _hasTools);

    void IBrainDriver.Attach(ScriptContext? ctx) => _context = ctx;

    string IBrainDriver.GetSystemPrompt() => SystemPrompt ?? string.Empty;

    Task IBrainDriver.StartAsync(ScriptContext ctx, CancellationToken ct) => OnStartAsync(ctx, ct) ?? Task.CompletedTask;

    Task IBrainDriver.StopAsync(ScriptContext ctx) => OnStopAsync(ctx) ?? Task.CompletedTask;

    bool IBrainDriver.ShouldThink(ScriptContext ctx, BrainCycle cycle) => ShouldThink(ctx, cycle);

    bool IBrainDriver.ShouldWake(ScriptContext ctx, GameEvent e) => ShouldWake(ctx, e);

    void IBrainDriver.Perceive(Perception perception, BrainCycle cycle) => Perceive(perception, cycle);

    GameToolset? IBrainDriver.GetTools(ScriptContext ctx) => Tools(ctx);

    async Task<BrainThought> IBrainDriver.ThinkAsync(AiRequest request, IReadOnlyList<string>? voteProfiles, CancellationToken ct)
    {
        if (voteProfiles is { Count: > 0 })
        {
            var vote = await request.VoteAsync<TDecision>(voteProfiles, ct).ConfigureAwait(false);
            return new BrainThought(vote.Winner, null);
        }

        if (typeof(TDecision) == typeof(string))
        {
            var result = await request.SendAsync(ct).ConfigureAwait(false);
            return new BrainThought(result.Text ?? string.Empty, result.TraceId);
        }

        var decision = await request.DecideAsync<TDecision>(ct).ConfigureAwait(false);
        return new BrainThought(decision, null);
    }

    object? IBrainDriver.GetFallback(ScriptContext ctx, BrainCycle cycle, Exception? error, out bool hasValue)
    {
        if (!HasOverride(nameof(Fallback), [typeof(ScriptContext), typeof(BrainCycle), typeof(Exception)], ref _hasFallback))
        {
            hasValue = false;
            return null;
        }

        var value = Fallback(ctx, cycle, error);
        hasValue = value is not null;
        return value;
    }

    Task IBrainDriver.ActAsync(object? decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) =>
        ActAsync((TDecision)decision!, ctx, cycle, ct) ?? Task.CompletedTask;

    /// <summary>O método virtual foi sobrescrito pela classe do script? (Resultado guardado na instância.)</summary>
    private bool HasOverride(string name, Type[] parameters, ref bool? cache)
    {
        if (cache is { } known)
        {
            return known;
        }

        bool result;
        try
        {
            var method = GetType().GetMethod(
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                parameters,
                modifiers: null);
            result = method is not null && method.DeclaringType != typeof(Brain<TDecision>);
        }
        catch (AmbiguousMatchException)
        {
            // Sobrecargas com a mesma assinatura (método "new"): na dúvida, trata como sobrescrito.
            result = true;
        }

        cache = result;
        return result;
    }
}

/// <summary>Cérebro com decisão em texto livre (ou que só usa ferramentas de jogo: sobrescreva <c>Tools</c>).</summary>
public abstract class Brain : Brain<string>
{
}

/// <summary>Um ciclo de um cérebro.</summary>
/// <param name="Number">Número do ciclo (1, 2, 3... desde que o cérebro começou nesta versão).</param>
/// <param name="Trigger">O que disparou o ciclo.</param>
/// <param name="Time">Quando começou.</param>
/// <param name="BrainName">Nome do cérebro (<c>[Brain("nome")]</c>).</param>
public sealed record BrainCycle(long Number, BrainTrigger Trigger, DateTimeOffset Time, string BrainName);

/// <summary>O que disparou um ciclo.</summary>
/// <param name="Kind"><c>start</c> | <c>timer</c> | <c>event</c> | <c>manual</c> (ver <see cref="BrainTriggerKinds"/>).</param>
/// <param name="Event">Para <c>event</c>: o evento de <see cref="BrainAttribute.WakeOn"/>.</param>
/// <param name="Reason">Para <c>manual</c>: o motivo passado a <c>Wake</c> (pode ser nulo).</param>
public sealed record BrainTrigger(string Kind, GameEvent? Event, string? Reason);

/// <summary>Valores de <see cref="BrainTrigger.Kind"/>.</summary>
public static class BrainTriggerKinds
{
    /// <summary>Primeiro ciclo, logo que o cérebro começa.</summary>
    public const string Start = "start";

    /// <summary>Ritmo (<see cref="BrainAttribute.EveryMs"/>).</summary>
    public const string Timer = "timer";

    /// <summary>Evento de <see cref="BrainAttribute.WakeOn"/>.</summary>
    public const string Event = "event";

    /// <summary><c>ctx.Brains.Wake(nome)</c> ou o botão "acordar" do Studio.</summary>
    public const string Manual = "manual";
}

/// <summary>Valores de <see cref="BrainCycleInfo.Outcome"/> e <see cref="BrainInfo.LastOutcome"/>.</summary>
public static class BrainOutcomes
{
    /// <summary>A IA decidiu e <c>ActAsync</c> rodou.</summary>
    public const string Acted = "acted";

    /// <summary>A IA decidiu, mas o cérebro só registra (<c>DryRun</c>): <c>ActAsync</c> não rodou.</summary>
    public const string DryRun = "dryRun";

    /// <summary><c>ShouldThink</c> devolveu falso ou <c>Perceive</c> chamou <c>Skip()</c>.</summary>
    public const string Skipped = "skipped";

    /// <summary>A IA falhou e <c>ActAsync</c> rodou com o <c>Fallback</c>.</summary>
    public const string Fallback = "fallback";

    /// <summary>A IA falhou e não havia <c>Fallback</c> (ou ele devolveu nulo).</summary>
    public const string NoAction = "noAction";

    /// <summary>Erro no código do cérebro (<c>Perceive</c>, <c>ActAsync</c>...).</summary>
    public const string Error = "error";

    /// <summary>Interrompido (evento novo enquanto a IA pensava, ou o cérebro parou).</summary>
    public const string Cancelled = "cancelled";

    /// <summary>Passou de <see cref="BrainAttribute.MaxCallsPerMinute"/> (ou do limite do perfil): a IA não foi chamada.</summary>
    public const string RateLimited = "rateLimited";
}

/// <summary>Ações aceitas por <see cref="ProjectHost.ControlBrain"/>.</summary>
public static class BrainControlActions
{
    /// <summary>Inicia o cérebro.</summary>
    public const string Start = "start";

    /// <summary>Para o cérebro.</summary>
    public const string Stop = "stop";

    /// <summary>Dispara um ciclo agora (<c>manual</c>).</summary>
    public const string Wake = "wake";

    /// <summary>Liga o "só registrar" (<c>DryRun</c>).</summary>
    public const string DryRunOn = "dryRunOn";

    /// <summary>Desliga o "só registrar".</summary>
    public const string DryRunOff = "dryRunOff";
}

/// <summary>
/// O que a IA vai ver num ciclo (montado em <see cref="Brain{TDecision}.Perceive"/>). Os métodos devolvem a própria
/// percepção para encadear: <c>p.Context().Screen().Note("Missão", texto).Prompt("O que fazer?")</c>. A ordem do
/// texto enviado segue o <c>AiRequest</c> (contexto, blocos com rótulo, pedido).
/// </summary>
public sealed class Perception
{
    /// <summary>Prompt usado quando <see cref="Prompt"/> não é chamado.</summary>
    public const string DefaultPrompt = "Decida o que fazer agora.";

    private readonly List<Func<AiRequest, AiRequest>> _steps = [];
    private readonly StringBuilder _prompt = new();
    private string[]? _vote;

    internal Perception(ScriptContext ctx, BrainCycle cycle)
    {
        Ctx = ctx;
        Cycle = cycle;
    }

    /// <summary>Contexto do cérebro (sessão, estado, log...).</summary>
    public ScriptContext Ctx { get; }

    /// <summary>O ciclo atual (número e gatilho).</summary>
    public BrainCycle Cycle { get; }

    /// <summary>Perfil escolhido só para este ciclo (nulo = o do <c>[Brain]</c>).</summary>
    internal string? ProfileName { get; private set; }

    /// <summary>Conversa (histórico no motor entre ciclos) ou nulo (ciclos independentes).</summary>
    internal string? ConversationName { get; private set; }

    /// <summary>Perfis da votação (nulo = sem votação).</summary>
    internal IReadOnlyList<string>? VoteProfiles => _vote;

    /// <summary><see cref="Skip"/> foi chamado?</summary>
    internal bool IsSkipped { get; private set; }

    /// <summary>O pedido à IA (várias chamadas juntam com quebra de linha). Padrão: <see cref="DefaultPrompt"/>.</summary>
    public Perception Prompt(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_prompt.Length > 0)
        {
            _prompt.Append('\n');
        }

        _prompt.Append(text);
        return this;
    }

    /// <summary>Print da janela do jogo (JPEG). <paramref name="tokens"/>: orçamento da imagem (0 = o do perfil).</summary>
    public Perception Screen(int tokens = 0)
    {
        _steps.Add(r => r.WithScreen(tokens));
        return this;
    }

    /// <summary>Contexto do jogo (jogador, mundo, entidades por perto, eventos recentes, notas...).</summary>
    public Perception Context(GameContext parts = GameContext.Default, Action<GameContextOptions>? configure = null)
    {
        _steps.Add(r => r.WithContext(parts, configure));
        return this;
    }

    /// <summary>Bloco de texto livre com rótulo (<c>"Missão"</c>, <c>"Regras"</c>...).</summary>
    public Perception Note(string label, string text)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(text);
        _steps.Add(r => r.WithContext(label, text));
        return this;
    }

    /// <summary>Dados em JSON compacto (um objeto, record, lista...).</summary>
    public Perception Facts(object facts, string label = "Dados")
    {
        ArgumentNullException.ThrowIfNull(facts);
        _steps.Add(r => r.WithFacts(facts, label));
        return this;
    }

    /// <summary>Uma imagem a mais (ex.: <c>frame.ToLlmImage()</c>).</summary>
    public Perception Image(LlmImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _steps.Add(r => r.WithImage(image));
        return this;
    }

    /// <summary>
    /// Mantém o histórico no motor entre ciclos (conversa nomeada). Padrão: ciclos independentes. Nulo = o nome do
    /// cérebro.
    /// </summary>
    public Perception Conversation(string? name = null)
    {
        ConversationName = string.IsNullOrWhiteSpace(name) ? Cycle.BrainName : name.Trim();
        return this;
    }

    /// <summary>Usa outro perfil de IA só neste ciclo.</summary>
    public Perception Profile(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ProfileName = name.Trim();
        return this;
    }

    /// <summary>
    /// Votação: o mesmo pedido vai a todos os perfis em paralelo e vence a maioria (para decisões tipadas).
    /// </summary>
    public Perception Vote(params string[] profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var list = profiles.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToArray();
        _vote = list.Length == 0 ? null : list;
        return this;
    }

    /// <summary>Não chama a IA neste ciclo (ciclo <c>skipped</c>).</summary>
    public Perception Skip()
    {
        IsSkipped = true;
        return this;
    }

    /// <summary>Aplica a percepção ao pedido (passos na ordem em que foram chamados, depois prompt e conversa).</summary>
    internal AiRequest ApplyTo(AiRequest request)
    {
        foreach (var step in _steps)
        {
            request = step(request);
        }

        request = request.Prompt(_prompt.Length > 0 ? _prompt.ToString() : DefaultPrompt);
        if (ConversationName is { } conversation)
        {
            request = request.InConversation(conversation);
        }

        return request;
    }
}

/// <summary>Um cérebro do projeto (para listas e para o Studio).</summary>
/// <param name="Name">Nome (<c>[Brain("nome")]</c>).</param>
/// <param name="TypeName">Nome completo da classe.</param>
/// <param name="File">Arquivo da classe (caminho absoluto).</param>
/// <param name="Profile">Perfil de IA do atributo (nulo = padrão do projeto).</param>
/// <param name="EveryMs">Ritmo em ms (0 = só por evento/manual).</param>
/// <param name="WakeOn">Eventos que disparam um ciclo.</param>
/// <param name="Running">Ligado (rodando ou prestes a rodar)?</param>
/// <param name="DryRun">Só registra (sem <c>ActAsync</c>)?</param>
/// <param name="Cycles">Ciclos feitos nesta versão.</param>
/// <param name="LastCycleAt">Quando foi o último ciclo.</param>
/// <param name="LastOutcome">Resultado do último ciclo (ver <see cref="BrainOutcomes"/>).</param>
/// <param name="LastDecision">Última decisão (texto ou JSON).</param>
/// <param name="Description">Descrição do atributo.</param>
public sealed record BrainInfo(
    string Name,
    string TypeName,
    string File,
    string? Profile,
    int EveryMs,
    IReadOnlyList<string> WakeOn,
    bool Running,
    bool DryRun,
    long Cycles,
    DateTimeOffset? LastCycleAt,
    string? LastOutcome,
    string? LastDecision,
    string? Description);

/// <summary>Resultado de um ciclo de cérebro (evento <see cref="ProjectHost.BrainCycleCompleted"/>).</summary>
/// <param name="Brain">Nome do cérebro.</param>
/// <param name="Number">Número do ciclo.</param>
/// <param name="TriggerKind">Gatilho (ver <see cref="BrainTriggerKinds"/>).</param>
/// <param name="EventType">Tipo do evento, se o gatilho foi um evento.</param>
/// <param name="Outcome">Resultado (ver <see cref="BrainOutcomes"/>).</param>
/// <param name="Decision">Decisão em texto ou JSON (nulo se não houve).</param>
/// <param name="ThinkTime">Tempo pensando (pedido à IA).</param>
/// <param name="ActTime">Tempo agindo (<c>ActAsync</c>).</param>
/// <param name="Error">Mensagem do erro (de IA ou do script), se houve.</param>
/// <param name="TraceId">Id da chamada no rastro de IA (<c>AiTrace</c>), se conhecido.</param>
public sealed record BrainCycleInfo(
    string Brain,
    long Number,
    string TriggerKind,
    string? EventType,
    string Outcome,
    string? Decision,
    TimeSpan ThinkTime,
    TimeSpan ActTime,
    string? Error,
    long? TraceId);

/// <summary>Decisão vinda da IA (já do tipo do cérebro, em caixa) e o id do rastro, se conhecido.</summary>
internal readonly record struct BrainThought(object? Decision, long? TraceId);

/// <summary>
/// Ponte entre o runner (contexto padrão, sem conhecer <c>TDecision</c>) e o cérebro do script. Implementada
/// explicitamente por <see cref="Brain{TDecision}"/>: o código genérico roda dentro da classe base, sem reflexão.
/// </summary>
internal interface IBrainDriver
{
    /// <summary>Tipo da decisão.</summary>
    Type DecisionType { get; }

    /// <summary>Decisão em texto e <c>Tools</c> sobrescrito?</summary>
    bool UsesTools { get; }

    /// <summary>Define (ou solta, com nulo) o <c>Context</c> do cérebro.</summary>
    void Attach(ScriptContext? ctx);

    /// <summary>O <c>SystemPrompt</c> do cérebro.</summary>
    string GetSystemPrompt();

    /// <summary><c>OnStartAsync</c>.</summary>
    Task StartAsync(ScriptContext ctx, CancellationToken ct);

    /// <summary><c>OnStopAsync</c>.</summary>
    Task StopAsync(ScriptContext ctx);

    /// <summary><c>ShouldThink</c>.</summary>
    bool ShouldThink(ScriptContext ctx, BrainCycle cycle);

    /// <summary><c>ShouldWake</c>.</summary>
    bool ShouldWake(ScriptContext ctx, GameEvent e);

    /// <summary><c>Perceive</c>.</summary>
    void Perceive(Perception perception, BrainCycle cycle);

    /// <summary><c>Tools</c>.</summary>
    GameToolset? GetTools(ScriptContext ctx);

    /// <summary>Pede a decisão: votação, texto (<c>SendAsync</c>) ou tipada (<c>DecideAsync&lt;T&gt;</c>).</summary>
    Task<BrainThought> ThinkAsync(AiRequest request, IReadOnlyList<string>? voteProfiles, CancellationToken ct);

    /// <summary><c>Reflection</c> (nível 4; nulo = desligado).</summary>
    ReflectionOptions? GetReflection();

    /// <summary><c>DescribeForReflection</c>.</summary>
    string DescribeForReflection(ScriptContext ctx);

    /// <summary><c>OnReflectionSaidAsync</c> foi sobrescrito?</summary>
    bool HandlesReflectionSpeech { get; }

    /// <summary><c>OnReflectionSaidAsync</c>.</summary>
    Task ReflectionSaidAsync(ReflectionSpeech speech, ScriptContext ctx, CancellationToken ct);

    /// <summary><c>Fallback</c> (só se sobrescrito); <paramref name="hasValue"/> = há decisão para agir.</summary>
    object? GetFallback(ScriptContext ctx, BrainCycle cycle, Exception? error, out bool hasValue);

    /// <summary><c>ActAsync</c> com a decisão em caixa.</summary>
    Task ActAsync(object? decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct);
}
