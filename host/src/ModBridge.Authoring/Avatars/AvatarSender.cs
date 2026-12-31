using ModBridge.Authoring.Blender;
using ModBridge.Installers;

namespace ModBridge.Authoring.Avatars;

/// <summary>Um passo do envio.</summary>
/// <param name="Step">Etapa atual (1 a <paramref name="Total"/>).</param>
/// <param name="Total">Quantas etapas.</param>
/// <param name="Text">A frase.</param>
public sealed record SendProgress(int Step, int Total, string Text);

/// <summary>Como terminou o envio.</summary>
/// <param name="Avatar">O avatar guardado.</param>
/// <param name="Installed">Já está na pasta do jogo (falso = guardado, falta instalar).</param>
/// <param name="Message">O que dizer ao usuário.</param>
public sealed record SendResult(UserAvatar Avatar, bool Installed, string Message);

/// <summary>Como terminou o envio de um objeto.</summary>
/// <param name="Item">O objeto guardado.</param>
/// <param name="Installed">Já está na pasta do jogo (falso = guardado, falta instalar).</param>
/// <param name="Message">O que dizer ao usuário.</param>
public sealed record ItemSendResult(UserItem Item, bool Installed, string Message);

/// <summary>
/// Enviar ao jogo: exporta o personagem do Blender (.glb), roda o mb-avatar (.nif e .dds comprimidos), guarda o avatar com
/// os créditos, refaz o <c>ModBridge.esp</c> (mb-esp) e copia tudo para o jogo. Com o jogo aberto, para antes de copiar: o
/// avatar fica guardado e <see cref="InstallAsync"/> termina depois.
/// </summary>
/// <param name="store">Onde os avatares e objetos ficam guardados.</param>
/// <param name="game">O jogo que recebe os avatares; nulo = nenhum conector daqui os aceita.</param>
/// <param name="meshes">O motor-llm, que faz a versão leve dos objetos pesados (nulo = só a redução simples).</param>
public sealed class AvatarSender(AvatarStore store, Func<SkseInstaller?> game, MeshGenerator? meshes = null)
{
    private const int Steps = 5;

    private SkseInstaller Game => game() ?? throw new AuthoringException("Nenhum jogo preparado neste computador aceita avatares. Em Jogar, escolha um que aceite e clique em Preparar.");

