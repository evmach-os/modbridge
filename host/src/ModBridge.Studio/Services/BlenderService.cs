using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using ModBridge.Authoring;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Avatars;
using ModBridge.Authoring.Blender;
using ModBridge.Installers;
using ModBridge.Runtime;
using ModBridge.Scripting;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio.Services;

/// <summary>
/// Painel "Blender" (<c>blender/*</c>, formatos no README): acha e abre o Blender, instala o add-on, conversa com a IA que modela
/// nele, mostra os passos e o viewport, e envia o personagem para o jogo. O Blender é do usuário: fechar o Studio só desconecta.
/// </summary>
internal sealed partial class BlenderService : IAsyncDisposable
{
    /// <summary>Operações que o painel pode pedir direto (a IA tem as dela; Python só pelo pedido com aprovação).</summary>
    internal static readonly IReadOnlySet<string> PanelOperations =
        new HashSet<string>(StringComparer.Ordinal) { "estado", "opcoes", "criar_corpo", "roupa", "cabelo", "pose", "camera", "importar_malha", "salvar", "desfazer",
            "listar_armaduras", "listar_animacoes", "tocar_animacao", "parar_animacao", "apagar_animacao" };

    /// <summary>Os avatares do pacote feitos com as mesmas peças do painel: como montar cada um para editar.</summary>
    private static readonly Dictionary<string, (string Name, string Base, string Outfit, string Hair)> s_recipes = new(StringComparer.Ordinal)
    {
        ["lucy"] = ("Lucy", "lucy", "vestido_de_tango", "rabo_de_cavalo"),
        ["lucy_traje"] = ("Lucy", "lucy", "traje_tecnico", "rabo_de_cavalo"),
        ["kael"] = ("Kael", "kael", "casaco_de_couro", "curto_repartido"),
    };

    private readonly JsonRpcHost _rpc;
    private readonly SettingsStore _settings;
    private readonly AiStudioService _ai;
    private readonly ConsoleSink _console;
    private readonly AvatarStore _avatars;
    private readonly AvatarSender _sender;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<bool>> _asking = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private BlenderLink? _link;
    private BlenderAgent? _agent;
    private CancellationTokenSource? _running;
    private CancellationTokenSource? _waiting;
    private bool _paused;
    private int _nextAsk;

