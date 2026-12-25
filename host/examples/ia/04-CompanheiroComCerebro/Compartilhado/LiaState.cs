// LiaState — o que o principal (que chama a Lia) e o cérebro (que pensa por ela) dividem: o ID da Lia, o nome do
// jogador e a MEMÓRIA dela.
//
// Tudo no projeto compila junto, então os dois enxergam esta classe. Os campos estáticos valem para a versão
// carregada: a cada hot reload, o principal acha a mesma Lia de novo (o ID fica no ctx.State dele) e grava aqui antes
// de o cérebro começar. Os componentes rodam em filas diferentes, por isso o lock.
//
// A memória NÃO fica num campo: ctx.Memory("Lia") devolve sempre a mesma (por mundo; ela vive no host e sobrevive ao
// hot reload, à parada e ao jogo fechado). Arquivo: .state/memoria/<mundo>/Lia.json.

using ModBridge.Memory;

public static class LiaState
{
    /// <summary>Nome da companheira no jogo (e da memória dela).</summary>
    public const string Name = "Lia";

    private static readonly object Sync = new();
    private static string? _id;
    private static string? _ownerName;

    /// <summary>ID da companheira (nulo = não há Lia nesta sessão).</summary>
    public static string? Id
    {
        get
        {
            lock (Sync)
            {
                return _id;
            }
        }

        set
        {
            lock (Sync)
            {
                _id = value;
            }
        }
    }

    /// <summary>Nome do jogador que ela acompanha (nulo = ainda não leu; sem player.query).</summary>
    public static string? OwnerName
    {
        get
        {
            lock (Sync)
            {
                return _ownerName;
            }
        }

        set
        {
            lock (Sync)
            {
                _ownerName = value;
            }
        }
    }

    /// <summary>De quem a Lia fala na memória: o nome do jogador, ou "o jogador".</summary>
    public static string Owner => OwnerName ?? "o jogador";

    /// <summary>A memória da Lia neste mundo (combinados, lugares, o que o jogador disse, o que ela acha dele).</summary>
    public static CharacterMemory Memory(ScriptContext ctx) => ctx.Memory(Name);
}
