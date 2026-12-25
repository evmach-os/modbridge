using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// Biblioteca de comandos de um script (<c>ctx.Commands</c>): fábricas de comportamentos reutilizáveis e o
/// agendador que os executa a cada tick, depois de <see cref="IModScript.OnTick"/>.
/// <code>
/// var c = ctx.Commands;
/// c.Run(c.Sequence(c.GoTo(null, destino), c.Wait(500), c.Do(x =&gt; x.Session.Player.JumpAsync())));
/// c.Run(c.Patrol(npcId, pontos), slot: "guarda");
/// </code>
/// Só usa a API genérica; cada comportamento confere as capacidades que precisa e, se faltar alguma, termina
/// com falha (aviso no log) em vez de derrubar o script.
/// </summary>
public sealed class CommandLibrary
{
    private readonly ScriptContext _ctx;
    private readonly object _lock = new();
    private readonly List<Behavior> _running = [];
    private readonly Dictionary<string, Behavior> _slots = new(StringComparer.Ordinal);

    internal CommandLibrary(ScriptContext ctx)
    {
        _ctx = ctx;
    }

    /// <summary>Comportamentos em execução (cópia).</summary>
    public IReadOnlyList<Behavior> Running
    {
        get
        {
            lock (_lock)
            {
                return _running.ToList();
            }
        }
    }

    /// <summary>Há algum comportamento na lista (para o host decidir se entrega eventos)?</summary>
    internal bool HasRunning
    {
        get
        {
            lock (_lock)
            {
                return _running.Count > 0;
            }
        }
    }

    // ------------------------------------------------------------------ agendador

    /// <summary>
    /// Agenda um comportamento (começa no próximo tick). Com <paramref name="slot"/>, cancela o que estiver
    /// ocupando o mesmo slot (ex.: <c>"movimento"</c>) — a limpeza do antigo roda antes do novo começar.
    /// </summary>
    public T Run<T>(T behavior, string? slot = null)
        where T : Behavior
    {
        ArgumentNullException.ThrowIfNull(behavior);
        lock (_lock)
        {
            if (slot is not null)
            {
                if (_slots.TryGetValue(slot, out var previous) && !ReferenceEquals(previous, behavior))
                {
                    previous.Cancel();
                }

                _slots[slot] = behavior;
            }

            if (!_running.Contains(behavior))
            {
                _running.Add(behavior);
            }
        }

        return behavior;
    }

    /// <summary>Cancela o comportamento do slot. Falso se o slot estava vazio.</summary>
    public bool Cancel(string slot)
    {
        lock (_lock)
        {
            if (_slots.Remove(slot, out var behavior))
            {
                behavior.Cancel();
                return true;
            }

            return false;
        }
    }

    /// <summary>Pede o cancelamento de todos (processado no próximo tick).</summary>
    public void CancelAll()
    {
        lock (_lock)
        {
            foreach (var b in _running)
            {
                b.Cancel();
            }

            _slots.Clear();
        }
    }

    /// <summary>Há algo rodando no slot?</summary>
    public bool IsRunning(string slot)
    {
        lock (_lock)
        {
            return _slots.TryGetValue(slot, out var b) && !b.IsFinished && !b.IsCancelRequested;
        }
    }

    /// <summary>Comportamento do slot (ou nulo).</summary>
    public Behavior? Get(string slot)
    {
        lock (_lock)
        {
            return _slots.GetValueOrDefault(slot);
        }
    }

    /// <summary>
    /// Avança todos os comportamentos um tick (cancelados primeiro, para a limpeza deles vir antes). O host
    /// chama isto depois de cada <see cref="IModScript.OnTick"/>; fora do host, chame você mesmo.
    /// </summary>
    public async Task TickAsync()
    {
        Behavior[] snapshot;
        lock (_lock)
        {
            if (_running.Count == 0)
            {
                return;
            }

            snapshot = [.. _running];
        }

        foreach (var b in snapshot)
        {
            if (b.IsCancelRequested && !b.IsFinished)
            {
                await b.StopAsync(_ctx).ConfigureAwait(false);
            }
        }

        foreach (var b in snapshot)
        {
            if (!b.IsFinished)
            {
                await b.StepAsync(_ctx).ConfigureAwait(false);
            }
        }

        Prune();
    }

    /// <summary>Entrega um evento aos comportamentos em execução.</summary>
    public async Task DispatchEventAsync(GameEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        Behavior[] snapshot;
        lock (_lock)
        {
            if (_running.Count == 0)
            {
                return;
            }

            snapshot = [.. _running];
        }

        foreach (var b in snapshot)
        {
            await b.DeliverEventAsync(_ctx, e).ConfigureAwait(false);
        }
    }