    public BlenderService(JsonRpcHost rpc, SettingsStore settings, AiStudioService ai, ConsoleSink console)
    {
        _rpc = rpc;
        _settings = settings;
        _ai = ai;
        _console = console;
        _avatars = new AvatarStore(ModBridgeHome.Directory, () => AvatarGame?.AvatarPlugin);
        _meshes = new MeshGenerator(Path.Combine(ModBridgeHome.Directory, "blender", "gerados"), () => _ai.MotorAddress);
        _sender = new AvatarSender(_avatars, () => AvatarGame, _meshes);
        HandleMeshes();
        _motions = new MotionExtractor(Path.Combine(ModBridgeHome.Directory, "blender", "movimentos"), () => _ai.MotorAddress);
        HandleMotions();

        rpc.Handle<BlenderStateDto>("blender/state", _ => AuthoringErrors.Run(StateAsync));
        rpc.Handle<BlenderPathParams, BlenderStateDto>("blender/choose", (p, _) => AuthoringErrors.Run(() => ChooseAsync(p.Path)));
        rpc.Handle<BlenderStateDto>("blender/installAddon", ct => AuthoringErrors.Run(() => InstallAddonAsync(ct)));
        rpc.Handle<BlenderOpenParams, BlenderStateDto>("blender/open", (p, ct) => AuthoringErrors.Run(() => OpenAsync(p.File, ct)));
        rpc.Handle<BlenderStateDto>("blender/connect", _ => AuthoringErrors.Run(ConnectAsync));
        rpc.Handle<BlenderStateDto>("blender/disconnect", _ => AuthoringErrors.Run(DisconnectAsync));
        rpc.Handle<AgentRunParams, BlenderStateDto>("blender/run", (p, _) => AuthoringErrors.Run(() => RunAsync(p)));
        rpc.Handle<BlenderStateDto>("blender/stop", _ => AuthoringErrors.Run(StopAsync));
        rpc.Handle<BlenderPauseParams, BlenderStateDto>("blender/pause", (p, _) => AuthoringErrors.Run(() => PauseAsync(p.Paused)));
        rpc.Handle<BlenderOperationParams, JsonElement>("blender/operation", (p, ct) => AuthoringErrors.Run(() => OperationAsync(p, ct)));
        rpc.Handle<BlenderCaptureDto>("blender/capture", ct => AuthoringErrors.Run(() => CaptureAsync(ct)));
        rpc.Handle<PythonAnswerParams, object?>("blender/pythonAnswer", (p, _) =>
        {
            if (_asking.TryRemove(p.Id, out var answer))
            {
                answer.TrySetResult(p.Approved);
            }

            return Task.FromResult<object?>(null);
        });
        rpc.Handle<BlenderSendParams, BlenderSendResultDto>("blender/send", (p, _) => AuthoringErrors.Run(() => SendAsync(p)));
        rpc.Handle<BlenderSendResultDto>("blender/installAvatars", ct => AuthoringErrors.Run(() => InstallAvatarsAsync(ct)));
        rpc.Handle<AvatarNameParams, BlenderSendResultDto>("blender/removeAvatar", (p, ct) => AuthoringErrors.Run(async () =>
        {
            await Task.Run(() => _avatars.Remove(p.Name), ct);
            return await InstallAvatarsAsync(ct);
        }));
        rpc.Handle<BlenderEditParams, BlenderStateDto>("blender/edit", (p, ct) => AuthoringErrors.Run(() => EditAsync(p, ct)));
        rpc.Handle<BlenderSendItemParams, BlenderSendResultDto>("blender/sendItem", (p, _) => AuthoringErrors.Run(() => SendItemAsync(p)));
        rpc.Handle<AvatarNameParams, BlenderSendResultDto>("blender/removeItem", (p, ct) => AuthoringErrors.Run(async () =>
        {
            await Task.Run(() => _avatars.RemoveItem(p.Name), ct);
            return await InstallAvatarsAsync(ct);
        }));
    }

    /// <summary>A IA está modelando agora?</summary>
    internal bool IsRunning => _running is not null;

    public async ValueTask DisposeAsync()
    {
        _running?.Cancel();
        _waiting?.Cancel();
        if (_generating is { } generating)
        {
            // Fechar o Studio não cancela uma geração: ela pode ser paga. O motor termina e o modelo fica em "Gerados".
            _console.Info("blender", $"Uma geração 3D continua no motor-llm ({generating.Provider}): o modelo aparece em Gerados.");
        }

        if (_extracting is not null)
        {
            _console.Info("blender", "Uma extração de movimento continua no motor-llm: ela aparece em Movimentos.");
        }

        await DropLinkAsync();
    }

    /// <summary>
    /// Depois de instalar ou atualizar o ModBridge no jogo: o pacote traz o <c>ModBridge.esp</c> sem os avatares e objetos do usuário, então
    /// eles entram de novo. Devolve o que registrar no Console (nulo = o usuário não tem nenhum).
    /// </summary>
    public async Task<InstallResult?> ReapplyAvatarsAsync(CancellationToken ct) =>
        await Task.Run(() => _avatars.List().Count + _avatars.Items().Count, ct) == 0 ? null : await _sender.InstallAsync(ct);

    /// <summary>O jogo que recebe os avatares; nulo = nenhum conector daqui os aceita.</summary>
    private static SkseInstaller? AvatarGame => GameInstallers.All.OfType<SkseInstaller>().FirstOrDefault(g => g.Skse.Avatars is not null);

    // ------------------------------------------------------------------ conexão

