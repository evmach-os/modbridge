// Inbox — o que o cérebro (nível 3) tem para resolver: as mensagens de quem fala com ele e os empates da utilidade.
//
// O cérebro não tem fila de ciclos (um pedido que chega enquanto ele pensa só fica "pendente"), por isso o CONTEÚDO
// espera aqui e quem põe também acorda o cérebro (ctx.Brains.Wake). No ciclo seguinte, o Perceive tira tudo de uma vez:
// duas mensagens seguidas recebem uma resposta só.
//
// Receive é a porta de entrada da conversa, a mesma para a ação conversar (Studio) e para o chat do jogo (evento
// player.chat, nos jogos que têm): a pessoa fica "por perto" (Social), a fala vira lembrança (People), um plano de
// explorar/descansar/dar espaço é interrompido (Director: quem fala com ele vem primeiro) e o cérebro acorda.

/// <summary>Uma mensagem de alguém para o anfitrião.</summary>
public sealed record Message(string From, string Text, DateTimeOffset At);

public static class Inbox
{
    public const int MaxLength = 300;
    private const int MaxMessages = 6;

    private static readonly object Sync = new();
    private static readonly List<Message> Messages = [];
    private static IReadOnlyList<Choice>? _choice;

    /// <summary>Alguém falou com o anfitrião (ação conversar ou chat do jogo).</summary>
    public static void Receive(ScriptContext ctx, string from, string text, string source)
    {
        var name = Social.Clean(from);
        if (name.Length == 0 || Social.IsSomeone(name))
        {
            name = "Visitante";
        }

        var message = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        if (message.Length == 0)
        {
            return;
        }

        if (message.Length > MaxLength)
        {
            message = message[..MaxLength];
        }

        var now = DateTimeOffset.UtcNow;
        Social.Heard(name, now);
        People.Heard(ctx, name, message);
        lock (Sync)
        {
            Messages.Add(new Message(name, message, now));
            if (Messages.Count > MaxMessages)
            {
                Messages.RemoveAt(0);
            }
        }

        ctx.Log.Info($"{name} ({source}): {message}");
        Director.Interrupted(ctx, name);
        if (!ctx.Brains.IsRunning(Anfitriao.BrainName))
        {
            ctx.Log.Warn("o cérebro do anfitrião está parado (Studio: painel IA → Cérebros → iniciar): a mensagem espera.");
            return;
        }

        ctx.Brains.Wake(Anfitriao.BrainName, "conversa");
    }

    /// <summary>Tira todas as mensagens que esperam (vazia se não há).</summary>
    public static IReadOnlyList<Message> TakeMessages()
    {
        lock (Sync)
        {
            var all = Messages.ToList();
            Messages.Clear();
            return all;
        }
    }

    /// <summary>A utilidade empatou: o cérebro escolhe entre estas opções (Director).</summary>
    public static void RequestChoice(IReadOnlyList<Choice> options)
    {
        lock (Sync)
        {
            _choice = options;
        }
    }

    /// <summary>Tira o pedido de escolha (nulo se não há).</summary>
    public static IReadOnlyList<Choice>? TakeChoice()
    {
        lock (Sync)
        {
            var choice = _choice;
            _choice = null;
            return choice;
        }
    }
}
