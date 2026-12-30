using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ModBridge.Coop.Rules;

namespace ModBridge.Coop.Meeting;

/// <summary>
/// Os últimos passos da ligação, para a pessoa ler, copiar e mandar a quem ajuda. Nunca traz nome, endereço nem convite: o que tiver
/// jeito disso sai antes de entrar.
/// </summary>
public sealed partial class LinkDiary(TimeProvider? clock = null)
{
    private const int Most = 40;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private readonly Queue<(DateTimeOffset At, string Text)> _steps = [];

    /// <summary>Anota um passo.</summary>
    public void Add(string step)
    {
        var clean = Private().Replace(step.ReplaceLineEndings(" "), "(oculto)");
        lock (_lock)
        {
            if (_steps.LastOrDefault().Text == clean)
            {
                return;
            }

            _steps.Enqueue((_clock.GetLocalNow(), clean));
            if (_steps.Count > Most)
            {
                _steps.Dequeue();
            }
        }
    }

    /// <summary>O texto inteiro.</summary>
    /// <param name="version">A do ModBridge.</param>
    /// <param name="game">O jogo da sala.</param>
    /// <param name="room">A sala; nulo = nenhuma.</param>
    /// <param name="meeting">A sala no serviço de convites; nulo = nenhuma.</param>
    public string Write(string version, string game, CoopView? room, MeetingRoom? meeting)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"ModBridge {version}, jogo: {(game.Length == 0 ? "nenhum" : game)}");
        text.AppendLine(room is null ? "Sala: nenhuma" : room.IsHost ? "Sala: aberta neste computador" : "Sala: de um amigo");
        text.AppendLine(meeting switch
        {
            null => "Convite por link: não usado",
            { Ended: not null } => "Convite por link: acabou",
            { NoRelay: true } => "Convite por link: ligado, sem servidor de passagem",
            _ => "Convite por link: ligado",
        });
        foreach (var p in room?.Players.Where(p => !p.Self) ?? [])
        {
            var state = p.Connected ? string.Create(CultureInfo.InvariantCulture, $"{PathText(p)}, ping {p.RttMs} ms, perda {(p.Loss < 0 ? "ainda sem pacotes bastantes" : string.Create(CultureInfo.InvariantCulture, $"{p.Loss * 100:0.0}%"))}") : "sem resposta";
            text.AppendLine(CultureInfo.InvariantCulture, $"Participante {p.Id}: {state}, {StageText(p.Stage)}{(p.Playing ? ", na partida" : p.Problem is not null ? ", fora da partida: os jogos não estão iguais" : ", fora da partida")}");
        }

        text.AppendLine("Passos:");
        lock (_lock)
        {
            foreach (var (at, step) in _steps)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"{at:HH:mm:ss} {step}");
            }
        }

        return text.ToString().TrimEnd();
    }

    private static string StageText(CoopStage stage) => stage switch
    {
        CoopStage.Menu => "no menu",
        CoopStage.Loading => "carregando",
        CoopStage.World => "no mundo",
        _ => "jogo fechado",
    };

    private static string PathText(CoopPlayerView p) => p.Path switch
    {
        "Direct" => p.Ipv6 ? "direto IPv6" : "direto IPv4",
        "Relay" => "servidor de passagem",
        "Invite" => "convite por código",
        _ => p.Host ? "sem caminho" : "pelo host",
    };

    // IPv4, IPv6, códigos e chaves (16 letras ou mais com algum número), endereços da internet e convites.
    [GeneratedRegex(@"\b\d{1,3}(?:\.\d{1,3}){3}(?::\d+)?\b|\[?\b(?:[0-9a-fA-F]{0,4}:){2,}[0-9a-fA-F]{0,4}\b\]?(?::\d+)?|\b[a-z]+://\S+|\bMB1-\S+|\b(?=[A-Za-z_-]*\d)[A-Za-z0-9_-]{16,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Private();
}
