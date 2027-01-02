using ModBridge.Protocol.V1;
using ModBridge.Sdk;

namespace ModBridge.Coop;

/// <summary>
/// O que o jogo do host declara em <c>params</c> da capacidade <c>coop.combat</c>. Só entram na tela as regras que têm efeito nele.
/// </summary>
/// <param name="SingleLoot"><c>loot_remove</c>: sabe tirar do corpo ou baú o que outro pegou. Sem isto não há "quem pegar primeiro" nem sorteio.</param>
/// <param name="Experience"><c>experience</c>: deixa a experiência com a sala.</param>
/// <param name="GuestQuestItems"><c>guest_quest_items</c>: o convidado recebe os itens de missão do próprio save. Falso = a história é só a do host.</param>
/// <param name="Bodies">Mostra o corpo dos amigos (<c>coop.pose</c> e <c>coop.puppet</c>).</param>
/// <param name="Combat">Divide combate e loot (<c>coop.combat</c>).</param>
/// <param name="Progress">Divide portas, atalhos e chefes no save de cada um (<c>coop.progress</c>).</param>
/// <param name="Respawn"><c>respawn</c>: quem morre espera os amigos em vez de voltar sozinho.</param>
/// <param name="HostBase"><c>host_base</c>, em <c>coop.progress</c>: quem entra recebe o progresso que o host já tinha, sem perder o seu.</param>
/// <param name="WholeMap"><c>whole_map</c>: a região do host é o mapa inteiro em que ele está, e não só a volta dele.</param>
/// <param name="Allies"><c>allies</c>, em <c>coop.puppet</c>: o aliado que o jogo dá a quem joga (marca <c>ally</c>) é um só na sala.</param>
/// <param name="FoeHealth"><c>foe_health</c>: sabe dar outra vida aos inimigos com mais gente na sala.</param>
/// <param name="Difficulty"><c>difficulty</c>: o convidado joga na dificuldade do host, sem mudar o save dele.</param>
/// <param name="Target"><c>target</c>: obedece a quem a sala diz que o inimigo ataca, e à luta difícil.</param>
/// <param name="Native"><c>native</c>: o próprio jogo sabe lutar contra várias pessoas: escolhe o alvo e dá a vida para quantas forem.</param>
/// <param name="Confirmed"><c>confirmed</c>: o convidado só vê os inimigos que existem no jogo do host.</param>
public sealed record CoopSupport(
    bool SingleLoot = false, bool Experience = false, bool GuestQuestItems = true, bool Bodies = true, bool Combat = true, bool Progress = false,
    bool Respawn = false, bool HostBase = false, bool WholeMap = false, bool Allies = false,
    bool FoeHealth = false, bool Difficulty = false, bool Confirmed = false, bool Target = false, bool Native = false)
{
    /// <summary>Lê o que o jogo declarou; o que faltar fica no padrão.</summary>
    public static CoopSupport Of(CapabilitySet capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        bool Flag(string name, bool missing) =>
            capabilities.GetParam(CapabilityNames.CoopCombat, name) is { KindCase: Value.KindOneofCase.BoolValue } v ? v.BoolValue : missing;
        return new CoopSupport(Flag("loot_remove", false), Flag("experience", false), Flag("guest_quest_items", true),
            capabilities.Has(CapabilityNames.CoopPose) && capabilities.Has(CapabilityNames.CoopPuppet), capabilities.Has(CapabilityNames.CoopCombat),
            capabilities.Has(CapabilityNames.CoopProgress), Flag("respawn", false),
            capabilities.GetParam(CapabilityNames.CoopProgress, "host_base") is { KindCase: Value.KindOneofCase.BoolValue, BoolValue: true },
            Flag("whole_map", false),
            capabilities.GetParam(CapabilityNames.CoopPuppet, "allies") is { KindCase: Value.KindOneofCase.BoolValue, BoolValue: true },
            Flag("foe_health", false), Flag("difficulty", false), Flag("confirmed", false), Flag("target", false), Flag("native", false));
    }

    /// <summary>As regras que valem neste jogo: a que ele não sabe cumprir volta ao padrão.</summary>
    public CoopOptions Fit(CoopOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var clean = options.Clean();
        return clean with
        {
            Loot = SingleLoot ? clean.Loot : LootShare.Each,
            Money = SingleLoot || clean.Money != MoneyShare.First ? clean.Money : MoneyShare.Each,
            Xp = Experience ? clean.Xp : XpShare.Fighters,
            FoeLife = FoeHealth ? clean.FoeLife : null,
            Mechanics = (FoeHealth || Target) && clean.Mechanics == (Native ? FoeMechanics.Native : FoeMechanics.Simple) ? clean.Mechanics : FoeMechanics.ModBridge,
            Level = FoeHealth || Target ? clean.Level : FightLevel.Normal,
        };
    }
}

/// <summary>O jogo do host, para quem olha o convite.</summary>
/// <param name="Game">O nome dele no ModBridge.</param>
/// <param name="GameVersion">A versão do jogo.</param>
/// <param name="ModBridge">A versão do ModBridge.</param>
/// <param name="Support">Que regras valem nele.</param>
public sealed record CoopAbout(string Game, string GameVersion, string ModBridge, CoopSupport Support)
{
    /// <summary>
    /// O que impede <paramref name="mine"/> de entrar na sala deste host, em frases para a tela. Os mods só são conferidos ao entrar.
    /// </summary>
    public IReadOnlyList<string> Differences(CoopAbout mine)
    {
        ArgumentNullException.ThrowIfNull(mine);
        if (!string.Equals(Game, mine.Game, StringComparison.OrdinalIgnoreCase))
        {
            return ["O jogo aberto aqui é outro."];
        }

        List<string> list = [];
        if (GameVersion != mine.GameVersion)
        {
            list.Add($"A versão do jogo é outra: a sua é {mine.GameVersion}.");
        }

        if (ModBridge != mine.ModBridge)
        {
            list.Add($"A versão do ModBridge é outra: a sua é {mine.ModBridge}.");
        }

        return list;
    }
}
