using System.Collections;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModBridge.Llm;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Testing;

/// <summary>
/// Motor-llm falso para testes: servidor gRPC do contrato <c>motorllm.v1</c> (Kestrel, HTTP/2) num named pipe próprio
/// (<c>mb-fake-motor-&lt;guid&gt;</c>). Implementa o canal (Ola/BemVindo, AbrirSessao/SessaoAberta com
/// <c>reaproveitar</c>, Adicionar/Adicionado, Gerar → Deltas + Fim ou ChamadaFerramenta + Fim "ferramenta", Cancelar →
/// Fim "cancelado", FecharSessao, Ping/Pong, EstadoModelo empurrado ao carregar/descarregar) e os rpcs Gerar, Modelos,
/// Carregar, Descarregar e Saude. As respostas vêm de <see cref="Responder"/>; tudo o que chega fica em
/// <see cref="Requests"/>. Thread-safe.
/// </summary>
/// <remarks>
/// Erros como no motor de verdade: no canal, mensagem <c>Erro</c> (<c>SEM_SUPORTE_A_MIDIA</c> para imagem em modelo sem
/// <see cref="FakeModel.Image"/> e áudio em modelo sem <see cref="FakeModel.Audio"/>; <c>MODELO_INEXISTENTE</c>;
/// <c>SESSAO_INEXISTENTE</c>); nos rpcs, status gRPC (<c>Unimplemented</c>, <c>NotFound</c>, <c>Unavailable</c>,
/// <c>InvalidArgument</c>), que o cliente traduz para as mesmas exceções.
/// </remarks>
public sealed partial class FakeMotor : IAsyncDisposable
{
    private const int MaxMessage = 64 << 20;
    private const ulong GiB = 1UL << 30;

    private static readonly (string Stage, float Progress)[] LoadStages =
        [("lendo pesos", 0.3f), ("subindo para a placa", 0.6f), ("aquecendo", 0.9f)];

    private readonly object _gate = new();
    private readonly FakeModelList _models;
    private readonly List<FakeGenerateRequest> _requests = [];
    private readonly Dictionary<string, SessionState> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Generation> _generations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> _progress = new(StringComparer.Ordinal);
    private readonly List<Connection> _connections = [];
    private readonly List<MotorLlmClient> _clients = [];
    private readonly CancellationTokenSource _stopping = new();
    private readonly string _motorVersion;
    private readonly TimeSpan _loadStepDelay;
    private volatile Func<FakeGenerateRequest, FakeReply> _responder;
    private long _replyDelayTicks;
    private WebApplication? _app;
    private int _cancelCount;
    private int _activeOneShots;
    private long _nextId;
    private int _stopped;

    private FakeMotor(FakeMotorOptions options)
    {
        PipeName = string.IsNullOrWhiteSpace(options.PipeName) ? $"mb-fake-motor-{Guid.NewGuid():N}" : options.PipeName.Trim();
        Address = LlmAddress.Pipe(PipeName);
        _models = new FakeModelList(_gate, options.Models ?? DefaultModels);
        _responder = options.Responder ?? DefaultResponder;
        _replyDelayTicks = options.ReplyDelay.Ticks;
        _loadStepDelay = options.LoadStepDelay < TimeSpan.Zero ? TimeSpan.Zero : options.LoadStepDelay;
        _motorVersion = options.MotorVersion ?? "fake-1.0";
    }

    /// <summary>
    /// Os modelos padrão: <c>gemma-4-E2B-it</c> (padrão, imagem, NaVram, gpu:0) e <c>Qwen3.5-0.8B</c> (sem imagem,
    /// NoDisco, gpu:1). Nenhum aceita áudio.
    /// </summary>
    public static IReadOnlyList<FakeModel> DefaultModels { get; } =
    [
        new("gemma-4-E2B-it", IsDefault: true),
        new("Qwen3.5-0.8B", Image: false, State: "NoDisco", Device: "gpu:1"),
    ];

    /// <summary>O <see cref="Responder"/> padrão: <c>"ok"</c>, ou <c>"{}"</c> quando o pedido tem JSON Schema.</summary>
    public static FakeReply DefaultResponder(FakeGenerateRequest request) =>
        new(string.IsNullOrEmpty(request.JsonSchema) ? "ok" : "{}");

    /// <summary>O nome do pipe (sem <c>\\.\pipe\</c>).</summary>
    public string PipeName { get; }

    /// <summary>O endereço para o cliente (<see cref="LlmAddress.Pipe"/>).</summary>
    public LlmAddress Address { get; }

    /// <summary>O endereço em texto: <c>pipe://mb-fake-motor-...</c> (para <c>AiSettings.Address</c>, <c>MOTORLLM_ENDERECO</c>…).</summary>
    public string AddressText => Address.ToString();

    /// <summary>Os modelos (mude à vontade, também com o motor rodando; o acesso é sincronizado).</summary>
    public IList<FakeModel> Models => _models;

    /// <summary>
    /// Modelos online (protocolo v3): o aceite do usuário, como o motor guarda. Sem ele, pedido a um modelo
    /// <c>provedor:modelo</c> sai com <c>CONSENTIMENTO_ONLINE</c> (motivo <c>consentimento_online</c>; no rpc Gerar,
    /// <c>FAILED_PRECONDITION</c> com o trailer <c>motivo</c>), como no motor. Com ele, o modelo online precisa estar em
    /// <see cref="Models"/> (o motor falso não fala com provedor nenhum). Padrão: falso.
    /// </summary>
    public bool OnlineAccepted { get; set; }

