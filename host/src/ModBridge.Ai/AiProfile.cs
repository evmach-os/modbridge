namespace ModBridge.Ai;

/// <summary>
/// Um perfil de IA (<c>ai.profiles</c> do <c>modbridge.project.json</c>): qual modelo do motor-llm usar (local, ou
/// online <c>provedor:modelo</c> com o aceite registrado no motor), em que placa, com que system e parâmetros, e para
/// quais perfis passar quando este não serve (a reserva: local ↔ online).
/// </summary>
/// <remarks>Igualdade por valor, inclusive da lista <see cref="Fallback"/>.</remarks>
public sealed record AiProfile
{
    /// <summary>Nome do perfil (a chave em <c>ai.profiles</c>).</summary>
    public string Name { get; init; } = AiSettings.DefaultProfileName;

    /// <summary>
    /// Modelo do motor (ex.: <c>gemma-4-E2B-it</c>); vazio = o modelo padrão do ModBridge (<see cref="AiMotors.DefaultModel"/>,
    /// preenchido por <see cref="AiSettings.Resolve"/>), senão o modelo padrão do motor. Um modelo ONLINE tem o nome
    /// <c>provedor:modelo</c> (ex.: <c>anthropic:claude-haiku-5-5</c>; <see cref="AiMotors.IsOnlineModel"/>): os dados saem do
    /// computador e o motor só atende com o aceite do usuário — sem ele, a <see cref="Fallback"/> entra.
    /// </summary>
    public string Model { get; init; } = "";

    /// <summary>
    /// Placa em que o perfil espera o modelo (<c>gpu:0</c>, <c>gpu:1</c>, <c>cpu</c>; nulo = a do motor). Hoje o motor-llm
    /// gera sempre na placa configurada <b>nele</b> para o modelo (tela Modelos → dispositivo): este campo não muda isso —
    /// serve para o ModBridge avisar no log quando as duas não batem.
    /// </summary>
    public string? Device { get; init; }

    /// <summary>Carregar o modelo ao iniciar o projeto (em segundo plano, sem bloquear).</summary>
    public bool Preload { get; init; }

    /// <summary>System do perfil (JSON: <c>system</c>). O nome evita conflito com o namespace <c>System</c>.</summary>
    public string SystemPrompt { get; init; } = "";

    /// <summary>Teto de tokens da resposta (nulo = o padrão do motor).</summary>
    public int? MaxTokens { get; init; }

    /// <summary>Temperatura (0 = sempre a resposta mais provável; nulo = o padrão do motor).</summary>
    public float? Temperature { get; init; }

    /// <summary>Raciocínio antes da resposta (nulo = o padrão do modelo).</summary>
    public bool? Think { get; init; }

    /// <summary>Prioridade na fila do motor (maior sai antes; 0 = normal).</summary>
    public int Priority { get; init; }

    /// <summary>Orçamento padrão de tokens por imagem em <c>WithScreen</c>/<c>WithImage</c> (70, 140, 280, 560 ou 1120).</summary>
    public int ImageTokens { get; init; } = 140;

    /// <summary>Teto aproximado do contexto do jogo, em tokens (≈ 4 caracteres por token).</summary>
    public int ContextTokens { get; init; } = 600;

    /// <summary>
    /// Teto de uma conversa (<c>InConversation</c>, cérebros com <c>Conversation()</c>), em tokens: passou disso, a
    /// conversa recomeça do system no pedido seguinte. Prints e contexto do jogo entram no histórico a cada turno; sem
    /// teto, cada passo fica mais lento até estourar o contexto do modelo. 0 = sem teto. JSON: <c>conversationTokens</c>.
    /// </summary>
    public int ConversationTokens { get; init; } = 8192;

    /// <summary>
    /// Perfis tentados, em ordem, quando este não serve para o pedido ou o modelo falha. Vale entre local e online: um
    /// perfil online com reserva local segue respondendo sem o aceite dos modelos online (ou com o provedor fora, sem
    /// chave, sem cota); um perfil local pode ter um online na reserva.
    /// </summary>
    public IReadOnlyList<string> Fallback { get; init; } = [];

    /// <summary>Prazo da chamada (JSON: <c>timeoutMs</c>; 0 = sem prazo).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Limite de chamadas por minuto deste perfil (janela deslizante; 0 = sem limite).</summary>
    public int MaxCallsPerMinute { get; init; }

    /// <summary>Igualdade por valor (a lista <see cref="Fallback"/> é comparada item a item).</summary>
    public bool Equals(AiProfile? other) =>
        other is not null
        && string.Equals(Name, other.Name, StringComparison.Ordinal)
        && string.Equals(Model, other.Model, StringComparison.Ordinal)
        && string.Equals(Device, other.Device, StringComparison.Ordinal)
        && Preload == other.Preload
        && string.Equals(SystemPrompt, other.SystemPrompt, StringComparison.Ordinal)
        && MaxTokens == other.MaxTokens
        && Nullable.Equals(Temperature, other.Temperature)
        && Think == other.Think
        && Priority == other.Priority
        && ImageTokens == other.ImageTokens
        && ContextTokens == other.ContextTokens
        && ConversationTokens == other.ConversationTokens
        && (Fallback ?? []).SequenceEqual(other.Fallback ?? [], StringComparer.Ordinal)
        && Timeout == other.Timeout
        && MaxCallsPerMinute == other.MaxCallsPerMinute;

    /// <summary>Código de dispersão coerente com <see cref="Equals(AiProfile?)"/>.</summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(Model, StringComparer.Ordinal);
        hash.Add(Device, StringComparer.Ordinal);
        hash.Add(Preload);
        hash.Add(SystemPrompt, StringComparer.Ordinal);
        hash.Add(MaxTokens);
        hash.Add(Temperature);
        hash.Add(Think);
        hash.Add(Priority);
        hash.Add(ImageTokens);
        hash.Add(ContextTokens);
        hash.Add(ConversationTokens);
        foreach (var name in Fallback ?? [])
        {
            hash.Add(name, StringComparer.Ordinal);
        }

        hash.Add(Timeout);
        hash.Add(MaxCallsPerMinute);
        return hash.ToHashCode();
    }
}
