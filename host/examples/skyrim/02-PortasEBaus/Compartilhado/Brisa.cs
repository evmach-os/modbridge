// Brisa — a companheira deste exemplo (a mesma do 01): o ID dela, a chamada (reaproveita a mesma depois de um hot reload) e o
// "o jogo está com ela?" (a regra de controle do protocolo 1.9: numa cena, num diálogo ou caída, o jogo responde
// UNAVAILABLE a toda ordem — aqui isso só vira um aviso, nunca um erro).

public static class Brisa
{
    public const string Name = "Brisa";

    private static string? _id;

    /// <summary>O ID dela (nulo = ainda não chegou).</summary>
    public static string? Id => _id;

    /// <summary>Chama a Brisa (ou reaproveita a que já está no mundo, pelo ID salvo ou pelo nome).</summary>
    public static async Task<string?> EnsureAsync(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.CompanionSpawn, CapabilityNames.CompanionControl))
        {
            ctx.Log.Warn("a sessão não tem companion.spawn + companion.control: sem companheira.");
            return null;
        }

        var ct = ctx.CancellationToken;
        var saved = ctx.State.Get<string?>("brisa", null);
        var all = await ctx.Session.Companions.ListAsync(ct);
        var mine = all.FirstOrDefault(c => c.Id == saved) ?? all.FirstOrDefault(c => c.Name == Name);
        if (mine is null)
        {
            mine = await ctx.Session.Companions.SpawnAsync(name: Name, ct: ct);
            ctx.Log.Info($"{Name} chegou: {mine.Describe()}");
        }

        _id = mine.Id;
        ctx.State.Set("brisa", mine.Id);
        return mine.Id;
    }

    /// <summary>Some com ela no fim do projeto (numa recarga ela fica).</summary>
    public static async Task DismissAsync(ScriptContext ctx)
    {
        if (ctx.StopReason != ScriptStopReason.Shutdown || _id is not { } id)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.DespawnAsync(id, ctx.CancellationToken);
            ctx.State.Remove("brisa");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para dispensar a {Name}: {ex.Message}");
        }
    }

    /// <summary>Fala (ou só loga, se o jogo não deixar). Nunca lança.</summary>
    public static async Task SayAsync(ScriptContext ctx, string text)
    {
        ctx.Log.Info($"{Name}: {text}");
        if (_id is not { } id)
        {
            return;
        }

        try
        {
            await ctx.Session.Companions.SayAsync(id, text, ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"a {Name} não conseguiu falar: {ex.Message}");
        }
    }
}
