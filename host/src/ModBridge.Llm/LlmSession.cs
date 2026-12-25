using System.Runtime.CompilerServices;
using System.Threading.Channels;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Llm;

/// <summary>
/// Uma conversa que mora no motor: o histórico e o contexto já processado ficam lá, então cada pergunta
/// manda (e paga) só o que é novo. Pedidos da mesma sessão saem um de cada vez, na ordem.
/// </summary>
public sealed class LlmSession
{
    private readonly MotorLlmClient _cliente;
    private readonly SemaphoreSlim _vez = new(1, 1);
    private string _system;
    private LlmParams? _padrao;
    private LlmLiveOptions? _aoVivo;
    private string _modelo;
    private int _abertaNoCanal = -1;
    private string _ferramentasAbertas = "";
    private CancellationTokenSource? _emCurso;

    internal LlmSession(MotorLlmClient cliente, string nome, string system, LlmParams? padrao, LlmLiveOptions? aoVivo, string modelo)
    {
        _cliente = cliente;
        Name = nome;
        _system = system;
        _padrao = padrao;
        _aoVivo = aoVivo;
        _modelo = modelo;
    }

    /// <summary>O nome da sessão no motor (aparece na tela Conexões).</summary>
    public string Name { get; }

    /// <summary>O system da sessão (processado no motor ao abrir).</summary>
    public string System => _system;

    /// <summary>O modelo da sessão (<c>""</c> = o modelo padrão do motor).</summary>
    public string Model => _modelo;

    internal LlmLiveOptions? Live => _aoVivo;

    internal MotorLlmClient Client => _cliente;

    /// <summary>System, parâmetros, modelo ou ao vivo mudaram (outra versão do script): reabre no próximo pedido.</summary>
    /// <remarks>Com outro modelo, o motor começa uma sessão nova com o mesmo nome (o histórico é do modelo antigo).</remarks>
    internal void Atualizar(string system, LlmParams? padrao, LlmLiveOptions? aoVivo, string modelo)
    {
        if (system != _system || padrao != _padrao || modelo != _modelo || (aoVivo is not null && aoVivo != _aoVivo))
        {
            (_system, _padrao, _modelo) = (system, padrao, modelo);
            if (aoVivo is not null) _aoVivo = aoVivo;
            _abertaNoCanal = -1;
        }
    }

    /// <summary>Garante a sessão aberta neste canal (com o histórico, se o motor ainda a tem) e as ferramentas declaradas.</summary>
    internal async Task<Canal> AbrirAsync(LlmToolbox? ferramentas, CancellationToken ct)
    {
        var canal = await _cliente.CanalAsync(ct).ConfigureAwait(false);
        var assinatura = ferramentas?.Signature() ?? _ferramentasAbertas;
        if (_abertaNoCanal == canal.Geracao && assinatura == _ferramentasAbertas) return canal;
        var id = _cliente.NovoId("abrir");
        var pedido = new AbrirSessao
        {
            PedidoId = id,
            SessaoId = Name,
            Modelo = _modelo,
            System = _system,
            Reaproveitar = true,
            Parametros = Conversao.Parametros(_padrao),
        };
        if (ferramentas is not null) pedido.Ferramentas.AddRange(ferramentas.Declarations());
        if (_aoVivo is { } v)
        {
            pedido.AoVivo = new AoVivo
            {
                MaxQuadros = (uint)v.MaxFrames,
                TokensPorQuadro = (uint)v.TokensPerFrame,
                DescartarSeOcupado = v.DropWhenBusy,
                GerarACadaMs = (uint)(v.AutoAskEvery?.TotalMilliseconds ?? 0),
                Pergunta = v.AutoQuestion,
            };
        }
        await canal.PedirAsync(id, new DoCliente { AbrirSessao = pedido }, DoMotor.ConteudoOneofCase.SessaoAberta, ct).ConfigureAwait(false);
        (_abertaNoCanal, _ferramentasAbertas) = (canal.Geracao, assinatura);
        return canal;
    }

