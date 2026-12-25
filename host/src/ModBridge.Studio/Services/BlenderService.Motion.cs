using System.IO;
using System.Text.Json;
using ModBridge.Authoring;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Blender;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

// "Animação de vídeo" (blender/motion*): o motor-llm extrai o movimento e o add-on o põe na armadura escolhida. A extração corre
// fora do portão do Blender, como a geração 3D; só a aplicação espera a vez. As regras estão em MotionExtractor.
internal sealed partial class BlenderService
{
    private readonly MotionExtractor _motions;
    private Generation? _extracting;
    private MeshProgress? _motionProgress;

    /// <summary>Serve ao painel o vídeo escolhido, para marcar a pessoa e o trecho (nulo = sem prévia).</summary>
    public VideoPreview? VideoPreview { get; set; }

    private void HandleMotions()
    {
        _rpc.Handle<MotionStatusDto>("blender/motionStatus", ct => AuthoringErrors.Run(async () =>
        {
            var status = await _motions.StatusAsync(ct);
            return new MotionStatusDto(
                status.Supported,
                status.Notice,
                status.Models.Select(m => new MotionModelDto(m.Id, m.Name, m.Description, m.IsReady, m.TracksHands, m.MaxSeconds, m.License)).ToList(),
                status.Ready.Select(t => new MotionReadyDto(t.Id, t.Name, t.Seconds, t.Fps, t.Confidence, MotionExtractor.ConfidenceWarning(t.Confidence))).ToList());
        }));
        _rpc.Handle<BlenderPathParams, MotionVideoDto>("blender/motionVideo", (p, _) => AuthoringErrors.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(p.Path))
            {
                VideoPreview?.Clear();
                return Task.FromResult(new MotionVideoDto(null));
            }

            if (!MotionExtractor.IsVideo(p.Path) || !File.Exists(p.Path))
            {
                throw new AuthoringException("Use um vídeo MP4 ou WebM que exista neste computador.");
            }

            return Task.FromResult(new MotionVideoDto(VideoPreview?.Share(p.Path)));
        }));
        _rpc.Handle<MotionExtractParams, MotionResultDto>("blender/motionExtract", (p, _) => AuthoringErrors.Run(() => ExtractMotionAsync(p)));
        _rpc.Handle<BlenderStateDto>("blender/motionCancel", _ => AuthoringErrors.Run(() =>
        {
            _extracting?.Cancel();
            return StateAsync();
        }));
        _rpc.Handle<MotionTaskParams, MotionResultDto>("blender/motionApply", (p, ct) => AuthoringErrors.Run(async () =>
        {
            RequireLink();
            return await ApplyMotionAsync(await _motions.FetchAsync(p.TaskId, ct), p.Armature, p.InPlace);
        }));
        _rpc.Handle<MotionTaskParams, MotionResultDto>("blender/motionSave", (p, ct) => AuthoringErrors.Run(async () =>
        {
            if (string.IsNullOrWhiteSpace(p.Path) || !p.Path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            {
                throw new AuthoringException("Escolha um arquivo .glb.");
            }

            var motion = await _motions.FetchAsync(p.TaskId, ct);
            try
            {
                // O diálogo do Windows já perguntou se substitui um arquivo que existe.
                await Task.Run(() => File.Copy(motion.File, p.Path, overwrite: true), ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new AuthoringException($"Não deu para salvar: {ex.Message}", ex);
            }

            return new MotionResultDto(true, $"Salvo em {p.Path}", motion.TaskId, null, await StateAsync());
        }));
    }

    /// <summary>Extrai e, se o usuário escolheu uma armadura no pedido, já aplica nela.</summary>
    private async Task<MotionResultDto> ExtractMotionAsync(MotionExtractParams p)
    {
        using var extraction = new Generation("neste computador", CancellationToken.None);
        if (Interlocked.CompareExchange(ref _extracting, extraction, null) is not null)
        {
            throw new AuthoringException("Já há um movimento sendo extraído: espere ou cancele.");
        }

        ExtractedMotion? motion = null;
        var cancelled = string.Empty;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Progress(new MeshProgress("Começando", null));
            motion = await _motions.ExtractAsync(p.Order, Progress, extraction.Token);
        }
        catch (OperationCanceledException ex)
        {
            cancelled = ex.Message;
        }
        finally
        {
            (_extracting, _motionProgress) = (null, null);
            _rpc.Notify("blender/changed", null);
        }

        if (motion is null)
        {
            _rpc.Notify("blender/step", new AgentStep("status", cancelled));
            return new MotionResultDto(false, cancelled, null, null, await StateAsync());
        }

        var warning = MotionExtractor.ConfidenceWarning(motion.Confidence);
        _rpc.Notify("blender/step", new AgentStep("tool", $"Movimento extraído: {motion.Name}", warning ?? motion.File, true, watch.ElapsedMilliseconds));
        if (!p.Apply || _link is not { IsConnected: true })
        {
            var text = p.Apply
                ? "O movimento está pronto, mas o Blender não está conectado: aplique-o em \"Movimentos\"."
                : "O movimento está em \"Movimentos\": aplique ou salve em arquivo.";
            _rpc.Notify("blender/step", new AgentStep("done", text));
            return new MotionResultDto(!p.Apply, text, motion.TaskId, null, await StateAsync());
        }

        try
        {
            return await ApplyMotionAsync(motion, p.Armature, inPlace: false); // o motor já tirou o deslocamento, se foi pedido
        }
        catch (AuthoringException ex)
        {
            throw new AuthoringException($"O movimento foi extraído e está em \"Movimentos\", mas não entrou no Blender. {ex.Message}", ex);
        }

        void Progress(MeshProgress progress)
        {
            _motionProgress = progress;
            _rpc.Notify("blender/motionProgress", progress);
        }
    }

    private async Task<MotionResultDto> ApplyMotionAsync(ExtractedMotion motion, string? armature, bool inPlace)
    {
        var link = RequireLink();
        var result = await ExclusiveAsync<JsonElement?>(async ct => await MotionExtractor.ApplyAsync(link, motion, armature, inPlace, ct), wait: true);
        if (result is not { } done)
        {
            return new MotionResultDto(false, "A aplicação foi interrompida; o movimento continua em \"Movimentos\".", motion.TaskId, null, await StateAsync());
        }

        var (animation, rig) = (Text(done, "animacao"), Text(done, "armadura"));
        foreach (var warning in Texts(done, "avisos").Append(MotionExtractor.ConfidenceWarning(motion.Confidence)).OfType<string>())
        {
            _rpc.Notify("blender/step", new AgentStep("status", $"Atenção: {warning}"));
        }

        var text = $"\"{animation}\" está em {rig}. As outras animações continuam lá; Desfazer tira esta.";
        _rpc.Notify("blender/step", new AgentStep("done", text));
        return new MotionResultDto(true, text, motion.TaskId, animation, await StateAsync());

        static string Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : string.Empty;

        static IEnumerable<string> Texts(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.ToString()).ToList() : [];
    }

    /// <summary>A ferramenta da IA: só os movimentos que já estão prontos no motor.</summary>
    private async Task<BlenderMotionTool?> MotionToolAsync(CancellationToken ct)
    {
        try
        {
            var ready = (await _motions.StatusAsync(ct)).Ready;
            return ready.Count > 0 ? new BlenderMotionTool(ready, _motions.FetchAsync) : null;
        }
        catch (AuthoringException)
        {
            return null; // motor fechado: a conversa dá o erro dela
        }
    }
}
