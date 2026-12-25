// GuardRound — ação assíncrona "patrulhar": o guarda anda pelos cantos do posto, sem parar, até ser cancelada.
//
// Cada passo é um await com o ct: ao parar ou recarregar o projeto, a ronda termina na hora. Concurrency = Replace:
// chamar "patrulhar" de novo (ex.: pelo botão "Executar ação") cancela a ronda atual e começa outra.
//
// Quando o jogador chega perto (GuardDuty.PlayerClose, ligado pelo Principal/GuardWatch.cs), a ronda ESPERA: o guarda
// fica parado olhando para o jogador e só volta a andar quando ele se afasta. O próximo ponto fica no ctx.State,
// então a ronda continua de onde parou depois de um hot reload.
//
// Argumentos opcionais: "velocidade" (multiplicador, padrão 0,8 — um aldeão passeando) e "pausaMs" (pausa em
// cada canto, padrão 1500).

[Action(GuardDuty.PatrolAction, Description = "O guarda percorre os cantos do posto até ser cancelado.", Concurrency = ActionConcurrency.Replace)]
public sealed class GuardRound : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var guardId = GuardDuty.GuardId;
        var route = GuardDuty.Route;
        if (guardId is null || route.Length == 0)
        {
            ctx.Log.Warn("ainda não há guarda de serviço (a conexão chama o guarda quando o jogo conecta).");
            return;
        }

        if (!ctx.Session.Capabilities.Has(CapabilityNames.NpcMoveTo))
        {
            ctx.Log.Warn("sem npc.move_to: não há ronda.");
            return;
        }

        var speed = Math.Clamp(args.Get("velocidade", 0.8), 0.2, 2.0);
        var pause = TimeSpan.FromMilliseconds(Math.Clamp(args.Get("pausaMs", 1500.0), 0, 10_000));
        var index = (int)(ctx.State.Get("proximoPonto", 0L) % route.Length);
        ctx.Log.Info($"ronda começou (canto {index + 1} de {route.Length}).");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // O jogador está sendo atendido: espera ele se afastar.
                while (GuardDuty.PlayerClose)
                {
                    await Task.Delay(300, ct);
                }

                var target = route[index];
                await ctx.Session.Npcs.MoveToAsync(guardId, target, speed, stopDistance: 0.5, ct: ct);
                var arrived = await GuardDuty.WaitUntilNearAsync(ctx, guardId, target, 1.5, TimeSpan.FromSeconds(15), ct);
                if (!arrived && GuardDuty.PlayerClose)
                {
                    continue; // interrompido para atender o jogador: depois tenta o mesmo canto de novo
                }

                if (!arrived)
                {
                    ctx.Log.Debug($"o guarda não chegou ao canto {index + 1}; seguindo para o próximo.");
                }

                ctx.State.Increment("cantosVisitados");
                index = (index + 1) % route.Length;
                ctx.State.Set("proximoPonto", (long)index);
                await Task.Delay(pause, ct);
            }
        }
        catch (ModBridgeNotFoundException)
        {
            ctx.Log.Warn("o guarda sumiu do mundo (morreu ou foi removido); ronda encerrada.");
        }
        catch (ModBridgeException ex) when (GuardDuty.IsDegraded(ex))
        {
            ctx.Log.Warn($"o jogo não deixou mover o guarda ({ex.Message}); ronda encerrada.");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"ronda interrompida: {ex.Message}");
        }
    }
}
