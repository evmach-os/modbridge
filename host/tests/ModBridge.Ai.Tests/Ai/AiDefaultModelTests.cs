using System.Text.Json;
using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>
/// Coleção em série: <see cref="AiMotors.DefaultModel"/> é do processo. Com <c>DisableParallelization</c>, o xUnit roda
/// esta coleção depois das paralelas, sozinha — os outros testes nunca veem o modelo padrão trocado.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AiDefaultModelCollection
{
    public const string Name = "ia-modelo-padrao";
}

/// <summary>
/// O modelo de IA padrão do ModBridge (<see cref="AiMotors.DefaultModel"/>) e os perfis por modelo
/// (<see cref="AiSettings.ProfileForModel"/>, <c>modelo:&lt;nome&gt;</c>): resolução, limites do perfil padrão, o que chega
/// ao motor e a pré-carga.
/// </summary>
[Collection(AiDefaultModelCollection.Name)]
public sealed class AiDefaultModelTests : IDisposable
{
    /// <summary>Como a seção "ai" do nativo parceiro-ia: o perfil padrão fixa um modelo e tem limites próprios.</summary>
    private const string PinnedDefaultSection = """
        {
          "defaultProfile": "gemma-4-E4B-it",
          "profiles": {
            "gemma-4-E4B-it": { "model": "gemma-4-E4B-it", "device": "gpu:0", "preload": true, "timeoutMs": 45000, "maxTokens": 160, "imageTokens": 140 },
            "gemma-4-E2B-it": { "model": "gemma-4-E2B-it", "device": "gpu:0", "timeoutMs": 30000, "maxTokens": 120 }
          }
        }
        """;

    private readonly string? _previous = AiMotors.DefaultModel;

    public AiDefaultModelTests() => AiMotors.DefaultModel = null;

    public void Dispose() => AiMotors.DefaultModel = _previous;

    [Fact]
    public void DefaultModel_TrimsAndEmptyMeansTheMotorDefault()
    {
        AiMotors.DefaultModel = "  Nemotron-Nano  ";
        Assert.Equal("Nemotron-Nano", AiMotors.DefaultModel);

        AiMotors.DefaultModel = "   ";
        Assert.Null(AiMotors.DefaultModel);
    }

