// CountFalls — ação de evento "entity.died" com estado.
//
// Cada morte no mundo chega aqui (a sessão precisa de events.entity): e.SourceId = quem morreu,
// e.TargetId = quem matou (vazio se ninguém) e e.GetString("cause") = a causa.
// O placar fica em ctx.State:
// - "total": todas as quedas;
// - "porCausa": quantas por causa (dicionário);
// - "quedasDoJogador" e "abatesDoJogador".
// O estado sobrevive ao hot reload e, salvo em .state/ ao parar, a reinícios do projeto.

[OnEvent("entity.died")]
public sealed class CountFalls : IEventHandler
{
    private string? _playerId;

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        // Descobre o jogador uma vez por versão (campos zeram a cada recarga; o estado não).
        _playerId ??= await FindPlayerIdAsync(ctx);

        var cause = e.GetString("cause");
        if (string.IsNullOrEmpty(cause))
        {
            cause = "desconhecida";
        }

        var total = ctx.State.Increment("total");
        var byCause = ctx.State.Get("porCausa", new Dictionary<string, long>());
        byCause[cause] = byCause.GetValueOrDefault(cause) + 1;
        ctx.State.Set("porCausa", byCause);

        var victim = e.SourceId;
        var killer = e.TargetId;
        if (_playerId is not null && victim == _playerId)
        {
            var falls = ctx.State.Increment("quedasDoJogador");
            ctx.Log.Warn($"o jogador caiu! ({falls}ª vez; causa: {cause})");
        }
        else if (_playerId is not null && killer == _playerId)
        {
            var kills = ctx.State.Increment("abatesDoJogador");
            ctx.Log.Info($"o jogador derrubou {victim} ({kills} no total).");
        }
        else
        {
            var by = string.IsNullOrEmpty(killer) ? string.Empty : $", por {killer}";
            ctx.Log.Info($"{victim} caiu (causa: {cause}{by}).");
        }

        var topCauses = string.Join(", ", byCause.OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key} {kv.Value}"));
        ctx.Log.Info(
            $"placar: {total} queda(s); jogador caiu {ctx.State.Get("quedasDoJogador", 0L)} e derrubou "
            + $"{ctx.State.Get("abatesDoJogador", 0L)}; causas: {topCauses}.");
    }

    private static async Task<string?> FindPlayerIdAsync(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery))
        {
            return null;
        }

        try
        {
            return (await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken)).Id;
        }
        catch (ModBridgeException)
        {
            return null;
        }
    }
}
