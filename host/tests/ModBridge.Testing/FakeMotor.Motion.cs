using Grpc.Core;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Testing;

// Vídeo → animação (versão 9 do contrato): um modelo só. Nada é extraído: a tarefa termina na hora com um .glb de mentira, ou espera
// o CancelarMovimento com HoldMotion.
public sealed partial class FakeMotor
{
    private readonly List<PedidoMovimento> _motionRequests = [];
    private readonly Dictionary<string, (TarefaMovimento Task, TaskCompletionSource Cancelled)> _motionTasks = new(StringComparer.Ordinal);

    /// <summary>A versão do contrato que <c>Saude</c> informa. Abaixo de 9, os rpcs de movimento não existem.</summary>
    public uint ProtocolVersion { get; set; } = 1;

    /// <summary>O modelo de movimento está baixado.</summary>
    public bool MotionReady { get; set; } = true;

    /// <summary>A extração só termina com <c>CancelarMovimento</c>.</summary>
    public bool HoldMotion { get; set; }

    /// <summary>Os <c>ExtrairMovimento</c> aceitos, na ordem (cópia).</summary>
    public IReadOnlyList<PedidoMovimento> MotionRequests
    {
        get
        {
            lock (_gate) return _motionRequests.ToList();
        }
    }

    internal ListaModelosMovimento MotionModels()
    {
        RequireMotion();
        return new ListaModelosMovimento { Modelos = { new ModeloMovimento { Id = "gem-x", Nome = "GEM-X", Pronto = MotionReady, SegundosMax = 20 } } };
    }

    internal async Task ExtractMotionAsync(PedidoMovimento request, IServerStreamWriter<TarefaMovimento> output, ServerCallContext context)
    {
        RequireMotion();
        if (!MotionReady)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "falta o modelo"), new Metadata { { "motivo", "modelo_ausente" } });
        }

        var task = new TarefaMovimento { Id = $"mov-{Interlocked.Increment(ref _nextId)}", Modelo = "gem-x", Nome = request.Nome, Fps = request.Fps == 0 ? 30 : request.Fps, Estado = "na_fila" };
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _motionRequests.Add(request.Clone());
            _motionTasks[task.Id] = (task, cancelled);
        }

        await output.WriteAsync(task.Clone()).ConfigureAwait(false);
        task.Estado = "gerando";
        task.Progresso = 0.5f;
        await output.WriteAsync(task.Clone()).ConfigureAwait(false);
        if (HoldMotion)
        {
            await cancelled.Task.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            task.Estado = "cancelada";
        }
        else
        {
            task.Estado = "pronta";
            task.Quadros = 60;
            task.Confianca = 0.4f;
            task.Arquivos.Add("movimento.glb");
        }

        await output.WriteAsync(task.Clone()).ConfigureAwait(false);
    }

    internal ListaTarefasMovimento ListMotions(string id)
    {
        RequireMotion();
        lock (_gate) return new ListaTarefasMovimento { Tarefas = { _motionTasks.Values.Select(t => t.Task.Clone()).Where(t => id.Length == 0 || t.Id == id).Reverse() } };
    }

    internal Vazio CancelMotion(string id)
    {
        lock (_gate)
        {
            if (_motionTasks.TryGetValue(id, out var task) && task.Cancelled.TrySetResult()) return new Vazio();
        }

        throw new RpcException(new Status(StatusCode.NotFound, "não existe"));
    }

    private void RequireMotion()
    {
        if (ProtocolVersion < 9) throw new RpcException(new Status(StatusCode.Unimplemented, ""));
    }
}
