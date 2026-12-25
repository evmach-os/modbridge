using System.Reflection;
using ModBridge.Protocol.V1;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// Os pedidos do dono sem o jogo: as ordens que saem sem a IA (Compartilhado/PartnerSpoken.cs), o objeto que ele quis dizer
/// (Compartilhado/PartnerObjects.cs) e a trava da fala (Compartilhado/PartnerTruth.cs, só na versão com IA).
/// </summary>
public sealed class PartnerOrdersTests
{
    private const string Name = "Lucy";
    private static readonly string[] Looks = ["default", "lucy", "kael", "seed_san"];
    private static readonly Lazy<Assembly> Native = new(() => PartnerMultiGameUnitTests.CompileNative("parceiro-ia"));

    [Theory]
    [InlineData("Lucy, vem comigo.", "!seguir")]
    [InlineData("me segue", "!seguir")]
    [InlineData("gruda em mim", "!seguir")]
    [InlineData("anda logo, vem!", "!seguir")]
    [InlineData("não gruda em mim", null)]
    [InlineData("volta aqui!", "!vem")]
    [InlineData("Lucy, cava até mim", "!vem")]
    [InlineData("sai do buraco!", "!vem")]
    [InlineData("Lucy, espera aqui.", "!ficar")]
    [InlineData("para", "!parar")]
    [InlineData("abre o barril aqui perto", "!abrir o barril aqui perto")]
    [InlineData("Lucy, fecha a porta, por favor", "!fechar a porta")]
    [InlineData("destranca o cofre", "!destrancar o cofre")]
    [InlineData("puxa a alavanca", "!usar-objeto a alavanca")]
    [InlineData("abre aí pra mim essa porta", "!abrir essa porta")]
    [InlineData("pega isso", "!pegar")]
    [InlineData("troca para Kael", "!aparencia kael")]
    [InlineData("muda sua aparência para seed_san", "!aparencia seed_san")]
    [InlineData("usa a espada", "!equipar espada")]
    // Na dúvida, fica com a IA:
    [InlineData("não vem", null)]
    [InlineData("não sai daí", "!ficar")]
    [InlineData("ele vem comigo", null)]
    [InlineData("vem comigo?", null)]
    [InlineData("você vem comigo pra Riften", null)]
    [InlineData("ela disse \"abre a porta\"", null)]
    [InlineData("\"vem comigo\"", null)]
    [InlineData("abre o olho", null)]
    [InlineData("fecha a boca", null)]
    [InlineData("abre a porta e me segue", null)]
    [InlineData("nunca abre a porta", null)]
    [InlineData("troca para sempre", null)]
    [InlineData("me dá um tempo", null)]
    [InlineData("me dá uma ideia", null)]
    [InlineData("para de graça, isso é sério", null)]
    [InlineData("essa porta parece velha", null)]
    public void Order_OnlyTheWholePhrase(string text, string? expected) =>
        Assert.Equal(expected, (string?)Call("PartnerSpoken", "Order", text, Name, true, Looks));

    // Os objetivos do modo autônomo (PartnerAutonomy) e o que a IA escreve: nome falado → chave do planejador.
    [Theory]
    [InlineData("espada de pedra", "stone_sword")]
    [InlineData("picareta de pedra", "stone_pickaxe")]
    [InlineData("picareta de ferro", "iron_pickaxe")]
    [InlineData("tocha", "torch")]
    [InlineData("carvao", "coal")]
    [InlineData("madeira", "log")]
    [InlineData("pedra", "cobblestone")]
    [InlineData("ferro", "raw_iron")]
    [InlineData("minecraft:stone_sword", "stone_sword")]
    [InlineData("dragão", null)]
    public void GoalKey_KnowsTheSpokenName(string item, string? key) =>
        Assert.Equal(key, (string?)Call("PartnerSkills", "GoalKey", ModBridge.Voxels.VoxelGame.For("minecraft").Goals, item, null));

    [Theory]
    [InlineData("procura ferro", "!obter ferro 1")]
    [InlineData("me dá 1 pão", "!me-da pao 1")]
    [InlineData("vai pra casa", "!ir casa")]
    [InlineData("vem cá", "!vem")]
    [InlineData("vai pra casa?", null)]
    [InlineData("ele disse \"procura ferro\"", null)]
    public void IntentCommand_IsTheSameChatCommand(string text, string? expected) =>
        Assert.Equal(expected, (string?)Call("PartnerHearing", "IntentCommand", text, Name, new[] { "casa" }, new[] { "Pedro" }, true));

    [Theory]
    [InlineData("a porta", "door")]                 // a mais perto; o portão é outra coisa
    [InlineData("o portão", "gate")]
    [InlineData("o barril aqui perto", "barrel")]   // o nome no jogo em inglês
    [InlineData("baú", "chest")]                    // não é o barril, que está mais perto
    [InlineData("a porta da taverna", "inn")]
    [InlineData("0xGATE", "gate")]                  // um id
    public void Pick_FindsWhatTheOwnerMeant(string what, string id) =>
        Assert.Equal(id == "gate" ? "0xGATE" : id, Picked(what).Object?.Id);

    [Theory]
    [InlineData("a alavanca", "nenhuma alavanca")]
    [InlineData("o cofre", "nenhum cofre")]
    [InlineData("a porta do castelo", "nenhuma porta do castelo")]
    public void Pick_SaysWhatIsAround_WhenNothingFits(string what, string expected)
    {
        var (found, missing) = Picked(what);
        Assert.Null(found);
        Assert.Contains(expected, missing);
        Assert.Contains("Por perto tem", missing);
    }

