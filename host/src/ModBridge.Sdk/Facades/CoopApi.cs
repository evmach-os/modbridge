using System.Runtime.CompilerServices;
using Google.Protobuf;
using Grpc.Core;
using ModBridge.Protocol.V1;

namespace ModBridge.Sdk;

/// <summary>
/// A sala entre computadores (serviço <c>Coop</c>, protocolo 1.11, §26): abrir, entrar, aprovar e trocar mensagens. As regras
/// do co-op ficam em <c>ModBridge.Coop</c>; aqui só passa o transporte.
/// </summary>
public sealed class CoopApi
{
    /// <summary>A espera de quem entra: o host tem 60 s para aprovar.</summary>
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(75);

    private readonly ModBridgeClient _client;

    internal CoopApi(ModBridgeClient client) => _client = client;

    /// <summary>Abre a sala e a porta; o convite vem em <c>Invite</c>.</summary>
    public Task<CoopRoom> HostAsync(CoopHostRequest request, CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.HostAsync(request, o), CapabilityNames.CoopPuppet, ct);

    /// <summary>Entra numa sala; volta quando o host aprovar (ou recusar, com o motivo no erro).</summary>
    public async Task<CoopRoom> JoinAsync(CoopJoinRequest request, CancellationToken ct = default)
    {
        try
        {
            return await _client.Raw.Coop.JoinAsync(request, deadline: DateTime.UtcNow + JoinTimeout, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (RpcException ex)
        {
            throw ModBridgeErrors.FromRpc(ex, CapabilityNames.CoopPuppet, ct);
        }
    }

    /// <summary>
    /// O jogo desta sala abriu, fechou (sessão vazia, e a chave <c>incompleto</c> nas exigências) ou mudou. A sala continua.
    /// </summary>
    public Task<CoopRoom> AttachAsync(string session, IReadOnlyDictionary<string, string> requirements, CancellationToken ct = default)
    {
        var request = new CoopAttachRequest { Session = session };
        foreach (var (key, value) in requirements)
        {
            request.Requirements[key] = value;
        }

        return _client.InvokeAsync(o => _client.Raw.Coop.AttachAsync(request, o), ct: ct);
    }

    /// <summary>O certificado (SHA-256) com que este computador vai entrar na próxima sala por <c>CoopJoinRequest.Meeting</c>. Um por entrada.</summary>
    public async Task<string> IdentifyAsync(CancellationToken ct = default) =>
        (await _client.InvokeAsync(o => _client.Raw.Coop.IdentifyAsync(new CoopRoomRequest(), o), ct: ct).ConfigureAwait(false)).Fingerprint;

    /// <summary>Os servidores que ajudam a achar quem está em outra rede (STUN e relé).</summary>
    public Task ReachAsync(CoopReach reach, CancellationToken ct = default) => _client.InvokeAsync(o => _client.Raw.Coop.ReachAsync(reach, o), ct: ct);

    /// <summary>Host: quem já foi aprovado fora daqui, e o certificado que tem de mostrar (vazio = não é mais esperado).</summary>
    public Task ExpectAsync(uint slot, string fingerprint, CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.ExpectAsync(new CoopExpect { Slot = slot, Fingerprint = fingerprint }, o), ct: ct);

    /// <summary>Entrega um sinal que veio de outra vaga. Os que saem chegam por <see cref="WatchAsync"/>.</summary>
    public Task SignalAsync(uint slot, ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.SignalAsync(new CoopSignal { Slot = slot, Data = ByteString.CopyFrom(data.Span) }, o), ct: ct);

    /// <summary>Olha uma sala pelo convite, sem entrar e sem avisar o host: quem abriu, quantos estão e as regras.</summary>
    public Task<CoopInviteInfo> PeekAsync(string invite, CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.PeekAsync(new CoopPeekRequest { Invite = invite }, o), ct: ct);

    /// <summary>O que <see cref="PeekAsync"/> mostra das regras (só o host; até 4 KiB, que o bridge não lê).</summary>
    public Task<CoopRoom> DescribeAsync(ReadOnlyMemory<byte> rules, CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.DescribeAsync(new CoopDescribeRequest { Rules = ByteString.CopyFrom(rules.Span) }, o), ct: ct);

    /// <summary>Responde a quem quer entrar (só o host).</summary>
    public Task<CoopRoom> ApproveAsync(uint peer, bool accept, string reason = "", CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.ApproveAsync(new CoopApproveRequest { Peer = peer, Accept = accept, Reason = reason }, o), ct: ct);

    /// <summary>Tira alguém da sala (só o host).</summary>
    public Task<CoopRoom> KickAsync(uint peer, string reason = "", CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.KickAsync(new CoopKickRequest { Peer = peer, Reason = reason }, o), ct: ct);

    /// <summary>Sai; no host, encerra a sala. Sem sala, não faz nada.</summary>
    public Task<CoopRoom> LeaveAsync(string reason = "", CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.LeaveAsync(new CoopLeaveRequest { Reason = reason }, o), ct: ct);

    /// <summary>A sala agora (<c>Role</c> nenhum = sem sala).</summary>
    public Task<CoopRoom> GetRoomAsync(CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.GetRoomAsync(new CoopRoomRequest(), o), ct: ct);

    /// <summary>Manda uma mensagem com garantia e em ordem (peer 0 = todos os outros; até 64 KiB).</summary>
    public Task SendAsync(uint peer, string topic, ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        _client.InvokeAsync(o => _client.Raw.Coop.SendAsync(new CoopSendRequest { Peer = peer, Topic = topic, Data = ByteString.CopyFrom(data.Span) }, o), ct: ct);

    /// <summary>As novidades da sala; a primeira é o estado de agora.</summary>
    public async IAsyncEnumerable<CoopUpdate> WatchAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        using var call = _client.Raw.Coop.Watch(new CoopWatchRequest(), cancellationToken: ct);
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
                throw ModBridgeErrors.FromRpc(ex, null, ct);
            }

            yield return call.ResponseStream.Current;
        }
    }
}

