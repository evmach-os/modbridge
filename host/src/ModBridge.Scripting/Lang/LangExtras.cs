using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Memory;

namespace ModBridge.Scripting.Lang;

/// <summary>
/// O que o reflexo do SDK não alcança: métodos genéricos e esperas. Cada função vira um método do tipo do 1º parâmetro.
/// </summary>
internal static class LangExtras
{
    /// <summary>O jogo sabe fazer tudo isto (ex.: <c>player.chat</c>)?</summary>
    public static bool HasCapability(Sdk.GameSession session, params string[] names) => session.Capabilities.HasAll(names);

    /// <summary>Um detalhe da capacidade (ex.: <c>world.query</c>, <c>up_axis</c>), ou nulo.</summary>
    public static Protocol.V1.Value? CapabilityParam(Sdk.GameSession session, string capability, string param) =>
        session.Capabilities.GetParam(capability, param);

    /// <summary>Espera o comportamento terminar.</summary>
    public static async Task<BehaviorStatus> WaitFinishedAsync(Behavior behavior, CancellationToken ct)
    {
        await behavior.Completion.WaitAsync(ct).ConfigureAwait(false);
        return behavior.Status;
    }

    /// <summary>Espera o plano terminar.</summary>
    public static async Task WaitFinishedAsync(PlanRun run, CancellationToken ct) => await run.Completion.WaitAsync(ct).ConfigureAwait(false);

    /// <summary>Decisão no formato de <paramref name="schema"/>.</summary>
    public static async Task<JsonElement> DecideAsync(AiRequest request, JsonElement schema, CancellationToken ct) =>
        LangSchema.Parse((await request.SendJsonAsync(LangSchema.Build(schema), ct).ConfigureAwait(false)).Text);

    /// <summary>Como <c>decide</c>, com um valor para quando a IA não responde.</summary>
    public static async Task<JsonElement> DecideOrDefaultAsync(AiRequest request, JsonElement schema, JsonElement fallback, CancellationToken ct)
    {
        var json = LangSchema.Build(schema);
        try
        {
            return LangSchema.Parse((await request.SendJsonAsync(json, ct).ConfigureAwait(false)).Text);
        }
        catch (AiException)
        {
            return fallback;
        }
    }

    /// <summary>A mesma pergunta para vários perfis; vence a resposta mais repetida.</summary>
    public static Task<AiVote<JsonElement>> VoteAsync(AiRequest request, JsonElement schema, IReadOnlyList<string> profiles, CancellationToken ct) =>
        request.VoteJsonAsync(LangSchema.Build(schema), profiles, ct);

    /// <summary>Pergunta curta com resposta no formato de <paramref name="schema"/>.</summary>
    public static Task<JsonElement> DecideAsync(AiClient ai, string prompt, JsonElement schema, CancellationToken ct) =>
        DecideAsync(ai.Request().Prompt(prompt), schema, ct);

    /// <summary>Uma ferramenta própria para a IA: <paramref name="run"/> recebe os argumentos e devolve um texto.</summary>
    public static GameToolset Add(GameToolset tools, string name, string description, JsonElement schema, Func<JsonElement, CancellationToken, Task<string>> run) =>
        tools.AddJson(name, description, LangSchema.Build(schema), run);

    /// <summary>A resposta da IA acaba depois das ferramentas quando <paramref name="condition"/> der verdadeiro.</summary>
    public static GameToolset StopWhen(GameToolset tools, Func<bool> condition)
    {
        tools.StopWhen = condition;
        return tools;
    }

    /// <summary>Responde às ferramentas sem mexer no jogo.</summary>
    public static GameToolset Simulate(GameToolset tools, bool enabled = true)
    {
        tools.DryRun = enabled;
        return tools;
    }

    // ------------------------------------------------------------------ reflexos

    /// <summary>O que o reflexo lê do jogo a cada tique; o resultado vai para as outras funções.</summary>
    public static ReflexBuilder<LangSense> Sense(ReflexBuilder<LangSense> reflex, Func<ScriptContext, CancellationToken, Task<LangSense?>> read) =>
        reflex.Perception(Perception<LangSense>.Create(read));