    /// <summary>Uma pergunta em streaming: cada pedaço do texto assim que sai; o último traz a resposta inteira.</summary>
    /// <param name="text">A mensagem do usuário.</param>
    /// <param name="parameters">Parâmetros deste pedido (sobrepõem os da sessão campo a campo).</param>
    /// <param name="images">Imagens que entram na conversa antes do texto.</param>
    /// <param name="audio">Áudios que entram na conversa antes do texto (hoje o motor responde <see cref="LlmMediaNotSupportedException"/>).</param>
    /// <param name="ct">Cancela a geração no motor.</param>
    public IAsyncEnumerable<LlmDelta> StreamAsync(string text, LlmParams? parameters = null, IReadOnlyList<LlmImage>? images = null, IReadOnlyList<LlmAudio>? audio = null, CancellationToken ct = default) =>
        GerarAsync(Conversao.Partes(text, images, audio), parameters, "", null, Substituir(parameters), ct);

    /// <summary>Uma pergunta; a resposta inteira (texto, raciocínio, métricas, ferramentas pedidas).</summary>
    /// <param name="text">A mensagem do usuário.</param>
    /// <param name="parameters">Parâmetros deste pedido (sobrepõem os da sessão campo a campo).</param>
    /// <param name="images">Imagens que entram na conversa antes do texto.</param>
    /// <param name="audio">Áudios que entram na conversa antes do texto (hoje o motor responde <see cref="LlmMediaNotSupportedException"/>).</param>
    /// <param name="ct">Cancela a geração no motor.</param>
    public Task<LlmReply> SendAsync(string text, LlmParams? parameters = null, IReadOnlyList<LlmImage>? images = null, IReadOnlyList<LlmAudio>? audio = null, CancellationToken ct = default) =>
        Final(StreamAsync(text, parameters, images, audio, ct));

    /// <summary>Uma pergunta; só o texto da resposta.</summary>
    public async Task<string> AskAsync(string text, LlmParams? parameters = null, CancellationToken ct = default) =>
        (await SendAsync(text, parameters, ct: ct).ConfigureAwait(false)).Text;

    /// <summary>Pergunta sobre uma imagem (ela fica na conversa: dá para perguntar mais sobre ela depois).</summary>
    public async Task<string> AskAboutImageAsync(LlmImage image, string question, LlmParams? parameters = null, CancellationToken ct = default) =>
        (await SendAsync(question, parameters, [image], ct: ct).ConfigureAwait(false)).Text;

    /// <summary>A resposta como <typeparamref name="T"/> (JSON válido no esquema do tipo, garantido pelo motor).</summary>
    public async Task<T> AskJsonAsync<T>(string text, LlmParams? parameters = null, CancellationToken ct = default)
    {
        var r = await Final(GerarAsync(Conversao.Partes(text, null, null), parameters, LlmJson.SchemaFor<T>(), null, Substituir(parameters), ct)).ConfigureAwait(false);
        return LlmJson.Parse<T>(r.Text);
    }

