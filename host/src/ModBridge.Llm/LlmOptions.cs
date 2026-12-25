namespace ModBridge.Llm;

/// <summary>Opções da conexão com o motor.</summary>
public sealed class LlmOptions
{
    /// <summary>Nome deste programa (aparece na tela Conexões do motor).</summary>
    public string ClientName { get; set; } = "modbridge-host";

    /// <summary>Modelo usado quando o pedido não diz; vazio = o padrão do motor.</summary>
    public string Model { get; set; } = "";

    /// <summary>Quanto esperar o pipe/TCP aceitar a conexão.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Por quanto tempo o resultado de <see cref="MotorLlmClient.CheckAsync"/> vale.</summary>
    public TimeSpan AvailabilityCacheFor { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Rodadas máximas de ferramenta num <c>AskWithToolsAsync</c> (o modelo pede, o programa responde).</summary>
    public int MaxToolRounds { get; set; } = 5;

    internal LlmOptions Clone() => (LlmOptions)MemberwiseClone();
}

/// <summary>Parâmetros de geração; o que ficar nulo usa o padrão da sessão e depois o do motor.</summary>
public sealed record LlmParams
{
    /// <summary>Teto de tokens na resposta (o motor usa 256 se ninguém disser).</summary>
    public int? MaxTokens { get; init; }

    /// <summary>0 = sempre a resposta mais provável (reproduzível); 0,6–0,9 = variada.</summary>
    public float? Temperature { get; init; }

    /// <summary>Sorteio só entre os <c>k</c> tokens mais prováveis (0 = sem corte).</summary>
    public int? TopK { get; init; }

    /// <summary>Sorteio só entre os tokens que somam essa probabilidade (0 ou 1 = sem corte).</summary>
    public float? TopP { get; init; }

    /// <summary>Semente do sorteio (a mesma semente com os mesmos parâmetros repete a resposta).</summary>
    public ulong? Seed { get; init; }

    /// <summary>Liga o raciocínio do modelo antes da resposta (mais lento).</summary>
    public bool? Think { get; init; }

    /// <summary>Textos que encerram a resposta (não entram nela).</summary>
    public IReadOnlyList<string>? Stop { get; init; }

    /// <summary>
    /// Prioridade na fila do modelo (<c>Gerar.prioridade</c>): maior sai antes; a mesma prioridade sai na ordem de
    /// chegada. Nulo = 0 (ou a do padrão da sessão).
    /// </summary>
    public int? Priority { get; init; }

    /// <summary>
    /// Só em sessão (<c>Gerar.substituir</c>): o pedido novo cancela a geração em curso desta sessão — aqui no
    /// cliente (quem esperava por ela recebe <see cref="LlmException"/> com código <c>Cancelado</c>) e no motor
    /// (também a que estiver na fila). Na pergunta avulsa é ignorado.
    /// </summary>
    public bool? Replace { get; init; }

    /// <summary>
    /// JSON Schema que a resposta tem de seguir (vazio/nulo = texto livre). Vale em qualquer envio — sessão,
    /// imagem, ferramentas —; o <c>jsonSchema</c> explícito da pergunta avulsa tem precedência.
    /// </summary>
    public string? JsonSchema { get; init; }

    /// <summary>Respostas curtas e diretas, como a fala de um NPC.</summary>
    public static LlmParams Short { get; } = new() { MaxTokens = 80 };
}

/// <summary>Configuração de uma sessão ao vivo (quadros empurrados continuamente).</summary>
public sealed record LlmLiveOptions
{
    /// <summary>Quantos quadros ficam no contexto; passou disso, os mais antigos saem.</summary>
    public int MaxFrames { get; init; } = 8;

    /// <summary>Detalhe de cada quadro: 70 (rápido, ~0,1 s na GPU), 140 ou 280.</summary>
    public int TokensPerFrame { get; init; } = 70;

    /// <summary>Quadro que chega com o motor ocupado nesta sessão é descartado (em vez de esperar).</summary>
    public bool DropWhenBusy { get; init; } = true;

    /// <summary>Se definido, o motor pergunta <see cref="AutoQuestion"/> sozinho nesse intervalo (só com quadro novo).</summary>
    public TimeSpan? AutoAskEvery { get; init; }

    /// <summary>A pergunta automática (obrigatória com <see cref="AutoAskEvery"/>).</summary>
    public string AutoQuestion { get; init; } = "";
}
