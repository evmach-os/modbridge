using MotorLlm.Protocolo.V1;

namespace ModBridge.Llm;

/// <summary>A resposta inteira de um pedido.</summary>
/// <param name="Text">O texto da resposta (sem o raciocínio).</param>
/// <param name="Thinking">O raciocínio, quando ligado.</param>
/// <param name="FinishReason">fim | limite | cancelado | parada | ferramenta</param>
/// <param name="ToolCalls">As ferramentas que o modelo pediu (com <c>FinishReason</c> = ferramenta).</param>
/// <param name="Metrics">Tempos e tokens do pedido.</param>
public sealed record LlmReply(string Text, string Thinking, string FinishReason, IReadOnlyList<LlmToolCall> ToolCalls, LlmMetrics Metrics)
{
    /// <summary>A resposta foi cortada pelo teto de tokens.</summary>
    public bool Truncated => FinishReason == "limite";

    /// <summary>
    /// Texto que o modelo escreveu com forma de chamada de ferramenta, mas que não deu para executar
    /// (<see cref="FinishReason"/> <c>ferramenta-incompleta</c>): não vira fala (<see cref="Text"/> fica vazio), mas
    /// fica aqui para diagnóstico (rastro da IA).
    /// </summary>
    public string? Unrecognized { get; init; }

    internal static LlmReply From(Fim f) => new(
        f.Texto,
        f.Pensamento,
        f.Motivo,
        f.Chamadas.Select(c => new LlmToolCall(c.ChamadaId, c.Nome, c.ArgumentosJson)).ToList(),
        LlmMetrics.From(f.Metricas));
}

/// <summary>Um pedaço da resposta em streaming. O último traz <see cref="Final"/>.</summary>
/// <param name="Text">O pedaço do texto (vazio no último).</param>
/// <param name="IsThinking">O pedaço é do raciocínio (<c>&lt;think&gt;</c>), não da resposta.</param>
/// <param name="Final">A resposta inteira, só no último pedaço.</param>
public sealed record LlmDelta(string Text, bool IsThinking, LlmReply? Final = null);

/// <summary>Uma chamada de ferramenta pedida pelo modelo.</summary>
/// <param name="Id">Identificador da chamada (volta junto com o resultado).</param>
/// <param name="Name">Nome da ferramenta.</param>
/// <param name="ArgumentsJson">Os argumentos, em JSON.</param>
public sealed record LlmToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>Tempos e tokens de um pedido.</summary>
/// <param name="PromptTokens">Tokens no contexto ao começar a responder.</param>
/// <param name="ReusedTokens">Tokens que já estavam no contexto do motor (não foram reprocessados).</param>
/// <param name="GeneratedTokens">Tokens da resposta.</param>
/// <param name="QueueMs">Espera na fila do modelo.</param>
/// <param name="TimeToFirstTokenMs">Do pedido ao 1º token, fila incluída.</param>
/// <param name="DecodeTokensPerSecond">Velocidade da resposta.</param>
/// <param name="Device">Onde rodou: cpu, gpu:0… (num modelo online, o que o motor informar)</param>
public sealed record LlmMetrics(
    int PromptTokens,
    int ReusedTokens,
    int GeneratedTokens,
    double QueueMs,
    double TimeToFirstTokenMs,
    double DecodeTokensPerSecond,
    string Device)
{
    /// <summary>Modelo online: o provedor que respondeu (anthropic, openai…); vazio num modelo local.</summary>
    public string Provider { get; init; } = "";

    /// <summary>Modelo online: o custo estimado do pedido, em US$ (0 = desconhecido ou local).</summary>
    public double CostUsd { get; init; }

    /// <summary>Modelo online: os detalhes que o provedor informou (nulo num modelo local ou num motor anterior ao v4).</summary>
    public LlmOnlineMetrics? Online { get; init; }

    internal static LlmMetrics From(Metricas? m) => m is null
        ? new(0, 0, 0, 0, 0, 0, "")
        : new((int)m.TokensPrompt, (int)m.TokensReusados, (int)m.TokensGerados, m.EsperaFilaMs, m.TtftMs, m.DecodeTokS, m.Dispositivo)
        {
            Provider = m.Provedor,
            CostUsd = m.CustoUsd,
            Online = LlmOnlineMetrics.From(m.Online),
        };
}

