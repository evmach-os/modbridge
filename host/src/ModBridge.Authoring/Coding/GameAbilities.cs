using ModBridge.Installers;
using ModBridge.Sdk;

namespace ModBridge.Authoring.Coding;

/// <summary>O que um jogo sabe fazer, para a IA não prometer o que não existe.</summary>
/// <param name="Game">Id do jogo.</param>
/// <param name="Title">Nome para mostrar.</param>
/// <param name="Names">Capacidades do jogo (as do bridge entram sempre).</param>
/// <param name="Live">Vieram da sessão conectada agora (falso = do adaptador que acompanha o ModBridge).</param>
public sealed record GameAbilities(string Game, string Title, IReadOnlySet<string> Names, bool Live)
{
    private static readonly Dictionary<string, string> s_descriptions = new(StringComparer.Ordinal)
    {
        [CapabilityNames.PlayerQuery] = "ver o jogador (posição, vida)",
        [CapabilityNames.PlayerMovement] = "andar com o jogador",
        [CapabilityNames.PlayerLook] = "virar a câmera do jogador",
        [CapabilityNames.PlayerJump] = "fazer o jogador pular",
        [CapabilityNames.PlayerTeleport] = "teleportar o jogador",
        [CapabilityNames.PlayerUseItem] = "usar o item da mão do jogador",
        [CapabilityNames.PlayerAttack] = "atacar com o jogador",
        [CapabilityNames.PlayerChat] = "escrever e ler mensagens do jogador (chat ou aviso na tela)",
        [CapabilityNames.PlayerInventory] = "ler o inventário do jogador",
        [CapabilityNames.PlayerEquip] = "trocar o item da mão do jogador",
        [CapabilityNames.PlayerAutopilot] = "piloto automático do jogador",
        [CapabilityNames.PlayerTasks] = "caminhos e fabricação pelo jogador",
        [CapabilityNames.WorldQuery] = "ler a hora, o clima e o mundo",
        [CapabilityNames.WorldTime] = "mudar a hora do dia",
        [CapabilityNames.WorldWeather] = "mudar o clima",
        [CapabilityNames.WorldBlock] = "colocar e tirar blocos",
        [CapabilityNames.WorldBlocks] = "ler os blocos de uma região",
        [CapabilityNames.WorldObjects] = "achar portas, baús, minérios e estações por perto",
        [CapabilityNames.WorldSpawn] = "criar criaturas, NPCs e itens",
        [CapabilityNames.WorldDespawn] = "remover o que foi criado",
        [CapabilityNames.NpcQuery] = "ver os NPCs por perto",
        [CapabilityNames.NpcGoals] = "ver o que um NPC está fazendo",
        [CapabilityNames.NpcMoveTo] = "mandar um NPC andar até um lugar",
        [CapabilityNames.NpcFollow] = "mandar um NPC seguir alguém",
        [CapabilityNames.NpcAttack] = "mandar um NPC atacar",
        [CapabilityNames.NpcLookAt] = "fazer um NPC olhar para algo",
        [CapabilityNames.NpcAnimation] = "tocar animações",
        [CapabilityNames.NpcSay] = "fazer um NPC falar (texto)",
        [CapabilityNames.CompanionSpawn] = "criar um companheiro",
        [CapabilityNames.CompanionControl] = "comandar o companheiro (seguir, esperar, atacar)",
        [CapabilityNames.CompanionInventory] = "inventário e equipamento do companheiro",
        [CapabilityNames.CompanionDig] = "companheiro quebrar blocos",
        [CapabilityNames.CompanionCraft] = "companheiro fabricar",
        [CapabilityNames.CompanionInteract] = "companheiro abrir portas e baús",
        [CapabilityNames.CompanionAbilities] = "companheiro usar feitiços e habilidades",
        [CapabilityNames.CompanionAppearance] = "mudar a aparência do companheiro",
        [CapabilityNames.CompanionVoice] = "tocar a voz do companheiro dentro do jogo",
        [CapabilityNames.CoopPose] = "mostrar os jogadores de outros computadores (co-op)",
        [CapabilityNames.CoopPuppet] = "criar os bonecos dos outros jogadores (co-op)",
        [CapabilityNames.CoopCombat] = "dividir combate e loot entre os jogadores (co-op)",
        [CapabilityNames.CoopProgress] = "dividir portas, atalhos e chefes derrotados no save de cada um (co-op)",
        [CapabilityNames.CoopInvite] = "convidar um amigo da loja do jogo para a sala (co-op)",
        [CapabilityNames.CoopMenu] = "mostrar a sala no menu do ModBridge dentro do jogo (co-op)",
        [CapabilityNames.VrStatus] = "saber se o jogador está em VR",
        [CapabilityNames.VrPose] = "saber onde estão a cabeça e as mãos do jogador (VR)",
        [CapabilityNames.VrInput] = "ler os botões dos controles (VR)",
        [CapabilityNames.VrHaptics] = "vibrar os controles (VR)",
        [CapabilityNames.VrGesture] = "reagir aos gestos do jogador: apontar, acenar, chamar, parar, oferecer e pegar (VR)",
        [CapabilityNames.VrRules] = "criar gestos no corpo e mudar os do jogo (VR)",
        [CapabilityNames.PerceptionVision] = "saber o que um NPC vê",
        [CapabilityNames.PerceptionHearing] = "saber o que um NPC ouve",
        [CapabilityNames.EventsEntity] = "reagir a criaturas que surgem, se ferem ou morrem",
        [CapabilityNames.EventsPerception] = "reagir ao que um NPC vê ou ouve",
        [CapabilityNames.EventsCompanion] = "reagir ao que acontece com o companheiro",
        [CapabilityNames.EventsDialogue] = "reagir às falas de diálogo",
        [CapabilityNames.EventsQuest] = "reagir às missões",
        [CapabilityNames.EventsLocation] = "reagir ao entrar num lugar",
        [CapabilityNames.EntityParameters] = "ler e mudar parâmetros (ex.: do avatar)",
        [CapabilityNames.InputKeyboard] = "apertar teclas",
        [CapabilityNames.InputMouse] = "mexer o mouse",
        [CapabilityNames.InputGamepad] = "usar um controle virtual",
        [CapabilityNames.MediaScreen] = "ler a imagem da tela",
        [CapabilityNames.MediaAudio] = "ler o som do computador",
        [CapabilityNames.MediaClips] = "tirar prints e gravar clipes",
    };

