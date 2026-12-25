// Hero — o Player IA do Skyrim: os PONTOS DE INTERESSE (para onde ir e o que ativar lá), o ponto atual, a tarefa em
// andamento e a memória dos lugares visitados.
//
// Só o que o SDK do jogador oferece no Skyrim (proposta PLAYER-IA): andar pelo piloto automático (PathAsync), ativar o
// que está perto (ActivateAsync — "apertar E": porta, alavanca, baú, corpo), beber/comer (EatAsync), olhar e atacar.
// O que não existe no contrato — achar sozinho as portas e os baús do mundo (não há como LISTAR objetos por perto) —
// vira esta lista editável. Os pontos de fábrica são os do mock (a porta e o baú); no Skyrim, troque pelos seus
// (posição + referência do objeto; referência vazia = ativa o que estiver na mira ao chegar).

public sealed record PointOfInterest(string Name, Vec3 Position, string? ObjectId);

public static class Hero
{
    public const string MemoryName = "Jogador";

    /// <summary>Os pontos de interesse, na ordem da volta.</summary>
    public static readonly IReadOnlyList<PointOfInterest> Points =
    [
        new("porta", new Vec3(-3, 64, 2), "mock:door"),
        new("bau", new Vec3(1, 64, -2), "mock:chest"),
        new("praca", new Vec3(4, 64, 4), null),
    ];

    private static readonly object Gate = new();
    private static int _next;
    private static string? _wanted;
    private static DateTimeOffset _busyUntil = DateTimeOffset.MinValue;

    /// <summary>Uma tarefa do piloto automático está rodando (até o player.task_finished, ou 30 s)?</summary>
    public static bool Busy
    {
        get { lock (Gate) { return DateTimeOffset.UtcNow < _busyUntil; } }
    }

    /// <summary>Marca/limpa a tarefa em andamento.</summary>
    public static void SetBusy(bool busy)
    {
        lock (Gate)
        {
            _busyUntil = busy ? DateTimeOffset.UtcNow.AddSeconds(30) : DateTimeOffset.MinValue;
        }
    }

    /// <summary>A IA (ou o pedido "ia, vai ao baú") escolheu o próximo ponto pelo nome.</summary>
    public static bool Choose(string? name)
    {
        var point = Find(name);
        lock (Gate)
        {
            _wanted = point?.Name;
        }

        return point is not null;
    }

    /// <summary>O próximo ponto: o escolhido pela IA, senão o seguinte da volta.</summary>
    public static PointOfInterest Next()
    {
        lock (Gate)
        {
            if (_wanted is { } wanted && Find(wanted) is { } chosen)
            {
                _wanted = null;
                return chosen;
            }

            var point = Points[_next % Points.Count];
            _next++;
            return point;
        }
    }

    /// <summary>O ponto pelo nome (sem diferenciar maiúsculas); nulo = não existe.</summary>
    public static PointOfInterest? Find(string? name) =>
        Points.FirstOrDefault(p => string.Equals(p.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Os pontos para a IA, com quantas vezes já foi a cada um (memória).</summary>
    public static string Describe(ScriptContext ctx)
    {
        var visits = ctx.Memory(MemoryName).GetFact<Dictionary<string, int>>("visitas") ?? new Dictionary<string, int>();
        return string.Join("; ", Points.Select(p => $"{p.Name} ({(visits.TryGetValue(p.Name, out var n) ? $"{n} visita(s)" : "nunca fui")})"));
    }

    /// <summary>Conta a visita a um ponto (memória do personagem, por mundo/save).</summary>
    public static void Visited(ScriptContext ctx, PointOfInterest point)
    {
        var memory = ctx.Memory(MemoryName);
        var visits = memory.GetFact<Dictionary<string, int>>("visitas") ?? new Dictionary<string, int>();
        visits[point.Name] = visits.GetValueOrDefault(point.Name) + 1;
        memory.SetFact("visitas", visits);
        if (visits[point.Name] == 1)
        {
            memory.Remember($"Cheguei pela primeira vez a {point.Name}.", kind: "lugar", importance: 0.4, source: "jogador");
        }
    }
}
