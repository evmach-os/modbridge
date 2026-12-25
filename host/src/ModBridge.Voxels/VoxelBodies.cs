using System.Collections.Concurrent;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Voxels;

/// <summary>
/// O resultado de uma primitiva (quebrar, pôr, andar, fabricar): sucesso, o motivo da falha (o do jogo:
/// <c>too_far</c>, <c>missing_tool</c>, <c>protected</c>, <c>stuck</c>...) e os dados do evento de fim.
/// </summary>
/// <param name="Success">Deu certo.</param>
/// <param name="Reason">Na falha, o motivo do jogo (ou <c>timeout</c>/<c>error</c> do host).</param>
/// <param name="Data">Os dados do evento/resposta.</param>
/// <param name="Message">Texto do erro, quando veio de uma exceção.</param>
public sealed record BodyResult(bool Success, string? Reason, IReadOnlyDictionary<string, Value> Data, string? Message = null)
{
    private static readonly IReadOnlyDictionary<string, Value> Empty = new Dictionary<string, Value>();

    /// <summary>Deu certo, sem dados.</summary>
    public static BodyResult Ok() => new(true, null, Empty);

    /// <summary>Falhou com um motivo.</summary>
    public static BodyResult Fail(string reason, string? message = null) => new(false, reason, Empty, message);

    /// <summary>Um texto dos dados (nulo se não tem).</summary>
    public string? Text(string key) => Data.TryGetValue(key, out var v) ? v.AsString() : null;

    /// <summary>Um número dos dados.</summary>
    public double? Number(string key) => Data.TryGetValue(key, out var v) ? v.AsDouble() : null;

    /// <summary>Um booleano dos dados.</summary>
    public bool? Flag(string key) => Data.TryGetValue(key, out var v) ? v.AsBool() : null;

    /// <summary>O motivo é este (ou começa com ele).</summary>
    public bool Is(string reason) => Reason is { } r && r.StartsWith(reason, StringComparison.Ordinal);

    /// <summary>
    /// O que caiu (<c>drop</c>: <c>"id xN"</c>, vários separados por vírgula — ex.: <c>"minecraft:gravel x1, minecraft:flint x1"</c>).
    /// </summary>
    public IReadOnlyList<(string Id, int Count)> Drops
    {
        get
        {
            var text = Text("drop");
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }

            var list = new List<(string, int)>();
            foreach (var entry in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = entry.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0)
                {
                    continue;
                }

                var count = 1;
                if (parts.Length > 1 && parts[^1].StartsWith('x') && int.TryParse(parts[^1][1..], out var n))
                {
                    count = n;
                }

                list.Add((parts[0], count));
            }

            return list;
        }
    }

    /// <inheritdoc />
    public override string ToString() => Success ? "ok" : $"falhou: {Reason}{(Message is null ? string.Empty : $" ({Message})")}";
}

/// <summary>
/// Um corpo que age no mundo de blocos só com as primitivas do jogo. Há dois: o do parceiro (<see cref="CompanionBody"/>)
/// e o do próprio jogador (<see cref="PlayerBody"/>, piloto automático). Os comportamentos do <see cref="VoxelWorker"/>
/// valem para os dois.
/// </summary>
public interface IVoxelBody : IAsyncDisposable
{
    /// <summary>A sessão.</summary>
    GameSession Session { get; }

    /// <summary>O id da entidade.</summary>
    string Id { get; }

    /// <summary>Alcance das mãos (m, dos olhos ao centro do bloco).</summary>
    double Reach { get; }

    /// <summary>Onde estão os pés agora (nulo = sumiu).</summary>
    Task<EntityState?> StateAsync(CancellationToken ct);

    /// <summary>Quebra um bloco ao alcance.</summary>
    Task<BodyResult> BreakAsync(Cell cell, bool collect, CancellationToken ct);

    /// <summary>
    /// Quebra um bloco só para ABRIR PASSAGEM: sem a ferramenta certa vale assim mesmo (mais devagar, sem drop) e, com
    /// <paramref name="allowBuilding"/>, também o que é de construção (senão <c>protected</c>). Padrão: o mesmo do
    /// <see cref="BreakAsync"/>.
    /// </summary>
    Task<BodyResult> BreakPathAsync(Cell cell, bool allowBuilding, CancellationToken ct) => BreakAsync(cell, true, ct);

