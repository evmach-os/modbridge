using System.Globalization;
using System.Text.Json;
using ModBridge.Authoring.Agents;
using ModBridge.Llm;

namespace ModBridge.Authoring.Blender;

/// <summary>Um movimento a extrair de um vídeo escolhido pelo usuário.</summary>
/// <param name="VideoPath">O vídeo (MP4 ou WebM) neste computador.</param>
/// <param name="Model">O modelo do motor (vazio = o padrão da função).</param>
/// <param name="StartSeconds">Onde o trecho começa.</param>
/// <param name="Seconds">A duração (0 = até o fim).</param>
/// <param name="Fps">Quadros por segundo da animação (0 = 30).</param>
/// <param name="PersonX">O ponto sobre quem seguir no quadro do início, de 0 a 1 (nulo = a maior pessoa).</param>
/// <param name="PersonY">Idem, de cima para baixo.</param>
/// <param name="InPlace">O personagem anda sem sair do lugar.</param>
/// <param name="FixFeet">Corrige pé que escorrega ou afunda.</param>
/// <param name="Smoothing">0 a 1.</param>
/// <param name="Loop">Emenda o fim no começo.</param>
/// <param name="Name">O nome da animação (vazio = o do arquivo).</param>
public sealed record MotionOrder(
    string VideoPath,
    string? Model = null,
    double StartSeconds = 0,
    double Seconds = 0,
    int Fps = 0,
    double? PersonX = null,
    double? PersonY = null,
    bool InPlace = false,
    bool FixFeet = true,
    double Smoothing = 0,
    bool Loop = false,
    string? Name = null);

/// <summary>Um movimento pronto, guardado em arquivo.</summary>
/// <param name="TaskId">A tarefa no motor (que também guarda o resultado).</param>
/// <param name="File">O <c>.glb</c> com o esqueleto animado.</param>
/// <param name="Name">O nome da animação.</param>
/// <param name="Confidence">0 a 1; baixa = pessoa cortada, longe ou escondida.</param>
public sealed record ExtractedMotion(string TaskId, string File, string Name, double Confidence);

/// <summary>O que o motor tem para extrair movimento.</summary>
/// <param name="Supported">O motor fala o protocolo 9 ou mais novo.</param>
/// <param name="Notice">O que falta, para a tela (vazio = nada).</param>
/// <param name="Models">Os modelos de movimento.</param>
/// <param name="Ready">Os movimentos já extraídos, do mais novo para o mais antigo.</param>
public sealed record MotionStatus(bool Supported, string Notice, IReadOnlyList<LlmMotionModel> Models, IReadOnlyList<LlmMotionTask> Ready);

/// <summary>
/// Vídeo → animação pelo motor-llm, sempre neste computador, e a entrega dela ao Blender aberto. Cancelar manda o motor cancelar a
/// tarefa.
/// </summary>
/// <param name="folder">Onde os <c>.glb</c> baixados ficam.</param>
/// <param name="address">Endereço do motor (nulo = o padrão).</param>
public sealed class MotionExtractor(string folder, Func<string?> address)
{
    /// <summary>A versão do contrato do motor que trouxe o movimento.</summary>
    public const int NeededProtocol = 9;

    /// <summary>O que dizer quando falta o modelo.</summary>
    public const string MissingModel =
        "Falta o modelo que extrai o movimento. Baixe-o no motor-llm, na tela Modelos, aba Animação, e tente de novo.";

    private const string OldMotor =
        "O motor-llm em uso é antigo e não extrai movimento de vídeo. Atualize o motor-llm; o resto do painel continua funcionando.";

    /// <summary>Abaixo disto o resultado costuma sair ruim.</summary>
    private const double LowConfidence = 0.5;

    private static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(20);

    /// <summary>O suporte, os modelos e os movimentos prontos.</summary>
    public Task<MotionStatus> StatusAsync(CancellationToken ct) => WithClientAsync(async client =>
    {
        if ((await client.GetHealthAsync(ct).ConfigureAwait(false)).ProtocolVersion < NeededProtocol)
        {
            return new MotionStatus(false, OldMotor, [], []);
        }

        var models = await client.ListMotionModelsAsync(ct).ConfigureAwait(false);
        var tasks = await client.ListMotionTasksAsync(ct: ct).ConfigureAwait(false);
        return new MotionStatus(true, models.Any(m => m.IsReady) ? string.Empty : MissingModel, models, tasks.Where(t => t.IsReady).Take(30).ToList());
    });

