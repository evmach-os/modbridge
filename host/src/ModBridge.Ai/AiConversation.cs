namespace ModBridge.Ai;

/// <summary>
/// Uma conversa com histórico no motor-llm (sessão <c>mb:&lt;sessão&gt;:&lt;nome&gt;</c>): cada pergunta paga só o que é
/// novo e a conversa continua depois de uma recarga do script (é identificada pelo nome). Passou do contexto do
/// modelo, recomeça sozinha só com a mensagem atual.
/// </summary>
public sealed class AiConversation
{
    private readonly AiClient _client;
    private readonly string? _system;

    internal AiConversation(AiClient client, string name, string? system)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _client = client;
        Name = name.Trim();
        _system = string.IsNullOrWhiteSpace(system) ? null : system;
    }

    /// <summary>Nome da conversa (a sessão no motor é <c>mb:&lt;sessão&gt;:&lt;nome&gt;</c>).</summary>
    public string Name { get; }

    /// <summary>Um pedido já dentro da conversa (dá para somar contexto, print, ferramentas...).</summary>
    public AiRequest Prompt(string text)
    {
        var request = _client.Request().InConversation(Name);
        if (_system is not null)
        {
            request = request.AppendSystem(_system);
        }

        return request.Prompt(text);
    }

    /// <summary>Uma fala na conversa; devolve a resposta.</summary>
    public Task<string> AskAsync(string text, CancellationToken ct = default) => Prompt(text).AskAsync(ct);

    /// <summary>Uma decisão tipada dentro da conversa (JSON no esquema de <typeparamref name="T"/>).</summary>
    public Task<T> DecideAsync<T>(string text, CancellationToken ct = default) => Prompt(text).DecideAsync<T>(ct);

    /// <summary>Fecha a sessão no motor: a próxima pergunta recomeça só com o system. Sem motor, não faz nada.</summary>
    public async Task ResetAsync(CancellationToken ct = default)
    {
        var env = _client.Environment;
        ModBridge.Llm.MotorLlmClient motor;
        try
        {
            motor = env.Motor;
        }
        catch (AiException e)
        {
            env.Log.Debug($"IA: conversa \"{Name}\" não recomeçou ({e.Message}).");
            return;
        }

        foreach (var session in env.TakeConversationSessions(Name))
        {
            try
            {
                await motor.Session(session).CloseAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                env.Log.Debug($"IA: não foi possível fechar a sessão {session} no motor ({e.Message}).");
            }
        }
    }
}
