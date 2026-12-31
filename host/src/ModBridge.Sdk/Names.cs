using System.Globalization;
using System.Text;

namespace ModBridge.Sdk;

/// <summary>Nomes fixos de capacidades (versão 1). Ver docs/CONTRACTS.md, seção 4.</summary>
public static class CapabilityNames
{
    public const string PlayerQuery = "player.query";
    public const string PlayerMovement = "player.movement";
    public const string PlayerLook = "player.look";
    public const string PlayerJump = "player.jump";
    public const string PlayerTeleport = "player.teleport";
    public const string PlayerUseItem = "player.use_item";
    public const string PlayerAttack = "player.attack";
    public const string PlayerChat = "player.chat";

    /// <summary>
    /// Protocolo 1.3: inventário do protagonista — Player.GetInventory (barra de atalhos, mãos, armadura, mochila e
    /// fome). No Minecraft é do lado cliente (o próprio personagem: sempre permitido, também em servidor).
    /// </summary>
    public const string PlayerInventory = "player.inventory";

    /// <summary>
    /// Protocolo 1.3: trocar o que está na mão — Player.SelectSlot (slot da barra) e Player.SwapHands (troca as duas
    /// mãos, a tecla F do Minecraft). No Minecraft é do lado cliente.
    /// </summary>
    public const string PlayerEquip = "player.equip";

    /// <summary>
    /// Protocolo 1.7: piloto automático que DIRIGE o personagem como um jogador (teclas e mira) — as ações
    /// <c>walk</c>, <c>mine_block</c>, <c>place</c>, <c>eat</c> e <c>collect</c> do <c>Player.Task</c>
    /// (<c>PlayerApi.WalkAsync</c>, <c>MineBlockAsync</c>, <c>PlaceAsync</c>, <c>EatAsync</c>, <c>CollectAsync</c>) e o
    /// <c>stop</c>. Cobre os eventos <c>player.task_progress</c> e <c>player.task_finished</c>. No Minecraft é do lado
    /// cliente (o próprio personagem).
    /// </summary>
    public const string PlayerAutopilot = "player.autopilot";

    /// <summary>
    /// Protocolo 1.7: tarefas do piloto automático CALCULADAS no mundo — as ações <c>path</c>, <c>craft</c>,
    /// <c>smelt</c> e <c>scan</c> do <c>Player.Task</c> (<c>PlayerApi.PathAsync</c>, <c>CraftAsync</c>,
    /// <c>SmeltAsync</c>, <c>ScanAsync</c>) e o <c>stop</c>. No Minecraft é do lado servidor (em servidor remoto, por
    /// relé, se o servidor conceder).
    /// </summary>
    public const string PlayerTasks = "player.tasks";

    public const string WorldQuery = "world.query";
    public const string WorldTime = "world.time";
    public const string WorldWeather = "world.weather";
    public const string WorldBlock = "world.block";
    public const string WorldSpawn = "world.spawn";
    public const string WorldDespawn = "world.despawn";

    /// <summary>
    /// Protocolo 1.8: ler os blocos de uma região — World.GetBlocks (<c>WorldApi.GetBlocksAsync</c>), com as propriedades
    /// de cada tipo (sólido, líquido, perigoso, dureza, ferramenta...). É o "olho" do host nos jogos de voxel.
    /// </summary>
    public const string WorldBlocks = "world.blocks";

    /// <summary>
    /// Protocolo 1.9 (complemento): os objetos por perto — World.GetObjects (<c>WorldApi.GetObjectsAsync</c>): portas,
    /// baús, veios de minério, estações de fabricação, corpos, luzes, itens no chão (<see cref="ObjectKinds"/>). O id
    /// de cada um serve no <c>InteractAsync</c>/<c>ActivateAsync</c>. <c>params</c>: <c>max_radius_m</c>,
    /// <c>kinds</c>, <c>stations</c> (no Minecraft).
    /// </summary>
    public const string WorldObjects = "world.objects";

    public const string NpcQuery = "npc.query";
    public const string NpcGoals = "npc.goals";
    public const string NpcMoveTo = "npc.move_to";
    public const string NpcFollow = "npc.follow";
    public const string NpcAttack = "npc.attack";
    public const string NpcLookAt = "npc.look_at";
    public const string NpcAnimation = "npc.animation";
    public const string NpcSay = "npc.say";

    public const string CompanionSpawn = "companion.spawn";
    public const string CompanionControl = "companion.control";

    /// <summary>
    /// Protocolo 1.4: o que o companheiro carrega e o que ele veste/segura — Companion.GetCompanionInventory
    /// (<c>CompanionApi.GetInventoryAsync</c>) e a ação <c>equip</c> (<c>CompanionApi.EquipAsync</c>). No Minecraft é do
    /// lado servidor, como as outras <c>companion.*</c>.
    /// </summary>
    public const string CompanionInventory = "companion.inventory";

    /// <summary>
    /// Protocolo 1.8: quebrar UM bloco numa posição — a ação <c>break_block</c> (<c>CompanionApi.BreakBlockAsync</c>):
    /// com a ferramenta que carrega, o tempo de quebra do jogo e o drop. Não anda e não escolhe o bloco: onde e em que
    /// ordem é decisão do host (biblioteca <c>ModBridge.Voxels</c>). Substitui a <c>companion.mine</c> (aposentada no 1.8).
    /// </summary>
    public const string CompanionDig = "companion.dig";

    /// <summary>
    /// Protocolo 1.6: fabricar e colocar blocos — as ações <c>craft</c> (<c>CompanionApi.CraftAsync</c>) e <c>place</c>
    /// (<c>CompanionApi.PlaceAsync</c>). No Minecraft é do lado servidor; em servidor multiplayer mexe no terreno, então
    /// depende da mesma permissão da mineração (<c>companionMine</c> no <c>config/modbridge-server.json</c>).
    /// </summary>
    public const string CompanionCraft = "companion.craft";