/// <summary>Um modelo que o motor conhece.</summary>
/// <param name="Name">Nome do modelo (a pasta), ex.: <c>gemma-4-E2B-it</c>.</param>
/// <param name="State">
/// Situação, com o nome do enum <c>Situacao</c> do contrato: <c>Desconhecida</c>, <c>Ausente</c>, <c>NoDisco</c>,
/// <c>Carregando</c>, <c>NaRam</c>, <c>NaVram</c>, <c>Erro</c> ou <c>Online</c> (modelo online pronto, protocolo v3).
/// </param>
/// <param name="Device">Onde está ou vai rodar: <c>cpu</c>, <c>gpu:0</c>, <c>gpu:1</c>.</param>
/// <param name="IsDefault">É o modelo padrão do motor.</param>
/// <param name="Image">Aceita imagem.</param>
/// <param name="Json">Aceita resposta presa a um JSON Schema.</param>
/// <param name="Tools">Aceita ferramentas.</param>
/// <param name="Thinking">Tem raciocínio (<c>&lt;think&gt;</c>).</param>
public sealed record LlmModel(string Name, string State, string Device, bool IsDefault, bool Image, bool Json, bool Tools, bool Thinking)
{
    /// <summary>Aceita áudio.</summary>
    public bool Audio { get; init; }

    /// <summary>
    /// Modelo online (<c>provedor:modelo</c>, ex.: <c>anthropic:claude-sonnet-5-5</c>): roda numa API externa e os
    /// dados do pedido saem do computador. Só aparece na lista com o consentimento aceito (protocolo v3).
    /// </summary>
    public bool IsOnline { get; init; }

    /// <summary>O provedor do modelo online (anthropic, openai, xai, nvidia, google, deepseek, minimax, zai, openrouter).</summary>
    public string Provider { get; init; } = "";

    /// <summary>Aceita quadros de vídeo com instante (sessão ao vivo).</summary>
    public bool Video { get; init; }

    /// <summary>
    /// Aceita o <c>Escolher</c> do nível 2 (<see cref="MotorLlmClient.ChooseAsync"/>): a probabilidade de cada opção numa
    /// leitura só, sem gerar texto. Capacidade <c>escolher</c> da versão 2 do contrato (proposta).
    /// </summary>
    public bool Choose { get; init; }

    /// <summary>
    /// Tem a camada aprendida por tarefa do nível 2: aceita <see cref="MotorLlmClient.ReportOutcome"/> e a gestão das
    /// tarefas (<see cref="MotorLlmClient.ListLearningTasksAsync"/>…). Capacidade <c>aprendizado</c> da versão 2 (proposta).
    /// </summary>
    public bool Learning { get; init; }

    /// <summary>Arquitetura (ex.: <c>gemma4</c>, <c>qwen3_5</c>).</summary>
    public string Architecture { get; init; } = "";

    /// <summary>Repositório de origem (ex.: <c>google/gemma-4-E2B-it</c>).</summary>
    public string Repository { get; init; } = "";

    /// <summary>Formato dos pesos na memória: <c>q8</c> | <c>original</c>.</summary>
    public string Precision { get; init; } = "";

    /// <summary>A frase do erro, quando <see cref="State"/> = <c>Erro</c>.</summary>
    public string Error { get; init; } = "";

    /// <summary>Contexto máximo, em tokens.</summary>
    public int ContextMax { get; init; }

    /// <summary>Bytes ocupados na RAM.</summary>
    public ulong BytesRam { get; init; }

    /// <summary>Bytes ocupados na VRAM.</summary>
    public ulong BytesVram { get; init; }

    /// <summary>Bytes no disco (ou o tamanho aproximado do download, se ainda não foi baixado).</summary>
    public ulong BytesDisk { get; init; }

    /// <summary>Progresso da carga (0..1), enquanto <see cref="IsLoading"/>.</summary>
    public float Progress { get; init; }

    /// <summary>Pronto para responder (pesos na VRAM ou na RAM; num modelo online, a situação <c>Online</c>).</summary>
    public bool IsReady => State is "NaVram" or "NaRam" or "Online";

    /// <summary>Carregando agora.</summary>
    public bool IsLoading => State == "Carregando";

    internal static LlmModel From(Modelo m) => new(
        m.Nome,
        m.Situacao.ToString(),
        m.Dispositivo,
        m.Padrao,
        m.Capacidades?.Imagem ?? false,
        m.Capacidades?.Json ?? false,
        m.Capacidades?.Ferramentas ?? false,
        m.Capacidades?.Pensamento ?? false)
    {
        Audio = m.Capacidades?.Audio ?? false,
        IsOnline = m.Online,
        Provider = m.Provedor,
        Video = m.Capacidades?.Video ?? false,
        Choose = m.Capacidades?.Escolher ?? false,
        Learning = m.Capacidades?.Aprendizado ?? false,
        Architecture = m.Arquitetura,
        Repository = m.Repositorio,
        Precision = m.Precisao,
        Error = m.Erro,
        ContextMax = (int)m.ContextoMax,
        BytesRam = m.BytesRam,
        BytesVram = m.BytesVram,
        BytesDisk = m.BytesDisco,
        Progress = m.Progresso,
    };
}

/// <summary>Onde o modelo deve ficar depois de <see cref="MotorLlmClient.LoadModelAsync"/>.</summary>
public enum LlmResidency
{
    /// <summary>A residência configurada no motor para esse modelo.</summary>
    Default,

    /// <summary>Só no disco (tira da memória).</summary>
    Disk,

