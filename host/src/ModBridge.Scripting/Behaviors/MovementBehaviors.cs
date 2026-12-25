using System.Diagnostics;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// Leva um ator até um ponto ou até uma entidade. Jogador: olha para o alvo (<c>player.look</c>, se houver) e
/// anda para frente (<c>player.movement</c>). NPC: <c>Npc.MoveTo</c>. Companheiro: <c>ControlCompanion move_to</c>.
/// Distância medida em 3D (o alvo deve estar no "chão" do ator).
/// </summary>
public sealed class GoToBehavior : Behavior
{
    private static readonly TimeSpan PlayerReissue = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan NavReissue = TimeSpan.FromSeconds(2);

    private readonly string? _actorId;
    private readonly Vec3? _targetPosition;
    private readonly string? _targetEntityId;
    private readonly double _tolerance;
    private readonly double _speed;
    private ActorKind _kind;
    private string _id = string.Empty;
    private Vec3? _lastIssuedTarget;
    private long _lastIssueAt;
    private bool _canLook;

    /// <summary>Vai até um ponto.</summary>
    /// <param name="actorId">Ator (nulo = jogador local).</param>
    /// <param name="target">Destino.</param>
    /// <param name="tolerance">Distância (m) que conta como "chegou".</param>
    /// <param name="speed">Multiplicador de velocidade (jogador: &gt; 1.2 corre).</param>
    /// <param name="timeout">Tempo máximo.</param>
    public GoToBehavior(string? actorId, Vec3 target, double tolerance = 1.0, double speed = 1.0, TimeSpan? timeout = null)
        : base($"GoTo({(string.IsNullOrEmpty(actorId) ? "player" : actorId)} → {target?.Format()})")
    {
        ArgumentNullException.ThrowIfNull(target);
        _actorId = actorId;
        _targetPosition = target.Clone();
        _tolerance = Math.Max(0.1, tolerance);
        _speed = speed <= 0 ? 1.0 : speed;
        Timeout = timeout;
    }

    /// <summary>Vai até uma entidade (que pode estar se movendo).</summary>
    public GoToBehavior(string? actorId, string targetEntityId, double tolerance = 2.0, double speed = 1.0, TimeSpan? timeout = null)
        : base($"GoTo({(string.IsNullOrEmpty(actorId) ? "player" : actorId)} → #{targetEntityId})")
    {
        ArgumentException.ThrowIfNullOrEmpty(targetEntityId);
        _actorId = actorId;
        _targetEntityId = targetEntityId;
        _tolerance = Math.Max(0.1, tolerance);
        _speed = speed <= 0 ? 1.0 : speed;
        Timeout = timeout;
    }

    /// <summary>Última distância medida até o alvo.</summary>
    public double LastDistance { get; private set; } = double.PositiveInfinity;

    /// <summary>Tipo do ator, depois de resolvido.</summary>
    public ActorKind Kind => _kind;

    /// <inheritdoc />
    protected override async Task OnStartAsync(ScriptContext ctx)
    {
        var ct = ctx.CancellationToken;
        (_kind, _id) = await Actors.ResolveAsync(ctx, _actorId, ct).ConfigureAwait(false);
        Actors.RequireMovement(ctx.Session.Capabilities, _kind);
        _canLook = ctx.Session.Capabilities.Has(CapabilityNames.PlayerLook);
    }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        var ct = ctx.CancellationToken;
        var target = await ResolveTargetAsync(ctx, ct).ConfigureAwait(false);
        if (target is null)
        {
            return Fail("alvo não encontrado");
        }

        var self = await Actors.GetStateAsync(ctx, _kind, _id, ct).ConfigureAwait(false);
        if (self?.Position is null)
        {
            return Fail("ator não encontrado");
        }

        LastDistance = self.Position.DistanceTo(target);
        if (LastDistance <= _tolerance)
        {
            return BehaviorStatus.Succeeded;
        }

        var session = ctx.Session;
        switch (_kind)
        {
            case ActorKind.Player:
            {
                var playerId = PlayerCommandId();
                var tasks = new List<Task>(2);
                if (_canLook)
                {
                    tasks.Add(session.Player.LookAtAsync(target, playerId, ct: ct));
                }

                if (ShouldReissue(target, PlayerReissue))
                {
                    tasks.Add(session.Player.SetMovementAsync(
                        forward: 1,
                        sprint: _speed > 1.2,
                        duration: TimeSpan.FromSeconds(1),
                        playerId: playerId,
                        ct: ct));
                    MarkIssued(target);
                }

                await Task.WhenAll(tasks).ConfigureAwait(false);
                break;
            }

            case ActorKind.Companion:
                if (ShouldReissue(target, NavReissue))
                {
                    await session.Companions.MoveToAsync(_id, target, _speed, ct).ConfigureAwait(false);
                    MarkIssued(target);
                }

                break;
            default:
                if (ShouldReissue(target, NavReissue))
                {
                    await session.Npcs.MoveToAsync(_id, target, _speed, _tolerance * 0.5, ct).ConfigureAwait(false);
                    MarkIssued(target);
                }

                break;
        }