    /// <summary>
    /// Protocolo 1.9: ativar um objeto como o jogador faria — a ação <c>interact</c>
    /// (<c>CompanionApi.InteractAsync</c>): porta, alçapão, portão, alavanca, botão, baú (Minecraft); porta, alavanca,
    /// baú, corpo (Skyrim). Fim em <c>companion.action_finished</c> (<c>action = "interact"</c>).
    /// </summary>
    public const string CompanionInteract = "companion.interact";

    /// <summary>
    /// Protocolo 1.9: usar uma habilidade do conjunto da companheira — a ação <c>use_ability</c>
    /// (<c>CompanionApi.UseAbilityAsync</c>): feitiço, grito ou poção no Skyrim. <c>params["list"]</c> = os nomes aceitos
    /// (<c>Capabilities.GetParam(CompanionAbilities, "list")?.AsStringList()</c>). O Minecraft não declara.
    /// </summary>
    public const string CompanionAbilities = "companion.abilities";

    /// <summary>
    /// Protocolo 1.9: trocar a aparência — a ação <c>appearance</c> (<c>CompanionApi.SetAppearanceAsync</c>).
    /// <c>params["avatars"]</c> = os nomes aceitos (Minecraft: presets de cores do corpo; Skyrim: avatares do
    /// <c>ModBridge.esp</c>). Nome fora da lista dá <see cref="ModBridgeInvalidArgumentException"/> (<c>unknown_avatar</c>).
    /// </summary>
    public const string CompanionAppearance = "companion.appearance";

    /// <summary>
    /// Protocolo 1.10: o jogo toca uma fala da companheira na posição dela, para o dono e quem está perto — a ação
    /// <c>voice</c> (<c>CompanionApi.SendVoiceAsync</c>). Parâmetros: <c>codec</c>, <c>sample_rate</c>, <c>max_piece_bytes</c>,
    /// <c>max_seconds</c>, <c>default_range_m</c> e <c>max_range_m</c>.
    /// </summary>
    public const string CompanionVoice = "companion.voice";

    /// <summary>
    /// Protocolo 1.11 (§26): enviar as poses das entidades daqui para a sala, portas e o fim da sala
    /// (<see cref="CoopGameApi"/>).
    /// </summary>
    public const string CoopPose = "coop.pose";

    /// <summary>Protocolo 1.11 (§26): bonecos que seguem as poses de outro computador.</summary>
    public const string CoopPuppet = "coop.puppet";

    /// <summary>Protocolo 1.11 (§26): vida decidida pelo host da sala, dano local suspenso e loot sem o menu do jogo.</summary>
    public const string CoopCombat = "coop.combat";

    /// <summary>
    /// Protocolo 1.15 (§26.8): portas, atalhos e chefes no save de cada um (<see cref="CoopGameApi.WatchProgressAsync"/>) e o evento
    /// <c>coop.progress</c>.
    /// </summary>
    public const string CoopProgress = "coop.progress";

    /// <summary>Convites da sala pela loja do jogo (§26.10): <see cref="CoopGameApi.InviteAsync"/> e <see cref="CoopGameApi.TakeInviteAsync"/>.</summary>
    public const string CoopInvite = "coop.invite";

    /// <summary>A sala no menu do ModBridge dentro do jogo (§26.14): <see cref="CoopGameApi.ShowMenuAsync"/> e o evento <c>coop.menu</c>.</summary>
    public const string CoopMenu = "coop.menu";

    /// <summary>Protocolo 1.13 (§27): estado do VR (<see cref="VrApi.GetStatusAsync"/>).</summary>
    public const string VrStatus = "vr.status";

    /// <summary>Protocolo 1.13 (§27): cabeça e mãos do jogador (<see cref="VrApi.Read"/>).</summary>
    public const string VrPose = "vr.pose";

    /// <summary>Protocolo 1.13 (§27): botões, gatilhos e analógicos dos controles de VR (<see cref="VrApi.Read"/>).</summary>
    public const string VrInput = "vr.input";

    /// <summary>Protocolo 1.13 (§27): vibração dos controles de VR (<see cref="VrApi.HapticsAsync"/>).</summary>
    public const string VrHaptics = "vr.haptics";

    /// <summary>Protocolo 1.13 (§27): evento <c>vr.gesture</c>.</summary>
    public const string VrGesture = "vr.gesture";

    /// <summary>
    /// Protocolo 1.14 (§27.6): regras de gestos por projeto (<see cref="VrApi.SetRulesAsync"/>) e o evento <c>vr.rule</c>.
    /// </summary>
    public const string VrRules = "vr.rules";

    public const string PerceptionVision = "perception.vision";
    public const string PerceptionHearing = "perception.hearing";

    public const string EventsEntity = "events.entity";
    public const string EventsPerception = "events.perception";
    public const string EventsCompanion = "events.companion";

    /// <summary>Protocolo 1.9: evento <c>dialogue.line</c> (falas de diálogo; Skyrim).</summary>
    public const string EventsDialogue = "events.dialogue";

    /// <summary>Protocolo 1.9: evento <c>quest.updated</c> (missões; Skyrim).</summary>
    public const string EventsQuest = "events.quest";

    /// <summary>Protocolo 1.9: evento <c>location.changed</c> (o jogador entrou num lugar; Skyrim).</summary>
    public const string EventsLocation = "events.location";

    public const string InputKeyboard = "input.keyboard";
    public const string InputMouse = "input.mouse";
    public const string InputGamepad = "input.gamepad";

    public const string MediaScreen = "media.screen";
    public const string MediaAudio = "media.audio";

    /// <summary>Prints e clipes de áudio/vídeo com replay (CONTRACTS §15). Do bridge.</summary>
    public const string MediaClips = "media.clips";

