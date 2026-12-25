// ThinkLoop — ação principal: o laço de decisão do protagonista ("pensar e reagir").
//
// A cada 250 ms:
// 1. PERCEBER: lê o jogador (vida, posição), os mobs hostis a até 16 m (npc.query, marcador "hostile") e, se houver
//    perception.vision, quais deles o jogador VÊ (linha de visada). Hostil fora de vista só conta se estiver colado.
//    Quem bateu há pouco (entity.damaged) também conta como ameaça, mesmo sem o marcador "hostile" (ex.: um lobo
//    irritado). Sons perigosos chegam pelo handler de sound.played.
// 2. PENSAR: Mind.Decide(...) escolhe o estado (calmo/alerta/fugindo/lutando). Cada troca vira um "pensamento" no
//    log, com o motivo, e o estado vai para o ctx.State (sobrevive ao hot reload).
// 3. AGIR conforme o estado: alerta → olha para a ameaça; fugindo → corre para o lado oposto (pula se travar);
//    lutando → encara e golpeia (tempo de recarga de 0,65 s, como a espada carregada do Minecraft).
//
// "Encurralado": fugindo há mais de 2 s e sem conseguir se afastar (andou menos de 0,4 m no último segundo, ou a
// ameaça continua a menos de 2 m). Aí a decisão vira "lutar".
//
// Sem player.movement / player.look / player.attack, o protagonista continua "pensando" (o log mostra as decisões),
// só não age — cada falta é avisada uma vez.

public sealed class ThinkLoop : ModScript
{
    private static readonly TimeSpan ThinkEvery = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan AttackCooldown = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan MoveBurst = TimeSpan.FromMilliseconds(700);

    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private DateTimeOffset _fleeingSince = DateTimeOffset.MaxValue;
    private DateTimeOffset _lastAttack = DateTimeOffset.MinValue;
    private Vec3? _secondAgoPosition;
    private DateTimeOffset _secondAgoAt = DateTimeOffset.MinValue;
    private double _movedLastSecond = double.PositiveInfinity;

