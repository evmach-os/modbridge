using Xunit;
using static ModBridge.Ai.Tests.AiLayer.AiTestSupport;

namespace ModBridge.Ai.Tests.AiLayer;

/// <summary>O texto montado pelo pedido (ordem e rótulos), sem motor e sem bridge.</summary>
public sealed class AiRequestPreviewTests
{
    private static readonly AiProfile Npc = new() { Name = "npc", SystemPrompt = "Você é um NPC." };

    [Fact]
    public async Task Preview_OrdersContextBlocksScreenAndPrompt()
    {
        var memory = new EventMemory();
        memory.Note("O jogador pediu madeira.");
        var env = NewEnvironment(Settings(null, Npc), memory: memory);

        var preview = await env.For("npc", NewSource())
            .Prompt("O que você diz?")
            .AppendSystem("Responda curto.")
            .WithContext("Missão", "Achar madeira")
            .WithFacts(new { vida = 18, inimigos = 2 })
            .WithScreen()
            .WithContext(GameContext.Session | GameContext.Notes)
            .PreviewAsync(Ct);

        const string expected = """
            SYSTEM:
            Você é um NPC.

            Responda curto.

            USUÁRIO:
            [Contexto do jogo]
            Jogo: teste 1.0
            Notas: O jogador pediu madeira.

            [Missão]
            Achar madeira

            [Dados]
            {"vida":18,"inimigos":2}

            [Tela]
            (print será anexado)

            [Pedido]
            O que você diz?
            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), preview);
    }

    [Fact]
    public async Task Preview_WithSystem_ReplacesTheProfileSystem_ButKeepsAppends()
    {
        var env = NewEnvironment(Settings(null, Npc));

        var preview = await env.For("npc").Request()
            .WithSystem("Outro.")
            .AppendSystem("Curto.")
            .Prompt("Oi")
            .PreviewAsync(Ct);

        Assert.StartsWith("SYSTEM:\nOutro.\n\nCurto.\n\nUSUÁRIO:\n", preview);
    }

    [Fact]
    public async Task Preview_OnlyPrompt_HasNoLabels_AndPromptsJoinWithNewLine()
    {
        var env = NewEnvironment(Settings(null));

        var preview = await env.For().Prompt("Oi").Prompt("Tudo bem?").PreviewAsync(Ct);

        Assert.Equal("SYSTEM:\n\n\nUSUÁRIO:\nOi\nTudo bem?", preview);
    }

    [Fact]
    public async Task Preview_ConversationShortcut_AppendsItsSystem()
    {
        var env = NewEnvironment(Settings(null, Npc));

        var preview = await env.For("npc").Conversation("bob", "Fale como pirata.").Prompt("Oi").PreviewAsync(Ct);

        Assert.StartsWith("SYSTEM:\nVocê é um NPC.\n\nFale como pirata.\n\nUSUÁRIO:\nOi", preview);
    }

    [Fact]
    public async Task Preview_EmptyRequest_Throws()
    {
        var env = NewEnvironment(Settings(null));

        var ex = await Assert.ThrowsAsync<AiException>(() => env.For().Request().PreviewAsync(Ct));

        Assert.Contains("vazio", ex.Message);
    }

    [Fact]
    public async Task UnknownProfile_ThrowsWithTheList_AndOrDefaultFallsBack()
    {
        var log = new CapturingAiLog();
        var env = NewEnvironment(Settings(MissingMotorAddress(), Npc), log);

        var ex = await Assert.ThrowsAsync<AiException>(() => env.For("nao-existe").Prompt("Oi").PreviewAsync(Ct));
        Assert.Contains("npc", ex.Message);

        var text = await env.For("nao-existe", NewSource()).AskOrDefaultAsync("Oi", "reserva", ct: Ct);
        Assert.Equal("reserva", text);
        Assert.NotEmpty(log.Warnings);
    }

    [Fact]
    public void AiClient_Profile_ResolvesWithCurrentSettings()
    {
        var env = NewEnvironment(Settings(null, Npc));
        var client = env.For("npc");

        Assert.Equal("Você é um NPC.", client.Profile.SystemPrompt);

        env.Settings = Settings(null, Npc with { SystemPrompt = "Novo." });
        Assert.Equal("Novo.", client.Profile.SystemPrompt);
    }
}
