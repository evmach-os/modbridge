using System.Runtime.CompilerServices;
using Grpc.Core;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// Realidade virtual (protocolo 1.13, §27). Posições em metros: X para a direita, Y para cima e -Z para a frente de quem
/// joga; os campos <c>World*</c> são o mesmo ponto nas coordenadas do jogo. Os gestos chegam no evento <c>vr.gesture</c>; com
/// <see cref="SetRulesAsync"/> o projeto muda os do jogo e cria os dele (protocolo 1.14, §27.6).
/// </summary>
public sealed class VrApi : SessionApi
{
    /// <summary>O jogo tem 5 s para aceitar a tabela.</summary>
    private static readonly TimeSpan s_rulesLimit = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly SemaphoreSlim _rulesGate = new(1, 1);
    private readonly string _holder = Guid.NewGuid().ToString("N");
    private AsyncServerStreamingCall<VrRulesState>? _rules;
    private StateReader? _reader;
    private string _instance = string.Empty;

    internal VrApi(GameSession session)
        : base(session)
    {
    }

    /// <summary>
    /// O VR está ligado? Com ele desligado não é erro: <c>Active</c> vem falso e <c>Failure</c> diz o motivo (vazio = o usuário
    /// não ligou).
    /// </summary>
    public Task<VrStatus> GetStatusAsync(CancellationToken ct = default) =>
        CallAsync(o => Raw.Vr.GetStatusAsync(new VrStatusRequest { Session = SessionId }, o), CapabilityNames.VrStatus, ct);

    /// <summary>
    /// O quadro de agora (cabeça, mãos e botões), lido da memória deste PC, ou nulo sem VR. Nunca espera: serve para ler a cada
    /// tique.
    /// </summary>
    public VrFrame? Read()
    {
        var instance = Session.Info.InstanceId;
        if (instance.Length == 0)
        {
            return null;
        }

        StateReader reader;
        lock (_gate)
        {
            if (_reader is null || _instance != instance)
            {
                _reader?.Dispose();
                _instance = instance;
                _reader = new StateReader(StateReader.Prefix + instance, vr: true);
            }

            reader = _reader;
        }

        return reader.TryRead(VrFrame.Parser, out var frame, out var validUs)
               && frame.Status?.Active == true
               && LiveApi.Age(validUs) <= LiveApi.MaxAge
            ? frame
            : null;
    }

    /// <summary>O quadro de agora. Sem VR, falha com o motivo.</summary>
    /// <exception cref="ModBridgeUnavailableException">O VR não está ativo.</exception>
    public async Task<VrFrame> GetFrameAsync(CancellationToken ct = default) =>
        Read() ?? await CallAsync(o => Raw.Vr.GetFrameAsync(new VrFrameRequest { Session = SessionId }, o), CapabilityNames.VrPose, ct).ConfigureAwait(false);