    /// <summary>Põe bloco na célula onde está pisando (pula e sobe em torre)?</summary>
    bool CanPillar => false;

    /// <summary>Põe um bloco que carrega na célula, encostado na face <paramref name="face"/> do apoio (nulo = a melhor).</summary>
    Task<BodyResult> PlaceAsync(Cell cell, string block, string? face, CancellationToken ct);

    /// <summary>Anda pelos pontos, sem procurar caminho.</summary>
    Task<BodyResult> WalkAsync(IReadOnlyList<Vec3> points, double arrive, CancellationToken ct);

    /// <summary>O que carrega.</summary>
    Task<InventoryState> InventoryAsync(CancellationToken ct);

    /// <summary>Fabrica pela receita do jogo.</summary>
    Task<BodyResult> CraftAsync(string item, int count, CancellationToken ct);

    /// <summary>
    /// Funde na fornalha (a que está perto ou a que carrega) até sair <paramref name="count"/> de <paramref name="item"/>
    /// (o RESULTADO: barra de ferro), com o material e o combustível que carrega. Corpo que não funde: falha
    /// <c>unsupported</c>.
    /// </summary>
    Task<BodyResult> SmeltAsync(string item, int count, CancellationToken ct) =>
        Task.FromResult(BodyResult.Fail("unsupported", "este corpo não usa a fornalha"));

    /// <summary>
    /// Entrega <paramref name="count"/> de <paramref name="item"/> (0 = a pilha) a uma entidade; <paramref name="drop"/> = solta
    /// no pé dela em vez de pôr no inventário (protocolo 1.8). Corpo que não entrega: falha <c>unsupported</c>.
    /// </summary>
    Task<BodyResult> GiveAsync(string targetId, string item, int count, bool drop, CancellationToken ct) =>
        Task.FromResult(BodyResult.Fail("unsupported", "este corpo não entrega itens"));

    /// <summary>Para o que estiver fazendo.</summary>
    Task StopAsync(CancellationToken ct);
}

/// <summary>Constantes e fábricas dos corpos.</summary>
public static class VoxelBodies
{
    /// <summary>Altura dos olhos acima dos pés (m), igual para jogador e parceiro.</summary>
    public const double EyeHeight = 1.62;

    /// <summary>Alcance das mãos padrão (m).</summary>
    public const double DefaultReach = 4.5;

    /// <summary>O corpo do parceiro.</summary>
    public static IVoxelBody Companion(GameSession session, string companionId) => new CompanionBody(session, companionId);

    /// <summary>O corpo do próprio jogador (piloto automático).</summary>
    public static IVoxelBody Player(GameSession session) => new PlayerBody(session);
}

/// <summary>
/// Espera os eventos de fim de um corpo (uma assinatura só, aberta na primeira ação e confirmada antes de mandar a
/// ação, então nenhum fim se perde).
/// </summary>
internal sealed class FinishWaiter : IAsyncDisposable
{
    private readonly GameSession _session;
    private readonly string _eventType;
    private readonly string _entityId;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<GameEvent>> _pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _open = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private EventSubscription? _subscription;
    private Task? _reader;

    public FinishWaiter(GameSession session, string eventType, string entityId)
    {
        _session = session;
        _eventType = eventType;
        _entityId = entityId;
    }

    /// <summary>Registra a espera ANTES de mandar a ação.</summary>
    public async Task<Task<GameEvent>> ExpectAsync(string action, CancellationToken ct)
    {
        await EnsureOpenAsync(ct).ConfigureAwait(false);
        var tcs = new TaskCompletionSource<GameEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_pending.TryRemove(action, out var old))
        {
            old.TrySetCanceled(CancellationToken.None);
        }

