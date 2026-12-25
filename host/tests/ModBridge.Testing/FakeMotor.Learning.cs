using Google.Protobuf;
using Grpc.Core;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Testing;

/// <summary>O que o <see cref="FakeMotor.Chooser"/> devolve para um <c>Escolher</c>.</summary>
/// <param name="Chosen">A opção escolhida (pode ser uma fora da lista, para testar a defesa do cliente).</param>
/// <param name="Probabilities">Probabilidade final por opção; nulo = a escolhida 0,6 e o resto dividido.</param>
/// <param name="LlmProbabilities">Só o "LLM"; nulo = todas iguais.</param>
/// <param name="Explored">Marca <c>explorou</c>.</param>
/// <param name="Experiences">Experiências parecidas que "pesaram".</param>
public sealed record FakeChoice(
    string Chosen,
    IReadOnlyDictionary<string, double>? Probabilities = null,
    IReadOnlyDictionary<string, double>? LlmProbabilities = null,
    bool Explored = false,
    int Experiences = 0);

// Nível 2 "Escolher" (versão 2 do contrato, PROPOSTA do modbridge): Escolher → Escolha e Resultado no canal, e os rpcs
// Tarefas, Tarefa, ZerarTarefa, ExportarTarefa, ImportarTarefa e Reprocessar. Só modelos com FakeModel.Choose aceitam o
// Escolher e só os com FakeModel.Learning, a gestão. O "aprendizado" do falso é só registro: as decisões ficam por
// (modelo, tarefa), com o resultado que chegou.
public sealed partial class FakeMotor
{
    private readonly List<Escolher> _chooseRequests = [];
    private readonly List<Resultado> _outcomes = [];
    private readonly List<PedidoReprocessar> _reprocessed = [];
    private readonly Dictionary<(string Model, string Name), LearningTask> _tasks = new();
    private readonly Dictionary<string, (LearningTask Owner, DecisaoRegistrada Decision)> _decisions = new(StringComparer.Ordinal);
    private volatile Func<Escolher, FakeChoice>? _chooser;
    private volatile bool _ignoreChooseDeadline;
    private long _chooseDelayTicks;
    private long _nextDecision;

    /// <summary>
    /// Quem escolhe em cada <c>Escolher</c> aceito (chamado depois de <see cref="ChooseDelay"/>). Nulo = a primeira opção.
    /// Exceção aqui vira <c>Erro INTERNO</c> para o cliente.
    /// </summary>
    public Func<Escolher, FakeChoice>? Chooser
    {
        get => _chooser;
        set => _chooser = value;
    }

