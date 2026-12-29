using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>O que a mesa de convites usa do resto do programa.</summary>
public interface IInviteDoor
{
    /// <summary>A pessoa já está numa sala.</summary>
    bool InRoom { get; }

    /// <summary>Uma sala está abrindo, ou a pessoa está entrando numa.</summary>
    bool Busy { get; }

    /// <summary>Busca no jogo o convite que a pessoa aceitou; nulo = nenhum.</summary>
    Task<string?> TakeAsync(CancellationToken ct);

    /// <summary>Já dá para entrar na sala (o personagem pode carregar depois).</summary>
    Task<bool> ReadyAsync(CancellationToken ct);

    /// <summary>Entra na sala. Não deu = uma exceção com o motivo em português.</summary>
    Task JoinAsync(string invite, CancellationToken ct);

    /// <summary>Conta à pessoa.</summary>
    void Say(string text);
}

/// <summary>
/// O convite aceito na loja do jogo (§26.10) vira a entrada na sala, sem a pessoa colar nada: busca e entra, esteja o jogo no menu ou no mundo.
/// Quem hospeda ainda aprova. <see cref="StepAsync"/> roda de tempos em tempos.
/// </summary>
public sealed class InviteDesk(IInviteDoor door, TimeProvider? time = null)
{
    /// <summary>De quanto em quanto tempo perguntar ao jogo.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    /// <summary>Depois disto a sala do convite já não deve existir.</summary>
    public static readonly TimeSpan Keeps = TimeSpan.FromMinutes(30);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private string? _invite;
    private DateTimeOffset _since;

    /// <summary>Há um convite esperando para entrar.</summary>
    public bool Waiting => _invite is not null;

    /// <summary>Um passo.</summary>
    public async Task StepAsync(CancellationToken ct)
    {
        string? arrived = null;
        try
        {
            arrived = await door.TakeAsync(ct).ConfigureAwait(false);
        }
        catch (ModBridgeException)
        {
            // o jogo fechou ou ainda não respondeu: o convite fica lá
        }

        if (arrived is not null && door.InRoom)
        {
            door.Say("Você aceitou um convite, mas já está numa sala. Saia dela e aceite o convite de novo.");
        }
        else if (arrived is not null)
        {
            (_invite, _since) = (arrived, _time.GetUtcNow());
            if (!await door.ReadyAsync(ct).ConfigureAwait(false))
            {
                door.Say("Convite aceito. Você entra na sala assim que o jogo terminar de abrir.");
            }
        }

        if (_invite is not { } invite || door.Busy)
        {
            return;
        }

        if (door.InRoom || _time.GetUtcNow() - _since > Keeps)
        {
            _invite = null; // entrou por outro caminho, ou esperou demais
            return;
        }

        if (!await door.ReadyAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        _invite = null; // uma tentativa: recusado, a pessoa decide se tenta de novo
        try
        {
            door.Say("Entrando na sala do convite. Quem convidou precisa aceitar. Depois, é só carregar o seu personagem.");
            await door.JoinAsync(invite, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            door.Say($"Não deu para entrar na sala do convite: {ex.Message}");
        }
    }
}