    /// <summary>O jogo tem mod do ModBridge (os outros são só um lugar reservado).</summary>
    public bool Supported => Names.Count > 0;

    /// <summary>Os jogos conhecidos, com o que o conector de cada um diz saber fazer.</summary>
    public static IReadOnlyDictionary<string, GameAbilities> Bundled => Connectors.All
        .Select(c => Fixed(c.Game, c.Name, c.Abilities.Where(a => CapabilityNames.Game.Contains(a, StringComparer.Ordinal))))
        .Concat(GameInstallers.All.OfType<ComingSoonInstaller>().Select(g => Fixed(g.GameId, g.DisplayName, [])))
        .OrderBy(g => g.Title, StringComparer.Ordinal).ToDictionary(g => g.Game, StringComparer.OrdinalIgnoreCase);

    /// <summary>O jogo conhece esta capacidade? As do bridge (teclado, tela, clipes) não dependem do jogo.</summary>
    public bool Has(string capability) => Names.Contains(capability) || CapabilityNames.Bridge.Contains(capability, StringComparer.Ordinal);

    /// <summary>O que falta neste jogo.</summary>
    public IEnumerable<string> Missing() => CapabilityNames.Game.Where(c => !Names.Contains(c));

    /// <summary>Uma capacidade em português simples.</summary>
    public static string Describe(string capability) => s_descriptions.GetValueOrDefault(capability, capability);

    /// <summary>O mesmo jogo, com o que a sessão conectada declara agora.</summary>
    public GameAbilities WithLive(IEnumerable<string> names) =>
        this with { Names = names.Where(n => CapabilityNames.Game.Contains(n, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal), Live = true };

    private static GameAbilities Fixed(string game, string title, IEnumerable<string> names) =>
        new(game, title, names.ToHashSet(StringComparer.Ordinal), false);
}