    /// <summary>
    /// Protocolo 1.2: parâmetros ajustáveis de entidades (<c>EntityState.parameters</c>) — World.SetEntityParameters e o
    /// evento <c>entity.parameters_changed</c>. Params opcionais: <c>writable</c> (lista de nomes graváveis, quando o
    /// jogo sabe). Ex.: parâmetros/emotes do avatar no VRChat.
    /// </summary>
    public const string EntityParameters = "entity.parameters";

    /// <summary>
    /// "Capacidade" das ações aposentadas no protocolo 1.8 (<c>mine</c>, <c>explore</c>, <c>obtain</c> e
    /// <c>staircase</c> do companheiro; <c>scan</c> do jogador). Nenhum jogo a declara: o bridge responde UNIMPLEMENTED
    /// (no SDK, <see cref="CapabilityMissingException"/>). Essas decisões agora são do host (<c>ModBridge.Voxels</c>).
    /// </summary>
    public const string Retired = "retired.1.8";

    /// <summary>Capacidades que dependem do jogo (declaradas pelo shim).</summary>
    public static IReadOnlyList<string> Game { get; } =
    [
        PlayerQuery, PlayerMovement, PlayerLook, PlayerJump, PlayerTeleport, PlayerUseItem, PlayerAttack, PlayerChat,
        PlayerInventory, PlayerEquip, PlayerAutopilot, PlayerTasks,
        WorldQuery, WorldTime, WorldWeather, WorldBlock, WorldSpawn, WorldDespawn, WorldBlocks, WorldObjects,
        NpcQuery, NpcGoals, NpcMoveTo, NpcFollow, NpcAttack, NpcLookAt, NpcAnimation, NpcSay,
        CompanionSpawn, CompanionControl, CompanionInventory, CompanionDig, CompanionCraft,
        CompanionInteract, CompanionAbilities, CompanionAppearance, CompanionVoice,
        CoopPose, CoopPuppet, CoopCombat, CoopProgress, CoopInvite, CoopMenu,
        VrStatus, VrPose, VrInput, VrHaptics, VrGesture, VrRules,
        PerceptionVision, PerceptionHearing,
        EventsEntity, EventsPerception, EventsCompanion, EventsDialogue, EventsQuest, EventsLocation,
        EntityParameters,
    ];

    /// <summary>Capacidades do próprio bridge (independem do jogo).</summary>
    public static IReadOnlyList<string> Bridge { get; } =
    [
        InputKeyboard, InputMouse, InputGamepad, MediaScreen, MediaAudio, MediaClips,
    ];

    /// <summary>Todas as capacidades conhecidas.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Game, .. Bridge];
}

/// <summary>Os lugares do corpo com nome (<c>VrRule.Place</c>). "Other" é o lado contrário ao da mão principal.</summary>
public static class VrPlaces
{
    /// <summary>Têmpora, dos dois lados.</summary>
    public const string Temple = "temple";

    /// <summary>Pescoço.</summary>
    public const string Neck = "neck";

    /// <summary>Atrás do ombro.</summary>
    public const string Shoulder = "shoulder";

    /// <summary>Atrás do outro ombro.</summary>
    public const string OtherShoulder = "other_shoulder";

    /// <summary>Peito.</summary>
    public const string Chest = "chest";

    /// <summary>O outro lado do peito.</summary>
    public const string OtherChest = "other_chest";

    /// <summary>Quadril.</summary>
    public const string Hip = "hip";

    /// <summary>O outro lado do quadril.</summary>
    public const string OtherHip = "other_hip";

    /// <summary>Costas, na altura da lombar.</summary>
    public const string Back = "back";
}

/// <summary>Os gestos do evento <see cref="EventTypes.VrGesture"/> (campo <c>gesture</c>).</summary>
public static class VrGestures
{
    /// <summary>Apontou: braço esticado, só o indicador solto.</summary>
    public const string Point = "point";

    /// <summary>Acenou: mão erguida, de um lado para o outro.</summary>
    public const string Wave = "wave";

    /// <summary>Chamou: mão aberta à frente, puxando para si.</summary>
    public const string Beckon = "beckon";

    /// <summary>Mandou parar: palma para a frente, parada.</summary>
    public const string Stop = "stop";

    /// <summary>Ofereceu: mão à frente com a palma para cima.</summary>
    public const string Offer = "offer";

    /// <summary>Pegou: fechou a mão à frente do corpo.</summary>
    public const string Grab = "grab";
}

/// <summary>Tipos de evento. Ver docs/CONTRACTS.md, seção 5.</summary>
public static class EventTypes
{
    public const string SessionOpened = "session.opened";
    public const string SessionClosed = "session.closed";

    /// <summary>
    /// Protocolo 1.1: as capacidades da sessão mudaram (o shim mandou <c>CapabilitiesUpdate</c>, ou um lado do
    /// jogo entrou/saiu de uma sessão que continua aberta). data: <c>added</c>, <c>removed</c> (listas de nomes),
    /// <c>reason</c>, <c>game</c>. Evento do bridge: não exige capacidade. <see cref="GameSession"/> já se atualiza
    /// sozinha com ele (ver <see cref="ModBridgeClientOptions.AutoRefreshCapabilities"/>).
    /// </summary>
    public const string SessionCapabilitiesChanged = "session.capabilities_changed";

    public const string EntitySpawned = "entity.spawned";
    public const string EntityRemoved = "entity.removed";
    public const string EntityDied = "entity.died";
    public const string EntityDamaged = "entity.damaged";
    public const string EntityTargetChanged = "entity.target_changed";
    public const string EntityGoalChanged = "entity.goal_changed";
    public const string EntityUpdated = "entity.updated";
    public const string PlayerChat = "player.chat";

