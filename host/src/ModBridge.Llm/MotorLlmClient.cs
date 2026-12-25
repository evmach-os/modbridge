using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Threading.Channels;
using Grpc.Core;
using Grpc.Net.Client;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Llm;

/// <summary>
/// Cliente do motor-llm (o app <c>EvMachMotorLLM.exe</c>, que roda na bandeja). Uma conexão por processo
/// (<see cref="Shared"/>), que sobrevive à recarga dos scripts. Endereço: o explícito, senão
/// <c>MOTORLLM_ENDERECO</c>, senão o pipe <c>motor-llm</c> e, se ele não responder, o TCP 127.0.0.1:47950.
/// </summary>
/// <remarks>
/// O motor é opcional: sem ele, os métodos lançam <see cref="LlmUnavailableException"/> rápido (em ~2 s no
/// pior caso) e <see cref="CheckAsync"/> devolve <c>false</c>. Nada aqui guarda delegate nem objeto de script
/// (a exceção é <see cref="ModelChanged"/>, que scripts não assinam).
/// </remarks>
public sealed partial class MotorLlmClient : IAsyncDisposable
{
    private static readonly Lazy<MotorLlmClient> Compartilhado = new(() => new MotorLlmClient(LlmAddress.FromEnvironment(), new LlmOptions()));

    private readonly LlmAddress? _explicito;
    private readonly LlmOptions _opcoes;
    private readonly SemaphoreSlim _conectando = new(1, 1);
    private readonly ConcurrentDictionary<string, LlmSession> _sessoes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Channel<LlmReply>> _automaticas = new(StringComparer.Ordinal);
    private readonly object _eventos = new();
    private EventHandler<LlmModel>? _modeloMudou;
    private GrpcChannel? _canalGrpc;
    private Motor.MotorClient? _grpc;
    private LlmAddress? _endereco;
    private Canal? _canal;
    private int _geracao;
    private long _proximoId;
    private DateTime _conferidoEm = DateTime.MinValue;
    private bool _disponivel;
    private int _abrindoCanalDeEventos;
    private int _descartado;

    private MotorLlmClient(LlmAddress? endereco, LlmOptions opcoes)
    {
        _explicito = endereco;
        _opcoes = opcoes.Clone();
    }

    /// <summary>A conexão do processo (criada no primeiro uso; nunca fechada).</summary>
    public static MotorLlmClient Shared => Compartilhado.Value;

    /// <summary>Um cliente próprio (testes, outro endereço). Feche com <see cref="DisposeAsync"/>.</summary>
    public static MotorLlmClient Create(LlmAddress? address = null, LlmOptions? options = null) => new(address, options ?? new LlmOptions());

    /// <summary>Onde está conectado (ou <c>null</c> antes da 1ª conexão).</summary>
    public LlmAddress? Address => _endereco;

    /// <summary>O último resultado de <see cref="CheckAsync"/> (sem ir ao motor).</summary>
    public bool IsAvailable => _disponivel;

    /// <summary>
    /// Um modelo mudou de situação (carregando, pronto, descarregado, erro) ou de progresso de carga — empurrado pelo
    /// motor no canal (<c>EstadoModelo</c>). Para o Studio e o runtime: scripts <b>não</b> assinam (o delegate
    /// seguraria a versão antiga do script na recarga a quente).
    /// </summary>
    /// <remarks>
    /// Só chega com o canal aberto: assinar abre o canal em segundo plano (se o motor estiver no ar), e
    /// <see cref="CheckAsync"/>/<see cref="GetHealthAsync"/> o reabrem se ele caiu. Roda na tarefa de leitura do
    /// canal: não bloqueie; exceções de quem assina são ignoradas.
    /// </remarks>
    public event EventHandler<LlmModel>? ModelChanged
    {
        add
        {
            lock (_eventos) _modeloMudou += value;
            ManterCanalDeEventos();
        }
        remove
        {
            lock (_eventos) _modeloMudou -= value;
        }
    }

    // ─── conexão ───────────────────────────────────────────────────────────────────────────────