    private async Task<BlenderStateDto> StateAsync()
    {
        var chosen = _settings.Current.BlenderPath;
        return await Task.Run(() =>
        {
            string? addon;
            try
            {
                addon = BlenderLocator.BundledAddonVersion();
            }
            catch (AuthoringException)
            {
                addon = null;
            }

            var game = AvatarGame;
            var avatars = _avatars.BundledNames().Select(n => new AvatarDto(n, true, null, s_recipes.ContainsKey(n)))
                .Concat(_avatars.List().Select(a => new AvatarDto(a.Name, false, a, File.Exists(_avatars.BlendFile(false, a.Name)))))
                .ToList();
            return new BlenderStateDto(
                BlenderLocator.Find(chosen), addon, _link is { IsConnected: true }, _waiting is not null, _link?.Version,
                _running is not null, _paused, game?.IsGameRunning() == true, avatars,
                _avatars.Items().Select(i => new ItemDto(i.Name, i.Title, i.SizeM, File.Exists(_avatars.BlendFile(true, i.Name)))).ToList(), _meshProgress, _motionProgress, game?.DisplayName);
        });
    }

    private async Task<BlenderStateDto> ChooseAsync(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && (!File.Exists(path) || !Path.GetFileName(path).Equals("blender.exe", StringComparison.OrdinalIgnoreCase)))
        {
            throw new AuthoringException("Escolha o blender.exe da instalação do Blender.");
        }

