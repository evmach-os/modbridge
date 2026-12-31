namespace ModBridge.Coop;

/// <summary>As chaves das entidades na sala: <c>participante &lt;&lt; 24 | número</c> (§26.2).</summary>
public static class CoopKeys
{
    /// <summary>O participante que é o host da sala.</summary>
    public const uint Host = 1;

    private const uint FirstAlly = 0x000010;
    private const uint FirstEnemy = 0x000100;
    private const uint FirstDrop = 0x800000;

    /// <summary>O jogador.</summary>
    public static uint Player(uint peer) => (peer << 24) | 1;

    /// <summary>A companheira dele.</summary>
    public static uint Companion(uint peer) => (peer << 24) | 2;

    /// <summary>O n-ésimo aliado que o jogo dá a quem joga (só o host cria).</summary>
    public static uint Ally(uint n) => (Host << 24) | (FirstAlly + (n % (FirstEnemy - FirstAlly)));

    /// <summary>É um aliado do jogo?</summary>
    public static bool IsAlly(uint key) => PeerOf(key) == Host && (key & 0xFFFFFF) is >= FirstAlly and < FirstEnemy;

    /// <summary>O n-ésimo inimigo (só o host cria).</summary>
    public static uint Enemy(uint n) => (Host << 24) | (FirstEnemy + (n % (FirstDrop - FirstEnemy)));

    /// <summary>O n-ésimo item largado (só o host cria).</summary>
    public static uint Drop(uint n) => (Host << 24) | (FirstDrop + (n % 0x7FFFFF));

    /// <summary>De quem é.</summary>
    public static uint PeerOf(uint key) => key >> 24;

    /// <summary>É o jogador ou a companheira de alguém?</summary>
    public static bool IsPerson(uint key) => key != 0 && (key & 0xFFFFFF) is 1 or 2;
}
