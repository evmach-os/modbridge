// EndMatch — ação síncrona "encerrar-partida".
//
// Fecha a partida: calcula o placar final (bônus de 50 na vitória), atualiza o recorde (no ctx.State desta
// ação, que sobrevive a recargas e reinícios), remove os inimigos que sobraram e devolve o mundo ao normal.
// Argumentos opcionais: "vitoria" (bool) e "motivo" (texto).

[Action("encerrar-partida", Description = "Termina a partida: placar final, recorde e o mundo volta ao normal.")]
public sealed class EndMatch : ISyncAction
{
    private const int VictoryBonus = 50;

    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!Match.InProgress)
        {
            ctx.Log.Info("não há partida em andamento.");
            return;
        }

        var victory = args.Get("vitoria", false);
        var reason = args.Get("motivo", victory ? "vitória" : "derrota");
        Match.SetPhase(MatchPhase.Over);

        var score = Match.Score + (victory ? VictoryBonus : 0);
        var best = ctx.State.Get("recorde", 0L);
        var newRecord = score > best;
        if (newRecord)
        {
            ctx.State.Set("recorde", (long)score);
        }

        ctx.Log.Info(
            $"=== fim da partida ({reason}): {score} ponto(s), onda {Match.Wave} de {Match.TotalWaves}. "
            + $"Recorde: {Math.Max(best, score)}{(newRecord ? " (novo!)" : string.Empty)} ===");

        // Ação síncrona: nada de await. A limpeza e o "amanhecer" vão com ctx.Fire.
        var ct = ctx.CancellationToken;
        var leftovers = Match.TakeAliveEnemies();
        if (leftovers.Count > 0)
        {
            ctx.Fire(() => Match.DespawnQuietlyAsync(ctx, leftovers, ct), "remover inimigos");
        }

        var caps = ctx.Session.Capabilities;
        if (caps.Has(CapabilityNames.WorldWeather))
        {
            ctx.Fire(() => ctx.Session.World.SetWeatherAsync(WeatherKinds.Clear, ct: ct), "céu limpo");
        }

        ctx.Fire(() => Atmosphere.SetDayFractionAsync(ctx, Atmosphere.DawnFraction, ct), "amanhecer");

        if (caps.Has(CapabilityNames.PlayerChat))
        {
            ctx.Fire(() => ctx.Session.Player.ChatAsync($"Fim da arena: {score} pontos!", ct: ct), "anúncio");
        }

        ctx.Log.Info("rode a ação \"iniciar-partida\" para jogar de novo.");
    }
}
