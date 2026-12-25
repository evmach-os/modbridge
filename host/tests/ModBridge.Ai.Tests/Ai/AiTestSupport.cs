using System.Collections.Concurrent;
using System.Reflection;
using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;
using Capability = ModBridge.Protocol.V1.Capability;
using SessionInfo = ModBridge.Protocol.V1.SessionInfo;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>Utilidades dos testes da camada de IA (sem bridge: a sessão de jogo é montada à mão).</summary>
internal static class AiTestSupport
{
    /// <summary>Um PNG 1×1 válido.</summary>
    public static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Perfil <c>visao</c>: o modelo com imagem do motor falso.</summary>
    public static AiProfile Visao { get; } = new() { Name = "visao", Model = "gemma-4-E2B-it" };

    /// <summary>Perfil <c>rapido</c>: o modelo sem imagem, com reserva em <c>visao</c>.</summary>
    public static AiProfile Rapido { get; } = new() { Name = "rapido", Model = "Qwen3.5-0.8B", Fallback = ["visao"] };

    /// <summary>
    /// Uma <see cref="GameSession"/> sem bridge (o construtor é interno ao SDK: reflexão), com as capacidades dadas.
    /// O cliente aponta para um pipe que não existe — os testes não chamam o jogo.
    /// </summary>
    public static GameSession FakeSession(string id = "teste-1", params string[] capabilities) =>
        FakeSession(id, capabilities.Select(c => new Capability { Name = c, Version = 1 }));

    /// <summary>Como <see cref="FakeSession(string, string[])"/>, com as capacidades prontas (com <c>params</c>).</summary>
    public static GameSession FakeSession(string id, IEnumerable<Capability> capabilities)
    {
        var client = ModBridgeClient.Create(ControlAddress.Pipe("mb-ai-tests-sem-bridge-" + Guid.NewGuid().ToString("N")));
        var info = new SessionInfo { Id = id, Game = "teste", GameVersion = "1.0" };
        var caps = new CapabilitySet(capabilities);
        var ctor = typeof(GameSession).GetConstructor(
                       BindingFlags.Instance | BindingFlags.NonPublic,
                       binder: null,
                       [typeof(ModBridgeClient), typeof(SessionInfo), typeof(CapabilitySet)],
                       modifiers: null)
                   ?? throw new InvalidOperationException("GameSession mudou: o construtor interno (client, info, capabilities) não existe mais.");
        return (GameSession)ctor.Invoke([client, info, caps]);
    }

    /// <summary>Configurações com os perfis dados (e <c>padrao</c>) apontando para <paramref name="address"/>.</summary>
    public static AiSettings Settings(string? address, params AiProfile[] profiles)
    {
        var dict = new Dictionary<string, AiProfile>(StringComparer.Ordinal);
        foreach (var p in profiles)
        {
            dict[p.Name] = p;
        }

        dict.TryAdd(AiSettings.DefaultProfileName, new AiProfile());
        return new AiSettings { Address = address, Profiles = dict };
    }

    /// <summary>Um ambiente de IA sobre uma sessão falsa.</summary>
    public static AiEnvironment NewEnvironment(AiSettings settings, CapturingAiLog? log = null, GameSession? session = null, EventMemory? memory = null)
    {
        session ??= FakeSession();
        return new AiEnvironment(session.Client, session, settings, log, memory);
    }

    /// <summary>Sobe um <see cref="FakeMotor"/> (pula fora do Windows: o transporte é named pipe).</summary>
    public static async Task<FakeMotor> StartMotorAsync(FakeMotorOptions? options = null)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o FakeMotor usa named pipe (Kestrel no Windows).");
        return await FakeMotor.StartAsync(options);
    }

    /// <summary>Um endereço de motor que não existe (motor fechado).</summary>
    public static string MissingMotorAddress() => "pipe://mb-ai-tests-sem-motor-" + Guid.NewGuid().ToString("N");

    /// <summary>Uma fonte única por teste (o rastro é do processo: os testes filtram por ela).</summary>
    public static string NewSource() => "teste:" + Guid.NewGuid().ToString("N");

    /// <summary>As chamadas do rastro feitas por <paramref name="source"/>.</summary>
    public static IReadOnlyList<AiCallRecord> TraceOf(string source) =>
        AiTrace.Recent(200).Where(r => r.Source == source).ToList();

    /// <summary>Espera a condição (o motor falso trata algumas mensagens em segundo plano).</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string what, TimeSpan? timeout = null)
    {
        var limit = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow > limit)
            {
                Assert.Fail($"tempo esgotado esperando: {what}");
            }

            await Task.Delay(20, Ct);
        }
    }
}

/// <summary>Log que guarda as mensagens.</summary>
internal sealed class CapturingAiLog : IAiLog
{
    private readonly ConcurrentQueue<(string Level, string Message)> _lines = new();

    public IReadOnlyList<(string Level, string Message)> Lines => _lines.ToList();

    public IReadOnlyList<string> Warnings => _lines.Where(l => l.Level == "warning").Select(l => l.Message).ToList();

    public void Debug(string message) => _lines.Enqueue(("debug", message));

    public void Info(string message) => _lines.Enqueue(("info", message));

    public void Warning(string message) => _lines.Enqueue(("warning", message));

    public void Error(string message, Exception? ex = null) => _lines.Enqueue(("error", message));
}

/// <summary>Relógio manual para a memória de eventos.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}
