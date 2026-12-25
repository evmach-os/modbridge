// WalkRoute — ação assíncrona "percorrer": o protagonista anda pela rota de Compartilhado/RoutePlan.cs.
//
// Para cada ponto da rota:
// 1. olha para o ponto (player.look → LookAtAsync) e anda para frente (player.movement), corrido ou não. O
//    movimento é pedido com duração curta (0,6 s) e renovado a cada passo (0,2 s): se o script parar por qualquer
//    motivo, o jogador solta as teclas sozinho logo em seguida;
// 2. detecta travamento pela posição: se em 1 s andou menos de 0,25 m, pula (player.jump); depois de alguns
//    pulos sem sucesso, dá um passo de lado (strafe) para contornar o obstáculo; se nada der certo, desiste
//    daquele ponto e segue para o próximo;
// 3. chegou (a menos de RoutePlan.Tolerance m no plano do chão): próximo ponto.
// No fim: solta o movimento e manda o resumo no chat (player.chat) — ou só no log, se não houver chat.
//
// Concurrency = Replace: chamar "percorrer" de novo (ex.: "!rota" no chat) cancela a volta em andamento e começa
// outra do zero. O cancelamento chega pelo ct em qualquer await; o finally sempre solta as teclas.
//
// Argumentos opcionais (botão "Executar ação" do Studio): "escala" (multiplica a rota, padrão 1),
// "correr" (false = nada de corrida) e "chat" (false = resumo só no log).