    /// <summary>Exporta <paramref name="character"/> do Blender conectado e envia.</summary>
    /// <param name="link">A conexão com o Blender.</param>
    /// <param name="character">Nome do personagem na cena (nulo = o último).</param>
    /// <param name="name">Nome do avatar no jogo.</param>
    /// <param name="draft">Texturas na metade do tamanho (mais rápido, para conferir).</param>
    /// <param name="python">Python escolhido pelo usuário (vazio = procurar).</param>
    /// <param name="progress">Andamento.</param>
    /// <param name="ct">Cancela em qualquer etapa; nada fica pela metade.</param>
    public async Task<SendResult> SendAsync(
        BlenderLink link, string? character, string name, bool draft, string? python, Action<SendProgress> progress, CancellationToken ct)
    {
        var checkedName = store.CheckName(name);
        progress(new SendProgress(1, Steps, $"Conferindo o Python e o {Game.DisplayName}"));
        var exe = await PythonLocator.FindAsync(python, ct).ConfigureAwait(false);
        RequireGame();

        var work = Directory.CreateTempSubdirectory("modbridge-avatar-");
        try
        {
            var glb = Path.Combine(work.FullName, checkedName + ".glb");
            var scene = Path.Combine(work.FullName, "guardada.blend");
            progress(new SendProgress(2, Steps, "Exportando do Blender (as texturas são assadas num segundo Blender, sem janela)"));
            void OnStep(string text) => progress(new SendProgress(2, Steps, "Blender: " + text));
            link.Step += OnStep;
            string sex;
            try
            {
                var exported = await link.CallAsync("exportar_glb", new { personagem = character, caminho = glb, rascunho = draft, guardar = scene }, ct).ConfigureAwait(false);
                sex = exported.GetProperty("sexo").GetString() == "male" ? "male" : "female";
            }
            finally
            {
                link.Step -= OnStep;
            }

            var avatar = await ConvertAsync(exe, glb, checkedName, sex, work.FullName, progress, ct).ConfigureAwait(false);
            store.KeepBlend(item: false, checkedName, scene);
            progress(new SendProgress(5, Steps, "Copiando para o jogo"));
            var result = await InstallAsync(ct).ConfigureAwait(false);
            return new SendResult(avatar, result.Success, result.Success
                ? $"O avatar \"{avatar.Name}\" está na lista de aparência da companheira. Abra o jogo pelo SKSE e peça a troca, ou use {avatar.Name} em SetAppearanceAsync."
                : $"O avatar \"{avatar.Name}\" foi gerado e guardado, mas ainda não está no jogo. {result.Message}");
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fica na pasta temporária.
            }
        }
    }

    /// <summary>Enviar um objeto ao jogo: objetos soltos da cena viram um item do jogo.</summary>
    /// <param name="link">A conexão com o Blender.</param>
    /// <param name="objects">Os objetos da cena, com os filhos (vazio = os selecionados no Blender).</param>
    /// <param name="title">Nome que aparece no jogo; dele sai o nome para os scripts.</param>
    /// <param name="weight">Peso no inventário.</param>
    /// <param name="material">Som e atrito: madeira, metal, pedra, tecido ou vidro.</param>
    /// <param name="python">Python escolhido pelo usuário (vazio = procurar).</param>
    /// <param name="progress">Andamento.</param>
    /// <param name="ct">Cancela em qualquer etapa; nada fica pela metade.</param>
    public async Task<ItemSendResult> SendItemAsync(
        BlenderLink link, IReadOnlyList<string> objects, string title, double weight, string material, string? python,
        Action<SendProgress> progress, CancellationToken ct)
    {
        var name = AvatarStore.CheckItemName(title);
        if (!double.IsFinite(weight) || weight is < 0 or > 1000)
        {
            throw new AuthoringException("O peso vai de 0 a 1000.");
        }

        progress(new SendProgress(1, Steps, "Conferindo o Python"));
        var exe = await PythonLocator.FindAsync(python, ct).ConfigureAwait(false);
        var work = Directory.CreateTempSubdirectory("modbridge-objeto-");
        try
        {
            var glb = Path.Combine(work.FullName, name + ".glb");
            var whole = Path.Combine(work.FullName, name + "-inteiro.glb");
            var scene = Path.Combine(work.FullName, "guardada.blend");
            progress(new SendProgress(2, Steps, "Exportando do Blender"));
            void OnStep(string text) => progress(new SendProgress(2, Steps, "Blender: " + text));
            link.Step += OnStep;
            try
            {
                await link.CallAsync("exportar_objeto", new { objetos = objects, caminho = glb, inteiro = whole, guardar = scene }, ct).ConfigureAwait(false);
            }
            finally
            {
                link.Step -= OnStep;
            }

            var (light, note) = await LightenAsync(whole, title, progress, ct).ConfigureAwait(false);
            var item = await ConvertItemAsync(exe, light ?? glb, title, weight, material, work.FullName, progress, ct).ConfigureAwait(false);
            store.KeepBlend(item: true, name, scene);
            progress(new SendProgress(5, Steps, "Copiando para o jogo"));
            var result = await InstallAsync(ct).ConfigureAwait(false);
            return new ItemSendResult(item, result.Success, result.Success
                ? $"\"{item.Title}\" está no jogo{note}. Abra o jogo pelo SKSE e clique em \"Dropar na minha frente\", ou use \"objeto:{item.Name}\" em SpawnEntityAsync."
                : $"\"{item.Title}\" foi gerado e guardado{note}, mas ainda não está no jogo. {result.Message}");
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fica na pasta temporária.
            }
        }
    }

    /// <summary>
    /// A versão leve de um objeto pesado (o add-on só grava <paramref name="whole"/> quando ele é), feita pelo motor-llm. Sem o motor o
    /// envio continua com a redução simples do Blender, e o usuário fica sabendo.
    /// </summary>
    private async Task<(string? File, string Note)> LightenAsync(string whole, string title, Action<SendProgress> progress, CancellationToken ct)
    {
        if (meshes is null || !File.Exists(whole))
        {
            return (null, string.Empty);
        }

        progress(new SendProgress(2, Steps, "Otimizando para jogo no motor-llm"));
        try
        {
            // Perto: o item vai para a mão e aparece grande no inventário.
            var light = await meshes.OptimizeFileAsync(
                whole, title, ModBridge.Llm.Llm3DUse.Near, p => progress(new SendProgress(2, Steps, "Otimizando para jogo: " + p.Text)), ct).ConfigureAwait(false);
            var o = light.Optimization;
            return (light.File, o is null ? string.Empty : string.Create(
                System.Globalization.CultureInfo.GetCultureInfo("pt-BR"),
                $" (otimizado: de {o.TrianglesBefore:N0} para {light.Triangles:N0} triângulos, {Math.Floor(o.Similarity * 1000) / 10:0.0}% igual)"));
        }
        catch (AuthoringException ex)
        {
            progress(new SendProgress(2, Steps, "Sem a otimização, vai a redução simples: " + ex.Message));
            return (null, " (com a redução simples, porque a otimização do motor-llm não rodou)");
        }
    }

    /// <summary>.glb → objeto guardado (mb-avatar + ModBridge.esp), sem tocar no jogo.</summary>
    public async Task<UserItem> ConvertItemAsync(
        string python, string model, string title, double weight, string material, string work, Action<SendProgress> progress, CancellationToken ct)
    {
        progress(new SendProgress(3, Steps, "Convertendo para o jogo: malha, colisão e texturas"));
        var built = Path.Combine(work, "saida");
        var (code, tail) = await ProcessRunner.RunAsync(
            python,
            [
                "-m", "mb_avatar", "objeto", model, "--name", AvatarStore.CheckItemName(title), "--out", built,
                "--peso", weight.ToString(System.Globalization.CultureInfo.InvariantCulture), "--material", material,
            ],
            AuthoringTools.Avatar, null, ct).ConfigureAwait(false);
        if (code != 0)
        {
            throw new AuthoringException("A conversão do objeto falhou. Nada foi alterado.\n" + string.Join('\n', tail.TakeLast(6)));
        }

        ct.ThrowIfCancellationRequested();
        progress(new SendProgress(4, Steps, "Guardando o objeto e refazendo o ModBridge.esp"));
        return store.SaveItem(title, weight, built);
    }

    /// <summary>
    /// .glb → avatar guardado (mb-avatar + ModBridge.esp), sem tocar no jogo. É também a entrada para um modelo pronto.
    /// </summary>
    public async Task<UserAvatar> ConvertAsync(
        string python, string model, string name, string sex, string work, Action<SendProgress> progress, CancellationToken ct)
    {
        progress(new SendProgress(3, Steps, "Convertendo para o jogo: malha, ossos e texturas (leva alguns minutos)"));
        var built = Path.Combine(work, "saida");
        Task<(int Code, IReadOnlyList<string> Tail)> BuildAsync(bool mouth) => RunBuildAsync(
            python,
            BuildArguments(model, name, sex, built, store.IdFor(name), mouth),
            line =>
            {
                // Só o que interessa a quem envia; o resto (formas, ossos, escala) fica no manifesto.
                if (line.StartsWith("texturas:", StringComparison.Ordinal) || line.Contains("aviso:", StringComparison.Ordinal))
                {
                    progress(new SendProgress(3, Steps, "Conversão: " + line.Trim()));
                }
            },
            ct);

        var (code, tail) = await BuildAsync(mouth: true).ConfigureAwait(false);
        if (code != 0 && tail.Any(l => l.Contains("boca:", StringComparison.Ordinal)))
        {
            // Rosto sem lábios separados (um modelo pronto): vai sem a boca que mexe, em vez de não ir.
            progress(new SendProgress(3, Steps, "Este rosto não permite mexer a boca: convertendo sem ela"));
            if (Directory.Exists(built))
            {
                Directory.Delete(built, recursive: true); // o resto da tentativa, na pasta temporária
            }

            (code, tail) = await BuildAsync(mouth: false).ConfigureAwait(false);
        }

        if (code != 0)
        {
            throw new AuthoringException("A conversão para o jogo falhou. Nada foi alterado.\n" + string.Join('\n', tail.TakeLast(8)));
        }

        ct.ThrowIfCancellationRequested();
        progress(new SendProgress(4, Steps, "Guardando o avatar e refazendo o ModBridge.esp"));
        return store.Save(name, sex, built);
    }

    private static async Task<(int Code, IReadOnlyList<string> Tail)> RunBuildAsync(
        string python, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken ct)
    {
        var (code, tail) = await ProcessRunner.RunAsync(python, arguments, AuthoringTools.Avatar, onLine, ct).ConfigureAwait(false);
        return (code, [.. tail]);
    }

    /// <summary>
    /// Argumentos do <c>mb_avatar build</c>, os mesmos dos avatares de exemplo (tools/mb-avatar/authoring/build_examples.py):
    /// tronco com uma escala vertical só (não achata busto e peito nem encurta o pescoço), cabelo, saia e abas com os pesos do
    /// próprio modelo, e saia (material "saia", 4 colunas) e abas de casaco (material "abas", costas e lados) nos ossos de saia
    /// vanilla com o <c>physics.json</c>. Uma roupa sem saia nem abas não tem esses materiais e as opções não fazem nada.
    /// <paramref name="mouth"/>: a boca que mexe com a voz, na pele do rosto (material "skin").
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(string model, string name, string sex, string outDir, uint formId, bool mouth = true) =>
    [
        "-m", "mb_avatar", "build", model, "--name", name, "--sex", sex, "--out", outDir,
        "--form-id", $"0x{formId:X3}", "--target-tris", "55000", "--tronco-uniforme",
        "--own-weights", "hair", "--own-weights", "saia", "--own-weights", "abas",
        "--skirt", "saia=FBLR:saia", "--skirt", "abas=BLR:abas",
        .. mouth ? new[] { "--boca", "skin" } : [],
    ];

    /// <summary>Copia os avatares guardados e o <c>ModBridge.esp</c> para o jogo (também depois de atualizar o ModBridge nele).</summary>
    public async Task<InstallResult> InstallAsync(CancellationToken ct)
    {
        store.RebuildEsp();
        return await Game.InstallAvatarsAsync(store.DataRoot, store.EspFile, null, ct).ConfigureAwait(false);
    }

    private void RequireGame()
    {
        if (!Game.Inspect().GameFound)
        {
            throw new AuthoringException($"O {Game.DisplayName} não foi encontrado: a conversão lê o esqueleto e o corpo da sua instalação do jogo.");
        }
    }
}

