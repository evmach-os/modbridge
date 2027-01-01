namespace ModBridge.Coop.Rules;

/// <summary>A região do host: combate e loot só são divididos nela. Em geral é a volta dele, porque só ali o jogo dele simula.</summary>
public static class RegionRules
{
    /// <summary>Entra a esta distância (o que o jogo do host acompanha).</summary>
    public const double EnterM = 60;

    /// <summary>Sai a esta (a folga evita entrar e sair na beira).</summary>
    public const double LeaveM = 72;

    /// <summary>O jogo desta pessoa tem este mapa agora? Também o vizinho, se os dois estão carregados no mesmo chão: um portão não separa a sala.</summary>
    public static bool Sees(WhereNote? who, string? world) =>
        who is { Ready: true } && world is { Length: > 0 }
        && (who.World == world || (who.Near ?? "").Split(',').Contains(world, StringComparer.Ordinal));

    /// <summary>Metros entre os dois; infinito em mapas que nenhum dos dois jogos tem juntos ou sem resposta do jogo.</summary>
    public static double Distance(WhereNote? a, WhereNote? b) =>
        a is null || b is null || !a.Ready || !b.Ready || !(Sees(a, b.World) || Sees(b, a.World))
            ? double.PositiveInfinity
            : Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z - b.Z, 2));

    /// <summary>Está na região? <paramref name="wholeMap"/> = ela é o mapa inteiro do host (<see cref="CoopSupport.WholeMap"/>).</summary>
    public static bool Inside(WhereNote? host, WhereNote? guest, bool before, bool wholeMap = false) =>
        Distance(host, guest) <= (wholeMap ? double.MaxValue : before ? LeaveM : EnterM);
}

/// <summary>"Ir até o host": quando não dá, e por quê.</summary>
public static class VisitRules
{
    /// <summary>O motivo de não poder ir agora, ou nulo.</summary>
    public static string? Refusal(WhereNote? host, WhereNote? guest) => (host, guest) switch
    {
        (_, null or { Ready: false }) => "O seu jogo está carregando.",
        (_, { Downed: true }) => "Você está caído: espere um amigo levantar você.",
        (_, { InCombat: true }) => "Você está em combate.",
        (null or { Ready: false }, _) => "O host está carregando uma área. Tente daqui a pouco.",
        ({ Downed: true }, _) => "O host está caído.",
        ({ InCombat: true }, _) => "O host está em combate.",
        _ => null,
    };
}
