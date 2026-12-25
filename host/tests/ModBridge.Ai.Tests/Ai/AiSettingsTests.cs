using System.Text;
using System.Text.Json;
using Xunit;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>Seção <c>ai</c> do manifesto: leitura, escrita e resolução de perfis.</summary>
public sealed class AiSettingsTests
{
    private const string FullSection = """
        {
          "defaultProfile": "visao",
          "address": "pipe://motor-teste",
          "trace": false,
          "profiles": {
            "visao": { "model": "gemma-4-E2B-it", "device": "gpu:0", "preload": true, "maxTokens": 120, "imageTokens": 140, "system": "Você vê o jogo." },
            "rapido": { "model": "Qwen3.5-0.8B", "device": "gpu:1", "maxTokens": 40, "temperature": 0, "fallback": ["visao"],
                        "timeoutMs": 5000, "maxCallsPerMinute": 30, "think": false, "priority": 2, "contextTokens": 300 }
          }
        }
        """;

    private static AiSettings ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return AiSettings.Parse(doc.RootElement);
    }

    private static string Write(AiSettings settings)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            settings.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    [Fact]
    public void Parse_FullSection_ReadsEveryField()
    {
        var s = ParseJson(FullSection);

        Assert.Equal("visao", s.DefaultProfile);
        Assert.Equal("pipe://motor-teste", s.Address);
        Assert.False(s.Trace);

        var visao = s.Profiles["visao"];
        Assert.Equal("visao", visao.Name);
        Assert.Equal("gemma-4-E2B-it", visao.Model);
        Assert.Equal("gpu:0", visao.Device);
        Assert.True(visao.Preload);
        Assert.Equal(120, visao.MaxTokens);
        Assert.Equal(140, visao.ImageTokens);
        Assert.Equal("Você vê o jogo.", visao.SystemPrompt);
        Assert.Equal(TimeSpan.FromSeconds(20), visao.Timeout);

        var rapido = s.Profiles["rapido"];
        Assert.Equal(0f, rapido.Temperature);
        Assert.Equal(new[] { "visao" }, rapido.Fallback);
        Assert.Equal(TimeSpan.FromSeconds(5), rapido.Timeout);
        Assert.Equal(30, rapido.MaxCallsPerMinute);
        Assert.False(rapido.Think);
        Assert.Equal(2, rapido.Priority);
        Assert.Equal(300, rapido.ContextTokens);

        Assert.True(s.Profiles.ContainsKey(AiSettings.DefaultProfileName), "o perfil padrao sempre existe");
    }

    [Fact]
    public void Parse_EmptyObjectOrMissing_GivesDefaults()
    {
        var empty = ParseJson("{}");
        Assert.Equal(AiSettings.DefaultProfileName, empty.DefaultProfile);
        Assert.Null(empty.Address);
        Assert.True(empty.Trace);
        Assert.True(empty.Profiles.ContainsKey(AiSettings.DefaultProfileName));
        Assert.Equal(AiSettings.Default, empty);

        Assert.Same(AiSettings.Default, AiSettings.Parse(default));
        Assert.Same(AiSettings.Default, ParseJson("null"));
    }

    [Fact]
    public void Parse_WrongType_ThrowsWithFieldPath()
    {
        var ex = Assert.Throws<AiException>(() => ParseJson("""{ "profiles": { "x": { "maxTokens": "muito" } } }"""));
        Assert.Contains("ai.profiles.x.maxTokens", ex.Message);

        var fallback = Assert.Throws<AiException>(() => ParseJson("""{ "profiles": { "x": { "fallback": 3 } } }"""));
        Assert.Contains("ai.profiles.x.fallback", fallback.Message);

        Assert.Throws<AiException>(() => ParseJson("""{ "profiles": [] }"""));
        Assert.Throws<AiException>(() => ParseJson("[]"));
    }

    [Fact]
    public void Parse_InvalidAddress_Throws()
    {
        var ex = Assert.Throws<AiException>(() => ParseJson("""{ "address": "http://x" }"""));
        Assert.Contains("ai.address", ex.Message);
    }

    [Fact]
    public void Parse_TimeoutZero_MeansNoLimit_AndFallbackAcceptsSingleName()
    {
        var s = ParseJson("""{ "profiles": { "a": { "timeoutMs": 0, "fallback": "padrao" } } }""");

        Assert.Equal(Timeout.InfiniteTimeSpan, s.Profiles["a"].Timeout);
        Assert.Equal(new[] { "padrao" }, s.Profiles["a"].Fallback);
    }

    [Fact]
    public void Parse_IsCaseInsensitiveOnFieldNames()
    {
        var s = ParseJson("""{ "DefaultProfile": "a", "Profiles": { "a": { "Model": "m", "MaxTokens": 9 } } }""");

        Assert.Equal("a", s.DefaultProfile);
        Assert.Equal("m", s.Profiles["a"].Model);
        Assert.Equal(9, s.Profiles["a"].MaxTokens);
    }

    [Fact]
    public void Resolve_NullOrEmpty_UsesDefaultProfile()
    {
        var s = ParseJson(FullSection);

        Assert.Equal("visao", s.Resolve(null).Name);
        Assert.Equal("visao", s.Resolve("").Name);
        Assert.Equal("rapido", s.Resolve(" rapido ").Name);
    }

    [Fact]
    public void Resolve_Padrao_AlwaysExists()
    {
        var s = new AiSettings { Profiles = new Dictionary<string, AiProfile> { ["x"] = new() { Name = "x" } } };

        var p = s.Resolve(AiSettings.DefaultProfileName);

        Assert.Equal(AiSettings.DefaultProfileName, p.Name);
        Assert.Equal("", p.Model);
    }

    [Fact]
    public void Resolve_Unknown_ListsTheProfiles()
    {
        var s = ParseJson(FullSection);

        var ex = Assert.Throws<AiException>(() => s.Resolve("nao-existe"));

        Assert.Contains("nao-existe", ex.Message);
        Assert.Contains("visao", ex.Message);
        Assert.Contains("rapido", ex.Message);
        Assert.Contains(AiSettings.DefaultProfileName, ex.Message);
        Assert.Equal("nao-existe", ex.Profile);
    }

    [Fact]
    public void WriteTo_RoundTrips()
    {
        var original = ParseJson(FullSection);

        var json = Write(original);
        var again = ParseJson(json);

        Assert.Equal(original, again);
        using var doc = JsonDocument.Parse(json);
        var rapido = doc.RootElement.GetProperty("profiles").GetProperty("rapido");
        Assert.Equal(5000, rapido.GetProperty("timeoutMs").GetInt32());
        Assert.Equal("Você vê o jogo.", doc.RootElement.GetProperty("profiles").GetProperty("visao").GetProperty("system").GetString());
        Assert.False(doc.RootElement.GetProperty("profiles").GetProperty("visao").TryGetProperty("systemPrompt", out _));
    }

    [Fact]
    public void WriteTo_WritesOnlyTheObject_AndSkipsImplicitDefaultProfile()
    {
        var json = Write(AiSettings.Default);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        Assert.Equal(AiSettings.DefaultProfileName, doc.RootElement.GetProperty("defaultProfile").GetString());
        Assert.Empty(doc.RootElement.GetProperty("profiles").EnumerateObject());
        Assert.Equal(AiSettings.Default, ParseJson(json));
    }

    [Fact]
    public void Equality_IsByValue()
    {
        var a = ParseJson(FullSection);
        var b = ParseJson(FullSection);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, b with { Trace = true });
        Assert.Equal(a.Profiles["rapido"], b.Profiles["rapido"] with { Fallback = ["visao"] });
    }
}