    /// <summary>Extrai, espera e baixa o <c>.glb</c>.</summary>
    /// <exception cref="AuthoringException">Pedido inválido, motor antigo, modelo que falta, ou a extração falhou.</exception>
    /// <exception cref="OperationCanceledException">Cancelada.</exception>
    public Task<ExtractedMotion> ExtractAsync(MotionOrder order, Action<MeshProgress> progress, CancellationToken ct)
    {
        var request = ToRequest(order);
        return WithClientAsync(async client =>
        {
            if ((await client.GetHealthAsync(ct).ConfigureAwait(false)).ProtocolVersion < NeededProtocol)
            {
                throw new AuthoringException(OldMotor);
            }

            var task = await RunAsync(client, request, progress, ct).ConfigureAwait(false);
            progress(new MeshProgress("Baixando a animação", null));
            return await SaveAsync(client, task, CancellationToken.None).ConfigureAwait(false);
        });
    }

    /// <summary>Baixa um movimento que o motor já tem.</summary>
    public Task<ExtractedMotion> FetchAsync(string taskId, CancellationToken ct) => WithClientAsync(async client =>
    {
        var task = (await client.ListMotionTasksAsync(taskId, ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId && t.IsReady)
            ?? throw new AuthoringException("O motor-llm não tem mais este movimento.");
        return await SaveAsync(client, task, ct).ConfigureAwait(false);
    });

    /// <summary>Passa o movimento para uma armadura do Blender aberto (um passo só no desfazer).</summary>
    /// <param name="link">O Blender.</param>
    /// <param name="motion">O movimento.</param>
    /// <param name="armature">O nome da armadura (vazio = a selecionada, ou a única).</param>
    /// <param name="inPlace">Tira o deslocamento.</param>
    /// <param name="ct">Cancela.</param>
    public static async Task<JsonElement> ApplyAsync(BlenderLink link, ExtractedMotion motion, string? armature, bool inPlace, CancellationToken ct)
    {
        try
        {
            return await link.CallAsync(
                "aplicar_movimento",
                new { caminho = motion.File, armadura = armature?.Trim() ?? string.Empty, nome = motion.Name, no_lugar = inPlace },
                ct).ConfigureAwait(false);
        }
        catch (BlenderOperationException ex) when (ex.Code == "desconhecida")
        {
            throw new AuthoringException(
                "O add-on deste Blender é antigo e não aplica movimentos. Instale o add-on de novo pelo painel e reabra o Blender.", ex);
        }
    }

    /// <summary>O que dizer de um resultado pouco confiável (nulo = nada).</summary>
    public static string? ConfidenceWarning(double confidence) => confidence is > 0 and < LowConfidence
        ? string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"Confiança baixa ({confidence:P0}): a pessoa pode estar cortada, longe ou escondida. Confira a animação.")
        : null;

    private static LlmMotionRequest ToRequest(MotionOrder order)
    {
        if (string.IsNullOrWhiteSpace(order.VideoPath) || !Path.IsPathFullyQualified(order.VideoPath) || !File.Exists(order.VideoPath))
        {
            throw new AuthoringException("Escolha um vídeo que exista neste computador.");
        }

        if (!IsVideo(order.VideoPath))
        {
            throw new AuthoringException("Use um vídeo MP4 ou WebM.");
        }

        if (!(order.StartSeconds >= 0) || !(order.Seconds >= 0) || !double.IsFinite(order.StartSeconds + order.Seconds))
        {
            throw new AuthoringException("O início e a duração do trecho não podem ser negativos.");
        }

        if (order.Fps is < 0 or > 120)
        {
            throw new AuthoringException("Os quadros por segundo vão de 1 a 120 (0 = 30).");
        }

        if (!(order.Smoothing is >= 0 and <= 1))
        {
            throw new AuthoringException("A suavização vai de 0 a 1.");
        }

        LlmPoint? person = null;
        if (order.PersonX is { } x && order.PersonY is { } y)
        {
            person = x is >= 0 and <= 1 && y is >= 0 and <= 1
                ? new LlmPoint((float)x, (float)y)
                : throw new AuthoringException("O ponto sobre a pessoa ficou fora da imagem.");
        }

        return new LlmMotionRequest
        {
            Model = order.Model?.Trim() ?? string.Empty,
            VideoPath = order.VideoPath,
            StartSeconds = (float)order.StartSeconds,
            Seconds = (float)order.Seconds,
            Fps = order.Fps,
            Person = person,
            InPlace = order.InPlace,
            FixFeet = order.FixFeet,
            Smoothing = (float)order.Smoothing,
            Loop = order.Loop,
            Name = string.IsNullOrWhiteSpace(order.Name) ? Path.GetFileNameWithoutExtension(order.VideoPath) : order.Name.Trim(),
        };
    }