    /// <summary>
    /// O usuário FALOU no microfone (CONTRACTS §23). source = o jogador deste computador (vazio se o jogo não disser);
    /// data: <c>text</c>, <c>confidence</c> (0 a 1), <c>duration_ms</c>, <c>language</c>. Só existe se ele ligou o
    /// microfone na tela Áudio do Studio. Não exige capacidade do jogo.
    /// </summary>
    public const string PlayerVoice = "player.voice";

    /// <summary>
    /// Alguém falou no SOM DO JOGO (CONTRACTS §23): transcrição, sem dizer quem. data: <c>text</c>,
    /// <c>confidence</c>, <c>duration_ms</c>, <c>language</c>. Pode ser um NPC ou outra pessoa no chat de voz do jogo:
    /// é contexto, NUNCA uma ordem do usuário.
    /// </summary>
    public const string HearingSpeech = "hearing.speech";

    /// <summary>
    /// Protocolo 1.7: andamento de uma ação longa do piloto automático do protagonista (<c>walk</c>,
    /// <c>mine_block</c>, <c>collect</c>, <c>eat</c>). source = o jogador; data: <c>action</c>, <c>step</c> (etapa,
    /// ex.: <c>"ponto"</c>, <c>"quebrando"</c>, <c>"coletando"</c>, <c>"comendo"</c>), <c>detail</c> (texto curto) e,
    /// quando dá, <c>progress</c> (0 a 1). Coberto por <see cref="CapabilityNames.PlayerAutopilot"/>.
    /// </summary>
    public const string PlayerTaskProgress = "player.task_progress";

    /// <summary>
    /// Protocolo 1.7: fim de uma ação longa do piloto automático (<c>walk</c>, <c>mine_block</c>, <c>collect</c>,
    /// <c>eat</c>). source = o jogador; data: <c>action</c>, <c>success</c>, <c>reason</c> (na falha:
    /// <c>stuck</c>, <c>too_far</c>, <c>missing_tool</c> com <c>needed</c>, <c>protected</c>, <c>no_food</c>,
    /// <c>timeout</c>, <c>stopped</c>, <c>interrupted</c>...) e os dados da ação (<c>walk</c>: <c>position</c>,
    /// <c>reached</c>; <c>mine_block</c>: <c>block</c>, <c>drop</c>; <c>collect</c>: <c>items</c>; <c>eat</c>:
    /// <c>item</c>, <c>food</c>). Coberto por <see cref="CapabilityNames.PlayerAutopilot"/>.
    /// </summary>
    public const string PlayerTaskFinished = "player.task_finished";
    public const string SoundPlayed = "sound.played";
    public const string PerceptionChanged = "perception.changed";
    public const string CompanionInteract = "companion.interact";

    /// <summary>
    /// Um companheiro terminou (ou interrompeu) uma ação. source = o companheiro; data: <c>action</c>
    /// (<c>move_to</c>, <c>follow</c>, <c>pick_up</c>, <c>give</c>...), <c>success</c> e, na falha, <c>reason</c>.
    /// Protocolo 1.6: <c>action = "craft"</c> traz <c>crafted</c> (<c>"id xN"</c>) e, na falha
    /// <c>missing_materials</c>, <c>missing</c> (lista <c>"id xN"</c>). Protocolo 1.8: <c>"break_block"</c> traz
    /// <c>block</c>, <c>position</c>, <c>drop</c> (<c>"id xN"</c>), <c>collected</c> e <c>tool</c> (falha:
    /// <c>no_block</c>, <c>too_far</c>, <c>missing_tool</c> com <c>needed</c>, <c>protected</c>, <c>unbreakable</c>,
    /// <c>unsafe</c>, <c>inventory_full</c>, <c>timeout</c>, <c>interrupted</c>); <c>"walk"</c> traz <c>position</c>,
    /// <c>reached</c> e <c>points</c> (falha: <c>stuck</c>, <c>unsafe</c>, <c>timeout</c>, <c>interrupted</c>). Um
    /// parceiro que desligou termina a ação em andamento com <c>reason = "shutdown"</c>.
    /// </summary>
    public const string CompanionActionFinished = "companion.action_finished";

    /// <summary>
    /// Protocolo 1.6: andamento de uma ação longa do companheiro (<c>obtain</c>, <c>explore</c>, <c>staircase</c>,
    /// <c>craft</c>). source = o companheiro; data: <c>action</c>, <c>step</c> (etapa, ex.: <c>"madeira"</c>,
    /// <c>"mesa"</c>, <c>"picareta_madeira"</c>, <c>"pedra"</c>, <c>"picareta_pedra"</c>, <c>"tochas"</c>,
    /// <c>"explorando"</c>, <c>"caverna"</c>, <c>"ravina"</c>, <c>"montanha"</c>, <c>"escada"</c>,
    /// <c>"minerando"</c>, <c>"voltando"</c>, <c>"pausa_distancia"</c>), <c>detail</c> (texto curto em pt-BR) e,
    /// quando dá, <c>progress</c> (0 a 1). Coberto por <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionTaskProgress = "companion.task_progress";

    /// <summary>
    /// Protocolo 1.6: o companheiro se curou comendo um minério (ou lingote). source = o companheiro; data:
    /// <c>item</c> (id), <c>amount</c> (vida recuperada), <c>health</c> (vida depois) e <c>source</c>
    /// (<c>"given"</c>: o jogador deu e ele comeu na hora; <c>"backpack"</c>: comeu sozinho da mochila). Coberto por
    /// <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionHealed = "companion.healed";

    /// <summary>
    /// Protocolo 1.6: a vida do companheiro chegou a 0 e ele DESLIGOU (não morre: fica sentado, invulnerável e ignorado
    /// pelos monstros, com a mochila; qualquer ação dá <c>UNAVAILABLE</c> até religar). source = o companheiro; data:
    /// <c>cause</c>. No estado: <c>extra.powered = false</c> e <c>pose = "shutdown"</c>. Coberto por
    /// <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionShutdown = "companion.shutdown";

