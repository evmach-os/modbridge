using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModBridge.ScriptEngine;

/// <summary>Erro de um script, com o lugar no arquivo original (linha 0 = desconhecida).</summary>
/// <param name="Kind"><c>script</c>, <c>timeout</c> ou <c>cancelled</c>.</param>
/// <param name="File">Arquivo, relativo ao projeto.</param>
/// <param name="Line">Linha, a partir de 1.</param>
/// <param name="Column">Coluna, a partir de 1 (0 = desconhecida).</param>
/// <param name="Message">Mensagem, sem o lugar.</param>
public sealed record EngineError(string Kind, string File, int Line, int Column, string Message);

/// <summary>O que um arquivo exporta.</summary>
/// <param name="File">Caminho relativo ao projeto, com <c>/</c>.</param>
/// <param name="Functions">Funções exportadas.</param>
/// <param name="Fields">Os outros campos.</param>
public sealed record EngineComponent(string File, IReadOnlyList<string> Functions, JsonElement Fields);

/// <summary>Limites do motor.</summary>
/// <param name="Memory">Memória de todos os scripts, em bytes.</param>
/// <param name="SliceMs">Tempo máximo de um trecho, entre voltar a rodar e pausar.</param>
/// <param name="LoadMs">Tempo máximo para carregar cada arquivo.</param>
public sealed record EngineLimits(long Memory = 256L << 20, int SliceMs = 500, int LoadMs = 5000);

/// <summary>Falha de carga: um erro por problema encontrado.</summary>
public sealed class EngineLoadException(IReadOnlyList<EngineError> errors)
    : Exception(string.Join(Environment.NewLine, errors.Select(e => e.Line > 0 ? $"{e.File}:{e.Line}: {e.Message}" : e.Message)))
{
    /// <summary>Os erros.</summary>
    public IReadOnlyList<EngineError> Errors { get; } = errors;
}

/// <summary>Uma função de script falhou.</summary>
public sealed class EngineException(EngineError error)
    : Exception(error.Line > 0 ? $"{error.File}:{error.Line}: {error.Message}" : error.Message)
{
    /// <summary>O erro.</summary>
    public EngineError Error { get; } = error;
}

/// <summary>Quem responde aos scripts.</summary>
public interface IEngineHost
{
    /// <summary>Chamada que pausa o script. Roda fora do motor; responde JSON (vazio = nulo), e uma exceção vira erro no script.</summary>
    Task<ReadOnlyMemory<byte>> CallAsync(ulong task, string name, JsonElement args, CancellationToken ct);

    /// <summary>Função respondida na hora. Não pode chamar o motor.</summary>
    ReadOnlyMemory<byte> CallSync(string name, JsonElement args);

    /// <summary>Promessa rejeitada que ninguém esperou (faltou um <c>await</c>).</summary>
    void Unhandled(ulong task, EngineError error);
}

/// <summary>
/// Os scripts de um projeto em Lua ou em JavaScript/TypeScript. Um trecho roda de cada vez; quem espera o jogo solta a vez.
/// </summary>
public sealed class Engine : IDisposable
{
    private static readonly TimeSpan s_lockTimeout = TimeSpan.FromSeconds(10);

    [ThreadStatic]
    private static bool t_inside;

    private readonly object _lock = new();
    private readonly Dictionary<ulong, Running> _tasks = [];
    private readonly IEngineHost _host;
    private GCHandle _self;
    private nint _engine;
    private ulong _nextTask;

    /// <summary>Carrega os arquivos (caminho relativo com <c>/</c> → texto).</summary>
    /// <param name="language"><c>lua</c> ou <c>javascript</c>.</param>
    /// <param name="files">Arquivos.</param>
    /// <param name="host">Quem responde às chamadas.</param>
    /// <param name="types">Tipos com funções (<c>Types</c> em <c>mb-script/src/lib.rs</c>); indefinido = nenhum.</param>
    /// <param name="limits">Limites (nulo = padrão).</param>
    /// <exception cref="EngineLoadException">Algum arquivo tem erro.</exception>
    public Engine(string language, IReadOnlyDictionary<string, string> files, IEngineHost host, JsonElement types = default, EngineLimits? limits = null)
    {
        _host = host;
        if (NativeMethods.GetAbi() != NativeMethods.Abi)
        {
            throw new InvalidOperationException("O mb_script.dll é de outra versão do ModBridge.");
        }

        var request = JsonSerializer.SerializeToUtf8Bytes(new LoadRequest(language, files, types.ValueKind == JsonValueKind.Undefined ? null : types, limits ?? new EngineLimits()), EngineJson.Default.LoadRequest);
        _self = GCHandle.Alloc(this);
        NativeMethods.Text text;
        unsafe
        {
            _engine = NativeMethods.Load(request, (nuint)request.Length, &OnSync, GCHandle.ToIntPtr(_self), out text);
        }

        var result = JsonSerializer.Deserialize(NativeMethods.Take(text), EngineJson.Default.LoadResult)!;
        if (_engine == 0)
        {
            _self.Free();
            throw new EngineLoadException(result.Errors ?? []);
        }

        Components = result.Components ?? [];
    }

