using System.Text.Json.Serialization;

namespace ModBridge.Coop.Rules;

/// <summary>Onde está o jogo de alguém da sala.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CoopStage>))]
public enum CoopStage
{
    /// <summary>O jogo está fechado.</summary>
    Closed,

    /// <summary>O jogo está aberto, sem personagem.</summary>
    Menu,

    /// <summary>Estava no mundo e o jogo parou de responder: uma área ou um save carregando.</summary>
    Loading,

    /// <summary>Com um personagem no mundo.</summary>
    World,
}

/// <summary>Do que o jogo responde ao estado de cada um, e o que falta para jogarem juntos.</summary>
public static class StageRules
{
    /// <summary>Sem responder por mais que isto, quem estava no mundo voltou ao menu. O carregamento mais longo cabe aqui.</summary>
    public static readonly TimeSpan LongestLoading = TimeSpan.FromSeconds(90);

    /// <summary>Quanto os convidados esperam o host voltar ao mundo antes de sair.</summary>
    public static readonly TimeSpan HostPatience = TimeSpan.FromMinutes(30);

    /// <summary>O estado agora.</summary>
    /// <param name="open">O jogo está aberto.</param>
    /// <param name="player">Há um personagem no mundo.</param>
    /// <param name="before">O estado de antes.</param>
    /// <param name="silentFor">Há quanto tempo não há personagem.</param>
    public static CoopStage Next(bool open, bool player, CoopStage before, TimeSpan silentFor) => (open, player) switch
    {
        (false, _) => CoopStage.Closed,
        (_, true) => CoopStage.World,
        _ => before is CoopStage.World or CoopStage.Loading && silentFor < LongestLoading ? CoopStage.Loading : CoopStage.Menu,
    };

    /// <summary>A partida segue neste estado: carregar não a interrompe.</summary>
    public static bool Plays(CoopStage stage) => stage is CoopStage.World or CoopStage.Loading;

    /// <summary>O que falta para jogar junto; nulo = nada.</summary>
    public static string? Missing(bool isHost, CoopStage mine, CoopStage host, string hostName)
    {
        var me = mine switch
        {
            CoopStage.Closed => "Abra o jogo e carregue o seu personagem.",
            CoopStage.Menu => "Carregue o seu personagem.",
            CoopStage.Loading => "O seu jogo está carregando.",
            _ => null,
        };
        if (isHost)
        {
            return me is null ? null : me + " Os amigos entram no seu mundo assim que você estiver nele.";
        }

        var other = host switch
        {
            CoopStage.Closed => $"{hostName} está com o jogo fechado.",
            CoopStage.Menu => $"{hostName} ainda não carregou o personagem.",
            _ => null,
        };
        return (me, other) switch
        {
            (null, null) => null,
            (null, _) => $"{other} Jogue normalmente: você entra no mundo dele sozinho.",
            _ => string.Join(' ', new[] { me, other }.OfType<string>()),
        };
    }
}
