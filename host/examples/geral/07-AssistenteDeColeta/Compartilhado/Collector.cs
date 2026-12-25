// Collector — estado compartilhado do assistente e a espera pelo fim das ações do companheiro.
//
// Comandos de companheiro (pegar, entregar...) são aceitos na hora, mas terminam depois: o jogo avisa com o
// evento "companion.action_finished". Para uma ação assíncrona poder "esperar o fim", o handler desse evento
// (Eventos/companion.action_finished/) chama Collector.Complete, e quem espera usa Collector.Expect:
//
//     using var pickUp = Collector.Expect(id, "pick_up");   // 1. começa a esperar ANTES do comando
//     await companions.PickUpAsync(id, ct: ct);            // 2. manda o comando
//     var ok = await pickUp.WaitAsync(timeout, ct);         // 3. espera o evento (ou o tempo acabar)
//
// Campos estáticos valem para a versão carregada; o modo é copiado para o ctx.State do principal a cada tick.

/// <summary>O que o assistente está fazendo.</summary>
public enum AssistantMode
{
    /// <summary>Segue o jogador.</summary>
    Follow,

    /// <summary>Pega itens por perto e entrega ao jogador.</summary>
    Collect,
}

public static class Collector
{
    private static readonly object Sync = new();
    private static readonly List<ExpectedAction> Pending = [];
    private static string? _assistantId;
    private static AssistantMode _mode = AssistantMode.Collect;

    /// <summary>ID do companheiro assistente (nulo = ainda não chegou).</summary>
    public static string? AssistantId
    {
        get
        {
            lock (Sync)
            {
                return _assistantId;
            }
        }

        set
        {
            lock (Sync)
            {
                _assistantId = value;
            }
        }
    }

    /// <summary>Modo atual.</summary>
    public static AssistantMode Mode
    {
        get
        {
            lock (Sync)
            {
                return _mode;
            }
        }

        set
        {
            lock (Sync)
            {
                _mode = value;
            }
        }
    }

    /// <summary>Alterna entre seguir e coletar; devolve o modo novo.</summary>
    public static AssistantMode Toggle()
    {
        lock (Sync)
        {
            _mode = _mode == AssistantMode.Follow ? AssistantMode.Collect : AssistantMode.Follow;
            return _mode;
        }
    }

    /// <summary>Nome do modo para o log.</summary>
    public static string Describe(AssistantMode mode) => mode == AssistantMode.Follow ? "seguir" : "coletar";

    /// <summary>Começa a esperar o fim de uma ação do companheiro (chame antes de mandar o comando).</summary>
    public static ExpectedAction Expect(string companionId, string action)
    {
        var expected = new ExpectedAction(companionId, action);
        lock (Sync)
        {
            Pending.Add(expected);
        }

        return expected;
    }

    /// <summary>Chamado pelo handler de companion.action_finished.</summary>
    public static void Complete(string companionId, string action, bool success)
    {
        List<ExpectedAction> done;
        lock (Sync)
        {
            done = Pending.Where(p => p.CompanionId == companionId && p.ActionName == action).ToList();
            foreach (var p in done)
            {
                Pending.Remove(p);
            }
        }

        foreach (var p in done)
        {
            p.SetResult(success);
        }
    }

    internal static void Forget(ExpectedAction expected)
    {
        lock (Sync)
        {
            Pending.Remove(expected);
        }
    }
}

/// <summary>Espera pelo fim de uma ação de companheiro (ver <see cref="Collector.Expect"/>).</summary>
public sealed class ExpectedAction : IDisposable
{
    private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal ExpectedAction(string companionId, string actionName)
    {
        CompanionId = companionId;
        ActionName = actionName;
    }

    public string CompanionId { get; }

    public string ActionName { get; }

    /// <summary>Espera o jogo avisar o fim. Verdadeiro se a ação deu certo; falso se falhou ou o tempo acabou.</summary>
    public async Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            return await _done.Task.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public void Dispose() => Collector.Forget(this);

    internal void SetResult(bool success) => _done.TrySetResult(success);
}
