namespace ModBridge.Runtime.Updates;

/// <summary>O que está acontecendo no ModBridge agora, para saber se dá para trocar de versão.</summary>
/// <param name="Entering">Uma sala está abrindo, ou a pessoa está entrando numa.</param>
/// <param name="InRoom">Está numa sala com amigos.</param>
/// <param name="Making">A IA está escrevendo código ou modelando.</param>
/// <param name="Ai">O motor de IA.</param>
public readonly record struct SwapFacts(bool Entering, bool InRoom, bool Making, AiStatus Ai);

/// <summary>Segura a troca enquanto ela derrubaria algo da pessoa.</summary>
/// <param name="look">O que está acontecendo.</param>
/// <param name="openGame">O nome de um jogo aberto; nulo = nenhum.</param>
public sealed class SwapHold(Func<SwapFacts> look, Func<string?> openGame)
{
    /// <summary>O que o ModBridge está fazendo e não pode parar, em uma frase; nulo = nada.</summary>
    public string? Working()
    {
        var now = look();
        return now.Entering ? "Espere terminar de entrar na sala."
            : now.InRoom ? "Saia da sala com os seus amigos antes de atualizar."
            : now.Making || now.Ai.Queued > 0 || now.Ai.Models.Any(m => m.IsLoading) ? "Espere a IA terminar o que está fazendo."
            : null;
    }

    /// <summary>Por que não dá para trocar agora; nulo = dá.</summary>
    public string? Why() => Working() ?? (openGame() is { } game ? $"Feche {game} antes de atualizar." : null);

    /// <summary>Troca, ou lança <see cref="UpdateException"/> com o motivo de esperar.</summary>
    public void Enter(Action swap)
    {
        if (Why() is { } why)
        {
            throw new UpdateException(why);
        }

        swap();
    }
}
