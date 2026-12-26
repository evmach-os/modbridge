using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Fonte do cliente e da sessão atuais (o host troca a sessão se o jogo reconectar).</summary>
internal interface IScriptEnvironment
{
    ModBridgeClient Client { get; }

    GameSession Session { get; }

    /// <summary>Ambiente de IA do host (um por host; acompanha a sessão atual).</summary>
    AiEnvironment Ai { get; }

    /// <summary>Memória de personagem do host: no mundo atual da sessão ou global.</summary>
    CharacterMemory GetCharacterMemory(string name, bool global);

    /// <summary>Quem fala em voz alta (nulo = ninguém: fora do Studio).</summary>
    IVoiceOutput? Voice => null;

    /// <summary>O que o personagem mostra como "Agora" (nulo = nada).</summary>
    void ShowNow(ProjectNow? now)
    {
    }
}

/// <summary>O que um personagem está fazendo agora, para quem acompanha de fora (o painel Planos do Studio).</summary>
/// <param name="What">O que faz (<c>"Juntar 16 de madeira"</c>).</param>
/// <param name="Why">Por quê.</param>
/// <param name="Next">O próximo passo.</param>
/// <param name="Since">Desde quando.</param>
/// <param name="Controls">Botões: rótulo → ação do projeto (<c>"Parar" → "pausar-autonomia"</c>).</param>
public sealed record ProjectNow(string What, string? Why, string? Next, DateTimeOffset Since, IReadOnlyDictionary<string, string>? Controls = null);

/// <summary>
/// Tudo o que um script recebe: cliente, sessão, estado persistente entre recargas, log, biblioteca de
/// comandos, relógio e token de cancelamento. Uma instância por versão carregada do script.
/// </summary>
public sealed class ScriptContext
{
    private readonly IScriptEnvironment _environment;
    private readonly Action<string, Exception>? _errorSink;
    private readonly object _firedLock = new();
    private readonly HashSet<Task> _fired = [];
    private readonly object _plansLock = new();
    private PlanController? _planController;
    private IPlans? _plans;

    internal ScriptContext(
        IScriptEnvironment environment,
        string scriptName,
        string filePath,
        int version,
        ScriptState state,
        IScriptLog log,
        CancellationToken cancellationToken,
        Action<string, Exception>? errorSink,
        ActionRunner? actions = null,
        BrainController? brains = null,
        ReflexController? reflexes = null,
        PlanController? plans = null)
    {
        _planController = plans;
        _environment = environment;
        _errorSink = errorSink;
        ScriptName = scriptName;
        FilePath = filePath;
        Version = version;
        State = state;
        Log = log;
        CancellationToken = cancellationToken;
        Time = new ScriptTime();
        Commands = new CommandLibrary(this);
        Actions = actions ?? ActionRunner.Empty;
        Brains = brains ?? BrainController.Empty;
        Reflexes = reflexes ?? ReflexController.Empty;
        Voice = new ScriptVoice(() => environment.Voice, () => environment.Session);
    }

    /// <summary>
    /// Cria um contexto fora do <see cref="ScriptHost"/> (ex.: para usar a <see cref="CommandLibrary"/> num app
    /// próprio). Nesse caso, chame <see cref="CommandLibrary.TickAsync"/> você mesmo a cada tick.
    /// </summary>
    public static ScriptContext CreateStandalone(
        ModBridgeClient client,
        GameSession session,
        string name = "standalone",
        IScriptLog? log = null,
        ScriptState? state = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(session);
        var effectiveLog = log ?? new ConsoleLog(name);
        return new ScriptContext(
            new FixedEnvironment(client, session, effectiveLog),
            name,
            string.Empty,
            1,
            state ?? new ScriptState(),
            effectiveLog,
            ct,
            (phase, ex) => effectiveLog.Error($"erro em {phase}: {ex.Message}", ex));
    }

    /// <summary>Nome do script (nome do arquivo sem extensão, mais o tipo se o arquivo tiver vários).</summary>
    public string ScriptName { get; }

    /// <summary>Caminho do arquivo do script.</summary>
    public string FilePath { get; }

    /// <summary>Versão carregada (1 na primeira carga, +1 a cada hot reload).</summary>
    public int Version { get; }

    /// <summary>Cliente do bridge (input, mídia, eventos, API crua).</summary>
    public ModBridgeClient Client => _environment.Client;

    /// <summary>Sessão de jogo atual.</summary>
    public GameSession Session => _environment.Session;

    /// <summary>Estado serializável que sobrevive ao hot reload.</summary>
    public ScriptState State { get; }

    /// <summary>Log do script.</summary>
    public IScriptLog Log { get; }

    /// <summary>Biblioteca de comandos (comportamentos por tick: ir até, patrulhar, seguir, reagir a som...).</summary>
    public CommandLibrary Commands { get; }

