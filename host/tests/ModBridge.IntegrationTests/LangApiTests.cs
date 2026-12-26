using System.Text.Json;
using System.Text.Json.Serialization;
using ModBridge.ScriptEngine;
using ModBridge.Scripting;
using ModBridge.Scripting.Lang;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>A API dos scripts é a do SDK: o que fica de fora precisa de motivo.</summary>
public sealed class LangApiTests
{
    /// <summary>Motivos aceitos sem conferir um por um: valem para o tipo inteiro.</summary>
    private static readonly string[] s_reasons =
    [
        "uso interno", "fechado: disco, rede ou processo", "acesso cru ao bridge", "outra forma nos scripts", "token de cancelamento", "pixels ficam no C#",
    ];

    /// <summary>O resto do que ficou de fora, com o porquê. Método novo que não atravessa falha aqui até alguém decidir.</summary>
    private static readonly Dictionary<string, string> s_justified = new(StringComparer.Ordinal)
    {
        ["AiClient.DecideAsync"] = "decide(prompt, formato)",
        ["AiConversation.DecideAsync"] = "ai().request().inConversation(nome).decide(formato)",
        ["AiRequest.DecideAsync"] = "decide(formato)",
        ["AiRequest.DecideOrDefaultAsync"] = "decideOrDefault(formato, reserva)",
        ["AiRequest.VoteAsync"] = "vote(formato, perfis)",
        ["GameToolset.Add"] = "add(nome, descrição, formato, função)",
        ["CharacterMemory.GetFact"] = "getFact(nome, reserva)",
        ["GameToolset.StopWhen"] = "stopWhen(função)",
        ["ImpactBuilder.While"] = "while(função)",
        ["AudioReader.Read"] = "amostras de áudio ficam no C#",
        ["AudioReader.ReadSamples"] = "amostras de áudio ficam no C#",
        ["FrameReader.TryReadLatest"] = "pixels ficam no C#",
        ["FrameReader.TryReadNext"] = "pixels ficam no C#",
        ["Behavior.Completion"] = "waitFinished()",
        ["PlanRun.Completion"] = "waitFinished()",
    };

    /// <summary>Funções de tipos que atravessam só como dados, com o que o script usa no lugar.</summary>
    private static readonly Dictionary<string, string> s_dataMethods = new(StringComparer.Ordinal)
    {
        ["CapabilitySet"] = "a lista, session.hasCapability(nomes) e session.capabilityParam(nome, detalhe)",
        ["EventFilter"] = "só opções", ["ScreenshotOptions"] = "só opções", ["AudioClipOptions"] = "só opções", ["VideoClipOptions"] = "só opções",
        ["ActionArgs"] = "args.nome",
        ["GameEvent"] = "e.type e e.data.nome",
    };

    [Fact]
    public void EverythingLeftOut_HasAReason()
    {
        var unexplained = ApiMap.Shared.Skipped
            .Where(s => !s_reasons.Any(r => s.EndsWith(": " + r, StringComparison.Ordinal)))
            .Where(s => !s_justified.ContainsKey(s.Split(['(', ':'])[0].Split('`')[0]) && !s.Contains(".Completion:", StringComparison.Ordinal))
            .ToList();
        Assert.True(unexplained.Count == 0, "não atravessam para Lua e TypeScript e não têm motivo:\n" + string.Join("\n", unexplained));
    }

    /// <summary>O <c>ctx</c> dos scripts é escrito à mão: nada do C# pode ficar para trás sem motivo.</summary>
    [Fact]
    public void Context_HasEverythingTheCSharpOneHas()
    {
        string[] explained =
        [
            "ScriptName" /* name */, "FilePath" /* caminho do disco */, "Client" /* acesso cru; input e media saem dele */,
            "Log", "CancellationToken" /* cancelled */, "Fire", /* no preâmbulo */
        ];
        const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly;
        var ours = typeof(LangContext).GetMembers(Own).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var missing = typeof(ScriptContext).GetMembers(Own)
            .Where(m => m is System.Reflection.PropertyInfo or System.Reflection.MethodInfo { IsSpecialName: false })
            .Select(m => m.Name).Distinct().Where(n => !ours.Contains(n) && !explained.Contains(n)).ToList();
        Assert.True(missing.Count == 0, "faltam no ctx de Lua e TypeScript: " + string.Join(", ", missing));
    }

