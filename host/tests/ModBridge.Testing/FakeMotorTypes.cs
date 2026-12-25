namespace ModBridge.Testing;

/// <summary>Opções de <see cref="FakeMotor.StartAsync"/>.</summary>
public sealed class FakeMotorOptions
{
    /// <summary>Nome do pipe; nulo = <c>mb-fake-motor-&lt;guid&gt;</c> (único por instância).</summary>
    public string? PipeName { get; set; }

    /// <summary>Os modelos iniciais; nulo = <see cref="FakeMotor.DefaultModels"/>.</summary>
    public IReadOnlyList<FakeModel>? Models { get; set; }

    /// <summary>Quem responde cada geração; nulo = <see cref="FakeMotor.DefaultResponder"/>.</summary>
    public Func<FakeGenerateRequest, FakeReply>? Responder { get; set; }

    /// <summary>Atraso antes do 1º token (testes de cancelamento e timeout).</summary>
    public TimeSpan ReplyDelay { get; set; }

    /// <summary>Atraso entre os passos da carga (rpc <c>Carregar</c>).</summary>
    public TimeSpan LoadStepDelay { get; set; } = TimeSpan.FromMilliseconds(20);

    /// <summary>A versão que o motor falso informa (<c>BemVindo</c> e <c>Saude</c>).</summary>
    public string MotorVersion { get; set; } = "fake-1.0";
}

/// <summary>Um modelo do <see cref="FakeMotor"/>.</summary>
/// <param name="Name">Nome do modelo.</param>
/// <param name="Image">Aceita imagem (e quadros/sessão ao vivo).</param>
/// <param name="Json">Aceita JSON Schema (só informado; o motor falso não valida o esquema).</param>
/// <param name="Tools">Aceita ferramentas (só informado; o motor falso não recusa ferramentas).</param>
/// <param name="Audio">Aceita áudio.</param>
/// <param name="State">
/// Situação com o nome do enum <c>Situacao</c>: <c>NaVram</c>, <c>NaRam</c>, <c>NoDisco</c>, <c>Carregando</c>,
/// <c>Ausente</c> (pedido → <c>MODELO_INEXISTENTE</c>) ou <c>Erro</c> (pedido → <c>MODELO_INDISPONIVEL</c>).
/// </param>
/// <param name="Device"><c>cpu</c> | <c>gpu:0</c> | <c>gpu:1</c>.</param>
/// <param name="IsDefault">É o modelo padrão (pedido sem modelo usa este; sem nenhum marcado, o primeiro da lista).</param>
public sealed record FakeModel(
    string Name,
    bool Image = true,
    bool Json = true,
    bool Tools = true,
    bool Audio = false,
    string State = "NaVram",
    string Device = "gpu:0",
    bool IsDefault = false)
{
    /// <summary>Aceita o <c>Escolher</c> do nível 2 (capacidade <c>escolher</c>, proposta v2). Padrão: não.</summary>
    public bool Choose { get; init; }

    /// <summary>Tem o aprendizado por tarefa (capacidade <c>aprendizado</c>: Resultado e rpcs Tarefas…). Padrão: não.</summary>
    public bool Learning { get; init; }
}

/// <summary>Uma geração que chegou ao <see cref="FakeMotor"/> (só as aceitas: pedidos recusados com erro não entram).</summary>
/// <param name="RequestId">O <c>pedido_id</c> (no canal, o do cliente; na avulsa, gerado pelo motor falso: <c>p-N</c>).</param>
/// <param name="Kind"><c>session</c> (Gerar numa sessão) ou <c>oneshot</c> (rpc Gerar, ou Gerar sem sessão no canal).</param>
/// <param name="SessionId">A sessão (vazio na avulsa).</param>
/// <param name="Model">O modelo efetivo (pedido sem modelo = o modelo padrão do motor falso).</param>
/// <param name="System">O system (o da sessão ou o da pergunta avulsa).</param>
/// <param name="Texts">Os textos das partes deste pedido (na sessão, só a mensagem nova — o histórico não entra).</param>
/// <param name="ImageCount">Imagens (e quadros) deste pedido.</param>
/// <param name="AudioCount">Áudios deste pedido.</param>
/// <param name="JsonSchema">O JSON Schema efetivo (o do pedido; vazio = o padrão da sessão; vazio = texto livre).</param>
/// <param name="ToolNames">As ferramentas declaradas (as da sessão, ou as do <c>PedidoGerar</c>).</param>
/// <param name="Priority">A prioridade (<c>Gerar.prioridade</c>).</param>
/// <param name="Replace">O pedido substitui a geração em curso da sessão (<c>Gerar.substituir</c>).</param>
/// <param name="ToolResults">Os resultados de ferramenta que voltaram neste pedido (nome, conteúdo).</param>
public sealed record FakeGenerateRequest(
    string RequestId,
    string Kind,
    string SessionId,
    string Model,
    string System,
    IReadOnlyList<string> Texts,
    int ImageCount,
    int AudioCount,
    string JsonSchema,
    IReadOnlyList<string> ToolNames,
    int Priority,
    bool Replace,
    IReadOnlyList<(string Name, string Content)> ToolResults)
{
    /// <summary>O teto de tokens efetivo (o do pedido, senão o padrão da sessão); nulo = não informado.</summary>
    public int? MaxTokens { get; init; }

    /// <summary>A temperatura efetiva (o do pedido, senão o padrão da sessão); nulo = não informada.</summary>
    public float? Temperature { get; init; }

    /// <summary>O raciocínio pedido (o do pedido, senão o padrão da sessão); nulo = não informado.</summary>
    public bool? Think { get; init; }

    /// <summary>Todos os textos juntos por <c>"\n"</c> (atalho para asserções).</summary>
    public string Text => string.Join("\n", Texts);
}

/// <summary>A resposta que o <see cref="FakeMotor.Responder"/> devolve.</summary>
/// <param name="Text">O texto (vai em alguns <c>Delta</c> e inteiro no <c>Fim</c>).</param>
/// <param name="ToolCalls">
/// Ferramentas que o "modelo" pede: cada uma sai como <c>ChamadaFerramenta</c> (id <c>&lt;pedido&gt;-N</c>) e o
/// <c>Fim</c> vem com motivo <c>ferramenta</c>. Vazio/nulo = resposta final (motivo <c>fim</c>).
/// </param>
/// <param name="Thinking">O raciocínio (sai em <c>Delta</c> com <c>pensamento</c> antes do texto).</param>
public sealed record FakeReply(string Text, IReadOnlyList<(string Name, string ArgumentsJson)>? ToolCalls = null, string Thinking = "");
