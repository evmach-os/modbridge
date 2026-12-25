using System.Diagnostics;
using System.Threading.Channels;
using Google.Protobuf;
using Grpc.Core;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Llm;

// Nível 2 "Escolher" (versão 2 do contrato — PROPOSTA do modbridge, docs/propostas/MOTOR-LLM-ESCOLHER.md §4):
// Escolher/Escolha e Resultado pelo canal; a gestão das tarefas de aprendizado por rpcs unárias.
// Nota: o motor ainda responde "Escolher ainda não está pronto" (Erro PEDIDO_INVALIDO) e não informa as capacidades
// escolher/aprendizado; até lá quem usa confere LlmModel.Choose/Learning e fica só no nível 1.
public sealed partial class MotorLlmClient
{
    /// <summary>Quanto esperar, em segundo plano, a escolha que chegou depois do prazo (para fechá-la sem aprender).</summary>
    private static readonly TimeSpan EsperaDaEscolhaAtrasada = TimeSpan.FromSeconds(15);

    /// <summary>Prazo acima disto conta como "sem prazo" (o <c>CancelAfter</c> não aceita valores enormes).</summary>
    private static readonly TimeSpan PrazoMaximo = TimeSpan.FromHours(1);

    private readonly object _resultadosGate = new();
    private Task _filaResultados = Task.CompletedTask;