    /// <summary>
    /// Quanto o "motor" demora para escolher. Com <c>prazo_ms</c> menor ou igual a isto, responde <c>atrasada</c> no fim
    /// do prazo, sem calcular (como o motor: venceu na fila) — salvo com <see cref="IgnoreChooseDeadline"/>.
    /// </summary>
    public TimeSpan ChooseDelay
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _chooseDelayTicks));
        set => Interlocked.Exchange(ref _chooseDelayTicks, value < TimeSpan.Zero ? 0 : value.Ticks);
    }

    /// <summary>
    /// Ignora o <c>prazo_ms</c>: espera <see cref="ChooseDelay"/> e escolhe mesmo assim (para testar o prazo cobrado no
    /// cliente e o <c>Resultado(executada = false)</c> que ele manda quando a escolha chega tarde).
    /// </summary>
    public bool IgnoreChooseDeadline
    {
        get => _ignoreChooseDeadline;
        set => _ignoreChooseDeadline = value;
    }

    /// <summary>Os <c>Escolher</c> que chegaram (também os recusados), na ordem (cópias).</summary>
    public IReadOnlyList<Escolher> ChooseRequests
    {
        get
        {
            lock (_gate) return _chooseRequests.ToList();
        }
    }

    /// <summary>Os <c>Resultado</c> que chegaram, na ordem (cópias).</summary>
    public IReadOnlyList<Resultado> Outcomes
    {
        get
        {
            lock (_gate) return _outcomes.ToList();
        }
    }

    /// <summary>Os <c>Reprocessar</c> que chegaram, na ordem (cópias).</summary>
    public IReadOnlyList<PedidoReprocessar> Reprocessed
    {
        get
        {
            lock (_gate) return _reprocessed.ToList();
        }
    }

    /// <summary>As tarefas que o motor falso conhece agora: (modelo, tarefa), em ordem.</summary>
    public IReadOnlyList<(string Model, string Task)> LearningTasks
    {
        get
        {
            lock (_gate) return _tasks.Keys.Order().Select(k => (k.Model, k.Name)).ToList();
        }
    }

    // ─── canal ─────────────────────────────────────────────────────────────────────────────────

    private void StartChoose(Connection conn, Escolher request)
    {
        lock (_gate) _chooseRequests.Add(request.Clone());
        conn.Track(ChooseAsync(conn, request));
    }

    private async Task ChooseAsync(Connection conn, Escolher request)
    {
        var id = request.PedidoId;
        try
        {
            var failure = ResolveChooseModel(request, out var model);
            if (failure is null && (request.Opcoes.Count < 2
                                    || request.Opcoes.Select(o => o.Nome).Distinct(StringComparer.Ordinal).Count() != request.Opcoes.Count))
            {
                failure = new Failure(CodigoErro.PedidoInvalido, "o Escolher precisa de 2 opções ou mais, com nomes distintos");
            }
            if (failure is { } f)
            {
                await conn.SendAsync(ErrorMessage(id, request.SessaoId, f)).ConfigureAwait(false);
                return;
            }

            var resolved = model!;
            var delay = ChooseDelay;
            if (request.PrazoMs > 0 && !IgnoreChooseDeadline)
            {
                var deadline = TimeSpan.FromMilliseconds((double)request.PrazoMs);
                if (delay >= deadline)
                {
                    // venceu "na fila": atrasada, sem calcular e sem decisão
                    await Task.Delay(deadline, conn.Token).ConfigureAwait(false);
                    await conn.SendAsync(new DoMotor
                    {
                        Escolha = new Escolha { PedidoId = id, Atrasada = true, MsFila = request.PrazoMs, Modelo = resolved.Name },
                    }).ConfigureAwait(false);
                    return;
                }
            }
            if (delay > TimeSpan.Zero) await Task.Delay(delay, conn.Token).ConfigureAwait(false);

            var chooser = Chooser;
            var choice = chooser is null ? DefaultChoice(request) : chooser(request);
            var escolha = new Escolha
            {
                PedidoId = id,
                DecisaoId = $"d-{Interlocked.Increment(ref _nextDecision)}",
                Escolhida = choice.Chosen,
                Explorou = choice.Explored,
                Experiencias = (uint)Math.Max(0, choice.Experiences),
                MsFila = 1,
                MsCalculo = (uint)delay.TotalMilliseconds,
                Modelo = resolved.Name,
            };
            var names = request.Opcoes.Select(o => o.Nome).ToList();
            var final = choice.Probabilities ?? DefaultProbabilities(names, choice.Chosen);
            var llm = choice.LlmProbabilities ?? names.ToDictionary(n => n, _ => 1.0 / names.Count, StringComparer.Ordinal);
            escolha.Probabilidades.AddRange(final.OrderByDescending(kv => kv.Value).Select(kv => new ProbOpcao { Nome = kv.Key, P = (float)kv.Value }));
            escolha.ProbabilidadesLlm.AddRange(llm.OrderByDescending(kv => kv.Value).Select(kv => new ProbOpcao { Nome = kv.Key, P = (float)kv.Value }));

            var decision = new DecisaoRegistrada
            {
                DecisaoId = escolha.DecisaoId,
                InstanteUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Situacao = request.Situacao,
                Escolhida = escolha.Escolhida,
                Explorou = escolha.Explorou,
                Executada = true,
                Estado = "aberta",
                Experiencias = escolha.Experiencias,
                MsCalculo = escolha.MsCalculo,
            };
            decision.Probabilidades.AddRange(escolha.Probabilidades.Select(p => p.Clone()));
            decision.ProbabilidadesLlm.AddRange(escolha.ProbabilidadesLlm.Select(p => p.Clone()));
            lock (_gate)
            {
                var task = TaskLocked(resolved.Name, request.Tarefa);
                task.Decisions.Insert(0, decision);
                task.LastActivityMs = decision.InstanteUnixMs;
                _decisions[decision.DecisaoId] = (task, decision);
            }

            await conn.SendAsync(new DoMotor { Escolha = escolha }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // canal fechado ou motor parando
        }
        catch (Exception e)
        {
            await conn.SendAsync(ErrorMessage(id, request.SessaoId,
                new Failure(CodigoErro.Interno, $"o Chooser do FakeMotor falhou: {e.Message}"))).ConfigureAwait(false);
        }
    }

    /// <summary>O modelo do Escolher: o pedido; vazio = o da sessão, senão o padrão. Tem de ter <see cref="FakeModel.Choose"/>.</summary>
    private Failure? ResolveChooseModel(Escolher request, out FakeModel? model)
    {
        model = null;
        var name = request.Modelo;
        if (request.SessaoId.Length > 0)
        {
            SessionState? session;
            lock (_gate) _sessions.TryGetValue(request.SessaoId, out session);
            if (session is null) return SessionMissing(request.SessaoId);
            if (name.Length == 0) name = session.Model;
        }
        var failure = ResolveModel(name, out model);
        if (failure is not null) return failure;
        return model!.Choose ? null : new Failure(CodigoErro.PedidoInvalido, $"o modelo {model.Name} não tem o Escolher (capacidade escolher)");
    }

    private async Task RecordOutcomeAsync(Connection conn, Resultado outcome)
    {
        bool known;
        lock (_gate)
        {
            _outcomes.Add(outcome.Clone());
            known = _decisions.TryGetValue(outcome.DecisaoId, out var entry) && entry.Decision.Estado == "aberta";
            if (known)
            {
                var d = entry.Decision;
                d.Recompensa = outcome.Recompensa;
                d.Executada = outcome.Executada;
                d.Nota = outcome.Nota;
                d.Partes.Clear();
                d.Partes.AddRange(outcome.Partes.Select(p => p.Clone()));
                if (outcome.Final) d.Estado = outcome.Executada ? "aprendida" : "ignorada";
                entry.Owner.LastActivityMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
        }
        // como o motor: decisão desconhecida (ou já fechada) → Erro com o pedido vazio (só registro)
        if (!known)
        {
            await conn.SendAsync(ErrorMessage("", "", new Failure(CodigoErro.PedidoInvalido,
                $"a decisão \"{outcome.DecisaoId}\" não existe ou já foi fechada"))).ConfigureAwait(false);
        }
    }

    private static FakeChoice DefaultChoice(Escolher request) => new(request.Opcoes[0].Nome);

    private static Dictionary<string, double> DefaultProbabilities(IReadOnlyList<string> names, string chosen)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        var others = names.Count(n => n != chosen);
        foreach (var n in names)
        {
            map[n] = n == chosen ? 0.6 : others == 0 ? 0 : 0.4 / others;
        }
        if (!map.ContainsKey(chosen)) map[chosen] = 0.6; // escolha fora da lista (testes)
        return map;
    }

    // ─── rpcs de gestão ────────────────────────────────────────────────────────────────────────

    internal ListaTarefas ListTasks()
    {
        lock (_gate)
        {
            var list = new ListaTarefas();
            list.Tarefas.AddRange(_tasks.OrderBy(kv => kv.Key).Select(kv => SummaryLocked(kv.Value)));
            return list;
        }
    }

    internal DetalheTarefa TaskDetail(PedidoTarefa request)
    {
        var key = LearningKey(request.Modelo, request.Tarefa);
        lock (_gate)
        {
            if (!_tasks.TryGetValue(key, out var task)) throw TaskMissing(key);
            return DetailLocked(task);
        }
    }

    internal Vazio ResetTask(PedidoTarefa request)
    {
        var key = LearningKey(request.Modelo, request.Tarefa);
        lock (_gate)
        {
            if (_tasks.Remove(key, out var task))
            {
                foreach (var d in task.Decisions) _decisions.Remove(d.DecisaoId);
            }
        }
        return new Vazio();
    }

    internal ArquivoTarefa ExportTask(PedidoTarefa request)
    {
        var key = LearningKey(request.Modelo, request.Tarefa);
        lock (_gate)
        {
            if (!_tasks.TryGetValue(key, out var task)) throw TaskMissing(key);
            // formato do falso: o próprio DetalheTarefa serializado (opaco para o cliente)
            return new ArquivoTarefa { Modelo = key.Model, Tarefa = key.Name, Conteudo = DetailLocked(task).ToByteString() };
        }
    }

    internal Vazio ImportTask(ArquivoTarefa file)
    {
        var key = LearningKey(file.Modelo, file.Tarefa);
        DetalheTarefa detail;
        try
        {
            detail = DetalheTarefa.Parser.ParseFrom(file.Conteudo);
        }
        catch (InvalidProtocolBufferException e)
        {
            throw ToRpcException(new Failure(CodigoErro.PedidoInvalido, $"arquivo de tarefa inválido: {e.Message}"));
        }
        lock (_gate)
        {
            if (_tasks.Remove(key, out var old))
            {
                foreach (var d in old.Decisions) _decisions.Remove(d.DecisaoId);
            }
            var task = TaskLocked(key.Model, key.Name);
            foreach (var d in detail.Ultimas)
            {
                var copy = d.Clone();
                task.Decisions.Add(copy);
                _decisions[copy.DecisaoId] = (task, copy);
            }
            task.LastActivityMs = detail.Resumo?.UltimaAtividadeUnixMs ?? 0;
        }
        return new Vazio();
    }

    internal Vazio Reprocess(PedidoReprocessar request)
    {
        var key = LearningKey(request.Modelo, request.Tarefa);
        lock (_gate)
        {
            _reprocessed.Add(request.Clone());
            if (!_tasks.TryGetValue(key, out var task)) throw TaskMissing(key);
            foreach (var r in request.Recompensas)
            {
                var d = task.Decisions.FirstOrDefault(x => x.DecisaoId == r.DecisaoId);
                if (d is null) continue;
                d.Recompensa = r.Recompensa;
                d.Partes.Clear();
                d.Partes.AddRange(r.Partes.Select(p => p.Clone()));
            }
        }
        return new Vazio();
    }

    // ─── auxiliares ────────────────────────────────────────────────────────────────────────────

    /// <summary>(modelo, tarefa) de um pedido de gestão: modelo vazio = o padrão; tem de ter <see cref="FakeModel.Learning"/>.</summary>
    private (string Model, string Name) LearningKey(string model, string task)
    {
        FakeModel? found;
        lock (_gate) found = model.Length == 0 ? DefaultModelLocked() : FindModelLocked(model);
        if (found is null) throw ToRpcException(new Failure(CodigoErro.ModeloInexistente, $"o motor não conhece o modelo \"{model}\""));
        if (!found.Learning) throw ToRpcException(new Failure(CodigoErro.PedidoInvalido, $"o modelo {found.Name} não tem o aprendizado"));
        if (string.IsNullOrWhiteSpace(task)) throw ToRpcException(new Failure(CodigoErro.PedidoInvalido, "a tarefa está vazia"));
        return (found.Name, task);
    }

    private static RpcException TaskMissing((string Model, string Name) key) =>
        new(new Status(StatusCode.NotFound, $"a tarefa \"{key.Name}\" ({key.Model}) não existe"));

    private LearningTask TaskLocked(string model, string name)
    {
        if (!_tasks.TryGetValue((model, name), out var task))
        {
            task = new LearningTask(model, name);
            _tasks[(model, name)] = task;
        }
        return task;
    }

    private static ResumoTarefa SummaryLocked(LearningTask task)
    {
        var learned = task.Decisions.Where(d => d.Estado == "aprendida").ToList();
        var recent = learned.Take(100).ToList();
        return new ResumoTarefa
        {
            Modelo = task.Model,
            Tarefa = task.Name,
            Experiencias = (ulong)learned.Count,
            RecompensaMediaRecente = recent.Count == 0 ? 0f : recent.Average(d => d.Recompensa),
            ExploracaoRecente = task.Decisions.Count == 0 ? 0f : (float)task.Decisions.Take(100).Count(d => d.Explorou) / Math.Min(100, task.Decisions.Count),
            UltimaAtividadeUnixMs = task.LastActivityMs,
            Decisoes = (ulong)task.Decisions.Count,
            Abertas = (uint)task.Decisions.Count(d => d.Estado == "aberta"),
        };
    }

    private static DetalheTarefa DetailLocked(LearningTask task)
    {
        var detail = new DetalheTarefa { Resumo = SummaryLocked(task) };
        var learned = task.Decisions.Where(d => d.Estado == "aprendida").ToList();
        if (learned.Count > 0)
        {
            detail.Curva.Add(new PontoCurva
            {
                InstanteUnixMs = task.LastActivityMs,
                RecompensaMedia = learned.Average(d => d.Recompensa),
                Decisoes = (uint)learned.Count,
            });
        }
        detail.Ultimas.AddRange(task.Decisions.Take(200).Select(d => d.Clone()));
        return detail;
    }

    /// <summary>Uma tarefa do falso (mutável só sob <c>_gate</c>): decisões da mais nova para a mais antiga.</summary>
    private sealed class LearningTask(string model, string name)
    {
        public string Model { get; } = model;

        public string Name { get; } = name;

        public List<DecisaoRegistrada> Decisions { get; } = [];

        public long LastActivityMs { get; set; }
    }
}
