using System.Collections.Concurrent;
using ModBridge.Sdk;

namespace ModBridge.Scripting.Minecraft;

/// <summary>
/// Memória curta do combate de uma sessão, pelos eventos do jogo: quem bateu em quem (<c>entity.damaged</c>: source =
/// vítima, target = atacante) e em quem cada mob mira (<c>entity.target_changed</c>: source = mob, target = alvo; vazio
/// = nenhum). A percepção do parceiro usa para "dono atacado recentemente", "quem bateu" e "mirando em quem" (junto com
/// o alvo que vem no estado de cada mob). Guarda só alguns segundos; um mob que morre (<c>entity.died</c>) é esquecido.
/// <para>
/// Uma por sessão (<see cref="For(string)"/>); a percepção liga sozinha uma assinatura de eventos em segundo plano
/// (<see cref="EnsureListening"/>). Um projeto também pode alimentar à mão com <see cref="Observe(GameEvent)"/> (ex.:
/// de um handler de evento) — repetir o mesmo evento não muda nada.
/// </para>
/// </summary>
public sealed class CombatMemory
{
    /// <summary>Quanto tempo um ataque vale como "recente" para a característica de atacado (5 s).</summary>
    public static readonly TimeSpan RecentAttack = TimeSpan.FromSeconds(5);

    /// <summary>Quanto tempo lembrar quem bateu (para escolher a ameaça) (8 s).</summary>
    public static readonly TimeSpan AttackerMemory = TimeSpan.FromSeconds(8);

    /// <summary>Quanto tempo vale um <c>entity.target_changed</c> sem o estado confirmar (3 s).</summary>
    public static readonly TimeSpan TargetMemory = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan Forget = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryListen = TimeSpan.FromSeconds(10);
    private static readonly ConcurrentDictionary<string, CombatMemory> s_sessions = new(StringComparer.Ordinal);

    private readonly object _sync = new();
    private readonly Dictionary<string, Hit> _lastHitOn = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Aim> _targets = new(StringComparer.Ordinal);
    private Task? _listening;
    private DateTimeOffset _retryAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSweep = DateTimeOffset.MinValue;

    /// <summary>A memória da sessão <paramref name="sessionId"/> (criada na primeira vez).</summary>
    public static CombatMemory For(string sessionId) =>
        s_sessions.GetOrAdd(sessionId ?? string.Empty, _ => new CombatMemory());

    /// <summary>Registra um evento de combate (os outros tipos são ignorados).</summary>
    public void Observe(GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var at = e.TimestampMs > 0 ? e.Timestamp : DateTimeOffset.UtcNow;
        Observe(e.Type, e.SourceId, e.TargetId, at);
    }

    /// <summary>
    /// Registra um evento pelos campos: <paramref name="type"/> (<c>entity.damaged</c>, <c>entity.target_changed</c>
    /// ou <c>entity.died</c>), <paramref name="sourceId"/> e <paramref name="targetId"/> como no evento.
    /// </summary>
    public void Observe(string type, string? sourceId, string? targetId, DateTimeOffset at)
    {
        if (string.IsNullOrEmpty(sourceId))
        {
            return;
        }

        lock (_sync)
        {
            switch (type)
            {
                case EventTypes.EntityDamaged:
                    // Só dano COM atacante (queda, fogo, afogamento não são "ataque").
                    if (!string.IsNullOrEmpty(targetId) && targetId != sourceId
                        && (!_lastHitOn.TryGetValue(sourceId, out var previous) || previous.At <= at))
                    {
                        _lastHitOn[sourceId] = new Hit(targetId, at);
                    }

                    break;
                case EventTypes.EntityTargetChanged:
                    _targets[sourceId] = new Aim(string.IsNullOrEmpty(targetId) ? null : targetId, at);
                    break;
                case EventTypes.EntityDied:
                    _targets.Remove(sourceId);
                    break;
            }

            Sweep(at);
        }
    }

    /// <summary>
    /// O último ataque (dano com atacante) em <paramref name="victimId"/> até <paramref name="maxAge"/> antes de
    /// <paramref name="now"/>: (atacante, quando). Nulo = nenhum.
    /// </summary>
    public (string AttackerId, DateTimeOffset At)? LastHitOn(string? victimId, DateTimeOffset now, TimeSpan maxAge)
    {
        if (string.IsNullOrEmpty(victimId))
        {
            return null;
        }

        lock (_sync)
        {
            return _lastHitOn.TryGetValue(victimId, out var hit) && now - hit.At <= maxAge ? (hit.AttackerId, hit.At) : null;
        }
    }

    /// <summary>
    /// O alvo de <paramref name="mobId"/> pelo último <c>entity.target_changed</c> (até <paramref name="maxAge"/>):
    /// <c>found</c> falso = nenhum evento recente; <c>targetId</c> nulo = o mob largou o alvo.
    /// </summary>
    public bool TryGetTarget(string mobId, DateTimeOffset now, TimeSpan maxAge, out string? targetId)
    {
        lock (_sync)
        {
            if (_targets.TryGetValue(mobId, out var aim) && now - aim.At <= maxAge)
            {
                targetId = aim.TargetId;
                return true;
            }
        }

        targetId = null;
        return false;
    }

    /// <summary>Esquece tudo.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            _lastHitOn.Clear();
            _targets.Clear();
        }
    }

    /// <summary>
    /// Liga (se ainda não estiver ligada) a assinatura de <c>entity.damaged</c>, <c>entity.target_changed</c> e
    /// <c>entity.died</c> da sessão do <paramref name="ctx"/>, em segundo plano, até o script parar
    /// (<c>ctx.CancellationToken</c>). Sem a capacidade <c>events.entity</c>, não faz nada (a percepção usa só o
    /// estado). Uma falha tenta de novo depois de 10 s.
    /// </summary>
    internal void EnsureListening(ScriptContext ctx)
    {
        var session = ctx.Session;
        if (!session.Capabilities.Has(CapabilityNames.EventsEntity))
        {
            return;
        }

        lock (_sync)
        {
            var now = DateTimeOffset.UtcNow;
            if ((_listening is { IsCompleted: false }) || now < _retryAt || ctx.CancellationToken.IsCancellationRequested)
            {
                return;
            }

            _retryAt = now + RetryListen;
            var ct = ctx.CancellationToken;
            _listening = Task.Run(() => ListenAsync(session, ct), CancellationToken.None);
        }
    }

    private async Task ListenAsync(GameSession session, CancellationToken ct)
    {
        var filter = EventFilter.ForTypes(EventTypes.EntityDamaged, EventTypes.EntityTargetChanged, EventTypes.EntityDied);
        try
        {
            await foreach (var e in session.SubscribeAsync(filter, ct).ConfigureAwait(false))
            {
                Observe(e);
            }
        }
        catch (OperationCanceledException)
        {
            // O script parou: o próximo tique (de outro contexto) liga de novo.
        }
        catch (Exception)
        {
            // Sessão caiu ou o bridge recusou: a percepção segue só com o estado; tenta de novo depois.
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        if (now - _lastSweep < Forget)
        {
            return;
        }

        _lastSweep = now;
        foreach (var key in _lastHitOn.Where(kv => now - kv.Value.At > Forget).Select(kv => kv.Key).ToList())
        {
            _lastHitOn.Remove(key);
        }

        foreach (var key in _targets.Where(kv => now - kv.Value.At > Forget).Select(kv => kv.Key).ToList())
        {
            _targets.Remove(key);
        }
    }

    private readonly record struct Hit(string AttackerId, DateTimeOffset At);

    private readonly record struct Aim(string? TargetId, DateTimeOffset At);
}