        return BehaviorStatus.Running;
    }

    /// <inheritdoc />
    protected override async Task OnFinishAsync(ScriptContext ctx, BehaviorStatus status)
    {
        if (string.IsNullOrEmpty(_id) && _kind != ActorKind.Player)
        {
            return;
        }

        using var cleanup = CleanupTokenSource();
        switch (_kind)
        {
            case ActorKind.Player:
                if (_lastIssuedTarget is not null)
                {
                    await ctx.Session.Player.StopAsync(PlayerCommandId(), cleanup.Token).ConfigureAwait(false);
                }

                break;
            case ActorKind.Companion when status != BehaviorStatus.Succeeded:
                await ctx.Session.Companions.StopAsync(_id, cleanup.Token).ConfigureAwait(false);
                break;
        }
    }

    private string? PlayerCommandId() => string.IsNullOrEmpty(_actorId) ? null : _id;

    private async Task<Vec3?> ResolveTargetAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (_targetPosition is not null)
        {
            return _targetPosition;
        }

        var entity = await ctx.Session.FindEntityAsync(_targetEntityId!, ct).ConfigureAwait(false);
        return entity?.Position;
    }

    private bool ShouldReissue(Vec3 target, TimeSpan interval) =>
        _lastIssuedTarget is null
        || _lastIssuedTarget.DistanceTo(target) > _tolerance
        || Stopwatch.GetElapsedTime(_lastIssueAt) > interval;

    private void MarkIssued(Vec3 target)
    {
        _lastIssuedTarget = target.Clone();
        _lastIssueAt = Stopwatch.GetTimestamp();
    }
}

/// <summary>Patrulha: um NPC (ou companheiro/jogador) percorre pontos em ordem, em loop ou uma vez.</summary>
public sealed class PatrolBehavior : Behavior
{
    private readonly string? _actorId;
    private readonly IReadOnlyList<Vec3> _points;
    private readonly double _tolerance;
    private readonly double _speed;
    private readonly TimeSpan _pause;
    private readonly bool _loop;
    private GoToBehavior? _leg;
    private long _pauseUntil;
    private int _failedLegs;

    /// <summary>Cria a patrulha.</summary>
    public PatrolBehavior(
        string? actorId,
        IEnumerable<Vec3> points,
        double tolerance = 1.0,
        double speed = 1.0,
        TimeSpan pause = default,
        bool loop = true)
        : base($"Patrol({(string.IsNullOrEmpty(actorId) ? "player" : actorId)})")
    {
        ArgumentNullException.ThrowIfNull(points);
        _actorId = actorId;
        _points = points.Select(p => p.Clone()).ToList();
        _tolerance = tolerance;
        _speed = speed;
        _pause = pause;
        _loop = loop;
    }

    /// <summary>Índice do ponto atual.</summary>
    public int CurrentIndex { get; private set; }

    /// <summary>Voltas completas.</summary>
    public int Laps { get; private set; }

    /// <summary>Tempo máximo de cada trecho.</summary>
    public TimeSpan LegTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        if (_points.Count == 0)
        {
            return Fail("patrulha sem pontos");
        }

        if (_pauseUntil != 0)
        {
            if (Stopwatch.GetTimestamp() < _pauseUntil)
            {
                return BehaviorStatus.Running;
            }

            _pauseUntil = 0;
        }

        _leg ??= new GoToBehavior(_actorId, _points[CurrentIndex], _tolerance, _speed, LegTimeout);
        var status = await _leg.StepAsync(ctx).ConfigureAwait(false);
        if (status is BehaviorStatus.Running or BehaviorStatus.Pending)
        {
            return BehaviorStatus.Running;
        }

        if (status == BehaviorStatus.Failed)
        {
            _failedLegs++;
            ctx.Log.Debug($"{Name}: trecho {CurrentIndex} falhou: {_leg.FailureReason}");
            if (_failedLegs >= Math.Max(2, _points.Count))
            {
                return Fail($"{_failedLegs} trechos seguidos falharam; último: {_leg.FailureReason}");
            }
        }
        else
        {
            _failedLegs = 0;
        }