    // ─── escolher ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Nível 2: o motor escolhe uma das <paramref name="options"/> para a <paramref name="situation"/> — uma leitura só,
    /// sem gerar texto — e devolve a probabilidade de cada opção (palpite do modelo + camada aprendida da
    /// <paramref name="task"/>). Vai pelo canal (<c>Escolher</c> → <c>Escolha</c>), com <c>pedido_id</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// O prazo vale dos dois lados: vai no pedido (<c>prazo_ms</c>, o que sobrou depois de abrir o canal — o motor responde
    /// "atrasada" se ele vencer na fila) e é cobrado aqui: venceu antes da resposta chegar, o cliente avisa o motor
    /// (<c>Cancelar</c>) e devolve <see cref="LlmChoice.Late"/> = <c>true</c> com <see cref="LlmChoice.LateOnClient"/>. Se a
    /// escolha chegar depois, o cliente fecha a decisão sozinho com <c>Resultado(final, executada = false)</c> — a escolha
    /// não foi usada e o motor não aprende com ela. Na primeira chamada o canal pode ainda estar abrindo: com prazo
    /// curto, a abertura segue em segundo plano e a chamada devolve atrasada.
    /// </para>
    /// <para>Atrasada = nada a reportar: <see cref="LlmChoice.DecisionId"/> fica vazio.</para>
    /// </remarks>
    /// <param name="task">A tarefa (ex.: <c>minecraft/parceiro/combate</c>): o aprendizado é por (modelo, tarefa).</param>
    /// <param name="situation">A frase canônica da situação (mantenha o formato estável: o "parecido" depende dele).</param>
    /// <param name="options">As opções válidas agora (2 ou mais, nomes distintos).</param>
    /// <param name="exploration">Quanto o motor pode explorar.</param>
    /// <param name="deadline">O prazo; zero, negativo, <see cref="Timeout.InfiniteTimeSpan"/> ou mais de 1 h = sem prazo.</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o da sessão, senão o padrão do motor).</param>
    /// <param name="sessionId">Sessão do motor cujo contexto é aproveitado (ex.: a do cérebro principal); nulo = nenhuma.</param>
    /// <param name="role">Instrução curta opcional (ex.: "Você é o parceiro do jogador...").</param>
    /// <param name="ct">Cancela a espera (e avisa o motor); o prazo não precisa dele.</param>
    /// <returns>A escolha, ou uma atrasada.</returns>
    /// <exception cref="ArgumentException">Tarefa vazia, menos de 2 opções, opção sem nome ou repetida.</exception>
    /// <exception cref="LlmUnavailableException">O motor está fechado ou o canal caiu.</exception>
    /// <exception cref="LlmException">
    /// Erro do motor: modelo inexistente/indisponível, sessão inexistente, pedido inválido (inclusive um motor sem o
    /// Escolher, que hoje responde "Escolher ainda não está pronto").
    /// </exception>
    public async Task<LlmChoice> ChooseAsync(
        string task,
        string situation,
        IReadOnlyList<LlmChoiceOption> options,
        LlmExploration exploration,
        TimeSpan deadline,
        string? model = null,
        string? sessionId = null,
        string? role = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        ArgumentNullException.ThrowIfNull(situation);
        ValidarOpcoes(options);
        var inicio = Stopwatch.GetTimestamp();
        var comPrazo = deadline > TimeSpan.Zero && deadline <= PrazoMaximo;
        var pedidoId = NovoId("escolher");

        // 1) o canal (aberto no 1º uso). Com prazo, se a abertura demorar ela segue em segundo plano: a próxima chamada o acha aberto.
        var abrindo = CanalAsync(ct);
        Canal canal;
        if (comPrazo && !abrindo.IsCompleted)
        {
            try
            {
                canal = await abrindo.WaitAsync(Restante(deadline, inicio), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Observar(abrindo);
                return LlmChoice.LateHere(pedidoId, DecorridoMs(inicio));
            }
        }
        else
        {
            canal = await abrindo.ConfigureAwait(false);
        }

        // 2) o prazo que sobrou vai no pedido (o motor responde "atrasada" se ele vencer na fila)
        var restante = comPrazo ? Restante(deadline, inicio) : Timeout.InfiniteTimeSpan;
        if (comPrazo && restante <= TimeSpan.Zero)
        {
            return LlmChoice.LateHere(pedidoId, DecorridoMs(inicio));
        }

        var pedido = new Escolher
        {
            PedidoId = pedidoId,
            Tarefa = task,
            SessaoId = sessionId ?? "",
            Modelo = ResolverModelo(model),
            Situacao = situation,
            Exploracao = LlmLearningConversion.Exploration(exploration),
            PrazoMs = comPrazo ? (uint)Math.Max(1, Math.Ceiling(restante.TotalMilliseconds)) : 0u,
            Papel = role ?? "",
        };
        foreach (var o in options)
        {
            pedido.Opcoes.Add(new OpcaoEscolha { Nome = o.Name, Descricao = o.Description ?? "" });
        }

        // 3) o padrão do Canal: registra ANTES de enviar (a resposta pode chegar antes do envio retornar)
        var leitor = canal.Registrar(pedidoId);
        var emSegundoPlano = false;
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (comPrazo)
        {
            limite.CancelAfter(restante);
        }

        try
        {
            // o envio usa só o token de quem chama (como os outros pedidos): o prazo não interrompe uma escrita no meio
            await canal.EnviarAsync(new DoCliente { Escolher = pedido }, ct).ConfigureAwait(false);
            while (true)
            {
                var m = await leitor.ReadAsync(limite.Token).ConfigureAwait(false);
                if (m.ConteudoCase == DoMotor.ConteudoOneofCase.Escolha) return LlmChoice.From(m.Escolha);
                if (m.ConteudoCase == DoMotor.ConteudoOneofCase.Erro) throw LlmException.From(m.Erro);
                // PosicaoFila e afins: segue esperando
            }
        }
        catch (OperationCanceledException) when (limite.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // o prazo venceu aqui no cliente
            emSegundoPlano = true;
            _ = DepoisDoPrazoAsync(canal, pedidoId, leitor);
            return LlmChoice.LateHere(pedidoId, DecorridoMs(inicio));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            emSegundoPlano = true;
            _ = DepoisDoPrazoAsync(canal, pedidoId, leitor);
            throw;
        }
        catch (ChannelClosedException e) when (e.InnerException is LlmException l)
        {
            throw l;
        }
        finally
        {
            if (!emSegundoPlano)
            {
                canal.Esquecer(pedidoId);
            }
        }
    }

    /// <summary>
    /// Desistiu de esperar (prazo ou cancelamento): avisa o motor e, se a escolha chegar mesmo assim, fecha a decisão com
    /// <c>Resultado(final, executada = false)</c> — ela não foi usada. Nunca lança.
    /// </summary>
    private async Task DepoisDoPrazoAsync(Canal canal, string pedidoId, ChannelReader<DoMotor> leitor)
    {
        try
        {
            try
            {
                await canal.EnviarAsync(new DoCliente { Cancelar = new Cancelar { PedidoId = pedidoId } }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (LlmException)
            {
                return; // o canal caiu: o motor descarta a decisão aberta sozinho (10 min)
            }

            using var espera = new CancellationTokenSource(EsperaDaEscolhaAtrasada);
            while (true)
            {
                var m = await leitor.ReadAsync(espera.Token).ConfigureAwait(false);
                if (m.ConteudoCase == DoMotor.ConteudoOneofCase.Escolha)
                {
                    if (!m.Escolha.Atrasada && m.Escolha.DecisaoId.Length > 0)
                    {
                        EnfileirarResultado(canal, new Resultado
                        {
                            DecisaoId = m.Escolha.DecisaoId,
                            Final = true,
                            Executada = false,
                            Nota = "a escolha chegou depois do prazo do cliente (ignorada)",
                        }, log: null);
                    }

                    return;
                }

                if (m.ConteudoCase == DoMotor.ConteudoOneofCase.Erro)
                {
                    return; // cancelado no motor (ou outro erro): não há decisão aberta
                }
            }
        }
        catch (Exception)
        {
            // tempo esgotado ou canal caído: nada a fazer
        }
        finally
        {
            canal.Esquecer(pedidoId);
        }
    }

    // ─── resultado ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A recompensa de uma decisão do <see cref="ChooseAsync"/> (<c>Resultado</c> pelo canal; o motor não responde).
    /// Dispara e esquece: <b>nunca lança</b> e não reconecta — com o canal fora (motor fechado ou reiniciado), o resultado
    /// é descartado e o motivo vai para <paramref name="log"/>. Os resultados saem na ordem em que foram chamados.
    /// </summary>
    /// <param name="decisionId">A decisão (<see cref="LlmChoice.DecisionId"/>); vazio = ignorado.</param>
    /// <param name="reward">Parcial: a prévia até agora; final: o total da decisão.</param>
    /// <param name="final">Fecha a decisão e o motor aprende (se <paramref name="executed"/>).</param>
    /// <param name="executed">Falso = a escolha foi ignorada (atrasou, foi cancelada): fecha sem aprender.</param>
    /// <param name="parts">O porquê, em partes (impacto, valor, detalhe) — aparece no menu Aprendizado do motor.</param>
    /// <param name="note">Nota livre.</param>
    /// <param name="log">Recebe o motivo quando o resultado não sai (canal fora, envio falhou); nulo = descarta.</param>
    /// <returns><c>true</c> se o resultado foi entregue ao canal para envio; <c>false</c> se foi descartado.</returns>
    public bool ReportOutcome(string decisionId, double reward, bool final, bool executed,
        IReadOnlyList<LlmRewardPart>? parts = null, string? note = null, Action<string>? log = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(decisionId))
            {
                Avisar(log, "motor-llm: resultado sem decisão (escolha atrasada?) — ignorado.");
                return false;
            }

            var canal = CanalVivo;
            if (canal is null)
            {
                Avisar(log, $"motor-llm: o canal está fechado (motor fechado ou reiniciado?); o resultado da decisão {decisionId} foi descartado.");
                return false;
            }

            var resultado = new Resultado
            {
                DecisaoId = decisionId,
                Recompensa = (float)reward,
                Final = final,
                Executada = executed,
                Nota = note ?? "",
            };
            if (parts is not null)
            {
                foreach (var p in parts)
                {
                    if (p is not null) resultado.Partes.Add(LlmLearningConversion.PartToProto(p));
                }
            }

            EnfileirarResultado(canal, resultado, log);
            return true;
        }
        catch (Exception e)
        {
            Avisar(log, $"motor-llm: o resultado da decisão {decisionId} foi descartado ({e.Message}).");
            return false;
        }
    }

    /// <summary>Enfileira o envio (um de cada vez, na ordem): parcial antes do final.</summary>
    private void EnfileirarResultado(Canal canal, Resultado resultado, Action<string>? log)
    {
        var msg = new DoCliente { Resultado = resultado };
        lock (_resultadosGate)
        {
            _filaResultados = _filaResultados
                .ContinueWith(_ => EnviarResultadoAsync(canal, msg, log), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default)
                .Unwrap();
        }
    }

    private static async Task EnviarResultadoAsync(Canal canal, DoCliente msg, Action<string>? log)
    {
        try
        {
            await canal.EnviarAsync(msg, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Avisar(log, $"motor-llm: o resultado da decisão {msg.Resultado.DecisaoId} não foi entregue ({e.Message}).");
        }
    }

    // ─── gestão das tarefas (rpcs unárias) ─────────────────────────────────────────────────────

    /// <summary>As tarefas de aprendizado do motor (rpc <c>Tarefas</c>), de todos os modelos.</summary>
    /// <exception cref="LlmUnavailableException">O motor está fechado.</exception>
    /// <exception cref="LlmException">Motor sem o aprendizado (versão 1) ou outro erro.</exception>
    public async Task<IReadOnlyList<LlmLearningTask>> ListLearningTasksAsync(CancellationToken ct = default)
    {
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            var r = await grpc.TarefasAsync(new Vazio(), cancellationToken: ct).ConfigureAwait(false);
            return r.Tarefas.Select(t => LlmLearningTask.From(t)).ToList();
        }
        catch (RpcException e)
        {
            throw TraduzirAprendizado(e);
        }
    }

    /// <summary>O detalhe de uma tarefa (rpc <c>Tarefa</c>): resumo, curva e últimas decisões com o retorno do modbridge.</summary>
    /// <param name="task">A tarefa.</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    /// <param name="ct">Cancela a chamada.</param>
    /// <exception cref="LlmException">Tarefa inexistente, motor sem o aprendizado ou outro erro.</exception>
    public async Task<LlmLearningTaskDetail> GetLearningTaskAsync(string task, string? model = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            var r = await grpc.TarefaAsync(PedidoDaTarefa(task, model), cancellationToken: ct).ConfigureAwait(false);
            return LlmLearningTaskDetail.From(r);
        }
        catch (RpcException e)
        {
            throw TraduzirAprendizado(e);
        }
    }

