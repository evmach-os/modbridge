using ModBridge.Ai;
using Xunit;

namespace ModBridge.Ai.Tests.Ai;

/// <summary>O modelo copia "Nome #id" do contexto para o argumento (visto no jogo real): fica só o id.</summary>
public sealed class GameToolsetIdTests
{
    [Theory]
    [InlineData("""{"targetId":"Dana #bbf29da3-7529","distance":0}""", """{"targetId":"bbf29da3-7529","distance":0}""")]
    [InlineData("""{"entityId":"zombie #42"}""", """{"entityId":"42"}""")]
    [InlineData("""{"targetId":"42"}""", """{"targetId":"42"}""")]
    [InlineData("""{"text":"canal #geral"}""", """{"text":"canal #geral"}""")]
    [InlineData("não é json", "não é json")]
    public void NormalizeIds(string input, string expected) => Assert.Equal(expected, GameToolset.NormalizeIds(input));
}