        _pending[action] = tcs;
        return tcs.Task;
    }

    public void Forget(string action)
    {
        if (_pending.TryRemove(action, out var tcs))
        {
            tcs.TrySetCanceled(CancellationToken.None);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        if (_subscription is not null)
        {
            await _subscription.DisposeAsync().ConfigureAwait(false);
        }

        if (_reader is not null)
        {
            try
            {
                await _reader.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // fim da leitura
            }
        }

        foreach (var tcs in _pending.Values)
        {
            tcs.TrySetCanceled(CancellationToken.None);
        }

        _cts.Dispose();
        _open.Dispose();
    }

    private async Task EnsureOpenAsync(CancellationToken ct)
    {
        if (_reader is { IsCompleted: false })
        {
            return;
        }

        await _open.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_reader is { IsCompleted: false })
            {
                return;
            }

            if (_subscription is not null)
            {
                await _subscription.DisposeAsync().ConfigureAwait(false);
            }

            var filter = new EventFilter { Session = _session.Id, Types = [_eventType] };
            if (_entityId.Length > 0)
            {
                filter.EntityIds.Add(_entityId);
            }
            _subscription = await _session.Client.Events.OpenAsync(filter, ct).ConfigureAwait(false);
            var sub = _subscription;
            _reader = Task.Run(() => ReadAsync(sub, _cts.Token), CancellationToken.None);
        }
        finally
        {
            _open.Release();
        }
    }

    private async Task ReadAsync(EventSubscription sub, CancellationToken ct)
    {
        try
        {
            await foreach (var e in sub.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (_entityId.Length > 0 && !string.IsNullOrEmpty(e.SourceId) && e.SourceId != _entityId)
                {
                    continue;
                }

                var action = e.Data.TryGetValue("action", out var a) ? a.AsString() ?? string.Empty : string.Empty;
                if (_pending.TryRemove(action, out var tcs))
                {
                    tcs.TrySetResult(e);
                }
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            foreach (var key in _pending.Keys.ToList())
            {
                if (_pending.TryRemove(key, out var tcs))
                {
                    tcs.TrySetException(ex);
                }
            }
        }
    }
}

/// <summary>Base dos dois corpos: manda a ação, espera o fim e converte em <see cref="BodyResult"/>.</summary>
public abstract class VoxelBodyBase : IVoxelBody
{
    private readonly FinishWaiter _waiter;

    private protected VoxelBodyBase(GameSession session, string id, string finishEvent)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session;
        Id = id;
        _waiter = new FinishWaiter(session, finishEvent, id);
    }

    /// <inheritdoc />
    public GameSession Session { get; }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public double Reach { get; init; } = VoxelBodies.DefaultReach;

    /// <summary>Prazo de uma quebra (pedra dura sem ferramenta demora).</summary>
    public TimeSpan BreakTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    public abstract Task<EntityState?> StateAsync(CancellationToken ct);

    /// <inheritdoc />
    public abstract Task<BodyResult> BreakAsync(Cell cell, bool collect, CancellationToken ct);

    /// <inheritdoc />
    public abstract Task<BodyResult> PlaceAsync(Cell cell, string block, string? face, CancellationToken ct);

    /// <inheritdoc />
    public abstract Task<BodyResult> WalkAsync(IReadOnlyList<Vec3> points, double arrive, CancellationToken ct);

    /// <inheritdoc />
    public abstract Task<InventoryState> InventoryAsync(CancellationToken ct);

    /// <inheritdoc />
    public abstract Task<BodyResult> CraftAsync(string item, int count, CancellationToken ct);

    /// <inheritdoc />
    public virtual Task<BodyResult> SmeltAsync(string item, int count, CancellationToken ct) =>
        Task.FromResult(BodyResult.Fail("unsupported", "este corpo não usa a fornalha"));

    /// <inheritdoc />
    public virtual Task<BodyResult> GiveAsync(string targetId, string item, int count, bool drop, CancellationToken ct) =>
        Task.FromResult(BodyResult.Fail("unsupported", "este corpo não entrega itens"));

    /// <inheritdoc />
    public abstract Task StopAsync(CancellationToken ct);

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return _waiter.DisposeAsync();
    }

    /// <summary>Manda uma ação longa e espera o evento de fim com <c>action = <paramref name="action"/></c>.</summary>
    private protected async Task<BodyResult> RunAsync(
        string action,
        Func<CancellationToken, Task<CommandReply>> send,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var finished = await _waiter.ExpectAsync(action, ct).ConfigureAwait(false);
        try
        {
            await send(ct).ConfigureAwait(false);
        }
        catch (ModBridgeNotFoundException ex)
        {
            _waiter.Forget(action);
            return BodyResult.Fail(action == "break_block" || action == "mine_block" ? "no_block" : "not_found", ex.Message);
        }
        catch (ModBridgeException ex)
        {
            _waiter.Forget(action);
            return BodyResult.Fail(ReasonOf(ex), ex.Message);
        }

        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);
        try
        {
            var e = await finished.WaitAsync(timer.Token).ConfigureAwait(false);
            var data = new Dictionary<string, Value>(e.Data, StringComparer.Ordinal);
            var ok = data.TryGetValue("success", out var s) && s.AsBool() == true;
            var reason = ok ? null : (data.TryGetValue("reason", out var r) ? r.AsString() : null) ?? "failed";
            return new BodyResult(ok, reason, data);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _waiter.Forget(action);
            await SafeStopAsync().ConfigureAwait(false);
            return BodyResult.Fail("timeout", $"{action} não terminou em {timeout.TotalSeconds:0} s");
        }
        catch (OperationCanceledException)
        {
            _waiter.Forget(action);
            await SafeStopAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>O motivo curto de uma exceção do SDK.</summary>
    private protected static string ReasonOf(ModBridgeException ex) => ex switch
    {
        CapabilityMissingException => "unsupported",
        ModBridgeInvalidArgumentException => "invalid",
        ModBridgeUnavailableException => "unavailable",
        _ => "error",
    };

    private async Task SafeStopAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await StopAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // parar é o melhor esforço
        }
    }
}

