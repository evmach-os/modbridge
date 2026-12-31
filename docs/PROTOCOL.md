# ModBridge — Referência do protocolo (v1.15)

Referência completa dos dois protocolos do ModBridge e da memória compartilhada de mídia. A fonte
da verdade das mensagens são os arquivos em `proto/modbridge/v1/` (`common.proto`,
`control.proto`, `gamelink.proto`, `coop.proto`, `vr.proto`); endereços, nomes de capacidades e eventos são fixados em
[CONTRACTS.md](CONTRACTS.md). Se algo aqui divergir deles, eles valem.

Pacote protobuf: `modbridge.v1` · C#: `ModBridge.Protocol.V1` · Java:
`com.evmach.modbridge.protocol.v1` · Rust: `mb_proto::v1`.

## 1. Canais

| Canal | Entre | Transporte | Endereço padrão | Override | Quem inicia |
| --- | --- | --- | --- | --- | --- |
| **Control API** | host ↔ bridge | gRPC (HTTP/2) sobre named pipe | `\\.\pipe\modbridge-control` | `--control-pipe <nome>` no bridge; `MODBRIDGE_CONTROL=pipe://<nome>` no host | host |
| Control API (fallback) | host ↔ bridge | gRPC sobre TCP | `127.0.0.1:47900` | `--control-tcp <host:porta>`; `MODBRIDGE_CONTROL=tcp://host:porta` | host |
| **Game Link** | shim ↔ bridge | TCP local, protobuf com prefixo de tamanho varint | `127.0.0.1:47800` | `--gamelink <host:porta>` no bridge; `MODBRIDGE_GAMELINK` ou `-Dmodbridge.gamelink=host:port` no shim | shim |
| **Frames** | bridge → host | memória compartilhada | `Local\ModBridge.Frames` | — | bridge cria |
| **Áudio** | bridge → host | memória compartilhada | `Local\ModBridge.Audio` | — | bridge cria |

Sem `MODBRIDGE_CONTROL`, o host tenta o named pipe e cai para o TCP.

Os dois protocolos usam o **mesmo vocabulário**: as requisições do Control API
(`SetMovementRequest`, `ListNpcsRequest`, ...) são as mesmas mensagens que viajam dentro de
`Command` no Game Link.

## 2. Versionamento

- Versão atual do protocolo: **1.15** (`ProtocolVersion { major: 1, minor: 15 }`). Versão dos
  componentes: `0.5.0`.
