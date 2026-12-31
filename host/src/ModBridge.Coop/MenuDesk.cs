using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>O que a sala no menu do jogo usa do resto do programa.</summary>
public interface IMenuDoor
{
    /// <summary>A sala como está agora; nulo = nenhum jogo aberto tem o menu.</summary>
    CoopMenu? Look();

    /// <summary>Manda ao jogo.</summary>
    Task ShowAsync(CoopMenu room, CancellationToken ct);

    /// <summary>Abre uma sala.</summary>
    Task OpenAsync(CancellationToken ct);

    /// <summary>Abre no jogo a janela da loja em que a pessoa escolhe quem chamar.</summary>
    Task InviteAsync(CancellationToken ct);

    /// <summary>Copia o convite para a área de transferência.</summary>
    Task CopyAsync(CancellationToken ct);

    /// <summary>Responde a quem pediu para entrar.</summary>
    Task AnswerAsync(uint peer, bool accept, CancellationToken ct);

    /// <summary>Sai da sala.</summary>
    Task LeaveAsync(CancellationToken ct);

    /// <summary>Anota no registro o que foi dito à pessoa dentro do jogo.</summary>
    void Said(string text);
}

/// <summary>
/// A sala no menu do ModBridge dentro do jogo (§26.14). <see cref="StepAsync"/> roda de tempos em tempos e conta ao jogo o que mudou;
/// <see cref="DoAsync"/> cumpre o que a pessoa pediu por ele. O convite nunca vai ao jogo.
/// </summary>
public sealed class MenuDesk(IMenuDoor door, TimeProvider? time = null)
{
    /// <summary>De quanto em quanto tempo olhar a sala.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    /// <summary>De quanto em quanto tempo repetir o que não mudou: o jogo esquece a sala quando a ligação dele cai e volta.</summary>
    public static readonly TimeSpan Repeats = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private CoopMenu? _told;
    private DateTimeOffset _at;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _notices = new();

    /// <summary>A sala, em linhas do menu.</summary>
    /// <param name="room">A sala; nulo = nenhuma.</param>
    /// <param name="canOpen">Dá para abrir uma.</param>
    /// <param name="canInvite">O jogo aberto convida pela loja dele.</param>
    public static CoopMenu Of(CoopView? room, bool canOpen, bool canInvite)
    {
        if (room is null)
        {
            return new CoopMenu { CanOpen = canOpen };
        }

        var menu = new CoopMenu { Open = true, CanInvite = canInvite && room.IsHost, CanCopy = room is { IsHost: true, Invite.Length: > 0 } };
        foreach (var p in room.Players)
        {
            var person = new CoopMenuPerson { Name = Short(p.Name), Me = p.Self };
            if (!p.Self && p.Connected)
            {
                person.PingMs = p.RttMs;
                if (p.Loss >= 0)
                {
                    person.Loss = p.Loss;
                }
            }

            menu.People.Add(person);
        }

        menu.Asks.AddRange(room.JoinAsks.Select(a => new CoopMenuAsk
        {
            Peer = a.Peer.ToString(System.Globalization.CultureInfo.InvariantCulture), Name = Short(a.Name),
        }));
        return menu;
    }

    /// <summary>Uma frase para aparecer por cima do jogo, no próximo passo.</summary>
    public void Say(string text)
    {
        door.Said(text);
        _notices.Enqueue(text.Length <= 300 ? text : text[..299] + "…");
    }

    /// <summary>Um passo: manda a sala se ela mudou.</summary>
    public async Task StepAsync(CancellationToken ct)
    {
        var now = door.Look();
        if (now is null)
        {
            _notices.Clear();
            _told = null;
            return;
        }

        var speaks = _notices.TryPeek(out var notice);
        if (!speaks && now.Equals(_told) && _time.GetUtcNow() - _at < Repeats)
        {
            return;
        }

        try
        {
            await door.ShowAsync(speaks ? new CoopMenu(now) { Notice = notice } : now, ct).ConfigureAwait(false);
            if (speaks)
            {
                _notices.TryDequeue(out _);
            }

            (_told, _at) = (now, _time.GetUtcNow());
        }
        catch (ModBridgeException)
        {
            _told = null; // o jogo fechou ou ainda não respondeu: a próxima volta repete
        }
    }

    /// <summary>O que a pessoa escolheu no menu (o evento <c>coop.menu</c>).</summary>
    public async Task DoAsync(string action, string peer, CancellationToken ct)
    {
        try
        {
            switch (action)
            {
                case "open":
                    await door.OpenAsync(ct).ConfigureAwait(false);
                    Say("Sala aberta. Agora é só convidar.");
                    break;
                case "invite":
                    await door.InviteAsync(ct).ConfigureAwait(false);
                    break;
                case "copy":
                    await door.CopyAsync(ct).ConfigureAwait(false);
                    Say("Convite copiado. Cole numa conversa com quem você quer chamar.");
                    break;
                case "accept" or "refuse" when uint.TryParse(peer, out var id):
                    await door.AnswerAsync(id, action == "accept", ct).ConfigureAwait(false);
                    break;
                case "leave":
                    await door.LeaveAsync(ct).ConfigureAwait(false);
                    Say("Você saiu da sala.");
                    break;
                default:
                    return; // de um mod mais novo que este programa
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Say(ex.Message);
        }

        _told = null; // o que mudou aparece já na próxima volta
    }

    // O bridge recusa textos com mais de 128 bytes, e os nomes vêm de outros computadores.
    private static string Short(string name) => name.Length <= 30 ? name : name[..30];
}