    /// <summary>Um tipo que atravessa só como dados não pode esconder uma função útil.</summary>
    [Fact]
    public void DataTypes_DoNotHideMethods()
    {
        string[] plain = ["Equals", "GetHashCode", "ToString", "Deconstruct", "GetEnumerator", "<Clone>$", "GetType", "CompareTo"];
        var lists = ApiMap.Shared.Types.Values.SelectMany(t => t.Properties.Select(p => p.Property.PropertyType).Concat(t.Methods.SelectMany(m => m.Overloads).Select(m => m.ReturnType)))
            .Where(t => typeof(System.Collections.IEnumerable).IsAssignableFrom(t));
        Assert.Contains(typeof(Sdk.CapabilitySet), lists);
        var hidden = Data().Concat(lists)
            .Where(t => t.Namespace?.StartsWith("ModBridge", StringComparison.Ordinal) == true && !t.IsEnum && !typeof(Google.Protobuf.IMessage).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(m => !m.IsSpecialName && m.DeclaringType?.Namespace?.StartsWith("ModBridge", StringComparison.Ordinal) == true && !plain.Contains(m.Name))
                .Select(m => $"{t.Name}.{m.Name}"))
            .Distinct(StringComparer.Ordinal).Where(m => !s_dataMethods.ContainsKey(m) && !s_dataMethods.ContainsKey(m.Split('.')[0])).ToList();
        Assert.True(hidden.Count == 0, "funções que os scripts não veem e não têm motivo:\n" + string.Join("\n", hidden));
    }

    [Fact]
    public void ClosedDoors_StayClosed()
    {
        var types = ApiMap.Shared.Types.Keys.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("MotorLlmClient", types);
        Assert.DoesNotContain("AiEnvironment", types);
        Assert.DoesNotContain("ModBridgeClient", types);
        Assert.DoesNotContain("ScriptContext", types);
        Assert.DoesNotContain("LlmToolbox", types);

        // Um tipo de dados nunca aceita um caminho escolhido pelo script, nem pelo construtor.
        var json = LangJson.Create(new LangObjects());
        const string Chosen = "C:\\Windows\\win.ini";
        var checkedPaths = 0;
        foreach (var type in Data().Where(t => !t.IsAbstract))
        {
            foreach (var name in json.GetTypeInfo(type).Properties.Where(p => LangObjects.IsPath(p.Name.TrimEnd('s')) && p.PropertyType != typeof(bool)).Select(p => (p.Name, p.PropertyType)))
            {
                Assert.True(name.PropertyType == typeof(string), $"{type.Name}.{name.Name}: caminho que não é um texto simples escapa da conferência");
                var error = Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize(JsonSerializer.Serialize(new Dictionary<string, string> { [name.Name] = Chosen }), type, json));
                Assert.Contains("não escolhem arquivos", error.Message, StringComparison.Ordinal);
                checkedPaths++;
            }
        }