    /// <summary>Zera o aprendizado de uma tarefa no motor (rpc <c>ZerarTarefa</c>); o modelo de linguagem não muda.</summary>
    /// <param name="task">A tarefa.</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    /// <param name="ct">Cancela a chamada.</param>
    public async Task ResetLearningTaskAsync(string task, string? model = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            await grpc.ZerarTarefaAsync(PedidoDaTarefa(task, model), cancellationToken: ct).ConfigureAwait(false);
        }
        catch (RpcException e)
        {
            throw TraduzirAprendizado(e);
        }
    }

    /// <summary>
    /// O arquivo de uma tarefa (rpc <c>ExportarTarefa</c>), para pontos de restauração; volta com
    /// <see cref="ImportLearningTaskAsync"/>. O conteúdo é opaco (formato do motor).
    /// </summary>
    /// <param name="task">A tarefa.</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    /// <param name="ct">Cancela a chamada.</param>
    /// <remarks>Nota: o cliente aceita respostas de até 16 MB (como os outros rpcs).</remarks>
    public async Task<LlmLearningTaskFile> ExportLearningTaskAsync(string task, string? model = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            var r = await grpc.ExportarTarefaAsync(PedidoDaTarefa(task, model), cancellationToken: ct).ConfigureAwait(false);
            return new LlmLearningTaskFile(r.Modelo, r.Tarefa, r.Conteudo.ToByteArray());
        }
        catch (RpcException e)
        {
            throw TraduzirAprendizado(e);
        }
    }

    /// <summary>Restaura o arquivo de uma tarefa (rpc <c>ImportarTarefa</c>), vindo de <see cref="ExportLearningTaskAsync"/>.</summary>
    /// <param name="task">A tarefa (pode ser outra que a exportada: o motor grava com este nome).</param>
    /// <param name="content">O conteúdo exportado, sem mexer.</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    /// <param name="ct">Cancela a chamada.</param>
    public async Task ImportLearningTaskAsync(string task, byte[] content, string? model = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        ArgumentNullException.ThrowIfNull(content);
        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            var arquivo = new ArquivoTarefa { Modelo = ResolverModelo(model), Tarefa = task, Conteudo = ByteString.CopyFrom(content) };
            await grpc.ImportarTarefaAsync(arquivo, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (RpcException e)
        {
            throw TraduzirAprendizado(e);
        }
    }

    /// <summary>
    /// Manda recompensas novas por decisão e o motor reaprende a camada da tarefa a partir delas (rpc
    /// <c>Reprocessar</c>) — o usuário mudou um impacto. Decisões não listadas mantêm a recompensa que tinham.
    /// </summary>
    /// <param name="task">A tarefa.</param>
    /// <param name="rewards">As recompensas recalculadas.</param>
    /// <param name="model">Modelo; nulo/vazio = <see cref="LlmOptions.Model"/> (vazio = o padrão do motor).</param>
    /// <param name="ct">Cancela a chamada.</param>
    public async Task ReprocessAsync(string task, IReadOnlyList<LlmReprocessItem> rewards, string? model = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(task);
        ArgumentNullException.ThrowIfNull(rewards);
        var pedido = new PedidoReprocessar { Modelo = ResolverModelo(model), Tarefa = task };
        foreach (var item in rewards)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.DecisionId)) continue;
            var nova = new NovaRecompensa { DecisaoId = item.DecisionId, Recompensa = (float)item.Reward };
            foreach (var p in item.Parts ?? [])
            {
                if (p is not null) nova.Partes.Add(LlmLearningConversion.PartToProto(p));
            }

            pedido.Recompensas.Add(nova);
        }

        var grpc = await ConectarAsync(ct).ConfigureAwait(false);
        try
        {
            await grpc.ReprocessarAsync(pedido, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (RpcException e)
        {
            throw TraduzirAprendizado(e);
        }
    }

    // ─── auxiliares ────────────────────────────────────────────────────────────────────────────

    private PedidoTarefa PedidoDaTarefa(string task, string? model) => new() { Modelo = ResolverModelo(model), Tarefa = task };

    /// <summary>
    /// Como <see cref="Traduzir"/>, mas <c>Unimplemented</c> aqui é o motor sem os rpcs do aprendizado (versão 1), não
    /// "sem suporte a mídia".
    /// </summary>
    private LlmException TraduzirAprendizado(RpcException e) => e.StatusCode == StatusCode.Unimplemented
        ? new LlmException("Este motor-llm não tem o aprendizado do nível 2 (versão 2 do contrato): atualize o EvMachMotorLLM.", CodigoErro.PedidoInvalido, e)
        : Traduzir(e);

    private static void ValidarOpcoes(IReadOnlyList<LlmChoiceOption> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count < 2)
        {
            throw new ArgumentException("O Escolher precisa de 2 opções ou mais.", nameof(options));
        }

        var nomes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in options)
        {
            if (o is null || string.IsNullOrWhiteSpace(o.Name))
            {
                throw new ArgumentException("Toda opção do Escolher precisa de nome.", nameof(options));
            }

            if (!nomes.Add(o.Name))
            {
                throw new ArgumentException($"Opção repetida no Escolher: \"{o.Name}\".", nameof(options));
            }
        }
    }

    private static TimeSpan Restante(TimeSpan prazo, long inicio)
    {
        var resta = prazo - Stopwatch.GetElapsedTime(inicio);
        return resta < TimeSpan.Zero ? TimeSpan.Zero : resta;
    }

    private static int DecorridoMs(long inicio) => (int)Math.Min(int.MaxValue, Stopwatch.GetElapsedTime(inicio).TotalMilliseconds);

    /// <summary>Observa a falha de uma tarefa abandonada (não vira exceção não observada).</summary>
    private static void Observar(Task tarefa) =>
        _ = tarefa.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static void Avisar(Action<string>? log, string mensagem)
    {
        if (log is null) return;
        try
        {
            log(mensagem);
        }
        catch (Exception)
        {
            // quem loga não derruba quem reporta
        }
    }
}