/// <summary>Acha um Python 3.11+ com o Pillow (o mb-avatar usa os dois).</summary>
public static class PythonLocator
{
    private const string Install = "Instale o Python 3.11 ou mais novo (winget install Python.Python.3.13) e tente de novo.";
    private const string Packages = "python -m pip install pillow etcpak";

    /// <summary>O executável a usar.</summary>
    /// <exception cref="AuthoringException">Sem Python, antigo demais ou sem o Pillow (a mensagem diz o comando).</exception>
    public static async Task<string> FindAsync(string? chosen, CancellationToken ct)
    {
        var candidates = string.IsNullOrWhiteSpace(chosen)
            ? (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(d => d.Trim('"'))
                // O python.exe do WindowsApps só abre a loja.
                .Where(d => !d.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) && d.IndexOfAny(Path.GetInvalidPathChars()) < 0)
                .Select(d => Path.Combine(d, "python.exe"))
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [chosen];
        string? problem = null;
        foreach (var candidate in candidates)
        {
            try
            {
                var (code, tail) = await ProcessRunner.RunAsync(
                    candidate, ["-c", "import sys; assert sys.version_info >= (3, 11), 'VERSAO'; import PIL"], null, null, ct).ConfigureAwait(false);
                if (code == 0)
                {
                    return candidate;
                }

                problem ??= tail.Any(l => l.Contains("PIL", StringComparison.Ordinal))
                    ? $"Falta o pacote Pillow no Python ({candidate}). Rode: {Packages}"
                    : $"O Python em {candidate} é antigo demais. {Install}";
            }
            catch (AuthoringException ex)
            {
                problem ??= ex.Message;
            }
        }

        throw new AuthoringException(problem ?? "Python não encontrado. " + Install + " Depois rode: " + Packages);
    }
}