    /// <summary>
    /// Protocolo 1.6: o companheiro desligado religou (minérios dados pelo jogador ou recarga lenta até 50% da vida).
    /// source = o companheiro; data: <c>health</c>. Coberto por <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionRebooted = "companion.rebooted";

    /// <summary>
    /// Protocolo 1.9 (regra de controle, CONTRACTS §22.5): o jogo tomou a companheira (cena, diálogo, carregamento,
    /// queda). source = a companheira; data: <c>cause</c> (<c>dialogue</c>, <c>scene</c>, <c>load</c>, <c>downed</c>,
    /// <c>game</c>). Até o <see cref="CompanionControlRestored"/>, toda ordem dá <see cref="ModBridgeUnavailableException"/>
    /// e o estado traz <c>extra.control = "game"</c>. Coberto por <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionControlReleased = "companion.control_released";

    /// <summary>
    /// Protocolo 1.9: o jogo devolveu a companheira. data: <c>cause</c> (a do released). A ordem anterior NÃO volta
    /// sozinha: o host decide. Coberto por <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionControlRestored = "companion.control_restored";

    /// <summary>
    /// Protocolo 1.9: a companheira caiu (sangramento no Skyrim; no Minecraft sai junto com o
    /// <see cref="CompanionShutdown"/>). source = a companheira; target = quem derrubou; data: <c>cause</c>
    /// (<c>damage</c>, <c>fall</c>, <c>drown</c>, <c>fire</c>...), <c>health</c>. Coberto por
    /// <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionDowned = "companion.downed";

    /// <summary>
    /// Protocolo 1.9: a companheira se levantou (no Minecraft, junto com o <see cref="CompanionRebooted"/>). data:
    /// <c>health</c>. Coberto por <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionRecovered = "companion.recovered";

    /// <summary>
    /// Protocolo 1.9: a companheira ficou longe demais do dono. data: <c>distance_m</c>, <c>reason</c> (<c>far</c>,
    /// <c>other_cell</c>). Coberto por <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionLost = "companion.lost";

    /// <summary>
    /// Protocolo 1.9: uma fala de diálogo. source = quem fala; target = quem ouve; data: <c>text</c>, <c>topic</c>,
    /// <c>choice</c> (bool: escolha do jogador), <c>speaker_name</c>. Coberto por
    /// <see cref="CapabilityNames.EventsDialogue"/>.
    /// </summary>
    public const string DialogueLine = "dialogue.line";

    /// <summary>
    /// Protocolo 1.9: uma missão mudou. data: <c>quest</c> (id), <c>name</c>, <c>stage</c> (int), <c>objective</c>
    /// (texto), <c>state</c> (<c>started</c>, <c>objective</c>, <c>completed</c>, <c>failed</c>). Coberto por
    /// <see cref="CapabilityNames.EventsQuest"/>.
    /// </summary>
    public const string QuestUpdated = "quest.updated";

    /// <summary>
    /// Protocolo 1.9: o jogador entrou num lugar. source = o jogador; data: <c>location</c> (id), <c>name</c>,
    /// <c>kind</c> (<c>city</c>, <c>town</c>, <c>dungeon</c>, <c>interior</c>, <c>wilderness</c>, <c>other</c>),
    /// <c>discovered</c> (bool: primeira vez), <c>previous</c>. Coberto por <see cref="CapabilityNames.EventsLocation"/>.
    /// </summary>
    public const string LocationChanged = "location.changed";

    /// <summary>
    /// Protocolo 1.4: alguém deu um item ao companheiro (agachado + clique direito nele com o item na mão, ou jogando
    /// o item perto dele). source = quem deu; target = o companheiro; data: <c>item</c> (id), <c>count</c>,
    /// <c>from</c> (id de quem deu), <c>source</c> (<c>"click"</c> ou <c>"thrown"</c>), <c>slot</c> onde foi parar
    /// (<see cref="EquipSlots"/>: <c>main</c>, <c>off</c>, <c>head</c>, <c>chest</c>, <c>legs</c>, <c>feet</c> ou
    /// <c>backpack</c>) e <c>equipped</c> (verdadeiro se ele equipou sozinho). Coberto por
    /// <see cref="CapabilityNames.EventsCompanion"/>.
    /// </summary>
    public const string CompanionItemReceived = "companion.item_received";

    /// <summary>
    /// Protocolo 1.2: parâmetros ajustáveis de uma entidade mudaram. source = a entidade; data: <c>changed</c> (mapa
    /// nome → valor; leia com <see cref="GameEvent.ChangedParameters"/>) e, quando o jogo informa, <c>avatar_id</c>.
    /// Coberto pela capacidade <see cref="CapabilityNames.EntityParameters"/>.
    /// </summary>
    public const string EntityParametersChanged = "entity.parameters_changed";

    /// <summary>
    /// Protocolo 1.11 (§26.4), só com a sala aberta: golpe em entidade com <c>guard</c>, que não tirou vida. source = quem
    /// levou, target = quem bateu; data: <c>amount</c>, <c>cause</c>, <c>power_attack</c>, <c>sneak_attack</c>, <c>blocked</c>.
    /// </summary>
    public const string CoopHit = "coop.hit";

    /// <summary>Um amigo da sala mandou uma mensagem deste mod (<c>ctx.Coop.SendAsync</c>). Só dentro de projetos.</summary>
    public const string CoopMessage = "coop.message";

    /// <summary>Ativaram algo com <c>loot_lock</c> (corpo, baú, item no chão, amigo caído). source = quem, target = o quê.</summary>
    public const string CoopLootRequested = "coop.loot_requested";

    /// <summary>Num convidado, um gatilho fez nascer um inimigo que o jogo do host não tem (§26.3.3). source = o inimigo, target = o jogador.</summary>
    public const string CoopStray = "coop.stray";

