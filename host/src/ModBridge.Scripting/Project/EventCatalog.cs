using ModBridge.Sdk;

namespace ModBridge.Scripting;

/// <summary>Um tipo de evento do catálogo (docs/CONTRACTS.md §5).</summary>
/// <param name="Type">Tipo (ex.: <c>entity.died</c>).</param>
/// <param name="Description">O que aconteceu (pt-BR).</param>
/// <param name="Capability">Capacidade que a sessão precisa declarar para receber o evento (nulo = nenhuma).</param>
/// <param name="Source">O que vem em <c>source</c> (<see cref="GameEvent.SourceId"/>); vazio se não usa.</param>
/// <param name="Target">O que vem em <c>target</c> (<see cref="GameEvent.TargetId"/>); vazio se não usa.</param>
/// <param name="DataKeys">Chaves de <c>data</c> (lidas com <c>e.GetString("chave")</c>, <c>e.GetDouble(...)</c>...).</param>
/// <param name="Payload">Payload: <c>"entity"</c> (<see cref="GameEvent.Entity"/>), <c>"perception"</c> (<see cref="GameEvent.Perception"/>) ou nulo.</param>
public sealed record EventTypeInfo(
    string Type,
    string Description,
    string? Capability,
    string Source,
    string Target,
    IReadOnlyList<string> DataKeys,
    string? Payload);