    [Fact]
    public void TryNormalizeModelName_TrimsAndRejectsControlCharsAndLongNames()
    {
        Assert.True(AiMotors.TryNormalizeModelName("  gemma-4-E4B-it ", out var model, out var error));
        Assert.Equal("gemma-4-E4B-it", model);
        Assert.Null(error);

        Assert.True(AiMotors.TryNormalizeModelName(null, out model, out _));
        Assert.Equal("", model);

        Assert.False(AiMotors.TryNormalizeModelName("gemma\nqwen", out model, out error));
        Assert.Equal("", model);
        Assert.Contains("quebra de linha", error, StringComparison.Ordinal);

        Assert.False(AiMotors.TryNormalizeModelName(new string('a', AiMotors.MaxModelNameLength + 1), out _, out error));
        Assert.Contains("200", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_ProfileWithoutModel_UsesTheModBridgeDefault_AndFollowsChanges()
    {
        var settings = ParseJson("""
            {
              "profiles": {
                "padrao": { "system": "Seja breve.", "maxTokens": 50 },
                "visao": { "model": "gemma-4-E2B-it" }
              }
            }
            """);

        // Sem modelo padrão do ModBridge: vazio (= o padrão do motor), como antes.
        Assert.Equal("", settings.Resolve(null).Model);
        Assert.Equal("", AiSettings.Default.Resolve(null).Model);

        AiMotors.DefaultModel = "Nemotron-Nano";
        var padrao = settings.Resolve(null);
        Assert.Equal("padrao", padrao.Name);
        Assert.Equal("Nemotron-Nano", padrao.Model);
        Assert.Equal("Seja breve.", padrao.SystemPrompt); // o resto do perfil fica
        Assert.Equal(50, padrao.MaxTokens);
        Assert.Equal("Nemotron-Nano", AiSettings.Default.Resolve("padrao").Model); // o "padrao" implícito também
        Assert.Equal("gemma-4-E2B-it", settings.Resolve("visao").Model);          // perfil com modelo não muda

        // Trocar no Studio vale no próximo Resolve (sem recarregar nada); o manifesto não muda.
        AiMotors.DefaultModel = "gemma-4-E4B-it";
        Assert.Equal("gemma-4-E4B-it", settings.Resolve(null).Model);
        Assert.Equal("", settings.Profiles["padrao"].Model);

        AiMotors.DefaultModel = null;
        Assert.Equal("", settings.Resolve(null).Model);
    }

    [Fact]
    public void ProfileForModel_EmptyOrNull_IsTheDefaultProfile_WhenItHasNoModel()
    {
        Assert.Equal("padrao", AiSettings.Default.ProfileForModel(null));
        Assert.Equal("padrao", AiSettings.Default.ProfileForModel(""));
        Assert.Equal("padrao", AiSettings.Default.ProfileForModel("   "));

        var free = ParseJson("""{ "defaultProfile": "fala", "profiles": { "fala": { "system": "Você é um NPC." } } }""");
        Assert.Equal("fala", free.ProfileForModel(""));

        AiMotors.DefaultModel = "Nemotron-Nano";
        Assert.Equal("Nemotron-Nano", free.Resolve(free.ProfileForModel("")).Model);
    }

    [Fact]
    public void ProfileForModel_EmptyWithPinnedDefault_FollowsTheModBridgeDefault_WithTheDefaultLimits()
    {
        var settings = ParseJson(PinnedDefaultSection);

        var name = settings.ProfileForModel("");
        Assert.Equal(AiSettings.DefaultModelProfileName, name);
        Assert.Equal("modelo:padrao", name);

        var profile = settings.Resolve(name);
        Assert.Equal("modelo:padrao", profile.Name);
        Assert.Equal("", profile.Model);                         // sem padrão do ModBridge: o padrão do motor
        Assert.Equal(TimeSpan.FromSeconds(45), profile.Timeout); // os limites do perfil padrão do projeto
        Assert.Equal(160, profile.MaxTokens);
        Assert.Null(profile.Device);
        Assert.False(profile.Preload);

        AiMotors.DefaultModel = "Nemotron-Nano";
        Assert.Equal("Nemotron-Nano", settings.Resolve(name).Model);
        Assert.Equal("gemma-4-E4B-it", settings.Resolve(null).Model); // o perfil padrão fixo continua fixo
    }

    [Fact]
    public void ProfileForModel_ExistingProfile_ByNameFirst_ThenTheDefaultProfile_ThenAnyWithThatModel()
    {
        var settings = ParseJson("""
            {
              "defaultProfile": "principal",
              "profiles": {
                "gemma-4-E4B-it": { "model": "gemma-4-E4B-it" },
                "leve": { "model": "gemma-4-E2B-it" },
                "principal": { "model": "gemma-4-E2B-it", "maxTokens": 99 },
                "rapido": { "model": "Qwen3.5-0.8B" }
              }
            }
            """);

        Assert.Equal("gemma-4-E4B-it", settings.ProfileForModel("gemma-4-E4B-it")); // valor antigo de "choice" (nome = modelo)
        Assert.Equal("rapido", settings.ProfileForModel("rapido"));                 // valor antigo que era nome de perfil
        Assert.Equal("principal", settings.ProfileForModel(" GEMMA-4-E2B-IT "));    // o perfil padrão tem esse modelo
        Assert.Equal("rapido", settings.ProfileForModel("qwen3.5-0.8b"));           // o primeiro com esse modelo
        Assert.Equal("padrao", settings.ProfileForModel("padrao"));
        Assert.Equal("modelo:Outro", settings.ProfileForModel("modelo:Outro"));     // já é um nome de perfil por modelo

        var noDefaultMatch = ParseJson("""{ "profiles": { "a": { "model": "m" }, "b": { "model": "m" } } }""");
        Assert.Equal("a", noDefaultMatch.ProfileForModel("m"));
    }

    [Fact]
    public void ProfileForModel_UnknownModel_IsAnAdHocProfile_WithTheDefaultProfileLimits()
    {
        var settings = ParseJson("""
            {
              "defaultProfile": "visao",
              "profiles": {
                "visao": { "model": "gemma-4-E2B-it", "device": "gpu:0", "preload": true, "system": "Você vê o jogo.", "maxTokens": 120,
                           "temperature": 0.2, "think": false, "priority": 3, "imageTokens": 280, "contextTokens": 300,
                           "conversationTokens": 4096, "timeoutMs": 30000, "maxCallsPerMinute": 5, "fallback": ["rapido"] },
                "rapido": { "model": "Qwen3.5-0.8B" }
              }
            }
            """);

        var name = settings.ProfileForModel(" Nemotron-Nano-9B ");
        Assert.Equal("modelo:Nemotron-Nano-9B", name);
        Assert.True(AiSettings.IsModelProfileName(name));

        AiMotors.DefaultModel = "outro-padrao"; // não muda um modelo escolhido
        var profile = settings.Resolve(name);
        Assert.Equal(name, profile.Name);
        Assert.Equal("Nemotron-Nano-9B", profile.Model);
        Assert.Equal("Você vê o jogo.", profile.SystemPrompt);
        Assert.Equal(120, profile.MaxTokens);
        Assert.Equal(0.2f, profile.Temperature!.Value);
        Assert.False(profile.Think);
        Assert.Equal(3, profile.Priority);
        Assert.Equal(280, profile.ImageTokens);
        Assert.Equal(300, profile.ContextTokens);
        Assert.Equal(4096, profile.ConversationTokens);
        Assert.Equal(TimeSpan.FromSeconds(30), profile.Timeout);
        Assert.Equal(5, profile.MaxCallsPerMinute);
        Assert.Equal(new[] { "rapido" }, profile.Fallback);
        Assert.Null(profile.Device);   // a placa esperada era a do outro modelo
        Assert.False(profile.Preload);

        // Não entra no manifesto nem na lista de perfis; sem modelo depois do prefixo, é desconhecido.
        Assert.DoesNotContain(name, settings.Profiles.Keys);
        Assert.False(AiSettings.IsModelProfileName("modelo:"));
        Assert.False(AiSettings.IsModelProfileName("modelo:   "));
        Assert.False(AiSettings.IsModelProfileName("visao"));
        Assert.False(AiSettings.IsModelProfileName(null));
        Assert.Throws<AiException>(() => settings.Resolve("modelo:"));
        Assert.Throws<AiException>(() => settings.Resolve("naoexiste"));

        // Sem a seção "ai": a base é o "padrao" implícito.
        var plain = AiSettings.Default.Resolve(AiSettings.Default.ProfileForModel("Qwen3.5-0.8B"));
        Assert.Equal("Qwen3.5-0.8B", plain.Model);
        Assert.Equal(new AiProfile().Timeout, plain.Timeout);
    }

    [Fact]
    public async Task Request_WithoutModel_SendsTheModBridgeDefault_AndTheAdHocProfileSendsItsModel()
    {
        await using var motor = await StartMotorAsync();
        var env = NewEnvironment(Settings(motor.AddressText));
        var source = NewSource();

        // Sem modelo padrão do ModBridge: o pedido vai sem modelo (o motor falso usa o padrão dele, gemma-4-E2B-it).
        await env.For(null, source).AskAsync("oi", ct: Ct);
        Assert.Equal("gemma-4-E2B-it", motor.Requests[^1].Model);

        // O modelo padrão do ModBridge (diálogo "IA e modelos") vale para o "padrao" já no próximo pedido.
        AiMotors.DefaultModel = "Qwen3.5-0.8B";
        var result = await env.For(null, source).Prompt("oi de novo").SendAsync(Ct);
        Assert.Equal("Qwen3.5-0.8B", motor.Requests[^1].Model);
        Assert.Equal("padrao", result.Profile);
        Assert.Equal("Qwen3.5-0.8B", result.Model);

        // Um modelo escolhido numa opção ai-model: o perfil por modelo leva esse modelo ao motor.
        AiMotors.DefaultModel = null;
        var client = env.For(null, source);
        var profile = client.ProfileForModel("Qwen3.5-0.8B");
        Assert.Equal("modelo:Qwen3.5-0.8B", profile);
        var chosen = await env.For(profile, source).Prompt("e agora?").SendAsync(Ct);
        Assert.Equal("Qwen3.5-0.8B", motor.Requests[^1].Model);
        Assert.Equal(profile, chosen.Profile);
        Assert.Contains(TraceOf(source), r => r.Profile == profile && r.Model == "Qwen3.5-0.8B");
    }

    [Fact]
    public async Task Preload_ProfileWithoutModel_LoadsTheModBridgeDefault()
    {
        await using var motor = await StartMotorAsync();
        var env = NewEnvironment(Settings(motor.AddressText, new AiProfile { Name = AiSettings.DefaultProfileName, Preload = true }));
        AiMotors.DefaultModel = "Qwen3.5-0.8B"; // no disco no motor falso

        await env.PreloadAsync(Ct);

        var qwen = (await motor.CreateClient().ListModelsAsync(Ct)).First(m => m.Name == "Qwen3.5-0.8B");
        Assert.True(qwen.IsReady, qwen.State);
    }

    private static AiSettings ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return AiSettings.Parse(doc.RootElement);
    }
}
