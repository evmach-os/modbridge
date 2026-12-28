using System.Reflection;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Memory;
using ModBridge.Protocol.V1;
using ModBridge.Scripting;
using ModBridge.Sdk;
using ModBridge.Testing;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Sugestões de pesos do nível 4 (NIVEL-4-E-PLANOS §9.3) com o <see cref="FakeMotor"/>: revisão das decisões da luta,
/// validação, no máximo 3, pendentes em <c>sugestoes.json</c>, aceitar (pelo caminho de impacts/set e priors/set),
/// recusar, e sem IA (motor fechado ou modelo carregando) nada acontece.
/// </summary>
[Collection(TimedCollection.Name)]
public sealed class LearningSuggestionsTests : IDisposable
{
    private const string Reflex = "combate";

    private readonly string _dir = TestUtil.NewTempDirectory("sugestoes");
    private readonly CapturingLog _log = new("sugestoes", echo: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Root => Path.Combine(_dir, ".state", "aprendizado");

    private string Manifest => Path.Combine(_dir, ScriptProject.ManifestFileName);

    public void Dispose() => TestUtil.TryDelete(_dir);

    [Fact]
    public async Task Review_KeepsAtMostThreeValidSuggestions_AsPending()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("""
            { "sugestoes": [
              { "tipo": "impacto", "reflexo": "combate", "id": "levei_dano", "caracteristica": null, "valor": null, "acao": null,
                "atual": -1, "sugerido": -2, "motivo": "o creeper explodiu duas vezes perto" },
              { "tipo": "bom_senso", "reflexo": "combate", "id": null, "caracteristica": "ameaca", "valor": "creeper", "acao": "recuar",
                "atual": 2, "sugerido": 4, "motivo": "atacar creeper deu ruim" },
              { "tipo": "impacto", "reflexo": "combate", "id": "nao_existe", "caracteristica": null, "valor": null, "acao": null,
                "atual": 0, "sugerido": 1, "motivo": "inventado" },
              { "tipo": "bom_senso", "reflexo": "combate", "id": null, "caracteristica": "ameaca", "valor": "zumbi", "acao": "voar",
                "atual": 0, "sugerido": 1, "motivo": "ação que não existe" },
              { "tipo": "bom_senso", "reflexo": "combate", "id": null, "caracteristica": "ameaca", "valor": "creeper", "acao": "atacar",
                "atual": 0, "sugerido": -3, "motivo": "evitar atacar creeper" },
              { "tipo": "impacto", "reflexo": "combate", "id": "levei_dano", "caracteristica": null, "valor": null, "acao": null,
                "atual": -1, "sugerido": -5, "motivo": "a quarta não entra" }
            ] }
            """);
        await using var center = NewCenter();
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        var saved = await Reviewer(motor.AddressText).ReviewAsync(center, [Reflex, "sem-decisoes"], since, Ct);

        Assert.Equal(3, saved.Count);
        var request = Assert.Single(motor.Requests);
        Assert.Contains("\"maxItems\":3", request.JsonSchema, StringComparison.Ordinal);
        Assert.Contains("Reflexo \"combate\"", request.Text, StringComparison.Ordinal);
        Assert.Contains("atacar", request.Text, StringComparison.Ordinal);
        Assert.Contains("levei_dano", request.Text, StringComparison.Ordinal);
        Assert.Contains("ameaca=creeper | recuar: 2", request.Text, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(Root, Reflex, LearningSuggestions.FileName)));

        var pending = center.Suggestions(Reflex);
        Assert.Equal(3, pending.Count);
        var impact = Assert.Single(pending, s => s.Kind == LearningSuggestionKinds.Impact);
        Assert.Equal("levei_dano", impact.Target);
        Assert.Equal(-1, impact.Current);
        Assert.Equal(-2, impact.Suggested);
        Assert.Equal("o creeper explodiu duas vezes perto", impact.Reason);
        var retreat = Assert.Single(pending, s => s.Target == "ameaca=creeper|recuar");
        Assert.Equal(2, retreat.Current);
        Assert.Equal(4, retreat.Suggested);
        var attack = Assert.Single(pending, s => s.Target == "ameaca=creeper|atacar");
        Assert.Null(attack.Current);   // bom senso ainda não declarado
        Assert.Equal(-3, attack.Suggested);

