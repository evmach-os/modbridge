using ModBridge.Coop.Rules;
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>O que o convite mostra antes de entrar (<c>CoopApi.PeekAsync</c>).</summary>
/// <param name="HostName">Quem abriu a sala.</param>
/// <param name="Players">Quantos estão nela.</param>
/// <param name="MaxPlayers">Quantos cabem.</param>
/// <param name="Options">As regras; nulo = o host ainda não disse.</param>
/// <param name="About">O jogo e as versões; nulo = o host ainda não disse.</param>
public sealed record CoopRoomCard(string HostName, uint Players, uint MaxPlayers, CoopOptions? Options, CoopAbout? About = null)
{
    /// <summary>As regras, para <c>CoopApi.DescribeAsync</c>.</summary>
    public static byte[] Write(CoopOptions options, CoopAbout? about = null) => CoopWire.Write(new RulesNote(options, about)).Data;

    /// <summary>Lê o que veio do host.</summary>
    public static CoopRoomCard Read(CoopInviteInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var rules = CoopWire.Read(CoopWire.TopicOf(typeof(RulesNote)), info.Rules.Span) as RulesNote;
        return new CoopRoomCard(info.HostName, info.Players, info.MaxPlayers, rules?.Options?.Clean(), Clean(rules?.About));
    }

    // Vem de outro computador: só texto curto.
    private static CoopAbout? Clean(CoopAbout? about) => about is null
        ? null
        : new CoopAbout(Short(about.Game), Short(about.GameVersion), Short(about.ModBridge), about.Support ?? new CoopSupport());

    private static string Short(string? text) => new([.. (text ?? "").Where(c => !char.IsControl(c)).Take(64)]);
}

/// <summary>Um jogador, para a tela. <paramref name="Hands"/> = joga em VR, então as mãos dele aparecem. <paramref name="Look"/> = o nome da aparência dele (vazio = o jogo não troca).</summary>
public sealed record CoopPlayerView(uint Id, string Name, bool Self, bool Host, bool Connected, uint RttMs, double Loss, double Health, bool Downed, bool Near, string Place, string Companion, bool Hands, string Look = "")
{
    /// <summary>Onde está o jogo dele.</summary>
    public CoopStage Stage { get; init; } = CoopStage.World;

    /// <summary>Está na partida do host.</summary>
    public bool Playing { get; init; } = true;

    /// <summary>Por que não pode entrar na partida; nulo = pode.</summary>
    public string? Problem { get; init; }

    /// <summary>Por onde chega: <c>Invite</c> (rede local, VPN ou porta), <c>Direct</c> ou <c>Relay</c>; vazio = não está ligado.</summary>
    public string Path { get; init; } = "";

    /// <summary>O caminho direto é por IPv6.</summary>
    public bool Ipv6 { get; init; }
}

/// <summary>Alguém pedindo algo ao host.</summary>
public sealed record CoopAskView(uint Peer, string Name, string Detail);

/// <summary>Uma linha da conversa ou um aviso.</summary>
public sealed record CoopLineView(string Who, string Text, DateTimeOffset At);

/// <summary>Uma linha do progresso dividido.</summary>
/// <param name="Key">A chave do jogo.</param>
/// <param name="Name">O nome para mostrar.</param>
/// <param name="Kind"><c>world</c> ou <c>milestone</c>.</param>
/// <param name="By">Quem fez.</param>
/// <param name="Mine">Foi você.</param>
/// <param name="State">O estado.</param>
/// <param name="Max">O último estado.</param>
/// <param name="Result">O que houve no seu save.</param>
/// <param name="At">Quando.</param>
public sealed record CoopProgressItem(string Key, string Name, string Kind, string By, bool Mine, uint State, uint Max, ProgressResult Result, DateTimeOffset At);

