using System.IO;
using ModBridge.Ai;
using ModBridge.Authoring;
using ModBridge.Authoring.Agents;
using ModBridge.Authoring.Coding;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Painel "Programar" (<c>coding/*</c>, formatos no README): o motor-llm como IA de programação do projeto aberto. Lê, propõe,
/// compila e corrige pela <see cref="CodingAgent"/>; nada vai ao disco até o usuário aplicar o diff, e cada aplicação se desfaz.
/// A sessão (conversa e propostas) é do projeto aberto: abrir outro começa uma nova.
/// </summary>
internal sealed class CodingService : IAsyncDisposable
{
    private readonly JsonRpcHost _rpc;
    private readonly ProjectService _projects;
    private readonly AiStudioService _ai;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CodingAgent? _agent;
    private string? _directory;
    private string _lastPrompt = string.Empty;
    private CodingBuild? _build;
    private CancellationTokenSource? _running;

    public CodingService(JsonRpcHost rpc, ProjectService projects, AiStudioService ai)
    {
        _rpc = rpc;
        _projects = projects;
        _ai = ai;
        rpc.Handle<CodingStateDto>("coding/state", _ => AuthoringErrors.Run(StateAsync));
        rpc.Handle<AgentRunParams, CodingStateDto>("coding/run", (p, _) => AuthoringErrors.Run(() => RunAsync(p)));
        rpc.Handle<object?>("coding/stop", _ =>
        {
            _running?.Cancel();
            return Task.FromResult<object?>(null);
        });
        rpc.Handle<CodingStateDto>("coding/reset", _ => AuthoringErrors.Run(ResetAsync));
        rpc.Handle<CodingFilesParams, CodingChangeDto>("coding/apply", (p, _) => AuthoringErrors.Run(() => ChangeAsync(e => e.Apply(Title(), p.Paths))));
        rpc.Handle<CodingChangeDto>("coding/undo", _ => AuthoringErrors.Run(() => ChangeAsync(e => e.Undo())));
        rpc.Handle<CodingFilesParams, CodingStateDto>("coding/discard", (p, _) => AuthoringErrors.Run(async () =>
        {
            (await AgentAsync()).Edits.Discard(p.Paths);
            return await StateAsync();
        }));
    }

    /// <summary>Cada passo da IA, também para o painel "Criar mod". Sai de qualquer thread.</summary>
    internal event Action<AgentStep>? Stepped;

    /// <summary>Recusa (com exceção) uma aplicação pedida no painel; recebe a pasta do projeto.</summary>
    internal Action<string>? BeforeApply { get; set; }

    /// <summary>A IA está escrevendo agora?</summary>
    internal bool IsRunning => _running is not null;

    /// <summary>Para o pedido em andamento.</summary>
    internal void Stop() => _running?.Cancel();

    public async ValueTask DisposeAsync()
    {
        _running?.Cancel();
        if (_agent is { } agent)
        {
            await agent.DisposeAsync();
        }
    }

    private string Title() => _lastPrompt.Length <= 80 ? _lastPrompt : _lastPrompt[..80] + "…";

    private async Task<CodingStateDto> RunAsync(AgentRunParams p)
    {
        await ExecuteAsync(p.Prompt, p.Profile, p.Model, CancellationToken.None);
        return await StateAsync();
    }

    /// <summary>Um pedido até o fim (nulo = parado pelo usuário). As mudanças ficam propostas, como sempre.</summary>
    internal async Task<CodingResult?> ExecuteAsync(string? prompt, string? profile, string? model, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0))
        {
            throw new AuthoringException("A IA ainda está trabalhando no pedido anterior: espere ou clique em Parar.");
        }

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            _running = cancel;
            var agent = await AgentAsync();
            _lastPrompt = prompt?.Trim() ?? string.Empty;
            var result = await agent.RunAsync(_lastPrompt, _ai.ChooseModel(profile, model), cancel.Token);
            _build = result.Build ?? _build;
            return result;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Report(new AgentStep("status", "Parado por você. O que já foi proposto continua para revisar."));
            return null;
        }
        finally
        {
            _running = null;
            _gate.Release();
        }
    }

    /// <summary>Compila as propostas.</summary>
    internal async Task<CodingBuild> CompileAsync(CancellationToken ct) => await (await AgentAsync()).CompileAsync(ct);

    /// <summary>Grava todas as propostas (o "Desfazer" do painel também as devolve).</summary>
    internal async Task<AppliedBatch> ApplyAsync(string title) => (await AgentAsync()).Edits.Apply(title);

    /// <summary>Joga fora as propostas.</summary>
    internal async Task DiscardAsync() => (await AgentAsync()).Edits.Discard();

    private async Task<CodingChangeDto> ChangeAsync(Func<EditSession, AppliedBatch> change)
    {
        if (_running is not null)
        {
            throw new AuthoringException("Espere a IA terminar (ou clique em Parar) antes de mexer nas propostas.");
        }

        var edits = (await AgentAsync()).Edits;
        BeforeApply?.Invoke(edits.Sandbox.Root);
        var batch = change(edits);
        return new CodingChangeDto(
            batch.Files.Select(f => Path.Combine(edits.Sandbox.Root, f.Replace('/', Path.DirectorySeparatorChar))).ToList(), await StateAsync());
    }

    private async Task<CodingStateDto> ResetAsync()
    {
        if (_running is not null)
        {
            throw new AuthoringException("Espere a IA terminar (ou clique em Parar) antes de começar outra conversa.");
        }

        await (await AgentAsync()).ResetAsync();
        return await StateAsync();
    }

    private async Task<CodingStateDto> StateAsync()
    {
        if (_projects.Current is null)
        {
            return new CodingStateDto(null, false, false, null, false, [], [], 0, 0);
        }

        var agent = await AgentAsync();
        return new CodingStateDto(
            _directory, _projects.Current.IsLinked, _running is not null, agent.Model, agent.IsOnline,
            agent.Edits.Changes(), agent.Edits.Applied, _build?.Errors.Count ?? 0, _build?.Warnings.Count ?? 0);
    }

    /// <summary>O agente do projeto aberto (novo quando o projeto muda).</summary>
    private async Task<CodingAgent> AgentAsync()
    {
        var project = _projects.Current ?? throw new AuthoringException("Abra um projeto primeiro: a IA programa nos scripts dele.");
        if (_agent is not null && PathUtil.SamePath(_directory, project.Directory))
        {
            return _agent;
        }

        if (_running is not null)
        {
            _running.Cancel(); // o projeto mudou no meio de um pedido
        }

        var old = _agent;
        _agent = new CodingAgent(project, new EditSession(new ProjectSandbox(project.Directory), new ProjectWriter(_projects)), Report);
        _directory = project.Directory;
        _build = null;
        if (old is not null)
        {
            await old.DisposeAsync();
        }

        return _agent;
    }

    private void Report(AgentStep step)
    {
        _rpc.Notify("coding/step", step);
        Stepped?.Invoke(step);
    }

    /// <summary>Grava pelo <see cref="ProjectService"/>: o editor, o Roslyn e o observador de arquivos ficam em dia.</summary>
    internal sealed class ProjectWriter(ProjectService projects) : IProjectWriter
    {
        public void Write(string fullPath, string text) => projects.WriteFile(fullPath, text);

        public void Delete(string fullPath) => projects.DeleteFile(fullPath);
    }
}

/// <summary>Erros esperados da criação assistida → mensagem e código para o front-end.</summary>
internal static class AuthoringErrors
{
    public static async Task<T> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (OnlineConsentException ex)
        {
            throw new RpcException(ex.Message, "consent");
        }
        catch (ModBridge.Authoring.Blender.BlenderOperationException ex)
        {
            throw new RpcException(ex.Message, ex.Code);
        }
        catch (AiException ex)
        {
            throw new StudioException(ex.Message);
        }
    }
}
