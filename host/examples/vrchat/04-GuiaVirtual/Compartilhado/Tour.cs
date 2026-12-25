// Tour — o roteiro do passeio: uma lista de paradas.
//
// Cada parada pode girar (graus, relativo), andar (segundos para a frente), tocar um emote (VRCEmote) e narrar
// uma ou mais falas no chatbox; pular no fim é opcional. Mude o roteiro e salve: o hot reload recomeça o passeio
// da parada em que ele estava.
//
// Os números dos emotes valem para os avatares padrão do VRChat (1 acenar, 2 aplaudir, 3 apontar,
// 4 comemorar, 5 dançar); outros avatares podem ter outra lista. 0 = sem emote.

/// <summary>Uma parada do passeio.</summary>
/// <param name="Title">Nome da parada (vai para o log).</param>
/// <param name="Lines">Falas do guia, uma mensagem de chatbox cada (até 144 caracteres).</param>
/// <param name="TurnDegrees">Giro relativo antes de andar (positivo = direita; 0 = não gira).</param>
/// <param name="WalkSeconds">Quanto tempo andar para a frente (0 = fica parado).</param>
/// <param name="Emote">Emote durante as falas (0 = nenhum).</param>
/// <param name="Jump">Pula no fim da parada?</param>
public sealed record TourStop(
    string Title,
    string[] Lines,
    float TurnDegrees = 0,
    double WalkSeconds = 0,
    int Emote = 0,
    bool Jump = false);

public static class Tour
{
    public static IReadOnlyList<TourStop> Stops { get; } =
    [
        new("Boas-vindas",
            ["Bem-vindos ao passeio! Eu sou o guia de hoje.", "Fiquem perto de mim e prestem atenção no chatbox."],
            Emote: 1),
        new("Saída",
            ["Vamos começar. Me sigam!"],
            WalkSeconds: 3),
        new("Mirante",
            ["Aqui à direita: um ótimo lugar para fotos.", "Reparem na iluminação deste mundo."],
            TurnDegrees: 90, Emote: 3),
        new("Caminho",
            ["Seguindo mais um pouco..."],
            WalkSeconds: 2.5),
        new("Ponto alto",
            ["Este é o ponto alto do passeio!"],
            TurnDegrees: -90, WalkSeconds: 1.5, Emote: 4, Jump: true),
        new("Volta",
            ["Hora de voltar ao início.", "Obrigado por virem! Até a próxima."],
            TurnDegrees: 180, WalkSeconds: 3, Emote: 2),
    ];
}
