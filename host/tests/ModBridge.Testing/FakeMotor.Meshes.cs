using Google.Protobuf;
using Grpc.Core;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Testing;

// Modelos 3D (versão 4 do contrato): "local" (imagem → 3D, sem aceite nem custo) e "tripo" (pago, com o aceite e chave).
// Nada é gerado: a tarefa termina na hora com um .glb de mentira, ou espera o Cancelar3d com HoldMesh.
public sealed partial class FakeMotor
{
    private readonly List<Pedido3d> _meshRequests = [];
    private readonly Dictionary<string, (Tarefa3d Task, TaskCompletionSource Cancelled)> _meshTasks = new(StringComparer.Ordinal);

    /// <summary>O custo que o "tripo" informa, em dólares.</summary>
    public double MeshUsd { get; set; } = 0.40;

    /// <summary>A versão do texto do aceite. <see cref="OnlineAccepted"/> diz se ESTA versão foi aceita.</summary>
    public uint ConsentVersion { get; set; } = 2;

    /// <summary>A geração só termina com <c>Cancelar3d</c>.</summary>
    public bool HoldMesh { get; set; }

    /// <summary>Os <c>Gerar3d</c> aceitos, na ordem (cópia).</summary>
    public IReadOnlyList<Pedido3d> MeshRequests
    {
        get
        {
            lock (_gate) return _meshRequests.ToList();
        }
    }

    internal EstadoOnline Online() => new()
    {
        Consentimento = new Consentimento { Aceito = OnlineAccepted, VersaoTexto = ConsentVersion, Titulo = "Aceite", Texto = "Os dados saem do computador." },
    };

    internal Estado3d MeshProviders() => new()
    {
        ConsentimentoAceito = OnlineAccepted,
        Provedores =
        {
            new Provedor3d { Id = "tripo", Nome = "Tripo", Pronto = true, Aviso = "pago", Modelos = { new Modelo3d { Id = "v3.5", Texto = true, Imagem = true } } },
            new Provedor3d { Id = "local", Nome = "Neste computador", Pronto = true, Aviso = "local", Modelos = { new Modelo3d { Id = "triposr", Imagem = true } } },
        },
    };

    internal Custo3d MeshCost(Pedido3d request) => request.Provedor == "local" ? new Custo3d() : new Custo3d { Usd = MeshUsd, Origem = "tabela" };

    /// <summary>Como no motor: só uma peça local pronta, e o resultado não se aperfeiçoa de novo.</summary>
    internal Task RefineMeshAsync(string id, IServerStreamWriter<Tarefa3d> output, ServerCallContext context)
    {
        lock (_gate)
        {
            if (!_meshTasks.TryGetValue(id, out var original) || !original.Task.PodeAperfeicoar)
                throw new RpcException(new Status(StatusCode.InvalidArgument, "só dá para aperfeiçoar uma peça pronta"));
        }

        return GenerateMeshAsync(new Pedido3d { Tipo = Tipo3d.Textura, Provedor = "local", Modelo = "trellis2-1024" }, output, context, refined: true);
    }

    /// <summary>Como no motor: de uma peça pronta ou de um arquivo; o modelo diz quem fez a original.</summary>
    internal Task OptimizeMeshAsync(PedidoOtimizar3d request, IServerStreamWriter<Tarefa3d> output, ServerCallContext context)
    {
        var model = string.Empty;
        lock (_gate)
        {
            if (request.Id.Length > 0)
            {
                if (!_meshTasks.TryGetValue(request.Id, out var original) || !original.Task.PodeOtimizar)
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "só dá para otimizar uma peça pronta"));
                model = original.Task.Provedor == "local" ? original.Task.Modelo : $"{original.Task.Provedor}:{original.Task.Modelo}";
            }
        }

        return GenerateMeshAsync(
            new Pedido3d { Tipo = Tipo3d.Otimizar, Provedor = "local", Modelo = model, Prompt = request.Nome }, output, context,
            optimized: new Otimizacao3d { Uso = request.Uso, Alcancou = true, Imagem = 0.996f, Contorno = 0.997f, AntesTriangulos = 293_512 });
    }

    internal async Task GenerateMeshAsync(
        Pedido3d request, IServerStreamWriter<Tarefa3d> output, ServerCallContext context, bool refined = false, Otimizacao3d? optimized = null)
    {
        if (request.Provedor != "local" && !OnlineAccepted)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "sem o aceite"), new Metadata { { "motivo", "consentimento_online" } });
        }

        var task = new Tarefa3d { Id = $"3d-{Interlocked.Increment(ref _nextId)}", Tipo = request.Tipo, Provedor = request.Provedor, Modelo = request.Modelo, Prompt = request.Prompt, Estado = "na_fila", Aperfeicoada = refined };
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _meshRequests.Add(request.Clone());
            _meshTasks[task.Id] = (task, cancelled);
        }

        await output.WriteAsync(task.Clone()).ConfigureAwait(false);
        task.Estado = "gerando";
        task.Progresso = 0.5f;
        await output.WriteAsync(task.Clone()).ConfigureAwait(false);
        if (HoldMesh)
        {
            await cancelled.Task.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            task.Estado = "cancelada";
            task.Erro = "o provedor segue gerando e pode cobrar";
        }
        else
        {
            task.Estado = "pronta";
            task.PodeAperfeicoar = request.Provedor == "local" && !refined && optimized is null;
            task.PodeOtimizar = optimized is null;
            task.Otimizacao = optimized;
            task.Arquivos.Add("modelo.glb");
            task.Triangulos = 12;
            task.Custo = request.Provedor == "local" ? null : MeshCost(request);
        }

        await output.WriteAsync(task.Clone()).ConfigureAwait(false);
    }

    internal ListaTarefas3d ListMeshes(string id)
    {
        lock (_gate) return new ListaTarefas3d { Tarefas = { _meshTasks.Values.Select(t => t.Task.Clone()).Where(t => id.Length == 0 || t.Id == id).Reverse() } };
    }

    internal Vazio CancelMesh(string id)
    {
        lock (_gate)
        {
            if (_meshTasks.TryGetValue(id, out var task) && task.Cancelled.TrySetResult()) return new Vazio();
        }

        throw new RpcException(new Status(StatusCode.NotFound, "não existe"));
    }

    internal static Task MeshFileAsync(IServerStreamWriter<PedacoArquivo> output) =>
        output.WriteAsync(new PedacoArquivo { Dados = ByteString.CopyFromUtf8("glTF" + new string('x', 40)), Total = 44 });
}