        // Nada foi aplicado sozinho.
        Assert.Equal(-1, center.Impacts(Reflex).Single(i => i.Id == "levei_dano").Value);
        Assert.Equal(2, center.Priors(Reflex).Priors.Single(p => p.Action == "recuar").Weight);
        Assert.DoesNotContain("\"learning\"", File.ReadAllText(Manifest), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accept_AppliesLikeTheSetRpcs_AndReject_OnlyRemoves()
    {
        await using var motor = await StartMotorAsync();
        motor.Responder = _ => new FakeReply("""
            { "sugestoes": [
              { "tipo": "impacto", "reflexo": "combate", "id": "levei_dano", "caracteristica": null, "valor": null, "acao": null,
                "atual": -1, "sugerido": -2.5, "motivo": "dano pesa mais" },
              { "tipo": "bom_senso", "reflexo": "combate", "id": null, "caracteristica": "ameaca", "valor": "creeper", "acao": "recuar",
                "atual": 2, "sugerido": 5, "motivo": "recuar do creeper deu certo" },
              { "tipo": "bom_senso", "reflexo": "combate", "id": null, "caracteristica": "ameaca=creeper", "valor": null, "acao": "atacar",
                "atual": null, "sugerido": -4, "motivo": "atacar creeper deu ruim" }
            ] }
            """);
        await using var center = NewCenter();
        await Reviewer(motor.AddressText).ReviewAsync(center, [Reflex], DateTimeOffset.UtcNow.AddMinutes(-1), Ct);
        var pending = center.Suggestions(Reflex);
        Assert.Equal(3, pending.Count);

        var impact = pending.Single(s => s.Kind == LearningSuggestionKinds.Impact);
        var ok = await center.AcceptSuggestionAsync(Reflex, impact.Id);
        Assert.True(ok.Ok);
        Assert.Equal(-2.5, center.Impacts(Reflex).Single(i => i.Id == "levei_dano").Value);

        var prior = pending.Single(s => s.Target == "ameaca=creeper|recuar");
        await center.AcceptSuggestionAsync(Reflex, prior.Id);
        Assert.Equal(5, center.Priors(Reflex).Priors.Single(p => p.Action == "recuar").Weight);

        // Mesmo caminho dos sets: a seção "learning" do manifesto.
        using (var doc = JsonDocument.Parse(File.ReadAllText(Manifest)))
        {
            var section = doc.RootElement.GetProperty("learning").GetProperty(Reflex);
            Assert.Equal(-2.5, section.GetProperty("impacts").GetProperty("levei_dano").GetProperty("value").GetDouble());
            Assert.Equal(5, section.GetProperty("priors").GetProperty("ameaca=creeper|recuar").GetDouble());
        }

        // Recusar só tira da lista.
        var attack = pending.Single(s => s.Target == "ameaca=creeper|atacar");
        Assert.True(center.RejectSuggestion(Reflex, attack.Id).Ok);
        Assert.Empty(center.Suggestions(Reflex));
        Assert.DoesNotContain(center.Priors(Reflex).Priors, p => p.Action == "atacar");
        Assert.False(File.Exists(Path.Combine(Root, Reflex, LearningSuggestions.FileName)));

        // Já aceita/recusada: erro claro.
        Assert.Throws<KeyNotFoundException>(() => center.RejectSuggestion(Reflex, attack.Id));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => center.AcceptSuggestionAsync(Reflex, impact.Id));
    }

    [Fact]
    public async Task Pending_SurvivesReopening_AndTheSameChangeReplacesTheOldOne()
    {
        await using var motor = await StartMotorAsync();
        var value = -2.0;
        motor.Responder = _ => new FakeReply(
            $$"""{ "sugestoes": [ { "tipo": "impacto", "reflexo": "combate", "id": "levei_dano", "caracteristica": null, "valor": null, "acao": null, "atual": -1, "sugerido": {{value.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "motivo": "m" } ] }""");
        await using (var center = NewCenter())
        {
            await Reviewer(motor.AddressText).ReviewAsync(center, [Reflex], DateTimeOffset.UtcNow.AddMinutes(-1), Ct);
            value = -3;
            await Reviewer(motor.AddressText).ReviewAsync(center, [Reflex], DateTimeOffset.UtcNow.AddMinutes(-1), Ct);
        }

        await using var reopened = NewCenter(record: false);
        var only = Assert.Single(reopened.Suggestions(Reflex));
        Assert.Equal(-3, only.Suggested);
    }

    [Fact]
    public async Task NoAi_MotorClosed_DoesNotReview()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o endereço de teste é um named pipe.");
        await using var center = NewCenter();

        var saved = await Reviewer("pipe://mb-tests-sem-motor-" + Guid.NewGuid().ToString("N"))
            .ReviewAsync(center, [Reflex], DateTimeOffset.UtcNow.AddMinutes(-1), Ct);