    /// <summary>
    /// Uma pergunta em que o modelo pode usar as <paramref name="tools"/>: cada chamada que ele pede é executada
    /// aqui e o resultado volta para ele, até a resposta final (ou <see cref="LlmOptions.MaxToolRounds"/>).
    /// </summary>
    /// <param name="text">A mensagem do usuário.</param>
    /// <param name="tools">As ferramentas (monte a caixa a cada chamada).</param>
    /// <param name="parameters">Parâmetros de cada rodada (sobrepõem os da sessão campo a campo).</param>
    /// <param name="images">Imagens que entram na conversa antes do texto.</param>
    /// <param name="ct">Cancela a geração no motor e a ferramenta em execução.</param>
    public async Task<LlmReply> AskWithToolsAsync(string text, LlmToolbox tools, LlmParams? parameters = null, IReadOnlyList<LlmImage>? images = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var r = await Final(GerarAsync(Conversao.Partes(text, images, null), parameters, "", tools, Substituir(parameters), ct)).ConfigureAwait(false);
        var usouFerramentas = false;
        for (var rodada = 0; r.FinishReason == "ferramenta" && rodada < _cliente.Options.MaxToolRounds; rodada++)
        {
            usouFerramentas = true;
            var resultados = new List<Parte>();
            foreach (var c in r.ToolCalls)
            {
                var conteudo = await tools.InvokeAsync(c, ct).ConfigureAwait(false);
                resultados.Add(new Parte { ResultadoFerramenta = new ResultadoFerramenta { ChamadaId = c.Id, Nome = c.Name, Conteudo = conteudo } });
            }
            if (tools.StopWhen?.Invoke() == true)
            {
                await AnexarAsync(resultados, tools, ct).ConfigureAwait(false);
                return r;
            }

            // as rodadas seguintes continuam a mesma resposta: não substituem nada
            r = await Final(GerarAsync(resultados, parameters, "", tools, false, ct)).ConfigureAwait(false);
        }

        // O modelo escreveu a chamada como texto, sem os marcadores (comum em modelos pequenos): executa a chamada em
        // vez de devolvê-la como resposta — senão o personagem "falaria" o código da ferramenta.
        if (r.FinishReason != "ferramenta" && r.ToolCalls.Count == 0 && tools.TryParseTextCall(r.Text, out var escrita))
        {
            await tools.InvokeAsync(escrita, ct).ConfigureAwait(false);
            return r with { Text = "", FinishReason = "ferramenta-texto", ToolCalls = [escrita] };
        }

        // A chamada veio no meio da fala ("mudar_modo(modo: coletar) Beleza, vamos coletar!"): executa as chamadas e a
        // fala é só o resto.
        // Só quando o modelo não usou ferramentas de verdade nesta resposta: depois delas, a fala final costuma citar o
        // resultado ("Certo! simulado: minerar {…}"), que não é chamada nova.
        if (!usouFerramentas && r.FinishReason != "ferramenta" && r.ToolCalls.Count == 0
            && tools.TryExtractTextCalls(r.Text, out var noMeio, out var fala))
        {
            foreach (var chamada in noMeio)
            {
                await tools.InvokeAsync(chamada, ct).ConfigureAwait(false);
            }

            return r with { Text = fala, FinishReason = "ferramenta-texto", ToolCalls = noMeio };
        }

        if (r.FinishReason != "ferramenta" && r.ToolCalls.Count == 0
            && (tools.IsBareToolName(r.Text) || tools.LooksLikeToolCall(r.Text)))
        {
            // só o nome de uma ferramenta que pede argumentos, ou nome{…} ilegível: não dá para executar, e também não
            // é fala (o personagem diria o código da ferramenta)
            return r with { Text = "", FinishReason = "ferramenta-incompleta", Unrecognized = r.Text };
        }

        return r;
    }

    /// <summary>Põe os resultados das ferramentas no histórico sem gerar (uma chamada sem resposta confundiria a próxima pergunta).</summary>
    private async Task AnexarAsync(List<Parte> resultados, LlmToolbox tools, CancellationToken ct)
    {
        var canal = await AbrirAsync(tools, ct).ConfigureAwait(false);
        var id = _cliente.NovoId("anexar");
        var pedido = new Adicionar { PedidoId = id, SessaoId = Name, Papel = "tool" };
        pedido.Partes.AddRange(resultados);
        await canal.PedirAsync(id, new DoCliente { Adicionar = pedido }, DoMotor.ConteudoOneofCase.Adicionado, ct).ConfigureAwait(false);
    }

    /// <summary>Esquece a conversa no motor (a próxima pergunta começa do zero, só com o system).</summary>
    public async Task CloseAsync(CancellationToken ct = default)
    {
        _cliente.Remover(Name);
        _abertaNoCanal = -1;
        try
        {
            var canal = await _cliente.CanalAsync(ct).ConfigureAwait(false);
            await canal.EnviarAsync(new DoCliente { FecharSessao = new FecharSessao { SessaoId = Name } }, ct).ConfigureAwait(false);
        }
        catch (LlmUnavailableException)
        {
            // sem motor, não há o que fechar
        }
    }

    /// <summary>
    /// Fecha a sessão no motor sem reconectar (sessão temporária, também depois de falha ou cancelamento): se o
    /// canal caiu, o motor já não tem dono para ela e a expira sozinho. Nunca lança.
    /// </summary>
    internal async Task EncerrarTemporariaAsync()
    {
        _abertaNoCanal = -1;
        if (_cliente.CanalVivo is not { } canal) return;
        using var prazo = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await canal.EnviarAsync(new DoCliente { FecharSessao = new FecharSessao { SessaoId = Name } }, prazo.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is LlmException or OperationCanceledException or ObjectDisposedException)
        {
            // o canal caiu no meio: nada a fazer
        }
    }

    private bool Substituir(LlmParams? parametros) => parametros?.Replace ?? _padrao?.Replace ?? false;

    private static async Task<LlmReply> Final(IAsyncEnumerable<LlmDelta> fluxo)
    {
        await foreach (var d in fluxo.ConfigureAwait(false))
        {
            if (d.Final is not null) return d.Final;
        }
        throw new LlmUnavailableException("O motor encerrou o pedido sem resposta.");
    }