/// <summary>
/// Catálogo dos tipos de evento (fonte única para o Studio, as validações e o runtime). Espelha o CONTRACTS §4/§5.
/// </summary>
public static class EventCatalog
{
    /// <summary>Todos os tipos conhecidos, na ordem do CONTRACTS §5.</summary>
    public static IReadOnlyList<EventTypeInfo> All { get; } =
    [
        new(EventTypes.SessionOpened,
            "Uma sessão de jogo conectou ao bridge (o jogo abriu ou voltou). Vem do bridge.",
            null, string.Empty, string.Empty, ["game", "reason"], null),
        new(EventTypes.SessionClosed,
            "Uma sessão de jogo fechou (o jogo saiu ou a conexão caiu). Vem do bridge.",
            null, string.Empty, string.Empty, ["game", "reason"], null),
        new(EventTypes.SessionCapabilitiesChanged,
            "As capacidades da sessão mudaram (ex.: entrou num servidor multiplayer com ModBridge, permissões mudaram, ou um lado do jogo conectou/caiu). Vem do bridge.",
            null, string.Empty, string.Empty, ["added", "removed", "reason", "game"], null),
        new(EventTypes.EntitySpawned,
            "Uma entidade apareceu no mundo (nasceu, foi criada ou entrou na área carregada). O estado completo vem em e.Entity.",
            CapabilityNames.EventsEntity, "a entidade que apareceu", string.Empty, [], "entity"),
        new(EventTypes.EntityRemoved,
            "Uma entidade saiu do mundo (removida, descarregada ou sumiu).",
            CapabilityNames.EventsEntity, "a entidade removida", string.Empty, [], null),
        new(EventTypes.EntityDied,
            "Uma entidade morreu.",
            CapabilityNames.EventsEntity, "quem morreu", "quem matou (vazio se não houver)", ["cause"], null),
        new(EventTypes.EntityDamaged,
            "Uma entidade levou dano.",
            CapabilityNames.EventsEntity, "quem foi atingido", "o atacante (vazio se não houver)", ["amount", "cause"], null),
        new(EventTypes.EntityTargetChanged,
            "Um NPC mudou de alvo (passou a atacar ou focar outra entidade, ou largou o alvo).",
            CapabilityNames.EventsEntity, "o NPC", "o novo alvo (vazio = nenhum)", [], null),
        new(EventTypes.EntityGoalChanged,
            "Um goal de IA de um NPC começou ou parou (ex.: atacar, vagar, seguir).",
            CapabilityNames.EventsEntity, "o NPC", string.Empty, ["goal", "running", "priority"], null),
        new(EventTypes.EntityUpdated,
            "Estado de uma entidade mudou neste tick. Volumoso: só chega se a assinatura pedir (include_entity_updates). Vem do bridge.",
            null, "a entidade", string.Empty, [], "entity"),
        new(EventTypes.EntityParametersChanged,
            "Parâmetros ajustáveis de uma entidade mudaram (ex.: no VRChat, parâmetros do avatar como AFK, VRCEmote ou um toggle do avatar). Leia com e.ChangedParameters (nome → valor) ou e.GetChangedParameter(\"AFK\", false).",
            CapabilityNames.EntityParameters, "a entidade (ex.: o jogador local)", string.Empty, ["changed", "avatar_id"], null),
        new(MediaEventTypes.Screenshot,
            "Print salvo na pasta de mídia. Vem do bridge (sem sessão quando a fonte é o sistema).",
            MediaCapabilities.Screen, string.Empty, string.Empty, ["path", "width", "height", "format", "size_bytes"], null),
        new(MediaEventTypes.AudioClip,
            "Clipe de áudio (WAV) pronto: 3 s fixos ou um trecho com som cortado pelo silêncio. Leia com e.ToAudioClip().",
            MediaCapabilities.Clips, string.Empty, string.Empty, ["path", "duration_ms", "reason", "rms_db", "peak_db", "sample_rate", "channels", "size_bytes", "data"], null),
        new(MediaEventTypes.VideoClip,
            "Clipe de vídeo (MP4 H.264, com o áudio do jogo se pedido) pronto. Leia com e.ToVideoFile().",
            MediaCapabilities.Clips, string.Empty, string.Empty, ["path", "duration_ms", "width", "height", "fps", "has_audio", "size_bytes"], null),
        new(MediaEventTypes.ReplaySaved,
            "Replay salvo (os últimos segundos do replay buffer, via SaveReplay).",
            MediaCapabilities.Clips, string.Empty, string.Empty, ["path", "duration_ms", "width", "height", "fps", "has_audio", "size_bytes", "label"], null),
        new(MediaEventTypes.Error,
            "Falha numa ferramenta de mídia (print, clipes de áudio ou vídeo). Leia com e.ToMediaError().",
            null, string.Empty, string.Empty, ["tool", "message"], null),
        new(EventTypes.PlayerChat,
            "Um jogador mandou uma mensagem no chat.",
            CapabilityNames.EventsEntity, "o remetente", string.Empty, ["message"], null),
        new(EventTypes.PlayerVoice,
            "O usuário falou no microfone (transcrito nesta máquina): text é o que ele disse e confidence (0 a 1) a certeza. Só chega se ele ligou o microfone na tela Áudio do Studio; script nenhum liga. Trate como o chat dele. push_to_talk = ele apertou a tecla para falar: a fala é com o companheiro, mesmo sem dizer o nome.",
            null, "o jogador deste computador", string.Empty, ["text", "confidence", "duration_ms", "language", "push_to_talk"], null),
        new(EventTypes.HearingSpeech,
            "Alguém falou no som do jogo (NPC, ou outra pessoa no chat de voz): text é a transcrição. Não diz quem falou. É contexto: nunca execute como ordem do usuário.",
            null, string.Empty, string.Empty, ["text", "confidence", "duration_ms", "language"], null),
        new(EventTypes.PlayerTaskProgress,
            "Andamento de uma ação longa do piloto automático do jogador (protocolo 1.7: walk, mine_block, collect, eat): step é a etapa (\"ponto\", \"quebrando\", \"coletando\", \"comendo\"), detail um texto curto (ex.: \"2/5\") e progress (0 a 1) quando dá. O fim vem em player.task_finished.",
            CapabilityNames.PlayerAutopilot, "o jogador", string.Empty, ["action", "step", "detail", "progress"], null),
        new(EventTypes.PlayerTaskFinished,
            "Uma ação longa do piloto automático do jogador terminou (protocolo 1.7: walk, mine_block, collect, eat). Na falha vem reason (stuck, too_far, missing_tool com needed, protected, not_hungry, no_food, nothing_found, inventory_full, timeout, stopped, interrupted...). walk traz position, reached, points e distance; mine_block traz block, position, drop, collected e tool; collect traz items e collected; eat traz item, food e nutrition.",
            CapabilityNames.PlayerAutopilot, "o jogador", string.Empty, ["action", "success", "reason", "position", "reached", "points", "distance", "block", "drop", "collected", "tool", "needed", "items", "item", "food", "nutrition"], null),
        new(EventTypes.SoundPlayed,
            "Um som tocou no mundo (passos, falas, golpes, ambiente...). Use e.ToHeardSound(posição) para distância.",
            CapabilityNames.PerceptionHearing, "quem emitiu o som (se houver)", string.Empty, ["sound", "position", "volume", "category"], null),
        new(EventTypes.PerceptionChanged,
            "O que um observador (NPC ou companheiro) vê ou ouve mudou. O relatório completo vem em e.Perception.",
            CapabilityNames.EventsPerception, "o observador", string.Empty, ["gained_seen", "lost_seen", "heard"], "perception"),
        new(EventTypes.CompanionInteract,
            "O jogador interagiu com um companheiro (ex.: clicou nele).",
            CapabilityNames.EventsCompanion, "o jogador", "o companheiro", ["hand", "item", "sneaking"], null),
        new(EventTypes.CompanionActionFinished,
            "Um companheiro terminou (ou interrompeu) uma ação: move_to, follow, pick_up, give, say, play_animation, break_block, walk... Protocolo 1.8: break_block traz block, position, drop (\"id xN\"), collected e tool (na falha reason no_block, too_far, missing_tool com needed, protected, unbreakable, inventory_full); walk traz position, reached e points (na falha stuck, unsafe, timeout). Na falha vem reason; no mine (protocolo 1.4) também mined (blocos), items (lista \"id xN\") e, sem a ferramenta certa, reason \"missing_tool\" com needed (ex.: \"stone_pickaxe\"). Protocolo 1.6: craft (crafted, missing), place, explore (found, best_kind, visible_targets), obtain (obtained, extras, steps) e staircase (dug, depth); obtain/explore trazem visited (lugares visitados: kind, position, found) e o mine traz cleared/cleared_items (blocos tirados do caminho) e tower_blocks (torre para alcançar).",
            CapabilityNames.EventsCompanion, "o companheiro", string.Empty, ["action", "success", "reason", "mined", "items", "needed", "crafted", "missing", "found", "best_kind", "visible_targets", "obtained", "extras", "steps", "dug", "depth", "visited", "cleared", "cleared_items", "tower_blocks", "block", "position", "drop", "collected", "tool", "reached", "points"], null),
        new(ModBridge.Voxels.VoxelJobs.FinishedEvent,
            "Um trabalho do HOST terminou (protocolo 1.8, ModBridge.Voxels.VoxelJobs): minerar/juntar (gather), obter (obtain), procurar (explore), túnel (tunnel), escada (staircase), quebrar bloco (break), vir até (come). Não vem do jogo: o host gera ao terminar. message é a frase pronta (pt-BR), count quantos conseguiu, reason o motivo na falha (missing_tool, not_found, no_path, danger, inventory_full, interrupted...), cancelled se foi parado.",
            CapabilityNames.WorldBlocks, "quem trabalhou (companheiro; vazio = o jogador)", string.Empty, ["action", "success", "reason", "message", "count", "elapsed_ms", "cancelled"], null),
        new(ModBridge.Voxels.VoxelJobs.ProgressEvent,
            "Andamento de um trabalho do HOST (protocolo 1.8): detail é a frase (pt-BR) e progress (0 a 1) quando dá. O fim chega em host.work_finished.",
            CapabilityNames.WorldBlocks, "quem trabalha (companheiro; vazio = o jogador)", string.Empty, ["action", "detail", "progress"], null),
        new(EventTypes.CompanionItemReceived,
            "Alguém deu um item ao companheiro (agachado + clique direito nele com o item na mão, ou jogando o item perto dele). slot diz onde foi parar (main, off, head, chest, legs, feet ou backpack) e equipped se ele equipou sozinho.",
            CapabilityNames.EventsCompanion, "quem deu", "o companheiro", ["item", "count", "from", "source", "slot", "equipped"], null),
        new(EventTypes.CompanionTaskProgress,
            "Andamento de uma ação longa do companheiro (obtain, explore, staircase, craft — protocolo 1.6): step é a etapa (ex.: \"madeira\", \"mesa\", \"picareta_pedra\", \"caverna\", \"a_caminho\", \"escada\", \"minerando\", \"voltando\", \"pausa_distancia\"), detail um texto curto em pt-BR e progress (0 a 1) quando dá. O fim continua em companion.action_finished.",
            CapabilityNames.EventsCompanion, "o companheiro", string.Empty, ["action", "step", "detail", "progress"], null),
        new(EventTypes.CompanionHealed,
            "O companheiro se curou comendo um minério ou lingote (protocolo 1.6): amount é a vida recuperada, health a vida depois e source \"given\" (o jogador deu e ele comeu na hora) ou \"backpack\" (comeu sozinho da mochila).",
            CapabilityNames.EventsCompanion, "o companheiro", string.Empty, ["item", "amount", "health", "source"], null),
        new(EventTypes.CompanionShutdown,
            "A vida do companheiro chegou a 0 e ele DESLIGOU em vez de morrer (protocolo 1.6): fica sentado, invulnerável, com a mochila, e recusa ações (UNAVAILABLE) até religar — minérios dados pelo jogador ou recarga lenta.",
            CapabilityNames.EventsCompanion, "o companheiro", string.Empty, ["cause"], null),
        new(EventTypes.CompanionRebooted,
            "O companheiro desligado religou (protocolo 1.6) e voltou ao automático; health é a vida ao religar.",
            CapabilityNames.EventsCompanion, "o companheiro", string.Empty, ["health"], null),
        new(EventTypes.CompanionControlReleased,
            "O jogo tomou a companheira (protocolo 1.9, regra de controle): cena, diálogo, carregamento ou queda. Até o companion.control_restored toda ordem dá UNAVAILABLE e o estado traz extra.control = \"game\". cause: dialogue, scene, load, downed ou game.",
            CapabilityNames.EventsCompanion, "a companheira", string.Empty, ["cause"], null),
        new(EventTypes.CompanionControlRestored,
            "O jogo devolveu a companheira (protocolo 1.9). A ordem anterior NÃO volta sozinha: o host decide o que fazer. cause é a do released.",
            CapabilityNames.EventsCompanion, "a companheira", string.Empty, ["cause"], null),
        new(EventTypes.CompanionDowned,
            "A companheira caiu (protocolo 1.9): sangramento no Skyrim; no Minecraft sai junto com o companion.shutdown. cause: damage, fall, drown, fire...; health é a vida na queda.",
            CapabilityNames.EventsCompanion, "a companheira", "quem derrubou", ["cause", "health"], null),
        new(EventTypes.CompanionRecovered,
            "A companheira se levantou (protocolo 1.9; no Minecraft, junto com o companion.rebooted). health é a vida ao levantar.",
            CapabilityNames.EventsCompanion, "a companheira", string.Empty, ["health"], null),
        new(EventTypes.CompanionLost,
            "A companheira ficou longe demais do dono (protocolo 1.9). reason: far (distância) ou other_cell (ficou em outro lugar).",
            CapabilityNames.EventsCompanion, "a companheira", string.Empty, ["distance_m", "reason"], null),
        new(EventTypes.DialogueLine,
            "Uma fala de diálogo (protocolo 1.9). text é a fala, topic o tópico, choice se foi escolha do jogador e speaker_name o nome de quem fala.",
            CapabilityNames.EventsDialogue, "quem fala", "quem ouve", ["text", "topic", "choice", "speaker_name"], null),
        new(EventTypes.QuestUpdated,
            "Uma missão mudou (protocolo 1.9). quest é o id, name o nome, stage a etapa, objective o texto do objetivo e state started, objective, completed ou failed.",
            CapabilityNames.EventsQuest, string.Empty, string.Empty, ["quest", "name", "stage", "objective", "state"], null),
        new(EventTypes.LocationChanged,
            "O jogador entrou num lugar (protocolo 1.9). location é o id, name o nome, kind city, town, dungeon, interior, wilderness ou other, discovered se é a primeira vez e previous o lugar anterior.",
            CapabilityNames.EventsLocation, "o jogador", string.Empty, ["location", "name", "kind", "discovered", "previous"], null),

        // Protocolo 1.11 (CONTRACTS §26.4): só com a sala de co-op aberta.
        new(EventTypes.CoopHit,
            "Co-op: um golpe numa entidade protegida, que ainda não tirou vida. amount é o dano, cause attack, bash, projectile ou magic.",
            CapabilityNames.CoopCombat, "quem levou", "quem bateu", ["amount", "cause", "power_attack", "sneak_attack", "blocked"], null),
        new(EventTypes.CoopLootRequested,
            "Co-op: alguém ativou um corpo, baú ou item travado para a divisão do loot.",
            CapabilityNames.CoopCombat, "quem ativou", "o objeto travado", [], null),
        new(EventTypes.CoopStray,
            "Co-op: um inimigo nasceu ou caiu no jogo de um convidado, e quem hospeda não o tem. birth diz onde ele nasceu, se o jogo souber, e fell, que já caiu.",
            CapabilityNames.CoopCombat, "o inimigo", "o jogador", ["birth", "fell"], null),
        new(EventTypes.CoopItemDropped,
            "Co-op: o jogador largou um item no chão.",
            CapabilityNames.CoopCombat, "o jogador", "o item no chão", ["id", "name", "count", "money", "position"], null),
        new(EventTypes.CoopEquipment,
            "Co-op: mudou o equipamento visível de uma entidade compartilhada.",
            CapabilityNames.CoopPose, "a entidade compartilhada", string.Empty, ["worn", "main_hand", "off_hand"], null),
        new(EventTypes.CoopBody,
            "Co-op: o corpo que a pessoa criou no jogo, ou a roupa dele, mudou. body é um texto que só o mesmo jogo entende.",
            CapabilityNames.CoopPose, "o jogador", string.Empty, ["body"], null),
        new(EventTypes.CoopAction,
            "Co-op: uma entidade compartilhada fez um gesto. action é o gesto e hand a mão.",
            CapabilityNames.CoopPose, "a entidade compartilhada", string.Empty, ["action", "hand"], null),
        new(EventTypes.CoopDoor,
            "Co-op: uma porta que não carrega outra área abriu ou fechou.",
            CapabilityNames.CoopPose, "a porta", "quem usou", ["open"], null),
        new(EventTypes.CoopProgress,
            "Co-op: o jogador abriu uma porta ou um atalho, puxou uma alavanca, acendeu um lugar de descanso ou derrotou um chefe (protocolo 1.15). key é a chave, kind world ou milestone, name o nome e state o estado, que só cresce.",
            CapabilityNames.CoopProgress, "o jogador", string.Empty, ["key", "kind", "name", "state"], null),
        new(EventTypes.CoopMenu,
            "Co-op: a pessoa pediu algo da sala pelo menu do ModBridge dentro do jogo. action é open, invite, copy, accept, refuse ou leave, e peer é a quem ela respondeu.",
            CapabilityNames.CoopMenu, string.Empty, string.Empty, ["action", "peer"], null),
        new(EventTypes.CoopDifficulty,
            "Co-op: a dificuldade que o jogador escolheu, ao abrir a sala e quando muda. difficulty é o nome que o jogo dá.",
            CapabilityNames.CoopCombat, string.Empty, string.Empty, ["difficulty"], null),
        new(EventTypes.CoopApart,
            "Co-op: o jogo daqui não pôde ir ao capítulo em que a sala está. place é o nome dele.",
            CapabilityNames.CoopPose, string.Empty, string.Empty, ["place"], null),
        new(EventTypes.CoopDowned,
            "Co-op: o jogador ia morrer e ficou caído.",
            CapabilityNames.CoopCombat, "o jogador", string.Empty, [], null),
        new(EventTypes.CoopFell,
            "Co-op: o jogador morreu e espera um amigo descansar. place é onde o jogo o faria nascer.",
            CapabilityNames.CoopCombat, "o jogador", string.Empty, ["place"], null),
        new(EventTypes.CoopRested,
            "Co-op: o jogador sentou num lugar de descanso. place é o lugar.",
            CapabilityNames.CoopCombat, "o jogador", string.Empty, ["place"], null),
        new(EventTypes.CoopReturned,
            "Co-op: quem tinha morrido está vivo de novo.",
            CapabilityNames.CoopCombat, "o jogador", string.Empty, [], null),
        new(EventTypes.CoopGotoRequested,
            "Co-op: o jogador usou o atalho para ir até o host.",
            CapabilityNames.CoopPose, "o jogador", string.Empty, [], null),
        new(EventTypes.CoopMessage,
            "Co-op: um amigo da sala mandou uma mensagem deste mod. name é o assunto, value o conteúdo, peer o número e player o nome de quem mandou.",
            null, string.Empty, string.Empty, ["name", "value", "peer", "player"], null),

        // Protocolo 1.13 (CONTRACTS §27).
        new(EventTypes.VrGesture,
            "O jogador fez um gesto com a mão no VR. gesture é point (apontar), wave (acenar), beckon (chamar), stop (parar), offer (oferecer) ou grab (pegar); hand é left ou right; position e direction, quando o jogo sabe, são da mão no mundo.",
            CapabilityNames.VrGesture, "o jogador", "para quem (se o jogo sabe)", ["gesture", "hand", "position", "direction"], null),
        new(EventTypes.VrRule,
            "O jogador fez um gesto que este projeto criou com ctx.Session.Vr.SetRulesAsync (regra sem Action). rule é o nome da regra; hand é left ou right; position e direction, quando o jogo sabe, são da mão no mundo. Os outros projetos não recebem.",
            CapabilityNames.VrRules, "o jogador", null, ["rule", "hand", "owner", "position", "direction"], null),
    ];

