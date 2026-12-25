using Grpc.Core;
using MotorLlm.Protocolo.V1;

namespace ModBridge.Testing;

/// <summary>O serviço gRPC <c>motorllm.v1.Motor</c> do <see cref="FakeMotor"/> (só repassa ao estado do motor falso).</summary>
internal sealed partial class FakeMotorService(FakeMotor motor) : Motor.MotorBase
{
    public override Task Canal(IAsyncStreamReader<DoCliente> requestStream, IServerStreamWriter<DoMotor> responseStream, ServerCallContext context) =>
        motor.RunChannelAsync(requestStream, responseStream, context);

    public override Task Gerar(PedidoGerar request, IServerStreamWriter<EventoGeracao> responseStream, ServerCallContext context) =>
        motor.GenerateOneShotAsync(request, responseStream, context);

    public override Task<ListaModelos> Modelos(Vazio request, ServerCallContext context) =>
        Task.FromResult(motor.ListModels());

    public override Task Carregar(PedidoCarregar request, IServerStreamWriter<ProgressoCarga> responseStream, ServerCallContext context) =>
        motor.LoadAsync(request, responseStream, context);

    public override Task<Vazio> Descarregar(PedidoDescarregar request, ServerCallContext context) =>
        motor.UnloadAsync(request);

    public override Task<EstadoMotor> Saude(Vazio request, ServerCallContext context) =>
        Task.FromResult(motor.Health());

    // nível 2 (proposta v2): FakeMotor.Learning.cs

    public override Task<ListaTarefas> Tarefas(Vazio request, ServerCallContext context) =>
        Task.FromResult(motor.ListTasks());

    public override Task<DetalheTarefa> Tarefa(PedidoTarefa request, ServerCallContext context) =>
        Task.FromResult(motor.TaskDetail(request));

    public override Task<Vazio> ZerarTarefa(PedidoTarefa request, ServerCallContext context) =>
        Task.FromResult(motor.ResetTask(request));

    public override Task<ArquivoTarefa> ExportarTarefa(PedidoTarefa request, ServerCallContext context) =>
        Task.FromResult(motor.ExportTask(request));

    public override Task<Vazio> ImportarTarefa(ArquivoTarefa request, ServerCallContext context) =>
        Task.FromResult(motor.ImportTask(request));

    public override Task<Vazio> Reprocessar(PedidoReprocessar request, ServerCallContext context) =>
        Task.FromResult(motor.Reprocess(request));

    // modelos online (v3) e modelos 3D (v4): FakeMotor.Meshes.cs

    public override Task<EstadoOnline> Online(Vazio request, ServerCallContext context) => Task.FromResult(motor.Online());

    public override Task<Estado3d> Modelos3d(Vazio request, ServerCallContext context) => Task.FromResult(motor.MeshProviders());

    public override Task<Custo3d> Estimar3d(Pedido3d request, ServerCallContext context) => Task.FromResult(motor.MeshCost(request));

    public override Task Gerar3d(Pedido3d request, IServerStreamWriter<Tarefa3d> responseStream, ServerCallContext context) =>
        motor.GenerateMeshAsync(request, responseStream, context);

    public override Task Aperfeicoar3d(PedidoTarefas3d request, IServerStreamWriter<Tarefa3d> responseStream, ServerCallContext context) =>
        motor.RefineMeshAsync(request.Id, responseStream, context);

    public override Task Otimizar3d(PedidoOtimizar3d request, IServerStreamWriter<Tarefa3d> responseStream, ServerCallContext context) =>
        motor.OptimizeMeshAsync(request, responseStream, context);

    public override Task<ListaTarefas3d> Tarefas3d(PedidoTarefas3d request, ServerCallContext context) => Task.FromResult(motor.ListMeshes(request.Id));

    public override Task<Vazio> Cancelar3d(PedidoTarefas3d request, ServerCallContext context) => Task.FromResult(motor.CancelMesh(request.Id));

    public override Task Arquivo3d(PedidoArquivo3d request, IServerStreamWriter<PedacoArquivo> responseStream, ServerCallContext context) =>
        FakeMotor.MeshFileAsync(responseStream);

    // vídeo → animação (v9): FakeMotor.Motion.cs

    public override Task<ListaModelosMovimento> ModelosMovimento(Vazio request, ServerCallContext context) => Task.FromResult(motor.MotionModels());

    public override Task ExtrairMovimento(PedidoMovimento request, IServerStreamWriter<TarefaMovimento> responseStream, ServerCallContext context) =>
        motor.ExtractMotionAsync(request, responseStream, context);

    public override Task<ListaTarefasMovimento> TarefasMovimento(PedidoTarefasMovimento request, ServerCallContext context) =>
        Task.FromResult(motor.ListMotions(request.Id));

    public override Task<Vazio> CancelarMovimento(PedidoTarefasMovimento request, ServerCallContext context) =>
        Task.FromResult(motor.CancelMotion(request.Id));

    public override Task ArquivoMovimento(PedidoArquivoMovimento request, IServerStreamWriter<PedacoArquivo> responseStream, ServerCallContext context) =>
        FakeMotor.MeshFileAsync(responseStream);
}
