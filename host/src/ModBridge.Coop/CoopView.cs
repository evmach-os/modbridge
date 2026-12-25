namespace ModBridge.Coop;

/// <summary>Um jogador, para a tela.</summary>
public sealed record CoopPlayerView(uint Id, string Name, bool Self, bool Host, bool Connected, uint RttMs, double Loss, double Health, bool Downed, bool Near, string Place, string Companion);

/// <summary>Alguém pedindo algo ao host.</summary>
public sealed record CoopAskView(uint Peer, string Name, string Detail);

/// <summary>Uma linha da conversa ou um aviso.</summary>
public sealed record CoopLineView(string Who, string Text, DateTimeOffset At);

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
public sealed record CoopView(
    bool IsHost, string Invite, uint Port, IReadOnlyList<CoopPlayerView> Players, CoopOptions Options, IReadOnlyList<CoopAskView> JoinAsks,
    IReadOnlyList<CoopAskView> VisitAsks, IReadOnlyList<OfferNote> Offers, IReadOnlyList<CoopLineView> Lines, bool InRegion, string? VisitRefused, string? Problem);
