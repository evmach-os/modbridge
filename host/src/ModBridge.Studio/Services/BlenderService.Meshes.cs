using System.Collections.Concurrent;
using System.IO;
using ModBridge.Authoring;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Blender;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

// "Gerar modelo 3D" (blender/mesh*): objetos pelo motor-llm, no painel ou a pedido da IA. A geração corre fora do portão do
// Blender (dá para continuar modelando); só a importação espera a vez. As portas do aceite e do gasto estão em MeshGenerator.
internal sealed partial class BlenderService
{
    private const long MaxImageBytes = 40L << 20;

    private readonly MeshGenerator _meshes;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<MeshOrder?>> _meshAsking = new();
    private Generation? _generating;
    private MeshProgress? _meshProgress;

    private void HandleMeshes()
    {
        _rpc.Handle<MeshStatusDto>("blender/meshStatus", ct => AuthoringErrors.Run(async () =>
        {
            var status = await _meshes.StatusAsync(ct);
            return new MeshStatusDto(status.ConsentAccepted, status.Providers, status.Ready
                .Select(t => new MeshReadyDto(t.Id, t.Provider, t.Prompt, t.Triangles, t.Provider == MeshGenerator.Local ? "sem custo" : MeshGenerator.CostText(t.Cost), t.Model, t.CanRefine, t.IsRefined,
                    t.CanOptimize,
                    t.Optimization is { } o ? new MeshLightDto(o.Use.ToString().ToLowerInvariant(), o.Similarity, o.TrianglesBefore) : null))
                .ToList(), status.Default);
        }));
        _rpc.Handle<MeshOrderDto, MeshCostDto>("blender/meshEstimate", (p, ct) => AuthoringErrors.Run(async () =>
        {
            // A imagem não entra na estimativa: basta saber que há uma.
            var cost = await _meshes.EstimateAsync(ToOrder(p, string.IsNullOrWhiteSpace(p.ImagePath) ? null : []), ct);
            return new MeshCostDto(MeshGenerator.CostText(cost), cost);
        }));
        _rpc.Handle<MeshOrderDto, MeshResultDto>("blender/meshGenerate", (p, _) => AuthoringErrors.Run(() => GenerateMeshAsync(p)));
        _rpc.Handle<MeshTaskParams, MeshResultDto>("blender/meshRefine", (p, _) => AuthoringErrors.Run(() => DeriveMeshAsync(
            (progress, ct) => _meshes.RefineAsync(p.TaskId, progress, ct),
            "Modelo 3D aperfeiçoado neste computador",
            "A peça aperfeiçoada está em \"Gerados\", ao lado da original: importe ou salve em arquivo.")));
        _rpc.Handle<MeshOptimizeParams, MeshResultDto>("blender/meshOptimize", (p, _) => AuthoringErrors.Run(() => DeriveMeshAsync(
            (progress, ct) => _meshes.OptimizeAsync(
                p.TaskId, Enum.TryParse<Llm.Llm3DUse>(p.Use, ignoreCase: true, out var use) ? use : Llm.Llm3DUse.Normal, progress, ct),
            "Modelo 3D otimizado para jogo",
            "A versão leve está em \"Gerados\", ao lado da original: importe ou salve em arquivo.")));
        _rpc.Handle<BlenderStateDto>("blender/meshCancel", _ => AuthoringErrors.Run(() =>
        {
            _generating?.Cancel();
            return StateAsync();
        }));
        _rpc.Handle<MeshTaskParams, MeshResultDto>("blender/meshImport", (p, ct) => AuthoringErrors.Run(async () =>
        {
            RequireLink();
            return await PlaceAsync(await _meshes.FetchAsync(p.TaskId, ct), p.Placement);
        }));
        _rpc.Handle<MeshTaskParams, MeshResultDto>("blender/meshSave", (p, ct) => AuthoringErrors.Run(async () =>
        {
            if (string.IsNullOrWhiteSpace(p.Path) || !p.Path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            {
                throw new AuthoringException("Escolha um arquivo .glb.");
            }

            var mesh = await _meshes.FetchAsync(p.TaskId, ct);
            try
            {
                // O diálogo do Windows já perguntou se substitui um arquivo que existe.
                await Task.Run(() => File.Copy(mesh.File, p.Path, overwrite: true), ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new AuthoringException($"Não deu para salvar: {ex.Message}", ex);
            }

            return new MeshResultDto(true, $"Salvo em {p.Path}", mesh.TaskId, await StateAsync());
        }));
        _rpc.Handle<MeshAnswerParams, object?>("blender/meshAnswer", (p, _) => AuthoringErrors.Run(async () =>
        {
            if (_meshAsking.TryGetValue(p.Id, out var answer))
            {
                // Um pedido inválido volta como erro para o diálogo, e a pergunta continua aberta.
                answer.TrySetResult(p.Order is null ? null : ToOrder(p.Order, await ReadImageAsync(p.Order.ImagePath)));
                _meshAsking.TryRemove(p.Id, out var _);
            }

            return (object?)null;
        }));
    }

    private static MeshOrder ToOrder(MeshOrderDto p, byte[]? image) =>
        new(p.Provider, p.Model, p.Prompt, image, p.HighQuality, p.PaidConfirmed, p.ShownCost, p.Placement);

    private static async Task<byte[]?> ReadImageAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp"))
        {
            throw new AuthoringException("Use uma imagem PNG, JPEG ou WebP.");
        }

        try
        {
            return new FileInfo(path).Length <= MaxImageBytes
                ? await File.ReadAllBytesAsync(path)
                : throw new AuthoringException("A imagem passa de 40 MB.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AuthoringException($"Não deu para ler a imagem: {ex.Message}", ex);
        }
    }

    private async Task<MeshResultDto> GenerateMeshAsync(MeshOrderDto p)
    {
        var order = ToOrder(p, await ReadImageAsync(p.ImagePath));
        GeneratedMesh mesh;
        try
        {
            mesh = await RunMeshAsync(order, CancellationToken.None);
        }
        catch (OperationCanceledException ex)
        {
            _rpc.Notify("blender/step", new AgentStep("status", ex.Message));
            return new MeshResultDto(false, ex.Message, null, await StateAsync());
        }

        if (_link is not { IsConnected: true })
        {
            const string Text = "O modelo está pronto em \"Gerados\": salve em arquivo, ou conecte o Blender e importe.";
            _rpc.Notify("blender/step", new AgentStep("done", Text));
            return new MeshResultDto(false, Text, mesh.TaskId, await StateAsync());
        }

        try
        {
            return await PlaceAsync(mesh, order.Placement);
        }
        catch (AuthoringException ex)
        {
            throw new AuthoringException($"O modelo foi gerado e está em \"Gerados\", mas não entrou no Blender: {ex.Message}", ex);
        }
    }

    /// <summary>A peça nova fica em "Gerados": a original pode já estar na cena, então nada é importado sozinho.</summary>
    private async Task<MeshResultDto> DeriveMeshAsync(
        Func<Action<MeshProgress>, CancellationToken, Task<GeneratedMesh>> work, string done, string message)
    {
        try
        {
            var mesh = await RunMeshAsync(
                "neste computador", work, _ => done, CancellationToken.None);
            _rpc.Notify("blender/step", new AgentStep("done", message));
            return new MeshResultDto(true, message, mesh.TaskId, await StateAsync());
        }
        catch (OperationCanceledException ex)
        {
            _rpc.Notify("blender/step", new AgentStep("status", ex.Message));
            return new MeshResultDto(false, ex.Message, null, await StateAsync());
        }
    }

    private Task<GeneratedMesh> RunMeshAsync(MeshOrder order, CancellationToken ct) => RunMeshAsync(
        order.IsPaid ? order.Provider : "neste computador",
        (progress, stop) => _meshes.GenerateAsync(order, progress, stop),
        mesh => order.IsPaid ? $"Modelo 3D gerado por {order.Provider} ({MeshGenerator.CostText(mesh.Cost)})" : "Modelo 3D gerado neste computador",
        ct);

    /// <summary>Uma geração por vez, com o andamento na tela.</summary>
    private async Task<GeneratedMesh> RunMeshAsync(
        string where, Func<Action<MeshProgress>, CancellationToken, Task<GeneratedMesh>> work, Func<GeneratedMesh, string> done, CancellationToken ct)
    {
        using var generation = new Generation(where, ct);
        if (Interlocked.CompareExchange(ref _generating, generation, null) is not null)
        {
            throw new AuthoringException("Já há um modelo 3D sendo gerado: espere ou cancele.");
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Progress(new MeshProgress("Começando", null));
            var mesh = await work(Progress, generation.Token);
            _rpc.Notify("blender/step", new AgentStep(
                "tool", done(mesh), mesh.File, true, watch.ElapsedMilliseconds));
            return mesh;
        }
        finally
        {
            _generating = null;
            _meshProgress = null;
            _rpc.Notify("blender/changed", null);
        }

        void Progress(MeshProgress progress)
        {
            _meshProgress = progress;
            _rpc.Notify("blender/meshProgress", progress);
        }
    }

    private async Task<MeshResultDto> PlaceAsync(GeneratedMesh mesh, MeshPlacement? placement)
    {
        var link = RequireLink();
        var done = await ExclusiveAsync(async ct =>
        {
            await MeshGenerator.ImportAsync(link, mesh, placement, ct);
            return true;
        }, wait: true);
        var text = !done
            ? "A importação foi interrompida; o modelo continua em \"Gerados\"."
            : string.IsNullOrEmpty(placement?.Bone)
                ? "O modelo está no Blender, solto na cena. Desfazer tira."
                : "O modelo está no Blender, preso ao osso escolhido. Desfazer tira.";
        _rpc.Notify("blender/step", new AgentStep("done", text, Ok: done));
        return new MeshResultDto(done, text, mesh.TaskId, await StateAsync());
    }

    /// <summary>A ferramenta da IA, só se o motor tem algum gerador pronto. Cada malha passa pela decisão do usuário.</summary>
    private async Task<BlenderMeshTool?> MeshToolAsync(CancellationToken ct)
    {
        try
        {
            return (await _meshes.StatusAsync(ct)).Providers.Any(p => p.IsReady) ? new BlenderMeshTool(AskMeshAsync, RunMeshAsync) : null;
        }
        catch (AuthoringException)
        {
            return null; // motor antigo ou fechado: a conversa dá o erro dela
        }
    }

    private async Task<MeshOrder?> AskMeshAsync(MeshAsk ask, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextAsk);
        var answer = new TaskCompletionSource<MeshOrder?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _meshAsking[id] = answer;
        _rpc.Notify("blender/meshAsk", new MeshAskDto(id, ask.Description, ask.Placement));
        try
        {
            await using var stop = ct.Register(() => answer.TrySetCanceled(ct));
            return await answer.Task;
        }
        finally
        {
            _meshAsking.TryRemove(id, out var _);
            _rpc.Notify("blender/meshAskClosed", new { id });
        }
    }

    /// <summary>A geração em andamento.</summary>
    private sealed class Generation(string provider, CancellationToken outer) : IDisposable
    {
        private readonly CancellationTokenSource _source = CancellationTokenSource.CreateLinkedTokenSource(outer);

        public string Provider { get; } = provider;

        public CancellationToken Token => _source.Token;

        public void Cancel() => TryCancel(_source);

        public void Dispose() => _source.Dispose();
    }
}