    /// <summary>Relógio desta versão.</summary>
    public ScriptTime Time { get; }

    /// <summary>
    /// Ações nomeadas do projeto (<c>[Action("nome")]</c>): <c>ctx.Actions.Run("acender")</c> ou
    /// <c>await ctx.Actions.RunAsync("patrulhar")</c>. No modo antigo (um arquivo = um script) fica vazio.
    /// </summary>
    public ActionRunner Actions { get; }

    /// <summary>
    /// Cérebros do projeto (<c>[Brain("nome")]</c>): <c>ctx.Brains.Wake("guarda")</c>, <c>ctx.Brains.Stop("guarda")</c>.
    /// No modo antigo (um arquivo = um script) fica vazio.
    /// </summary>
    public BrainController Brains { get; }

    /// <summary>
    /// Reflexos do projeto (<c>[Reflex("nome")]</c>, o cérebro reativo): <c>ctx.Reflexes.Reward("parceiro", 1, "motivo")</c>,
    /// <c>ctx.Reflexes.IsActive("parceiro")</c>, <c>Start/Stop/Reset</c>. No modo antigo (um arquivo = um script) fica vazio.
    /// </summary>
    public ReflexController Reflexes { get; }

    /// <summary>
    /// A voz em voz alta: <c>ctx.Voice.Speak("Conseguimos!", VoiceEmotion.Happy)</c>. Sem efeito enquanto o usuário não a ligar na
    /// tela Áudio do Studio.
    /// </summary>
    public ScriptVoice Voice { get; }

    /// <summary>
    /// Planos (NIVEL-4-E-PLANOS §9.1; guia docs/SCRIPTS.md §6.9): <c>ctx.Plans.RegisterSkill("minerar", "...", ...)</c>,
    /// <c>RegisterCondition("tem", ...)</c>, <c>RegisterRecipe(...)</c> e receitas JSON em <c>Planos/</c>;
    /// <c>ctx.Plans.Start("parceiro", plano)</c> roda os passos (um plano ativo por agente). No modo projeto, um por versão
    /// (a recarga cancela os planos); fora dele, um por contexto, sem receitas JSON nem histórico.
    /// </summary>
    public IPlans Plans
    {
        get
        {
            lock (_plansLock)
            {
                return _plans ??= new ContextPlans(PlansControllerLocked(), this);
            }
        }
    }

    /// <summary>O controlador dos planos (nível 4: <see cref="PlanController.Reflector"/>, <see cref="PlanController.Changed"/>).</summary>
    internal PlanController PlansController
    {
        get
        {
            lock (_plansLock)
            {
                return PlansControllerLocked();
            }
        }
    }

    private PlanController PlansControllerLocked() =>
        _planController ??= PlanController.Standalone(Log.ForCategory("planos"), CancellationToken);

    /// <summary>
    /// Opções sem código do projeto (<c>"options"</c> do manifesto do nativo vinculado ou do próprio projeto; valores em
    /// <c>"optionValues"</c>, editados no painel "Opções" do Studio): <c>ctx.Options.Get&lt;string&gt;("nome")</c> (o valor
    /// salvo, senão o padrão declarado), <c>ctx.Options.Get("raio", 16)</c>, <c>ctx.Options.Has("nome")</c>. Mudou com o
    /// projeto rodando = recarga (hot reload). Fora do modo projeto fica vazio.
    /// </summary>
    public ScriptOptions Options => _environment is ProjectHost host ? host.Project.Options : ScriptOptions.Empty;

    /// <summary>Ambiente de IA do host (perfis do projeto, memória de eventos). Use <c>ctx.Ai()</c> nos scripts.</summary>
    /// <summary>Amigos na mesma sala de co-op, e as mensagens deste mod entre eles (evento <c>coop.message</c>).</summary>
    public ScriptCoop Coop => _environment is ProjectHost host ? host.Coop : ScriptCoop.Empty;

    internal AiEnvironment AiEnvironment => _environment.Ai;

    /// <summary>
    /// Memória persistente de um personagem (fatos, lembranças, relações, resumo), gravada em <c>.state/memoria</c> do
    /// projeto e lida de volta na próxima execução. Por padrão vale só para o mundo atual (o save do singleplayer ou o
    /// servidor; sem essa informação do jogo, <c>&lt;jogo&gt;-padrao</c>); com <paramref name="global"/>, para todos os
    /// mundos. A mesma instância para o mesmo nome (sem diferenciar maiúsculas), inclusive depois de um hot reload; é
    /// barato chamar a cada uso. Ex.: <c>var lia = ctx.Memory("Lia"); lia.Remember("Steve me deu um bolo", about: ["Steve"]);</c>.
    /// Guia: docs/MEMORIA.md.
    /// </summary>
    /// <param name="name">Nome do personagem (ex.: <c>"Lia"</c>, ou o ID do NPC).</param>
    /// <param name="global">Vale para todos os mundos?</param>
    /// <exception cref="ArgumentException">Nome vazio.</exception>
    /// <exception cref="IOException">Não deu para ler a memória do disco.</exception>
    public CharacterMemory Memory(string name, bool global = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _environment.GetCharacterMemory(name.Trim(), global);
    }