/// <summary>O progresso dividido desta sala (§26.8).</summary>
/// <param name="World">Você divide o mundo.</param>
/// <param name="Milestones">Você divide os marcos.</param>
/// <param name="Items">O que já foi dividido, do mais novo ao mais antigo.</param>
/// <param name="Copy">A cópia do seu save feita antes da primeira gravação; nulo = nada foi gravado ainda.</param>
/// <param name="Problem">Por que está parado; nulo = não está.</param>
/// <param name="Ready">O jogo já disse como está o seu mundo; antes disso, nada é dividido.</param>
public sealed record CoopProgressView(bool World, bool Milestones, IReadOnlyList<CoopProgressItem> Items, string? Copy, string? Problem, bool Ready)
{
    /// <summary>As cenas que esperam por todos. Só no host.</summary>
    public IReadOnlyList<CoopTogetherView> Together { get; init; } = [];

    /// <summary>Os capítulos a que a sala pode voltar agora, na ordem da história. Só no host.</summary>
    public IReadOnlyList<CoopReturn> Returns { get; init; } = [];

    /// <summary>Os assuntos que este jogo divide, para a tela só oferecer o que existe.</summary>
    public IReadOnlyList<string> Topics { get; init; } = [];

    /// <summary>Destes, os que você desligou.</summary>
    public IReadOnlyList<string> TopicsOff { get; init; } = [];

    /// <summary>A sua campanha ao lado da do host; nulo = ainda não se sabe, ou este computador é o host.</summary>
    public CampaignComparison? Comparison { get; init; }

    /// <summary>Quantas coisas da sala o save carregado não tem, por ser de antes. Ver <see cref="CoopPlay.RecoverProgress"/>.</summary>
    public int Missing { get; init; }

    /// <summary>Os números somados na sala.</summary>
    public IReadOnlyList<CoopValueView> Values { get; init; } = [];

    /// <summary>Quem está com o grupo.</summary>
    public IReadOnlyList<CoopGroupView> Groups { get; init; } = [];
}

/// <summary>Um número que a sala soma. <paramref name="Here"/> = no seu save; <paramref name="Changed"/> = quanto a sala mudou desde o começo da campanha.</summary>
public sealed record CoopValueView(string Key, string Name, string Topic, long Here, long Changed);

/// <summary>Um grupo do jogo, como está no mundo do host.</summary>
public sealed record CoopGroupView(string Key, string Name, IReadOnlyList<CoopMember> Members);

/// <summary>A sala, para a tela.</summary>
/// <param name="IsHost">Este computador é o host.</param>
/// <param name="Invite">O convite (só no host).</param>
/// <param name="Port">A porta aberta (só no host).</param>
/// <param name="Players">Quem está.</param>
/// <param name="Options">As regras.</param>
/// <param name="JoinAsks">Quem quer entrar.</param>
/// <param name="VisitAsks">Quem quer ir até o host.</param>
/// <param name="Offers">Loot esperando escolha.</param>
/// <param name="Lines">Conversa e avisos.</param>
/// <param name="InRegion">Na região do host (combate e loot divididos).</param>
/// <param name="VisitRefused">Por que não dá para ir até o host agora; nulo = dá.</param>
/// <param name="Problem">O que o jogo recusou por último.</param>
/// <param name="MaxPlayers">Quantos cabem, contando o host.</param>
/// <param name="Progress">O progresso dividido; nulo = o jogo não divide.</param>
public sealed record CoopView(
    bool IsHost, string Invite, uint Port, IReadOnlyList<CoopPlayerView> Players, CoopOptions Options, IReadOnlyList<CoopAskView> JoinAsks,
    IReadOnlyList<CoopAskView> VisitAsks, IReadOnlyList<OfferNote> Offers, IReadOnlyList<CoopLineView> Lines, bool InRegion, string? VisitRefused, string? Problem, uint MaxPlayers,
    CoopProgressView? Progress = null)
{
    /// <summary>Há uma partida: o jogo daqui está ligado ao do host.</summary>
    public bool Playing { get; init; } = true;

    /// <summary>O que falta para jogar junto; nulo = nada.</summary>
    public string? Missing { get; init; }
}

/// <summary>Uma cena que espera por todos.</summary>
/// <param name="Key">A chave dela no progresso.</param>
/// <param name="By">Quem chegou primeiro.</param>
/// <param name="Missing">Quem falta.</param>
/// <param name="Until">Quando ela começa mesmo assim.</param>
public sealed record CoopTogetherView(string Key, string By, IReadOnlyList<string> Missing, DateTimeOffset Until);