    /// <summary>
    /// Os quadros, conforme mudam, até <paramref name="maxHz"/> por segundo (1 a 30). Inclui os de VR desligado
    /// (<c>Status.Active</c> falso).
    /// </summary>
    public async IAsyncEnumerable<VrFrame> WatchAsync(int maxHz = 20, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxHz, 1);
        using var call = Raw.Vr.Watch(new VrWatchRequest { Session = SessionId, MaxHz = (uint)maxHz }, cancellationToken: ct);
        while (true)
        {
            try
            {
                if (!await call.ResponseStream.MoveNext(ct).ConfigureAwait(false))
                {
                    yield break;
                }
            }
            catch (RpcException ex)
            {
                throw ModBridgeErrors.FromRpc(ex, CapabilityNames.VrPose, ct);
            }

            yield return call.ResponseStream.Current;
        }
    }

    /// <summary>Vibra o controle. A nova vibração substitui a que estiver tocando naquela mão.</summary>
    /// <param name="hand">Qual mão, ou as duas.</param>
    /// <param name="strength">Força, de 0 a 1. 0 = parar.</param>
    /// <param name="duration">Quanto tempo, até 5 segundos.</param>
    /// <param name="ct">Cancelamento.</param>
    public Task<CommandReply> HapticsAsync(VrHand hand, double strength, TimeSpan duration = default, CancellationToken ct = default) =>
        CommandAsync(
            o => Raw.Vr.HapticsAsync(
                new VrHapticsRequest
                {
                    Session = SessionId,
                    Hand = hand,
                    Strength = (float)strength,
                    DurationMs = (uint)Math.Min(ToMs(duration), uint.MaxValue),
                },
                o),
            CapabilityNames.VrHaptics,
            ct);

    /// <summary>
    /// Os gestos deste projeto: a lista inteira, no lugar da anterior. Mande uma vez, e de novo só quando ela mudar; o jogo
    /// reconhece sozinho. Valem até <see cref="ClearRulesAsync"/> ou até o projeto parar, recarregar ou cair: aí voltam os
    /// gestos padrão do jogo.
    /// </summary>
    /// <remarks>
    /// Cada regra muda um gesto do jogo (<c>Gesture</c>) ou cria um num lugar do corpo (<c>Place</c>, ver
    /// <see cref="VrPlaces"/>, ou <c>At</c>). Com <c>Action</c> do jogo, ele a faz na hora; <c>"none"</c> não faz nada; sem
    /// <c>Action</c>, este projeto recebe <see cref="EventTypes.VrRule"/>. Se dois projetos pedem o mesmo movimento, ganha a
    /// <c>Priority</c> maior e, no empate, quem chegou primeiro; a outra espera (<c>BlockedBy</c>).
    /// </remarks>
    /// <returns>O que o jogo oferece e as regras de todos os projetos.</returns>
    /// <exception cref="ModBridgeInvalidArgumentException">Regra errada, com o motivo. A lista anterior continua valendo.</exception>
    public async Task<VrRulesState> SetRulesAsync(IReadOnlyList<VrRule> rules, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count == 0)
        {
            return await ClearRulesAsync(ct).ConfigureAwait(false);
        }

        await _rulesGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Session.Spawned is { Closed: true })
            {
                throw new InvalidOperationException("o projeto já parou: as regras de gestos não foram mandadas");
            }

            var request = new VrRulesRequest { Session = SessionId, Holder = _holder, Owner = Session.Spawned?.Owner ?? string.Empty };
            request.Rules.Add(rules);
            // A chamada fica aberta: é ela que diz ao bridge que o projeto está vivo.
            var call = Raw.Vr.SetRules(request);
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(s_rulesLimit);
                if (!await call.ResponseStream.MoveNext(limit.Token).ConfigureAwait(false))
                {
                    throw new ModBridgeUnavailableException("a sessão do jogo fechou antes de aceitar as regras de gestos");
                }
            }
            catch (Exception ex)
            {
                call.Dispose();
                if (ex is RpcException rpc)
                {
                    throw ModBridgeErrors.FromRpc(rpc, CapabilityNames.VrRules, ct);
                }

                throw;
            }

            var state = call.ResponseStream.Current;
            _rules?.Dispose();
            _rules = call;
            Session.Spawned?.HoldRules(this, state.OwnerId);
            _ = DrainAsync(call);
            return state;
        }
        finally
        {
            _rulesGate.Release();
        }
    }

    /// <summary>Tira as regras deste projeto e devolve as que ficaram. Sem regras não é erro.</summary>
    public async Task<VrRulesState> ClearRulesAsync(CancellationToken ct = default)
    {
        await _rulesGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await CallAsync(
                o => Raw.Vr.ClearRulesAsync(new VrRulesClearRequest { Session = SessionId, Holder = _holder }, o),
                CapabilityNames.VrRules,
                ct).ConfigureAwait(false);
        }
        finally
        {
            // Mesmo sem resposta: sem a chamada aberta, o bridge as tira.
            _rules?.Dispose();
            _rules = null;
            _rulesGate.Release();
        }
    }

    /// <summary>As ações, os gestos e os lugares deste jogo, e as regras de todos os projetos.</summary>
    public Task<VrRulesState> GetRulesAsync(CancellationToken ct = default) =>
        CallAsync(o => Raw.Vr.GetRulesAsync(new VrRulesQuery { Session = SessionId }, o), CapabilityNames.VrRules, ct);

    /// <summary>Lê os avisos de mudança para o bridge não os acumular.</summary>
    private static async Task DrainAsync(AsyncServerStreamingCall<VrRulesState> call)
    {
        try
        {
            while (await call.ResponseStream.MoveNext(CancellationToken.None).ConfigureAwait(false))
            {
            }
        }
        catch (Exception)
        {
            // Trocada, tirada, ou a sessão fechou.
        }
    }
}