    public override async Task OnStart(ScriptContext ctx)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.Has(CapabilityNames.PlayerQuery))
        {
            ctx.Log.Warn("sem player.query: o protagonista não sabe nem onde está — o exemplo fica parado. "
                         + "No Minecraft, isso vem do lado servidor ou do relé (servidor com o ModBridge).");
            return;
        }

        Mind.State = ctx.State.Get("estado", MindState.Calm);
        Report(ctx, caps, CapabilityNames.NpcQuery, "não enxerga mobs: reage só a golpes e sons");
        Report(ctx, caps, CapabilityNames.PerceptionVision, "não sabe o que está à vista: conta só a distância");
        Report(ctx, caps, CapabilityNames.EventsEntity, "não sente os golpes (entity.damaged)");
        Report(ctx, caps, CapabilityNames.PerceptionHearing, "não ouve sons (sound.played)");
        Report(ctx, caps, CapabilityNames.PlayerLook, "não vira a câmera");
        Report(ctx, caps, CapabilityNames.PlayerMovement, "não foge (só pensa)");
        Report(ctx, caps, CapabilityNames.PlayerAttack, "não golpeia (só pensa)");

        await FindPlayerAsync(ctx);
        ctx.Log.Info($"mente pronta; estado inicial: {Mind.Describe(Mind.State)}.");
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery) || !ctx.Time.Every("pensar", ThinkEvery))
        {
            return;
        }

        if (Mind.PlayerId is null)
        {
            if (ctx.Time.Every("procurarJogador", TimeSpan.FromSeconds(3)))
            {
                await FindPlayerAsync(ctx);
            }

            return;
        }

        try
        {
            await ThinkAsync(ctx);
        }
        catch (ModBridgeException ex) when (ex is CapabilityMissingException or ModBridgeUnavailableException)
        {
            WarnOnce(ctx, "pensar:" + ex.GetType().Name, $"o jogo recusou uma leitura ou ação ({ex.Message}); sigo com o que der.");
        }
        catch (ModBridgeException ex)
        {
            if (ctx.Time.Every("erroPensar", TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Warn($"não consegui pensar direito agora: {ex.Message}");
            }
        }
    }

    public override async Task OnStop(ScriptContext ctx)
    {
        if (ctx.StopReason != ScriptStopReason.Shutdown || !ctx.Session.Capabilities.Has(CapabilityNames.PlayerMovement))
        {
            return;
        }

        // Fim do projeto: solta as teclas (se estava fugindo, o jogador não sai correndo sozinho).
        try
        {
            await ctx.Session.Player.StopAsync(ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Debug($"não deu para soltar o movimento: {ex.Message}");
        }
    }

    private async Task ThinkAsync(ScriptContext ctx)
    {
        var ct = ctx.CancellationToken;
        var me = await ctx.Session.Player.GetLocalAsync(ct);
        if (me.Position is null)
        {
            return;
        }

        TrackMovement(me.Position);
        var health = me.MaxHealth > 0 ? me.HealthFraction : 1.0;
        var threats = await ScanAsync(ctx, me, ct);
        var nearest = threats.Count > 0 ? threats[0] : null;
        var (hurt, _) = Mind.RecentDamage();
        var (dangerSound, _) = Mind.RecentSound();
        var current = Mind.State;
        var cornered = current == MindState.Fleeing
                       && DateTimeOffset.UtcNow - _fleeingSince > TimeSpan.FromSeconds(2)
                       && nearest is not null
                       && (_movedLastSecond < 0.4 || nearest.Distance < 2.0);

        var decision = Mind.Decide(current, new Perceived(health, nearest, threats.Count, hurt, dangerSound, cornered));
        var entered = decision.State != current;
        if (entered)
        {
            Transition(ctx, current, decision);
        }

        await ActAsync(ctx, me, decision.State, nearest, entered, ct);
    }

    private void Transition(ScriptContext ctx, MindState from, Decision decision)
    {
        Mind.State = decision.State;
        ctx.State.Set("estado", decision.State);
        var thoughts = ctx.State.Increment("pensamentos");
        ctx.State.Increment("vezes:" + Mind.Describe(decision.State));
        ctx.Log.Info($"pensamento #{thoughts}: {Mind.Describe(from)} → {Mind.Describe(decision.State)} — {decision.Reason}.");
        _fleeingSince = decision.State == MindState.Fleeing ? DateTimeOffset.UtcNow : DateTimeOffset.MaxValue;
    }

    private async Task<List<Threat>> ScanAsync(ScriptContext ctx, EntityState me, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        var result = new List<Threat>();
        if (!caps.Has(CapabilityNames.NpcQuery))
        {
            return result;
        }

        var npcs = await ctx.Session.Npcs.ListAsync(near: me.Position, radius: Mind.ScanRadius, ct: ct);
        var (hurt, attackerId) = Mind.RecentDamage();
        var dangerous = npcs
            .Where(n => n.Alive && (n.IsHostile || (hurt && n.Id == attackerId)))
            .ToList();
        if (dangerous.Count == 0)
        {
            return result;
        }

        HashSet<string>? visible = null;
        if (caps.Has(CapabilityNames.PerceptionVision) && !string.IsNullOrEmpty(me.Id))
        {
            try
            {
                var report = await ctx.Session.Perception.GetAsync(me.Id, ct);
                visible = report.Seen
                    .Where(s => s.LineOfSight && s.Entity is not null)
                    .Select(s => s.Entity.Id)
                    .ToHashSet(StringComparer.Ordinal);
            }
            catch (ModBridgeException ex)
            {
                WarnOnce(ctx, "visao", $"sem a visão do jogador agora ({ex.Message}): conta só a distância.");
            }
        }

        foreach (var npc in dangerous)
        {
            var distance = npc.DistanceTo(me);
            var seen = visible?.Contains(npc.Id) ?? true;
            if (!seen && distance > Mind.Reach + 1 && npc.Id != attackerId)
            {
                continue; // atrás de uma parede e longe: ainda não preocupa
            }

            var name = string.IsNullOrEmpty(npc.Name) ? npc.Type : npc.Name;
            result.Add(new Threat(npc.Id, name, distance, npc.Position, seen));
        }

        result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return result;
    }

    private async Task ActAsync(ScriptContext ctx, EntityState me, MindState state, Threat? nearest, bool entered, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        var player = ctx.Session.Player;
        var canMove = caps.Has(CapabilityNames.PlayerMovement);
        var canLook = caps.Has(CapabilityNames.PlayerLook);
        var up = Mind.UpAxis(ctx);

        switch (state)
        {
            case MindState.Calm:
            case MindState.Alert when entered:
                if (entered && canMove)
                {
                    await player.StopAsync(ct: ct); // acalmou (ou parou para observar): solta as teclas
                }

                if (state == MindState.Alert)
                {
                    await LookAtDangerAsync(ctx, me, nearest, canLook, up, ct);
                }

                break;

            case MindState.Alert:
                if (ctx.Time.Every("olharAlerta", TimeSpan.FromMilliseconds(600)))
                {
                    await LookAtDangerAsync(ctx, me, nearest, canLook, up, ct);
                }

                break;

            case MindState.Fleeing:
                if (nearest?.Position is null || me.Position is null || !canMove)
                {
                    break;
                }

                var escape = Mind.AwayFrom(me.Position, nearest.Position, 8, up);
                if (canLook)
                {
                    await player.LookAtAsync(Mind.AtEyeLevel(escape, me.Position, up), ct: ct);
                }

                await player.SetMovementAsync(forward: 1, sprint: true, duration: MoveBurst, ct: ct);
                if (_movedLastSecond < 0.3
                    && caps.Has(CapabilityNames.PlayerJump)
                    && ctx.Time.Every("pularFuga", TimeSpan.FromMilliseconds(800)))
                {
                    await player.JumpAsync(ct: ct); // travou na fuga: tenta pular o obstáculo
                }

                break;

            case MindState.Fighting:
                if (nearest is null)
                {
                    break;
                }

                if (canLook)
                {
                    await player.LookAtEntityAsync(nearest.Id, ct: ct);
                }

                if (nearest.Distance <= Mind.Reach)
                {
                    if (caps.Has(CapabilityNames.PlayerAttack) && DateTimeOffset.UtcNow - _lastAttack >= AttackCooldown)
                    {
                        _lastAttack = DateTimeOffset.UtcNow;
                        await player.AttackAsync(nearest.Id, ct: ct);
                        ctx.State.Increment("golpes");
                    }
                }
                else if (canMove)
                {
                    await player.SetMovementAsync(forward: 1, duration: TimeSpan.FromMilliseconds(300), ct: ct); // chega mais perto
                }

                break;
        }
    }

    private static async Task LookAtDangerAsync(ScriptContext ctx, EntityState me, Threat? nearest, bool canLook, string up, CancellationToken ct)
    {
        if (!canLook || me.Position is null)
        {
            return;
        }

        // Prioridade: a ameaça mais próxima; senão, de onde veio o som perigoso.
        var focus = nearest?.Position ?? Mind.RecentSound().Position;
        if (focus is not null)
        {
            await ctx.Session.Player.LookAtAsync(Mind.AtEyeLevel(focus, me.Position, up), ct: ct);
        }
    }

    private void TrackMovement(Vec3 position)
    {
        var now = DateTimeOffset.UtcNow;
        if (_secondAgoPosition is null)
        {
            _secondAgoPosition = position;
            _secondAgoAt = now;
            return;
        }

        if (now - _secondAgoAt >= TimeSpan.FromSeconds(1))
        {
            _movedLastSecond = position.DistanceTo(_secondAgoPosition);
            _secondAgoPosition = position;
            _secondAgoAt = now;
        }
    }

    private static async Task FindPlayerAsync(ScriptContext ctx)
    {
        try
        {
            var me = await ctx.Session.Player.GetLocalAsync(ctx.CancellationToken);
            Mind.PlayerId = me.Id;
            ctx.Log.Info($"protagonista: {me.Describe()}");
        }
        catch (ModBridgeException ex)
        {
            if (ctx.Time.Every("semJogador", TimeSpan.FromSeconds(30)))
            {
                ctx.Log.Warn($"ainda sem jogador no mundo ({ex.Message}).");
            }
        }
    }

    private void Report(ScriptContext ctx, CapabilitySet caps, string capability, string consequence)
    {
        if (!caps.Has(capability))
        {
            WarnOnce(ctx, capability, $"sem {capability}: {consequence}.");
        }
    }

    private void WarnOnce(ScriptContext ctx, string key, string message)
    {
        if (_warned.Add(key))
        {
            ctx.Log.Warn(message);
        }
    }
}