/// <summary>O corpo do parceiro: <c>break_block</c>, <c>place</c>, <c>walk</c>, <c>craft</c> (fim em <c>companion.action_finished</c>).</summary>
public sealed class CompanionBody : VoxelBodyBase, IVoxelBody
{
    /// <summary>Cria.</summary>
    public CompanionBody(GameSession session, string companionId)
        : base(session, companionId, EventTypes.CompanionActionFinished)
    {
        ArgumentException.ThrowIfNullOrEmpty(companionId);
    }

    /// <inheritdoc />
    public override Task<EntityState?> StateAsync(CancellationToken ct) => Session.Companions.TryGetAsync(Id, ct);

    /// <inheritdoc />
    public override Task<BodyResult> BreakAsync(Cell cell, bool collect, CancellationToken ct) =>
        RunAsync("break_block", c => Session.Companions.BreakBlockAsync(Id, cell.Corner, collect, c), BreakTimeout, ct);

    /// <inheritdoc />
    public Task<BodyResult> BreakPathAsync(Cell cell, bool allowBuilding, CancellationToken ct) =>
        RunAsync(
            "break_block",
            c => Session.Companions.BreakBlockAsync(Id, cell.Corner, true, c, anyTool: true, allowBuilding: allowBuilding),
            BreakTimeout,
            ct);

    /// <inheritdoc />
    public bool CanPillar => true;

    /// <inheritdoc />
    public override Task<BodyResult> PlaceAsync(Cell cell, string block, string? face, CancellationToken ct) =>
        RunAsync("place", c => Session.Companions.PlaceAsync(Id, block, cell.Corner, false, c, face), TimeSpan.FromSeconds(30), ct);

    /// <inheritdoc />
    public override Task<BodyResult> WalkAsync(IReadOnlyList<Vec3> points, double arrive, CancellationToken ct) =>
        RunAsync(
            "walk",
            c => Session.Companions.WalkAsync(Id, points, arrive, 1.0, c),
            TimeSpan.FromSeconds(20 + (3 * points.Count)),
            ct);

    /// <inheritdoc />
    public override Task<InventoryState> InventoryAsync(CancellationToken ct) => Session.Companions.GetInventoryAsync(Id, ct);

    /// <inheritdoc />
    public override Task<BodyResult> CraftAsync(string item, int count, CancellationToken ct) =>
        RunAsync("craft", c => Session.Companions.CraftAsync(Id, item, count, c), TimeSpan.FromSeconds(60), ct);