    /// <summary>
    /// Quem responde cada geração aceita (chamado depois de <see cref="ReplyDelay"/>). Exceção aqui vira
    /// <c>Erro INTERNO</c> para o cliente. Atribuir <c>null</c> volta ao <see cref="DefaultResponder"/>.
    /// </summary>
    public Func<FakeGenerateRequest, FakeReply> Responder
    {
        get => _responder;
        set => _responder = value ?? DefaultResponder;
    }

    /// <summary>Atraso antes do 1º token (testes de cancelamento e timeout). Cancelar durante a espera funciona.</summary>
    public TimeSpan ReplyDelay
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _replyDelayTicks));
        set => Interlocked.Exchange(ref _replyDelayTicks, value < TimeSpan.Zero ? 0 : value.Ticks);
    }

    /// <summary>As gerações aceitas, na ordem de chegada (cópia).</summary>
    public IReadOnlyList<FakeGenerateRequest> Requests
    {
        get
        {
            lock (_gate) return _requests.ToList();
        }
    }

    /// <summary>As sessões abertas agora, em ordem alfabética (cópia).</summary>
    public IReadOnlyList<string> OpenSessions
    {
        get
        {
            lock (_gate) return _sessions.Keys.Order(StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// Quantos cancelamentos chegaram: cada <c>Cancelar</c> recebido no canal e cada rpc <c>Gerar</c> cancelado pelo
    /// cliente no meio. (Gerações derrubadas por <c>substituir</c>, <c>FecharSessao</c> ou <see cref="StopAsync"/> não contam.)
    /// </summary>
    public int CancelCount => Volatile.Read(ref _cancelCount);

    /// <summary>Quantos canais (rpc <c>Canal</c>) estão abertos agora.</summary>
    public int OpenChannels
    {
        get
        {
            lock (_gate) return _connections.Count;
        }
    }

    /// <summary>Sobe o motor falso num pipe novo (Kestrel, HTTP/2, mensagens até 64 MB).</summary>
    public static async Task<FakeMotor> StartAsync(FakeMotorOptions? options = null)
    {
        var motor = new FakeMotor(options ?? new FakeMotorOptions());
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // o construtor "slim" não registra o transporte de named pipe do Kestrel
        builder.WebHost.UseNamedPipes();
        builder.WebHost.ConfigureKestrel(kestrel =>
            kestrel.ListenNamedPipe(motor.PipeName, listen => listen.Protocols = HttpProtocols.Http2));
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
        builder.Services.AddGrpc(o =>
        {
            o.MaxReceiveMessageSize = MaxMessage;
            o.MaxSendMessageSize = MaxMessage;
            o.EnableDetailedErrors = true;
        });
        builder.Services.AddSingleton(new FakeMotorService(motor));
        var app = builder.Build();
        app.MapGrpcService<FakeMotorService>();
        try
        {
            await app.StartAsync().ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        motor._app = app;
        return motor;
    }

    /// <summary>Um cliente apontado para este motor (fechado no <see cref="DisposeAsync"/> do motor).</summary>
    public MotorLlmClient CreateClient(LlmOptions? options = null)
    {
        var client = MotorLlmClient.Create(Address, options);
        lock (_gate) _clients.Add(client);
        return client;
    }

    /// <summary>
    /// Simula o motor fechando: as gerações em curso param, os canais e chamadas abertos caem (o cliente vê
    /// <see cref="LlmUnavailableException"/>) e o pipe some. O estado (<see cref="Requests"/>…) continua legível.
    /// </summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 1) return;
        await _stopping.CancelAsync().ConfigureAwait(false);
        if (_app is { } app)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await app.StopAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // o que não fechou a tempo foi abortado
            }
        }
    }

    /// <summary>Fecha os clientes de <see cref="CreateClient"/> e para o servidor.</summary>
    public async ValueTask DisposeAsync()
    {
        MotorLlmClient[] clients;
        lock (_gate)
        {
            clients = _clients.ToArray();
            _clients.Clear();
        }
        foreach (var client in clients)
        {
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // fechando de qualquer jeito
            }
        }
        await StopAsync().ConfigureAwait(false);
        if (Interlocked.Exchange(ref _app, null) is { } app) await app.DisposeAsync().ConfigureAwait(false);
    }

    // ─── canal ─────────────────────────────────────────────────────────────────────────────────

    internal async Task RunChannelAsync(IAsyncStreamReader<DoCliente> input, IServerStreamWriter<DoMotor> output, ServerCallContext context)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, _stopping.Token);
        var conn = new Connection(NextId("c"), output, cts.Token);
        lock (_gate) _connections.Add(conn);
        try
        {
            await conn.SendAsync(WelcomeMessage(conn.Id)).ConfigureAwait(false);
            while (await input.MoveNext(cts.Token).ConfigureAwait(false))
            {
                await HandleChannelMessageAsync(conn, input.Current).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or RpcException or InvalidOperationException)
        {
            // o cliente fechou o canal, a conexão caiu ou o motor está parando
        }
        finally
        {
            lock (_gate) _connections.Remove(conn);
            // fechar o canal cancela as gerações que ele pediu (como no motor)
            await cts.CancelAsync().ConfigureAwait(false);
            try
            {
                await Task.WhenAll(conn.Pending()).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // as gerações já tratam os próprios erros
            }
            // motor "fechado" com o canal aberto: a conexão cai (o cliente vê a queda, não um fim normal)
            if (_stopping.IsCancellationRequested) context.GetHttpContext().Abort();
        }
    }

    private async Task HandleChannelMessageAsync(Connection conn, DoCliente message)
    {
        switch (message.ConteudoCase)
        {
            case DoCliente.ConteudoOneofCase.Ola:
                await conn.SendAsync(WelcomeMessage(conn.Id)).ConfigureAwait(false);
                break;
            case DoCliente.ConteudoOneofCase.AbrirSessao:
                await OpenSessionAsync(conn, message.AbrirSessao).ConfigureAwait(false);
                break;
            case DoCliente.ConteudoOneofCase.Adicionar:
                await AddAsync(conn, message.Adicionar).ConfigureAwait(false);
                break;
            case DoCliente.ConteudoOneofCase.Gerar:
                await StartChannelGenerationAsync(conn, message.Gerar).ConfigureAwait(false);
                break;
            case DoCliente.ConteudoOneofCase.Cancelar:
                Interlocked.Increment(ref _cancelCount);
                CancelGeneration(message.Cancelar.PedidoId);
                break;
            case DoCliente.ConteudoOneofCase.FecharSessao:
                CloseSession(message.FecharSessao.SessaoId);
                break;
            case DoCliente.ConteudoOneofCase.Ping:
                await conn.SendAsync(new DoMotor { Pong = new Pong { T = message.Ping.T } }).ConfigureAwait(false);
                break;
            case DoCliente.ConteudoOneofCase.Escolher: // nível 2 (proposta v2): FakeMotor.Learning.cs
                StartChoose(conn, message.Escolher);
                break;
            case DoCliente.ConteudoOneofCase.Resultado:
                await RecordOutcomeAsync(conn, message.Resultado).ConfigureAwait(false);
                break;
        }
    }

    private async Task OpenSessionAsync(Connection conn, AbrirSessao open)
    {
        var failure = ResolveModel(open.Modelo, out var model);
        if (failure is null && open.AoVivo is not null && !model!.Image)
        {
            failure = new Failure(CodigoErro.SemSuporteAMidia, "este modelo não aceita quadros (sessão ao vivo)");
        }
        if (failure is { } f)
        {
            await conn.SendAsync(ErrorMessage(open.PedidoId, open.SessaoId, f)).ConfigureAwait(false);
            return;
        }
        var modelName = model!.Name;
        var id = string.IsNullOrWhiteSpace(open.SessaoId) ? NextId("s") : open.SessaoId.Trim();
        bool reused;
        lock (_gate)
        {
            if (open.Reaproveitar && _sessions.TryGetValue(id, out var existing) && existing.Model == modelName)
            {
                // reabre com o histórico; o que vier vazio fica como estava (como no motor)
                reused = true;
                if (open.System.Length > 0) existing.System = open.System;
                if (open.Parametros is not null) existing.Defaults = open.Parametros.Clone();
                if (open.Ferramentas.Count > 0) existing.ToolNames = open.Ferramentas.Select(t => t.Nome).ToList();
                if (open.AoVivo is not null) existing.Live = true;
            }
            else
            {
                // nova (ou outro modelo: a antiga com o mesmo nome é substituída)
                reused = false;
                _sessions[id] = new SessionState(id, modelName)
                {
                    System = open.System,
                    Defaults = open.Parametros?.Clone(),
                    ToolNames = open.Ferramentas.Select(t => t.Nome).ToList(),
                    Live = open.AoVivo is not null,
                };
            }
        }
        await conn.SendAsync(new DoMotor
        {
            SessaoAberta = new SessaoAberta
            {
                PedidoId = open.PedidoId,
                SessaoId = id,
                Modelo = modelName,
                Reaproveitada = reused,
                TokensNoContexto = (uint)(open.System.Length / 4),
                Ms = 1,
            },
        }).ConfigureAwait(false);
    }

    private async Task AddAsync(Connection conn, Adicionar add)
    {
        var id = string.IsNullOrEmpty(add.PedidoId) ? NextId("p") : add.PedidoId;
        SessionState? session;
        lock (_gate) _sessions.TryGetValue(add.SessaoId, out session);
        if (session is null)
        {
            await conn.SendAsync(ErrorMessage(id, add.SessaoId, SessionMissing(add.SessaoId))).ConfigureAwait(false);
            return;
        }
        var model = FindModel(session.Model);
        var failure = model is null ? ModelGone() : MediaFailure(model, add.Partes);
        if (failure is { } f)
        {
            await conn.SendAsync(ErrorMessage(id, add.SessaoId, f)).ConfigureAwait(false);
            return;
        }
        int added;
        lock (_gate)
        {
            session.AddedParts += add.Partes.Count;
            added = session.AddedParts;
        }
        await conn.SendAsync(new DoMotor
        {
            Adicionado = new Adicionado { PedidoId = id, SessaoId = session.Id, TokensNoContexto = (uint)(added * 70), Ms = 1 },
        }).ConfigureAwait(false);
    }

    private async Task StartChannelGenerationAsync(Connection conn, MotorLlm.Protocolo.V1.Gerar generate)
    {
        var id = string.IsNullOrEmpty(generate.PedidoId) ? NextId("p") : generate.PedidoId;
        FakeModel model;
        FakeGenerateRequest request;
        if (generate.SessaoId.Length == 0)
        {
            // pergunta avulsa pelo canal (partes + modelo + system no próprio Gerar)
            var failure = ResolveModel(generate.Modelo, out var resolved);
            if (failure is null) failure = MediaFailure(resolved!, generate.Partes);
            if (failure is { } f)
            {
                await conn.SendAsync(ErrorMessage(id, "", f)).ConfigureAwait(false);
                return;
            }
            model = resolved!;
            request = BuildRequest(id, "oneshot", "", model.Name, generate.System, generate.Partes, generate.Parametros, null, [], generate.Prioridade, false);
        }
        else
        {
            SessionState? session;
            lock (_gate) _sessions.TryGetValue(generate.SessaoId, out session);
            if (session is null)
            {
                await conn.SendAsync(ErrorMessage(id, generate.SessaoId, SessionMissing(generate.SessaoId))).ConfigureAwait(false);
                return;
            }
            var found = FindModel(session.Model);
            var failure = found is null ? ModelGone() : MediaFailure(found, generate.Partes);
            if (failure is { } f)
            {
                await conn.SendAsync(ErrorMessage(id, generate.SessaoId, f)).ConfigureAwait(false);
                return;
            }
            model = found!;
            string system;
            Parametros? defaults;
            IReadOnlyList<string> tools;
            lock (_gate)
            {
                (system, defaults, tools) = (session.System, session.Defaults, session.ToolNames);
            }
            request = BuildRequest(id, "session", session.Id, model.Name, system, generate.Partes, generate.Parametros, defaults, tools,
                generate.Prioridade, generate.Substituir);
            // substituir: a geração em curso (ou na fila) desta sessão para
            if (generate.Substituir) CancelSessionGenerations(session.Id);
        }
        var generation = new Generation(id, generate.SessaoId, CancellationTokenSource.CreateLinkedTokenSource(conn.Token));
        lock (_gate)
        {
            _requests.Add(request);
            _generations[id] = generation;
        }
        conn.Track(RunChannelGenerationAsync(conn, generation, request, model));
    }

    private async Task RunChannelGenerationAsync(Connection conn, Generation generation, FakeGenerateRequest request, FakeModel model)
    {
        try
        {
            await ReplyAsync(generation.Id, generation.SessionId, request, model, generation.Token,
                d => conn.SendAsync(new DoMotor { Delta = d }),
                c => conn.SendAsync(new DoMotor { ChamadaFerramenta = c }),
                end => conn.SendAsync(new DoMotor { Fim = end })).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!conn.Token.IsCancellationRequested)
        {
            // Cancelar, FecharSessao ou outro pedido com substituir: o motor fecha a geração com Fim "cancelado"
            await conn.SendAsync(new DoMotor { Fim = new Fim { PedidoId = generation.Id, SessaoId = generation.SessionId, Motivo = "cancelado" } })
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // canal fechado ou motor parando: não há a quem avisar
        }
        catch (Exception e)
        {
            await conn.SendAsync(ErrorMessage(generation.Id, generation.SessionId,
                new Failure(CodigoErro.Interno, $"o Responder do FakeMotor falhou: {e.Message}"))).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (_generations.TryGetValue(generation.Id, out var current) && ReferenceEquals(current, generation)) _generations.Remove(generation.Id);
            }
            generation.Dispose();
        }
    }

    private void CancelGeneration(string requestId)
    {
        Generation? generation;
        lock (_gate) _generations.TryGetValue(requestId, out generation);
        generation?.Cancel();
    }

    private void CancelSessionGenerations(string sessionId)
    {
        Generation[] generations;
        lock (_gate) generations = _generations.Values.Where(g => g.SessionId == sessionId).ToArray();
        foreach (var g in generations) g.Cancel();
    }

    private void CloseSession(string sessionId)
    {
        bool removed;
        lock (_gate) removed = _sessions.Remove(sessionId);
        if (removed) CancelSessionGenerations(sessionId);
    }

    // ─── rpcs ──────────────────────────────────────────────────────────────────────────────────

    internal async Task GenerateOneShotAsync(PedidoGerar request, IServerStreamWriter<EventoGeracao> output, ServerCallContext context)
    {
        // erros do pedido saem como status gRPC, como no motor (o cliente traduz para as mesmas exceções)
        var parts = request.Mensagens.SelectMany(m => m.Partes).ToList();
        var failure = ResolveModel(request.Modelo, out var model);
        if (failure is null) failure = MediaFailure(model!, parts);
        if (failure is null && parts.Count == 0) failure = new Failure(CodigoErro.PedidoInvalido, "a pergunta está vazia");
        if (failure is { } f) throw ToRpcException(f);
        var id = NextId("p");
        var fake = BuildRequest(id, "oneshot", "", model!.Name, request.System, parts, request.Parametros, null,
            request.Ferramentas.Select(t => t.Nome).ToList(), request.Prioridade, false);
        lock (_gate) _requests.Add(fake);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, _stopping.Token);
        Interlocked.Increment(ref _activeOneShots);
        try
        {
            await ReplyAsync(id, "", fake, model, cts.Token,
                d => output.WriteAsync(new EventoGeracao { Delta = d }),
                c => output.WriteAsync(new EventoGeracao { ChamadaFerramenta = c }),
                end => output.WriteAsync(new EventoGeracao { Fim = end })).ConfigureAwait(false);
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
            // o motor "fechou" com o pedido em curso: a conexão cai (o cliente vê falha de transporte)
            context.GetHttpContext().Abort();
        }
        catch (Exception) when (context.CancellationToken.IsCancellationRequested)
        {
            // o cliente cancelou a chamada (o que cancela a geração no motor)
            Interlocked.Increment(ref _cancelCount);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await output.WriteAsync(new EventoGeracao
            {
                Erro = new Erro { PedidoId = id, Codigo = CodigoErro.Interno, Mensagem = $"o Responder do FakeMotor falhou: {e.Message}" },
            }).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _activeOneShots);
        }
    }

    internal ListaModelos ListModels()
    {
        lock (_gate)
        {
            var list = new ListaModelos { Padrao = DefaultModelLocked()?.Name ?? "" };
            list.Modelos.AddRange(_models.Snapshot().Select(m => ToProto(m)));
            return list;
        }
    }

    internal async Task LoadAsync(PedidoCarregar request, IServerStreamWriter<ProgressoCarga> output, ServerCallContext context)
    {
        if (request.Dispositivo.Length > 0 && request.Dispositivo is not ("cpu" or "gpu:0" or "gpu:1"))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"dispositivo \"{request.Dispositivo}\" não existe nesta máquina"));
        }
        FakeModel? original;
        lock (_gate) original = request.Modelo.Length == 0 ? DefaultModelLocked() : FindModelLocked(request.Modelo);
        if (original is null)
        {
            throw ToRpcException(new Failure(CodigoErro.ModeloInexistente, $"o motor não conhece o modelo \"{request.Modelo}\""));
        }
        if (original.State == "Ausente")
        {
            throw ToRpcException(new Failure(CodigoErro.ModeloInexistente, $"o modelo {original.Name} ainda não foi baixado (tela Modelos do motor)"));
        }
        var device = request.Dispositivo.Length == 0 ? original.Device : request.Dispositivo;
        var final = request.Residencia switch
        {
            Residencia.Disco => "NoDisco",
            Residencia.Ram => "NaRam",
            _ => device == "cpu" ? "NaRam" : "NaVram",
        };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, _stopping.Token);
        try
        {
            foreach (var (stage, progress) in LoadStages)
            {
                var loading = SetModel(original.Name, m => m with { State = "Carregando", Device = device }, progress) ?? throw ModelRemoved(original.Name);
                await BroadcastModelAsync(loading, progress).ConfigureAwait(false);
                await output.WriteAsync(new ProgressoCarga { Modelo = ToProto(loading, progress), Etapa = stage, Progresso = progress }).ConfigureAwait(false);
                await Task.Delay(_loadStepDelay, cts.Token).ConfigureAwait(false);
            }
            var ready = SetModel(original.Name, m => m with { State = final, Device = device }, 1f) ?? throw ModelRemoved(original.Name);
            await BroadcastModelAsync(ready, 1f).ConfigureAwait(false);
            await output.WriteAsync(new ProgressoCarga { Modelo = ToProto(ready, 1f), Etapa = "pronto", Progresso = 1f }).ConfigureAwait(false);
        }
        catch (Exception) when (_stopping.IsCancellationRequested)
        {
            context.GetHttpContext().Abort();
        }
        catch (Exception) when (context.CancellationToken.IsCancellationRequested)
        {
            // o cliente desistiu de esperar: o modelo volta ao que era
            if (SetModel(original.Name, _ => original, 0f) is { } back) await BroadcastModelAsync(back, 0f).ConfigureAwait(false);
        }
    }

    internal async Task<Vazio> UnloadAsync(PedidoDescarregar request)
    {
        var name = request.Modelo;
        FakeModel? updated = null;
        List<string> closed = [];
        lock (_gate)
        {
            var current = FindModelLocked(name);
            if (current is { State: "NaVram" or "NaRam" or "Carregando" or "Erro" })
            {
                updated = SetModel(name, m => m with { State = "NoDisco" }, 0f);
                // as sessões do modelo são fechadas (como no motor)
                closed = _sessions.Where(kv => kv.Value.Model == name).Select(kv => kv.Key).ToList();
                foreach (var id in closed) _sessions.Remove(id);
            }
        }
        if (updated is null)
        {
            throw ToRpcException(new Failure(CodigoErro.ModeloInexistente, $"o modelo {name} não está carregado"));
        }
        foreach (var id in closed) CancelSessionGenerations(id);
        await BroadcastModelAsync(updated, 0f).ConfigureAwait(false);
        return new Vazio();
    }

    internal EstadoMotor Health()
    {
        lock (_gate)
        {
            var state = new EstadoMotor
            {
                VersaoMotor = _motorVersion,
                VersaoProtocolo = ProtocolVersion,
                Clientes = (uint)_connections.Count,
                Sessoes = (uint)_sessions.Count,
                NaFila = (uint)(_generations.Count + Volatile.Read(ref _activeOneShots)),
                RamTotal = 32 * GiB,
                RamLivre = 16 * GiB,
            };
            state.Modelos.AddRange(_models.Snapshot().Select(m => ToProto(m)));
            state.Placas.Add(new Placa { Indice = 0, Nome = "GPU falsa 0 (FakeMotor)", VramTotal = 12 * GiB, VramLivre = 8 * GiB, Arquitetura = "sm_86" });
            state.Placas.Add(new Placa { Indice = 1, Nome = "GPU falsa 1 (FakeMotor)", VramTotal = 8 * GiB, VramLivre = 6 * GiB, Arquitetura = "sm_75" });
            return state;
        }
    }

    // ─── geração ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Espera <see cref="ReplyDelay"/>, chama o <see cref="Responder"/> e manda raciocínio, texto, ferramentas e o Fim.</summary>
    private async Task ReplyAsync(string id, string sessionId, FakeGenerateRequest request, FakeModel model, CancellationToken token,
        Func<Delta, Task> sendDelta, Func<ChamadaFerramenta, Task> sendCall, Func<Fim, Task> sendEnd)
    {
        var started = DateTime.UtcNow;
        var delay = ReplyDelay;
        if (delay > TimeSpan.Zero) await Task.Delay(delay, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var reply = Responder(request) ?? DefaultResponder(request);
        var text = reply.Text ?? "";
        var thinking = reply.Thinking ?? "";
        var ttft = (DateTime.UtcNow - started).TotalMilliseconds;
        uint index = 0;
        foreach (var piece in Pieces(thinking))
        {
            token.ThrowIfCancellationRequested();
            await sendDelta(new Delta { PedidoId = id, SessaoId = sessionId, Texto = piece, Pensamento = true, Indice = index++ }).ConfigureAwait(false);
        }
        foreach (var piece in Pieces(text))
        {
            token.ThrowIfCancellationRequested();
            await sendDelta(new Delta { PedidoId = id, SessaoId = sessionId, Texto = piece, Pensamento = false, Indice = index++ }).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        var end = new Fim
        {
            PedidoId = id,
            SessaoId = sessionId,
            Motivo = "fim",
            Texto = text,
            Pensamento = thinking,
            Metricas = new Metricas
            {
                TokensPrompt = (uint)((request.System.Length + request.Texts.Sum(t => t.Length)) / 4 + request.ImageCount * 70),
                TokensProcessados = (uint)(request.Texts.Sum(t => t.Length) / 4),
                TokensGerados = index,
                TtftMs = ttft,
                DecodeTokS = 100,
                Dispositivo = model.Device,
            },
        };
        var n = 0;
        foreach (var (name, arguments) in reply.ToolCalls ?? [])
        {
            var call = new ChamadaFerramenta
            {
                PedidoId = id,
                SessaoId = sessionId,
                ChamadaId = $"{id}-{++n}",
                Nome = name ?? "",
                ArgumentosJson = string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments,
            };
            end.Chamadas.Add(call);
            await sendCall(call).ConfigureAwait(false);
        }
        if (end.Chamadas.Count > 0) end.Motivo = "ferramenta";
        await sendEnd(end).ConfigureAwait(false);
    }

    /// <summary>O texto em até 3 pedaços (sem cortar um par substituto no meio).</summary>
    private static IEnumerable<string> Pieces(string text)
    {
        if (text.Length == 0) yield break;
        var size = (int)Math.Ceiling(text.Length / (double)Math.Min(3, text.Length));
        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(text.Length, start + size);
            if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
            yield return text[start..end];
            start = end;
        }
    }

    private static FakeGenerateRequest BuildRequest(string id, string kind, string sessionId, string model, string system,
        IEnumerable<Parte> parts, Parametros? request, Parametros? defaults, IReadOnlyList<string> tools, int priority, bool replace)
    {
        var texts = new List<string>();
        var results = new List<(string Name, string Content)>();
        int images = 0, audio = 0;
        foreach (var p in parts)
        {
            switch (p.TipoCase)
            {
                case Parte.TipoOneofCase.Texto:
                    texts.Add(p.Texto);
                    break;
                case Parte.TipoOneofCase.Imagem:
                case Parte.TipoOneofCase.Quadro:
                    images++;
                    break;
                case Parte.TipoOneofCase.Audio:
                    audio++;
                    break;
                case Parte.TipoOneofCase.ResultadoFerramenta:
                    results.Add((p.ResultadoFerramenta.Nome, p.ResultadoFerramenta.Conteudo));
                    break;
            }
        }
        var schema = request is not null && request.EsquemaJson.Length > 0 ? request.EsquemaJson : defaults?.EsquemaJson ?? "";
        return new FakeGenerateRequest(id, kind, sessionId, model, system ?? "", texts, images, audio, schema, tools.ToList(), priority, replace, results)
        {
            MaxTokens = request is { HasMaxTokens: true } ? (int)request.MaxTokens : defaults is { HasMaxTokens: true } ? (int)defaults.MaxTokens : null,
            Temperature = request is { HasTemperatura: true } ? request.Temperatura : defaults is { HasTemperatura: true } ? defaults.Temperatura : null,
            Think = request is { HasPensar: true } ? request.Pensar : defaults is { HasPensar: true } ? defaults.Pensar : null,
        };
    }

    // ─── modelos ───────────────────────────────────────────────────────────────────────────────

    /// <summary>O modelo de um pedido (vazio = o padrão) ou a falha que o motor daria.</summary>
    private Failure? ResolveModel(string requested, out FakeModel? model)
    {
        var online = requested.IndexOf(':') is > 0 and var colon && colon < requested.Length - 1;
        if (online && !OnlineAccepted)
        {
            model = null;
            return new Failure(CodigoErro.ConsentimentoOnline,
                "o uso de modelos online não foi aceito no motor-llm (os dados sairiam do computador)", "consentimento_online");
        }

        lock (_gate) model = string.IsNullOrEmpty(requested) ? DefaultModelLocked() : FindModelLocked(requested);
        if (model is null)
        {
            return new Failure(CodigoErro.ModeloInexistente,
                string.IsNullOrEmpty(requested) ? "o FakeMotor não tem nenhum modelo" : $"o motor não conhece o modelo \"{requested}\"");
        }
        return model.State switch
        {
            "Ausente" => new Failure(CodigoErro.ModeloInexistente, $"o modelo {model.Name} ainda não foi baixado (tela Modelos do motor)"),
            "Erro" => new Failure(CodigoErro.ModeloIndisponivel, $"o modelo {model.Name} não carregou (erro simulado pelo FakeMotor)"),
            _ => null,
        };
    }

    private static Failure? MediaFailure(FakeModel model, IEnumerable<Parte> parts)
    {
        foreach (var p in parts)
        {
            if (p.TipoCase is Parte.TipoOneofCase.Imagem or Parte.TipoOneofCase.Quadro && !model.Image)
            {
                return new Failure(CodigoErro.SemSuporteAMidia, "este modelo não aceita imagem");
            }
            if (p.TipoCase == Parte.TipoOneofCase.Audio && !model.Audio)
            {
                return new Failure(CodigoErro.SemSuporteAMidia, "este modelo não aceita áudio (o motor ainda não processa áudio)");
            }
        }
        return null;
    }

    private FakeModel? FindModel(string name)
    {
        lock (_gate) return FindModelLocked(name);
    }

    private FakeModel? FindModelLocked(string name)
    {
        var i = _models.IndexOfName(name);
        return i < 0 ? null : _models[i];
    }

    private FakeModel? DefaultModelLocked()
    {
        var all = _models.Snapshot();
        return all.FirstOrDefault(m => m.IsDefault) ?? all.FirstOrDefault();
    }

    /// <summary>Troca o modelo <paramref name="name"/> e guarda o progresso; nulo se ele saiu da lista.</summary>
    private FakeModel? SetModel(string name, Func<FakeModel, FakeModel> change, float progress)
    {
        lock (_gate)
        {
            var i = _models.IndexOfName(name);
            if (i < 0) return null;
            var updated = change(_models[i]);
            _models[i] = updated;
            _progress[updated.Name] = progress;
            return updated;
        }
    }

    /// <summary>Empurra <c>EstadoModelo</c> a todos os canais abertos.</summary>
    private async Task BroadcastModelAsync(FakeModel model, float progress)
    {
        Connection[] targets;
        lock (_gate) targets = _connections.ToArray();
        var message = new DoMotor { EstadoModelo = new EstadoModelo { Modelo = ToProto(model, progress) } };
        foreach (var target in targets) await target.SendAsync(message).ConfigureAwait(false);
    }

    private Modelo ToProto(FakeModel model, float? progress = null)
    {
        var state = Enum.TryParse<Situacao>(model.State, ignoreCase: true, out var parsed) ? parsed : Situacao.Desconhecida;
        float value;
        bool isDefault;
        lock (_gate)
        {
            value = progress ?? (_progress.TryGetValue(model.Name, out var stored) ? stored : state is Situacao.NaVram or Situacao.NaRam ? 1f : 0f);
            isDefault = DefaultModelLocked()?.Name == model.Name;
        }
        return new Modelo
        {
            Nome = model.Name,
            Repositorio = $"fake/{model.Name}",
            Arquitetura = "fake",
            Situacao = state,
            Dispositivo = model.Device,
            Progresso = value,
            Capacidades = new Capacidades
            {
                Texto = true,
                Imagem = model.Image,
                Audio = model.Audio,
                Video = model.Image,
                Pensamento = true,
                Ferramentas = model.Tools,
                Json = model.Json,
                Escolher = model.Choose,
                Aprendizado = model.Learning,
            },
            BytesRam = state == Situacao.NaRam ? 2 * GiB : 0,
            BytesVram = state == Situacao.NaVram ? 2 * GiB : 0,
            Padrao = isDefault,
            Erro = state == Situacao.Erro ? "falha simulada pelo FakeMotor" : "",
            ContextoMax = 32768,
            BytesDisco = 3 * GiB,
            Precisao = "q8",
        };
    }

    // ─── auxiliares ────────────────────────────────────────────────────────────────────────────

    private DoMotor WelcomeMessage(string connectionId)
    {
        var welcome = new BemVindo { VersaoProtocolo = 1, VersaoMotor = _motorVersion, ConexaoId = connectionId };
        lock (_gate)
        {
            welcome.ModeloPadrao = DefaultModelLocked()?.Name ?? "";
            welcome.Modelos.AddRange(_models.Snapshot().Select(m => ToProto(m)));
        }
        return new DoMotor { BemVindo = welcome };
    }

    private string NextId(string prefix) => $"{prefix}-{Interlocked.Increment(ref _nextId)}";

    private static Failure SessionMissing(string sessionId) =>
        new(CodigoErro.SessaoInexistente, $"a sessão \"{sessionId}\" não existe (expirou?)");

    private static Failure ModelGone() => new(CodigoErro.ModeloIndisponivel, "o modelo desta sessão saiu da memória");

    private static RpcException ModelRemoved(string name) =>
        ToRpcException(new Failure(CodigoErro.ModeloInexistente, $"o modelo {name} saiu da lista do FakeMotor"));

    private static DoMotor ErrorMessage(string requestId, string sessionId, Failure failure) => new()
    {
        Erro = new Erro { PedidoId = requestId, SessaoId = sessionId, Codigo = failure.Code, Mensagem = failure.Message, Motivo = failure.Reason },
    };

    /// <summary>O status gRPC que o motor usa para cada código (<c>Falha::status</c> no motor).</summary>
    private static RpcException ToRpcException(Failure failure) => new(new Status(failure.Code switch
    {
        CodigoErro.ConsentimentoOnline => StatusCode.FailedPrecondition,
        CodigoErro.PedidoInvalido or CodigoErro.EsquemaInvalido or CodigoErro.MidiaInvalida => StatusCode.InvalidArgument,
        CodigoErro.ModeloInexistente or CodigoErro.SessaoInexistente => StatusCode.NotFound,
        CodigoErro.SemSuporteAMidia => StatusCode.Unimplemented,
        CodigoErro.SemMemoria or CodigoErro.ModeloIndisponivel => StatusCode.Unavailable,
        CodigoErro.ContextoExcedido => StatusCode.OutOfRange,
        CodigoErro.Cancelado => StatusCode.Cancelled,
        _ => StatusCode.Internal,
    }, failure.Message), failure.Reason.Length == 0 ? new Metadata() : new Metadata { { "motivo", failure.Reason } });

    /// <summary>Um erro do contrato: código, frase e o motivo legível (v3; vazio = nenhum).</summary>
    private readonly record struct Failure(CodigoErro Code, string Message, string Reason = "");

    /// <summary>Uma sessão do motor falso (mutável só sob <c>_gate</c>).</summary>
    private sealed class SessionState(string id, string model)
    {
        public string Id { get; } = id;

        public string Model { get; } = model;

        public string System { get; set; } = "";

        public Parametros? Defaults { get; set; }

        public IReadOnlyList<string> ToolNames { get; set; } = [];

        public bool Live { get; set; }

        public int AddedParts { get; set; }
    }

    /// <summary>Uma geração em curso no canal (cancelável por Cancelar, substituir, FecharSessao e queda do canal).</summary>
    private sealed class Generation(string id, string sessionId, CancellationTokenSource cts) : IDisposable
    {
        private readonly CancellationTokenSource _cts = cts;
        private int _disposed;

        public string Id { get; } = id;

        public string SessionId { get; } = sessionId;

        public CancellationToken Token { get; } = cts.Token;

        public void Cancel()
        {
            if (Volatile.Read(ref _disposed) == 1) return;
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // terminou agora
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) _cts.Dispose();
        }
    }

    /// <summary>Um canal aberto: escrita serializada e as gerações que ele pediu.</summary>
    private sealed class Connection(string id, IServerStreamWriter<DoMotor> output, CancellationToken token)
    {
        private readonly SemaphoreSlim _write = new(1, 1);
        private readonly List<Task> _pending = [];

        public string Id { get; } = id;

        public CancellationToken Token { get; } = token;

        /// <summary>Manda uma mensagem; com o canal fechado, não faz nada.</summary>
        public async Task SendAsync(DoMotor message)
        {
            try
            {
                await _write.WaitAsync(Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                await output.WriteAsync(message).ConfigureAwait(false);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException or RpcException)
            {
                // canal fechado
            }
            finally
            {
                _write.Release();
            }
        }

        public void Track(Task task)
        {
            lock (_pending)
            {
                _pending.RemoveAll(t => t.IsCompleted);
                _pending.Add(task);
            }
        }

        public Task[] Pending()
        {
            lock (_pending) return _pending.ToArray();
        }
    }

    /// <summary>A lista de modelos, sincronizada pelo mesmo lock do motor.</summary>
    private sealed class FakeModelList(object gate, IEnumerable<FakeModel> initial) : IList<FakeModel>
    {
        private readonly List<FakeModel> _items = [.. initial];

        public FakeModel this[int index]
        {
            get
            {
                lock (gate) return _items[index];
            }
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                lock (gate) _items[index] = value;
            }
        }

        public int Count
        {
            get
            {
                lock (gate) return _items.Count;
            }
        }

        public bool IsReadOnly => false;

        public void Add(FakeModel item)
        {
            ArgumentNullException.ThrowIfNull(item);
            lock (gate) _items.Add(item);
        }

        public void Clear()
        {
            lock (gate) _items.Clear();
        }

        public bool Contains(FakeModel item)
        {
            lock (gate) return _items.Contains(item);
        }

        public void CopyTo(FakeModel[] array, int arrayIndex)
        {
            lock (gate) _items.CopyTo(array, arrayIndex);
        }

        public IEnumerator<FakeModel> GetEnumerator() => ((IEnumerable<FakeModel>)Snapshot()).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public int IndexOf(FakeModel item)
        {
            lock (gate) return _items.IndexOf(item);
        }

        public void Insert(int index, FakeModel item)
        {
            ArgumentNullException.ThrowIfNull(item);
            lock (gate) _items.Insert(index, item);
        }

        public bool Remove(FakeModel item)
        {
            lock (gate) return _items.Remove(item);
        }

        public void RemoveAt(int index)
        {
            lock (gate) _items.RemoveAt(index);
        }

        public FakeModel[] Snapshot()
        {
            lock (gate) return _items.ToArray();
        }

        public int IndexOfName(string name)
        {
            lock (gate) return _items.FindIndex(m => m.Name == name);
        }
    }
}