        Assert.Empty(saved);
        Assert.Empty(center.Suggestions(Reflex));
    }

    [Fact]
    public async Task NoAi_ModelLoading_DoesNotReview()
    {
        await using var motor = await StartMotorAsync(new FakeMotorOptions
        {
            Models = [new FakeModel("gemma-4-E2B-it", IsDefault: true, State: "Carregando")],
        });
        await using var center = NewCenter();

        var saved = await Reviewer(motor.AddressText).ReviewAsync(center, [Reflex], DateTimeOffset.UtcNow.AddMinutes(-1), Ct);

        Assert.Empty(saved);
        Assert.Empty(motor.Requests);
        Assert.Empty(center.Suggestions(Reflex));
    }

    [Fact]
    public async Task NoDecisionsInTheFight_DoesNotCallTheAi()
    {
        await using var motor = await StartMotorAsync();
        await using var center = NewCenter();

        var saved = await Reviewer(motor.AddressText).ReviewAsync(center, [Reflex], DateTimeOffset.UtcNow.AddMinutes(5), Ct);

        Assert.Empty(saved);
        Assert.Empty(motor.Requests);
    }

    [Fact]
    public async Task Validate_IgnoresInvalidJson_AndUsesTheCurrentValue()
    {
        await using var center = NewCenter();
        var fight = LearningSuggestionReviewer.Collect(center, [Reflex], DateTimeOffset.UtcNow.AddMinutes(-1));

        Assert.Empty(LearningSuggestionReviewer.Validate("não é json", fight, out var notes));
        Assert.NotEmpty(notes);

        // A lista direto (sem "sugestoes"), reflexo omitido (só um na luta), atual da IA ignorado, igual ao atual = fora.
        var accepted = LearningSuggestionReviewer.Validate(
            """
            [ { "tipo": "impacto", "id": "levei_dano", "atual": 99, "sugerido": -4, "motivo": "x" },
              { "tipo": "impacto", "id": "levei_dano", "atual": 99, "sugerido": -1, "motivo": "igual" } ]
            """,
            fight,
            out _);
        var one = Assert.Single(accepted);
        Assert.Equal(Reflex, one.Reflex);
        Assert.Equal(-1, one.Data.Current);
        Assert.Equal(-4, one.Data.Suggested);
    }

    // ------------------------------------------------------------------ ajudantes

    /// <summary>Um reflexo "combate" com uma decisão fechada agora (atacar creeper → levei dano).</summary>
    private LearningCenter NewCenter(bool record = true)
    {
        if (!File.Exists(Manifest))
        {
            File.WriteAllText(Manifest, """{ "formatVersion": 1, "name": "sugestoes" }""");
        }

        var memory = new LearningMemory(Root, MemoryStorage.Json, TimeSpan.Zero, Manifest, _log, characterMemory: null);
        var learning = memory.Acquire(Reflex);
        learning.ApplyDefinition(Definition());
        if (record)
        {
            var at = DateTimeOffset.UtcNow.AddSeconds(-20);
            learning.Record(new LearningDecisionRecord
            {
                At = at,
                Level = 1,
                Action = "atacar",
                Key = "ameaca=creeper",
                Features = [new LearningNamedValue("ameaca", "creeper")],
            });
            Assert.True(learning.Occur("levei_dano", 6, null, "o creeper explodiu", at.AddSeconds(1)));
            learning.CloseDue(at.AddSeconds(15));
        }

        return new LearningCenter(memory, () => null, owned: true);
    }

    private static LearningDefinitionInfo Definition() => new()
    {
        Task = "teste/projeto/combate",
        Actions = [new LearningActionData("atacar", "ataca"), new LearningActionData("recuar", "recua"), new LearningActionData("nada", "nada")],
        Features = [new LearningFeatureData("ameaca", "ameaça", LearningFeatureKinds.Category)],
        Impacts = [new LearningImpactData("levei_dano", "eu levo dano", LearningImpactKinds.Event, "teste", -1, PerAmount: true, Max: null, WindowS: 10, HalfLifeS: 3, Causal: true)],
        Priors = [new PriorDefinition("ameaca", "creeper", "recuar", 2)],
    };

    private LearningSuggestionReviewer Reviewer(string motorAddress)
    {
        var session = ReflectionTestSessions.Create();
        var settings = new AiSettings
        {
            Address = motorAddress,
            Profiles = new Dictionary<string, AiProfile>(StringComparer.Ordinal) { [AiSettings.DefaultProfileName] = new AiProfile() },
        };
        var env = new AiEnvironment(session.Client, session, settings);
        return new LearningSuggestionReviewer(() => env, null, _log);
    }

    private static async Task<FakeMotor> StartMotorAsync(FakeMotorOptions? options = null)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "o FakeMotor usa named pipe (Kestrel no Windows).");
        return await FakeMotor.StartAsync(options);
    }
}

/// <summary>Sessão sem bridge (o construtor é interno ao SDK) para os testes do nível 4: a IA não chama o jogo.</summary>
internal static class ReflectionTestSessions
{
    public static GameSession Create()
    {
        var client = ModBridgeClient.Create(ControlAddress.Pipe("mb-tests-sem-bridge-" + Guid.NewGuid().ToString("N")));
        var info = new SessionInfo { Id = "refletir-" + Guid.NewGuid().ToString("N")[..8], Game = "teste", GameVersion = "1.0" };
        var caps = new CapabilitySet(Enumerable.Empty<Capability>());
        var ctor = typeof(GameSession).GetConstructor(
                       BindingFlags.Instance | BindingFlags.NonPublic,
                       binder: null,
                       [typeof(ModBridgeClient), typeof(SessionInfo), typeof(CapabilitySet)],
                       modifiers: null)
                   ?? throw new InvalidOperationException("GameSession mudou: o construtor interno (client, info, capabilities) não existe mais.");
        return (GameSession)ctor.Invoke([client, info, caps]);
    }
}