    [Theory]
    [InlineData("Mudar_modo(modo: seguir)")]
    [InlineData("Oi! `interagir_objeto(alvo: \"baú\")`")]
    [InlineData("seguir(modo: perto)")]
    public void Truth_NeverSpeaksAToolName(string line)
    {
        var said = (string)Call("PartnerTruth", "Guard", line, "que dia bonito", Name, Array.Empty<string>())!;
        Assert.DoesNotContain("(", said, StringComparison.Ordinal);
        Assert.DoesNotContain("_", said, StringComparison.Ordinal);
        Assert.NotEmpty(said);
    }

    [Theory]
    // pediram uma ação e nada foi feito: feito inventado, promessa e eco não passam
    [InlineData("abre o barril", "Abri o barril.", false)]
    [InlineData("puxa a alavanca", "A alavanca foi puxada.", false)]
    [InlineData("voa até a lua", "Vou voar até lá!", false)]
    [InlineData("você pode construir uma casa?", "Pronto!", false)]
    [InlineData("voa até a lua", "Não sei voar.", true)]
    [InlineData("faz um bolo pra mim", "Que tipo de bolo?", true)]
    [InlineData("anda logo, vem!", "Vou logo. O que faremos agora?", false)]
    [InlineData("gruda em mim", "Vou vir até você", false)]
    [InlineData("gruda em mim", "Vou mudar o modo para seguir", false)]
    [InlineData("tem alguma coisa nesse baú? dá uma conferida", "Não vi nada de especial lá dentro.", false)]
    [InlineData("eu abri o baú ontem", "Eu abri o baú ontem.", false)]
    // pergunta e conversa: só o que a memória sustenta
    [InlineData("você abriu o barril?", "Abri sim!", false)]
    [InlineData("você abriu o barril?", "Sim.", false)]
    [InlineData("o que você fez hoje?", "Abrei o barril.", false)]
    [InlineData("você abriu o baú?", "Sim, abri o baú.", true)]
    [InlineData("o que você fez hoje?", "Abri o baú e derrubei um lobo.", true)]
    [InlineData("quantos inimigos você derrotou?", "Derrotei 9 inimigos.", false)]
    [InlineData("quantos inimigos você derrotou?", "Derrotei 4 inimigos.", true)]
    [InlineData("tudo bem?", "Tudo bem, e você?", true)]
    [InlineData("preciso de carvão", "Vou procurar carvão agora.", false)]
    [InlineData("se eu morrer, foge", "Eu vou fugir se você morrer.", true)]
    [InlineData("você abriu o barril?", "Não abri o barril.", true)]
    [InlineData("pode me acompanhar até a cidade?", "Vou para a cidade.", false)]
    [InlineData("eu abri o baú ontem", "Anotei que você abriu o baú ontem.", false)]
    public void Truth_NeverLetsAnUndoneDeedOut(string message, string line, bool passes)
    {
        string[] deeds = ["Abri o baú.", "Derrubei Lobo defendendo Pedro.", "Derrubei, derrotei, matei, venci e eliminei 4 inimigos na luta."];
        var said = (string)Call("PartnerTruth", "Guard", line, message, Name, deeds)!;
        Assert.Equal(passes, said == line);
        Assert.False(!passes && (bool)Call("PartnerTruth", "ClaimsDeed", said)!, said);
    }

    [Theory]
    [InlineData("ela me disse \"abre a porta\" e eu dei risada", true)]
    [InlineData("ele pega madeira todo dia", true)]
    [InlineData("eu vou pra casa dormir", true)]
    [InlineData("Lucy, abre a porta", false)]
    [InlineData("vai lá e dá uma olhada dentro do baú pra mim", false)]
    public void Truth_ReportedSpeechIsNotAnOrder(string message, bool reported) =>
        Assert.Equal(reported, (bool)Call("PartnerTruth", "IsReported", message)!);

    [Fact]
    public void Deadline_StopsWhileTheWorldClockStops()
    {
        var type = Native.Value.GetType("GameDeadline", throwOnError: true)!;
        var deadline = Activator.CreateInstance(type, TimeSpan.FromSeconds(3))!;
        bool Advance(long? clock) => (bool)type.GetMethod("Advance")!.Invoke(deadline, [clock, TimeSpan.FromSeconds(1)])!;

        Assert.False(Advance(1000));
        for (var i = 0; i < 60; i++)
        {
            Assert.False(Advance(1000)); // um minuto no menu (o relógio parou)
        }

        Assert.False(Advance(null));     // o jogo nem respondeu
        Assert.False(Advance(2000));
        Assert.True(Advance(3000));      // 3 s de jogo andando
    }

    private static (WorldObject? Object, string Missing) Picked(string what)
    {
        WorldObject[] around =
        [
            new() { Id = "barrel", Kind = "container", Name = "Barrel", DistanceM = 2 },
            new() { Id = "chest", Kind = "container", Name = "Chest", DistanceM = 4 },
            new() { Id = "door", Kind = "door", Name = "Whiterun", DistanceM = 5 },
            new() { Id = "0xGATE", Kind = "door", Name = "Gate", DistanceM = 3 },
            new() { Id = "inn", Kind = "door", Name = "Taverna", DistanceM = 9 },
        ];
        var pick = Call("PartnerObjects", "Pick", around, what)!;
        return ((WorldObject?)pick.GetType().GetProperty("Object")!.GetValue(pick), (string?)pick.GetType().GetProperty("Missing")!.GetValue(pick) ?? string.Empty);
    }

    private static object? Call(string type, string method, params object?[] args) =>
        Native.Value.GetType(type, throwOnError: true)!.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);
}
