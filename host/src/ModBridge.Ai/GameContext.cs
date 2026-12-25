namespace ModBridge.Ai;

/// <summary>Partes do contexto do jogo que vão para a IA (<see cref="GameContextBuilder"/>).</summary>
[Flags]
public enum GameContext
{
    /// <summary>Nada.</summary>
    None = 0,

    /// <summary>Jogo e versão.</summary>
    Session = 1,

    /// <summary>O jogador local: nome, posição, vida, pose, mundo.</summary>
    Player = 2,

    /// <summary>Hora do dia e clima.</summary>
    World = 4,

    /// <summary>NPCs e jogadores por perto, do mais perto para o mais longe.</summary>
    Nearby = 8,

    /// <summary>Companheiros.</summary>
    Companions = 16,

    /// <summary>O que o observador vê e ouve.</summary>
    Perception = 32,

    /// <summary>Eventos recentes (<see cref="EventMemory"/>).</summary>
    RecentEvents = 64,

    /// <summary>Notas do script (<see cref="EventMemory.Note"/>).</summary>
    Notes = 128,

    /// <summary>Sessão, jogador, mundo, por perto, eventos recentes e notas.</summary>
    Default = Session | Player | World | Nearby | RecentEvents | Notes,

    /// <summary>Tudo.</summary>
    All = Session | Player | World | Nearby | Companions | Perception | RecentEvents | Notes,
}

/// <summary>Opções do contexto do jogo.</summary>
public sealed class GameContextOptions
{
    /// <summary>Quem observa (companheiro ou NPC): distâncias e percepção a partir dele. Nulo = o jogador local.</summary>
    public string? ObserverId { get; set; }

    /// <summary>Raio de "Por perto", em metros.</summary>
    public double NearbyRadius { get; set; } = 24;

    /// <summary>Máximo de entidades em "Por perto" (e em cada lista).</summary>
    public int MaxEntities { get; set; } = 12;

    /// <summary>Janela dos eventos recentes.</summary>
    public TimeSpan RecentWindow { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Máximo de eventos recentes.</summary>
    public int MaxEvents { get; set; } = 12;

    /// <summary>Teto aproximado em tokens (≈ 4 caracteres por token); 0 = o <c>ContextTokens</c> do perfil (sem corte fora de um pedido).</summary>
    public int MaxTokens { get; set; }

    /// <summary>false = texto pt-BR compacto (uma linha por seção); true = JSON.</summary>
    public bool Json { get; set; }

    /// <summary>Filtro dos eventos recentes por tipo (aceita curinga, ex.: <c>entity.*</c>); nulo = todos.</summary>
    public IReadOnlyList<string>? EventTypes { get; set; }

    /// <summary>
    /// Incluir os ids das entidades (<c>zombie #npc-3 a 6 m</c>), para a IA poder usar ferramentas como <c>atacar</c> e
    /// <c>olhar_para</c>. Padrão: sim.
    /// </summary>
    public bool IncludeIds { get; set; } = true;
}