        _leg = null;
        CurrentIndex++;
        if (CurrentIndex >= _points.Count)
        {
            Laps++;
            if (!_loop)
            {
                return BehaviorStatus.Succeeded;
            }

            CurrentIndex = 0;
        }

        if (_pause > TimeSpan.Zero)
        {
            _pauseUntil = Stopwatch.GetTimestamp() + (long)(_pause.TotalSeconds * Stopwatch.Frequency);
        }

        return BehaviorStatus.Running;
    }

    /// <inheritdoc />
    protected override async Task OnFinishAsync(ScriptContext ctx, BehaviorStatus status)
    {
        if (_leg is { IsFinished: false } leg)
        {
            await leg.StopAsync(ctx).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// NPC ou companheiro segue uma entidade (padrão: o jogador local). Usa o seguir nativo
/// (<c>companion.control</c> / <c>npc.follow</c>); sem ele, cai para <c>npc.move_to</c> periódico.
/// Roda até ser cancelado; ao terminar, manda parar de seguir.
/// </summary>
public sealed class FollowBehavior : Behavior
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReissueInterval = TimeSpan.FromSeconds(5);

    private readonly string _followerId;
    private readonly string? _targetId;
    private readonly double _minDistance;
    private readonly double _maxDistance;
    private readonly double _speed;
    private ActorKind _kind;
    private string _resolvedTarget = string.Empty;
    private bool _native;
    private long _lastCheck;
    private long _lastIssue;

    /// <summary>Cria o seguir.</summary>
    /// <param name="followerId">NPC ou companheiro.</param>
    /// <param name="targetId">Quem seguir (nulo = jogador local).</param>
    /// <param name="minDistance">Distância mínima (m).</param>
    /// <param name="maxDistance">Distância máxima (m).</param>
    /// <param name="speed">Multiplicador de velocidade.</param>
    public FollowBehavior(string followerId, string? targetId = null, double minDistance = 2, double maxDistance = 16, double speed = 1.0)
        : base($"Follow({followerId} → {(string.IsNullOrEmpty(targetId) ? "player" : targetId)})")
    {
        ArgumentException.ThrowIfNullOrEmpty(followerId);
        _followerId = followerId;
        _targetId = targetId;
        _minDistance = minDistance;
        _maxDistance = Math.Max(minDistance + 0.5, maxDistance);
        _speed = speed <= 0 ? 1.0 : speed;
    }

    /// <summary>Última distância medida entre seguidor e alvo.</summary>
    public double LastDistance { get; private set; } = double.PositiveInfinity;

    /// <inheritdoc />
    protected override async Task OnStartAsync(ScriptContext ctx)
    {
        var ct = ctx.CancellationToken;
        var caps = ctx.Session.Capabilities;
        (_kind, _) = await Actors.ResolveAsync(ctx, _followerId, ct).ConfigureAwait(false);
        if (_kind == ActorKind.Player)
        {
            throw new InvalidOperationException("FollowPlayer é para NPCs e companheiros; para o jogador use GoTo.");
        }

        _resolvedTarget = string.IsNullOrEmpty(_targetId)
            ? await Actors.LocalPlayerIdAsync(ctx, ct).ConfigureAwait(false)
            : _targetId;

        if (_kind == ActorKind.Companion)
        {
            caps.Require(CapabilityNames.CompanionControl);
            _native = true;
        }
        else if (caps.Has(CapabilityNames.NpcFollow))
        {
            _native = true;
        }
        else
        {
            caps.RequireAll(CapabilityNames.NpcQuery, CapabilityNames.NpcMoveTo);
            _native = false;
        }

        if (_native)
        {
            await IssueFollowAsync(ctx, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        if (_lastCheck != 0 && Stopwatch.GetElapsedTime(_lastCheck) < CheckInterval)
        {
            return BehaviorStatus.Running;
        }

        _lastCheck = Stopwatch.GetTimestamp();
        var ct = ctx.CancellationToken;
        var follower = await Actors.GetStateAsync(ctx, _kind, _followerId, ct).ConfigureAwait(false);
        if (follower is null)
        {
            return Fail("seguidor sumiu");
        }

        var target = await ctx.Session.FindEntityAsync(_resolvedTarget, ct).ConfigureAwait(false);
        if (target?.Position is null)
        {
            // Alvo fora do alcance por enquanto: continua tentando.
            return BehaviorStatus.Running;
        }

        LastDistance = follower.DistanceTo(target);
        if (_native)
        {
            if (LastDistance > _maxDistance * 2 && Stopwatch.GetElapsedTime(_lastIssue) > ReissueInterval)
            {
                await IssueFollowAsync(ctx, ct).ConfigureAwait(false);
            }
        }
        else if (LastDistance > _maxDistance
                 || (LastDistance > _minDistance && Stopwatch.GetElapsedTime(_lastIssue) > ReissueInterval))
        {
            await ctx.Session.Npcs.MoveToAsync(_followerId, target.Position, _speed, _minDistance, ct)
                .ConfigureAwait(false);
            _lastIssue = Stopwatch.GetTimestamp();
        }

        return BehaviorStatus.Running;
    }

    /// <inheritdoc />
    protected override async Task OnFinishAsync(ScriptContext ctx, BehaviorStatus status)
    {
        if (!_native)
        {
            return;
        }

        using var cleanup = CleanupTokenSource();
        if (_kind == ActorKind.Companion)
        {
            await ctx.Session.Companions.StopAsync(_followerId, cleanup.Token).ConfigureAwait(false);
        }
        else
        {
            await ctx.Session.Npcs.StopFollowingAsync(_followerId, cleanup.Token).ConfigureAwait(false);
        }
    }

    private async Task IssueFollowAsync(ScriptContext ctx, CancellationToken ct)
    {
        if (_kind == ActorKind.Companion)
        {
            await ctx.Session.Companions
                .FollowAsync(_followerId, _resolvedTarget, _minDistance, _maxDistance, _speed, ct)
                .ConfigureAwait(false);
        }
        else
        {
            await ctx.Session.Npcs
                .FollowAsync(_followerId, _resolvedTarget, _minDistance, _maxDistance, _speed, ct)
                .ConfigureAwait(false);
        }

        _lastIssue = Stopwatch.GetTimestamp();
    }
}

/// <summary>Movimento relativo do jogador por um tempo (frente/lado), depois solta (<c>player.movement</c>).</summary>
public sealed class MoveBehavior : Behavior
{
    private readonly float _forward;
    private readonly float _strafe;
    private readonly TimeSpan _duration;
    private readonly bool _sprint;
    private readonly string? _playerId;
    private bool _issued;

    /// <summary>Cria o movimento.</summary>
    public MoveBehavior(float forward, float strafe, TimeSpan duration, bool sprint = false, string? playerId = null)
        : base($"Move(f={forward:0.##}, s={strafe:0.##}, {duration.TotalMilliseconds:0} ms)")
    {
        _forward = forward;
        _strafe = strafe;
        _duration = duration;
        _sprint = sprint;
        _playerId = playerId;
    }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        if (!_issued)
        {
            ctx.Session.Capabilities.Require(CapabilityNames.PlayerMovement);
            await ctx.Session.Player.SetMovementAsync(
                _forward,
                _strafe,
                _sprint,
                sneak: false,
                duration: _duration,
                playerId: _playerId,
                ct: ctx.CancellationToken).ConfigureAwait(false);
            _issued = true;
        }

        return Elapsed >= _duration ? BehaviorStatus.Succeeded : BehaviorStatus.Running;
    }

    /// <inheritdoc />
    protected override async Task OnFinishAsync(ScriptContext ctx, BehaviorStatus status)
    {
        if (!_issued)
        {
            return;
        }

        using var cleanup = CleanupTokenSource();
        await ctx.Session.Player.StopAsync(_playerId, cleanup.Token).ConfigureAwait(false);
    }
}

/// <summary>Gira a câmera do jogador (graus, relativo) (<c>player.look</c>).</summary>
public sealed class TurnBehavior : Behavior
{
    private readonly float _yawDelta;
    private readonly float _pitchDelta;
    private readonly string? _playerId;

    /// <summary>Cria o giro.</summary>
    public TurnBehavior(float yawDelta, float pitchDelta = 0, string? playerId = null)
        : base($"Turn({yawDelta:0.#}°)")
    {
        _yawDelta = yawDelta;
        _pitchDelta = pitchDelta;
        _playerId = playerId;
    }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        ctx.Session.Capabilities.Require(CapabilityNames.PlayerLook);
        await ctx.Session.Player.TurnAsync(_yawDelta, _pitchDelta, _playerId, ct: ctx.CancellationToken).ConfigureAwait(false);
        return BehaviorStatus.Succeeded;
    }
}