        _settings.Update(s => s.BlenderPath = path?.Trim() ?? string.Empty);
        return await StateAsync();
    }

    private string RequireBlender() =>
        BlenderLocator.Find(_settings.Current.BlenderPath).FirstOrDefault()?.Path
        ?? throw new AuthoringException("Blender não encontrado. Instale-o (winget install BlenderFoundation.Blender) ou escolha o blender.exe.");

    private async Task<BlenderStateDto> InstallAddonAsync(CancellationToken ct)
    {
        var blender = await Task.Run(RequireBlender, ct);
        await BlenderLocator.InstallAddonAsync(blender, ct);
        _console.Info("blender", "Add-on do ModBridge instalado no Blender. Um Blender que já estava aberto precisa ser reaberto para vê-lo.");
        return await StateAsync();
    }

    private async Task<BlenderStateDto> OpenAsync(string? file, CancellationToken ct)
    {
        EnsureFree();
        var blender = await Task.Run(RequireBlender, ct);
        await UseAsync(await BlenderLink.OpenAsync(blender, string.IsNullOrWhiteSpace(file) ? null : file, ModBridgeHome.Directory, ct));
        return await StateAsync();
    }

    /// <summary>
    /// Abre um avatar ou objeto num Blender novo (o que já estiver aberto fica como está): a cena guardada no último envio ou, nos
    /// do pacote, o personagem montado na hora.
    /// </summary>
    private async Task<BlenderStateDto> EditAsync(BlenderEditParams p, CancellationToken ct)
    {
        var known = p.Item ? _avatars.Items().Any(i => i.Name == p.Name) : _avatars.List().Any(a => a.Name == p.Name);
        if (known)
        {
            var file = _avatars.BlendFile(p.Item, p.Name);
            return File.Exists(file)
                ? await OpenAsync(file, ct)
                : throw new AuthoringException($"A cena de \"{p.Name}\" não foi guardada (envio de uma versão anterior). Abra o seu .blend e envie de novo com o mesmo nome.");
        }

        if (p.Item || !s_recipes.TryGetValue(p.Name, out var recipe))
        {
            throw new AuthoringException($"\"{p.Name}\" não tem cena para editar no Blender.");
        }

        await OpenAsync(null, ct);
        var link = RequireLink();
        await ExclusiveAsync(async token =>
        {
            await link.CallAsync("criar_corpo", new { nome = recipe.Name, @base = recipe.Base }, token);
            await link.CallAsync("roupa", new { modelo = recipe.Outfit }, token);
            await link.CallAsync("cabelo", new { estilo = recipe.Hair }, token);
            return true;
        });
        return await StateAsync();
    }

    private async Task<BlenderStateDto> ConnectAsync()
    {
        EnsureFree();
        _waiting?.Cancel();
        using var cancel = new CancellationTokenSource();
        _waiting = cancel;
        try
        {
            await UseAsync(await BlenderLink.WaitForOpenBlenderAsync(ModBridgeHome.Directory, cancel.Token));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // O usuário desistiu de esperar.
        }
        finally
        {
            if (_waiting == cancel)
            {
                _waiting = null;
            }
        }

        return await StateAsync();
    }

    private async Task<BlenderStateDto> DisconnectAsync()
    {
        _waiting?.Cancel();
        _running?.Cancel();
        await DropLinkAsync();
        return await StateAsync();
    }

    private void EnsureFree()
    {
        if (_running is not null)
        {
            throw new AuthoringException("Há um trabalho em andamento no Blender: espere ou clique em Parar.");
        }
    }

    private async Task UseAsync(BlenderLink link)
    {
        await DropLinkAsync();
        _link = link;
        _paused = false;
        link.Step += text => _rpc.Notify("blender/step", new AgentStep("op", text));
        link.ControlChanged += what =>
        {
            // Também vale para os botões do painel dentro do Blender.
            _paused = what == "pausar" || (_paused && what is not ("continuar" or "parar"));
            if (what == "parar")
            {
                TryCancel(_running);
            }

            _rpc.Notify("blender/changed", null);
        };
        link.Disconnected += () =>
        {
            TryCancel(_running);
            _rpc.Notify("blender/step", new AgentStep("status", "O Blender foi fechado ou desconectado.", Ok: false));
            _rpc.Notify("blender/changed", null);
        };
        _agent = new BlenderAgent(link, step => _rpc.Notify("blender/step", step));
        _console.Info("blender", $"Conectado ao Blender {link.Version}.");
    }

    private async Task DropLinkAsync()
    {
        var (agent, link) = (_agent, _link);
        (_agent, _link) = (null, null);
        if (agent is not null)
        {
            await agent.DisposeAsync();
        }

        if (link is not null)
        {
            await link.DisposeAsync();
        }
    }

    private static void TryCancel(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Terminou agora.
        }
    }

    private BlenderLink RequireLink() =>
        _link is { IsConnected: true } link ? link : throw new AuthoringException("Conecte ao Blender primeiro.");

    // ------------------------------------------------------------------ trabalho

    private async Task<BlenderStateDto> RunAsync(AgentRunParams p)
    {
        var link = RequireLink();
        await ExclusiveAsync(async ct =>
        {
            var mesh = await MeshToolAsync(ct);
            var motion = await MotionToolAsync(ct);
            await _agent!.RunAsync(
                p.Prompt ?? string.Empty,
                _ai.ChooseModel(p.Profile, p.Model),
                new BlenderAgentOptions(p.ShareView, p.AllowPython ? AskPythonAsync : null, mesh, motion),
                ct);
            return true;
        });
        return await StateAsync();
    }

    /// <summary>Um trabalho por vez; parar vira um passo no painel, não um erro.</summary>
    /// <param name="work">O trabalho.</param>
    /// <param name="wait">Espera a vez em vez de recusar (uma malha que acabou de ser gerada).</param>
    /// <param name="waiting">Desiste da espera.</param>
    private async Task<T?> ExclusiveAsync<T>(Func<CancellationToken, Task<T>> work, bool wait = false, CancellationToken waiting = default)
    {
        if (!await _gate.WaitAsync(wait ? Timeout.Infinite : 0, waiting))
        {
            throw new AuthoringException("Há um trabalho em andamento no Blender: espere ou clique em Parar.");
        }

        using var cancel = new CancellationTokenSource();
        _running = cancel;
        _rpc.Notify("blender/changed", null);
        try
        {
            return await work(cancel.Token);
        }
        catch (OperationCanceledException ex) when (cancel.IsCancellationRequested)
        {
            // Uma geração 3D cancelada conta o que houve com a cobrança: isso o usuário precisa ver.
            if (ex.Message.StartsWith("Geração cancelada", StringComparison.Ordinal) || ex.Message.StartsWith("Cancelado. O motor", StringComparison.Ordinal))
            {
                _rpc.Notify("blender/step", new AgentStep("status", ex.Message));
            }

            _rpc.Notify("blender/step", new AgentStep("status", "Parado. O que ficou pela metade se desfaz com Desfazer."));
            return default;
        }
        finally
        {
            _running = null;
            foreach (var ask in _asking.Keys)
            {
                if (_asking.TryRemove(ask, out var pending))
                {
                    pending.TrySetResult(false);
                }
            }

            foreach (var ask in _meshAsking.Keys)
            {
                if (_meshAsking.TryRemove(ask, out var pending))
                {
                    pending.TrySetResult(null);
                }
            }

            _gate.Release();
        }
    }

    /// <summary>Mostra o código ao usuário e espera a decisão (parar = não).</summary>
    private async Task<bool> AskPythonAsync(string code, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextAsk);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _asking[id] = answer;
        _rpc.Notify("blender/pythonAsk", new PythonAskDto(id, code));
        await using var stop = ct.Register(() => answer.TrySetCanceled(ct));
        return await answer.Task;
    }

    private async Task<BlenderStateDto> StopAsync()
    {
        TryCancel(_running);
        if (_link is { IsConnected: true } link)
        {
            await link.ControlAsync("parar");
        }

        _paused = false;
        return await StateAsync();
    }

    private async Task<BlenderStateDto> PauseAsync(bool paused)
    {
        await RequireLink().ControlAsync(paused ? "pausar" : "continuar");
        _paused = paused;
        return await StateAsync();
    }

    private Task<JsonElement> OperationAsync(BlenderOperationParams p, CancellationToken ct)
    {
        if (!PanelOperations.Contains(p.Op))
        {
            throw new AuthoringException($"Operação não permitida: {p.Op}.");
        }

        var link = RequireLink();
        EnsureFree();
        return link.CallAsync(p.Op, p.Args, ct);
    }

    private async Task<BlenderCaptureDto> CaptureAsync(CancellationToken ct)
    {
        var capture = await RequireLink().CaptureAsync(ct);
        return new BlenderCaptureDto("data:image/jpeg;base64," + Convert.ToBase64String(capture.Jpeg), capture.Width, capture.Height);
    }

    // ------------------------------------------------------------------ enviar ao jogo

    private async Task<BlenderSendResultDto> SendAsync(BlenderSendParams p)
    {
        var link = RequireLink();
        var result = await ExclusiveAsync(ct => _sender.SendAsync(
            link, p.Character, p.Name ?? string.Empty, p.Draft, null, progress => _rpc.Notify("blender/sendProgress", progress), ct));
        if (result is null)
        {
            return new BlenderSendResultDto(false, "Envio cancelado: nada mudou no jogo.", await StateAsync());
        }

        _console.Write(result.Installed ? ScriptLogLevel.Info : ScriptLogLevel.Warning, "blender", result.Message);
        return new BlenderSendResultDto(result.Installed, result.Message, await StateAsync());
    }

    private async Task<BlenderSendResultDto> SendItemAsync(BlenderSendItemParams p)
    {
        var link = RequireLink();
        var result = await ExclusiveAsync(ct => _sender.SendItemAsync(
            link, p.Objects ?? [], p.Title ?? string.Empty, p.Weight, p.Material ?? "madeira", null,
            progress => _rpc.Notify("blender/sendProgress", progress), ct));
        if (result is null)
        {
            return new BlenderSendResultDto(false, "Envio cancelado: nada mudou no jogo.", await StateAsync());
        }

        _console.Write(result.Installed ? ScriptLogLevel.Info : ScriptLogLevel.Warning, "blender", result.Message);
        return new BlenderSendResultDto(result.Installed, result.Message, await StateAsync());
    }

    private async Task<BlenderSendResultDto> InstallAvatarsAsync(CancellationToken ct)
    {
        var result = await _sender.InstallAsync(ct);
        return new BlenderSendResultDto(result.Success, result.Message, await StateAsync());
    }
}