        Assert.True(checkedPaths > 0);
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<Protocol.V1.Screenshot>(JsonSerializer.Serialize(new { path = Chosen }), json));

        // O que o ModBridge entregou pode voltar.
        var given = JsonSerializer.Serialize(new Protocol.V1.Screenshot { Path = Chosen }, json);
        Assert.Equal(Chosen, JsonSerializer.Deserialize<Protocol.V1.Screenshot>(given, json)!.Path);
        Assert.False(LangObjects.IsPath("profile"));
    }

    [Fact]
    public void EveryDataType_Converts()
    {
        var json = LangJson.Create(new LangObjects());
        foreach (var type in Data())
        {
            _ = json.GetConverter(type);
            _ = json.GetTypeInfo(type);
        }
    }

    [Fact]
    public void EditorTypes_AreValid_AndCoverTheContext()
    {
        var ts = LangTypes.TypeScript;
        Assert.Contains("interface Ctx {", ts, StringComparison.Ordinal);
        Assert.Contains("\"companion.interact\"", ts, StringComparison.Ordinal);
        Assert.Contains("getPlayers(): Promise<", ts, StringComparison.Ordinal);
        Assert.DoesNotMatch("`[0-9]", ts);
        Assert.DoesNotContain("Lang", ts, StringComparison.Ordinal);

        // O próprio motor confere a sintaxe dos dois.
        using (new Engine("javascript", new Dictionary<string, string> { ["t.ts"] = ts }, new Nobody()))
        {
        }

        using (new Engine("lua", new Dictionary<string, string> { ["t.lua"] = LangTypes.Lua.Replace("local ", "", StringComparison.Ordinal) }, new Nobody()))
        {
        }

        Assert.Contains("---@class Ctx", LangTypes.Lua, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "acao": ["atacar", "fugir"], "alvo": "string?: id do alvo", "passos": { "list": "integer" } }""",
        """{"type":"object","properties":{"acao":{"type":"string","enum":["atacar","fugir"]},"alvo":{"type":"string","description":"id do alvo"},"passos":{"type":"array","items":{"type":"integer"}}},"required":["acao","passos"],"additionalProperties":false}""")]
    public void DecisionFormat_BecomesASchema(string spec, string schema) => Assert.Equal(schema, LangSchema.Build(LangSchema.Parse(spec)));

    [Theory]
    [InlineData("""{ "a": "texto" }""", "\"a\": o tipo \"texto\" não existe")]
    [InlineData("""{ "a": { "b": 3 } }""", "\"a.b\"")]
    [InlineData("{}", "objeto com os campos")]
    public void DecisionFormat_ExplainsMistakes(string spec, string message) =>
        Assert.Contains(message, Assert.Throws<ArgumentException>(() => LangSchema.Build(LangSchema.Parse(spec))).Message, StringComparison.Ordinal);

    /// <summary>Tipos que são só dados, nos parâmetros e nas respostas.</summary>
    private static HashSet<Type> Data()
    {
        var found = new HashSet<Type>();
        foreach (var type in ApiMap.Shared.Types.Values)
        {
            foreach (var p in type.Properties)
            {
                Add(p.Property.PropertyType);
            }

            foreach (var m in type.Methods.SelectMany(m => m.Overloads))
            {
                Add(m.ReturnType);
                foreach (var p in ApiMap.Parameters(m))
                {
                    Add(p.ParameterType);
                }
            }
        }

        return found;

        void Add(Type t)
        {
            t = ApiMap.Unwrap(t, out _);
            if (t == typeof(void) || t == typeof(CancellationToken) || typeof(Delegate).IsAssignableFrom(t) || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
            {
                return;
            }

            if (!typeof(Google.Protobuf.IMessage).IsAssignableFrom(t) && ApiMap.ElementOf(t) is { } element && !(element.IsGenericType && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)))
            {
                t = ApiMap.Unwrap(element, out _);
            }

            if (!ApiMap.Shared.Types.ContainsKey(t))
            {
                found.Add(t);
            }
        }
    }

    [Theory]
    [InlineData("lua", "a.lua", "return { run = function(ctx) ctx.call('esperar') end }")]
    [InlineData("javascript", "a.ts", "export default { async run(ctx: any) { await ctx.call('esperar'); } };")]
    public async Task CancellingDuringACall_IsNotAScriptError(string language, string file, string text)
    {
        var host = new Waiting();
        using var engine = new Engine(language, new Dictionary<string, string> { [file] = text }, host);
        using var stop = new CancellationTokenSource();
        var running = engine.RunAsync(0, "run", "[null]"u8.ToArray(), stop.Token);
        host.Go.Release(); // só agora: o aviso do host fica depois do aviso do motor e roda primeiro
        await host.Called.WaitAsync(TestContext.Current.CancellationToken);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    /// <summary>O jogo que nunca responde: a chamada é cancelada um instante antes de o motor encerrar a tarefa.</summary>
    private sealed class Waiting : IEngineHost
    {
        public SemaphoreSlim Go { get; } = new(0);

        public SemaphoreSlim Called { get; } = new(0);

        public async Task<ReadOnlyMemory<byte>> CallAsync(ulong task, string name, JsonElement args, CancellationToken ct)
        {
            await Go.WaitAsync(CancellationToken.None);
            var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = ct.Register(() =>
            {
                never.SetCanceled(ct);
                Thread.Sleep(200);
            });
            Called.Release();
            await never.Task;
            return default;
        }

        public ReadOnlyMemory<byte> CallSync(string name, JsonElement args) => default;

        public void Unhandled(ulong task, EngineError error)
        {
        }
    }

    private sealed class Nobody : IEngineHost
    {
        public Task<ReadOnlyMemory<byte>> CallAsync(ulong task, string name, JsonElement args, CancellationToken ct) => throw new NotSupportedException();

        public ReadOnlyMemory<byte> CallSync(string name, JsonElement args) => default;

        public void Unhandled(ulong task, EngineError error)
        {
        }
    }
}
