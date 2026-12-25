using System.Reflection;
using System.Runtime.Loader;
using ModBridge.Scripting;
using ModBridge.Sdk;
using Xunit;

namespace ModBridge.IntegrationTests;

/// <summary>
/// O nativo "Parceiro com IA" compilado e carregado à parte (como em <c>BuiltInNativesTests.Native_CompilesWithoutErrors</c>),
/// sem o bridge: as regras de quem ele ouve no chat (Compartilhado/PartnerHearing.cs — sozinho × multiplayer, ordem
/// reconhecida, janela de conversa, "parceiro" de outro jogador), os comandos "!" com e sem o nome e o desempate dos
/// nomes repetidos entre dois PCs (Compartilhado/PartnerNames.cs).
/// </summary>
public sealed class PartnerHearingTests
{
    private const string Name = "Nova";

    private static readonly string[] Places = ["casa", "mina"];
    private static readonly string[] Players = ["Pedro", "Ana"];
    private static readonly Lazy<Assembly> Native = new(Compile);

    // ------------------------------------------------------------------ ShouldWake: quem acorda o cérebro

    [Theory]
    [InlineData("oi, tudo bem?", true, 1, false, true)]           // sozinho: todo chat do dono é com ele
    [InlineData("oi, tudo bem?", true, 0, false, true)]           // lista ainda não lida: conta como sozinho
    [InlineData("oi Ana, tudo bem?", true, 2, false, false)]      // com mais gente, conversa com os outros: não se mete
    [InlineData("procura ferro", true, 2, false, true)]           // ordem reconhecida, sem o nome
    [InlineData("vem cá", true, 2, false, true)]                  // ordem reconhecida (seguir)
    [InlineData("oi Ana, tudo bem?", true, 2, true, true)]        // continuação de conversa (janela de 60 s)
    [InlineData("parceiro, tudo bem?", true, 2, false, true)]     // o dono pode chamar de "parceiro"
    [InlineData("Nova, tudo bem?", true, 2, false, true)]         // ou pelo nome
    [InlineData("parceiro, vem cá", false, 2, false, false)]      // "parceiro" de outro jogador é com o parceiro dele
    [InlineData("procura ferro", false, 2, false, false)]         // ordem só vale do dono
    [InlineData("Nova, vem cá", false, 2, false, true)]           // outro jogador, pelo nome próprio
    [InlineData("ô nova, tudo bem?", false, 2, false, true)]      // sem diferenciar maiúsculas
    [InlineData("Novato chegou", false, 2, false, false)]         // palavra inteira
    public void Wakes_FollowsTheMultiplayerRules(string message, bool fromOwner, int players, bool inConversation, bool expected)
    {
        var wakes = (bool)Call("PartnerHearing", "Wakes", message, Name, fromOwner, players, inConversation, Places, Players, true)!;
        Assert.Equal(expected, wakes);
    }

    // ------------------------------------------------------------------ a voz (player.voice): ordens curtas faladas

    [Theory]
    [InlineData("Vem!", "!vem")]
    [InlineData("Para.", "!parar")]
    [InlineData("Nova, fica aí, por favor.", "!ficar")]
    [InlineData("Vem comigo, parceiro!", "!seguir")]
    [InlineData("Me dá dois pães.", "!me-da dois paes")]
    [InlineData("Para de graça, isso é sério", null)]   // a frase inteira tem de ser a ordem
    [InlineData("não vem", null)]
    [InlineData("ele disse pra vir aqui", null)]
    [InlineData("oi, tudo bem?", null)]
    [InlineData("cura", null)]                          // só no Skyrim
    public void SpokenOrders_BecomeChatCommands(string text, string? expected) =>
        Assert.Equal(expected, (string?)Call("PartnerSpoken", "Command", text, Name, false));