    /// <summary>O jogador largou um item. source = o jogador, target = o item no chão; data: <c>id</c>, <c>name</c>, <c>count</c>.</summary>
    public const string CoopItemDropped = "coop.item_dropped";

    /// <summary>Equipamento visível de uma entidade compartilhada. source; data: <c>worn</c>, <c>main_hand</c>, <c>off_hand</c>.</summary>
    public const string CoopEquipment = "coop.equipment";

    /// <summary>O corpo que a pessoa criou no jogo, e a roupa dele. source = o jogador; data: <c>body</c>, que só o mesmo jogo entende.</summary>
    public const string CoopBody = "coop.body";

    /// <summary>Um gesto de uma entidade compartilhada. source; data: <c>action</c>, <c>hand</c>.</summary>
    public const string CoopAction = "coop.action";

    /// <summary>O jogador abriu ou fechou uma porta que não carrega outra área. source = a porta; data: <c>open</c>.</summary>
    public const string CoopDoor = "coop.door";

    /// <summary>
    /// Protocolo 1.15 (§26.8), só com a sala aberta: o jogador mudou algo que o co-op divide. source = o jogador; data: <c>key</c>,
    /// <c>kind</c> (<c>world</c> ou <c>milestone</c>), <c>name</c> e <c>state</c>. O que veio de um amigo não gera este evento.
    /// </summary>
    public const string CoopProgress = "coop.progress";

    /// <summary>
    /// §26.14: a pessoa pediu algo da sala pelo menu do ModBridge dentro do jogo. data: <c>action</c> (<c>open</c>, <c>invite</c>,
    /// <c>copy</c>, <c>accept</c>, <c>refuse</c> ou <c>leave</c>) e, para responder a um pedido, <c>peer</c>.
    /// </summary>
    public const string CoopMenu = "coop.menu";

    /// <summary>§26.13, só com a sala aberta: a dificuldade que o jogador escolheu, ao abrir e quando muda. data: <c>difficulty</c>.</summary>
    public const string CoopDifficulty = "coop.difficulty";

    /// <summary>§26.8, só com a sala aberta: o jogo daqui não pôde ir ao capítulo em que a sala está. data: <c>place</c>, o nome dele.</summary>
    public const string CoopApart = "coop.apart";

    /// <summary>O jogador local ia morrer e ficou caído. source = o jogador.</summary>
    public const string CoopDowned = "coop.downed";

    /// <summary>§26.9: o jogador morreu e espera os amigos. source = o jogador; data: <c>place</c>, onde o jogo o faria nascer.</summary>
    public const string CoopFell = "coop.fell";

    /// <summary>§26.9: o jogador descansou. source = o jogador; data: <c>place</c>, que só o mesmo jogo entende.</summary>
    public const string CoopRested = "coop.rested";

    /// <summary>§26.9: quem esperava está vivo de novo. source = o jogador.</summary>
    public const string CoopReturned = "coop.returned";

    /// <summary>O atalho "ir até o host" foi usado no jogo.</summary>
    public const string CoopGotoRequested = "coop.goto_requested";

    /// <summary>
    /// Protocolo 1.13 (§27): o jogador fez um gesto com a mão no VR. source = o jogador, target = para quem (se o jogo sabe);
    /// data: <c>gesture</c> (ver <see cref="VrGestures"/>), <c>hand</c> (<c>left</c> ou <c>right</c>) e, se o jogo sabe,
    /// <c>position</c> e <c>direction</c> da mão no mundo.
    /// </summary>
    public const string VrGesture = "vr.gesture";

    /// <summary>
    /// Protocolo 1.14 (§27.6): o jogador fez um gesto criado por este projeto (<see cref="VrApi.SetRulesAsync"/>). Só o projeto
    /// dono recebe. source = o jogador; data: <c>rule</c> (o nome da regra), <c>hand</c> (<c>left</c> ou <c>right</c>),
    /// <c>owner</c> e, se o jogo sabe, <c>position</c> e <c>direction</c> da mão no mundo.
    /// </summary>
    public const string VrRule = "vr.rule";

    /// <summary>Eventos gerados pelo próprio bridge sobre a sessão (não exigem capacidade).</summary>
    public static IReadOnlyList<string> BridgeEvents { get; } =
    [
        SessionOpened, SessionClosed, SessionCapabilitiesChanged,
    ];

    /// <summary>
    /// Confere se <paramref name="type"/> casa com <paramref name="pattern"/>. Aceita <c>*</c> (tudo) e
    /// prefixo com curinga (<c>entity.*</c>), como o filtro de <c>Subscribe</c>.
    /// </summary>
    public static bool Matches(string type, string pattern)
    {
        if (string.IsNullOrEmpty(pattern) || pattern == "*")
        {
            return true;
        }

        if (pattern.EndsWith('*'))
        {
            return type.StartsWith(pattern[..^1], StringComparison.Ordinal);
        }

        return string.Equals(type, pattern, StringComparison.Ordinal);
    }
}

/// <summary>
/// Versão do protocolo ModBridge implementada por este SDK (docs/CONTRACTS.md §13.1, §14.1, §16.1, §17.1, §18, §19, §20,
/// §21, §22, §25 e §26).
/// </summary>
public static class ProtocolInfo
{
    /// <summary>Versão maior (mudanças incompatíveis).</summary>
    public const uint Major = 1;