    /// <summary>Componentes, na ordem dos arquivos.</summary>
    public IReadOnlyList<EngineComponent> Components { get; }

    /// <summary>Memória em uso pelos scripts, em bytes.</summary>
    public long Memory
    {
        get
        {
            lock (_lock)
            {
                return _engine == 0 ? 0 : (long)NativeMethods.Memory(_engine);
            }
        }
    }

    /// <summary>
    /// Roda uma função de um componente até o fim. <paramref name="args"/> é um array JSON: o objeto do <c>ctx</c> (ou nulo) e
    /// os argumentos seguintes.
    /// </summary>
    /// <exception cref="EngineException">Erro no script ou tempo esgotado.</exception>
    /// <exception cref="OperationCanceledException">Cancelada.</exception>
    public Task<JsonElement> RunAsync(int component, string function, ReadOnlyMemory<byte> args, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var running = new Running(ct);
        ulong task;
        Enter();
        try
        {
            Handle(Start(running, component, function, args, out task));
        }
        finally
        {
            Monitor.Exit(_lock);
        }

        if (ct.CanBeCanceled && !running.Result.Task.IsCompleted)
        {
            var registration = ct.UnsafeRegister(_ => Cancel(task), null);
            _ = running.Result.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        return running.Result.Task;
    }

    /// <summary>
    /// Roda uma função que não pode esperar. Se ela esperar, é encerrada sem que a chamada chegue ao jogo.
    /// </summary>
    /// <exception cref="EngineException">Erro no script, tempo esgotado ou <c>wait</c> (tentou esperar).</exception>
    public JsonElement RunNow(int component, string function, ReadOnlyMemory<byte> args)
    {
        var running = new Running(CancellationToken.None);
        Enter();
        try
        {
            var events = Start(running, component, function, args, out var task);
            if (events.Any(e => e.Task == task && e.Type is "done" or "failed"))
            {
                Handle(events);
            }
            else
            {
                var file = component < Components.Count && !function.StartsWith('$') ? Components[component].File : string.Empty;
                running.Result.SetException(new EngineException(new EngineError("wait", file, 0, 0,
                    (file.Length > 0 ? file + ": " : string.Empty) + "aqui o script não pode esperar; use ctx.fire(...) para deixar a chamada rodando, ou uma ação assíncrona")));
                _tasks.Remove(task);
                Take(NativeMethods.Cancel(_engine, task));
            }
        }
        finally
        {
            Monitor.Exit(_lock);
        }

        return running.Result.Task.GetAwaiter().GetResult();
    }

    /// <summary>Pega a vez no motor. Quem é chamado pelo próprio script não pode chamar o motor de volta.</summary>
    private void Enter()
    {
        if (t_inside)
        {
            throw new InvalidOperationException("uma função do script foi chamada no meio de outra que não espera; chame de fora dela");
        }

        if (!Monitor.TryEnter(_lock, s_lockTimeout))
        {
            throw new TimeoutException("o motor de scripts está ocupado há tempo demais");
        }
    }

    private List<EngineEvent> Start(Running running, int component, string function, ReadOnlyMemory<byte> args, out ulong task)
    {
        ObjectDisposedException.ThrowIf(_engine == 0, this);
        task = ++_nextTask;
        _tasks[task] = running;
        var name = Encoding.UTF8.GetBytes(function);
        return Take(NativeMethods.Start(_engine, task, (nuint)component, name, (nuint)name.Length, args.Span, (nuint)args.Length));
    }

    private static List<EngineEvent> Take(NativeMethods.Text text) =>
        JsonSerializer.Deserialize(NativeMethods.Take(text), EngineJson.Default.ListEngineEvent)!;

    /// <summary>Encerra uma tarefa que está esperando.</summary>
    private void Cancel(ulong task) => Outside(() => Handle(Take(NativeMethods.Cancel(_engine, task))));

    /// <summary>
    /// Entra no motor, se ele ainda está aberto. No meio de uma função respondida na hora (um script que cancela outra ação), a
    /// thread já está dentro dele, e voltar travaria tudo: fica para outra thread, logo depois.
    /// </summary>
    private void Outside(Action action)
    {
        if (t_inside)
        {
            _ = Task.Run(() => Outside(action));
            return;
        }

        lock (_lock)
        {
            if (_engine != 0)
            {
                action();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => Outside(() =>
    {
        NativeMethods.Close(_engine);
        _engine = 0;
        _self.Free();
        foreach (var running in _tasks.Values)
        {
            running.Result.TrySetCanceled();
        }

        _tasks.Clear();
    });

    /// <summary>Trata o que aconteceu num trecho. Precisa de <see cref="_lock"/>.</summary>
    private void Handle(List<EngineEvent> events)
    {
        foreach (var e in events)
        {
            switch (e.Type)
            {
                case "call":
                    var ct = _tasks.TryGetValue(e.Task, out var caller) ? caller.Token : CancellationToken.None;
                    _ = Task.Run(() => AnswerAsync(e, ct), CancellationToken.None);
                    break;
                case "done" when _tasks.Remove(e.Task, out var done):
                    done.Result.TrySetResult(e.Result);
                    break;
                case "failed" when _tasks.Remove(e.Task, out var failed):
                    if (e.Error!.Kind == "cancelled")
                    {
                        failed.Result.TrySetCanceled(failed.Token);
                    }
                    else
                    {
                        failed.Result.TrySetException(new EngineException(e.Error));
                    }

                    break;
                case "unhandled":
                    _ = Task.Run(() => _host.Unhandled(e.Task, e.Error!), CancellationToken.None);
                    break;
            }
        }
    }

    private async Task AnswerAsync(EngineEvent e, CancellationToken ct)
    {
        ReadOnlyMemory<byte> value;
        var ok = 1;
        try
        {
            value = await _host.CallAsync(e.Task, e.Name!, e.Args, ct).ConfigureAwait(false);
            value = value.IsEmpty ? "null"u8.ToArray() : value;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Quem chamou foi cancelado: a tarefa acaba aqui, sem o script receber isso como erro dele.
            Cancel(e.Task);
            return;
        }
        catch (Exception ex)
        {
            ok = 0;
            value = Encoding.UTF8.GetBytes(ex.Message);
        }

        Outside(() => Handle(Take(NativeMethods.Resume(_engine, e.Call, ok, value.Span, (nuint)value.Length))));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnSync(nint user, byte* name, nuint nameLength, byte* args, nuint argsLength, nint reply)
    {
        var ok = 1;
        ReadOnlyMemory<byte> value;
        t_inside = true;
        try
        {
            var engine = (Engine)GCHandle.FromIntPtr(user).Target!;
            var reader = new Utf8JsonReader(new ReadOnlySpan<byte>(args, (int)argsLength));
            value = engine._host.CallSync(Encoding.UTF8.GetString(name, (int)nameLength), JsonElement.ParseValue(ref reader));
            value = value.IsEmpty ? "null"u8.ToArray() : value;
        }
        catch (Exception ex)
        {
            ok = 0;
            value = Encoding.UTF8.GetBytes(ex.Message);
        }
        finally
        {
            t_inside = false;
        }

        NativeMethods.Answer(reply, ok, value.Span, (nuint)value.Length);
    }

    private sealed class Running(CancellationToken token)
    {
        public CancellationToken Token { get; } = token;

        public TaskCompletionSource<JsonElement> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

internal sealed record LoadRequest(string Language, IReadOnlyDictionary<string, string> Files, JsonElement? Types, EngineLimits Limits);

internal sealed record LoadResult(List<EngineComponent>? Components, List<EngineError>? Errors);

internal sealed record EngineEvent(string Type, ulong Task, ulong Call, string? Name, JsonElement Args, JsonElement Result, EngineError? Error);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LoadRequest))]
[JsonSerializable(typeof(LoadResult))]
[JsonSerializable(typeof(List<EngineEvent>))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class EngineJson : JsonSerializerContext;