    /// <inheritdoc />
    public override Task<BodyResult> SmeltAsync(string item, int count, CancellationToken ct) =>
        RunAsync("craft", c => Session.Companions.CraftAsync(Id, item, count, "furnace", c), TimeSpan.FromSeconds(60 + (12 * Math.Max(1, count))), ct);

    /// <inheritdoc />
    public override Task<BodyResult> GiveAsync(string targetId, string item, int count, bool drop, CancellationToken ct) =>
        RunAsync("give", c => Session.Companions.GiveAsync(Id, targetId, item, count, drop, c), TimeSpan.FromSeconds(60), ct);

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken ct) => Session.Companions.StopAsync(Id, ct);
}

/// <summary>
/// O corpo do próprio jogador (piloto automático, protocolo 1.7): <c>mine_block</c>, <c>place</c>, <c>walk</c> e
/// <c>craft</c> (fim em <c>player.task_finished</c>; <c>place</c> e <c>craft</c> respondem com o resultado).
/// </summary>
public sealed class PlayerBody : VoxelBodyBase
{
    /// <summary>Cria (o jogador local da sessão).</summary>
    public PlayerBody(GameSession session)
        : base(session, LocalId(session), EventTypes.PlayerTaskFinished)
    {
    }

    /// <inheritdoc />
    public override async Task<EntityState?> StateAsync(CancellationToken ct)
    {
        var players = await Session.Player.GetPlayersAsync(ct).ConfigureAwait(false);
        return players.FirstOrDefault(p => p.Id == Id) ?? players.FirstOrDefault();
    }

    /// <inheritdoc />
    public override Task<BodyResult> BreakAsync(Cell cell, bool collect, CancellationToken ct) =>
        RunAsync("mine_block", c => Session.Player.MineBlockAsync(cell.Corner, collect, c), BreakTimeout, ct);

    /// <inheritdoc />
    public override async Task<BodyResult> PlaceAsync(Cell cell, string block, string? face, CancellationToken ct)
    {
        try
        {
            var reply = await Session.Player.PlaceAsync(cell.Corner, block, face, ct).ConfigureAwait(false);
            return new BodyResult(true, null, new Dictionary<string, Value>(reply.Data, StringComparer.Ordinal));
        }
        catch (ModBridgeNotFoundException ex)
        {
            return BodyResult.Fail("missing_block", ex.Message);
        }
        catch (ModBridgeInvalidArgumentException ex)
        {
            return BodyResult.Fail("cannot_place", ex.Message);
        }
        catch (ModBridgeException ex)
        {
            return BodyResult.Fail(ReasonOf(ex), ex.Message);
        }
    }

    /// <inheritdoc />
    public override Task<BodyResult> WalkAsync(IReadOnlyList<Vec3> points, double arrive, CancellationToken ct) =>
        RunAsync(
            "walk",
            c => Session.Player.WalkAsync(points, arrive, false, c),
            TimeSpan.FromSeconds(20 + (3 * points.Count)),
            ct);

    /// <inheritdoc />
    public override Task<InventoryState> InventoryAsync(CancellationToken ct) => Session.Player.GetInventoryAsync(null, ct);

    /// <inheritdoc />
    public override async Task<BodyResult> CraftAsync(string item, int count, CancellationToken ct)
    {
        try
        {
            var r = (await Session.Player.CraftAsync(item, count, ct).ConfigureAwait(false)).ToCraftResult();
            return r.Success ? BodyResult.Ok() : BodyResult.Fail(r.Reason.Length > 0 ? r.Reason : "missing_materials", string.Join(", ", r.Missing));
        }
        catch (ModBridgeException ex)
        {
            return BodyResult.Fail(ReasonOf(ex), ex.Message);
        }
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken ct) => Session.Player.StopTasksAsync(ct);

    private static string LocalId(GameSession session)
    {
        // O id do jogador local é descoberto na primeira consulta; até lá, o filtro de eventos usa "" (qualquer).
        ArgumentNullException.ThrowIfNull(session);
        return string.Empty;
    }
}