    /// <summary>
    /// Versão menor (acréscimos compatíveis; 2 = parâmetros de entidade; 3 = inventário do protagonista e mira suave;
    /// 4 = equipamento, inventário e mineração do companheiro; 5 = nome do companheiro; 6 = parceiro autônomo —
    /// fabricar, colocar, procurar, obter, escada — e expressões; 7 = piloto automático do protagonista —
    /// caminho, andar, minerar, colocar, comer, coletar, fabricar, fundir, procurar e parar; 8 = primitivas — ler blocos,
    /// quebrar um bloco e andar por pontos —, com as macros que decidiam no jogo aposentadas; 9 = companheira humana e
    /// RPGs — esperar, interagir, usar habilidade, aparência, ativar, regra de controle e eventos de diálogo, missão e
    /// lugar; 10 = voz da companheira tocada pelo jogo; 11 = co-op entre computadores, boca e emoção na voz;
    /// 12 = estado em memória compartilhada; 13 = realidade virtual; 14 = regras de gestos do VR por projeto;
    /// 15 = progresso dividido no co-op).
    /// </summary>
    public const uint Minor = 15;
}

/// <summary>Marcadores genéricos de <c>EntityState.tags</c>.</summary>
public static class EntityTags
{
    public const string Player = "player";
    public const string Local = "local";
    public const string Npc = "npc";
    public const string Companion = "companion";
    public const string Hostile = "hostile";
    public const string Passive = "passive";

    /// <summary>O personagem que o próprio jogo põe ao lado de quem joga, para proteger ou para ajudar.</summary>
    public const string Ally = "ally";
}

/// <summary>
/// Protocolo 1.3: categorias genéricas de item (<c>InventoryItem.kinds</c>; um item pode ter várias). O jogo marca as
/// que souber; ex.: no Minecraft o arco é <c>bow</c>, <c>ranged</c> e <c>weapon</c>. Use com
/// <c>InventoryItem.Is</c>, <c>InventoryState.FindInHotbar</c>, <c>Has</c> e <c>CountOf</c>.
/// </summary>
public static class ItemKinds
{
    /// <summary>Comida (no Minecraft, <c>extra</c>: <c>nutrition</c> e <c>saturation</c>).</summary>
    public const string Food = "food";

    /// <summary>Arma (corpo a corpo ou à distância).</summary>
    public const string Weapon = "weapon";

    /// <summary>Arma corpo a corpo (espada, machado, maça, tridente...).</summary>
    public const string Melee = "melee";

    /// <summary>Espada.</summary>
    public const string Sword = "sword";

    /// <summary>Machado (também <c>tool</c>).</summary>
    public const string Axe = "axe";

    /// <summary>Arma à distância (arco, besta, tridente...).</summary>
    public const string Ranged = "ranged";

    /// <summary>Arco.</summary>
    public const string Bow = "bow";

    /// <summary>Besta (no Minecraft, <c>extra</c>: <c>charged</c>).</summary>
    public const string Crossbow = "crossbow";

    /// <summary>Munição.</summary>
    public const string Ammo = "ammo";

    /// <summary>Flecha (também <c>ammo</c>).</summary>
    public const string Arrow = "arrow";

    /// <summary>Escudo (bloqueia ataques).</summary>
    public const string Shield = "shield";

    /// <summary>Ferramenta (picareta, pá, enxada, machado...).</summary>
    public const string Tool = "tool";

    /// <summary>Bloco que dá para colocar.</summary>
    public const string Block = "block";

    /// <summary>Poção (as arremessáveis também são <c>throwable</c>).</summary>
    public const string Potion = "potion";

    /// <summary>Armadura (vestível num slot de armadura).</summary>
    public const string Armor = "armor";

    /// <summary>Arremessável (bola de neve, ovo, pérola, tridente, poção arremessável...).</summary>
    public const string Throwable = "throwable";
}

/// <summary>Climas genéricos aceitos por <c>World.SetWeather</c>.</summary>
public static class WeatherKinds
{
    public const string Clear = "clear";
    public const string Rain = "rain";
    public const string Thunder = "thunder";
}

/// <summary>
/// Protocolo 1.4: slots do companheiro — o <c>slot</c> de <c>CompanionApi.EquipAsync</c> e o <c>slot</c> do evento
/// <c>companion.item_received</c> (onde o item foi parar).
/// </summary>
public static class EquipSlots
{
    /// <summary>Escolhe sozinho (padrão do <c>EquipAsync</c>): arma na mão principal, armadura no corpo, escudo na secundária.</summary>
    public const string Auto = "auto";

    /// <summary>Mão principal.</summary>
    public const string Main = "main";

    /// <summary>Mão secundária (ex.: escudo).</summary>
    public const string Off = "off";

    /// <summary>Cabeça (capacete).</summary>
    public const string Head = "head";

    /// <summary>Peito (peitoral).</summary>
    public const string Chest = "chest";

    /// <summary>Pernas (calças).</summary>
    public const string Legs = "legs";

    /// <summary>Pés (botas).</summary>
    public const string Feet = "feet";

    /// <summary>Mochila (só em <c>companion.item_received</c>: o item foi guardado, não equipado).</summary>
    public const string Backpack = "backpack";
}

/// <summary>
/// Protocolo 1.6: expressões da viseira do companheiro (<c>CompanionApi.ExpressAsync</c>). Sem expressão forçada, o
/// jogo escolhe sozinho pela ação/estado (atacando → <see cref="Angry"/>, seguindo → <see cref="Happy"/>, minerando
/// → <see cref="Focused"/>...).
/// </summary>
public static class CompanionFaces
{
    /// <summary>Volta ao automático (o jogo escolhe pela ação/estado).</summary>
    public const string Auto = "auto";

    /// <summary>Neutra (com piscadas).</summary>
    public const string Neutral = "neutral";

    /// <summary>Feliz.</summary>
    public const string Happy = "happy";

    /// <summary>Brava.</summary>
    public const string Angry = "angry";

    /// <summary>Descansando (zZ subindo).</summary>
    public const string Resting = "resting";

    /// <summary>Pensando (… animado) — ex.: enquanto a IA responde.</summary>
    public const string Thinking = "thinking";

    /// <summary>Concentrada (minerando, fabricando, obtendo).</summary>
    public const string Focused = "focused";