    // O que ele faz com o que carrega, antes da lista geral do modo autônomo.
    [Theory]
    [InlineData("iron_ingot:3 stick:2", "iron_pickaxe")]                                // sem picareta nenhuma: direto na de ferro
    [InlineData("iron_ingot:3 stick:2 stone_pickaxe:1 stone_sword:1", "iron_pickaxe")]
    [InlineData("raw_iron:3 cobblestone:8 coal:1 oak_log:4 stone_pickaxe:1 stone_sword:1", "iron_pickaxe")] // funde antes
    [InlineData("iron_ingot:2 stick:1", "iron_sword")]                                  // sem arma, 2 barras
    [InlineData("iron_ingot:2 stick:1 stone_pickaxe:1 stone_sword:1", "")]              // guarda o ferro para a picareta
    [InlineData("iron_ingot:8 iron_pickaxe:1 iron_sword:1", "iron_chestplate")]
    [InlineData("diamond:3 stick:2 iron_pickaxe:1 iron_sword:1", "diamond_pickaxe")]
    [InlineData("stick:20 oak_log:10", "")]                                             // sem o material principal: a lista decide
    public void Chances_UseWhatHeCarries(string bag, string best)
    {
        var inventory = new ModBridge.Protocol.V1.InventoryState();
        inventory.Backpack.AddRange(bag.Split(' ').Select(i => i.Split(':')).Select(i => new ModBridge.Protocol.V1.InventoryItem { Id = "minecraft:" + i[0], Count = int.Parse(i[1]) }));
        var found = ((System.Collections.IEnumerable)Call("PartnerChances", "Find", ModBridge.Voxels.VoxelGame.For("minecraft"), inventory)!).Cast<object>().ToList();
        Assert.Equal(best, found.Count == 0 ? "" : (string)found[0].GetType().GetProperty("Item")!.GetValue(found[0])!);
    }

    // Com quem é: chamar o parceiro de outro jogador × só citar o nome dele.
    [Theory]
    [InlineData("Kael, vem cá", "Kael")]
    [InlineData("kael vem cá", "Kael")]
    [InlineData("Ô Kael, tudo bem?", "Kael")]
    [InlineData("vem cá, Kael!", "Kael")]
    [InlineData("Íris, me dá pão", "Íris")]
    [InlineData("iris me dá pão", "Íris")]             // a transcrição nem sempre acentua
    [InlineData("Kael", "Kael")]
    [InlineData("vem cá", null)]                       // sem nome: é com o meu
    [InlineData("Nova, vem cá", null)]
    [InlineData("Nova, chama o Kael", null)]
    [InlineData("segue o Kael", null)]                 // citou, não chamou
    [InlineData("cadê o Kael?", null)]
    [InlineData("Kael é forte, né?", null)]
    [InlineData("vai com o Kael buscar ferro", null)]
    [InlineData("Kaelzinho chegou", null)]             // palavra inteira
    public void Called_TellsWhoTheOwnerIsTalkingTo(string text, string? expected) =>
        Assert.Equal(expected, (string?)Call("PartnerCall", "Called", text, Name, new[] { "Kael", "Íris" }));

    [Theory]
    [InlineData(EventTypes.PlayerVoice, true, true)]
    [InlineData(EventTypes.PlayerVoice, false, false)]
    [InlineData(EventTypes.PlayerChat, true, false)]
    public void Pressed_OnlyWithTheKeyOnTheMicrophone(string type, bool key, bool expected)
    {
        var e = new ModBridge.Protocol.V1.Event { Type = type };
        e.Data["push_to_talk"] = new ModBridge.Protocol.V1.Value { BoolValue = key };
        Assert.Equal(expected, (bool)Call("PartnerCall", "Pressed", new GameEvent(e))!);
    }