[Action(RoutePlan.WalkAction, Description = "O protagonista percorre a rota de pontos e volta ao início.", Concurrency = ActionConcurrency.Replace)]
public sealed class WalkRoute : IAsyncAction
{
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan MoveBurst = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan StuckWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SidestepTime = TimeSpan.FromMilliseconds(500);
    private const double StuckDistance = 0.25;
    private const int JumpsBeforeSidestep = 3;
    private const int MaxUnstuckAttempts = 6;

    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.PlayerMovement, CapabilityNames.PlayerLook))
        {
            ctx.Log.Warn("a sessão não tem player.query + player.movement + player.look: não dá para percorrer a rota.");
            return;
        }

        var canJump = caps.Has(CapabilityNames.PlayerJump);
        var scale = Math.Clamp(args.Get("escala", 1.0), 0.2, 5.0);
        var allowSprint = args.Get("correr", true);
        var useChat = args.Get("chat", true);
        var up = RoutePlan.UpAxis(ctx);
        var player = ctx.Session.Player;

        EntityState me;
        try
        {
            me = await player.GetLocalAsync(ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"sem jogador no mundo agora ({ex.Message}).");
            return;
        }

        if (me.Position is null)
        {
            ctx.Log.Warn("o jogo não informou a posição do jogador.");
            return;
        }

        var start = me.Position.Clone();
        var last = start;
        var started = DateTimeOffset.UtcNow;
        var reached = 0;
        var skipped = 0;
        var jumps = 0;
        var sidesteps = 0;
        var walked = 0.0;
        string? interruption = null;
        ctx.Log.Info($"rota de {RoutePlan.Points.Count} pontos a partir de {start.Format()} (escala {scale:0.##}).");

        try
        {
            foreach (var point in RoutePlan.Points)
            {
                var target = RoutePlan.Offset(start, point.DeltaX * scale, point.DeltaZ * scale, up);
                var sprint = allowSprint && point.Sprint;
                var legStart = DateTimeOffset.UtcNow;
                var checkpoint = last;
                var checkpointAt = legStart;
                var attempts = 0;
                var arrived = false;

                while (DateTimeOffset.UtcNow - legStart < RoutePlan.LegTimeout)
                {
                    me = await player.GetLocalAsync(ct);
                    var position = me.Position ?? last;
                    walked += RoutePlan.FlatDistance(position, last, up);
                    last = position;

                    if (RoutePlan.FlatDistance(position, target, up) <= RoutePlan.Tolerance)
                    {
                        arrived = true;
                        break;
                    }

                    // Travou? Compara com a posição do começo da janela (1 s atrás).
                    if (DateTimeOffset.UtcNow - checkpointAt >= StuckWindow)
                    {
                        if (RoutePlan.FlatDistance(position, checkpoint, up) < StuckDistance)
                        {
                            attempts++;
                            if (attempts > MaxUnstuckAttempts)
                            {
                                break;
                            }

                            if (attempts <= JumpsBeforeSidestep && canJump)
                            {
                                // Um bloco de 1 m na frente: pular resolve (o jogo decide se dá para pular agora).
                                await player.JumpAsync(ct: ct);
                                jumps++;
                                ctx.Log.Debug($"travado perto de {position.Format()}: pulo ({attempts}ª tentativa).");
                            }
                            else
                            {
                                // Parede alta: um passo de lado, alternando direita e esquerda, e tenta de novo.
                                var side = attempts % 2 == 0 ? 1f : -1f;
                                await player.SetMovementAsync(forward: 0.3f, strafe: side, duration: SidestepTime, ct: ct);
                                sidesteps++;
                                ctx.Log.Debug($"ainda travado: passo para a {(side > 0 ? "direita" : "esquerda")}.");
                                await Task.Delay(SidestepTime, ct);
                            }
                        }
                        else
                        {
                            attempts = 0;
                        }

                        checkpoint = position;
                        checkpointAt = DateTimeOffset.UtcNow;
                    }

                    await player.LookAtAsync(RoutePlan.AtEyeLevel(target, position, up), ct: ct);
                    await player.SetMovementAsync(forward: 1, sprint: sprint, duration: MoveBurst, ct: ct);
                    await Task.Delay(Step, ct);
                }

                if (arrived)
                {
                    reached++;
                    ctx.Log.Info($"ponto \"{point.Name}\" alcançado{(sprint ? " (correndo)" : string.Empty)}.");
                }
                else
                {
                    skipped++;
                    ctx.Log.Warn($"desisti do ponto \"{point.Name}\" (travado ou longe demais); seguindo para o próximo.");
                }
            }
        }
        catch (ModBridgeException ex)
        {
            // Ex.: jogo pausado (DEADLINE_EXCEEDED) ou o jogador saiu do mundo (UNAVAILABLE). Não é erro do projeto.
            interruption = ex.Message;
        }
        finally
        {
            await StopMovingAsync(ctx);
        }

        await ReportAsync(ctx, start, last, up, started, reached, skipped, jumps, sidesteps, walked, interruption, useChat, ct);
    }

    private static async Task ReportAsync(
        ScriptContext ctx,
        Vec3 start,
        Vec3 last,
        string up,
        DateTimeOffset started,
        int reached,
        int skipped,
        int jumps,
        int sidesteps,
        double walked,
        string? interruption,
        bool useChat,
        CancellationToken ct)
    {
        var elapsed = DateTimeOffset.UtcNow - started;
        var laps = ctx.State.Increment("voltas");
        var fromStart = RoutePlan.FlatDistance(last, start, up);
        var total = RoutePlan.Points.Count;
        var summary = $"[Movimentação] volta {laps}: {reached}/{total} pontos, {walked:0.0} m em {elapsed.TotalSeconds:0.0} s, "
                      + $"{jumps} pulo(s), {sidesteps} desvio(s); terminou a {fromStart:0.0} m do início.";
        if (interruption is not null)
        {
            summary += " (interrompida)";
            ctx.Log.Warn($"a volta foi interrompida pelo jogo: {interruption}");
        }

        ctx.Log.Info(summary);

        if (reached == total && skipped == 0 && interruption is null)
        {
            if (!ctx.State.TryGet<double>("recordeSegundos", out var best) || elapsed.TotalSeconds < best)
            {
                ctx.State.Set("recordeSegundos", elapsed.TotalSeconds);
                ctx.Log.Info($"novo recorde: {elapsed.TotalSeconds:0.0} s.");
            }
        }

        if (!useChat || !ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            return;
        }

        try
        {
            await ctx.Session.Player.ChatAsync(summary, ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para mandar o resumo no chat: {ex.Message}");
        }
    }

    private static async Task StopMovingAsync(ScriptContext ctx)
    {
        // Token próprio: mesmo com a ação cancelada (recarga, Parar, "!parar"), o jogador precisa soltar as teclas.
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await ctx.Session.Player.StopAsync(ct: cleanup.Token);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para soltar o movimento: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            // O jogo não respondeu a tempo; o movimento curto expira sozinho.
        }
    }
}
