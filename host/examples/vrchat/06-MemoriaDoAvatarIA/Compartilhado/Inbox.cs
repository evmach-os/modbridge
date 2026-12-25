// Inbox — o que o cérebro tem para responder: as boas-vindas de uma sessão nova (SessionKeeper) e as mensagens do dono
// (ação conversar).
//
// Quem põe aqui também acorda o cérebro (ctx.Brains.Wake). O cérebro não tem fila de ciclos — um pedido que chega
// enquanto ele pensa só fica "pendente", e vale o mais recente —, por isso o CONTEÚDO espera aqui: no ciclo seguinte,
// o Perceive tira tudo de uma vez e responde junto (boas-vindas + duas mensagens = uma resposta só).
// Campos estáticos: valem para a versão carregada (um hot reload esvazia; a sessão que continua não pede saudação).

public static class Inbox
{
    private const int MaxMessages = 5;

    private static readonly object Sync = new();
    private static readonly List<string> Messages = [];
    private static SessionStart? _greeting;

    /// <summary>Pede as boas-vindas de uma sessão nova.</summary>
    public static void RequestGreeting(SessionStart start)
    {
        lock (Sync)
        {
            _greeting = start;
        }
    }

    /// <summary>Tira o pedido de boas-vindas (nulo se não há).</summary>
    public static SessionStart? TakeGreeting()
    {
        lock (Sync)
        {
            var greeting = _greeting;
            _greeting = null;
            return greeting;
        }
    }

    /// <summary>Uma mensagem do dono (passou de 5 esperando, a mais velha sai).</summary>
    public static void Post(string message)
    {
        lock (Sync)
        {
            Messages.Add(message);
            if (Messages.Count > MaxMessages)
            {
                Messages.RemoveAt(0);
            }
        }
    }

    /// <summary>Tira todas as mensagens que esperam (vazia se não há).</summary>
    public static IReadOnlyList<string> TakeMessages()
    {
        lock (Sync)
        {
            var all = Messages.ToList();
            Messages.Clear();
            return all;
        }
    }
}