    /// <summary>Pesos na RAM (a GPU sobe no 1º pedido).</summary>
    Ram,

    /// <summary>Pesos na placa, aquecido: responde na hora.</summary>
    Vram,
}

/// <summary>Um passo da carga de um modelo.</summary>
/// <param name="Stage">Etapa: <c>lendo pesos</c> | <c>subindo para a placa</c> | <c>aquecendo</c> | <c>pronto</c>.</param>
/// <param name="Progress">Progresso de 0 a 1.</param>
/// <param name="Model">O modelo neste momento.</param>
public sealed record LlmLoadProgress(string Stage, float Progress, LlmModel Model);

/// <summary>Uma placa de vídeo vista pelo motor.</summary>
/// <param name="Index">Índice (o <c>N</c> de <c>gpu:N</c>).</param>
/// <param name="Name">Nome da placa.</param>
/// <param name="VramTotal">VRAM total, em bytes.</param>
/// <param name="VramFree">VRAM livre, em bytes.</param>
/// <param name="Architecture">Arquitetura (ex.: <c>sm_86</c>).</param>
public sealed record LlmGpu(int Index, string Name, ulong VramTotal, ulong VramFree, string Architecture)
{
    internal static LlmGpu From(Placa p) => new((int)p.Indice, p.Nome, p.VramTotal, p.VramLivre, p.Arquitetura);
}

/// <summary>Retrato do motor (rpc <c>Saude</c>).</summary>
/// <param name="MotorVersion">Versão do motor.</param>
/// <param name="ProtocolVersion">Versão do contrato <c>motorllm.v1</c> que o motor fala.</param>
/// <param name="Models">Os modelos que o motor conhece.</param>
/// <param name="Clients">Clientes conectados (canais abertos).</param>
/// <param name="Sessions">Sessões abertas.</param>
/// <param name="Queued">Pedidos na fila ou gerando.</param>
/// <param name="RamTotal">RAM total, em bytes.</param>
/// <param name="RamFree">RAM livre, em bytes.</param>
/// <param name="Gpus">As placas de vídeo.</param>
public sealed record LlmHealth(
    string MotorVersion,
    int ProtocolVersion,
    IReadOnlyList<LlmModel> Models,
    int Clients,
    int Sessions,
    int Queued,
    ulong RamTotal,
    ulong RamFree,
    IReadOnlyList<LlmGpu> Gpus)
{
    internal static LlmHealth From(EstadoMotor e) => new(
        e.VersaoMotor,
        (int)e.VersaoProtocolo,
        e.Modelos.Select(LlmModel.From).ToList(),
        (int)e.Clientes,
        (int)e.Sessoes,
        (int)e.NaFila,
        e.RamTotal,
        e.RamLivre,
        e.Placas.Select(LlmGpu.From).ToList());
}

/// <summary>Formato das amostras de áudio PCM.</summary>
public enum LlmSampleFormat
{
    /// <summary>float de 32 bits, little-endian.</summary>
    F32Le,

    /// <summary>inteiro de 16 bits com sinal, little-endian.</summary>
    S16Le,
}

/// <summary>
/// Um trecho de áudio para o modelo: arquivo WAV inteiro ou amostras PCM cruas (o motor reamostra).
/// </summary>
/// <remarks>
/// Nota: a API já está pronta, mas o motor ainda não processa áudio — hoje ele responde <c>SEM_SUPORTE_A_MIDIA</c>,
/// que chega como <see cref="LlmMediaNotSupportedException"/>.
/// </remarks>
public sealed class LlmAudio
{
    private readonly Audio _audio;

    private LlmAudio(Audio audio) => _audio = audio;

    /// <summary>Um arquivo WAV inteiro (cabeçalho incluído).</summary>
    public static LlmAudio FromWav(byte[] wav)
    {
        ArgumentNullException.ThrowIfNull(wav);
        return new(new Audio { Wav = Google.Protobuf.ByteString.CopyFrom(wav) });
    }

    /// <summary>Amostras PCM cruas, intercaladas por canal.</summary>
    /// <param name="data">As amostras.</param>
    /// <param name="sampleRate">Amostras por segundo (qualquer: o motor reamostra).</param>
    /// <param name="channels">Número de canais (intercalados).</param>
    /// <param name="format">Formato de cada amostra.</param>
    /// <remarks>Não copia: os bytes não podem mudar até a chamada que usa o áudio terminar.</remarks>
    public static LlmAudio FromPcm(ReadOnlyMemory<byte> data, int sampleRate, int channels, LlmSampleFormat format)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        return new(new Audio
        {
            Pcm = new Pcm
            {
                Taxa = (uint)sampleRate,
                Canais = (uint)channels,
                Formato = format == LlmSampleFormat.S16Le ? FormatoAmostra.S16Le : FormatoAmostra.F32Le,
                Dados = Google.Protobuf.UnsafeByteOperations.UnsafeWrap(data),
            },
        });
    }

    internal Parte ToPart() => new() { Audio = _audio };
}