    /// <summary>Surpresa.</summary>
    public const string Surprised = "surprised";

    /// <summary>Machucada.</summary>
    public const string Hurt = "hurt";

    /// <summary>Triste.</summary>
    public const string Sad = "sad";

    /// <summary>Amor (coração).</summary>
    public const string Love = "love";

    /// <summary>Falando (boca mexendo).</summary>
    public const string Talking = "talking";

    /// <summary>As expressões que dá para forçar (sem <see cref="Auto"/>).</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Neutral, Happy, Angry, Resting, Thinking, Focused, Surprised, Hurt, Sad, Love, Talking,
    ];
}

/// <summary>Protocolo 1.6: estados da antena do companheiro (<c>CompanionApi.ExpressAsync</c>, parâmetro <c>antenna</c>).</summary>
public static class CompanionAntenna
{
    /// <summary>Ponta acesa (verde-ciano): IA conectada.</summary>
    public const string On = "on";

    /// <summary>Apagada (cinza): sem IA. É o padrão.</summary>
    public const string Off = "off";

    /// <summary>Piscando: a IA está pensando agora.</summary>
    public const string Blink = "blink";
}

/// <summary>
/// Cores do corpo do companheiro (<c>CompanionApi.ExpressAsync</c>, parâmetro <c>skin</c>, ou o atalho
/// <c>CompanionApi.SetSkinAsync</c>; capacidade <c>companion.control</c>). Só o corpo/roupa muda de cor — a viseira, as
/// expressões e a antena não. A cor fica salva no mundo, todos os jogadores veem igual e o estado do companheiro traz
/// <c>extra.skin</c> (<c>EntityState.Skin</c>; <c>""</c> = padrão). Campo novo e opcional, compatível com o protocolo
/// 1.6: nome que o jogo não conhece dá <see cref="ModBridgeInvalidArgumentException"/>.
/// <code>
/// await ctx.Session.Companions.SetSkinAsync(liaId, CompanionSkins.Vermelho, ct);
/// var cor = CompanionSkins.FromText("preto"); // "grafite"
/// </code>
/// </summary>
public static class CompanionSkins
{
    /// <summary>Volta à cor padrão (<see cref="Azul"/>); no estado, <c>extra.skin</c> fica <c>""</c>.</summary>
    public const string Default = "default";

    /// <summary>Azul: a cor padrão.</summary>
    public const string Azul = "azul";

    /// <summary>Vermelho.</summary>
    public const string Vermelho = "vermelho";

    /// <summary>Verde.</summary>
    public const string Verde = "verde";

    /// <summary>Amarelo.</summary>
    public const string Amarelo = "amarelo";

    /// <summary>Roxo.</summary>
    public const string Roxo = "roxo";

    /// <summary>Laranja.</summary>
    public const string Laranja = "laranja";

    /// <summary>Rosa.</summary>
    public const string Rosa = "rosa";

    /// <summary>Grafite (cinza-escuro, quase preto).</summary>
    public const string Grafite = "grafite";

    /// <summary>A paleta inteira, na ordem (sem <see cref="Default"/>).</summary>
    public static IReadOnlyList<string> All { get; } = [Azul, Vermelho, Verde, Amarelo, Roxo, Laranja, Rosa, Grafite];

    /// <summary>Apelidos (chave sem acento, minúscula) → nome da paleta ou <see cref="Default"/>.</summary>
    private static readonly Dictionary<string, string> Aliases = BuildAliases();

    /// <summary>
    /// É um nome que o jogo aceita: um da paleta (<see cref="All"/>) ou <see cref="Default"/>? Ignora espaços nas
    /// pontas e maiúsculas; apelidos (<c>"preto"</c>, <c>"red"</c>...) não contam — para eles use <see cref="FromText"/>.
    /// </summary>
    public static bool IsKnown(string? skin)
    {
        var text = skin?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (string.Equals(text, Default, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var name in All)
        {
            if (string.Equals(text, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// O nome da paleta a partir de um texto livre, em português ou inglês, sem ligar para acento, maiúscula e espaços
    /// (<c>"Vermelha"</c>/<c>"red"</c> → <see cref="Vermelho"/>, <c>"preto"</c>/<c>"cinza"</c> → <see cref="Grafite"/>,
    /// <c>"lilás"</c> → <see cref="Roxo"/>, <c>"cor-de-rosa"</c> → <see cref="Rosa"/>...); <c>"padrão"</c>,
    /// <c>"default"</c>, <c>"normal"</c> e <c>"original"</c> → <see cref="Default"/>. Nulo = vazio ou desconhecido.
    /// </summary>
    public static string? FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return Aliases.TryGetValue(AliasKey(text), out var skin) ? skin : null;
    }

    /// <summary>Minúscula, sem acento, sem pontuação nas pontas e com espaços (e hífens) simples.</summary>
    private static string AliasKey(string text)
    {
        var decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(c) || c == '-' || c == '_')
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(c);
        }

        return sb.ToString().Normalize(NormalizationForm.FormC).Trim('.', '!', '?', ',', ';', '"', '\'', ' ');
    }

    private static Dictionary<string, string> BuildAliases()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string value, params string[] keys)
        {
            map[value] = value;
            foreach (var key in keys)
            {
                map[key] = value;
            }
        }

        Add(Default, "padrao", "normal", "original");
        Add(Azul, "blue");
        Add(Vermelho, "vermelha", "red");
        Add(Verde, "green");
        Add(Amarelo, "amarela", "yellow");
        Add(Roxo, "roxa", "lilas", "violeta", "purple");
        Add(Laranja, "orange");
        Add(Rosa, "rosado", "rosada", "cor de rosa", "pink");
        Add(Grafite, "preto", "preta", "cinza", "cinzento", "cinzenta", "black", "gray", "grey", "graphite");
        return map;
    }
}
