using System.Diagnostics;
using System.Globalization;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>
/// Reage a sons ouvidos por um observador. Fonte principal: a percepção do jogo (<c>perception.hearing</c>:
/// <c>GetPerception</c> periódico e eventos <c>perception.changed</c>). Se a sessão não tiver audição para esse
/// observador, usa os eventos <c>sound.played</c> dentro de <see cref="FallbackHearingRange"/> metros.
/// Sons já presentes na primeira leitura não disparam reação. Roda até ser cancelado.
/// </summary>
public sealed class ReactToSoundBehavior : Behavior
{
    private const int MaxRemembered = 256;

    private readonly string? _observerId;
    private readonly Func<HeardSound, bool>? _filter;
    private readonly Func<ScriptContext, HeardSound, Task> _reaction;
    private readonly TimeSpan _cooldown;
    private readonly TimeSpan _pollInterval;
    private readonly HashSet<string> _seenKeys = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenOrder = new();
    private string _observer = string.Empty;
    private ActorKind _observerKind;
    private bool _usePerception;
    private bool _baselineDone;
    private long _lastPoll;
    private long _lastReaction;
    private long _lastPositionRead;
    private Vec3? _observerPosition;
    private bool _reacting;

    /// <summary>Cria a reação.</summary>
    /// <param name="observerId">Quem ouve (nulo = jogador local).</param>
    /// <param name="filter">Quais sons interessam (nulo = todos).</param>
    /// <param name="reaction">O que fazer (roda no tick do script, um de cada vez).</param>
    /// <param name="cooldown">Intervalo mínimo entre reações (padrão 2 s).</param>
    /// <param name="pollInterval">Intervalo de consulta da percepção (padrão 250 ms).</param>
    public ReactToSoundBehavior(
        string? observerId,
        Func<HeardSound, bool>? filter,
        Func<ScriptContext, HeardSound, Task> reaction,
        TimeSpan? cooldown = null,
        TimeSpan? pollInterval = null)
        : base($"ReactToSound({(string.IsNullOrEmpty(observerId) ? "player" : observerId)})")
    {
        _observerId = observerId;
        _filter = filter;
        _reaction = reaction ?? throw new ArgumentNullException(nameof(reaction));
        _cooldown = cooldown ?? TimeSpan.FromSeconds(2);
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
    }

    /// <summary>Alcance (m) usado no modo de eventos <c>sound.played</c>.</summary>
    public double FallbackHearingRange { get; set; } = 16;

    /// <summary>Reações disparadas.</summary>
    public int ReactionCount { get; private set; }

    /// <summary>Usando a percepção do jogo (verdadeiro) ou eventos <c>sound.played</c> (falso)?</summary>
    public bool UsesPerception => _usePerception;

    /// <inheritdoc />
    protected override async Task OnStartAsync(ScriptContext ctx)
    {
        var ct = ctx.CancellationToken;
        (_observerKind, _observer) = await Actors.ResolveAsync(ctx, _observerId, ct).ConfigureAwait(false);
        _usePerception = ctx.Session.Capabilities.Has(CapabilityNames.PerceptionHearing);
        if (!_usePerception)
        {
            _baselineDone = true;
            ctx.Log.Debug($"{Name}: sessão sem perception.hearing; usando eventos sound.played.");
        }
    }

    /// <inheritdoc />
    protected override async Task<BehaviorStatus> OnTickAsync(ScriptContext ctx)
    {
        var ct = ctx.CancellationToken;
        if (_usePerception)
        {
            if (_lastPoll == 0 || Stopwatch.GetElapsedTime(_lastPoll) >= _pollInterval)
            {
                _lastPoll = Stopwatch.GetTimestamp();
                PerceptionReport report;
                try
                {
                    report = await ctx.Session.Perception.GetAsync(_observer, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is CapabilityMissingException or ModBridgeNotFoundException
                                               or ModBridgeInvalidArgumentException)
                {
                    // O jogo não dá percepção para este observador (ex.: jogadores): cai para sound.played.
                    _usePerception = false;
                    _baselineDone = true;
                    ctx.Log.Debug($"{Name}: percepção indisponível para {_observer} ({ex.Message}); usando sound.played.");
                    return BehaviorStatus.Running;
                }

                await ConsiderReportAsync(ctx, report).ConfigureAwait(false);
            }
        }
        else if (_lastPositionRead == 0 || Stopwatch.GetElapsedTime(_lastPositionRead) >= TimeSpan.FromMilliseconds(500))
        {
            _lastPositionRead = Stopwatch.GetTimestamp();
            var self = await Actors.GetStateAsync(ctx, _observerKind, _observer, ct).ConfigureAwait(false);
            if (self?.Position is not null)
            {
                _observerPosition = self.Position;
            }
        }

        return BehaviorStatus.Running;
    }

    /// <inheritdoc />
    protected override async Task OnEventAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.Is(EventTypes.PerceptionChanged) && e.SourceId == _observer && e.Perception is { } report)
        {
            await ConsiderReportAsync(ctx, report).ConfigureAwait(false);
            return;
        }

        if (!_usePerception && e.Is(EventTypes.SoundPlayed))
        {
            var sound = e.ToHeardSound(_observerPosition);
            if (sound is null || (sound.Source is not null && sound.Source.Id == _observer))
            {
                return;
            }

            if (_observerPosition is not null && sound.Position is not null && sound.Distance > FallbackHearingRange)
            {
                return;
            }

            await ConsiderAsync(ctx, sound).ConfigureAwait(false);
        }
    }

    private async Task ConsiderReportAsync(ScriptContext ctx, PerceptionReport report)
    {
        if (!_baselineDone)
        {
            foreach (var h in report.Heard)
            {
                Remember(KeyOf(h));
            }

            _baselineDone = true;
            return;
        }

        foreach (var h in report.Heard)
        {
            await ConsiderAsync(ctx, h).ConfigureAwait(false);
        }
    }

    private async Task ConsiderAsync(ScriptContext ctx, HeardSound sound)
    {
        if (!Remember(KeyOf(sound)))
        {
            return;
        }

        if (_filter is not null && !_filter(sound))
        {
            return;
        }

        if (_lastReaction != 0 && Stopwatch.GetElapsedTime(_lastReaction) < _cooldown)
        {
            return;
        }

        if (_reacting)
        {
            return;
        }

        _lastReaction = Stopwatch.GetTimestamp();
        ReactionCount++;
        _reacting = true;
        try
        {
            await _reaction(ctx, sound).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
        {
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"{Name}: reação falhou: {ex.Message}");
        }
        catch (Exception ex)
        {
            ctx.ReportError($"{Name} (reação)", ex);
        }
        finally
        {
            _reacting = false;
        }
    }

    private bool Remember(string key)
    {
        if (!_seenKeys.Add(key))
        {
            return false;
        }

        _seenOrder.Enqueue(key);
        while (_seenOrder.Count > MaxRemembered)
        {
            _seenKeys.Remove(_seenOrder.Dequeue());
        }

        return true;
    }

    private static string KeyOf(HeardSound h)
    {
        var p = h.Position;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{h.Sound}|{h.TimestampMs}|{p?.X:0.0}|{p?.Y:0.0}|{p?.Z:0.0}|{h.Source?.Id}");
    }
}