    [Fact]
    public void ConversationWindow_OpensWhenTheyTalk()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), (TimeSpan)Field("PartnerHearing", "ConversationWindow")!);
        Assert.False((bool)Property("PartnerHearing", "InConversation")!);
        Call("PartnerHearing", "MarkConversation");
        Assert.True((bool)Property("PartnerHearing", "InConversation")!);
    }

    // ------------------------------------------------------------------ comandos "!": com e sem o nome

    [Theory]
    [InlineData("Nova, !lugares", false, "!lugares", true)]
    [InlineData("nova: !inventario", false, "!inventario", true)]
    [InlineData("parceiro, !lugares", false, "parceiro, !lugares", false)] // de outro jogador, "parceiro" não é ele
    [InlineData("parceiro, !lugares", true, "!lugares", true)]             // do dono, é
    [InlineData("!lugares", false, "!lugares", false)]
    public void Address_TakesTheNameOff_AndSaysIfItWasNamed(string message, bool fromOwner, string text, bool named)
    {
        var result = ((string Text, bool Named))Call("PartnerNames", "Address", message, Name, fromOwner)!;
        Assert.Equal(text, result.Text);
        Assert.Equal(named, result.Named);
    }

    [Theory]
    [InlineData(true, false, 2, true)]   // do dono: sempre
    [InlineData(false, true, 2, true)]   // de outro, com o nome dele na frente
    [InlineData(false, false, 2, false)] // de outro, sem o nome: é com o parceiro de quem digitou
    [InlineData(false, false, 1, true)]  // sozinho no mundo, não há outro parceiro
    public void CommandForMe_OnlyWithTheNameFromOthers(bool fromOwner, bool named, int players, bool expected) =>
        Assert.Equal(expected, (bool)Call("PartnerHearing", "CommandForMe", fromOwner, named, players)!);

    // ------------------------------------------------------------------ nomes repetidos entre dois PCs

    [Fact]
    public void Clash_SameNameOtherOwner_OnlyOneSideYields()
    {
        // PC do Pedro (dono "b") vê o Nova do dono "a"; o PC da Ana (dono "a") vê o Nova do dono "b".
        var onPedro = Clash("Nova", "owner-b", "e-2", Companion("Nova", "owner-a", "e-1"));
        var onAna = Clash("Nova", "owner-a", "e-1", Companion("Nova", "owner-b", "e-2"));
        Assert.NotNull(onPedro);
        Assert.NotNull(onAna);
        Assert.True(onPedro!.Value); // o de ID de dono maior troca...
        Assert.False(onAna!.Value);  // ...e só ele: os dois PCs nunca trocam juntos
    }

    [Fact]
    public void Clash_IgnoresOtherNames_MyOwnCompanions_AndComparesWithoutAccents()
    {
        Assert.Null(Clash("Nova", "owner-b", "e-2", Companion("Íris", "owner-a", "e-1")));
        Assert.Null(Clash("Nova", "owner-b", "e-2", Companion("Nova", "owner-b", "e-9"))); // outro companheiro MEU
        Assert.NotNull(Clash("Iris", "owner-b", "e-2", Companion("íris", "owner-a", "e-1")));
    }

    [Fact]
    public void Clash_WithoutTheOtherOwner_FallsBackToTheEntityId()
    {
        Assert.True(Clash("Nova", "owner-a", "e-9", Companion("Nova", null, "e-1")));
        Assert.False(Clash("Nova", "owner-a", "e-1", Companion("Nova", null, "e-9")));
    }

    [Fact]
    public void Choose_SkipsTheNamesInUse()
    {
        var first = (string)Call("PartnerNames", "Choose", "owner-a", Array.Empty<string?>())!;
        var second = (string)Call("PartnerNames", "Choose", "owner-a", new string?[] { first })!;
        Assert.NotEqual(first, second);
        Assert.False((bool)Call("PartnerNames", "Same", first, second)!);
    }

    // ------------------------------------------------------------------ ajudantes

    private static bool? Clash(string myName, string myOwner, string myId, object other)
    {
        var type = Native.Value.GetType("PartnerNames+NamedCompanion", throwOnError: true)!;
        var others = Array.CreateInstance(type, 1);
        others.SetValue(other, 0);
        var result = Call("PartnerNames", "Clash", myName, myOwner, myId, others);
        return result is null ? null : (bool)result.GetType().GetField("Item2")!.GetValue(result)!;
    }

    private static object Companion(string name, string? owner, string id)
    {
        var type = Native.Value.GetType("PartnerNames+NamedCompanion", throwOnError: true)!;
        return Activator.CreateInstance(type, name, owner, id)!;
    }

    private static object? Call(string type, string method, params object?[] args) =>
        Find(type).GetMethod(method, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);

    private static object? Field(string type, string field) =>
        Find(type).GetField(field, BindingFlags.Public | BindingFlags.Static)!.GetValue(null);

    private static object? Property(string type, string property) =>
        Find(type).GetProperty(property, BindingFlags.Public | BindingFlags.Static)!.GetValue(null);

    private static Type Find(string name) => Native.Value.GetType(name, throwOnError: true)!;

    // Compila o nativo (como o ProjectHost faz) e carrega num contexto próprio: os tipos do script, sem rodar o projeto.
    private static Assembly Compile()
    {
        var dir = Path.Combine(BuiltInNativesTests.NativesDirectory, "parceiro-ia");
        var project = ScriptProject.Load(dir);
        var sources = project.GetSourceFiles().Select(p => new ScriptSourceFile(p, File.ReadAllText(p))).ToList();
        var result = new ScriptCompiler().CompileFiles(sources);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var context = new AssemblyLoadContext("parceiro-ia-testes");
        return context.LoadFromStream(new MemoryStream(result.PeImage!));
    }
}
