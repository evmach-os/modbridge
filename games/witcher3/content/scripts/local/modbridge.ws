// ModBridge - lado WitcherScript do The Witcher 3 (esqueleto, fase 10).
//
// Instalacao: <jogo>\mods\modModBridge\content\scripts\local\modbridge.ws
// Conteudo proprio, compilado pelo proprio jogo. Nao depende de extenders nem de outros mods.
// Mantenha este arquivo em ASCII (sem acentos): o compilador de scripts do jogo e sensivel a
// codificacao.
//
// Papel: o script so traduz. Ele drena os comandos que a DLL do ModBridge recebeu do bridge,
// aplica cada um na thread do jogo e devolve resultado, estado e eventos. Toda a logica de mod
// fica nos scripts C# do host. A rede fica na DLL; o script nunca espera a rede.
//
// Codigos de resultado (ResultCode do protocolo): 0 OK, 1 ERROR, 2 NOT_FOUND, 3 UNSUPPORTED,
// 4 INVALID_ARGUMENT, 5 TIMEOUT, 6 UNAVAILABLE.

// ---------------------------------------------------------------------------------------------
// Funcoes nativas registradas pela DLL do ModBridge
// ---------------------------------------------------------------------------------------------
// TODO(fase-10, witcher3): funcoes nativas expostas ao WitcherScript pela DLL; descomentar estas declaracoes so quando a DLL registrar as funcoes antes da compilacao dos scripts (um import sem a nativa quebra a compilacao de todos os scripts do jogo).
//
// import function ModBridge_IsConnected() : bool;
// import function ModBridge_PollCommand(out requestId : int, out op : name, out args : string) : bool;
// import function ModBridge_PushResult(requestId : int, code : int, message : string);
// import function ModBridge_BeginSnapshot(gameTimeMs : int);
// import function ModBridge_PushEntity(id : string, entityType : string, pos : Vector, rot : EulerAngles, health : float, maxHealth : float, tags : string);
// import function ModBridge_PushEvent(eventType : string, sourceId : string, targetId : string, data : string);
// import function ModBridge_EndSnapshot();

// ---------------------------------------------------------------------------------------------
// Estado do lado script
// ---------------------------------------------------------------------------------------------
class CModBridge extends CObject
{
    private var initialized : bool;
    private var tickCount : int;

    public function Init()
    {
        initialized = true;
        tickCount = 0;
        LogChannel('ModBridge', "CModBridge.Init");
    }

    public function IsInitialized() : bool
    {
        return initialized;
    }

    // Chamado pelo timer do jogador (ver gancho no fim do arquivo), sempre na thread do jogo.
    public function OnTick(dt : float)
    {
        if (!initialized)
        {
            return;
        }

        tickCount += 1;

        // TODO(fase-10, witcher3): drenar a fila com ModBridge_PollCommand e despachar cada op (move_to, follow, attack_target, look_at, play_animation, say, set_time, set_weather, spawn_entity, despawn, spawn_companion, control_companion).
        // TODO(fase-10, witcher3): montar o TickSnapshot (jogador + NPCs proximos) com ModBridge_BeginSnapshot / ModBridge_PushEntity / ModBridge_EndSnapshot, so quando algo mudou.
    }

    // -----------------------------------------------------------------------------------------
    // Leitura de estado
    // -----------------------------------------------------------------------------------------

    // TODO(fase-10, witcher3): mapear NPCs, IA e animacoes: ler CNewNPC proximos (posicao, rotacao, vida, atitude, alvo, comportamento ativo) para EntityState.
    private function CollectNpcs()
    {
    }

    // -----------------------------------------------------------------------------------------
    // Comandos de NPC (Npc.*): cada um devolve um ResultCode
    // -----------------------------------------------------------------------------------------

    // TODO(fase-10, witcher3): MoveTo pela acao de movimento do proprio ator (navegacao do jogo).
    private function ApplyMoveTo(npc : CNewNPC, target : Vector, speed : float) : int
    {
        return 3;
    }

    // TODO(fase-10, witcher3): PlayAnimation por evento/variavel de comportamento do ator.
    private function ApplyPlayAnimation(npc : CNewNPC, animation : name, loop : bool) : int
    {
        return 3;
    }

    // TODO(fase-10, witcher3): Say como fala/texto flutuante do ator.
    private function ApplySay(npc : CNewNPC, text : string) : int
    {
        return 3;
    }

    // -----------------------------------------------------------------------------------------
    // Eventos (entity.*, companion.*)
    // -----------------------------------------------------------------------------------------

    // TODO(fase-10, witcher3): emitir entity.died / entity.damaged / entity.target_changed a partir de funcoes do ator envolvidas por anotacao (@wrapMethod).
    public function EmitEvent(eventType : string, sourceId : string, targetId : string, data : string)
    {
    }
}

// ---------------------------------------------------------------------------------------------
// Gancho no ciclo do jogo
// ---------------------------------------------------------------------------------------------
// TODO(fase-10, witcher3): ligar o CModBridge no jogador sem substituir scripts vanilla, usando as anotacoes nativas do compilador (patch 4.04+, a confirmar na versao alvo). Esboco a validar:
// (OnSpawned e um "event" em CR4Player: confirmar se @wrapMethod aceita events; se nao, envolver
// outro metodo chamado uma vez quando o jogador entra no mundo.)
//
// @addField(CR4Player)
// var modBridge : CModBridge;
//
// @wrapMethod(CR4Player) function OnSpawned(spawnData : SEntitySpawnData)
// {
//     wrappedMethod(spawnData);
//     modBridge = new CModBridge in this;
//     modBridge.Init();
//     AddTimer('ModBridgeTick', 0.0, true);
// }
//
// @addMethod(CR4Player) timer function ModBridgeTick(dt : float, id : int)
// {
//     modBridge.OnTick(dt);
// }
