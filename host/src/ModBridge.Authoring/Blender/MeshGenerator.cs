using System.Globalization;
using System.Text.RegularExpressions;
using ModBridge.Ai;
using ModBridge.Authoring.Agents;
using ModBridge.Llm;

namespace ModBridge.Authoring.Blender;

/// <summary>Como a malha entra na cena.</summary>
/// <param name="Name">Nome do objeto.</param>
/// <param name="SizeM">O maior lado, em metros.</param>
/// <param name="Bone">Osso do personagem (vazio = solta, com a base no chão).</param>
/// <param name="Character">Personagem dono do osso (vazio = o último).</param>
/// <param name="Turn">Giro em volta do eixo vertical, em graus (o gerador pode ter posto a frente em outro lado).</param>
/// <param name="Triangles">Teto de triângulos.</param>
/// <param name="Redistributable">O usuário pode distribuir o que mandou gerar (vai para os créditos do avatar).</param>
public sealed record MeshPlacement(
    string? Name = null, double SizeM = 0.3, string? Bone = null, string? Character = null, double Turn = 0, int Triangles = 20_000, bool Redistributable = false);

/// <summary>Uma malha a gerar pelo motor-llm: com imagem é imagem → 3D; sem, texto → 3D.</summary>
/// <param name="Provider"><c>local</c>, <c>tripo</c>, <c>meshy</c> ou <c>fal</c>.</param>
/// <param name="Model">Modelo do gerador (vazio = o padrão dele).</param>
/// <param name="Prompt">A descrição do objeto.</param>
/// <param name="Image">A imagem do objeto (PNG, JPEG ou WebP).</param>
/// <param name="HighQuality">Qualidade melhor, mais cara.</param>
/// <param name="PaidConfirmed">O usuário confirmou ESTA geração paga, vendo o custo. Sem isso um gerador por API é recusado.</param>
/// <param name="ShownCost">O custo que ele viu: se agora for maior, a geração não começa.</param>
/// <param name="Placement">Como entra na cena.</param>
public sealed record MeshOrder(
    string Provider,
    string? Model = null,
    string? Prompt = null,
    byte[]? Image = null,
    bool HighQuality = false,
    bool PaidConfirmed = false,
    Llm3DCost? ShownCost = null,
    MeshPlacement? Placement = null)
{
    /// <summary>Roda numa API: os dados saem do computador e a tarefa é cobrada.</summary>
    public bool IsPaid => !Provider.Equals(MeshGenerator.Local, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Andamento da geração.</summary>
/// <param name="Text">O que está acontecendo.</param>
/// <param name="Fraction">0 a 1 (nulo = o gerador não informa).</param>
public sealed record MeshProgress(string Text, double? Fraction);

/// <summary>Uma malha pronta, guardada em arquivo.</summary>
/// <param name="TaskId">A tarefa no motor (que também guarda o resultado).</param>
/// <param name="File">O <c>.glb</c>.</param>
/// <param name="Provider">Quem gerou.</param>
/// <param name="Cost">O que o provedor disse que cobrou (nulo = não informado).</param>
public sealed record GeneratedMesh(string TaskId, string File, string Provider, Llm3DCost? Cost)
{
    /// <summary>O modelo que gerou (vazio = o motor não disse).</summary>
    public string Model { get; init; } = string.Empty;

    /// <summary>Quanto a versão leve ficou igual à original (nulo = não é uma versão leve).</summary>
    public Llm3DOptimization? Optimization { get; init; }

    /// <summary>Triângulos.</summary>
    public long Triangles { get; init; }

    /// <summary>Quem fez a peça e a licença, para os créditos. Uma versão leve continua com os da original.</summary>
    internal (string Author, string License) Origin()
    {
        // na versão leve, Model é "provedor:modelo" quando a original veio de uma API, e vazio num arquivo do usuário
        var maker = Provider != MeshGenerator.Local ? Provider : Model.Contains(':', StringComparison.Ordinal) ? Model.Split(':')[0] : null;
        if (maker is not null)
        {
            return ($"Gerado com {maker}", $"termos de {maker}");
        }

        if (Optimization is not null && Model.Length == 0)
        {
            return ("Arquivo do usuário, otimizado neste computador", "a do arquivo original");
        }

        var model = Model.StartsWith("trellis", StringComparison.OrdinalIgnoreCase) ? "TRELLIS.2" : "TripoSR";
        return ($"Gerado com {model} neste computador", $"modelo {model}: MIT");
    }
}

/// <summary>Os geradores e o aceite, para a tela.</summary>
/// <param name="ConsentAccepted">O aceite da versão ATUAL do texto do motor.</param>
/// <param name="Providers">Os geradores (vazio = motor sem 3D).</param>
/// <param name="Ready">Modelos prontos guardados no motor, do mais novo para o mais antigo.</param>
public sealed record MeshStatus(bool ConsentAccepted, IReadOnlyList<Llm3DProvider> Providers, IReadOnlyList<Llm3DTask> Ready)
{
    /// <summary>O gerador 3D padrão do motor que vale agora: <c>local</c>, provedor ou <c>provedor:modelo</c> (vazio = nenhum).</summary>
    public string Default { get; init; } = string.Empty;
}

/// <summary>O que a IA do Blender quer gerar; o usuário vê, escolhe o gerador e decide.</summary>
public sealed record MeshAsk(string Description, MeshPlacement Placement);

/// <summary>
/// Gera objetos 3D pelo motor-llm. As portas ficam aqui: gerador por API só com o aceite registrado no motor (a versão atual do
/// texto) e com a confirmação do usuário para aquela geração. Cancelar manda o motor cancelar a tarefa e conta o que ele disse
/// sobre a cobrança.
/// </summary>
/// <param name="folder">Onde os <c>.glb</c> baixados ficam.</param>
/// <param name="address">Endereço do motor (nulo = o padrão).</param>
public sealed partial class MeshGenerator(string folder, Func<string?> address)
{
    /// <summary>O gerador que roda neste computador.</summary>
    public const string Local = "local";

    private const long MaxOptimizeBytes = 60L << 20;

    private static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(20);

    /// <summary>Os geradores, o aceite e os modelos já prontos.</summary>
    public Task<MeshStatus> StatusAsync(CancellationToken ct) => WithClientAsync(async client =>
    {
        var providers = await client.List3DProvidersAsync(ct).ConfigureAwait(false);
        if (providers.Count == 0)
        {
            return new MeshStatus(false, [], []);
        }

        var online = await client.GetOnlineStatusAsync(ct).ConfigureAwait(false);
        var tasks = await client.List3DTasksAsync(ct: ct).ConfigureAwait(false);
        var defaults = await client.GetDefaultsAsync(ct).ConfigureAwait(false);
        return new MeshStatus(online.Consent.Accepted, providers, tasks.Where(t => t.IsReady).Take(30).ToList())
        {
            Default = defaults.FirstOrDefault(d => d.Function == "3d")?.InUse ?? string.Empty,
        };
    });

    /// <summary>O custo previsto. O texto e a imagem não saem do Studio.</summary>
    public Task<Llm3DCost> EstimateAsync(MeshOrder order, CancellationToken ct) =>
        WithClientAsync(client => client.Estimate3DAsync(ToRequest(order), ct));

    /// <summary>Gera, espera e baixa o <c>.glb</c>.</summary>
    /// <exception cref="OnlineConsentException">Gerador por API sem o aceite: nada foi enviado.</exception>
    /// <exception cref="AuthoringException">Pedido inválido, falta a confirmação do gasto, ou a geração falhou.</exception>
    /// <exception cref="OperationCanceledException">Cancelada; a mensagem diz o que houve com a cobrança.</exception>
    public Task<GeneratedMesh> GenerateAsync(MeshOrder order, Action<MeshProgress> progress, CancellationToken ct)
    {
        CheckObject(order.Prompt);
        if (order.Image is null && string.IsNullOrWhiteSpace(order.Prompt))
        {
            throw new AuthoringException("Descreva o objeto ou escolha uma imagem dele.");
        }

        if (order.IsPaid && !order.PaidConfirmed)
        {
            throw new AuthoringException("Este gerador é pago: a geração só começa com a sua confirmação do custo. Nada foi enviado.");
        }

        return WithClientAsync(async client =>
        {
            if (order.IsPaid)
            {
                var online = await client.GetOnlineStatusAsync(ct).ConfigureAwait(false);
                if (!online.Consent.Accepted)
                {
                    throw new OnlineConsentException(
                        "Este gerador é online: a descrição e a imagem iriam para o provedor. Falta o seu aceite do texto atual do motor-llm. Nada foi enviado.");
                }

                var now = await client.Estimate3DAsync(ToRequest(order), ct).ConfigureAwait(false);
                if (Exceeds(now.Usd, order.ShownCost?.Usd) || Exceeds(now.Credits, order.ShownCost?.Credits))
                {
                    throw new AuthoringException($"O custo mudou para {CostText(now)}. Confira e confirme de novo; nada foi enviado.");
                }
            }

            var task = await RunAsync(client, stop => client.Generate3DStreamAsync(ToRequest(order), stop), progress, ct).ConfigureAwait(false);
            progress(new MeshProgress("Baixando o modelo", null));
            // A tarefa já terminou (e pode ter sido paga): baixar não obedece mais ao cancelamento.
            return await SaveAsync(client, task, CancellationToken.None).ConfigureAwait(false);
        });
    }

    /// <summary>Refaz no melhor modelo deste computador uma peça pronta. A original continua no motor; nada sai do computador.</summary>
    public Task<GeneratedMesh> RefineAsync(string taskId, Action<MeshProgress> progress, CancellationToken ct) => WithClientAsync(async client =>
    {
        var task = await RunAsync(client, stop => client.Refine3DStreamAsync(taskId, stop), progress, ct).ConfigureAwait(false);
        progress(new MeshProgress("Baixando o modelo", null));
        return await SaveAsync(client, task, CancellationToken.None).ConfigureAwait(false);
    });

    /// <summary>Faz a versão leve de uma peça pronta, para jogo. A original continua no motor; nada sai do computador.</summary>
    public Task<GeneratedMesh> OptimizeAsync(string taskId, Llm3DUse use, Action<MeshProgress> progress, CancellationToken ct) =>
        OptimizeAsync(client => stop => client.Optimize3DStreamAsync(taskId, use, stop), progress, ct);

    /// <summary>O mesmo, com um <c>.glb</c> qualquer (parado e opaco).</summary>
    public async Task<GeneratedMesh> OptimizeFileAsync(string file, string name, Llm3DUse use, Action<MeshProgress> progress, CancellationToken ct)
    {
        if (new FileInfo(file).Length > MaxOptimizeBytes)
        {
            throw new AuthoringException("O modelo passa de 60 MB.");
        }

        var glb = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false);
        return await OptimizeAsync(client => stop => client.Optimize3DStreamAsync(glb, name, use, stop), progress, ct).ConfigureAwait(false);
    }

    private Task<GeneratedMesh> OptimizeAsync(
        Func<MotorLlmClient, Func<CancellationToken, IAsyncEnumerable<Llm3DTask>>> start, Action<MeshProgress> progress, CancellationToken ct) => WithClientAsync(async client =>
    {
        var task = await RunAsync(client, start(client), progress, ct).ConfigureAwait(false);
        progress(new MeshProgress("Baixando o modelo", null));
        return await SaveAsync(client, task, CancellationToken.None).ConfigureAwait(false);
    });

    /// <summary>Baixa de novo um modelo que o motor já tem (não gera nem paga outra vez).</summary>
    public Task<GeneratedMesh> FetchAsync(string taskId, CancellationToken ct) => WithClientAsync(async client =>
    {
        var task = (await client.List3DTasksAsync(taskId, ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId && t.IsReady)
            ?? throw new AuthoringException("O motor-llm não tem mais este modelo.");
        return await SaveAsync(client, task, ct).ConfigureAwait(false);
    });

    /// <summary>Põe a malha no Blender aberto, com escala, origem e orientação corrigidas (um passo só no desfazer).</summary>
    public static Task<System.Text.Json.JsonElement> ImportAsync(BlenderLink link, GeneratedMesh mesh, MeshPlacement? placement, CancellationToken ct)
    {
        var p = placement ?? new MeshPlacement();
        var (author, license) = mesh.Origin();
        return link.CallAsync("importar_malha", new
        {
            caminho = mesh.File,
            gerada = true,
            nome = string.IsNullOrWhiteSpace(p.Name) ? "Objeto gerado" : p.Name.Trim(),
            maior_lado_m = p.SizeM is >= 0.01 and <= 50 ? p.SizeM : throw new AuthoringException("O tamanho vai de 1 cm a 50 m."),
            osso = p.Bone ?? string.Empty,
            personagem = p.Character,
            girar_z = p.Turn,
            max_triangulos = Math.Clamp(p.Triangles, 500, 200_000),
            autor = author,
            licenca = license,
            redistribuir = p.Redistributable,
        }, ct);
    }

    /// <summary>O custo por extenso (desconhecido nunca vira zero).</summary>
    public static string CostText(Llm3DCost? cost) => cost switch
    {
        { Usd: { } usd } => string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"US$ {usd:0.00##}"),
        { Credits: { } credits } => string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"{credits:0.##} créditos"),
        _ => "custo não informado pelo provedor",
    };

    /// <summary>
    /// O gerador é para objetos: não há como garantir adulto e vestido numa malha gerada, então pessoas ficam com
    /// <c>criar_corpo</c>. É uma conferência das palavras; a imagem não é analisada.
    /// </summary>
    internal static void CheckObject(string? prompt)
    {
        if (prompt is not null && (NeverWords().IsMatch(prompt) || PersonFirst().IsMatch(prompt)))
        {
            throw new AuthoringException(
                "O gerador 3D é só para objetos e adereços. Pessoas são criadas com \"criar corpo\", que garante um personagem adulto e vestido.");
        }
    }

    [GeneratedRegex(@"\b(nu|nua|nus|nuas|nude|nudes|naked|topless|pelad[oa]s?|sexual|er[óo]tic[oa]s?|erotic|crian[çc]as?|menin[oa]s?|beb[êe]s?|child|children|kids?|toddler)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NeverWords();

    [GeneratedRegex(@"^\s*(?:(?:um|uma|a|an|o|the)\s+)?(?:(?:corpo|body)\b|(?:pessoa|mulher|homem|garot[oa]|mo[çc][oa]|personagem|person|woman|man|girl|boy|character)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex PersonFirst();

    private static bool Exceeds(double? now, double? shown) => now is { } n && (shown is null || n > shown.Value + 0.0001);

    private static Llm3DRequest ToRequest(MeshOrder order) =>
        new(order.Image is null ? Llm3DKind.TextTo3D : Llm3DKind.ImageTo3D, order.Provider.Trim().ToLowerInvariant())
        {
            Model = order.Model?.Trim() ?? string.Empty,
            Prompt = order.Prompt?.Trim() ?? string.Empty,
            Image = order.Image,
            HighQuality = order.HighQuality,
            Faces = Math.Clamp(order.Placement?.Triangles ?? 20_000, 500, 200_000),
        };

    /// <summary>
    /// Acompanha até o fim. O fluxo não recebe <paramref name="ct"/> direto: fechá-lo deixaria a tarefa (paga) rodando sem ninguém
    /// cancelar. Cancelar manda <c>Cancelar3d</c> e espera o motor dizer como ficou.
    /// </summary>
    private static async Task<Llm3DTask> RunAsync(MotorLlmClient client, Func<CancellationToken, IAsyncEnumerable<Llm3DTask>> start, Action<MeshProgress> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var hard = new CancellationTokenSource();
        var created = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var cancel = ct.Register(() =>
        {
            hard.CancelAfter(CancelGrace);
            _ = CancelWhenCreatedAsync(client, created.Task);
        });

        Llm3DTask? last = null;
        try
        {
            await foreach (var task in start(hard.Token).ConfigureAwait(false))
            {
                last = task;
                created.TrySetResult(task.Id);
                if (!task.IsFinished)
                {
                    progress(new MeshProgress(StepText(task), task.Progress));
                }
            }
        }
        catch (Exception ex) when (ct.IsCancellationRequested && ex is LlmException or OperationCanceledException)
        {
            throw new OperationCanceledException("Cancelado. O motor não confirmou a tempo: veja a tarefa na tela 3D dele; se já estava no provedor, pode ser cobrada.", ex, ct);
        }
        finally
        {
            created.TrySetCanceled(CancellationToken.None);
        }

        if (last is { IsReady: true })
        {
            return last;
        }

        if (ct.IsCancellationRequested || last?.State == "cancelada")
        {
            throw new OperationCanceledException(last switch
            {
                { Error: { Length: > 0 } e } when e.StartsWith("cancelada", StringComparison.OrdinalIgnoreCase) => $"Geração {e}",
                { Error: { Length: > 0 } e } => $"Geração cancelada: {e}",
                _ => "Geração cancelada.",
            }, ct);
        }

        throw new AuthoringException(last is { Error.Length: > 0 } ? $"O gerador falhou: {last.Error}" : "O motor-llm encerrou a geração sem resultado.");
    }

    private static async Task CancelWhenCreatedAsync(MotorLlmClient client, Task<string> created)
    {
        try
        {
            await client.Cancel3DAsync(await created.ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LlmException or OperationCanceledException or ObjectDisposedException)
        {
            // A espera de RunAsync tem prazo e avisa.
        }
    }

    private static string StepText(Llm3DTask task) => task switch
    {
        { Step.Length: > 0 } => char.ToUpper(task.Step[0], CultureInfo.InvariantCulture) + task.Step[1..],
        { State: "na_fila" } => "Na fila",
        { State: "enviando" } => "Enviando ao provedor",
        { State: "baixando" } => "Recebendo o modelo",
        _ => "Gerando",
    };

    private async Task<GeneratedMesh> SaveAsync(MotorLlmClient client, Llm3DTask task, CancellationToken ct)
    {
        var data = await client.Download3DAsync(task.Id, ct: ct).ConfigureAwait(false);
        if (data.Length < 20 || !data.AsSpan(0, 4).SequenceEqual("glTF"u8))
        {
            throw new AuthoringException("O motor-llm devolveu um arquivo que não é um .glb.");
        }

        Directory.CreateDirectory(folder);
        var safe = string.Concat(task.Id.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
        var file = Path.Combine(folder, $"{(safe.Length > 0 ? safe : "modelo")}.glb");
        await File.WriteAllBytesAsync(file, data, ct).ConfigureAwait(false);
        return new GeneratedMesh(task.Id, file, task.Provider, task.Cost) { Model = task.Model, Optimization = task.Optimization, Triangles = task.Triangles };
    }

    private Task<T> WithClientAsync<T>(Func<MotorLlmClient, Task<T>> work) => WithClientAsync(address(), work);

    /// <summary>Uma conversa com o motor, com os erros dele traduzidos para o painel.</summary>
    internal static async Task<T> WithClientAsync<T>(string? text, Func<MotorLlmClient, Task<T>> work)
    {
        text = string.IsNullOrWhiteSpace(text) ? AiMotors.DefaultAddress : text;
        LlmAddress? target = null;
        if (!string.IsNullOrWhiteSpace(text) && !LlmAddress.TryParse(text, out target))
        {
            throw new AuthoringException($"Endereço do motor-llm inválido: \"{text}\".");
        }

        await using var client = MotorLlmClient.Create(target ?? LlmAddress.FromEnvironment(), new LlmOptions { ClientName = "modbridge-studio" });
        try
        {
            return await work(client).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is LlmException)
        {
            throw MotorConversation.Describe(ex);
        }
    }
}
