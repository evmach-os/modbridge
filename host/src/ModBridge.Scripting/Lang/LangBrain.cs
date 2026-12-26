using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Lang;

/// <summary>
/// Um cérebro escrito em Lua ou TypeScript. Com <paramref name="schema"/>, a decisão é um objeto naquele formato; sem ele, o
/// texto da IA.
/// </summary>
internal sealed class LangBrain(LangFile file, string system, string? schema, ReflectionOptions? reflection) : IBrainDriver
{
    private ScriptContext? _context;

    public Type DecisionType => schema is null ? typeof(string) : typeof(JsonElement);

    public bool UsesTools => schema is null && file.Has("tools");

    public bool HandlesReflectionSpeech => file.Has("onReflectionSaid");

    public void Attach(ScriptContext? ctx) => _context = ctx;

    // `system` pode ser um texto fixo ou uma função.
    public string GetSystemPrompt() => file.Has("system") && _context is { } ctx ? Text(file.RunNow("system", ctx)) : system;

    public Task StartAsync(ScriptContext ctx, CancellationToken ct) => file.RunAsync("onStart", ctx, ct);

    public Task StopAsync(ScriptContext ctx) => file.RunAsync("onStop", ctx, ctx.CancellationToken);

    public bool ShouldThink(ScriptContext ctx, BrainCycle cycle) => !file.Has("shouldThink") || Truthy(file.RunNow("shouldThink", ctx, cycle));

    public bool ShouldWake(ScriptContext ctx, GameEvent e) => !file.Has("shouldWake") || Truthy(file.RunNow("shouldWake", ctx, e));

    public void Perceive(Perception perception, BrainCycle cycle) => file.RunNow("perceive", perception.Ctx, perception, cycle);

    public GameToolset? GetTools(ScriptContext ctx) =>
        file.RunNow("tools", ctx) is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } json
            ? (GameToolset?)file.Binder.Convert(json, typeof(GameToolset))
            : null;

    public async Task<BrainThought> ThinkAsync(AiRequest request, IReadOnlyList<string>? voteProfiles, CancellationToken ct)
    {
        if (voteProfiles is { Count: > 0 })
        {
            return schema is null
                ? new BrainThought((await request.VoteAsync<string>(voteProfiles, ct).ConfigureAwait(false)).Winner, null)
                : new BrainThought((await request.VoteJsonAsync(schema, voteProfiles, ct).ConfigureAwait(false)).Winner, null);
        }

        if (schema is null)
        {
            var text = await request.SendAsync(ct).ConfigureAwait(false);
            return new BrainThought(text.Text ?? string.Empty, text.TraceId);
        }

        var result = await request.SendJsonAsync(schema, ct).ConfigureAwait(false);
        return new BrainThought(LangSchema.Parse(result.Text), result.TraceId);
    }

    public ReflectionOptions? GetReflection() => reflection;

    public string DescribeForReflection(ScriptContext ctx) => file.Has("describeForReflection") ? Text(file.RunNow("describeForReflection", ctx)) : string.Empty;

    public Task ReflectionSaidAsync(ReflectionSpeech speech, ScriptContext ctx, CancellationToken ct) => file.RunAsync("onReflectionSaid", ctx, ct, speech);

    public object? GetFallback(ScriptContext ctx, BrainCycle cycle, Exception? error, out bool hasValue)
    {
        hasValue = false;
        if (!file.Has("fallback"))
        {
            return null;
        }

        var json = file.RunNow("fallback", ctx, cycle, error?.Message);
        hasValue = json.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
        return !hasValue ? null : schema is null ? Text(json) : json;
    }

    public Task ActAsync(object? decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct) => file.RunAsync("act", ctx, ct, decision, cycle);

    private static string Text(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.String => json.GetString()!,
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => json.GetRawText(),
    };

    // A mesma regra das duas linguagens: só nada e falso negam.
    private static bool Truthy(JsonElement json) => json.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False);
}