    /// <summary>Para todos agora (rodando a limpeza de cada um). Usado pelo host ao descarregar o script.</summary>
    public async Task StopAllAsync()
    {
        Behavior[] snapshot;
        lock (_lock)
        {
            snapshot = [.. _running];
            _running.Clear();
            _slots.Clear();
        }

        foreach (var b in snapshot)
        {
            try
            {
                await b.StopAsync(_ctx).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _ctx.Log.Debug($"{b.Name}: erro ao parar: {ex.Message}");
            }
        }
    }

    // ------------------------------------------------------------------ fábricas

    /// <summary>Espera um tempo.</summary>
    public Behavior Wait(TimeSpan duration) => new WaitBehavior(duration);

    /// <summary>Espera um tempo (ms).</summary>
    public Behavior Wait(int milliseconds) => new WaitBehavior(TimeSpan.FromMilliseconds(milliseconds));

    /// <summary>Espera uma condição.</summary>
    public Behavior WaitUntil(Func<ScriptContext, Task<bool>> condition, TimeSpan? timeout = null) =>
        new WaitUntilBehavior(condition, timeout);

    /// <summary>Executa uma ação uma vez.</summary>
    public Behavior Do(Func<ScriptContext, Task> action, string? name = null) => new ActionBehavior(action, name);

    /// <summary>Executa uma ação síncrona uma vez.</summary>
    public Behavior Do(Action<ScriptContext> action, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        return new ActionBehavior(
            ctx =>
            {
                action(ctx);
                return Task.CompletedTask;
            },
            name);
    }

    /// <summary>Passos em ordem (falha no primeiro que falhar).</summary>
    public Behavior Sequence(params Behavior[] steps) => new SequenceBehavior(steps);

    /// <summary>Passos em ordem.</summary>
    public Behavior Sequence(IEnumerable<Behavior> steps, bool continueOnFailure = false) =>
        new SequenceBehavior(steps, continueOnFailure);

    /// <summary>Vários juntos; termina quando todos terminam.</summary>
    public Behavior All(params Behavior[] behaviors) => new ParallelBehavior(behaviors);

    /// <summary>Repete (negativo = para sempre).</summary>
    public Behavior Repeat(Func<Behavior> factory, int times = -1) => new RepeatBehavior(factory, times);

    /// <summary>
    /// Vai até um ponto. <paramref name="actorId"/> nulo = jogador local; NPC e companheiro usam a navegação
    /// do jogo.
    /// </summary>
    public GoToBehavior GoTo(string? actorId, Vec3 target, double tolerance = 1.0, double speed = 1.0, TimeSpan? timeout = null) =>
        new(actorId, target, tolerance, speed, timeout);

    /// <summary>Vai até uma entidade (alvo móvel).</summary>
    public GoToBehavior GoToEntity(string? actorId, string targetEntityId, double tolerance = 2.0, double speed = 1.0, TimeSpan? timeout = null) =>
        new(actorId, targetEntityId, tolerance, speed, timeout);

    /// <summary>Patrulha entre pontos (em loop por padrão).</summary>
    public PatrolBehavior Patrol(
        string npcId,
        IEnumerable<Vec3> points,
        double tolerance = 1.0,
        double speed = 1.0,
        TimeSpan pause = default,
        bool loop = true) =>
        new(npcId, points, tolerance, speed, pause, loop);

    /// <summary>NPC ou companheiro segue o jogador (ou <paramref name="targetId"/>) até ser cancelado.</summary>
    public FollowBehavior FollowPlayer(
        string npcOrCompanionId,
        string? targetId = null,
        double minDistance = 2,
        double maxDistance = 16,
        double speed = 1.0) =>
        new(npcOrCompanionId, targetId, minDistance, maxDistance, speed);

    /// <summary>Reage a sons ouvidos por <paramref name="observerId"/> (nulo = jogador local).</summary>
    public ReactToSoundBehavior ReactToSound(
        string? observerId,
        Func<HeardSound, bool>? filter,
        Func<ScriptContext, HeardSound, Task> reaction,
        TimeSpan? cooldown = null,
        TimeSpan? pollInterval = null) =>
        new(observerId, filter, reaction, cooldown, pollInterval);

    /// <summary>Movimento relativo do jogador por um tempo.</summary>
    public MoveBehavior Move(float forward, float strafe = 0, TimeSpan? duration = null, bool sprint = false, string? playerId = null) =>
        new(forward, strafe, duration ?? TimeSpan.FromSeconds(1), sprint, playerId);

    /// <summary>Gira a câmera do jogador (graus).</summary>
    public TurnBehavior Turn(float yawDelta, float pitchDelta = 0, string? playerId = null) =>
        new(yawDelta, pitchDelta, playerId);

    private void Prune()
    {
        lock (_lock)
        {
            _running.RemoveAll(b => b.IsFinished);
            List<string>? stale = null;
            foreach (var kv in _slots)
            {
                if (kv.Value.IsFinished)
                {
                    (stale ??= []).Add(kv.Key);
                }
            }

            if (stale is not null)
            {
                foreach (var key in stale)
                {
                    _slots.Remove(key);
                }
            }
        }
    }
}