    /// <summary>O motor está no ar? Resultado guardado por alguns segundos (barato de chamar a cada evento).</summary>
    public async Task<bool> CheckAsync(CancellationToken ct = default)
    {
        if (DateTime.UtcNow - _conferidoEm < _opcoes.AvailabilityCacheFor) return _disponivel;
        try
        {
            var grpc = await ConectarAsync(ct).ConfigureAwait(false);
            await grpc.SaudeAsync(new Vazio(), deadline: DateTime.UtcNow.Add(_opcoes.ConnectTimeout), cancellationToken: ct).ConfigureAwait(false);
            _disponivel = true;
        }
        catch (Exception e) when (e is LlmUnavailableException or RpcException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            _disponivel = false;
            Esquecer();
        }
        _conferidoEm = DateTime.UtcNow;
        if (_disponivel) ManterCanalDeEventos();
        return _disponivel;
    }

    /// <summary>Os modelos que o motor conhece (situação, dispositivo, o que aceitam).</summary>
    public async Task<IReadOnlyList<LlmModel>> ListModelsAsync(CancellationToken ct = default)
    {
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            var r = await grpc.ModelosAsync(new Vazio(), cancellationToken: ct).ConfigureAwait(false);
            return r.Modelos.Select(LlmModel.From).ToList();
        }
        catch (RpcException e)
        {
            throw Traduzir(e);
        }
    }

    /// <summary>
    /// Retrato do motor (rpc <c>Saude</c>): versão, modelos, clientes, sessões, fila, memória e placas. Com o motor
    /// fechado lança <see cref="LlmUnavailableException"/> rápido (pipe ausente). Atualiza <see cref="IsAvailable"/>.
    /// </summary>
    public async Task<LlmHealth> GetHealthAsync(CancellationToken ct = default)
    {
        try
        {
            var grpc = await ConectarAsync(ct).ConfigureAwait(false);
            var r = await grpc.SaudeAsync(new Vazio(), deadline: DateTime.UtcNow.Add(_opcoes.ConnectTimeout + TimeSpan.FromSeconds(3)), cancellationToken: ct)
                .ConfigureAwait(false);
            (_disponivel, _conferidoEm) = (true, DateTime.UtcNow);
            ManterCanalDeEventos();
            return LlmHealth.From(r);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.DeadlineExceeded)
        {
            Esquecer();
            (_disponivel, _conferidoEm) = (false, DateTime.UtcNow);
            throw new LlmUnavailableException("O motor-llm não respondeu a tempo.", e);
        }
        catch (RpcException e)
        {
            var erro = Traduzir(e);
            if (erro is LlmUnavailableException) _conferidoEm = DateTime.UtcNow;
            throw erro;
        }
        catch (LlmUnavailableException)
        {
            (_disponivel, _conferidoEm) = (false, DateTime.UtcNow);
            throw;
        }
    }

    /// <summary>
    /// Carrega (ou move) um modelo (rpc <c>Carregar</c>) e espera até ele ficar pronto. O progresso vem em
    /// <paramref name="progress"/> (etapas: lendo pesos, subindo para a placa, aquecendo, pronto).
    /// </summary>
    /// <param name="model">Nome do modelo (<c>""</c> = o padrão do motor).</param>
    /// <param name="device"><c>cpu</c> | <c>gpu:0</c> | <c>gpu:1</c>; nulo = o configurado no motor.</param>
    /// <param name="residency">Onde os pesos ficam.</param>
    /// <param name="progress">Recebe cada passo da carga.</param>
    /// <param name="ct">Para de esperar (o motor pode continuar a carga).</param>
    /// <returns>O modelo no fim da carga.</returns>
    /// <exception cref="LlmException">Modelo inexistente (<c>ModeloInexistente</c>), sem memória/indisponível (<c>ModeloIndisponivel</c>), dispositivo inválido (<c>PedidoInvalido</c>).</exception>
    public async Task<LlmModel> LoadModelAsync(string model, string? device = null, LlmResidency residency = LlmResidency.Default,
        IProgress<LlmLoadProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        var pedido = new PedidoCarregar
        {
            Modelo = model,
            Dispositivo = device ?? "",
            Residencia = residency switch
            {
                LlmResidency.Disk => Residencia.Disco,
                LlmResidency.Ram => Residencia.Ram,
                LlmResidency.Vram => Residencia.Vram,
                _ => Residencia.Padrao,
            },
        };
        LlmModel? ultimo = null;
        try
        {
            using var call = grpc.Carregar(pedido, cancellationToken: ct);
            while (await call.ResponseStream.MoveNext(ct).ConfigureAwait(false))
            {
                var p = call.ResponseStream.Current;
                if (p.Modelo is not null) ultimo = LlmModel.From(p.Modelo);
                if (ultimo is not null) progress?.Report(new LlmLoadProgress(p.Etapa, p.Progresso, ultimo));
            }
        }
        catch (RpcException e)
        {
            throw Traduzir(e);
        }
        return ultimo ?? throw new LlmException($"O motor não informou o estado de \"{model}\" depois da carga.");
    }

    /// <summary>Tira um modelo da memória (rpc <c>Descarregar</c>); as sessões dele são fechadas no motor.</summary>
    /// <exception cref="LlmException">O modelo não está carregado (<c>ModeloInexistente</c>).</exception>
    public async Task UnloadModelAsync(string model, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            await grpc.DescarregarAsync(new PedidoDescarregar { Modelo = model }, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (RpcException e)
        {
            throw Traduzir(e);
        }
    }

    private async Task<Motor.MotorClient> ConectarAsync(CancellationToken ct)
    {
        if (_grpc is not null) return _grpc;
        await _conectando.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_grpc is not null) return _grpc;
            var candidatos = _explicito is not null ? [_explicito] : new[] { LlmAddress.DefaultPipe, LlmAddress.DefaultTcp };
            foreach (var endereco in candidatos)
            {
                // pipe que não existe: nem tenta (esperaria o prazo inteiro por ele)
                if (endereco.IsPipe && !PipeExiste(endereco.PipeName!)) continue;
                // TCP como recuo do pipe: um motor ouvindo em localhost aceita em < 1 ms; porta fechada no Windows
                // leva ~2 s (repetições do SYN) — prazo curto para não atrasar o script quando o motor está fechado
                var prazo = _explicito is null && !endereco.IsPipe ? TimeSpan.FromMilliseconds(Math.Min(500, _opcoes.ConnectTimeout.TotalMilliseconds)) : _opcoes.ConnectTimeout;
                var canal = CriarCanal(endereco, prazo);
                var grpc = new Motor.MotorClient(canal);
                try
                {
                    await grpc.SaudeAsync(new Vazio(), deadline: DateTime.UtcNow.Add(prazo), cancellationToken: ct).ConfigureAwait(false);
                    (_canalGrpc, _grpc, _endereco) = (canal, grpc, endereco);
                    return grpc;
                }
                catch (Exception e) when (e is RpcException || (e is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    // não respondeu no prazo (pipe inexistente, porta fechada): o próximo candidato
                    canal.Dispose();
                }
            }
            throw new LlmUnavailableException(
                $"O motor-llm não respondeu em {string.Join(" nem em ", candidatos.Select(c => c.ToString()))}. Abra o EvMachMotorLLM.exe (ele fica na bandeja).");
        }
        finally
        {
            _conectando.Release();
        }
    }

    /// <summary>O pipe existe? (lista <c>\\.\pipe\</c>, sem conectar — conectar e soltar incomodaria o servidor)</summary>
    private static bool PipeExiste(string nome)
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            return Directory.EnumerateFiles(@"\\.\pipe\", nome).Any();
        }
        catch (IOException)
        {
            return true; // na dúvida, tenta conectar
        }
    }

    /// <summary>O mesmo canal HTTP/2 do <c>ModBridgeClient</c>: pipe pelo <c>ConnectCallback</c>, sem atraso.</summary>
    private static GrpcChannel CriarCanal(LlmAddress endereco, TimeSpan prazo)
    {
        var handler = new SocketsHttpHandler
        {
            EnableMultipleHttp2Connections = true,
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            KeepAlivePingDelay = TimeSpan.FromSeconds(60),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
            ConnectTimeout = prazo,
        };
        if (endereco.IsPipe)
        {
            var nome = endereco.PipeName!;
            var espera = (int)prazo.TotalMilliseconds;
            handler.ConnectCallback = async (_, token) =>
            {
                var pipe = new NamedPipeClientStream(".", nome, PipeDirection.InOut, PipeOptions.WriteThrough | PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
                try
                {
                    await pipe.ConnectAsync(espera, token).ConfigureAwait(false);
                    return pipe;
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            };
        }
        return GrpcChannel.ForAddress(endereco.HttpUri, new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = true,
            ThrowOperationCanceledOnCancellation = true,
            MaxReceiveMessageSize = 16 << 20,
        });
    }

    /// <summary>A conexão falhou: a próxima chamada procura o motor de novo.</summary>
    private void Esquecer()
    {
        var (canal, grpc) = (_canal, _canalGrpc);
        (_canal, _grpc, _canalGrpc) = (null, null, null);
        _ = canal?.DisposeAsync().AsTask();
        grpc?.Dispose();
    }

    /// <summary>
    /// Um erro de chamada gRPC (rpcs <c>Gerar</c>, <c>Modelos</c>, <c>Carregar</c>, <c>Descarregar</c>, <c>Saude</c>)
    /// vira exceção do cliente. O motor responde os erros do pedido como status (<c>Unimplemented</c> = sem suporte a
    /// mídia, <c>NotFound</c> = modelo inexistente, <c>Unavailable</c> = modelo indisponível/sem memória…); falha de
    /// transporte (status criado aqui, com <c>DebugException</c>) é a conexão que caiu. Com o trailer <c>motivo</c>
    /// (protocolo v3, modelos online), o erro é do pedido/provedor: <see cref="LlmException.Reason"/> diz qual.
    /// </summary>
    internal LlmException Traduzir(RpcException e)
    {
        var doMotor = e.Status.DebugException is null;

        // v3 (modelos online): o motor manda o motivo legível no trailer "motivo". Sem aceite = FAILED_PRECONDITION +
        // consentimento_online; falha do provedor (chave, cota, limite, fora do ar…) vem com PERMISSION_DENIED,
        // RESOURCE_EXHAUSTED, DEADLINE_EXCEEDED ou ABORTED + motivo — não é "o motor caiu" (adaptação do modbridge:
        // o Traduzir daqui trata ABORTED como queda de conexão).
        var motivo = doMotor ? e.Trailers.GetValue("motivo") ?? "" : "";
        if (motivo == "consentimento_online")
        {
            return new LlmOnlineConsentRequiredException(e.Status.Detail, e);
        }

        if (motivo.Length > 0)
        {
            var code = e.StatusCode switch
            {
                StatusCode.NotFound => CodigoErro.ModeloInexistente,
                StatusCode.OutOfRange => CodigoErro.ContextoExcedido,
                StatusCode.InvalidArgument => CodigoErro.PedidoInvalido,
                _ => CodigoErro.ProvedorOnline,
            };
            return new LlmException(e.Status.Detail, code, e, motivo);
        }

        switch (e.StatusCode)
        {
            case StatusCode.Unimplemented:
                return new LlmMediaNotSupportedException(e.Status.Detail);
            case StatusCode.NotFound:
                return new LlmException(e.Status.Detail, CodigoErro.ModeloInexistente, e);
            case StatusCode.InvalidArgument:
                return new LlmException(e.Status.Detail, CodigoErro.PedidoInvalido, e);
            case StatusCode.OutOfRange:
                return new LlmException(e.Status.Detail, CodigoErro.ContextoExcedido, e);
            case StatusCode.Unavailable when doMotor:
                // o motor está no ar e disse que o modelo não pode atender (sem memória, não carregou)
                return new LlmException(e.Status.Detail, CodigoErro.ModeloIndisponivel, e);
            case StatusCode.Cancelled when doMotor:
                return new LlmException(e.Status.Detail, CodigoErro.Cancelado, e);
            case StatusCode.Unavailable or StatusCode.Internal or StatusCode.Unknown or StatusCode.Aborted or StatusCode.Cancelled:
                Esquecer();
                _disponivel = false;
                return new LlmUnavailableException("A conexão com o motor-llm caiu (o app foi fechado?).", e);
            default:
                return new LlmException(e.Status.Detail, CodigoErro.Desconhecido, e);
        }
    }

    /// <summary>O canal contínuo (aberto no 1º uso de sessão; reaberto se caiu).</summary>
    internal async Task<Canal> CanalAsync(CancellationToken ct)
    {
        if (_canal is { Vivo: true } c) return c;
        // o canal caiu: o motor pode ter sido fechado ou reiniciado — refaz a conexão inteira
        if (_canal is not null) Esquecer();
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        await _conectando.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_canal is { Vivo: true } c2) return c2;
            if (_canal is not null) await _canal.DisposeAsync().ConfigureAwait(false);
            _canal = await Canal.AbrirAsync(grpc, _opcoes, Interlocked.Increment(ref _geracao), Automatica, ModeloEmpurrado, ct).ConfigureAwait(false);
            _disponivel = true;
            return _canal;
        }
        catch (RpcException e)
        {
            throw Traduzir(e);
        }
        catch (LlmUnavailableException)
        {
            Esquecer();
            throw;
        }
        finally
        {
            _conectando.Release();
        }
    }

    /// <summary>O canal, se estiver aberto agora (sem reconectar).</summary>
    internal Canal? CanalVivo => _canal is { Vivo: true } c ? c : null;

    internal string NovoId(string prefixo) => $"{prefixo}-{Interlocked.Increment(ref _proximoId)}";

    internal LlmOptions Options => _opcoes;

    /// <summary>O modelo efetivo de um pedido: o pedido; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</summary>
    private string ResolverModelo(string? modelo) => string.IsNullOrEmpty(modelo) ? _opcoes.Model : modelo;

    private void Automatica(Fim fim)
    {
        if (_automaticas.TryGetValue(fim.SessaoId, out var ch)) ch.Writer.TryWrite(LlmReply.From(fim));
    }

    internal ChannelReader<LlmReply> Automaticas(string sessao) =>
        _automaticas.GetOrAdd(sessao, _ => Channel.CreateBounded<LlmReply>(new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropOldest })).Reader;

    /// <summary><c>EstadoModelo</c> chegou pelo canal: avisa quem assinou <see cref="ModelChanged"/>.</summary>
    private void ModeloEmpurrado(Modelo m)
    {
        var assinantes = Volatile.Read(ref _modeloMudou);
        if (assinantes is null) return;
        var modelo = LlmModel.From(m);
        foreach (var d in assinantes.GetInvocationList())
        {
            try
            {
                ((EventHandler<LlmModel>)d)(this, modelo);
            }
            catch (Exception)
            {
                // quem assina não derruba o canal
            }
        }
    }

    /// <summary>Com alguém em <see cref="ModelChanged"/> e o canal fechado, abre o canal em segundo plano (nunca lança).</summary>
    private void ManterCanalDeEventos()
    {
        if (Volatile.Read(ref _descartado) == 1 || Volatile.Read(ref _modeloMudou) is null || _canal is { Vivo: true }) return;
        if (Interlocked.Exchange(ref _abrindoCanalDeEventos, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await CanalAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // motor fechado: tenta de novo na próxima assinatura ou consulta (CheckAsync/GetHealthAsync)
            }
            finally
            {
                Volatile.Write(ref _abrindoCanalDeEventos, 0);
            }
        });
    }

    // ─── sessões ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A sessão <paramref name="name"/>: o motor guarda a conversa e o contexto já processado, então cada
    /// pergunta paga só o que é novo. O nome é fixo — a mesma sessão continua depois de uma recarga do script.
    /// Mudar o <paramref name="system"/> (ou o modelo) vale a partir do próximo pedido.
    /// </summary>
    /// <param name="name">Nome fixo da sessão no motor.</param>
    /// <param name="system">O system da conversa.</param>
    /// <param name="defaults">Parâmetros padrão da sessão (cada pedido sobrepõe campo a campo).</param>
    /// <param name="model">Modelo da sessão; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor). Outro modelo recomeça a conversa.</param>
    public LlmSession Session(string name, string system = "", LlmParams? defaults = null, string? model = null)
    {
        var modelo = ResolverModelo(model);
        var s = _sessoes.GetOrAdd(name, n => new LlmSession(this, n, system, defaults, null, modelo));
        s.Atualizar(system, defaults, null, modelo);
        return s;
    }

    /// <summary>Sessão ao vivo: empurre quadros (BGRA da captura) e pergunte sobre o que está na tela.</summary>
    /// <param name="name">Nome fixo da sessão no motor.</param>
    /// <param name="options">Janela de quadros, detalhe e pergunta automática.</param>
    /// <param name="system">O system da conversa.</param>
    /// <param name="defaults">Parâmetros padrão da sessão.</param>
    /// <param name="model">Modelo da sessão; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    public LlmLiveSession Live(string name, LlmLiveOptions options, string system = "", LlmParams? defaults = null, string? model = null)
    {
        var modelo = ResolverModelo(model);
        var s = _sessoes.GetOrAdd(name, n => new LlmSession(this, n, system, defaults, options, modelo));
        s.Atualizar(system, defaults, options, modelo);
        return new LlmLiveSession(s);
    }

    internal void Remover(string nome) => _sessoes.TryRemove(nome, out _);

    // ─── pergunta avulsa (sem sessão) ─────────────────────────────────────────────────────────

    /// <summary>Pergunta avulsa em streaming: cada pedaço do texto assim que sai; o último traz a resposta inteira.</summary>
    /// <param name="question">A pergunta.</param>
    /// <param name="system">O system.</param>
    /// <param name="parameters">Parâmetros de geração (<see cref="LlmParams.Priority"/> vale; <see cref="LlmParams.Replace"/> não).</param>
    /// <param name="images">Imagens antes do texto.</param>
    /// <param name="jsonSchema">JSON Schema da resposta (vazio = <see cref="LlmParams.JsonSchema"/>, ou texto livre).</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    /// <param name="audio">Áudios antes do texto (hoje o motor responde <see cref="LlmMediaNotSupportedException"/>).</param>
    /// <param name="ct">Cancela a geração no motor.</param>
    public async IAsyncEnumerable<LlmDelta> StreamAsync(
        string question,
        string system = "",
        LlmParams? parameters = null,
        IReadOnlyList<LlmImage>? images = null,
        string jsonSchema = "",
        string? model = null,
        IReadOnlyList<LlmAudio>? audio = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        var msg = new Mensagem { Papel = "user" };
        msg.Partes.AddRange(Conversao.Partes(question, images, audio));
        var pedido = new PedidoGerar
        {
            Modelo = ResolverModelo(model),
            System = system ?? "",
            Parametros = Conversao.Parametros(parameters, jsonSchema),
            Prioridade = parameters?.Priority ?? 0,
        };
        pedido.Mensagens.Add(msg);
        using var call = grpc.Gerar(pedido, cancellationToken: ct);
        var fluxo = call.ResponseStream;
        while (true)
        {
            bool tem;
            try
            {
                tem = await fluxo.MoveNext(ct).ConfigureAwait(false);
            }
            catch (RpcException e)
            {
                throw Traduzir(e);
            }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
            {
                // O motor fechou (ou caiu) no meio da resposta: o HTTP/2 aborta o fluxo e o Grpc.Net.Client entrega um
                // cancelamento que ninguém pediu. Para quem chama, isso é "motor indisponível", não um cancelamento.
                Esquecer();
                _disponivel = false;
                throw new LlmUnavailableException("O motor-llm fechou a conexão no meio da resposta.", e);
            }
            if (!tem) yield break;
            var ev = fluxo.Current;
            switch (ev.TipoCase)
            {
                case EventoGeracao.TipoOneofCase.Delta:
                    yield return new LlmDelta(ev.Delta.Texto, ev.Delta.Pensamento);
                    break;
                case EventoGeracao.TipoOneofCase.Fim:
                    yield return new LlmDelta("", false, LlmReply.From(ev.Fim));
                    yield break;
                case EventoGeracao.TipoOneofCase.Erro:
                    throw LlmException.From(ev.Erro);
            }
        }
    }

    /// <summary>Pergunta avulsa: a resposta inteira.</summary>
    /// <param name="question">A pergunta.</param>
    /// <param name="system">O system.</param>
    /// <param name="parameters">Parâmetros de geração.</param>
    /// <param name="images">Imagens antes do texto.</param>
    /// <param name="jsonSchema">JSON Schema da resposta (vazio = <see cref="LlmParams.JsonSchema"/>, ou texto livre).</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    /// <param name="audio">Áudios antes do texto (hoje o motor responde <see cref="LlmMediaNotSupportedException"/>).</param>
    /// <param name="ct">Cancela a geração no motor.</param>
    public async Task<LlmReply> SendAsync(string question, string system = "", LlmParams? parameters = null, IReadOnlyList<LlmImage>? images = null,
        string jsonSchema = "", string? model = null, IReadOnlyList<LlmAudio>? audio = null, CancellationToken ct = default)
    {
        await foreach (var d in StreamAsync(question, system, parameters, images, jsonSchema, model, audio, ct).ConfigureAwait(false))
        {
            if (d.Final is not null) return d.Final;
        }
        throw new LlmUnavailableException("O motor encerrou o pedido sem resposta.");
    }

    /// <summary>Pergunta avulsa: só o texto da resposta.</summary>
    public async Task<string> AskAsync(string question, string system = "", LlmParams? parameters = null, string? model = null, CancellationToken ct = default) =>
        (await SendAsync(question, system, parameters, model: model, ct: ct).ConfigureAwait(false)).Text;

    /// <summary>A resposta como <typeparamref name="T"/>: o modelo só consegue escrever JSON válido no esquema do tipo.</summary>
    public async Task<T> AskJsonAsync<T>(string question, string system = "", LlmParams? parameters = null, string? model = null, CancellationToken ct = default) =>
        LlmJson.Parse<T>((await SendAsync(question, system, parameters, jsonSchema: LlmJson.SchemaFor<T>(), model: model, ct: ct).ConfigureAwait(false)).Text);

    /// <summary>Pergunta sobre uma imagem (um quadro da tela, um print).</summary>
    public async Task<string> DescribeImageAsync(LlmImage image, string question = "Descreva a imagem em uma frase.", string system = "",
        LlmParams? parameters = null, string? model = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        return (await SendAsync(question, system, parameters, [image], model: model, ct: ct).ConfigureAwait(false)).Text;
    }

    /// <summary>
    /// Ferramentas numa pergunta avulsa: usa uma sessão temporária com nome único (<c>ferramentas-&lt;guid&gt;</c>),
    /// fechada no fim — também em falha ou cancelamento. Cada chamada que o modelo pede é executada aqui e o
    /// resultado volta para ele, até a resposta final (ou <see cref="LlmOptions.MaxToolRounds"/>).
    /// </summary>
    /// <param name="question">A pergunta.</param>
    /// <param name="tools">As ferramentas (monte a caixa a cada chamada).</param>
    /// <param name="system">O system.</param>
    /// <param name="parameters">Parâmetros de cada rodada.</param>
    /// <param name="images">Imagens antes do texto.</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    /// <param name="ct">Cancela a geração no motor e a ferramenta em execução.</param>
    public async Task<LlmReply> AskWithToolsAsync(string question, LlmToolbox tools, string system = "", LlmParams? parameters = null,
        IReadOnlyList<LlmImage>? images = null, string? model = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var sessao = new LlmSession(this, $"ferramentas-{Guid.NewGuid():N}", system ?? "", null, null, ResolverModelo(model));
        try
        {
            return await sessao.AskWithToolsAsync(question, tools, parameters, images, ct).ConfigureAwait(false);
        }
        finally
        {
            await sessao.EncerrarTemporariaAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Fecha o canal e a conexão. Pode ser chamado mais de uma vez; usar o cliente depois reconecta.</summary>
    public async ValueTask DisposeAsync()
    {
        Volatile.Write(ref _descartado, 1);
        var (canal, grpc) = (_canal, _canalGrpc);
        (_canal, _grpc, _canalGrpc) = (null, null, null);
        if (canal is not null) await canal.DisposeAsync().ConfigureAwait(false);
        grpc?.Dispose();
    }
}

internal static class Conversao
{
    /// <summary>Os parâmetros do contrato; o esquema explícito vence o de <see cref="LlmParams.JsonSchema"/>.</summary>
    public static Parametros Parametros(LlmParams? p, string? esquema = "")
    {
        var r = new Parametros
        {
            EsquemaJson = !string.IsNullOrEmpty(esquema) ? esquema : p?.JsonSchema ?? "",
            Detalhe = Detalhe.Nenhum,
        };
        if (p is null) return r;
        if (p.MaxTokens is { } m) r.MaxTokens = (uint)m;
        if (p.Temperature is { } t) r.Temperatura = t;
        if (p.TopK is { } k) r.TopK = (uint)k;
        if (p.TopP is { } tp) r.TopP = tp;
        if (p.Seed is { } s) r.Semente = s;
        if (p.Think is { } th) r.Pensar = th;
        if (p.Stop is { } st) r.PararEm.AddRange(st);
        return r;
    }

    /// <summary>A mensagem do usuário: imagens, depois áudios, depois o texto.</summary>
    public static List<Parte> Partes(string texto, IReadOnlyList<LlmImage>? imagens, IReadOnlyList<LlmAudio>? audios)
    {
        var partes = new List<Parte>();
        foreach (var i in imagens ?? []) partes.Add(i.ToPart());
        foreach (var a in audios ?? []) partes.Add(a.ToPart());
        partes.Add(new Parte { Texto = texto ?? "" });
        return partes;
    }
}
