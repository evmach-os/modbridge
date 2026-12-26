using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Lang;

/// <summary>
/// O <c>ctx</c> dos scripts em Lua e JavaScript: os mesmos nomes do <see cref="ScriptContext"/>, sem o acesso cru ao bridge.
/// </summary>
internal sealed class LangContext(ScriptContext ctx)
{
    /// <summary>O contexto do C#.</summary>
    internal ScriptContext Inner { get; } = ctx;

    /// <summary>Nome do componente.</summary>
    public string Name => Inner.ScriptName;

    /// <summary>Versão carregada (+1 a cada recarga).</summary>
    public int Version => Inner.Version;

    /// <summary>Esta versão está parando?</summary>
    public bool IsStopping => Inner.IsStopping;

    /// <summary>Por que está parando: <c>none</c>, <c>reload</c>, <c>removed</c> ou <c>shutdown</c>.</summary>
    public ScriptStopReason StopReason => Inner.StopReason;

    /// <summary>Estado que sobrevive às recargas.</summary>
    public LangState State { get; } = new(ctx.State);

    /// <summary>Opções do projeto, com os valores do painel "Opções".</summary>
    public LangOptions Options => new(Inner.Options);

    /// <summary>Sessão de jogo atual.</summary>
    public GameSession Session => Inner.Session;

    /// <summary>Teclado, mouse e controle virtuais.</summary>
    public InputApi Input => Inner.Client.Input;

    /// <summary>Tela, áudio, prints e clipes.</summary>
    public MediaApi Media => Inner.Client.Media;

    /// <summary>Comportamentos por tick: ir até, patrulhar, seguir.</summary>
    public CommandLibrary Commands => Inner.Commands;

    /// <summary>Ações do projeto.</summary>
    public ActionRunner Actions => Inner.Actions;

    /// <summary>Cérebros do projeto.</summary>
    public BrainController Brains => Inner.Brains;

    /// <summary>Reflexos do projeto.</summary>
    public ReflexController Reflexes => Inner.Reflexes;

    /// <summary>Planos.</summary>
    public IPlans Plans => Inner.Plans;

    /// <summary>A voz em voz alta.</summary>
    public ScriptVoice Voice => Inner.Voice;

    /// <summary>Relógio desta versão.</summary>
    public ScriptTime Time => Inner.Time;

    /// <summary>IA do projeto, no perfil dado (nulo = o padrão).</summary>
    public AiClient Ai(string? profile = null) => Inner.Ai(profile);

    /// <summary>Memória de eventos da sessão, que entra no contexto da IA.</summary>
    public EventMemory AiMemory() => Inner.AiMemory();

    /// <summary>Memória persistente de um personagem.</summary>
    public CharacterMemory Memory(string name, bool global = false) => Inner.Memory(name, global);

    /// <summary>Amigos na mesma sala de co-op, e as mensagens deste mod entre eles.</summary>
    public ScriptCoop Coop => Inner.Coop;

    /// <summary>Ferramentas da IA para um companheiro.</summary>
    public GameToolset CompanionTools(string companionId) => GameToolset.ForCompanion(Session, companionId);

    /// <summary>Ferramentas da IA para um NPC.</summary>
    public GameToolset NpcTools(string npcId) => GameToolset.ForNpc(Session, npcId);

    /// <summary>Ferramentas da IA para o jogador (nulo = o deste computador).</summary>
    public GameToolset PlayerTools(string? playerId = null) => GameToolset.ForPlayer(Session, playerId);

    /// <summary>Um conjunto vazio, para só ferramentas próprias.</summary>
    public GameToolset EmptyTools() => GameToolset.Empty(Session);

    /// <summary>Registra um erro no log e no Studio sem parar o script.</summary>
    public void ReportError(string message) => Inner.ReportError("script", new LangReportedException(message));

    /// <summary>O que o personagem faz agora (painel Planos do Studio).</summary>
    public void ShowNow(ProjectNow? now) => Inner.ShowNow(now);
}

/// <summary>Erro que o próprio script registrou.</summary>
internal sealed class LangReportedException(string message) : Exception(message);

/// <summary>O <c>ctx.state</c> dos scripts: textos, números, verdadeiro/falso, listas e tabelas.</summary>
internal sealed class LangState(ScriptState state)
{
    /// <summary>Nomes guardados.</summary>
    public IReadOnlyList<string> Keys => state.Keys;

    /// <summary>Valor guardado, ou <paramref name="defaultValue"/>.</summary>
    public JsonElement? Get(string key, JsonElement? defaultValue = null) => state.TryGet<JsonElement>(key, out var v) ? v : defaultValue;

    /// <summary>Existe?</summary>
    public bool Has(string key) => state.ContainsKey(key);

    /// <summary>Guarda um valor (nulo = apaga).</summary>
    public void Set(string key, JsonElement? value)
    {
        if (value is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } v)
        {
            state.Remove(key);
            return;
        }

        Check(key, v);
        state.Set(key, v.Clone());
    }

    /// <summary>Soma a um contador (começa em 0) e devolve o novo valor.</summary>
    public long Increment(string key, long delta = 1) => state.Increment(key, delta);

    /// <summary>Apaga.</summary>
    public bool Remove(string key) => state.Remove(key);

    /// <summary>Só valores simples sobrevivem a uma recarga.</summary>
    internal static void Check(string key, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                Check(key, item);
            }
        }
        else if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in value.EnumerateObject())
            {
                if (p.Name is "$h" or "$f")
                {
                    throw new ArgumentException($"\"{key}\": o estado só guarda textos, números, verdadeiro/falso, listas e tabelas; "
                        + (p.Name == "$f" ? "uma função não sobrevive à recarga" : "um objeto do ModBridge não sobrevive à recarga (guarde o id dele)"));
                }

                Check(key, p.Value);
            }
        }
    }
}

/// <summary>O <c>ctx.options</c> dos scripts.</summary>
internal sealed class LangOptions(ScriptOptions options)
{
    /// <summary>Nomes das opções.</summary>
    public IReadOnlyList<string> Keys => options.Keys;

    /// <summary>Valor escolhido, ou o padrão da opção, ou <paramref name="defaultValue"/>.</summary>
    public JsonElement? Get(string key, JsonElement? defaultValue = null) => options.GetElement(key) ?? defaultValue;

    /// <summary>A opção existe?</summary>
    public bool Has(string key) => options.Has(key);

    /// <summary>O jogador escolheu um valor (não é o padrão)?</summary>
    public bool IsSet(string key) => options.IsSet(key);
}