- Acréscimos desde a 1.0 (todos aditivos): **1.1** `CapabilitiesUpdate` (capacidades trocadas em tempo de
  execução, [CONTRACTS §13](CONTRACTS.md#13-minecraft-multiplayer-protocolo-11)); **1.2** parâmetros de entidade
  (`EntityState.parameters`, `World.SetEntityParameters`, [CONTRACTS §14](CONTRACTS.md#14-parâmetros-de-entidade-protocolo-12-e-vrchat));
  **1.3** inventário do protagonista (`Player.GetInventory`, `SelectSlot`, `SwapHands`), mira suave
  (`LookRequest.duration_ms`) e identidade do mundo (`WorldState.save_id`/`save_name`),
  [CONTRACTS §16](CONTRACTS.md#16-inventário-do-protagonista-e-mira-suave-protocolo-13);
  **1.4** equipamento, inventário e mineração do companheiro (`Companion.GetCompanionInventory`, ações `equip` e
  `mine` do `ControlCompanionRequest`, capacidades `companion.inventory` e `companion.mine`, evento
  `companion.item_received`; `mine` e `companion.mine` aposentados no 1.8),
  [CONTRACTS §17](CONTRACTS.md#17-equipamento-e-mineração-do-companheiro-protocolo-14);
  **1.5** nome do companheiro (ação `rename` do `ControlCompanionRequest`, `CompanionRename`),
  [CONTRACTS §18](CONTRACTS.md#18-nome-do-companheiro-protocolo-15);
  **1.6** parceiro autônomo e aparência (ações `craft`, `place`, `explore`, `obtain`, `staircase` e `expression` do
  `ControlCompanionRequest`, capacidades `companion.craft` e `companion.explore`, eventos `companion.task_progress`,
  `companion.healed`, `companion.shutdown` e `companion.rebooted`, `EntityState.extra.powered`; `explore`, `obtain`,
  `staircase` e `companion.explore` aposentados no 1.8),
  [CONTRACTS §19](CONTRACTS.md#19-parceiro-autônomo-e-aparência-protocolo-16);
  **1.7** piloto automático do protagonista (`Player.Task` com `PlayerTaskRequest`: ações `path`, `walk`,
  `mine_block`, `place`, `eat`, `collect`, `craft`, `smelt`, `scan` (aposentado no 1.8) e `stop`; op `player_task` (61) do `Command`;
  capacidades `player.autopilot` e `player.tasks`; eventos `player.task_progress` e `player.task_finished`),
  [CONTRACTS §20](CONTRACTS.md#20-piloto-automático-do-protagonista-protocolo-17);
  **1.8** primitivas de mundo e decisões no host (`World.GetBlocks` com `GetBlocksRequest`/`BlocksResponse`/`BlockInfo`;
  op `get_blocks` (27) e payload `blocks` (18) no Game Link; ações `break_block` (21) e `walk` (22) do
  `ControlCompanionRequest`; campo `face` no `CompanionPlace`; capacidades `world.blocks` e `companion.dig`;
  **aposentados**: `mine`, `explore`, `obtain` e `staircase` do companheiro, `scan` do `Player.Task` e
  `allow_build`/`allow_dig` do `PlayerPath` — os campos continuam no proto, mas nenhum jogo implementa e o bridge
  responde `UNIMPLEMENTED`), §13 e [CONTRACTS §21](CONTRACTS.md#21-primitivas-de-mundo-e-decisões-no-host-protocolo-18).
  **1.9** companheira humana e RPGs (ações `wait` (23), `interact` (24), `use_ability` (25) e `appearance` (26) do
  `ControlCompanionRequest`; ação `activate` (20) do `PlayerTaskRequest`; capacidades `companion.interact`,
  `companion.abilities`, `companion.appearance`, `events.dialogue`, `events.quest` e `events.location`; eventos
  `companion.control_released`/`control_restored`, `companion.downed`/`recovered`, `companion.lost`, `dialogue.line`,
  `quest.updated` e `location.changed`; regra de controle; adaptador `skyrim`),
  [CONTRACTS §22](CONTRACTS.md#22-companheira-humana-rpgs-e-skyrim-protocolo-19). Complemento do 1.9 (aditivo, mesma
  versão): `World.GetObjects` (op `get_objects` (28), payload `objects` (19), capacidade `world.objects`), `items` no
  fim do `interact`/`activate`, `CompanionCraft.station` (3, falha `no_station`) e as habilidades `unlock` e
  `light_torch` do `use_ability`, [CONTRACTS §22.9](CONTRACTS.md#229-complemento-objetos-itens-obtidos-estação-e-habilidades-de-ferramenta).
  **1.10** voz da companheira pelo jogo (ação `voice` (27) do `ControlCompanionRequest`, capacidade `companion.voice`):
  [CONTRACTS §25](CONTRACTS.md#25-a-voz-pelo-jogo-protocolo-110).
  **1.11** co-op entre computadores (serviço `Coop`, op `coop` (62), `coop_poses`, capacidades `coop.*`), [CONTRACTS §26](CONTRACTS.md#26-co-op-entre-computadores-protocolo-111).
  **1.12** estado do jogo em memória compartilhada (`TickSnapshot.captured_us` e `capture_cost_us`), [CONTRACTS §8.3](CONTRACTS.md#83-estado-do-jogo--localmodbridgestateinstance_id-protocolo-112).
  **1.13** realidade virtual (serviço `Vr`, op `vr_haptics` (63), `vr_frame`, capacidades `vr.*`, evento `vr.gesture`),
  [CONTRACTS §27](CONTRACTS.md#27-realidade-virtual-protocolo-113); e, no co-op, `CoopPose.body`, `Coop.Peek`, `Coop.Describe`,
  `CoopRoom.max_players`, as ações `loot_remove` e `experience`, o parâmetro `max_speed_mps` de `coop.pose` e os de
  `coop.combat` (`loot_remove`, `experience`, `guest_quest_items`),
  [CONTRACTS §26](CONTRACTS.md#26-co-op-entre-computadores-protocolo-111).
  **1.14** regras de gestos do VR por projeto (`Vr.SetRules`, `ClearRules` e `GetRules`, op `vr_rules` (64), capacidade `vr.rules`,
  evento `vr.rule`), [CONTRACTS §27.6](CONTRACTS.md#276-regras-de-gestos-protocolo-114).
  **1.15** progresso dividido no co-op (`CoopRequest.progress_watch` e `progress_apply`, capacidade e evento `coop.progress`),
  [CONTRACTS §26.8](CONTRACTS.md#268-progresso-dividido-protocolo-115).
  O bridge 1.15 aceita shims 1.0 a 1.15 (um shim 1.4–1.7 que ainda declare `companion.mine`/`companion.explore` não
  libera mais as ações aposentadas; um shim ≤ 1.8 não declara as capacidades do 1.9).
- O shim declara a versão em `Hello.protocol_version`; o bridge responde a dele em
  `HelloAck.protocol_version` e a sessão expõe a do shim em `SessionInfo.protocol_version`.
- **`major` diferente → conexão recusada** (`HelloAck.accepted = false`, `reason` explica, o
  bridge fecha). `minor` diferente é aceito: os dois lados ignoram campos que não conhecem
  (comportamento padrão do proto3).
- **Sobe `minor`**: campo novo, mensagem nova, RPC novo, capacidade nova, evento novo, valor novo
  num campo string documentado (ex.: um novo `pose`).
- **Sobe `major`**: remover ou renomear campo, mudar tipo ou número de campo, mudar a semântica
  ou a unidade de um campo existente, mudar o framing. Um `major` novo ganha um pacote novo
  (`proto/modbridge/v2/`, `modbridge.v2`).
- Capacidades têm versão própria (`Capability.version`, hoje sempre `1`). Mudar o comportamento
  de uma capacidade sem quebrar o protocolo sobe a versão dela.

## 3. Convenções

| Assunto | Regra |
| --- | --- |
| Tempo | Milissegundos (`*_ms`), nunca ticks. Instantes absolutos em Unix epoch (`timestamp_ms`; µs em `*_us`). |
| Distância e posição | Metros (`Vec3`, `*_m`). Velocidade em m/s. |
| Ângulos | Graus (`Rotation`, `fov_deg`, `angle_deg`). A convenção de eixos é a do jogo e é documentada pelo adaptador em `params["convention"]` da capacidade `player.look`. |
| IDs de entidade | String estável dentro da sessão (no Minecraft, o UUID da entidade). Referência completa: `EntityRef { game, session, id }`. |
| Tipos e itens | String no formato do jogo (ex.: `"minecraft:zombie"`, `"minecraft:stone"`). |
| `session` vazio | A única sessão conectada. Zero ou 2+ sessões → `FAILED_PRECONDITION`. |
| `player_id` / `entity_id` vazio | O jogador local/principal da sessão (onde o campo documenta isso). |
| Específico de um jogo | Vai em `map<string, Value> extra`. **Nunca** existe RPC exclusivo de um jogo. |
| Regra dos dois jogos | Um campo novo só entra no protocolo se fizer sentido em pelo menos dois dos quatro jogos (Minecraft, BG3, Witcher 3, Cyberpunk). Se não, vai para `extra`. |
| Campos não informados | Valor padrão do proto3 (0, `""`, `false`) significa "não informado/padrão" onde o campo documenta isso (ex.: `radius_m = 0` ignora o filtro). |

Exemplo de convenção de ângulos (Minecraft): yaw 0 olha para +Z (sul) e cresce no sentido
horário visto de cima (90 = −X, oeste); pitch −90 olha para cima e +90 para baixo. Outro jogo
pode usar outra convenção; o script que precisa de ângulos absolutos lê a capacidade
`player.look` ou usa os alvos `position`/`entity_id`, que são neutros.

## 4. Game Link (shim ↔ bridge)

### 4.1 Framing

Cada mensagem é um protobuf precedido do seu tamanho em bytes como **varint** (o mesmo formato
de `writeDelimitedTo`/`parseDelimitedFrom` em Java e `encode_length_delimited` em Rust).

```
[ tamanho N: varint, 1 a 5 bytes ][ N bytes: ShimMessage ou BridgeMessage ][ tamanho ][ ... ]
```

Exemplo: uma mensagem de 300 bytes começa com `AC 02` (300 = `0b10_0101100` → `0x2C | 0x80`,
depois `0x02`).

- O shim envia sempre `ShimMessage`; o bridge envia sempre `BridgeMessage`.
- Não há outro cabeçalho: o tipo vem do `oneof msg`.

| `ShimMessage.msg` (jogo → bridge) | Uso |
| --- | --- |
| `hello` (1) | Primeira mensagem, obrigatória |
| `result` (2) | `CommandResult` de um `Command` |
| `snapshot` (3) | `TickSnapshot` (estado alterado + eventos do tick) |
| `ping` (4) / `pong` (5) | Heartbeat e medição de RTT |
| `goodbye` (6) | Encerramento educado |
| `capabilities` (7) | Troca das capacidades (1.1) |
| `coop_poses` (8) | Poses para a sala de co-op, sem resposta (1.11) |
| `vr_frame` (9) | Cabeça, mãos e botões do VR, sem resposta (1.13) |

| `BridgeMessage.msg` (bridge → jogo) | Uso |
| --- | --- |
| `hello_ack` (1) | Resposta ao `Hello` |
| `command` (2) | Comando a aplicar no jogo |
| `ping` (3) / `pong` (4) | Heartbeat e medição de RTT |
| `resync` (5) | Pede um `TickSnapshot` completo |
| `goodbye` (6) | Encerramento educado (ex.: bridge fechando com Ctrl+C) |

### 4.2 Handshake e ciclo de vida

```mermaid
sequenceDiagram
    participant J as Shim (jogo)
    participant B as Bridge
    J->>B: conecta TCP 127.0.0.1:47800
    J->>B: Hello{protocol_version 1.0, game, game_version, side, instance_id, capabilities, ...}
    Note over B: sem Hello em 5 s → fecha
    alt major == 1
        B->>J: HelloAck{accepted=true, session_id="minecraft-1", heartbeat_interval_ms=1000, link_timeout_ms=5000}
        J->>B: TickSnapshot{full=true, ...}
        loop enquanto conectado
            B->>J: Command{request_id, ...}
            J->>B: CommandResult{request_id, ...}
            J->>B: TickSnapshot{full=false, deltas, events}
            B->>J: LinkPing (a cada 1000 ms)
            J->>B: LinkPong (na thread de rede)
        end
    else major != 1
        B->>J: HelloAck{accepted=false, reason}
        B--xJ: fecha a conexão
        Note over J: registra o motivo e tenta de novo com backoff
    end
```

1. O shim conecta e envia `Hello` (primeira mensagem, em até **5 s**).
2. O bridge responde `HelloAck`. Com `accepted = false` a conexão é encerrada.
3. O shim envia o primeiro `TickSnapshot` com `full = true`.
4. O bridge envia `Command`; o shim enfileira, aplica no tick e responde `CommandResult` com o
   mesmo `request_id`.
5. O shim envia `TickSnapshot` só com o que mudou, sempre que houver algo.
6. `LinkPing`/`LinkPong` em qualquer direção, respondidos na thread de rede.
7. Qualquer lado pode mandar `Goodbye` antes de fechar.

### 4.3 `Hello` e `HelloAck`

| `Hello` | Tipo | Significado |
| --- | --- | --- |
| `protocol_version` (1) | `ProtocolVersion` | Versão que o shim fala (hoje `1.6`; o bridge aceita qualquer `1.x`) |
| `game` (2) | string | `"minecraft"`, `"bg3"`, `"witcher3"`, `"cyberpunk"`, `"darksouls3"` (o mock usa `"mock"`) |
| `game_version` (3) | string | Versão do jogo, ex.: `"26.4.1"` |
| `side` (4) | `Side` | `SIDE_CLIENT`, `SIDE_SERVER` ou `SIDE_BOTH` (jogos sem divisão) |
| `instance_id` (5) | string | Igual para todas as conexões do mesmo processo do jogo (no Minecraft, UUID gerado uma vez por JVM) |
| `capabilities` (6) | `Capability[]` | Capacidades que **esta conexão** atende |
| `shim_version` (7) | string | Versão do shim, ex.: `"0.1.0"` |
| `process_id` (8) | uint32 | PID do jogo (usado como alvo padrão da captura de tela/áudio) |
| `extra` (15) | map | Dados específicos do jogo (ex.: loader, mods relevantes) |

| `HelloAck` | Tipo | Significado |
| --- | --- | --- |
| `accepted` (1) | bool | `false` → conexão será fechada |
| `session_id` (2) | string | `"<game>-<n>"`, ex.: `minecraft-1` |
| `reason` (3) | string | Motivo da recusa (vazio se aceito) |
| `protocol_version` (4) | `ProtocolVersion` | Versão do bridge |
| `bridge_version` (5) | string | Ex.: `"0.1.0"` |
| `heartbeat_interval_ms` (6) | uint32 | `1000` |
| `link_timeout_ms` (7) | uint32 | `5000` |

### 4.4 Sessões e lados

- Sessão = par (`game`, `instance_id`). A primeira conexão cria a sessão; as seguintes com o
  mesmo par entram como novos **links** (lados) da mesma sessão.
- `SessionInfo.sides` lista os lados conectados; `SessionInfo.capabilities` é a união das
  capacidades dos links mais as do bridge (`input.*`, `media.*`).
- A sessão fecha quando o último link cai (`session.closed`). Se o jogo reconectar depois disso,
  nasce uma sessão nova (o `session_id` pode mudar): scripts devem usar `session` vazio ou reler
  `ListSessions` ao receber `session.opened`.
- O bridge escolhe o link de cada comando pelo adaptador do jogo (`GameAdapter::route`). Lado
  necessário ausente → `UNAVAILABLE`.
- As capacidades são recalculadas quando um link entra ou sai. Por isso, com um lado
  desconectado, as capacidades dele somem e o comando costuma ser recusado antes, com
  `UNIMPLEMENTED`; `UNAVAILABLE` aparece quando a capacidade ainda está declarada mas o link do
  lado escolhido não existe ou caiu no meio do caminho.

**Minecraft:** duas conexões com o mesmo `instance_id`.

| Lado | Quando conecta | Capacidades | Comandos roteados para ele |
| --- | --- | --- | --- |
| `SIDE_CLIENT` | Há um `LocalPlayer` num mundo | `player.movement`, `player.look`, `player.jump`, `player.use_item`, `player.attack`, `player.chat`, `player.inventory`, `player.equip`, `player.autopilot` (1.7) | `set_movement`, `look`, `jump`, `use_item`, `attack`, `chat`, `get_inventory`, `select_slot`, `swap_hands`; `player_task` com `walk`, `mine_block`, `place`, `eat`, `collect` (e `stop`) |
| `SIDE_SERVER` | Um `MinecraftServer` inicia (integrado ou dedicado) | `player.query`, `player.teleport`, `player.tasks` (1.7), `world.*`, `npc.*`, `companion.*`, `perception.*`, `events.*` | todos os demais; `player_task` com `path`, `craft`, `smelt`, `scan` (e `stop`) |

### 4.5 Comandos e correlação

| `Command` | Tipo | Significado |
| --- | --- | --- |
| `request_id` (1) | uint64 | Único por link; o resultado volta com o mesmo valor |
| `timeout_ms` (2) | int64 | Quanto o bridge espera (padrão **2000**; no `look`, mais o tempo da mira — ver abaixo). Expirado → `DEADLINE_EXCEEDED` no host |
| `op` (10–61) | oneof | A requisição do Control API correspondente |

| `CommandResult` | Tipo | Significado |
| --- | --- | --- |
| `request_id` (1) | uint64 | Mesmo do `Command` |
| `code` (2) | `ResultCode` | `OK` ou o erro (ver §9) |
| `message` (3) | string | Detalhe legível do erro (ou vazio) |
| `payload` (10–18) | oneof | Resposta, conforme a tabela abaixo |

Mapeamento RPC → `Command.op` → payload esperado no `CommandResult`:

| RPC (Control API) | `Command.op` (nº) | Payload do `CommandResult` | Resposta gRPC |
| --- | --- | --- | --- |
| Player.GetPlayers | `get_players` (10) | `players` | `GetPlayersResponse` |
| Player.SetMovement | `set_movement` (11) | `reply` | `CommandReply` |
| Player.Look | `look` (12) | `reply` | `CommandReply` |
| Player.Jump | `jump` (13) | `reply` | `CommandReply` |
| Player.Teleport | `teleport` (14) | `reply` | `CommandReply` |
| Player.UseItem | `use_item` (15) | `reply` | `CommandReply` |
| Player.Attack | `attack` (16) | `reply` | `CommandReply` |
| Player.Chat | `chat` (17) | `reply` | `CommandReply` |
| Player.GetInventory | `get_inventory` (18) | `inventory` | `InventoryState` |
| Player.SelectSlot | `select_slot` (19) | `reply` | `CommandReply` |
| Player.SwapHands | `swap_hands` (60) | `reply` | `CommandReply` |
| Player.Task | `player_task` (61) | `reply` | `CommandReply` |
| World.GetWorld | `get_world` (20) | `world` | `WorldState` |
| World.SetTime | `set_time` (21) | `reply` | `CommandReply` |
| World.SetWeather | `set_weather` (22) | `reply` | `CommandReply` |
| World.SetBlock | `set_block` (23) | `reply` | `CommandReply` |
| World.GetBlocks | `get_blocks` (27) | `blocks` (18) | `BlocksResponse` |
| World.GetObjects | `get_objects` (28) | `objects` (19) | `ObjectsResponse` |
| World.SpawnEntity | `spawn_entity` (24) | `entity` | `EntityState` |
| World.Despawn | `despawn` (25) | `reply` | `CommandReply` |
| Npc.ListNpcs | `list_npcs` (30) | `npcs` | `ListNpcsResponse` |
| Npc.GetNpc | `get_npc` (31) | `entity` | `EntityState` |
| Npc.MoveTo | `move_to` (32) | `reply` | `CommandReply` |
| Npc.Follow | `follow` (33) | `reply` | `CommandReply` |
| Npc.AttackTarget | `attack_target` (34) | `reply` | `CommandReply` |
| Npc.LookAt | `look_at` (35) | `reply` | `CommandReply` |
| Npc.PlayAnimation | `play_animation` (36) | `reply` | `CommandReply` |
| Npc.Say | `say` (37) | `reply` | `CommandReply` |
| Companion.SpawnCompanion | `spawn_companion` (40) | `entity` | `EntityState` |
| Companion.ListCompanions | `list_companions` (41) | `companions` | `ListCompanionsResponse` |
| Companion.ControlCompanion | `control_companion` (42) | `reply` | `CommandReply` |
| Companion.DespawnCompanion | `despawn_companion` (43) | `reply` | `CommandReply` |
| Companion.GetCompanionInventory | `get_companion_inventory` (44) | `inventory` | `InventoryState` |
| Perception.GetPerception | `get_perception` (50) | `perception` | `PerceptionReport` |
| Perception.SetPerceptionParams | `set_perception_params` (51) | `reply` | `CommandReply` |

`Session.*`, `Input.*`, `Media.*` e `Events.Subscribe` são atendidos pelo próprio bridge e não
viram `Command`. O `Ping` com sessão usa `LinkPing` (§4.7).

`swap_hands` usa o número 60 porque a faixa 10–19 do `Player` acabou (o 20 já é do `World`). Os três ops do
inventário são do protocolo 1.3. `get_companion_inventory` é do protocolo 1.4 e volta no mesmo payload `inventory`
(17) do inventário do jogador; `equip` e `mine` são ações novas do `control_companion` (1.4), não ops novos; o
`rename` (1.5) e as ações do 1.6 (`craft`, `place`, `explore`, `obtain`, `staircase`, `expression`) também são só
ações novas do `control_companion`. `player_task` (61) é do protocolo 1.7 (piloto automático do protagonista): um op
só, com a ação no `oneof action` do `PlayerTaskRequest`; o lado e a capacidade dependem da ação (§5.3 e
[CONTRACTS §20](CONTRACTS.md#20-piloto-automático-do-protagonista-protocolo-17)) e o `stop` vai a todos os links que
declaram `player.autopilot` ou `player.tasks` (vale a primeira resposta OK). `get_blocks` (27) e o payload `blocks` (18)
são do protocolo 1.8 (§13); `break_block` e `walk` (1.8) são só ações novas do `control_companion`.

Prazo do `look` (1.3, mira suave): o bridge espera `timeout_ms + duration_ms` quando `duration_ms` vem preenchido e
é > 0 (limitado a 5000 ms) e `timeout_ms + 250` quando vem ausente (o giro automático leva até 250 ms), porque o
shim só responde quando a mira termina.

Prazo do `player_task` (1.7): `path` ganha +8000 ms (busca no servidor); o `scan`, aposentado no 1.8, não chega ao jogo
(o bridge responde `UNIMPLEMENTED` antes) e não tem mais prazo extra; `smelt` ganha +8000 ms e mais
10 500 ms por item (`count` 0 = 1, no máximo 64), porque a resposta só vem quando a fornalha termina; as demais
ações usam o prazo padrão (as longas — `walk`, `mine_block`, `collect`, `eat` — respondem na hora e terminam por
evento).

Prazo do `get_blocks` (1.8): padrão + 2000 ms (a leitura de até 32 768 células no tick do jogo). Prazo do
`get_objects` (complemento do 1.9): padrão + 1000 ms.

Regras:

- O shim **nunca** aplica comandos fora do tick do jogo e **sempre** responde (mesmo com erro).
- Resultado com `request_id` desconhecido (ex.: chegou depois do timeout) é descartado pelo bridge.
- Se o link cai com comandos pendentes, eles terminam com `UNAVAILABLE`.

### 4.6 `TickSnapshot`

Enviado pelo shim **só quando há algo** (entidade alterada, mundo alterado ou evento). O primeiro
depois do `HelloAck` e o primeiro depois de um `ResyncRequest` são completos (`full = true`).

| Campo | Tipo | Significado |
| --- | --- | --- |
| `seq` (1) | uint64 | Sequência crescente por link (um buraco indica perda; o bridge pode pedir resync) |
| `game_time_ms` (2) | int64 | Tempo de jogo no tick (no Minecraft: ticks × 50) |
| `full` (3) | bool | `true` = estado completo; entidades ausentes não existem mais |
| `entities` (4) | `EntityState[]` | Entidades novas ou alteradas, **cada uma com o estado completo** |
| `removed` (5) | string[] | IDs que deixaram de existir ou saíram do alcance |
| `world` (6) | `WorldState` | Só quando o mundo mudou (ou em snapshot completo) |
| `events` (7) | `Event[]` | Eventos do tick, agrupados |
| `side` (8) | `Side` | Lado que gerou o snapshot |

O delta é por entidade: se qualquer campo de uma entidade mudou, ela vai inteira em `entities`.
`goals` só vai preenchido quando pedido ou quando mudou.

### 4.7 Heartbeat, timeouts e reconexão

| Item | Valor |
| --- | --- |
| Prazo para o `Hello` | 5 s após conectar |
| `LinkPing` do bridge | a cada `heartbeat_interval_ms` = 1000 ms |
| Queda por silêncio | sem **nenhuma** mensagem por `link_timeout_ms` = 5000 ms, o lado que espera derruba a conexão |
| Resposta ao `LinkPing` | na thread de rede, nunca espera o tick; `LinkPong` ecoa `nonce` e `sent_us` |
| Timeout de comando | `Command.timeout_ms`, padrão 2000 ms |
| Reconexão do shim | backoff 500 ms, 1 s, 2 s, 4 s, 5 s (máximo), indefinidamente |

`LinkPing { nonce, sent_us }` → `LinkPong { nonce, sent_us }` (mesmos valores). Quem enviou o
ping calcula o RTT com o próprio relógio.

### 4.8 Encerramento

`Goodbye { reason }` avisa que o lado vai fechar (ex.: mundo fechado, bridge com Ctrl+C). Depois
dele, nenhuma outra mensagem é processada. Sem `Goodbye` (queda de rede, processo morto), vale o
timeout de 5 s.

## 5. Control API (host ↔ bridge)

### 5.1 Regras gerais

- Toda requisição de jogo tem `session` (vazio = a única sessão).
- Sucesso → status gRPC `OK`. Falha → status gRPC de erro (tabela em §9). `CommandReply.code`
  só aparece como `OK` numa resposta de sucesso; os erros nunca chegam como `CommandReply`.
- Antes de rotear, o bridge confere a capacidade do RPC (§7). Ausente → `UNIMPLEMENTED`, sem
  chegar ao jogo.
- Respostas de comandos que alteram estado usam `CommandReply`:

| `CommandReply` | Tipo | Significado |
| --- | --- | --- |
| `code` (1) | `ResultCode` | `RESULT_CODE_OK` em respostas de sucesso |
| `message` (2) | string | Informação opcional |
| `data` (3) | map | Dados extras do resultado |
| `entity` (4) | `EntityState` | Entidade afetada/criada, quando fizer sentido |

### 5.2 Session

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `ListSessions` | `ListSessionsRequest {}` → `ListSessionsResponse { sessions[] }` | — | Sessões conectadas |
| `GetCapabilities` | `GetCapabilitiesRequest { session }` → `GetCapabilitiesResponse { session, capabilities[] }` | — | Capacidades da sessão (shim) + do bridge (`input.*`, `media.*`) |
| `Ping` | `PingRequest` → `PingResponse` | — | Sem `session`: mede host ↔ bridge. Com `session`: o bridge faz `LinkPing` até o shim e devolve o RTT bridge ↔ jogo |

| `SessionInfo` | Tipo | Significado |
| --- | --- | --- |
| `id` (1) | string | `"<game>-<n>"` |
| `game` (2) / `game_version` (3) | string | Do `Hello` |
| `sides` (4) | `Side[]` | Lados conectados |
| `capabilities` (5) | `Capability[]` | União dos links + bridge |
| `connected_at_ms` (6) | int64 | Unix epoch, ms |
| `protocol_version` (7) | `ProtocolVersion` | Do shim |
| `instance_id` (8) / `process_id` (9) | string / uint32 | Do `Hello` |
| `extra` (15) | map | Do `Hello` |

| `PingRequest` | Tipo | | `PingResponse` | Tipo |
| --- | --- | --- | --- | --- |
| `session` (1) | string | | `client_time_us` (1) | int64: eco do pedido |
| `client_time_us` (2) | int64 | | `bridge_time_us` (2) | int64: relógio do bridge ao responder |
| `payload` (3) | bytes | | `link_rtt_us` (3) | int64: RTT bridge ↔ shim (só com sessão) |
| | | | `session` (4) | string |
| | | | `payload` (5) | bytes: eco do pedido |

### 5.3 Player (protagonista)

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `GetPlayers` | `GetPlayersRequest { session }` → `GetPlayersResponse { players[] }` | `player.query` | Jogadores com posição, rotação, vida, tipo; o local tem a tag `"local"` |
| `SetMovement` | `SetMovementRequest` → `CommandReply` | `player.movement` | Define o movimento contínuo |
| `Look` | `LookRequest` → `CommandReply` | `player.look` | Gira a câmera; com mira suave (1.3), responde quando a mira chega |
| `Jump` | `JumpRequest` → `CommandReply` | `player.jump` | Um pulo |
| `Teleport` | `TeleportRequest` → `CommandReply` | `player.teleport` | Teleporta qualquer entidade |
| `UseItem` | `UseItemRequest` → `CommandReply` | `player.use_item` | Usa o item da mão |
| `Attack` | `AttackRequest` → `CommandReply` | `player.attack` | Ataca o alvo ou o que está na mira |
| `Chat` | `ChatRequest` → `CommandReply` | `player.chat` | Mensagem de chat; começando com `/` é comando do jogo |
| `GetInventory` | `GetInventoryRequest { session, player_id }` → `InventoryState` | `player.inventory` | Barra de atalhos, mãos, armadura, mochila e fome (1.3) |
| `SelectSlot` | `SelectSlotRequest { session, player_id, slot }` → `CommandReply` | `player.equip` | Seleciona um slot da barra; o item dele vai para a mão principal (1.3) |
| `SwapHands` | `SwapHandsRequest { session, player_id }` → `CommandReply` | `player.equip` | Troca os itens das duas mãos (no Minecraft, a tecla F) (1.3) |
| `Task` | `PlayerTaskRequest { session, action }` → `CommandReply` | por ação: `player.autopilot` ou `player.tasks` | Piloto automático do protagonista (1.7; ver abaixo) |

| `SetMovementRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `player_id` (2) | string | `player_id` vazio = jogador local |
| `forward` (3) | float | [-1, 1]: frente (+) / trás (−) |
| `strafe` (4) | float | [-1, 1]: lateral |
| `sprint` (5) / `sneak` (6) | bool | Correr / agachar |
| `duration_ms` (7) | int64 | `0` = mantém até o próximo comando. `forward = strafe = 0` com `sprint = sneak = false` solta o movimento |

| `LookRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `player_id` (2) | string | |
| `target` (oneof) | | Um de: |
| └ `rotation` (3) | `Rotation` | Orientação absoluta (convenção do jogo) |
| └ `delta` (4) | `Rotation` | Soma à orientação atual |
| └ `position` (5) | `Vec3` | Olhar para um ponto |
| └ `entity_id` (6) | string | Olhar para uma entidade (com mira suave, a mira acompanha o alvo durante o giro) |
| `duration_ms` (7) | `optional int64` | 1.3, mira suave. **Ausente** = automático pelo ângulo (Minecraft: 100 a 250 ms, acelera e freia); `0` = instantâneo; `> 0` = esse tempo (até 5000 ms). A resposta só chega quando a mira termina, com `data`: `yaw`, `pitch`, `duration_ms` e `replaced = true` se outro `look` a substituiu no meio. Jogo sem mira suave ignora o campo e gira na hora |

| `TeleportRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) | string | |
| `entity_id` (2) | string | Qualquer entidade (vazio = jogador principal) |
| `position` (3) | `Vec3` | Destino |
| `rotation` (4) / `keep_rotation` (5) | `Rotation` / bool | Nova orientação, ou manter a atual |
| `world` (6) | string | Mundo/dimensão de destino (vazio = o atual) |

| `UseItemRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `player_id` (2) | string | |
| `hand` (3) | string | `"main"` ou `"off"` |
| `hold_ms` (4) | int64 | `> 0`: segura o uso (arco, comer, escudo) por esse tempo |

| `AttackRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `player_id` (2) | string | |
| `target_id` (3) | string | Vazio = o que estiver na mira |

`JumpRequest { session, player_id }` · `ChatRequest { session, player_id, message }`.

Inventário (protocolo 1.3):

| `InventoryState` | Tipo | Significado |
| --- | --- | --- |
| `player` (1) | `EntityRef` | De quem é o inventário |
| `hotbar` (2) | `InventoryItem[]` | A barra de atalhos **inteira, na ordem** (Minecraft: 9, teclas 1 a 9); slot vazio = `id ""`, `count 0`, com `slot` preenchido |
| `selected_slot` (3) | int32 | Slot selecionado na barra (0-based) |
| `main_hand` (4) | `InventoryItem` | Item da mão principal (= o do slot selecionado, com `slot`) |
| `off_hand` (5) | `InventoryItem` | Mão secundária (`slot = -1`) |
| `armor` (6) | `InventoryItem[]` | Armadura vestida, só os slots ocupados (`slot = -1`) |
| `backpack` (7) | `InventoryItem[]` | O resto do inventário (sem a barra), só os slots ocupados (Minecraft: 9 a 35) |
| `food` (8) / `max_food` (9) / `saturation` (10) | double | Fome de 0 a `max_food` (Minecraft: 0..20). `max_food = 0` = o jogo não tem fome |
| `extra` (11) | map | Específico do jogo |

| `InventoryItem` | Tipo | Significado |
| --- | --- | --- |
| `slot` (1) | int32 | Índice do slot no inventário do jogo (Minecraft: 0-8 barra, 9-35 mochila; -1 = mão secundária/armadura) |
| `id` (2) / `name` (3) | string | ID no formato do jogo (`"minecraft:bow"`; vazio = slot vazio) e nome exibido |
| `count` (4) / `max_count` (5) | int32 | Quantidade e tamanho máximo da pilha |
| `kinds` (6) | string[] | Categorias genéricas (várias por item): `food`, `weapon`, `melee`, `sword`, `axe`, `ranged`, `bow`, `crossbow`, `ammo`, `arrow`, `shield`, `tool`, `block`, `potion`, `armor`, `throwable` |
| `durability` (7) / `max_durability` (8) | int32 | Durabilidade restante e máxima (0 e 0 = sem durabilidade) |
| `extra` (9) | map | Ex.: `nutrition` (int) e `saturation` (double) da comida; `charged` (bool) da besta |

Protocolo 1.4: `Companion.GetCompanionInventory` devolve o mesmo `InventoryState` para o companheiro — `player` = o
companheiro, `hotbar` vazio, `selected_slot` 0, `main_hand`/`off_hand`/`armor` com o que ele segura e veste,
`backpack` com o resto e `max_food` 0 (sem fome).

`SelectSlot`: `slot` fora de `0..(barra − 1)` → `INVALID_ARGUMENT`; OK com `data` `slot` e `item` (id do novo item na
mão). `SwapHands`: OK com `data` `main_hand` e `off_hand` (ids previstos depois da troca); espectador → `RESULT_CODE_ERROR` (falha).

Piloto automático (protocolo 1.7; contrato completo em
[CONTRACTS §20](CONTRACTS.md#20-piloto-automático-do-protagonista-protocolo-17)). O próprio jogador age sozinho: o lado
que **calcula** (`player.tasks`; no Minecraft, o servidor) acha caminhos a pé, fabrica e funde (protocolo 1.8: procurar
e caminho que cava ou constrói são do host, §13); o lado que
**dirige** (`player.autopilot`; no Minecraft, o cliente) anda, minera, coloca e come com teclas e mira, como um
jogador. `PlayerTaskRequest` não tem `player_id`: é sempre o jogador local da sessão.

| `PlayerTaskRequest.action` (nº) | Mensagem | Capacidade | Resposta |
| --- | --- | --- | --- |
| `path` (10) | `PlayerPath { target (Vec3), arrive_m, allow_build, allow_dig }` | `player.tasks` | Caminho **a pé** do jogo. Na hora: `data` `points` (lista de vec3, sem a posição atual), `reachable`, `length` e, sem caminho, `reason`. 1.8: `allow_build`/`allow_dig` **aposentados** (o jogo ignora; sem caminho a pé, `reachable = false`) — caminho que cava ou constrói é do host (§13) |
| `walk` (11) | `PlayerWalk { points[] (Vec3), arrive_m, sprint }` | `player.autopilot` | "Aceito" na hora (`accepted`); fim em `player.task_finished` |
| `mine_block` (12) | `PlayerMineBlock { position (Vec3), collect }` | `player.autopilot` | "Aceito"; fim em `player.task_finished` (`block`, `position`, `drop`, `collected`, `tool`) |
| `place` (13) | `PlayerPlace { position (Vec3), block, face }` | `player.autopilot` | Quando colocou: `data` `block`, `position`, `face`. `face`: `up`, `down`, `north`, `south`, `east`, `west` ou vazio (a melhor) |
| `eat` (14) | `PlayerEat { item }` (vazio = a melhor comida) | `player.autopilot` | "Aceito" (`item`); fim em `player.task_finished` (`item`, `food`, `nutrition`) |
| `collect` (15) | `PlayerCollect { radius_m }` | `player.autopilot` | "Aceito" (`found`); fim em `player.task_finished` (`items`, `collected`) |
| `craft` (16) | `CompanionCraft { item, count, station }` (a mesma do parceiro) | `player.tasks` | Sempre OK: `success`, `crafted` (`"id xN"`), `count`, `missing` (lista `"id xN"`), `reason`. Complemento do 1.9: `station` (tipo ou id de objeto; vazio = a mais perto que serve) → `station` na resposta, ou `reason = "no_station"` |
| `smelt` (17) | `PlayerSmelt { item, count }` | `player.tasks` | Quando a fornalha terminou; como o `craft`, mais `furnace` e `fuel_used` |
| `scan` (18) | `PlayerScan { target, max_distance_m, sites }` | — (**aposentada no 1.8**) | `UNIMPLEMENTED` ("ação aposentada no protocolo 1.8: use World.GetBlocks"). Procurar é do host: `World.GetBlocks` + `ModBridge.Voxels` (§13). Na 1.7 respondia `blocks`, `count` e `sites` |
| `stop` (19) | `PlayerStop {}` | qualquer uma das duas | Vai aos dois lados; `data` `stopped` (a ação longa parada, ou vazio) |
| `activate` (20) | `PlayerActivate { entity_id, position (Vec3) }` | `player.autopilot` | 1.9: ativa um objeto como o jogador (Minecraft: mira e clique direito; Skyrim: como apertar E). `entity_id` **ou** `position`; os dois vazios = o que está na mira. Não anda. "Aceito" (`accepted`); fim em `player.task_finished` com `target`, `kind`, `state`, `items` (complemento: o que obteve, lista `"id xN"`; minerar um `ore_vein` sem picareta → `missing_tool`) (falha `not_found`, `too_far`, `locked`, `interrupted`, `timeout`). Posição não finita → `INVALID_ARGUMENT` |

As ações longas (`walk`, `mine_block`, `collect`, `eat`, `activate`) informam o andamento em `player.task_progress` e terminam com
`player.task_finished` (`action`, `success`, `reason`); uma nova ação longa termina a anterior com
`reason = "interrupted"`. Erros que dá para ver na hora (sem ação, ponto não finito, sem bloco na posição, sem o item)
voltam como código de erro (`INVALID_ARGUMENT`, `NOT_FOUND`...).

### 5.4 World (ambiente)

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `GetWorld` | `GetWorldRequest { session, world }` → `WorldState` | `world.query` | Estado do mundo (vazio = o principal) |
| `SetTime` | `SetTimeRequest { session, time_of_day_ms, world }` → `CommandReply` | `world.time` | Hora do dia em ms, de 0 a `day_length_ms` |
| `SetWeather` | `SetWeatherRequest { session, weather, duration_ms, world }` → `CommandReply` | `world.weather` | `"clear"`, `"rain"`, `"thunder"`; `duration_ms = 0` = padrão do jogo |
| `SetBlock` | `SetBlockRequest { session, position, block, world, extra }` → `CommandReply` | `world.block` | `block` no formato do jogo (ex.: `"minecraft:stone"`); propriedades em `extra` |
| `GetBlocks` | `GetBlocksRequest { session, world, min, max, include_info }` → `BlocksResponse` | `world.blocks` | 1.8: os blocos de uma região, até 32 768 células por pedido (paleta + índices; com `include_info`, as propriedades de cada tipo). O "olho" do host — §13 |
| `GetObjects` | `GetObjectsRequest { session, center, radius_m, kinds, world, limit }` → `ObjectsResponse { world, objects, truncated }` | `world.objects` | Complemento do 1.9: portas, contêineres, corpos, veios (`ore_vein`), estações (`extra.station`), luzes, alavancas, botões, camas e itens no chão por perto (`WorldObject { id, kind, name, position, state, locked, lock_level, base, distance_m, extra }`). `center` vazio = o jogador; `radius_m` 0 = 16, máximo 64; `limit` 0 = 64, máximo 256 (fora → `INVALID_ARGUMENT`); o bridge ordena do mais perto e corta (`truncated`). O `id` vale no `interact`/`activate` — CONTRACTS §22.9 |
| `SpawnEntity` | `SpawnEntityRequest { session, type, position, rotation, name, world, extra }` → `EntityState` | `world.spawn` | Cria uma entidade e devolve o estado dela |
| `Despawn` | `DespawnRequest { session, entity_id }` → `CommandReply` | `world.despawn` | Remove uma entidade |

### 5.5 Npc

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `ListNpcs` | `ListNpcsRequest` → `ListNpcsResponse { npcs[] }` | `npc.query` | NPCs (sem jogadores e sem companheiros) |
| `GetNpc` | `GetNpcRequest { session, npc_id }` → `EntityState` | `npc.query` | Um NPC, com goals se o jogo tiver `npc.goals` |
| `MoveTo` | `MoveToRequest` → `CommandReply` | `npc.move_to` | Navegação do próprio NPC até um ponto |
| `Follow` | `FollowRequest` → `CommandReply` | `npc.follow` | Seguir uma entidade (ou parar) |
| `AttackTarget` | `AttackTargetRequest { session, npc_id, target_id }` → `CommandReply` | `npc.attack` | Define o alvo; `target_id` vazio limpa |
| `LookAt` | `LookAtRequest` → `CommandReply` | `npc.look_at` | Olhar para ponto ou entidade |
| `PlayAnimation` | `PlayAnimationRequest` → `CommandReply` | `npc.animation` | Toca uma animação (nome do jogo) |
| `Say` | `SayRequest` → `CommandReply` | `npc.say` | Fala do NPC para quem está no raio |

| `ListNpcsRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) | string | |
| `near` (2) / `radius_m` (3) | `Vec3` / double | Filtro por proximidade; `radius_m = 0` ignora |
| `type` (4) | string | Filtro por tipo (vazio = todos) |
| `limit` (5) | uint32 | Máximo de resultados (0 = sem limite) |
| `include_goals` (6) | bool | Preenche `EntityState.goals` |

| `MoveToRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `npc_id` (2) | string | |
| `position` (3) | `Vec3` | Destino |
| `speed` (4) | double | Multiplicador da velocidade normal do NPC (1.0 = normal; 0, não informado, também = normal) |
| `stop_distance_m` (5) | double | Distância do destino em que considera chegado |

| `FollowRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `npc_id` (2) / `target_id` (3) | string | Quem segue quem |
| `min_distance_m` (4) / `max_distance_m` (5) | double | Faixa de distância mantida |
| `speed` (6) | double | Multiplicador de velocidade |
| `stop` (7) | bool | `true` = parar de seguir |

| `LookAtRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `npc_id` (2) | string | |
| `target` (oneof) | | `position` (3, `Vec3`) ou `entity_id` (4, string) |

| `PlayAnimationRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `npc_id` (2) | string | |
| `animation` (3) | string | Nome livre do jogo |
| `loop` (4) | bool | Repetir |
| `duration_ms` (5) | int64 | Duração (0 = a da própria animação) |

| `SayRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) / `npc_id` (2) | string | |
| `text` (3) | string | Fala |
| `radius_m` (4) | double | Raio de quem recebe (0 = padrão do jogo) |

### 5.6 Companion ("player 2")

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `SpawnCompanion` | `SpawnCompanionRequest` → `EntityState` | `companion.spawn` | Cria o companheiro (no Minecraft, `modbridge:companion`) |
| `ListCompanions` | `ListCompanionsRequest { session }` → `ListCompanionsResponse { companions[] }` | `companion.spawn` | Companheiros vivos (tag `"companion"`) |
| `ControlCompanion` | `ControlCompanionRequest` → `CommandReply` | `companion.control` (ação `equip`: `companion.inventory`; `rename`: `companion.control`; 1.6: `craft`/`place`: `companion.craft`; `expression`: `companion.control`; 1.8: `break_block`: `companion.dig`; `walk`: `companion.control`; `mine`, `explore`, `obtain` e `staircase`: **aposentadas**, sempre `UNIMPLEMENTED`; 1.9: `wait`: `companion.control`; `interact`: `companion.interact`; `use_ability`: `companion.abilities`; `appearance`: `companion.appearance`) | Uma ação; o fim de ações longas gera `companion.action_finished` (e o andamento, `companion.task_progress`, 1.6). Companheiro desligado (1.6) ou nas mãos do jogo (regra de controle, 1.9) → `UNAVAILABLE` |
| `DespawnCompanion` | `DespawnCompanionRequest { session, companion_id }` → `CommandReply` | `companion.spawn` | Remove o companheiro |
| `GetCompanionInventory` | `GetCompanionInventoryRequest { session, companion_id }` → `InventoryState` | `companion.inventory` | O que o companheiro carrega, no formato do inventário do jogador: `main_hand`, `off_hand`, `armor`, `backpack`; `hotbar` vazio e `max_food` 0 (1.4) |

| `SpawnCompanionRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) | string | |
| `position` (2) | `Vec3` | Vazio = ao lado do dono |
| `name` (3) | string | Nome exibido |
| `owner_id` (4) | string | Dono (vazio = jogador principal) |
| `variant` (5) | string | Variante visual (definida pelo jogo) |
| `extra` (15) | map | Específico do jogo |

`ControlCompanionRequest { session, companion_id, action }`, com `action` sendo um de:

| Ação (`oneof action`) | Campos | Semântica |
| --- | --- | --- |
| `move_to` (3) | `position`, `speed` | Andar até um ponto |
| `follow` (4) | `target_id` (vazio = dono), `min_distance_m`, `max_distance_m`, `speed` | Seguir |
| `attack` (5) | `target_id` | Atacar |
| `pick_up` (6) | `item`, `entity_id`, `radius_m` | Pegar um item do chão: o `entity_id` dado ou o mais próximo do tipo `item` no raio (`item` vazio = qualquer tipo) |
| `give` (7) | `target_id` (vazio = dono), `item` (vazio = o último item coletado que ele ainda carrega, senão o da mão — 1.4; antes, o da mão), `count` (0 = pilha inteira), `drop` (1.8, desde a v0.3.9: solta no pé do alvo em vez de pôr no inventário; shim v0.3.8 ignora) | Entregar item |
| `say` (8) | `text`, `radius_m` | Falar |
| `stop` (9) | — | Parar a ação atual |
| `look_at` (10) | `position` ou `entity_id` | Olhar |
| `play_animation` (11) | `animation`, `loop`, `duration_ms` | Animação |
| `equip` (12) | `item` (vazio = escolhe sozinho), `slot` (`"auto"` padrão, `"main"`, `"off"`, `"head"`, `"chest"`, `"legs"`, `"feet"`) | Equipa um item que ele carrega; o que estava no slot vai para a mochila. Resposta OK com `data.slot` e `data.item`; item que ele não tem → `NOT_FOUND`; slot que não aceita o item → `INVALID_ARGUMENT`. Capacidade `companion.inventory` (1.4) |
| `mine` (13) | `target`, `count`, `radius_m` | **Aposentada no 1.8**: `UNIMPLEMENTED` ("ação aposentada no protocolo 1.8: use break_block"). Na 1.4 (capacidade `companion.mine`) minerava blocos à vista num raio; hoje quem escolhe os blocos é o host (`break_block` + `ModBridge.Voxels`, §13) |
| `rename` (14) | `name` (vazio = sem nome visível) | Troca o nome exibido em cima dele, na hora, sem interromper a ação em andamento; o `EntityState.name` (resposta, `ListCompanions`, snapshots) passa a mostrar o novo. O nome vai aparado; mais de 32 caracteres → `INVALID_ARGUMENT`. Resposta OK com `data.name` (o nome aplicado); não gera `companion.action_finished`. Capacidade `companion.control` (1.5) |
| `craft` (15) | `item` (id do item), `count` (quantos; 0 = 1), `station` (complemento do 1.9: tipo, ex. `forge`, ou id de objeto; vazio = a mais perto que serve; não serve → falha `no_station`) | Fabrica pela receita do jogo com o que carrega. Receita 3x3 → usa uma mesa de trabalho a até 4 blocos; sem mesa por perto, coloca uma que carregue e a recolhe no fim. A resposta confirma o início; o fim vem em `companion.action_finished` com `action = "craft"` (`crafted`; na falha `missing_materials` + `missing`). Capacidade `companion.craft` (1.6) |
| `place` (16) | `block` (id), `position` (vazio = à frente dele, no chão), `pick_up_after`, `face` (4; 1.8: a face do bloco de **apoio** onde encostar — `up`, `down`, `north`, `south`, `east`, `west`; vazio = a melhor) | Coloca um bloco que carrega (e o recolhe depois, se pedido). Face desconhecida → `INVALID_ARGUMENT`; sem apoio naquela face → falha `no_support`. Capacidade `companion.craft` (1.6) |
| `explore` (17) | `target`, `max_distance_m` | **Aposentada no 1.8**: `UNIMPLEMENTED` ("ação aposentada no protocolo 1.8: decisão do host: get_blocks + break_block + place + walk"). Na 1.6 (`companion.explore`) procurava ravina/caverna/paredão e ia até lá; hoje é `VoxelWorker.ExploreAsync` no host (§13) |
| `obtain` (18) | `target`, `count`, `max_distance_m`, `collect_extras` | **Aposentada no 1.8** (mesma resposta do `explore`). Na 1.6 era a ação completa "obter ferro"; hoje é `VoxelWorker.ObtainAsync` no host (§13) |
| `staircase` (19) | `depth` | **Aposentada no 1.8** (mesma resposta do `explore`). Na 1.6 cavava uma escada 1x2; hoje é `VoxelWorker.StaircaseAsync` no host (§13) |
| `expression` (20) | `face` (vazio = não muda; `auto` = automático; `neutral`, `happy`, `angry`, `resting`, `thinking`, `focused`, `surprised`, `hurt`, `sad`, `love`, `talking`), `duration_ms` (0 = sem prazo), `antenna` (vazio = não muda; `on`, `off`, `blink`), `skin` (4; vazio = não muda; `default` = padrão; `azul`, `vermelho`, `verde`, `amarelo`, `roxo`, `laranja`, `rosa`, `grafite`; outro nome → `INVALID_ARGUMENT`) | Expressão da viseira, estado da antena e cor do corpo, sincronizados para todos. A cor fica salva no mundo e aparece em `EntityState.extra.skin` (`""` = padrão). `skin` é campo novo e opcional: o protocolo continua 1.6 (um jogo antigo ignora o campo). Não gera `companion.action_finished`. Capacidade `companion.control` (1.6) |
| `break_block` (21) | `position` (o bloco; o jogo arredonda para baixo), `collect`, `any_tool` (3: sem a ferramenta certa, quebra assim mesmo, sem drop), `allow_building` (4: pode abrir construção; nunca baú, cama, porta ou zona protegida) | 1.8: quebra **um** bloco como um jogador (ferramenta que carrega, tempo de quebra, durabilidade, drop). **Não anda**: fora do alcance das mãos → falha `too_far`. Ar na posição → `NOT_FOUND` na hora. Responde na hora (`accepted`); fim `action = "break_block"` (§13). Capacidade `companion.dig` |
| `walk` (22) | `points` (Vec3[], ao menos um), `arrive_m` (0 = padrão do jogo, ~0,5 m), `speed` (0 = 1) | 1.8: anda pelos pontos, em ordem, **sem procurar caminho** (passo, pulo de 1 bloco, nado; desce até 3). Responde na hora; andamento `companion.task_progress` (`step = "ponto"`); fim `action = "walk"` (§13). Capacidade `companion.control` |
| `wait` (23) | `sandbox`, `radius_m` (0 = padrão do jogo: Minecraft 6 m, Skyrim ~7 m), `position` (vazio = onde está) | 1.9: espera parada (ou em `position`); com `sandbox`, passeia/usa móveis no raio. Resposta imediata com `data.mode` (`"stay"` ou `"sandbox"`); vale até outra ordem. Raio negativo/não finito ou posição não finita → `INVALID_ARGUMENT` (no bridge). Capacidade `companion.control` |
| `interact` (24) | `entity_id` **ou** `position` (os dois vazios = o mais perto à frente dela) | 1.9: anda até e ativa como o jogador (porta, alçapão, portão, alavanca, botão, baú; Skyrim: porta, alavanca, baú, corpo). Responde na hora (`accepted`); fim `action = "interact"` com `target`, `kind` (`door`, `trapdoor`, `gate`, `lever`, `button`, `container`, `corpse`, `npc`, `other`), `state` (`open`/`closed`/`on`/`off`) e `items` (complemento: o que obteve ao saquear/minerar, lista `"id xN"`); falha `not_found`, `too_far`, `unreachable`, `locked` (com `lock_level`), `missing_tool` (veio sem picareta, `needed`), `inventory_full`, `interrupted`, `timeout`. O `id` de `World.GetObjects` serve como `entity_id`. Capacidade `companion.interact` |
| `use_ability` (25) | `ability` (obrigatório; um de `params.list` da capacidade), `target_id` **ou** `position` (vazios = ela mesma ou o alvo de combate) | 1.9: feitiço, grito ou poção do conjunto dela. Sem `ability` → `INVALID_ARGUMENT` (no bridge). Responde na hora; fim `action = "use_ability"` com `ability`, `target`; falha `unknown_ability`, `no_magicka`, `cooldown`, `no_target`, `interrupted`. Complemento: `unlock` (alvo trancado; falhas `not_locked`, `too_far`, `too_hard`, `no_lockpick`) e `light_torch` (sem alvo = a tocha na mão; ou uma luz; `state = "lit"`). Capacidade `companion.abilities` |
| `appearance` (26) | `avatar` (vazio = o padrão; um de `params.avatars` da capacidade) | 1.9: troca a aparência (Minecraft: preset de cores do corpo; Skyrim: avatar do `ModBridge.esp`). Resposta imediata com `data.avatar`; o estado mostra `extra.avatar`. Nome fora da lista → `INVALID_ARGUMENT` com a mensagem começando por `unknown_avatar` (o jogo confere). Capacidade `companion.appearance` |
| `voice` (27) | `utterance`, `seq`, `data` (IMA ADPCM mono), `sample_rate`, `end`, `cancel`, `volume`, `range_m`, `skip_owner`, `skip_others` | 1.10: um pedaço do som de uma fala, tocado na posição dela. Resposta imediata com `data.owner` e `data.listeners`. Pedaço inválido → `INVALID_ARGUMENT` (no bridge e no jogo). Capacidade `companion.voice` |

A interação do jogador com o companheiro (clique direito no Minecraft) chega como evento
`companion.interact`, tratado pelo script. Protocolo 1.4: itens dados ao companheiro (no Minecraft, agachado +
clique direito com o item na mão, ou jogando o item perto dele) chegam como `companion.item_received`; ele equipa
sozinho o que for melhor (arma, armadura, escudo) e guarda o resto na mochila. Protocolo 1.6: minérios e lingotes
dados a ele ferido o curam na hora (`companion.healed`); com a vida em 0 ele **desliga** em vez de morrer
(`companion.shutdown`; `EntityState.extra.powered = false`, `pose = "shutdown"`; ações → `UNAVAILABLE`) e religa
com minérios ou recarga lenta (`companion.rebooted`) — [CONTRACTS §19](CONTRACTS.md#19-parceiro-autônomo-e-aparência-protocolo-16).
Protocolo 1.8: o `follow` usa só a navegação do jogo (não cava nem constrói caminho); preso ou sem caminho a pé, quem
decide é o host (`VoxelWorker.ComeToAsync`, §13).

**Regra de controle** (protocolo 1.9, [CONTRACTS §22.5](CONTRACTS.md#225-regra-de-controle)): o jogo sempre pode
retomar a companheira (cena, diálogo, carregamento de célula, queda). Aí o shim emite `companion.control_released`
(`cause`: `dialogue`, `scene`, `load`, `downed`, `game`) e responde **toda** ordem a ela com `UNAVAILABLE`, mensagem
`"o jogo está controlando a companheira (<cause>)"`; o estado (`ListCompanions`) mostra `extra.control = "game"` e
`extra.control_cause`. Quando o jogo solta, sai `companion.control_restored` e `extra.control` volta a `"host"`; a ordem
anterior **não** volta sozinha (o host decide). Como o status gRPC de erro só leva código e mensagem, a causa vai no texto
da mensagem (o `data.cause` do `CommandResult` fica no Game Link).

### 5.7 Perception

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `GetPerception` | `GetPerceptionRequest { session, observer_id }` → `PerceptionReport` | `perception.vision` **ou** `perception.hearing` | O que o observador vê e ouve agora |
| `SetPerceptionParams` | `SetPerceptionParamsRequest { session, observer_id, params }` → `CommandReply` | `perception.vision` | Ajusta FOV, alcances, oclusão; `observer_id` vazio = padrão de todos |

| `PerceptionParams` | Tipo | Significado |
| --- | --- | --- |
| `fov_deg` (1) | float | Campo de visão total, em graus (ex.: 120) |
| `vision_range_m` (2) | double | Alcance da visão |
| `hearing_range_m` (3) | double | Alcance da audição |
| `occlusion` (4) | bool | Considerar geometria (linha de visada / som abafado) |
| `hearing_threshold` (5) | float | Volume percebido mínimo (0..1) para contar como ouvido |

| `PerceptionReport` | Tipo | Significado |
| --- | --- | --- |
| `observer` (1) | `EntityRef` | Quem percebe |
| `seen` (2) | `SeenEntity[]` | Entidades vistas |
| `heard` (3) | `HeardSound[]` | Sons ouvidos recentemente |
| `params` (4) | `PerceptionParams` | Parâmetros em vigor |
| `timestamp_ms` (5) | int64 | Unix epoch |

| `SeenEntity` | Tipo | Significado |
| --- | --- | --- |
| `entity` (1) | `EntityRef` | |
| `distance` (2) | double | Metros |
| `angle_deg` (3) | float | Ângulo entre a direção do olhar e a entidade |
| `line_of_sight` (4) | bool | Linha de visada livre |
| `position` (5) / `type` (6) | `Vec3` / string | |

| `HeardSound` | Tipo | Significado |
| --- | --- | --- |
| `sound` (1) | string | ID do som no jogo |
| `position` (2) / `distance` (3) | `Vec3` / double | Origem e distância até o observador |
| `volume` (4) | float | Volume percebido (0..1), já com atenuação e oclusão |
| `source_volume` (5) | float | Volume emitido |
| `source` (6) | `EntityRef` | Emissor (se houver) |
| `timestamp_ms` (7) | int64 | Quando tocou |
| `occluded` (8) | bool | Abafado por geometria |
| `category` (9) | string | `"hostile"`, `"neutral"`, `"player"`, `"ambient"`, `"block"`, `"music"`, `"voice"`... |

### 5.8 Input (universal, fora do jogo)

Atendido pelo `mb-media` no bridge; não depende de shim nem de sessão. Atua na janela em foco
(ou na janela de `focus_window`).

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `SendKeys` | `SendKeysRequest` → `CommandReply` | `input.keyboard` | Teclas e texto via SendInput |
| `SendMouse` | `SendMouseRequest` → `CommandReply` | `input.mouse` | Movimento, botões e roda via SendInput |
| `SendGamepad` | `SendGamepadRequest` → `CommandReply` | `input.gamepad` | Estado de um controle Xbox 360 virtual (ViGEmBus) |
| `GetInputStatus` | `GetInputStatusRequest {}` → `InputStatus` | — | O que está disponível e por quê |

| `SendKeysRequest` | Tipo | Significado |
| --- | --- | --- |
| `actions` (1) | `KeyAction[]` | `{ key, type, hold_ms }`. `key`: `"W"`, `"SPACE"`, `"LSHIFT"`, `"ESCAPE"`, `"F3"`, `"ENTER"`... `type`: `TAP` (padrão), `PRESS`, `RELEASE`. `hold_ms` do TAP: 0 = ~30 ms |
| `text` (2) | string | Texto Unicode digitado depois das ações |
| `interval_ms` (3) | int64 | Intervalo entre ações |
| `focus_window` (4) | string | Foca a janela cujo título contém esse texto antes |

| `SendMouseRequest` | Tipo | Significado |
| --- | --- | --- |
| `actions` (1) | `MouseAction[]` | `{ type, x, y, button, wheel, hold_ms }`. `type`: `MOVE_RELATIVE` (pixels), `MOVE_ABSOLUTE` (coordenadas de tela), `BUTTON_TAP`, `BUTTON_PRESS`, `BUTTON_RELEASE`, `WHEEL` (cliques, + = para cima). `button`: `"left"`, `"right"`, `"middle"`, `"x1"`, `"x2"` |
| `interval_ms` (2) | int64 | Intervalo entre ações |
| `focus_window` (3) | string | Como em `SendKeys` |

| `SendGamepadRequest` | Tipo | Significado |
| --- | --- | --- |
| `pad_index` (1) | uint32 | Qual controle virtual |
| `state` (2) | `GamepadState` | `buttons[]` (`"A"`, `"B"`, `"X"`, `"Y"`, `"LB"`, `"RB"`, `"BACK"`, `"START"`, `"GUIDE"`, `"LS"`, `"RS"`, `"DPAD_UP"`, `"DPAD_DOWN"`, `"DPAD_LEFT"`, `"DPAD_RIGHT"`); analógicos `left_x`, `left_y`, `right_x`, `right_y` em [-1, 1] (y + = para cima); gatilhos `left_trigger`, `right_trigger` em [0, 1] |
| `hold_ms` (3) | int64 | `> 0`: mantém o estado por esse tempo |
| `release_after` (4) | bool | Depois de `hold_ms`, volta ao neutro |

`InputStatus { keyboard, mouse, gamepad, gamepad_reason, gamepad_driver_version }`:
`gamepad_reason` explica por que o controle virtual está indisponível (driver ausente, usuário
recusou, instalação falhou).

### 5.9 Media (captura para memória compartilhada; universal)

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `StartScreenCapture` | `StartScreenCaptureRequest` → `MediaStatus` | `media.screen` | Liga a captura de tela para `Local\ModBridge.Frames` |
| `StopScreenCapture` | `StopScreenCaptureRequest {}` → `MediaStatus` | `media.screen` | Desliga |
| `CaptureFrame` | `CaptureFrameRequest { timeout_ms }` → `CaptureFrameResponse { seq, width, height, timestamp_us }` | `media.screen` | Pede um quadro (modo `on_demand`) e devolve o `seq` publicado |
| `StartAudioCapture` | `StartAudioCaptureRequest` → `MediaStatus` | `media.audio` | Liga o loopback para `Local\ModBridge.Audio` |
| `StopAudioCapture` | `StopAudioCaptureRequest {}` → `MediaStatus` | `media.audio` | Desliga |
| `GetMediaStatus` | `GetMediaStatusRequest {}` → `MediaStatus` | — | Estado atual |

| `StartScreenCaptureRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) | string | Alvo, por prioridade: janela do processo da sessão (`SessionInfo.process_id`)... |
| `process_id` (2) | uint32 | ...depois este PID... |
| `window_title` (3) | string | ...depois janela cujo título contém o texto... |
| `monitor_index` (4) | uint32 | ...e por fim um monitor |
| `max_width` (5) / `max_height` (6) | uint32 | Resolução máxima, mantendo a proporção (0 = 1280×720) |
| `fps` (7) | uint32 | Taxa máxima de quadros escritos (0 = 30) |
| `on_demand` (8) | bool | Só grava quadro quando pedido via `CaptureFrame` |

| `StartAudioCaptureRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) | string | Usa o processo da sessão |
| `process_id` (2) / `process_only` (3) | uint32 / bool | `process_only = true` com PID > 0: só o áudio desse processo (process loopback); senão, o áudio do sistema |

`MediaStatus`: `screen_active`, `screen_target`, `width`, `height`, `fps`, `frames_written`,
`frames_mapping` (`"Local\\ModBridge.Frames"`), `audio_active`, `sample_rate`, `channels`,
`audio_bytes_written`, `audio_mapping` (`"Local\\ModBridge.Audio"`), `audio_format`
(`"f32le"` ou `"s16le"`).

Com `--no-media`, Input e Media respondem `UNAVAILABLE`.

### 5.10 Events

| RPC | Requisição → Resposta | Capacidade | Semântica |
| --- | --- | --- | --- |
| `Subscribe` | `SubscribeRequest` → `stream Event` | — | Stream de eventos filtrado; dura até o host cancelar |

| `SubscribeRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) | string | Vazio = todas as sessões |
| `types` (2) | string[] | Tipos exatos ou prefixo com curinga (`"entity.*"`). Vazio = todos |
| `entity_ids` (3) | string[] | Só eventos cujo `source` ou `target` seja uma dessas entidades. Vazio = todas |
| `include_entity_updates` (4) | bool | Inclui um `entity.updated` por entidade alterada a cada snapshot |

Um assinante lento perde eventos antigos em vez de atrasar o bridge.

## 6. Tipos comuns

| Mensagem | Campos |
| --- | --- |
| `Vec3` | `x`, `y`, `z` (double, metros) |
| `Rotation` | `yaw`, `pitch`, `roll` (float, graus, convenção do jogo) |
| `EntityRef` | `game`, `session`, `id` |
| `Value` | `oneof kind`: `bool_value`, `int_value` (int64), `double_value`, `string_value`, `bytes_value`, `vec3_value`, `list_value` (`ValueList { values[] }`), `map_value` (`ValueMap { fields }`) |
| `Capability` | `name`, `version` (uint32), `params` (map) |
| `Side` | `SIDE_UNSPECIFIED`, `SIDE_CLIENT`, `SIDE_SERVER`, `SIDE_BOTH` |
| `ResultCode` | `OK`, `ERROR`, `NOT_FOUND`, `UNSUPPORTED`, `INVALID_ARGUMENT`, `TIMEOUT`, `UNAVAILABLE` (prefixo `RESULT_CODE_`) |
| `AiGoal` | `name`, `priority` (int32), `running` (bool), `extra` |

| `EntityState` | Tipo | Significado |
| --- | --- | --- |
| `ref` (1) | `EntityRef` | |
| `type` (2) | string | Tipo no formato do jogo (`"minecraft:zombie"`, `"modbridge:companion"`) |
| `name` (3) | string | Nome exibido |
| `position` (4) / `rotation` (5) / `velocity` (6) | `Vec3` / `Rotation` / `Vec3` | m, graus, m/s |
| `health` (7) / `max_health` (8) | double | Vida na escala do jogo |
| `alive` (9) | bool | |
| `tags` (10) | string[] | `"player"`, `"local"`, `"npc"`, `"companion"`, `"hostile"`, `"passive"` |
| `pose` (11) | string | `"standing"`, `"crouching"`, `"swimming"`, `"sleeping"`, `"flying"`, `"dying"`... |
| `animation` (12) | string | Animação atual (nome do jogo), vazio se nenhuma |
| `target` (13) | `EntityRef` | Alvo atual (vazio = nenhum) |
| `goals` (14) | `AiGoal[]` | Só quando pedido ou quando mudou (`npc.goals`) |
| `world` (15) | string | Mundo/nível/área |
| `extra` (16) | map | Específico do jogo |

| `WorldState` | Tipo | Significado |
| --- | --- | --- |
| `world` (1) | string | Mundo descrito |
| `time_of_day_ms` (2) / `day_length_ms` (3) | int64 | Hora no dia, de 0 a `day_length_ms` (Minecraft: dia de 1 200 000 ms = 20 min) |
| `game_time_ms` (4) | int64 | Tempo total de jogo desde a criação do mundo |
| `weather` (5) | string | `"clear"`, `"rain"`, `"thunder"` (variações em `extra`) |
| `spawn` (6) | `Vec3` | Ponto de spawn |
| `worlds` (7) | string[] | Mundos disponíveis |
| `save_id` (8) | string | Protocolo 1.3: identidade **estável** do save/mundo (a mesma entre reinícios do jogo e em todas as dimensões/áreas); chave dos dados "por mundo" do host (memória de personagem). De preferência só `[A-Za-z0-9._-]`; quem usa como nome de pasta saneia de novo. Vazio = o jogo não sabe. Minecraft: `<pasta do save>-<semente em base 36>`; mock: `mock-world` ([CONTRACTS §16.6](CONTRACTS.md#166-identidade-do-mundo-worldstatesave_id-e-save_name)) |
| `save_name` (9) | string | Protocolo 1.3: nome do save/mundo para exibir (livre, pode repetir). Vazio = o jogo não sabe. Minecraft: o nome do mundo; mock: `Mundo do mock` |
| `extra` (15) | map | Específico do jogo |

| `Event` | Tipo | Significado |
| --- | --- | --- |
| `type` (1) | string | Tipo (§8) |
| `session` (2) | string | Sessão de origem |
| `timestamp_ms` (3) | int64 | Unix epoch, ms |
| `source` (4) / `target` (5) | `EntityRef` | Conforme o tipo |
| `data` (6) | map | Conforme o tipo |
| `payload` (oneof) | | `entity` (10, `EntityState`) ou `perception` (11, `PerceptionReport`) |

## 7. Capacidades

Nomes fixos, versão 1. O shim declara as suas no `Hello`; o bridge soma `input.*` e `media.*`.
Comando de capacidade não declarada → `UNIMPLEMENTED`.

| Capacidade | Quem declara | Libera |
| --- | --- | --- |
| `player.query` | shim | `Player.GetPlayers` |
| `player.movement` | shim | `Player.SetMovement` |
| `player.look` | shim | `Player.Look` (params: `convention`) |
| `player.jump` | shim | `Player.Jump` |
| `player.teleport` | shim | `Player.Teleport` |
| `player.use_item` | shim | `Player.UseItem` |
| `player.attack` | shim | `Player.Attack` |
| `player.chat` | shim | `Player.Chat` |
| `player.inventory` | shim | `Player.GetInventory` (1.3) |
| `player.equip` | shim | `Player.SelectSlot`, `Player.SwapHands` (1.3) |
| `player.autopilot` | shim | `Player.Task` com `walk`, `mine_block`, `place`, `eat`, `collect`, `activate` (1.9) e `stop`; eventos `player.task_progress` e `player.task_finished` (1.7; no Minecraft, lado cliente) |
| `player.tasks` | shim | `Player.Task` com `path`, `craft`, `smelt` e `stop` (1.7; no Minecraft, lado servidor, ou o cliente por relé). O `scan` foi aposentado no 1.8 |
| `world.query` | shim | `World.GetWorld` |
| `world.time` | shim | `World.SetTime` |
| `world.weather` | shim | `World.SetWeather` |
| `world.block` | shim | `World.SetBlock` |
| `world.blocks` | shim | `World.GetBlocks` (1.8; params no Minecraft: `max_cells = 32768`, `info`) |
| `world.objects` | shim | `World.GetObjects` (complemento do 1.9; params: `max_radius_m`, `default_radius_m`, `max_limit`, `kinds`, `stations`) |
| `world.spawn` | shim | `World.SpawnEntity` |
| `world.despawn` | shim | `World.Despawn` |
| `npc.query` | shim | `Npc.ListNpcs`, `Npc.GetNpc` |
| `npc.goals` | shim | `EntityState.goals` e evento `entity.goal_changed` |
| `npc.move_to` | shim | `Npc.MoveTo` |
| `npc.follow` | shim | `Npc.Follow` |
| `npc.attack` | shim | `Npc.AttackTarget` |
| `npc.look_at` | shim | `Npc.LookAt` |
| `npc.animation` | shim | `Npc.PlayAnimation` |
| `npc.say` | shim | `Npc.Say` |
| `companion.spawn` | shim | `Companion.SpawnCompanion`, `ListCompanions`, `DespawnCompanion` |
| `companion.control` | shim | `Companion.ControlCompanion` (menos as ações `equip`, `craft`, `place`, `break_block` e as aposentadas; inclui o `rename`, 1.5, a `expression`, 1.6, e o `walk`, 1.8) |
| `companion.inventory` | shim | `Companion.GetCompanionInventory` e a ação `equip` do `ControlCompanion` (1.4) |
| `companion.dig` | shim | A ação `break_block` do `ControlCompanion` (1.8; no Minecraft multiplayer, permissão `companion.mine`; params: `reach_m`) |
| `companion.craft` | shim | As ações `craft` e `place` do `ControlCompanion` (1.6; no Minecraft multiplayer, permissão `companion.mine`) |
| `companion.interact` | shim | A ação `interact` do `ControlCompanion` (1.9) |
| `companion.abilities` | shim | A ação `use_ability` do `ControlCompanion` (1.9; params: `list`, os nomes aceitos). O Minecraft não declara |
| `companion.appearance` | shim | A ação `appearance` do `ControlCompanion` (1.9; params: `avatars`, os nomes aceitos) |
| `companion.voice` | shim | A ação `voice` do `ControlCompanion` (1.10; no Minecraft multiplayer, permissão `companion.voice`). O Skyrim não declara |
| ~~`companion.mine`~~ | — | **Aposentada no 1.8** (não é mais declarada): era a ação `mine` (1.4) |
| ~~`companion.explore`~~ | — | **Aposentada no 1.8** (não é mais declarada): eram `explore`, `obtain` e `staircase` (1.6) |
| `perception.vision` | shim | `Perception.GetPerception` (`seen`), `SetPerceptionParams` |
| `perception.hearing` | shim | `Perception.GetPerception` (`heard`) |
| `events.entity` | shim | eventos `entity.*` |
| `events.perception` | shim | evento `perception.changed` |
| `events.companion` | shim | eventos `companion.interact`, `companion.action_finished`, `companion.item_received` (1.4), `companion.task_progress`, `companion.healed`, `companion.shutdown` e `companion.rebooted` (1.6), `companion.control_released`, `companion.control_restored`, `companion.downed`, `companion.recovered` e `companion.lost` (1.9) |
| `events.dialogue` | shim | evento `dialogue.line` (1.9; Skyrim e mock) |
| `events.quest` | shim | evento `quest.updated` (1.9; Skyrim e mock) |
| `events.location` | shim | evento `location.changed` (1.9; Skyrim e mock) |
| `vr.status` · `vr.pose` · `vr.input` · `vr.haptics` | shim | `Vr.GetStatus`; `Vr.GetFrame` e `Vr.Watch` (pose ou input); `Vr.Haptics` (1.13) |
| `vr.gesture` | shim | evento `vr.gesture` (1.13) |
| `vr.rules` | shim | `Vr.SetRules`, `Vr.ClearRules`, `Vr.GetRules`; evento `vr.rule` (1.14) |
| `coop.progress` | shim | `Coop.Control` com `progress_watch` e `progress_apply`; evento `coop.progress` (1.15) |
| `coop.menu` | shim | `Coop.Control` com `menu`: a sala no menu do ModBridge dentro do jogo; evento `coop.menu` ([§26.14](CONTRACTS.md#2614-a-sala-no-menu-do-jogo)) |
| `input.keyboard` | bridge | `Input.SendKeys` |
| `input.mouse` | bridge | `Input.SendMouse` |
| `input.gamepad` | bridge (só com o driver ViGEmBus ok) | `Input.SendGamepad` |
| `media.screen` | bridge | `Media.StartScreenCapture`, `StopScreenCapture`, `CaptureFrame` |
| `media.audio` | bridge | `Media.StartAudioCapture`, `StopAudioCapture` |

`Session.*`, `Events.Subscribe`, `Input.GetInputStatus` e `Media.GetMediaStatus` não exigem
capacidade. `GetPerception` exige `perception.vision` **ou** `perception.hearing`; o `stop` do `Player.Task` exige
`player.autopilot` **ou** `player.tasks` (e vai a todos os links que declaram uma delas). As ações aposentadas no 1.8
(`mine`, `explore`, `obtain`, `staircase`, `scan`) sempre dão `UNIMPLEMENTED`, mesmo que um shim antigo declare
`companion.mine`/`companion.explore` (no SDK, a "capacidade" delas é `retired.1.8`, que ninguém declara).

## 8. Eventos

| Tipo | Origem | `source` / `target` | `data` (tipo do `Value`) | `payload` |
| --- | --- | --- | --- | --- |
| `session.opened` | bridge | — | `game` (string), `reason` (string) | — |
| `session.closed` | bridge | — | `game` (string), `reason` (string) | — |
| `entity.spawned` | shim | source = entidade | — | `entity` |
| `entity.removed` | shim | source = entidade | — | — |
| `entity.died` | shim | source = quem morreu; target = quem matou | `cause` (string) | — |
| `entity.damaged` | shim | source = atingido; target = atacante | `amount` (double), `cause` (string) | — |
| `entity.target_changed` | shim | source = NPC; target = novo alvo (vazio = nenhum) | — | — |
| `entity.goal_changed` | shim | source = NPC | `goal` (string), `running` (bool), `priority` (int) | — |
| `entity.updated` | bridge (opt-in `include_entity_updates`) | source = entidade | — | `entity` |
| `player.chat` | shim | source = remetente | `message` (string) | — |
| `sound.played` | shim | source = emissor (se houver) | `sound` (string), `position` (vec3), `volume` (double), `category` (string) | — |
| `perception.changed` | shim | source = observador | `gained_seen`, `lost_seen`, `heard` (listas de IDs/sons) | `perception` |
| `companion.interact` | shim | source = jogador; target = companheiro | `hand` (string), `item` (string), `sneaking` (bool) | — |
| `companion.action_finished` | shim | source = companheiro | `action` (string), `success` (bool), `reason` (string, na falha). Com `action = "mine"` (1.4): `mined` (int, blocos quebrados), `items` (lista de string `"id xN"`, o que recolheu) e, na falha, `reason` = `no_block_in_radius`, `missing_tool` (+ `needed`, string, ex.: `"stone_pickaxe"`), `inventory_full`, `timeout`, `interrupted` ou `not_allowed`. 1.6: `"craft"` → `crafted` (string `"id xN"`; falha `missing_materials` + `missing`, lista `"id xN"`); `"explore"` → `found` (lista de mapas `{kind, x, y, z, relevance, visible}`), `best_kind` (string), `visible_targets` (int) (falha `nothing_found`); `"obtain"` → `obtained` (string `"id xN"`), `extras` (lista `"id xN"`), `steps` (lista de string); `"staircase"` → `dug` (int), `depth` (int) (as quatro aposentadas no 1.8); ação interrompida porque ele desligou → `reason = "shutdown"`. 1.8: `"break_block"` → `block`, `position` (vec3), `drop` (`"id xN"`), `collected` (bool), `tool` (falha `no_block`, `too_far`, `missing_tool` + `needed`, `protected`, `unbreakable`, `unsafe`, `inventory_full`, `timeout`, `interrupted`); `"walk"` → `position` (vec3), `reached` (int), `points` (int) (falha `stuck`, `unsafe`, `timeout`, `interrupted`). 1.9: `"interact"` → `target`, `kind`, `state` (falha `not_found`, `too_far`, `unreachable`, `locked`, `interrupted`, `timeout`); `"use_ability"` → `ability`, `target` (falha `unknown_ability`, `no_magicka`, `cooldown`, `no_target`, `interrupted`) | — |
| `companion.item_received` | shim | source = quem deu; target = companheiro | `item` (string, id), `count` (int), `from` (string, id de quem deu), `source` (`"click"` ou `"thrown"`), `slot` (string: `main`, `off`, `head`, `chest`, `legs`, `feet` ou `backpack`), `equipped` (bool) (1.4) | — |
| `companion.task_progress` | shim | source = companheiro | `action` (string), `step` (string: `madeira`, `mesa`, `picareta_madeira`, `pedra`, `picareta_pedra`, `tochas`, `explorando`, `caverna`, `ravina`, `montanha`, `escada`, `minerando`, `voltando`, `pausa_distancia`...), `detail` (string, pt-BR curto), `progress` (double 0..1, opcional) (1.6) | — |
| `companion.healed` | shim | source = companheiro | `item` (string, id), `amount` (double, vida recuperada), `health` (double, vida depois), `source` (`"given"` ou `"backpack"`) (1.6) | — |
| `companion.shutdown` | shim | source = companheiro | `cause` (string) (1.6) | — |
| `companion.rebooted` | shim | source = companheiro | `health` (double) (1.6) | — |
| `player.task_progress` | shim | source = jogador | `action` (string: `walk`, `mine_block`, `collect`, `eat`), `step` (string: `ponto`, `quebrando`, `coletando`, `comendo`...), `detail` (string curta, ex.: `"2/5"`), `progress` (double 0..1, opcional) (1.7) | — |
| `player.task_finished` | shim | source = jogador | `action` (string), `success` (bool), `reason` (string, na falha: `stuck`, `too_far`, `missing_tool` + `needed`, `protected`, `no_block`, `not_hungry`, `no_food`, `nothing_found`, `unreachable`, `inventory_full`, `timeout`, `stopped`, `interrupted`). `walk` → `position` (vec3), `reached` (int), `points` (int), `distance` (double); `mine_block` → `block`, `position` (vec3), `drop` (`"id xN"`), `collected` (bool), `tool`; `collect` → `items` (lista `"id xN"`), `collected` (int); `eat` → `item`, `food` (double), `nutrition` (int) (1.7); `activate` → `target`, `kind`, `state` (falha `not_found`, `too_far`, `locked`, `interrupted`, `timeout`) (1.9) | — |
| `companion.control_released` | shim | source = companheira | `cause` (string: `dialogue`, `scene`, `load`, `downed`, `game`) (1.9) | — |
| `companion.control_restored` | shim | source = companheira | `cause` (string, a do released) (1.9) | — |
| `companion.downed` | shim | source = companheira; target = quem derrubou | `cause` (string: `damage`, `fall`, `drown`, `fire`...), `health` (double) (1.9; no Minecraft, junto com `companion.shutdown`) | — |
| `companion.recovered` | shim | source = companheira | `health` (double) (1.9; no Minecraft, junto com `companion.rebooted`) | — |
| `companion.lost` | shim | source = companheira | `distance_m` (double), `reason` (`far` ou `other_cell`) (1.9) | — |
| `dialogue.line` | shim | source = quem fala; target = quem ouve | `text`, `topic`, `choice` (bool: escolha do jogador), `speaker_name` (1.9) | — |
| `quest.updated` | shim | — | `quest` (id), `name`, `stage` (int), `objective` (texto), `state` (`started`, `objective`, `completed`, `failed`) (1.9) | — |
| `location.changed` | shim | source = jogador | `location` (id), `name`, `kind` (`city`, `town`, `dungeon`, `interior`, `wilderness`, `other`), `discovered` (bool), `previous` (1.9) | — |
| `vr.gesture` | shim | source = jogador; target = para quem, se o jogo souber | `gesture` (`point`, `wave`, `beckon`, `stop`, `offer`, `grab`), `hand` (`left`, `right`), `position` e `direction` (vec3, se o jogo souber) (1.13) | — |
| `vr.rule` | shim | source = jogador | `rule`, `hand` (`left`, `right`), `owner` (int, o dono da regra), `position` e `direction` (vec3, se o jogo souber) (1.14) | — |
| `coop.progress` | shim | source = jogador | `key`, `kind` (`world` ou `milestone`), `name`, `state` (int, só cresce); só com a sala aberta (1.15) | — |
| `coop.menu` | shim | — | `action` (`open`, `invite`, `copy`, `accept`, `refuse`, `leave`) e, nas respostas, `peer`; vale sem sala ([§26.14](CONTRACTS.md#2614-a-sala-no-menu-do-jogo)) | — |
| `coop.apart` | shim | — | `place`, o nome do capítulo da sala a que o jogo daqui não pôde ir; só com a sala aberta ([§26.8](CONTRACTS.md)) (1.15) | — |
| `coop.difficulty` | shim | — | `difficulty`; só com a sala aberta e `difficulty` em `coop.combat` ([§26.13](CONTRACTS.md#2613-a-luta-com-mais-gente)) (1.15) | — |
| `coop.fell`, `coop.rested`, `coop.returned` | shim | source = jogador | `place` nos dois primeiros; só com a sala aberta e `respawn` em `coop.combat` ([§26.9](CONTRACTS.md#269-quem-morre-espera)) (1.15) | — |

- `timestamp_ms` é Unix epoch em ms.
- Eventos do shim viajam em `TickSnapshot.events`; o bridge completa o encaminhamento para os
  assinantes do `Subscribe`.
- Filtro de tipo aceita prefixo com `*` (`entity.*`, `companion.*`, `player.task_*`).
- `host.work_finished` e `host.work_progress` (1.8) **não** são do protocolo: o host os gera para os trabalhos de
  `ModBridge.Voxels` e os entrega aos scripts e à IA como se fossem do jogo (§13); não passam pelo bridge.

## 9. Erros

| `ResultCode` (Game Link) | Status gRPC (Control API) | Quando |
| --- | --- | --- |
| `RESULT_CODE_OK` | `OK` | Sucesso |
| `RESULT_CODE_ERROR` | `INTERNAL` | Falha inesperada no jogo |
| `RESULT_CODE_NOT_FOUND` | `NOT_FOUND` | Entidade, jogador ou mundo não existe |
| `RESULT_CODE_UNSUPPORTED` | `UNIMPLEMENTED` | O jogo não suporta isso (ou valor não suportado) |
| `RESULT_CODE_INVALID_ARGUMENT` | `INVALID_ARGUMENT` | Argumento fora da faixa ou incoerente |
| `RESULT_CODE_TIMEOUT` | `DEADLINE_EXCEEDED` | O jogo não respondeu em `timeout_ms` |
| `RESULT_CODE_UNAVAILABLE` | `UNAVAILABLE` | Sessão ou lado desconectado; companheiro desligado (1.6); companheira nas mãos do jogo (regra de controle, 1.9: mensagem `"o jogo está controlando a companheira (<cause>)"`) |

Erros decididos pelo bridge, antes de chegar ao jogo:

| Situação | Status gRPC |
| --- | --- |
| Sessão inexistente | `NOT_FOUND` |
| `session` vazio com 0 ou 2+ sessões | `FAILED_PRECONDITION` |
| Capacidade não declarada pela sessão (inclui as de um lado que desconectou) | `UNIMPLEMENTED` |
| Ação aposentada no 1.8 (`mine`, `explore`, `obtain`, `staircase`, `scan`) | `UNIMPLEMENTED`, mensagem `"ação aposentada no protocolo 1.8: <dica>"` |
| `get_blocks` com mais de 32 768 células | `INVALID_ARGUMENT` |
| Capacidade declarada, mas sem link do lado escolhido pelo adaptador | `UNAVAILABLE` |
| Comando sem resposta em `timeout_ms` | `DEADLINE_EXCEEDED` |
| Link caiu com o comando pendente | `UNAVAILABLE` |
| `mb-media`: `Unavailable` / `InvalidArgument` / `Unsupported` / `Failed` | `UNAVAILABLE` / `INVALID_ARGUMENT` / `UNIMPLEMENTED` / `INTERNAL` |
| `--no-media` | `UNAVAILABLE` em Input e Media |

A mensagem do status gRPC traz o `CommandResult.message` (ou o motivo do bridge).

## 10. Memória compartilhada

Escrita pelo `mb-media`, lida pelo `ModBridge.Sdk`. Inteiros little-endian. O bridge cria os
mapeamentos com `CreateFileMappingW(INVALID_HANDLE_VALUE, ...)`; o SDK abre com
`MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read)`.

### 10.1 Frames: `Local\ModBridge.Frames`

Cabeçalho global (64 bytes):

| Offset | Tipo | Campo |
| --- | --- | --- |
| 0 | u32 | magic `0x5246424D` ("MBFR") |
| 4 | u32 | versão do layout = 1 |
| 8 | u32 | `slot_count` (3) |
| 12 | u32 | `slot_size` (bytes de dados por slot) |
| 16 | u64 | `write_seq` (último quadro publicado; 0 = nenhum) |
| 24 | u32 | `latest_slot` (índice do slot com `write_seq`) |
| 28 | u32 | reservado |
| 32 | 32 bytes | reservado |

Depois, `slot_count` cabeçalhos de slot de 64 bytes (a partir do offset 64):

| Offset no slot | Tipo | Campo |
| --- | --- | --- |
| 0 | u64 | `seq` (0 = sendo escrito) |
| 8 | i64 | `timestamp_us` (Unix epoch, µs) |
| 16 | u32 | `width` |
| 20 | u32 | `height` |
| 24 | u32 | `stride` (bytes por linha) |
| 28 | u32 | `format` (1 = BGRA8) |
| 32 | u32 | `data_len` |
| 36 | 28 bytes | reservado |

Dados do slot `i` em `64 + slot_count*64 + i*slot_size`. Tamanho padrão do slot: 1280×720×4.

```
 offset 0          64                 64+3*64                       +slot_size      +2*slot_size
 ┌────────────────┬──────┬──────┬──────┬─────────────────────────────┬──────────────┬──────────────┐
 │ cabeçalho (64) │ s0   │ s1   │ s2   │ dados slot 0                │ dados slot 1 │ dados slot 2 │
 └────────────────┴──────┴──────┴──────┴─────────────────────────────┴──────────────┴──────────────┘
```

- **Escrita**: escolhe `i = (latest_slot + 1) % slot_count`; grava `slot[i].seq = 0`; copia os
  dados e os campos; grava `slot[i].seq = N` (release); depois `latest_slot = i` e
  `write_seq = N` (release).
- **Leitura**: lê `write_seq = N` e `latest_slot = i`; se `slot[i].seq != N`, tenta de novo;
  copia os dados; confere `slot[i].seq == N` de novo (se mudou, descarta e tenta de novo).
- Se o quadro não couber, o bridge recria o mapeamento com outro `slot_size`; o SDK detecta a
  mudança de `slot_size` e reabre.

### 10.2 Áudio: `Local\ModBridge.Audio`

Cabeçalho (64 bytes):

| Offset | Tipo | Campo |
| --- | --- | --- |
| 0 | u32 | magic `0x5541424D` ("MBAU") |
| 4 | u32 | versão do layout = 1 |
| 8 | u32 | `sample_rate` |
| 12 | u16 | `channels` |
| 14 | u16 | `format` (1 = f32le, 2 = s16le) |
| 16 | u32 | `capacity` (bytes; potência de 2; padrão ≈ 4 s de áudio) |
| 20 | u32 | reservado |
| 24 | u64 | `write_pos` (total de bytes já escritos, monotônico) |
| 32 | i64 | `last_write_us` (Unix epoch, µs) |
| 40 | 24 bytes | reservado |

- Dados em `64 .. 64 + capacity`, buffer circular: o byte `k` do fluxo fica em
  `64 + (k % capacity)`.
- **Escrita**: copia os bytes e depois publica `write_pos` (release), sempre em múltiplos de um
  quadro de áudio (`channels * bytes_por_amostra`).
- **Leitura**: cada leitor guarda o próprio `read_pos`. Se `write_pos - read_pos > capacity`,
  houve overrun: pula para `write_pos - capacity`.

## 11. Exemplos

Mensagens em formato texto do protobuf. IDs encurtados.

### 11.1 `SetMovement`, ida e volta

Host → bridge (gRPC `modbridge.v1.Player/SetMovement`):

```protobuf
# SetMovementRequest
session: "minecraft-1"
forward: 1.0
sprint: true
duration_ms: 2000
```

O bridge confere `player.movement`, o adaptador `minecraft` escolhe o link cliente e o bridge
envia (Game Link, `BridgeMessage`):

```protobuf
command {
  request_id: 42
  timeout_ms: 2000
  set_movement { session: "minecraft-1" forward: 1.0 sprint: true duration_ms: 2000 }
}
```

A thread de rede do shim enfileira; no próximo tick do cliente o movimento é aplicado no
`LocalPlayer` e o shim responde (`ShimMessage`):

```protobuf
result {
  request_id: 42
  code: RESULT_CODE_OK
  reply { code: RESULT_CODE_OK }
}
```

O bridge correlaciona o `request_id` 42 e devolve ao host `CommandReply { code: RESULT_CODE_OK }`
com status gRPC `OK`. Durante 2 s o shim reaplica o movimento a cada tick; depois solta.

Em C#, só com o código gerado (o `ModBridge.Sdk` oferece uma API tipada por cima disto):

```csharp
var player = new Player.PlayerClient(channel);
await player.SetMovementAsync(new SetMovementRequest { Forward = 1, Sprint = true, DurationMs = 2000 });
```

Se nenhum link declarar `player.movement` (por exemplo, o lado cliente ainda não conectou), a
resposta é `UNIMPLEMENTED`; se o link cliente cair com o comando pendente, `UNAVAILABLE`.

### 11.2 `TickSnapshot` com delta

Um zumbi levou dano do jogador e trocou de alvo; um item sumiu; o mundo não mudou (sem `world`):

```protobuf
snapshot {
  seq: 1843
  game_time_ms: 921500
  full: false
  side: SIDE_SERVER
  entities {
    ref { game: "minecraft" session: "minecraft-1" id: "3f1c…a9" }
    type: "minecraft:zombie"
    position { x: 12.5 y: -60.0 z: 4.2 }
    rotation { yaw: 171.0 pitch: 0.0 }
    velocity { x: -0.1 y: 0.0 z: 0.05 }
    health: 14.0
    max_health: 20.0
    alive: true
    tags: "npc"
    tags: "hostile"
    pose: "standing"
    target { game: "minecraft" session: "minecraft-1" id: "b77e…01" }
    world: "minecraft:overworld"
  }
  removed: "8a2e…4c"
  events {
    type: "entity.damaged"
    session: "minecraft-1"
    timestamp_ms: 1797686400123
    source { game: "minecraft" session: "minecraft-1" id: "3f1c…a9" }
    target { game: "minecraft" session: "minecraft-1" id: "b77e…01" }
    data { key: "amount" value { double_value: 6.0 } }
    data { key: "cause"  value { string_value: "player" } }
  }
  events {
    type: "entity.target_changed"
    session: "minecraft-1"
    timestamp_ms: 1797686400123
    source { game: "minecraft" session: "minecraft-1" id: "3f1c…a9" }
    target { game: "minecraft" session: "minecraft-1" id: "b77e…01" }
  }
}
```

### 11.3 `Ping` com sessão

```protobuf
# PingRequest
session: "minecraft-1"
client_time_us: 1797686400000000
```

```protobuf
# PingResponse
client_time_us: 1797686400000000
bridge_time_us: 1797686400000850
link_rtt_us: 410
session: "minecraft-1"
```

RTT host ↔ bridge = relógio do host na chegada − `client_time_us`; `link_rtt_us` é a parte
bridge ↔ jogo (thread de rede do jogo, sem esperar o tick).

### 11.4 `Subscribe`

```protobuf
# SubscribeRequest: tudo de entidades e sons, de qualquer sessão
types: "entity.*"
types: "sound.played"
```

## 12. Como adicionar um campo

1. **Regra dos dois jogos.** O campo faz sentido em pelo menos dois dos quatro jogos? Se não,
   use `extra` (chave em `snake_case`, documentada no README do adaptador) e pare aqui.
2. **Nome e unidade neutros.** Sem vocabulário de um jogo (nada de `block_pos`, `tick`, `chunk`).
   Tempo em ms, distância em m, ângulo em graus, velocidade em m/s, IDs como string.
3. **Compatibilidade.** Número de campo novo, nunca reaproveitado; não mude tipo nem número de
   campo existente; campo removido vira `reserved`. Valor padrão (0, `""`, `false`) precisa
   significar "não informado" ou o comportamento antigo.
4. **Versão.** Campo aditivo sobe `minor`; mudança incompatível sobe `major` (novo pacote
   `modbridge.v2`). Atualize a versão em todos os lados (bridge, shim, SDK).
5. **Capacidade.** Se o campo muda o que uma capacidade faz, suba `Capability.version` ou
   documente um `param`. Comportamento novo opcional pede capacidade nova.
6. **Documentação.** Atualize esta referência e, se mexer em nomes, capacidades, eventos ou
   endereços, o [CONTRACTS.md](CONTRACTS.md) (todos os lados).
7. **Código gerado.** Rust (`build.rs` do `mb-proto`), C# (`Grpc.Tools` no build) e Java (plugin
   protobuf do Gradle) regeneram sozinhos no build; confira que os três compilam.
8. **Implementação.** Primeiro no adaptador `mock` (prova que é genérico), depois no shim do
   Minecraft. Os stubs dos outros jogos não mudam.
9. **Testes.** Teste unitário no Rust se o bridge interpreta o campo; teste de integração contra o
   mock no C#.
10. **Revisão.** Nenhum nome, tipo ou constante do Minecraft em `mb-core`, `mb-server`, nos protos
    ou no `ModBridge.Sdk`.

## 13. Primitivas de mundo e decisões no host (protocolo 1.8)

Regra de arquitetura ([ARCHITECTURE.md §1](ARCHITECTURE.md)): **o jogo só traduz**. O mod é uma API fina — lê estado,
aplica comandos e emite eventos —; **toda decisão** (aonde ir, o caminho, exatamente quais blocos servem, o formato do
túnel, escada ou não, "vem até mim" de verdade) fica no **host**, na biblioteca `ModBridge.Voxels`, para poder ser
corrigida e personalizada sem mexer no mod. O protocolo 1.8 troca as "macros" que decidiam dentro do jogo por
primitivas; contrato completo em [CONTRACTS §21](CONTRACTS.md#21-primitivas-de-mundo-e-decisões-no-host-protocolo-18) e
motivação em [propostas/API-PRIMITIVAS.md](propostas/API-PRIMITIVAS.md).

### 13.1 `World.GetBlocks` (capacidade `world.blocks`)

O "olho" do host. Região `[min, max]` **inclusiva**, em coordenadas de bloco (cada eixo arredondado para baixo; os
cantos podem vir trocados), no máximo **32 768 células** por pedido (ex.: 32x32x32; mais → `INVALID_ARGUMENT`). O SDK
(`World.GetBlocksAsync`) divide regiões maiores sozinho e junta tudo num `BlockRegion`.

| `GetBlocksRequest` | Tipo | Significado |
| --- | --- | --- |
| `session` (1) | string | |
| `world` (2) | string | Vazio = o mundo do jogador principal (no relé do Minecraft, o do jogador que pediu) |
| `min` (3) / `max` (4) | `Vec3` | Cantos da região |
| `include_info` (5) | bool | Preenche `BlocksResponse.info` |

| `BlocksResponse` | Tipo | Significado |
| --- | --- | --- |
| `world` (1) | string | Mundo lido |
| `origin` (2) | `Vec3` | Canto mínimo (inteiro) |
| `size_x` (3) / `size_y` (4) / `size_z` (5) | int32 | Tamanho da região |
| `palette` (6) | string[] | Ids distintos. **`palette[0]` é sempre o ar do jogo**; `""` = desconhecido (região não carregada ou fora da altura do mundo) |
| `cells` (7) | uint32[] | Índice na paleta de cada célula, na ordem x, depois z, depois y: **`i = x + size_x * (z + size_z * y)`** |
| `info` (8) | `BlockInfo[]` | Com `include_info`: um por entrada da paleta, na mesma ordem |

| `BlockInfo` | Tipo | Significado |
| --- | --- | --- |
| `id` (1) | string | Id do jogo (`""` = desconhecido) |
| `solid` (2) | bool | Bloco cheio que colide: dá para pisar em cima e não dá para atravessar |
| `passable` (3) | bool | Dá para atravessar andando (ar, grama alta, tocha, flor) |
| `liquid` (4) | bool | Água, lava |
| `dangerous` (5) | bool | Fere ao encostar ou ficar dentro (lava, fogo, cacto, magma, neve fofa...) |
| `falls` (6) | bool | Cai sem apoio (areia, cascalho) |
| `replaceable` (7) | bool | Colocar um bloco aqui substitui este (ar, água, grama alta) |
| `hardness` (8) | double | Dureza do jogo; `< 0` = inquebrável |
| `tool` (9) | string | Ferramenta certa: `pickaxe`, `axe`, `shovel`, `hoe`, `shears`, `sword` ou `""` (a mão serve) |
| `tier` (10) | int32 | Nível mínimo para dropar: 0 = qualquer; 1 madeira/ouro, 2 pedra, 3 ferro, 4 diamante, 5 netherite |
| `drop` (11) | string | O que costuma cair com a ferramenta certa (ex.: pedra → `minecraft:cobblestone`) |
| `tags` (12) | string[] | Tags do jogo (`minecraft:base_stone_overworld`, `minecraft:logs`...) |
| `extra` (15) | map | Específico do jogo |

### 13.2 Primitivas do companheiro

| Ação | Capacidade | Semântica |
| --- | --- | --- |
| `break_block { position, collect }` (21) | `companion.dig` | Quebra **um** bloco como um jogador. Não anda nem escolhe o bloco. Fim `action = "break_block"`: `block`, `position`, `drop`, `collected`, `tool`; falhas `no_block`, `too_far`, `missing_tool` (+ `needed`), `protected`, `unbreakable`, `unsafe`, `inventory_full`, `timeout`, `interrupted` |
| `walk { points, arrive_m, speed }` (22) | `companion.control` | Anda pelos pontos sem procurar caminho (pontos a no máximo ~1,5 m na horizontal; sobe 1 bloco, desce até 3). Fim `action = "walk"`: `position`, `reached`, `points`; falhas `stuck`, `unsafe`, `timeout`, `interrupted` |
| `place { ..., face }` (16) | `companion.craft` | `face` (1.8) = a face do bloco de apoio onde encostar; vazio = a melhor |
| `follow` (4) | `companion.control` | Só a navegação do jogo; não cava nem constrói caminho |

As duas longas respondem na hora (`data.accepted`) e terminam em `companion.action_finished`. O jogador já tinha as
primitivas equivalentes no 1.7 (`walk`, `mine_block`, `place` do `Player.Task`).

### 13.3 Aposentados

| O quê | Resposta (gRPC) | Substituto no host |
| --- | --- | --- |
| `ControlCompanion.mine` | `UNIMPLEMENTED`, "ação aposentada no protocolo 1.8: use break_block" | `VoxelWorker.GatherAsync` |
| `ControlCompanion.explore` / `obtain` / `staircase` | `UNIMPLEMENTED`, "ação aposentada no protocolo 1.8: decisão do host: get_blocks + break_block + place + walk" | `ExploreAsync` / `ObtainAsync` / `StaircaseAsync` do `VoxelWorker` |
| `Player.Task.scan` | `UNIMPLEMENTED`, "ação aposentada no protocolo 1.8: use World.GetBlocks" | `VoxelScanner` (ou `VoxelWorker.ExploreAsync` com o corpo do jogador) |
| `PlayerPath.allow_build` / `allow_dig` | Ignorados (sem caminho a pé → `reachable = false`) | `VoxelPathfinder` (`PathOptions.AllowDig`/`AllowBuild`) |
| Capacidades `companion.mine` / `companion.explore` | Não são mais declaradas | `companion.dig` + `world.blocks` |

Os campos continuam no proto (números nunca reaproveitados) para não quebrar compatibilidade; o bridge recusa antes
de chegar ao jogo (`Requirement::Retired` no `mb-core`) e o SDK lança `CapabilityMissingException` com a "capacidade"
`retired.1.8`.

### 13.4 O lado do host (`ModBridge.Voxels`)

Fora do protocolo, mas é para ele que as primitivas existem: `VoxelMap` (cache de seções lidas com `GetBlocks`),
`VoxelPathfinder` (A*: andar, subir 1, cair até 3, nadar, cavar e fazer ponte, com custos ajustáveis), `VoxelScanner`
(blocos e lugares: cavernas, ravinas, paredões), `DigPatterns` (túnel L×A, escada), `VoxelGame` (vocabulário "pedra" =
pedra e pedregulho, cadeia de ferramentas), `VoxelWorker` (ir, vir até alguém, quebrar, túnel, escada, juntar, obter,
procurar) e `VoxelJobs` (um trabalho em segundo plano por corpo, com os eventos sintéticos `host.work_finished` e
`host.work_progress`). Como usar: [SCRIPTS.md §4](SCRIPTS.md#4-falando-com-o-jogo-sdk).