    /// <summary>Liga o nível 2: um modelo escolhe a tática de tempos em tempos.</summary>
    public static ReflexBuilder<LangSense> Choose(ReflexBuilder<LangSense> reflex, LangChoose options) => reflex.Choose(options.Apply);

    /// <summary>Impacto contínuo: vale enquanto a condição for verdadeira.</summary>
    public static ImpactBuilder While(ImpactBuilder impact, Func<LangSense, bool> condition) => impact.While(condition);

    // ------------------------------------------------------------------ memória

    /// <summary>Um fato guardado, ou <paramref name="fallback"/>.</summary>
    public static JsonElement? GetFact(CharacterMemory memory, string key, JsonElement? fallback = null) =>
        memory.HasFact(key) ? memory.GetFact<JsonElement>(key) : fallback;
}

/// <summary>Sequência que não acaba (eventos, clipes): <c>next()</c> espera o próximo e devolve nulo no fim.</summary>
internal sealed class LangSequence(IAsyncEnumerable<object?> items, CancellationToken lifetime)
{
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
    private IAsyncEnumerator<object?>? _enumerator;
    private Task<bool>? _pending;

    /// <summary>O próximo item (nulo = acabou).</summary>
    public async Task<object?> NextAsync(CancellationToken ct = default)
    {
        _enumerator ??= items.GetAsyncEnumerator(_stop.Token);
        // Quem desiste de esperar não perde o item: a próxima chamada continua a mesma espera.
        var pending = _pending ??= _enumerator.MoveNextAsync().AsTask();
        try
        {
            var more = await pending.WaitAsync(ct).ConfigureAwait(false);
            _pending = null;
            return more ? _enumerator.Current : null;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Para de receber.</summary>
    public void Close() => _stop.Cancel();

    /// <summary>Embrulha uma sequência do SDK.</summary>
    public static LangSequence Of<T>(IAsyncEnumerable<T> source, CancellationToken lifetime) => new(Box(source), lifetime);

    private static async IAsyncEnumerable<object?> Box<T>(IAsyncEnumerable<T> source, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var item in source.WithCancellation(ct).ConfigureAwait(false))
        {
            yield return item;
        }
    }
}

/// <summary>O que o <c>sense</c> de um reflexo devolveu.</summary>
internal sealed class LangSense(JsonElement json)
{
    public JsonElement Json { get; } = json;
}

/// <summary>Opções do nível 2 de um reflexo.</summary>
internal sealed record LangChoose
{
    /// <summary>Modelo do motor-llm (vazio = o do perfil).</summary>
    public string? Model { get; init; }

    /// <summary>Cérebro cuja conversa é usada.</summary>
    public string? SessionOfBrain { get; init; }

    /// <summary>Características que pedem uma escolha nova ao mudar.</summary>
    public string[]? OnChange { get; init; }

    /// <summary>Tempo máximo da escolha.</summary>
    public TimeSpan? Deadline { get; init; }

    /// <summary>Escolhas por segundo, no máximo.</summary>
    public double? MaxPerSecond { get; init; }

    /// <summary>Duração de uma tática.</summary>
    public TimeSpan? Tactic { get; init; }

    /// <summary>Papel do personagem.</summary>
    public string? Role { get; init; }

    public void Apply(ChooseBuilder c)
    {
        c.Motor(Model, SessionOfBrain);
        if (OnChange is { Length: > 0 } features)
        {
            c.OnChange(features);
        }

        if (Deadline is { } deadline)
        {
            c.Deadline(deadline);
        }

        if (MaxPerSecond is { } max)
        {
            c.MaxPerSecond(max);
        }

        if (Tactic is { } tactic)
        {
            c.Tactic(tactic);
        }

        if (Role is { Length: > 0 } role)
        {
            c.Role(role);
        }
    }
}