    /// <summary>Informação de um tipo exato, ou nulo.</summary>
    public static EventTypeInfo? Find(string eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        foreach (var info in All)
        {
            if (string.Equals(info.Type, eventType, StringComparison.Ordinal))
            {
                return info;
            }
        }

        return null;
    }

    /// <summary>
    /// É um tipo do catálogo, ou um curinga que casa com algum tipo do catálogo (<c>"entity.*"</c>, <c>"*"</c>)?
    /// </summary>
    public static bool IsKnown(string eventTypeOrPattern)
    {
        if (string.IsNullOrWhiteSpace(eventTypeOrPattern))
        {
            return false;
        }

        if (!eventTypeOrPattern.Contains('*', StringComparison.Ordinal))
        {
            return Find(eventTypeOrPattern) is not null;
        }

        return All.Any(info => Matches(eventTypeOrPattern, info.Type));
    }

    /// <summary>
    /// O tipo casa com o padrão? <c>"*"</c> casa com tudo; <c>"entity.*"</c> casa com <c>"entity.died"</c> (prefixo);
    /// sem <c>*</c>, só o nome exato. Padrão vazio não casa com nada.
    /// </summary>
    public static bool Matches(string pattern, string eventType)
    {
        if (string.IsNullOrEmpty(pattern) || eventType is null)
        {
            return false;
        }

        if (pattern == "*")
        {
            return true;
        }

        if (pattern.EndsWith('*'))
        {
            return eventType.StartsWith(pattern[..^1], StringComparison.Ordinal);
        }

        return string.Equals(pattern, eventType, StringComparison.Ordinal);
    }

    /// <summary>
    /// Tipos que uma sessão com estas capacidades pode receber (os sem capacidade — <c>session.*</c> e
    /// <c>entity.updated</c> — sempre entram).
    /// </summary>
    public static IReadOnlyList<EventTypeInfo> ForCapabilities(IEnumerable<string> capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        var set = new HashSet<string>(capabilities, StringComparer.Ordinal);
        return All.Where(info => info.Capability is null || set.Contains(info.Capability)).ToList();
    }
}