    /// <summary>Os formatos que o contrato do motor aceita.</summary>
    public static bool IsVideo(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".webm";

    /// <summary>
    /// Acompanha até o fim. O fluxo não recebe <paramref name="ct"/> direto: fechá-lo deixaria a tarefa rodando. Cancelar manda
    /// <c>CancelarMovimento</c> e espera o motor confirmar.
    /// </summary>
    private static async Task<LlmMotionTask> RunAsync(MotorLlmClient client, LlmMotionRequest request, Action<MeshProgress> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var hard = new CancellationTokenSource();
        var created = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var cancel = ct.Register(() =>
        {
            hard.CancelAfter(CancelGrace);
            _ = CancelWhenCreatedAsync(client, created.Task);
        });

        LlmMotionTask? last = null;
        try
        {
            await foreach (var task in client.ExtractMotionStreamAsync(request, hard.Token).ConfigureAwait(false))
            {
                last = task;
                created.TrySetResult(task.Id);
                if (!task.IsFinished)
                {
                    progress(new MeshProgress(StepText(task), task.State == "na_fila" ? null : task.Progress));
                }
            }
        }
        catch (Exception ex) when (ct.IsCancellationRequested && ex is LlmException or OperationCanceledException)
        {
            throw new OperationCanceledException("Cancelado. O motor não confirmou a tempo: veja a tarefa na tela dele.", ex, ct);
        }
        catch (LlmException ex) when (ex.Reason == "modelo_ausente")
        {
            throw new AuthoringException(MissingModel, ex);
        }
        finally
        {
            created.TrySetCanceled(CancellationToken.None);
        }

        return last switch
        {
            { IsReady: true } => last,
            _ when ct.IsCancellationRequested || last?.State == "cancelada" => throw new OperationCanceledException("Extração cancelada.", ct),
            { Reason: "modelo_ausente" } => throw new AuthoringException(MissingModel),
            { Error: { Length: > 0 } error } => throw new AuthoringException($"O motor-llm não extraiu o movimento: {error}"),
            _ => throw new AuthoringException("O motor-llm encerrou a extração sem resultado."),
        };
    }

    private static async Task CancelWhenCreatedAsync(MotorLlmClient client, Task<string> created)
    {
        try
        {
            await client.CancelMotionAsync(await created.ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LlmException or OperationCanceledException or ObjectDisposedException)
        {
            // A espera de RunAsync tem prazo e avisa.
        }
    }

    private static string StepText(LlmMotionTask task) => task switch
    {
        { Step.Length: > 0 } => char.ToUpper(task.Step[0], CultureInfo.InvariantCulture) + task.Step[1..],
        { State: "na_fila" } => "Na fila",
        _ => "Extraindo o movimento",
    };

    private async Task<ExtractedMotion> SaveAsync(MotorLlmClient client, LlmMotionTask task, CancellationToken ct)
    {
        var data = await client.DownloadMotionAsync(task.Id, ct: ct).ConfigureAwait(false);
        if (data.Length < 20 || !data.AsSpan(0, 4).SequenceEqual("glTF"u8))
        {
            throw new AuthoringException("O motor-llm devolveu um arquivo que não é um .glb.");
        }

        Directory.CreateDirectory(folder);
        var safe = string.Concat(task.Id.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
        var file = Path.Combine(folder, $"{(safe.Length > 0 ? safe : "movimento")}.glb");
        await File.WriteAllBytesAsync(file, data, ct).ConfigureAwait(false);
        return new ExtractedMotion(task.Id, file, task.Name.Length > 0 ? task.Name : "Movimento", task.Confidence);
    }

    private Task<T> WithClientAsync<T>(Func<MotorLlmClient, Task<T>> work) => MeshGenerator.WithClientAsync(address(), work);
}