/// <summary>
/// As primitivas de co-op num jogo (<c>Coop.Control</c>, §26.3). O jogo só executa: quem é dono do quê e quanto dano vale é
/// decisão do host. Capacidades: <c>coop.pose</c>, <c>coop.puppet</c>, <c>coop.combat</c>, <c>coop.progress</c>, <c>coop.invite</c> e <c>coop.menu</c>.
/// </summary>
public sealed class CoopGameApi : SessionApi
{
    internal CoopGameApi(GameSession session)
        : base(session)
    {
    }

    /// <summary>Manda uma primitiva (a sessão é preenchida aqui).</summary>
    public Task<CommandReply> ControlAsync(CoopRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Session = SessionId;
        return CommandAsync(o => Raw.Coop.ControlAsync(request, o), CapabilityFor(request), ct);
    }

    /// <summary>
    /// Começa (ou para) de avisar o progresso com o evento <c>coop.progress</c> e devolve tudo que o jogo divide, como está agora. Repetir é
    /// seguro. Com a sala do Studio aberta, quem cuida disto é ela.
    /// </summary>
    public async Task<CoopProgressCatalog> WatchProgressAsync(bool enabled = true, CancellationToken ct = default) =>
        CoopProgressCatalog.Read(await ControlAsync(new CoopRequest { ProgressWatch = new CoopProgressWatch { Enabled = enabled } }, ct).ConfigureAwait(false));

    /// <summary>
    /// Leva estas marcas ao estado pedido, <b>no save de quem joga</b>, e nunca baixa um estado. Aqui não há cópia do save: quem chama a faz antes.
    /// </summary>
    public async Task<CoopProgressResult> ApplyProgressAsync(IEnumerable<CoopProgressMark> marks, CancellationToken ct = default)
    {
        var apply = new CoopProgressApply();
        apply.Marks.AddRange(marks);
        return CoopProgressResult.Read(await ControlAsync(new CoopRequest { ProgressApply = apply }, ct).ConfigureAwait(false));
    }

    /// <summary>Abre, dentro do jogo, a janela da loja em que a pessoa escolhe quem chamar para a sala deste convite.</summary>
    public Task InviteAsync(string invite, CancellationToken ct = default) =>
        ControlAsync(new CoopRequest { Invite = new CoopInvite { Send = invite } }, ct);

    /// <summary>Busca o convite que a pessoa aceitou na loja; nulo = nenhum. Cada um é entregue uma vez.</summary>
    public async Task<string?> TakeInviteAsync(CancellationToken ct = default)
    {
        var reply = await ControlAsync(new CoopRequest { Invite = new CoopInvite() }, ct).ConfigureAwait(false);
        return reply.Data.TryGetValue("invite", out var invite) && invite.StringValue is { Length: > 0 } text ? text : null;
    }

    /// <summary>Conta ao menu do ModBridge dentro do jogo como está a sala. O convite nunca vai: quem o copia é o ModBridge.</summary>
    public Task ShowMenuAsync(CoopMenu room, CancellationToken ct = default) => ControlAsync(new CoopRequest { Menu = room }, ct);

    /// <summary>A capacidade que a primitiva exige.</summary>
    public static string CapabilityFor(CoopRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.ActionCase switch
        {
            CoopRequest.ActionOneofCase.PuppetSpawn or CoopRequest.ActionOneofCase.PuppetBind
                or CoopRequest.ActionOneofCase.PuppetRemove or CoopRequest.ActionOneofCase.PuppetEquip
                or CoopRequest.ActionOneofCase.PuppetAction or CoopRequest.ActionOneofCase.Door => CapabilityNames.CoopPuppet,
            CoopRequest.ActionOneofCase.Life or CoopRequest.ActionOneofCase.Guard or CoopRequest.ActionOneofCase.LootRead
                or CoopRequest.ActionOneofCase.LootTake or CoopRequest.ActionOneofCase.LootLock
                or CoopRequest.ActionOneofCase.LootRemove or CoopRequest.ActionOneofCase.Experience
                or CoopRequest.ActionOneofCase.Respawn => CapabilityNames.CoopCombat,
            CoopRequest.ActionOneofCase.ProgressWatch or CoopRequest.ActionOneofCase.ProgressApply => CapabilityNames.CoopProgress,
            CoopRequest.ActionOneofCase.Invite => CapabilityNames.CoopInvite,
            CoopRequest.ActionOneofCase.Menu => CapabilityNames.CoopMenu,
            _ => CapabilityNames.CoopPose,
        };
    }
}