    /// <summary>Diz o que o personagem faz agora, por quê e o próximo passo (nulo = limpa). Aparece no painel Planos do Studio.</summary>
    public void ShowNow(ProjectNow? now) => _environment.ShowNow(now);

    /// <summary>Cancelado quando esta versão termina (depois de <see cref="IModScript.OnStop"/>).</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Motivo da parada (<see cref="ScriptStopReason.None"/> enquanto roda).</summary>
    public ScriptStopReason StopReason { get; internal set; }

    /// <summary>Esta versão está parando?</summary>
    public bool IsStopping => StopReason != ScriptStopReason.None;

    /// <summary>Reporta um erro do script ao host (conta como erro de script e vai para o log).</summary>
    public void ReportError(string phase, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (_errorSink is not null)
        {
            _errorSink(phase, exception);
        }
        else
        {
            Log.Error($"erro em {phase}: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Dispara uma chamada assíncrona sem esperar (para ações síncronas e código que não pode usar
    /// <c>await</c>). Se a chamada falhar, o erro vai para o log e conta como erro de script; cancelamento é
    /// ignorado. Ex.: <c>ctx.Fire(() =&gt; ctx.Session.World.SetTimeAsync(6000), "amanhecer")</c>.
    /// </summary>
    /// <param name="call">A chamada (ex.: um método <c>...Async</c> do SDK).</param>
    /// <param name="description">Texto curto que aparece no log se der erro.</param>
    public void Fire(Func<Task> call, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        Task? task;
        try
        {
            task = call();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            ReportError(FirePhase(description), ex);
            return;
        }

        if (task is null || task.IsCompletedSuccessfully)
        {
            return;
        }

        lock (_firedLock)
        {
            _fired.Add(task);
        }

        _ = ObserveFiredAsync(task, description);
    }

    /// <summary>Espera as chamadas disparadas com <see cref="Fire"/> terminarem (ao descarregar a versão).</summary>
    internal async Task<bool> WaitForFiredAsync(TimeSpan timeout)
    {
        Task[] pending;
        lock (_firedLock)
        {
            if (_fired.Count == 0)
            {
                return true;
            }

            pending = [.. _fired];
        }

        return await ScriptRunner.CompletesWithinAsync(Task.WhenAll(pending), timeout).ConfigureAwait(false);
    }

    private async Task ObserveFiredAsync(Task task, string? description)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelamento nunca é erro.
        }
        catch (Exception ex)
        {
            ReportError(FirePhase(description), ex);
        }
        finally
        {
            lock (_firedLock)
            {
                _fired.Remove(task);
            }
        }
    }

    private static string FirePhase(string? description) =>
        string.IsNullOrWhiteSpace(description) ? "Fire" : $"Fire({description})";

    /// <summary>
    /// Ambiente fixo do contexto avulso: a IA (configurações padrão) e a memória de personagem são criadas só se forem
    /// usadas. A memória fica em <c>.state/memoria</c> da pasta atual, com o mundo <c>&lt;jogo&gt;-padrao</c> (sem host
    /// para perguntar o mundo ao jogo) e gravação automática (chame <c>SaveAsync</c> antes de fechar o app).
    /// </summary>
    private sealed class FixedEnvironment : IScriptEnvironment
    {
        private readonly Lazy<ScriptAi> _ai;
        private readonly Lazy<ScriptMemoryHost> _memory;

        public FixedEnvironment(ModBridgeClient client, GameSession session, IScriptLog log)
        {
            Client = client;
            Session = session;
            _ai = new Lazy<ScriptAi>(
                () => new ScriptAi(client, AiSettings.Default, log.ForCategory("ia")),
                LazyThreadSafetyMode.ExecutionAndPublication);
            _memory = new Lazy<ScriptMemoryHost>(
                () =>
                {
                    var host = new ScriptMemoryHost(
                        MemoryOptions.DefaultDirectory(Path.Combine(Environment.CurrentDirectory, ".state")),
                        log.ForCategory("memória"),
                        () => Ai);
                    host.Configure(ProjectMemorySettings.Default);
                    return host;
                },
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public ModBridgeClient Client { get; }

        public GameSession Session { get; }

        public AiEnvironment Ai => _ai.Value.Get(Session);

        public CharacterMemory GetCharacterMemory(string name, bool global) => _memory.Value.Get(name, global, Session);
    }
}