    /// <summary>Cancela (aqui) a geração em curso desta sessão, para um pedido com <see cref="LlmParams.Replace"/>.</summary>
    private void CancelarEmCurso()
    {
        var atual = Volatile.Read(ref _emCurso);
        if (atual is null) return;
        try
        {
            atual.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // acabou de terminar
        }
    }

    private static LlmException Substituida(Exception? inner) =>
        new("A geração foi substituída por um pedido mais novo desta sessão.", CodigoErro.Cancelado, inner);

    private async IAsyncEnumerable<LlmDelta> GerarAsync(List<Parte> partes, LlmParams? parametros, string esquema, LlmToolbox? ferramentas, bool substituir, [EnumeratorCancellation] CancellationToken ct)
    {
        if (substituir) CancelarEmCurso();
        await _vez.WaitAsync(ct).ConfigureAwait(false);
        // cancelado pelo chamador (ct) ou por um pedido mais novo com Replace (CancelarEmCurso)
        var local = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Volatile.Write(ref _emCurso, local);
        try
        {
            // a sessão pode ter expirado no motor (ou ele reiniciou): reabre e tenta de novo, uma vez
            for (var tentativa = 0; ; tentativa++)
            {
                var canal = await AbrirAsync(ferramentas, ct).ConfigureAwait(false);
                var id = _cliente.NovoId("gerar");
                var leitor = canal.Registrar(id);
                var pedido = new Gerar
                {
                    PedidoId = id,
                    SessaoId = Name,
                    Parametros = Conversao.Parametros(parametros, esquema),
                    Prioridade = parametros?.Priority ?? _padrao?.Priority ?? 0,
                    Substituir = substituir,
                };
                pedido.Partes.AddRange(partes);
                var terminou = false;
                var enviado = false;
                var cancelou = 0;
                // cancelar a chamada (ou ser substituída) cancela a geração no motor — uma vez só
                void MandarCancelar()
                {
                    if (!terminou && Interlocked.Exchange(ref cancelou, 1) == 0)
                    {
                        _ = canal.EnviarAsync(new DoCliente { Cancelar = new Cancelar { PedidoId = id } }, CancellationToken.None);
                    }
                }
                await using var reg = local.Token.Register(MandarCancelar).ConfigureAwait(false);
                var expirou = false;
                try
                {
                    // substituída antes mesmo de sair: nem manda
                    if (local.IsCancellationRequested && !ct.IsCancellationRequested) throw Substituida(null);
                    await canal.EnviarAsync(new DoCliente { Gerar = pedido }, ct).ConfigureAwait(false);
                    enviado = true;
                    while (true)
                    {
                        DoMotor m;
                        try
                        {
                            m = await leitor.ReadAsync(local.Token).ConfigureAwait(false);
                        }
                        catch (ChannelClosedException e) when (e.InnerException is LlmException l)
                        {
                            throw l;
                        }
                        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
                        {
                            throw Substituida(e);
                        }
                        if (m.ConteudoCase == DoMotor.ConteudoOneofCase.Delta)
                        {
                            yield return new LlmDelta(m.Delta.Texto, m.Delta.Pensamento);
                        }
                        else if (m.ConteudoCase == DoMotor.ConteudoOneofCase.Fim)
                        {
                            terminou = true;
                            yield return new LlmDelta("", false, LlmReply.From(m.Fim));
                            yield break;
                        }
                        else if (m.ConteudoCase == DoMotor.ConteudoOneofCase.Erro)
                        {
                            terminou = true;
                            if (m.Erro.Codigo == CodigoErro.SessaoInexistente && tentativa == 0)
                            {
                                _abertaNoCanal = -1;
                                expirou = true;
                                break;
                            }
                            throw LlmException.From(m.Erro);
                        }
                    }
                }
                finally
                {
                    // A leitura cancelada pode acordar este iterador DENTRO do Cancel (os callbacks rodam do último para o
                    // primeiro): ele sai e descarta o registro acima antes de o callback rodar — e o motor nunca saberia.
                    // Por isso o Cancelar sai daqui também (uma vez só), se o pedido saiu e não terminou.
                    if (enviado && local.IsCancellationRequested) MandarCancelar();
                    canal.Esquecer(id);
                }
                if (!expirou) yield break;
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _emCurso, null, local);
            local.Dispose();
            _vez.Release();
        }
    }
}
