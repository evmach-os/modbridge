# ModBridge — Contratos entre componentes

Este documento fixa tudo o que dois ou mais componentes precisam combinar. Os `.proto` em
`proto/modbridge/v1/` são a fonte da verdade das mensagens; aqui ficam endereços, nomes,
capacidades, eventos, layouts de memória compartilhada e interfaces internas entre partes
do código. Mudou algo aqui? Atualize todos os lados.

## 1. Estrutura do repositório

```
modbridge/
├── proto/modbridge/v1/        common.proto · control.proto · gamelink.proto · coop.proto · vr.proto
├── proto/motorllm/v1/         motorllm.proto — cópia EXATA do contrato do motor-llm (pacote motorllm.v1; IA-CONTRACTS §1)
├── bridge/                    workspace Rust (Cargo.toml na raiz de bridge/)
│   ├── crates/
│   │   ├── mb-proto/          código gerado (prost + tonic) a partir de ../../proto
│   │   ├── mb-core/           trait GameAdapter, capacidades, roteamento, sessões, eventos, estado
│   │   ├── mb-gamelink/       servidor TCP do Game Link (protobuf delimitado por varint)
│   │   ├── mb-server/         servidor gRPC do Control API (named pipe + TCP)
│   │   ├── mb-media/          input virtual (SendInput, ViGEmBus), captura de tela (WGC) e áudio (WASAPI)
│   │   ├── mb-menu/           menu do ModBridge dentro do jogo e a tecla dele (§26.14 para a sala)
│   │   ├── mb-steam/          convite da sala pela Steam que o jogo já usa (§26.10)
│   │   ├── mb-coop-pose/      cabeça e mãos do co-op: compactar, conferir e deslizar entre poses (1.13, §26.7); sem dependências
│   │   ├── mb-gesture/        poses do VR no tempo → gestos (1.13, §27); sem dependências
│   │   ├── mb-vr-rules/       regras de gestos por projeto: lugares do corpo, gatilhos, conflitos (1.14, §27.6)
│   │   └── mb-loader/         pattern scan, ganchos e base da proxy DLL (o `mb-proxy` é a DLL)
│   ├── adapters/
│   │   ├── mock/              jogo simulado em processo, usado em testes (sem Minecraft)
│   │   ├── minecraft/         adaptador do Minecraft (v0.1): junta lado cliente + servidor
│   │   ├── bg3/               stub: DLL própria + Osiris (TODO fase-9)
│   │   ├── witcher3/          stub: DLL própria + WitcherScript (TODO fase-10)
│   │   └── cyberpunk/         stub: DLL própria + RTTI da REDengine 4 (TODO fase-11)
│   └── bridge-app/            binários `modbridge-bridge` (sidecar) e `modbridge` (CLI)
├── conectores/<id>/           manifesto e desenho de cada jogo que chega por conector (§28)
├── games/                     shims que rodam dentro de cada jogo
│   ├── minecraft/             mod Fabric (Java 25, Minecraft 26.4.1, nomes oficiais Mojang)
│   ├── skyrim/                plugin SKSE64 (C++ + mb-shim), Papyrus, ModBridge.esp, scripts/ (fase 8, em implementação)
│   ├── bg3/                   scripts Osiris / templates do Larian Toolkit (TODO)
│   ├── witcher3/              WitcherScript próprio (.ws) (TODO)
│   └── cyberpunk/             só a DLL; sem redscript/CET (TODO)
├── host/                      solução .NET 10 (ModBridge.sln)
│   ├── src/ModBridge.Sdk/        cliente gRPC + API tipada + leitores de memória compartilhada
│   ├── src/ModBridge.Scripting/  Roslyn + AssemblyLoadContext coletável + watcher + biblioteca de comandos
│   │                             (+ ctx.Llm(), ctx.Ai(), cérebros [Brain] e o runner deles)
│   ├── src/ModBridge.Voxels/     decisões de mundo de blocos no host (1.8): mapa, pathfinder, vocabulário, túnel/escada, trabalhos — §21
│   ├── src/ModBridge.Coop/       regras do co-op entre computadores (1.11): dano, quedas, loot, visitas — §26
│   ├── src/ModBridge.Llm/        cliente do motor-llm (IA local; gRPC motorllm.v1) — IA-CONTRACTS §2
│   ├── src/ModBridge.Ai/         camada de IA para jogos: perfis, contexto do jogo, ferramentas, votação, rastro — IA-CONTRACTS §3
│   ├── src/ModBridge.Host/       app console que carrega os scripts
│   ├── tools/ModBridge.Bench/    benchmark de latência (Ping) com p50/p95/p99
│   ├── tools/ModBridge.E2E/      roteiros ponta a ponta contra o jogo real
│   ├── tests/ModBridge.IntegrationTests/  testes contra o bridge com adaptador mock (+ Ai/: contexto, ferramentas, cérebros, exemplos ia/)
│   ├── tests/ModBridge.Testing/  biblioteca de testes: FakeMotor (servidor gRPC do motorllm.v1 em named pipe)
│   ├── tests/ModBridge.Ai.Tests/ testes do cliente do motor e da camada de IA (Llm/, Ai/, RealMotor/)
│   ├── examples/ia/              exemplos de IA local (motor-llm) — docs/IA.md
│   └── scripts/                  scripts .cs do usuário (recarregados ao salvar)
├── blockbench/                modelo e animações do companheiro (.bbmodel) + geradores (tools/)
├── docs/                      ARCHITECTURE.md · PROTOCOL.md · CONTRACTS.md · IA-CONTRACTS.md · IA.md · TESTING.md · benchmarks/
└── .github/workflows/ci.yml   cargo build/test · dotnet build/test · gradle build
```

Regra "só mods próprios": nenhum mod, extender ou biblioteca de modding de terceiros
(nada de GeckoLib, Cyber Engine Tweaks, RED4ext, red4ext-rs, redscript, Script Extender).
Bibliotecas gerais (protobuf, tonic, windows, vigem-client) e ferramentas oficiais dos estúdios
são permitidas. Exceções: driver ViGEmBus (ver seção 9) e um loader de terceiros por jogo, instalável num
passo e sem outras dependências, instalado pelo Studio só com o aceite do usuário — hoje o SKSE64 do Skyrim
(`ModBridge.Installers.SkseInstaller`; [desenho/SKYRIM.md](desenho/SKYRIM.md) §3).

## 2. Versões fixadas

| Item | Versão |
| --- | --- |
| Minecraft | 26.4.1 (sem ofuscação; nomes oficiais Mojang) |
| Java | 25 (Microsoft OpenJDK 25) |
| Fabric Loader | 0.20.1 |
| Fabric Loom (plugin `net.fabricmc.fabric-loom`) | 1.20.2 |
| Fabric API (opcional, só `compileOnly`) | 0.170.0+26.4.1 |
| Gradle | 9.9.4 (wrapper) |
| protobuf-java / protoc (Java) | 4.37.1 |
| Plugin Gradle `com.google.protobuf` | 0.10.1 |
| Rust | 1.98+ (`rust-version` do workspace; desenvolvido e verificado com 1.99), edition 2024, alvo x86_64-pc-windows-msvc |
| tonic / tonic-prost / tonic-prost-build | 0.14.11 |
| prost / prost-build / prost-types | 0.14.6 |
| protoc-bin-vendored (build do mb-proto) | 3.3.0 |
| pbjson / pbjson-build (JSON canônico do proto3 no mb-shim) | 0.9.0 |
| toml (crate; leitura do `modbridge.toml` no mb-shim) | 1.2 (sem features padrão; `std`, `parse`, `serde`) |
| tokio | 1.54 · tokio-stream 0.1.19 · tokio-util 0.7.20 |
| windows (crate) | 0.101.0 |
| vigem-client (crate) | 0.1.4 |
| clap 4.6 · tracing 0.1.45 · tracing-subscriber 0.3.24 · anyhow 1.0 · thiserror 2.0 · async-trait 0.1.92 · futures 0.3.34 · serde 1 · serde_json 1.0 · dashmap 6.2 · parking_lot 0.13 · bytes 1.12 | — |
| .NET | 10 (net10.0) |
| Grpc.Net.Client 2.85.0 · Google.Protobuf 3.37.1 · Grpc.Tools 2.86.0 | — (também no `ModBridge.Llm`; nenhum pacote novo nos projetos de produção) |
| Grpc.AspNetCore.Server (só `host/tests/ModBridge.Testing`, o FakeMotor) | 2.x alinhada ao Grpc.Net.Client (`Directory.Packages.props`) |
| Microsoft.CodeAnalysis.CSharp (+ Workspaces/Features no Studio) | 5.12.0 (o CSharp.Features exige versões idênticas) |
| xunit.v3 4.0.4 · xunit.runner.visualstudio 4.0.2 · Microsoft.NET.Test.Sdk 18.13.0 | — |

## 3. Endereços, nomes e variáveis de ambiente

| Canal | Padrão | Override |
| --- | --- | --- |
| Control API (named pipe) | `\\.\pipe\modbridge-control` | `--control-pipe <nome>` no bridge; `MODBRIDGE_CONTROL` no host |
| Control API (TCP fallback) | `127.0.0.1:47900` | `--control-tcp <addr>`; `MODBRIDGE_CONTROL=tcp://127.0.0.1:47900` |
| Game Link | `127.0.0.1:47800` | `--gamelink <addr>` no bridge; `MODBRIDGE_GAMELINK` ou `-Dmodbridge.gamelink=host:port` no shim |
| Frames | `Local\ModBridge.Frames` | — |
| Áudio | `Local\ModBridge.Audio` | — |
| Config/estado do bridge | `bridge.json` em `%ProgramData%\Evmach\ModBridge`, se o Studio a criou, ou em `%LOCALAPPDATA%\ModBridge` | `MODBRIDGE_HOME` |

IA local (motor-llm, **opcional** — o app `MotorLLM.exe`; contrato completo em [IA-CONTRACTS.md](IA-CONTRACTS.md)):

| Canal | Padrão | Override |
| --- | --- | --- |
| motor-llm (named pipe) | `\\.\pipe\motor-llm` | `MOTORLLM_ENDERECO=pipe://<nome>`; `ai.address` no `modbridge.project.json` |
| motor-llm (TCP) | `127.0.0.1:47950` | `MOTORLLM_ENDERECO=tcp://host:porta`; `ai.address` no `modbridge.project.json` |

Resolução do endereço do motor (`ModBridge.Llm`): explícito (`ai.address` do manifesto ou `AiMotors.DefaultAddress`)
→ `MOTORLLM_ENDERECO` → pipe `motor-llm` → TCP `127.0.0.1:47950`. Motor fechado não é erro: `IsAvailableAsync` →
`false` e os pedidos falham com `AiUnavailableException` (frase clara em pt-BR); scripts usam as variantes
`...OrDefault...` e os cérebros, o `Fallback`. O bridge Rust não fala com o motor — a IA mora só no host C#.

Testes de integração do host: `MODBRIDGE_BRIDGE_EXE` aponta o executável do bridge (padrão:
`bridge/target/debug/modbridge-bridge.exe`, achado subindo até a raiz do repositório).

`MODBRIDGE_CONTROL` aceita `pipe://modbridge-control` ou `tcp://host:porta`. Sem variável, o
host tenta o pipe e cai para o TCP.

CLI do bridge (`modbridge-bridge`, também `modbridge bridge`):

```
modbridge-bridge [--control-pipe <nome>] [--control-tcp <host:porta>] [--no-control-pipe]
                 [--gamelink <host:porta>] [--mock] [--no-prompt] [--no-media] [--no-slow-log]
                 [--log-level <error|warn|info|debug|trace>]
modbridge setup gamepad [--yes]
modbridge status [--control <pipe://nome|tcp://host:porta>]
modbridge medir [--segundos <n>] [--json] [--ao-vivo] [--guardar] [--sem-placa] [--pid <pid>]... [--control <...>]
```

- `include_entity_updates = true` em `Subscribe` entrega `entity.updated` mesmo que `types` não o
  liste.
- `--mock` cria a sessão `mock-1` (adaptador mock em processo) logo ao iniciar.
- `--no-prompt` nunca pergunta nada no console (testes/CI). `--no-media` não inicializa o mb-media
  (Input/Media respondem `UNAVAILABLE`).
- `--no-slow-log` não grava o registro dos quadros lentos (§29).
- Quando todos os listeners estiverem abertos, o bridge escreve **uma** linha no stdout e dá flush:
  `MODBRIDGE_READY control_pipe=<nome ou -> control_tcp=<host:porta> gamelink=<host:porta>`
  (portas reais, mesmo quando pedidas como `:0`). Os testes esperam essa linha.
- Fechar o stdin não encerra o bridge; Ctrl+C encerra limpo (Goodbye para os shims).

Identificadores:
- Rust: crates `mb-proto` (módulo `mb_proto::v1` reexporta `modbridge.v1`), `mb-core`, `mb-gamelink`,
  `mb-server`, `mb-media`, `mb-loader`, `mb-adapter-mock`,
  `mb-adapter-vrchat`, `modbridge-bridge-app` (todo jogo que chega por conector, §28, usa o `GenericAdapter`); `mb-shim` (cliente Game Link dos shims
  nativos, staticlib com API C em `bridge/crates/mb-shim/include/mb_shim.h`; versão própria, 0.5.0).
- Java: pacote `com.evmach.modbridge`, mod id `modbridge`, protos em `com.evmach.modbridge.protocol.v1`.
- C#: namespaces `ModBridge.Protocol.V1` (gerado), `ModBridge.Sdk`, `ModBridge.Scripting`, `ModBridge.Host`,
  `ModBridge.Llm` (cliente do motor; gerado: `MotorLlm.Protocolo.V1`) e `ModBridge.Ai` (camada de IA).
- Versão do protocolo: `1.7` (`major = 1`, `minor = 7`; 1.1 acrescenta `CapabilitiesUpdate`, §13; 1.2, parâmetros de entidade, §14; 1.3, inventário do protagonista e mira suave, §16; 1.4, equipamento, inventário e mineração do companheiro, §17; 1.5, nome do companheiro, §18; 1.6, parceiro autônomo e aparência, §19; 1.7, piloto automático do protagonista, §20). O bridge aceita shims 1.0 a 1.7. Versão dos componentes: `0.3.7`.

## 4. Capacidades

Nomes fixos (versão 1). O shim declara as suas no `Hello`; o bridge soma as próprias.
O core rejeita com `UNIMPLEMENTED` um comando cuja capacidade a sessão não declarou.

| Capacidade | RPCs / uso |
| --- | --- |
| `player.query` | Player.GetPlayers |
| `player.movement` | Player.SetMovement |
| `player.look` | Player.Look (params: `convention`; 1.3: `duration_ms`, mira suave — §16) |
| `player.jump` | Player.Jump |
| `player.teleport` | Player.Teleport |
| `player.use_item` | Player.UseItem |
| `player.attack` | Player.Attack |
| `player.chat` | Player.Chat |
| `player.inventory` | Player.GetInventory (1.3, §16) |
| `player.equip` | Player.SelectSlot, Player.SwapHands (1.3, §16) |
| `player.autopilot` | Player.Task com `walk`, `mine_block`, `place`, `eat`, `collect` e `stop`; eventos player.task_progress e player.task_finished (1.7, §20) |
| `player.tasks` | Player.Task com `path`, `craft`, `smelt` e `stop` (1.7, §20; o `scan` foi aposentado no 1.8, §21) |
| `world.query` | World.GetWorld |
| `world.time` | World.SetTime |
| `world.weather` | World.SetWeather |
| `world.block` | World.SetBlock |
| `world.blocks` | World.GetBlocks (1.8, §21) |
| `world.spawn` | World.SpawnEntity |
| `world.despawn` | World.Despawn |
| `npc.query` | Npc.ListNpcs, Npc.GetNpc |
| `npc.goals` | goals de IA em EntityState.goals e evento entity.goal_changed |
| `npc.move_to` | Npc.MoveTo |
| `npc.follow` | Npc.Follow |
| `npc.attack` | Npc.AttackTarget |
| `npc.look_at` | Npc.LookAt |
| `npc.animation` | Npc.PlayAnimation |
| `npc.say` | Npc.Say |
| `companion.spawn` | Companion.SpawnCompanion, ListCompanions, DespawnCompanion |
| `companion.control` | Companion.ControlCompanion (menos as ações `equip`, `craft`, `place`, `break_block` e as aposentadas; inclui o `rename`, 1.5, a `expression`, 1.6, e o `walk`, 1.8) |
| `companion.inventory` | Companion.GetCompanionInventory e a ação `equip` do ControlCompanion (1.4, §17) |
| `companion.dig` | A ação `break_block` do ControlCompanion (1.8, §21) |
| `companion.craft` | As ações `craft` e `place` do ControlCompanion (1.6, §19) |
| `companion.voice` | A ação `voice` do ControlCompanion (1.10, §25) |
| `coop.pose` · `coop.puppet` · `coop.combat` | Coop.Control: poses, bonecos e portas, vida e loot (1.11, §26) |
| `coop.progress` | Coop.Control: `progress_watch` e `progress_apply`; evento coop.progress (1.15, §26.8) |
| `coop.invite` | Coop.Control: `invite` (§26.10) |
| `coop.menu` | Coop.Control: `menu`; evento coop.menu (§26.14) |
| `vr.status` · `vr.pose` · `vr.input` · `vr.haptics` | Vr.*: estado, cabeça e mãos, botões, vibração (1.13, §27) |
| `vr.gesture` | evento vr.gesture (1.13, §27) |
| `vr.rules` | Vr.SetRules, ClearRules e GetRules; evento vr.rule (1.14, §27.6). `params`: `actions` (lista) e `gestures` (mapa do gesto padrão para a ação dele) |
| `companion.mine` | **Aposentada no 1.8** (não é mais declarada; era a ação `mine`, 1.4, §17) |
| `companion.explore` | **Aposentada no 1.8** (não é mais declarada; eram `explore`, `obtain` e `staircase`, 1.6, §19) |
| `perception.vision` | Perception.GetPerception (seen), SetPerceptionParams |
| `perception.hearing` | Perception.GetPerception (heard) |
| `events.entity` | eventos entity.* |
| `events.perception` | evento perception.changed |
| `events.companion` | eventos companion.interact, companion.action_finished, companion.item_received (1.4), companion.task_progress, companion.healed, companion.shutdown e companion.rebooted (1.6) |
| `input.keyboard` · `input.mouse` · `input.gamepad` | Input.* (bridge, independe do jogo) |
| `media.screen` · `media.audio` | Media.* (bridge, independe do jogo) |

`Session.*`, `Events.Subscribe`, `Input.GetInputStatus` e `Media.GetMediaStatus` não exigem
capacidade. `GetPerception` exige `perception.vision` ou `perception.hearing`; o `stop` do `Player.Task` exige
`player.autopilot` ou `player.tasks` (§20). As ações aposentadas no 1.8 (`mine`, `explore`, `obtain`, `staircase`,
`scan`) sempre dão `UNIMPLEMENTED` (§21.5).
`GetCapabilities` com `session` vazio e nenhuma sessão conectada devolve só as capacidades do
bridge (`input.*`, `media.*`), para que input e mídia possam ser descobertos sem jogo.

Eventos e capacidades: `events.entity` cobre `entity.*` e `player.chat`; `perception.hearing`
cobre `sound.played`; `events.perception` cobre `perception.changed`; `events.companion` cobre
`companion.*`; `player.autopilot` cobre `player.task_progress` e `player.task_finished` (1.7).

Capacidade exigida × sessão:
- a sessão (união dos links conectados) declara a capacidade → o comando segue;
- não declara agora, mas já declarou nesta sessão, ou o lado que a implementa não está conectado, ou o adaptador do jogo a declara →
  `UNAVAILABLE` (temporário; ex.: lado cliente do Minecraft fora de um mundo);
- nada disso → `UNIMPLEMENTED`.

## 5. Eventos

| Tipo | Origem | Conteúdo |
| --- | --- | --- |
| `session.opened` / `session.closed` | bridge | data: `game`, `reason` |
| `session.capabilities_changed` | bridge | data: `added`, `removed` (listas), `reason`, `game` — emitido quando o conjunto de capacidades da sessão muda (`CapabilitiesUpdate` de um link, ou um lado entrando/saindo de uma sessão que continua aberta) |
| `entity.spawned` | shim | payload `entity` |
| `entity.removed` | shim | source |
| `entity.died` | shim | source = quem morreu, target = quem matou; data: `cause` (opcionais: `type` = tipo de quem morreu, `killer_type`) |
| `entity.damaged` | shim | source = atingido, target = atacante; data: `amount`, `cause` (opcionais: `type` = tipo do atingido, `attacker_type`) |
| `entity.target_changed` | shim | source = NPC, target = novo alvo (vazio = nenhum); data opcionais: `type` (do NPC), `target_type` |
| `entity.goal_changed` | shim | source = NPC; data: `goal`, `running` (bool), `priority` |
| `entity.updated` | bridge (opt-in `include_entity_updates`) | payload `entity` |
| `player.chat` | shim | source = remetente; data: `message` |
| `sound.played` | shim | source = emissor (se houver); data: `sound`, `position` (vec3), `volume`, `category` |
| `perception.changed` | shim | source = observador; payload `perception`; data: `gained_seen`, `lost_seen`, `heard` (listas de IDs/sons) |
| `companion.interact` | shim | source = jogador, target = companheiro; data: `hand`, `item`, `sneaking` |
| `companion.action_finished` | shim | source = companheiro; data: `action`, `success`, `reason` (na falha); com `action = "mine"` (1.4): `mined`, `items` e, na falha, `needed` (§17.5); 1.6: `craft` → `crafted`/`missing`, `explore` → `found`/`best_kind`/`visible_targets`, `obtain` → `obtained`/`extras`/`steps`, `staircase` → `dug`/`depth` (`mine` e as três da 1.6 aposentadas no 1.8); `reason = "shutdown"` se ele desligou (§19.4); 1.8: `break_block` → `block`/`position`/`drop`/`collected`/`tool`, `walk` → `position`/`reached`/`points` (§21.3) |
| `companion.item_received` | shim | (1.4) source = quem deu, target = companheiro; data: `item`, `count`, `from`, `source` (`click`/`thrown`), `slot`, `equipped` (§17.3) |
| `companion.task_progress` | shim | (1.6) source = companheiro; data: `action`, `step`, `detail`, `progress` (§19.5) |
| `companion.healed` | shim | (1.6) source = companheiro; data: `item`, `amount`, `health`, `source` (`given`/`backpack`) (§19.7) |
| `companion.shutdown` | shim | (1.6) source = companheiro; data: `cause` (§19.8) |
| `companion.rebooted` | shim | (1.6) source = companheiro; data: `health` (§19.8) |
| `player.task_progress` | shim | (1.7) source = jogador; data: `action`, `step`, `detail`, `progress` (§20.5) |
| `player.task_finished` | shim | (1.7) source = jogador; data: `action`, `success`, `reason` (na falha) e os dados da ação (§20.5) |
| `host.work_finished` / `host.work_progress` | **host** (sintético, não passa pelo bridge) | (1.8) trabalhos de `ModBridge.Voxels`: `action`, `success`, `reason`, `message`, `count`, `elapsed_ms`, `cancelled` / `action`, `detail`, `progress` (§21.7) |

Eventos `coop.*` (1.11; `coop.progress`, 1.15; só com a sala aberta): §26.4. Evento `vr.gesture` (1.13): §27.4. Evento `vr.rule` (1.14): §27.6.
Evento `performance.frames` (só para quem assina por este nome exato): §29.

`timestamp_ms` é Unix epoch em ms. O filtro de `Subscribe` aceita prefixo com `*` (`entity.*`).

## 6. Game Link: regras de conexão

- Framing: varint length-delimited (Java `writeDelimitedTo`/`parseDelimitedFrom`; Rust
  `prost::Message::encode_length_delimited` + decodificador próprio sobre o stream).
- A primeira mensagem do shim deve ser `Hello` em até 5 s; senão o bridge fecha.
- `HelloAck`: `heartbeat_interval_ms = 1000`, `link_timeout_ms = 5000`.
  `major` diferente de 1 → `accepted = false`, `reason` explica, conexão fechada.
- Sessão = (`game`, `instance_id`). Primeira conexão cria a sessão (`session_id` = `"<game>-<n>"`,
  ex.: `minecraft-1`); conexões seguintes com o mesmo par entram como novos lados (links).
  A sessão fecha quando o último link cai.
- Comandos: o bridge escolhe o link pelo adaptador (`GameAdapter::route`). Timeout padrão de
  comando: 2000 ms (`Command.timeout_ms`); expirado → `DEADLINE_EXCEEDED` no host.
- O shim nunca bloqueia a thread do jogo: rede em thread própria, comandos numa fila
  consumida no tick, envio por fila de saída.
- Reconexão do shim: backoff 500 ms, 1 s, 2 s, 4 s, 5 s (máximo), indefinidamente.
- O shim manda `TickSnapshot` só quando há algo (entidade alterada, mundo alterado ou evento);
  sempre manda o primeiro com `full = true`, e outro completo após `ResyncRequest`.

### Minecraft: lados

O mod abre duas conexões com o mesmo `instance_id` (UUID gerado uma vez por JVM):
- `SIDE_CLIENT` (entrypoint client, quando há `LocalPlayer` num mundo): capacidades
  `player.movement`, `player.look`, `player.jump`, `player.use_item`, `player.attack`, `player.chat` e, desde a 1.3,
  `player.inventory` e `player.equip`; desde a 1.7, `player.autopilot`.
- `SIDE_SERVER` (entrypoint main, quando um `MinecraftServer` inicia, integrado ou dedicado):
  todas as demais (`player.query`, `player.teleport`, `player.tasks` (1.7), `world.*`, `npc.*`, `companion.*`,
  `perception.*`, `events.*`).

O adaptador Rust `minecraft` roteia: `set_movement`, `look`, `jump`, `use_item`, `attack`, `chat`,
`get_inventory`, `select_slot`, `swap_hands` → link cliente; todo o resto → link servidor. Lado ausente →
`UNAVAILABLE`. Protocolo 1.7: o `player_task` vai pela ação — `walk`, `mine_block`, `place`, `eat`, `collect` → link
cliente; `path`, `craft`, `smelt`, `scan` → link servidor (ou o cliente em relé); `stop` → todos os links que declaram
`player.autopilot` ou `player.tasks` (§20.2).

O lado cliente não acompanha entidades e não manda `TickSnapshot` (o estado vem todo do lado
servidor). O estado da sessão no bridge é guardado por link, então um snapshot completo de um
lado nunca apaga as entidades do outro. O bridge só pede `ResyncRequest` quando recebe um delta
antes do primeiro snapshot completo do link ou quando `seq` volta para trás; buracos em `seq` são
normais.

## 7. Mapeamento de erros

| ResultCode | gRPC |
| --- | --- |
| OK | OK |
| ERROR | INTERNAL |
| NOT_FOUND | NOT_FOUND |
| UNSUPPORTED | UNIMPLEMENTED |
| INVALID_ARGUMENT | INVALID_ARGUMENT |
| TIMEOUT | DEADLINE_EXCEEDED |
| UNAVAILABLE | UNAVAILABLE |

Sessão inexistente → `NOT_FOUND`; `session` vazio com 0 ou 2+ sessões → `FAILED_PRECONDITION`;
capacidade não declarada → `UNIMPLEMENTED`.

## 8. Memória compartilhada (mb-media e os jogos escrevem, ModBridge.Sdk lê)

Todos os inteiros são little-endian. Os mapeamentos são criados pelo bridge com
`CreateFileMappingW(INVALID_HANDLE_VALUE, ...)` e abertos pelo SDK com
`MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read)`.

### 8.1 Frames — `Local\ModBridge.Frames`

Cabeçalho global (64 bytes):

| Offset | Tipo | Campo |
| --- | --- | --- |
| 0 | u32 | magic `0x5246424D` ("MBFR") |
| 4 | u32 | versão do layout = 1 |
| 8 | u32 | slot_count (3) |
| 12 | u32 | slot_size (bytes de dados por slot) |
| 16 | u64 | write_seq (último quadro publicado; 0 = nenhum) |
| 24 | u32 | latest_slot (índice do slot com write_seq) |
| 28 | u32 | reservado |
| 32 | 32 bytes | reservado |

Depois, `slot_count` cabeçalhos de slot de 64 bytes cada (a partir do offset 64):

| Offset no slot | Tipo | Campo |
| --- | --- | --- |
| 0 | u64 | seq (0 = sendo escrito) |
| 8 | i64 | timestamp_us (Unix epoch, µs) |
| 16 | u32 | width |
| 20 | u32 | height |
| 24 | u32 | stride (bytes por linha) |
| 28 | u32 | format (1 = BGRA8) |
| 32 | u32 | data_len |
| 36 | 28 bytes | reservado |

Dados do slot `i` em `64 + slot_count*64 + i*slot_size`.
Escrita: escolhe o slot `(latest_slot + 1) % slot_count`, grava `seq = 0`, copia os dados e os
campos, grava `seq = N` (release), depois `latest_slot = i` e `write_seq = N` (release).
Leitura: lê `write_seq = N` e `latest_slot = i`; se `slot[i].seq != N`, tenta de novo; copia os dados;
confere `slot[i].seq == N` de novo (se mudou, descarta e tenta de novo).
Tamanho padrão do slot: 1280*720*4. Se o quadro reduzido não couber, o bridge recria o
mapeamento (o SDK detecta pela mudança de `slot_size` e reabre).

### 8.2 Áudio — `Local\ModBridge.Audio`

Cabeçalho (64 bytes):

| Offset | Tipo | Campo |
| --- | --- | --- |
| 0 | u32 | magic `0x5541424D` ("MBAU") |
| 4 | u32 | versão do layout = 1 |
| 8 | u32 | sample_rate |
| 12 | u16 | channels |
| 14 | u16 | format (1 = f32le, 2 = s16le) |
| 16 | u32 | capacity (bytes; potência de 2; padrão 4 s de áudio arredondado) |
| 20 | u32 | reservado |
| 24 | u64 | write_pos (total de bytes já escritos, monotônico) |
| 32 | i64 | last_write_us (Unix epoch, µs) |
| 40 | 24 bytes | reservado |

Dados em `64 .. 64 + capacity`, buffer circular: byte `k` do fluxo fica em `64 + (k % capacity)`.
Escrita: copia os bytes e depois publica `write_pos` (release). Leitura: o leitor guarda seu
`read_pos`; se `write_pos - read_pos > capacity`, houve overrun e ele pula para
`write_pos - capacity`. Escritas sempre em múltiplos do tamanho de um quadro de áudio
(`channels * bytes_por_amostra`).

### 8.3 Estado do jogo — `Local\ModBridge.State.<instance_id>` (protocolo 1.12)

Quem escreve é o shim, dentro do jogo (`mb-shim`, `state_shm.rs`; no Minecraft, `StateMemory.java`, com o mesmo formato); quem lê é o
SDK (`session.Live`). Um mapeamento por sessão,
criado no primeiro estado completo, com a permissão padrão de `Local\`. Eventos **não** passam por aqui. Sem mapeamento (shim
antigo, jogo em outro PC, estado maior que o slot), `Live.Read()` devolve nulo e o script usa `session.Player`/`session.Npcs`.

| Offset | Tipo | Campo |
| --- | --- | --- |
| 0 | u32 | magic `0x5453424D` ("MBST"), gravado por último na criação |
| 4 | u32 | versão do layout = 1 |
| 8 | u32 | slot_count (3) |
| 12 | u32 | slot_size (1 MiB) |
| 16 | u64 | write_seq (último estado publicado; 0 = nenhum) |
| 24 | u32 | latest_slot |
| 28 | u32 | pid do jogo |
| 32 | i64 | valid_us: última vez que o jogo conferiu o estado (Unix epoch, µs); 0 = não vale (conexão caiu ou jogo fechou) |
| 40 | u32 | vr_offset (1.13): onde começa a área do VR; 0 = o jogo não publica VR |
| 44 | 20 bytes | reservado |

Cabeçalhos de slot (64 bytes cada, a partir do offset 64):

| Offset no slot | Tipo | Campo |
| --- | --- | --- |
| 0 | u64 | seq (0 = sendo escrito) |
| 8 | i64 | captured_us |
| 16 | i64 | published_us |
| 24 | u32 | data_len |
| 28 | u32 | capture_cost_us |
| 32 | 32 bytes | reservado |

Dados do slot `i` em `64 + slot_count*64 + i*slot_size`: um `TickSnapshot` em protobuf, sempre `full` e sem eventos, com os deltas
já juntados. A escrita segue a ordem de §8.1, com o slot `seq % slot_count`. Leitura: copia o `latest_slot` e confere que o `seq`
dele não mudou; se mudou, tenta de novo. O jogo nunca espera pelo leitor. O SDK recusa estado com `valid_us` de mais de 1 s.

Quando o jogo confere o estado e nada mudou, só `valid_us` anda (`mb_shim_state_unchanged`).

**Área do VR** (1.13), depois do estado, no mesmo mapeamento: outro cabeçalho e outros três slots com o mesmo formato, em posições
contadas a partir de `vr_offset`, com `slot_size` de 4096 e um `VrFrame` (§27) no lugar do `TickSnapshot`. O layout do estado não
mudou: quem não conhece o VR ignora o resto. As duas áreas são escritas de forma independente: o quadro de VR nunca espera a
gravação do estado. Se o VR começar antes do primeiro estado, o mapeamento nasce com `write_seq` 0 no estado. Quem lê: `session.Vr`.

## 9. ViGEmBus (controle virtual)

- Detecção: serviço `ViGEmBus` registrado (SCM `OpenServiceW`, ou chave
  `HKLM\SYSTEM\CurrentControlSet\Services\ViGEmBus`) e em execução, mais a versão do arquivo do
  driver (`ImagePath`) ≥ 1.17. O teste definitivo é conectar com `vigem-client`.
- Primeira execução do bridge sem o driver: se houver console interativo e ninguém respondeu
  antes, pergunta "Instalar o driver ViGEmBus para o controle virtual? [s/N]". A resposta fica
  em `bridge.json` (`gamepad.decision`: `accepted` | `declined`). Sem console (ou
  `--no-prompt`), não pergunta.
- Aceite: usa o instalador oficial — primeiro uma cópia local (`MODBRIDGE_VIGEM_INSTALLER`, ou `drivers/` ao lado
  do executável do bridge ou na pasta acima dele: o `ModBridge.exe` leva a cópia em `drivers/`), senão baixa
  `https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe` —
  para `%LOCALAPPDATA%\ModBridge\downloads\` (ou `MODBRIDGE_HOME\downloads\`), confere SHA-256
  `89220a7865076b342892f98865f3499fb7c4cfd673159e89d352c360fd014c6a` e a assinatura Authenticode
  (assinante "Nefarius Software Solutions e.U."), executa com elevação (`ShellExecuteExW` com verbo
  `runas`), espera terminar e detecta de novo.
- Recusa ou falha: só a capacidade `input.gamepad` fica desativada; o motivo vai para o log e
  para `InputStatus.gamepad_reason`. Instalar depois: `modbridge setup gamepad`.

## 10. Interfaces internas

### 10.1 Rust: `mb-media` → usado por `mb-server` e `bridge-app`

```rust
// crate mb_media
pub struct MediaConfig { pub interactive: bool, pub home_dir: std::path::PathBuf }
pub enum MediaError { Unavailable(String), InvalidArgument(String), Unsupported(String), Failed(String) }
// impl std::error::Error + Display (thiserror).

pub struct Media { /* ... */ }            // Send + Sync, compartilhado via Arc
impl Media {
    pub fn new(config: MediaConfig) -> Self;
    /// Roda a detecção do ViGEmBus (e o prompt de primeira execução, se interactive).
    pub async fn init(&self);
    /// Capacidades disponíveis agora: "input.keyboard", "input.mouse", "input.gamepad" (se o driver
    /// estiver ok), "media.screen", "media.audio".
    pub fn capabilities(&self) -> Vec<mb_proto::v1::Capability>;
    pub fn input_status(&self) -> mb_proto::v1::InputStatus;
    pub async fn send_keys(&self, req: mb_proto::v1::SendKeysRequest) -> Result<(), MediaError>;
    pub async fn send_mouse(&self, req: mb_proto::v1::SendMouseRequest) -> Result<(), MediaError>;
    pub async fn send_gamepad(&self, req: mb_proto::v1::SendGamepadRequest) -> Result<(), MediaError>;
    /// `target_pid`: preenchido pelo mb-server a partir da sessão (SessionInfo.process_id)
    /// quando `req.session` não é vazio.
    pub async fn start_screen_capture(&self, req: mb_proto::v1::StartScreenCaptureRequest, target_pid: Option<u32>) -> Result<mb_proto::v1::MediaStatus, MediaError>;
    pub async fn stop_screen_capture(&self) -> Result<mb_proto::v1::MediaStatus, MediaError>;
    pub async fn capture_frame(&self, req: mb_proto::v1::CaptureFrameRequest) -> Result<mb_proto::v1::CaptureFrameResponse, MediaError>;
    pub async fn start_audio_capture(&self, req: mb_proto::v1::StartAudioCaptureRequest, target_pid: Option<u32>) -> Result<mb_proto::v1::MediaStatus, MediaError>;
    pub async fn stop_audio_capture(&self) -> Result<mb_proto::v1::MediaStatus, MediaError>;
    pub fn media_status(&self) -> mb_proto::v1::MediaStatus;
}

pub mod gamepad_setup {
    /// Implementa `modbridge setup gamepad`: detecta, baixa, confere, instala com elevação e
    /// detecta de novo. Grava a decisão em bridge.json. Retorna Ok(versão do driver).
    pub async fn run_setup(home_dir: &std::path::Path, assume_yes: bool) -> Result<String, crate::MediaError>;
    pub fn detect() -> DriverStatus;      // DriverStatus { installed: bool, running: bool, version: Option<String>, reason: String }
}
```

Ferramentas de mídia (§15), acrescentadas depois: `capture_screenshot(req, target_pid)`,
`start_audio_clips(req, target_pid)`, `stop_audio_clips()`, `start_video_clips(req, target_pid)`,
`stop_video_clips()`, `save_replay(req)`, `media_tools_status()` e `subscribe_media_events()` →
`broadcast::Receiver<MediaEvent>` (`MediaEvent { kind, session, timestamp_ms, data }`, com `into_event()`
para o `Event` do protocolo; o `mb-server` repassa ao barramento de eventos do core).

Mapeamento de `MediaError` em `mb-server`: Unavailable → UNAVAILABLE, InvalidArgument →
INVALID_ARGUMENT, Unsupported → UNIMPLEMENTED, Failed → INTERNAL. Em plataformas não
Windows, o crate compila e devolve `Unsupported`.

### 10.2 Java: mod Fabric (parte "núcleo" ↔ parte "features")

O mod é escrito em duas partes. A parte **núcleo** (link, entrypoints, jogador, mundo, NPCs,
snapshots, eventos de entidade) expõe estas classes, que a parte **features** (companheiro e
percepção) usa. Assinaturas exatas:

```java
package com.evmach.modbridge.server;

/** Aplica um comando no servidor, sempre na thread do servidor, durante o tick. */
@FunctionalInterface
public interface ServerCommandHandler {
    CommandResult handle(net.minecraft.server.MinecraftServer server, Command command) throws Exception;
}

public final class ServerCommandRouter {
    public static void register(Command.OpCase op, ServerCommandHandler handler);
}

public final class ServerEvents {
    /** Enfileira um evento para o próximo TickSnapshot. Seguro em qualquer thread. */
    public static void emit(Event.Builder event);
}

public final class EntityMapper {
    public static EntityRef ref(net.minecraft.world.entity.Entity entity);
    public static EntityState state(net.minecraft.world.entity.Entity entity, boolean includeGoals);
    /** Procura por UUID (string) em todos os níveis do servidor. */
    public static net.minecraft.world.entity.Entity find(net.minecraft.server.MinecraftServer server, String id);
    public static net.minecraft.world.phys.Vec3 toVec3(com.evmach.modbridge.protocol.v1.Vec3 v);
    public static com.evmach.modbridge.protocol.v1.Vec3 fromVec3(net.minecraft.world.phys.Vec3 v);
}

public final class Results {
    public static CommandResult ok(CommandReply reply);
    public static CommandResult ok(EntityState entity);
    public static CommandResult okPerception(PerceptionReport report);
    public static CommandResult okCompanions(ListCompanionsResponse list);
    public static CommandResult error(ResultCode code, String message);
}
```

(`Command`, `CommandResult`, `Event`, `EntityRef`, `EntityState`, `CommandReply`, `ResultCode`,
`PerceptionReport`, `ListCompanionsResponse` vêm de `com.evmach.modbridge.protocol.v1`.
O `request_id` do resultado é preenchido pelo roteador; o handler não precisa.)

A parte **features** entrega estas classes, chamadas pelo núcleo:

```java
package com.evmach.modbridge.features;
public final class Features {
    /** Chamado no ModInitializer.onInitialize: registra a entidade, atributos e handlers. */
    public static void init();
    /** Chamado a cada tick do servidor (fim do tick), na thread do servidor. */
    public static void onServerTick(net.minecraft.server.MinecraftServer server);
    /** Chamado quando o servidor para (limpa estado). */
    public static void onServerStopped();
}

package com.evmach.modbridge.features.client;
public final class FeaturesClient {
    /** Chamado no ClientModInitializer.onInitializeClient: renderer e camada de modelo. */
    public static void init();
}
```

Configs de mixin: o núcleo usa `modbridge.mixins.json` (pacote `com.evmach.modbridge.mixin`) e
`modbridge.client.mixins.json` (pacote `com.evmach.modbridge.client.mixin`); as features usam
`modbridge.features.mixins.json` (pacote `com.evmach.modbridge.features.mixin`) e
`modbridge.features.client.mixins.json` (pacote `com.evmach.modbridge.features.client.mixin`).
O núcleo é dono do `fabric.mod.json` e lista as quatro configs.

Entidades que controlam a própria animação implementam `com.evmach.modbridge.server.AnimatedEntity`
(`String modbridgeAnimation()`); o `EntityMapper` usa esse valor em `EntityState.animation` quando
não há animação genérica ativa (o companheiro implementa).

O núcleo marca com a tag `"companion"` (e não `"npc"`) entidades do tipo `modbridge:companion`,
e as exclui de `ListNpcs`. As features tratam `spawn_companion`, `list_companions`,
`control_companion`, `despawn_companion`, `get_perception` e `set_perception_params`.

## 11. Convenções

- Os números de fase dos TODO: 0 a 7, a base e o Minecraft; 8, Skyrim; 9, Baldur's Gate 3; 10, The Witcher 3;
  11, Cyberpunk 2077; 12, Dark Souls III.
- TODO sempre no formato `TODO(fase-N, jogo): descrição` (jogo: `comum`, `minecraft`, `skyrim`,
  `bg3`, `witcher3`, `cyberpunk`, `darksouls3`).
- Nenhum nome, tipo ou constante do Minecraft em `mb-core`, `mb-server`, nos protos ou no
  `ModBridge.Sdk`.
- Logs: Rust via `tracing`; Java via `org.slf4j.Logger` (Minecraft já traz SLF4J) com prefixo
  `[ModBridge]`; C# via `Microsoft.Extensions.Logging` ou console.

## 12. Coordenadas, convenções e valores zero

- `Vec3` usa as coordenadas nativas do jogo, em metros. O shim declara o eixo vertical em
  `params["up_axis"]` da capacidade `world.query` (`"y"` no Minecraft e no mock; `"z"` previsto
  para Witcher 3 e Cyberpunk). Scripts que precisam de "para cima" leem esse valor.
- `WorldState.time_of_day_ms` conta a partir do início do dia **do jogo**. A hora de relógio em que ele começa vai em
  `params["day_start_hour"]` de `world.query` (Minecraft: `6`, o nascer do sol; ausente = 0, meia-noite). O contexto
  da IA (`GameContextBuilder`) usa esse valor para escrever `hh:mm`.
- `Rotation` está em graus na convenção do jogo; o shim a descreve em `params["convention"]`
  (e opcionalmente `params["description"]`) da capacidade `player.look`.
- Campos numéricos com valor 0 significam "padrão do jogo":
  - `speed` (MoveTo, Follow, CompanionMoveTo, CompanionFollow) 0 → 1,0 (velocidade normal);
  - `duration_ms` (SetMovement, PlayAnimation, CompanionPlayAnimation) 0 → até o próximo comando
    ou a duração natural da animação; `SetWeather.duration_ms` 0 → duração padrão do jogo;
  - `ListNpcs.limit` 0 → sem limite; `radius_m` 0 → sem filtro de raio (ListNpcs) ou raio padrão
    do jogo (Say, CompanionSay, CompanionPickUp);
  - `PerceptionParams`: campo ≤ 0 mantém o valor anterior; padrões iniciais fov 120°, visão 24 m,
    audição 16 m, `occlusion = true`, limiar 0,05. `occlusion` é sempre aplicado como enviado.
- `GetPerception` com `observer_id` vazio usa o jogador principal da sessão.
- Exceção (1.3): `LookRequest.duration_ms` é `optional` — **ausente** = giro automático; `0` = instantâneo (§16.3).

## 13. Minecraft multiplayer (protocolo 1.1)

Decisões do usuário (2026-12-19): **o mesmo `.jar`** serve cliente e servidor; num servidor com o
ModBridge, **cada jogador**, a partir do seu PC e do seu `ModBridge.exe`, cria e controla as
**próprias** entidades (companheiro "player 2", NPCs), visíveis para os outros; **controlar o
próprio personagem nunca é bloqueado**; jogadores **sem o mod podem entrar** (o companheiro fica
oculto para eles); política padrão **"o dono controla o que é seu"**; scripts de cada jogador só
**leem o que o jogador já enxerga**.

### 13.1 Protocolo 1.1 (aditivo)

- `PROTOCOL_MINOR = 1` (Rust e Java). Bridge 1.1 aceita shims 1.0 e 1.1 (mesmo `major`).
- `ShimMessage.capabilities` (`CapabilitiesUpdate`): o shim substitui as capacidades do link. O
  core recalcula as capacidades da sessão e emite o evento **`session.capabilities_changed`**
  (data: `added`, `removed` como listas, `reason`). O SDK atualiza `GameSession.Capabilities` ao
  receber esse evento (ou ao chamar `RefreshAsync`).
- Roteamento com preferência: `RouteTarget::Prefer(Side)` no `mb-core` — usa o link desse lado se
  existir; senão, qualquer link conectado que tenha declarado a capacidade exigida pela operação;
  senão `UNAVAILABLE`. O adaptador `minecraft` usa `Prefer(Server)` para as operações de servidor e
  `Side(Client)` para as de cliente.

### 13.2 Sessões possíveis no Minecraft

| Cenário | Links na sessão do PC | Operações de servidor |
| --- | --- | --- |
| Singleplayer / LAN aberto por você | cliente + servidor integrado | link servidor (acesso total, como hoje) |
| Servidor dedicado (o `ModBridge.exe` do dono do servidor) | servidor | link servidor (acesso total = admin) |
| Você entrou num servidor remoto **com** ModBridge | cliente | **relé**: link cliente → pacote → mod do servidor (com permissões) |
| Você entrou num servidor **sem** ModBridge (ou vanilla) | cliente | nenhuma: só as capacidades de cliente |

No relé, o lado cliente declara, via `CapabilitiesUpdate`, as capacidades de cliente **mais** as que
o servidor concedeu ao jogador (`hello_ack` do canal, abaixo). Ao sair do servidor, volta só às de
cliente.

### 13.3 Canal de rede do mod (sem Fabric API)

- Payloads próprios do Minecraft (custom payload), id `modbridge:link`, corpo = protobuf
  `modbridge.v1.McRelay` (definido em `proto/modbridge/v1/mcrelay.proto`, só do Minecraft — não é
  parte do protocolo genérico; o bridge Rust e o SDK C# não o compilam) com `oneof`:
  `McClientHello`, `McServerHelloAck`, `McRelayCommand` (o `Command` genérico + `relay_id`),
  `McRelayResult` (`CommandResult` + `relay_id`), `McRelayEvents` (lista de `Event`),
  `McPermissionsChanged`, `McOwnedEntities` (quais entidades são do jogador) e `McClientState`.
- Registro do payload nos codecs de clientbound/serverbound **por mixin** (funciona com e sem Fabric
  API presente). Servidor sem o mod ignora o payload; cliente sem o mod nunca recebe nada.
- Handshake: ao entrar no mundo, o cliente com mod manda `ClientHello` (versão do protocolo, versão
  do mod, id numérico local de `modbridge:companion`); o servidor responde `ServerHelloAck`
  (permissões concedidas, capacidades, limites, se o id do companheiro bate). Id diferente e sem
  Fabric API (que sincroniza registros) → o servidor trata o cliente como **sem mod** para o
  companheiro (não o envia) e avisa no chat.

### 13.4 Permissões (servidor) — `config/modbridge-server.json`

```json
{
  "formatVersion": 1,
  "policy": "owner",
  "opLevelForGlobal": 2,
  "maxCompanionsPerPlayer": 2,
  "maxNpcsPerPlayer": 10,
  "readScope": "tracked",
  "hideCompanionFromVanillaClients": true,
  "companionMine": true,
  "companionVoice": true,
  "grant": { "NomeOuUUID": ["world", "npc.any"] },
  "deny":  { "NomeOuUUID": ["companion"] }
}
```

- Grupos: `self` (o próprio personagem: andar, olhar, pular, usar, atacar, chat e, desde a 1.3, ler o
  inventário e trocar o item da mão — sempre concedido, não pode ser negado; **teleportar a si mesmo não entra**: exige `world`), `companion`
  (criar/controlar/remover os próprios companheiros e, desde a 1.4, ler o inventário deles e equipá-los),
  `companion.mine` (1.4: minerar com os próprios companheiros — §17.6; 1.8: libera `companion.dig` e `companion.craft`,
  §21.4), `companion.voice` (1.10: a voz dos próprios companheiros para quem está perto, §25), `npc.own` (criar NPCs e controlar os que
  criou), `npc.any` (controlar qualquer NPC), `world` (hora, clima, blocos, remover entidades dos
  outros, spawn sem dono), `player.others` (teleportar outros jogadores), `read.all` (ler além do
  rastreado).
- `policy`: `owner` (padrão: todos têm `self`, `companion`, `companion.mine` (1.4), `companion.voice` (1.10), `npc.own`; ops com nível ≥
  `opLevelForGlobal` têm tudo), `ops-only` (todos só `self`; ops tudo), `everyone` (todos tudo).
  `grant`/`deny` ajustam por jogador.
- `companionMine` (1.4, padrão `true`): o grupo `companion.mine` vem junto com `companion` nos grupos base da
  `policy`; `false` desliga para todos (só quem tiver `companion.mine` em `grant` continua) — §17.6.
- `companionVoice` (1.10, padrão `true`): o mesmo para o grupo `companion.voice`; `false` cala a voz de todos — §25.
- O arquivo é criado com os padrões na primeira execução e **recarregado sozinho** quando muda
  (checagem periódica); mudanças de permissão viram `PermissionsChanged` → `CapabilitiesUpdate`.
- Dono: companheiros já têm dono; NPCs criados pelo relé recebem a tag de entidade
  `modbridge.owner:<uuid>` (persistente). Sem permissão (ex.: entidade alheia sem
  `npc.any`/`world`) → `RESULT_CODE_UNSUPPORTED` com mensagem "sem permissão: <grupo>", que vira
  `UNIMPLEMENTED` no host. Limite por jogador atingido → `RESULT_CODE_UNAVAILABLE` com mensagem.
- O link servidor do próprio servidor (o `ModBridge.exe` do dono do servidor) não passa por
  permissões.

### 13.5 Escopo de leitura (`readScope: tracked`)

- Consultas pelo relé (`get_players`, `list_npcs`, `get_npc`, `get_world`, `list_companions`) só
  retornam entidades que o servidor já rastreia para aquele jogador (as mesmas que o cliente dele
  recebe); `get_perception` só para observadores que são dele (companheiros/NPCs próprios) ou ele
  mesmo.
- Eventos repassados ao jogador: `entity.*` de entidades rastreadas por ele, `companion.*` e
  `perception.changed` só das próprias, `sound.played` dentro do alcance de audição dele,
  `player.chat` como o chat normal.
- No relé, os snapshots do lado cliente vêm do mundo do cliente (`ClientLevel`), que já é
  naturalmente limitado ao que o jogador vê.

## 14. Parâmetros de entidade (protocolo 1.2) e VRChat

Decisões do usuário (2026-12-19): integrar o **VRChat via OSC** (oficial, sem mod no jogo),
com **portas padrão + OSCQuery**; expor parâmetros/emotes do avatar por um **conceito novo e
genérico no protocolo** (vale para outros jogos); testes automáticos com um **VRChat simulado**
(o real, depois, com login feito pelo usuário — credenciais nunca no repositório).

### 14.1 Protocolo 1.2 (aditivo)

- `PROTOCOL_MINOR = 2` (Rust, Java, C#). Bridge aceita shims 1.0–1.2.
- `EntityState.parameters` (`map<string, Value>`, campo 17): parâmetros **ajustáveis** da entidade
  (diferente de `extra`, que é informação só de leitura). Ex.: VRChat `VRCEmote` (int),
  `Wave` (bool), `VelocityX` (float, só leitura → fica em `extra`).
- Novo RPC no serviço `World`: `SetEntityParameters(SetEntityParametersRequest) returns (CommandReply)`
  com `SetEntityParametersRequest { string session = 1; string entity_id = 2; map<string, Value>
  parameters = 3; }` (`entity_id` vazio = jogador principal). Novo op no Game Link:
  `Command.set_entity_parameters = 26`.
- Capacidade **`entity.parameters`** (params opcionais: `writable` = lista de nomes, quando o
  jogo sabe). Evento **`entity.parameters_changed`** (source = entidade; data: `changed` = mapa
  nome → valor), coberto por `entity.parameters`.
- `PlayAnimation` continua existindo; um adaptador pode mapear nomes de animação para parâmetros
  (no VRChat, `PlayAnimation` no próprio jogador com `animation = "emote:<n>"` vira `VRCEmote = n`).

### 14.2 VRChat (`game = "vrchat"`, adaptador `bridge/adapters/vrchat`)

- Sem shim no jogo: o adaptador roda **dentro do bridge** (como o mock), falando OSC por UDP
  (crate `rosc`). Envio para o VRChat em `127.0.0.1:9000`; recebimento em `127.0.0.1:9001` por
  padrão. **OSCQuery**: o bridge se anuncia via mDNS (`_osc._udp` e `_oscjson._tcp`, crate
  `mdns-sd`) com um servidor HTTP mínimo (árvore de endereços + `HOST_INFO`) numa porta própria, e
  recebe o OSC numa porta UDP própria — assim convive com outros apps OSC. Também consulta o
  OSCQuery do próprio VRChat (quando anunciado) para saber os parâmetros do avatar atual e seus
  tipos. Flags: `--no-vrchat`, `--vrchat-osc-send <host:porta>`, `--vrchat-osc-listen <host:porta>`,
  `--vrchat-no-oscquery`.
- Sessão `vrchat-<n>`: abre quando o processo `VRChat.exe` é detectado **ou** quando chegam
  pacotes OSC do VRChat (é o que permite o teste simulado); fecha quando o processo some e não há
  tráfego por 10 s. `extra`: `osc_active` (bool), `avatar_id`, `oscquery` (bool).
- Capacidades: `player.query`, `player.movement` (`/input/Vertical`, `/input/Horizontal`,
  `/input/Run` para sprint), `player.look` (**só relativo**: `delta.yaw` vira
  `/input/LookHorizontal` por um tempo calibrado; `params.convention = "relative-only"`;
  rotação absoluta → `INVALID_ARGUMENT`), `player.jump` (`/input/Jump` 1→0), `player.chat`
  (chatbox: `/chatbox/input` com envio imediato; não é chat de comandos), `player.use_item`
  (`/input/UseRight`/`UseLeft` por `hand`), `entity.parameters` (`/avatar/parameters/<nome>`),
  `npc.animation` só para o próprio jogador (emotes). Sem NPCs, mundo, percepção ou companheiro —
  para "ver", usar `media.screen`.
- `GetPlayers`: o jogador local com `velocity` (de `VelocityX/Y/Z`), `pose` (de `Grounded`,
  `Seated`, `AFK`, `Upright`), `parameters` (parâmetros graváveis conhecidos) e `extra` (os de
  leitura); sem posição (o OSC do VRChat não a expõe).
- Eventos: `entity.parameters_changed` (agrupados por tick do adaptador, 50 ms), `entity.updated`
  opt-in, e `session.*`.
- Instalação: nenhum mod. `ModBridge.Installers` ganha a entrada VRChat com estado
  `InstallState.NotRequired` (detecta se o VRChat está instalado; mensagem: "Sem mod. Ative o OSC
  no Menu de Ação → Opções → OSC").

## 15. Ferramentas de mídia: prints, clipes de áudio e de vídeo

Decisões do usuário (2026-12-19): entrega por **arquivo + evento** (pasta local com retenção; o
print também pode voltar em bytes); vídeo com **clipes contínuos + replay buffer**, HD (≤ 1280x720)
a **no máximo 15 fps**; áudio dos clipes **só do jogo** (o sistema todo só se pedido
explicitamente); **áudio do jogo no vídeo** (AAC), opcional. Tudo **desligado até ser pedido**.

- Implementação no `mb-media` (processo do bridge), só com recursos do Windows: WGC (tela),
  WASAPI process loopback (áudio do jogo; endpoint loopback só com `system_audio`), **WIC** (PNG/JPEG),
  **Media Foundation** (H.264 + AAC em MP4, com encoder por hardware quando houver), WAV PCM 16 bits
  para os clipes de áudio.
- Pasta: `%LOCALAPPDATA%\ModBridge\media\<sessão ou "sistema">\{screenshots,audio,video,replay}\`
  (`MODBRIDGE_MEDIA_DIR` muda a raiz). Nomes com data/hora (`2026-12-19_15-04-05.123.png`).
- Retenção (em `bridge.json` → `media`): `max_disk_mb` (padrão 2048) e `max_age_hours` (padrão 24);
  limpeza ao iniciar, a cada 5 min e quando um arquivo novo passa do limite (apaga os mais antigos).
- Áudio por silêncio: energia RMS em janelas de 20 ms; abre o clipe quando passa do limiar e fecha
  depois de `silence_ms` abaixo dele (ou em `clip_ms`); guarda ~100 ms antes do início para não
  cortar a primeira sílaba; descarta clipes menores que `min_clip_ms`.
- Replay buffer: amostras **já codificadas** (H.264 com keyframe a cada 1 s + AAC) num anel em
  memória dos últimos `replay_seconds`; `SaveReplay` remuxa a partir do keyframe mais próximo para MP4,
  sem recodificar.
- Capacidade **`media.clips`** (bridge; requer Windows com Media Foundation). Prints usam
  `media.screen`.
- Eventos do bridge (sem `session` quando a fonte é o sistema):

| Tipo | data |
| --- | --- |
| `media.screenshot` | `path`, `width`, `height`, `format`, `size_bytes` |
| `media.audio_clip` | `path`, `duration_ms`, `reason` (`fixed` \| `silence` \| `max` \| `stop`), `rms_db`, `peak_db`, `sample_rate`, `channels`, `size_bytes`, `data` (bytes, se `include_data`) |
| `media.video_clip` | `path`, `duration_ms`, `width`, `height`, `fps`, `has_audio`, `size_bytes` |
| `media.replay_saved` | idem `media.video_clip` + `label` |
| `media.error` | `tool` (`screenshot` \| `audio_clips` \| `video`), `message` |

## 16. Inventário do protagonista e mira suave (protocolo 1.3)

Decisões do usuário (2026-12-20): o script (e a IA) precisa **ler o que o personagem carrega** (barra de atalhos,
mãos, mochila e fome) e **trocar o item da mão** como um jogador faria (teclas 1 a 9 e F), para escolher entre arco,
espada, escudo e comida; e o olhar do protagonista passa a **girar suave**, como o de uma pessoa, com o `await`
terminando quando a mira chega.

### 16.1 Protocolo 1.3 (aditivo)

- `PROTOCOL_MINOR = 3` (Rust `mb_proto::PROTOCOL_MINOR`, Java `ModBridgeCore.PROTOCOL_MINOR`, C#
  `ProtocolInfo.Minor`). Bridge 1.3 aceita shims 1.0 a 1.3 (mesmo `major`); um shim antigo simplesmente não declara as
  capacidades novas e ignora `duration_ms`.
- Serviço `Player`, RPCs novos: `GetInventory(GetInventoryRequest) returns (InventoryState)`,
  `SelectSlot(SelectSlotRequest) returns (CommandReply)` e `SwapHands(SwapHandsRequest) returns (CommandReply)`.
  Ops novos no Game Link: `Command.get_inventory = 18`, `select_slot = 19`, `swap_hands = 60` (a faixa 10–19 do
  `Player` acabou); payload novo `CommandResult.inventory = 17`.
- Mensagens novas: `GetInventoryRequest { session, player_id }`, `SelectSlotRequest { session, player_id, slot }`,
  `SwapHandsRequest { session, player_id }`, `InventoryItem` e `InventoryState` (campos em
  [PROTOCOL.md §5.3](PROTOCOL.md#53-player-protagonista)).
- Campo novo `LookRequest.duration_ms = 7` (`optional int64`): ver §16.3.
- Campos novos `WorldState.save_id = 8` e `save_name = 9` (identidade do mundo): ver §16.6.
- Nada mudou de significado: quem não conhece os campos novos continua funcionando como antes.

### 16.2 Capacidades

| Capacidade | RPCs | Quem declara |
| --- | --- | --- |
| `player.inventory` | Player.GetInventory | Minecraft (lado cliente) e mock |
| `player.equip` | Player.SelectSlot, Player.SwapHands | Minecraft (lado cliente) e mock |
| `player.look` | Player.Look, agora com `duration_ms` | como antes |

- **Minecraft: as três ops novas são do lado cliente** (o próprio personagem, como `look`, `use_item` e `attack`):
  declaradas em `Capabilities.client()`, incluídas em `ClientRelay.isClientOp` (não passam pelo relé) e **nunca
  bloqueadas** pelas permissões do servidor (fazem parte do grupo `self`, §13.4). Valem em singleplayer, LAN e em
  qualquer servidor, com ou sem o ModBridge nele. O adaptador `minecraft` as roteia para o link cliente.
- VRChat e os jogos sem inventário não declaram (op recebida → `UNSUPPORTED`, como as outras).
- O mock declara as duas e simula o inventário do jogador local (§16.5).

### 16.3 Mira suave (`LookRequest.duration_ms`)

| `duration_ms` | Giro |
| --- | --- |
| ausente | Automático pelo ângulo (Minecraft: 100 a 250 ms, acelera e freia) |
| `0` | Instantâneo (o comportamento de antes da 1.3) |
| `> 0` | Esse tempo, até 5000 ms (acima disso, 5000) |

- Num jogo com mira suave, a resposta **só chega quando a mira termina**: OK com `data` `yaw`, `pitch`,
  `duration_ms` e `replaced = true` quando outro `look` a substituiu no meio do giro. Com `entity_id`, a mira
  acompanha o alvo durante o giro.
- **Prazo no bridge**: o comando `look` espera `command_timeout + duration_ms` (quando presente e > 0, limitado a
  5000) e, quando ausente, `command_timeout + 250 ms`. Assim o giro longo não vira `DEADLINE_EXCEEDED`.
- Jogo sem mira suave (mock, VRChat) aceita o campo e gira na hora.
- Atenção: com o mod 1.3, um script que não passa `duration` passa a girar suave no Minecraft (o `await` demora até
  ~250 ms a mais). Para o comportamento antigo (estalar a câmera, ou mirar a cada tick num laço apertado), passe
  `TimeSpan.Zero`.
- SDK: os quatro métodos de olhar ganham `TimeSpan? duration = null` logo antes do `ct` (`LookAsync`, `TurnAsync`,
  `LookAtAsync`, `LookAtEntityAsync`): `null` não preenche o campo (automático), `TimeSpan.Zero` manda 0
  (instantâneo), o resto vai em ms arredondado para cima e limitado a `PlayerApi.MaxLookDuration` (5 s). O prazo da
  chamada no host cresce com o tempo do giro, como o do bridge.

### 16.4 Inventário — semântica

- `GetInventory`: `hotbar` sempre com **todos** os slots da barra, na ordem (Minecraft: 9; slot vazio = `id ""`,
  `count 0`, com `slot` preenchido); `selected_slot` 0-based; `main_hand` = item do slot selecionado (com `slot`);
  `off_hand` e `armor` com `slot = -1`; `backpack` só os slots ocupados (Minecraft: 9 a 35). `food`, `max_food` e
  `saturation` (Minecraft: `FoodData`, 0..20, `max_food = 20`); jogo sem fome → `max_food = 0`.
- `kinds` (categorias genéricas, várias por item): `food`, `weapon`, `melee`, `sword`, `axe`, `ranged`, `bow`,
  `crossbow`, `ammo`, `arrow`, `shield`, `tool`, `block`, `potion`, `armor`, `throwable`. No Minecraft:

| Item | `kinds` | `extra` |
| --- | --- | --- |
| Comida (componente `FOOD`) | `food` | `nutrition` (int), `saturation` (double) |
| Espada (tag de espadas) | `sword`, `melee`, `weapon` | |
| Machado | `axe`, `melee`, `weapon`, `tool` | |
| Maça, lança (se existirem) | `melee`, `weapon` | |
| Tridente | `melee`, `weapon`, `ranged`, `throwable` | |
| Arco | `bow`, `ranged`, `weapon` | |
| Besta | `crossbow`, `ranged`, `weapon` | `charged` (bool) |
| Flechas (tag de flechas) | `ammo`, `arrow` | |
| Escudo (item escudo ou componente de bloquear ataques) | `shield` | |
| Picareta, pá, enxada | `tool` | |
| `BlockItem` | `block` | |
| Poções | `potion` (as arremessáveis também `throwable`) | |
| Armadura (equipável num slot de armadura) | `armor` | |
| Bola de neve, ovo, pérola | `throwable` | |

- `SelectSlot`: `slot` fora de `0..(barra − 1)` → `INVALID_ARGUMENT` (no SDK, `ModBridgeInvalidArgumentException`;
  slot negativo nem sai do host: `ArgumentOutOfRangeException`). OK com `data` `slot` e `item` (id do novo item na mão).
- `SwapHands`: igual à tecla F (no Minecraft o cliente manda a ação "trocar com a mão secundária"). OK com `data`
  `main_hand` e `off_hand` (ids previstos depois da troca). Espectador → `RESULT_CODE_ERROR`.
- SDK (`ModBridge.Sdk`): `Player.GetInventoryAsync`, `SelectSlotAsync(slot)`, `SwapHandsAsync()`; constantes
  `CapabilityNames.PlayerInventory`/`PlayerEquip` e `ItemKinds.*`; ajudantes `InventoryItem.IsEmpty`/`Is(kind)` e
  `InventoryState.FindInHotbar(kind)` (primeiro da barra com a categoria, preferindo o slot selecionado),
  `Has(kind)` e `CountOf(kind)` (barra, mãos e mochila, sem contar duas vezes a mão principal que já é um slot da
  barra), `FoodFraction` (1 sem fome) e `HasHunger`. IA (`GameToolset.ForPlayer`): ferramentas `inventario` (só
  leitura, vale em DryRun) e `selecionar_slot`.

### 16.5 Mock (`bridge/adapters/mock`)

- Jogador local começa com: barra 0 `minecraft:diamond_sword` (`sword`, `melee`, `weapon`), 1 `minecraft:bow`
  (`bow`, `ranged`, `weapon`), 2 `minecraft:cooked_beef` ×8 (`food`; `nutrition` 8, `saturation` 12,8),
  3 `minecraft:shield` (`shield`), o resto vazio; slot selecionado 0; mão secundária vazia; mochila: `minecraft:arrow`
  ×32 no slot 9 (`ammo`, `arrow`). Fome 14 de 20 (para os exemplos terem fome), saturação 0.
- `select_slot` muda a mão principal; `swap_hands` troca a mão principal (slot selecionado) com a secundária.
- `use_item` com `hold_ms >= 1000` e comida na mão usada → come (fome + `nutrition`, máx. 20; uma a menos na pilha).
  Com arco na mão e flechas → gasta uma flecha (`data.shot = true`). Com escudo → `data.blocking = true` pelo tempo.
- `look` gira na hora (ignora `duration_ms`, mas aceita o campo).
- `GetWorld` (e o `TickSnapshot.world`) traz `save_id = "mock-world"` e `save_name = "Mundo do mock"` (§16.6).

### 16.6 Identidade do mundo (`WorldState.save_id` e `save_name`)

Decisão do usuário (2026-12-20, memória de personagem da v0.3.3): o host guarda dados **"por mundo"** (save do
singleplayer / servidor) e precisa de uma chave que não mude quando o jogo reinicia.

- `WorldState.save_id = 8` (string): identidade **estável** do save — a mesma entre reinícios do jogo e em todas as
  dimensões/áreas. De preferência só `[A-Za-z0-9._-]`, mas quem usa como nome de pasta (o host) **saneia de novo**.
- `WorldState.save_name = 9` (string): nome do save para exibir (livre; pode repetir entre saves).
- Vazio = o jogo não sabe (shim antigo ou jogo sem a noção de save): quem usa escolhe um padrão (o host usa
  `<jogo>-padrao`, ex.: `vrchat-padrao`). Sem capacidade nova: vêm em `World.GetWorld` (`world.query`) e no
  `TickSnapshot.world`.

| Jogo | `save_id` | `save_name` |
| --- | --- | --- |
| Minecraft, singleplayer/LAN (servidor integrado) | `<pasta do save>-<semente em base 36, sem sinal>` (ex.: `Novo_mundo-1d6a3qpn9u8e`) | Nome do mundo |
| Minecraft, servidor dedicado com o mod | `<pasta do mundo>-<semente>` (padrão: `world-<semente>`) | Nome do mundo (`LevelName`) |
| Minecraft pelo relé multiplayer | o do servidor (o `world.query` passa pelo relé e é respondido lá) | o do servidor |
| Minecraft num servidor sem o mod | — (sem `world.query`) | — |
| Mock | `mock-world` | `Mundo do mock` |
| VRChat | — (sem `world.query`) | — |

- Minecraft: a pasta sozinha não basta (todo servidor dedicado usa `world` por padrão) e a semente sozinha também
  não (dois saves podem ter a mesma); juntas, dois servidores com pasta `world` não se confundem. A pasta vai
  saneada pelo mod (sem acentos, o resto vira `_`, até 64 caracteres) — detalhes em
  [jogos/minecraft](jogos/minecraft/README.md#identidade-do-mundo-save_id). Renomear o mundo na tela do jogo muda só
  o `save_name`; copiar o save para outra pasta muda o `save_id`.

## 17. Equipamento e mineração do companheiro (protocolo 1.4)

Decisões do usuário (2026-12-20, v0.3.4): o jogador **passa itens ao parceiro** dos dois jeitos — agachado + clique
direito nele **com o item na mão**, ou **jogando o item** (tecla Q) perto dele — e ele **equipa sozinho** o que for
melhor (arma na mão principal, armadura no corpo, escudo na mão secundária; ferramentas e o resto na mochila). O
parceiro **minera** só blocos à vista e alcançáveis num raio, sem cavar túneis, com **a mesma regra de ferramenta do
jogador** (sem a ferramenta certa não minera e diz o que falta). Num servidor multiplayer, minerar depende de uma
permissão nova, **ligada por padrão** para o dono do companheiro (o admin pode desligar); em singleplayer/LAN do dono,
sempre vale.

> **Aposentado no protocolo 1.8**: a ação `mine` e a capacidade `companion.mine` (§17.2, §17.5, §17.7) não existem
> mais nos jogos — o bridge responde `UNIMPLEMENTED` e quem escolhe e quebra os blocos é o host (`break_block` +
> `ModBridge.Voxels`), §21. O grupo de permissão `companion.mine` do servidor (§17.6) continua e passou a liberar
> `companion.dig`. O texto abaixo fica como histórico.

### 17.1 Protocolo 1.4 (aditivo)

- `PROTOCOL_MINOR = 4` (Rust `mb_proto::PROTOCOL_MINOR`, Java `ModBridgeCore.PROTOCOL_MINOR`, C#
  `ProtocolInfo.Minor`). Bridge 1.4 aceita shims 1.0 a 1.4 (mesmo `major`); um shim antigo simplesmente não declara
  as capacidades novas. Versão dos componentes: `0.3.4` (bridge, host, mod e `SHIM_VERSION`).
- Serviço `Companion`, RPC novo: `GetCompanionInventory(GetCompanionInventoryRequest) returns (InventoryState)`,
  com `GetCompanionInventoryRequest { session, companion_id }`. Op novo no Game Link:
  `Command.get_companion_inventory = 44`; o resultado volta no payload que já existe, `CommandResult.inventory = 17`
  (o mesmo do inventário do jogador, §16).
- Ações novas no `ControlCompanionRequest` (`oneof action`): `equip = 12` (`CompanionEquip { item, slot }`) e
  `mine = 13` (`CompanionMine { target, count, radius_m }`). Campos em
  [PROTOCOL.md §5.6](PROTOCOL.md#56-companion-player-2).
- Evento novo `companion.item_received` (§17.3); `companion.action_finished` ganha `action = "mine"` (§17.5).
- O formato de nada que já existia mudou. **Mudou o comportamento do companheiro** (o que ele faz com os itens,
  §17.4): o `give` com `item` vazio passa a entregar o último item coletado, e coletar um item não troca mais o que
  está na mão.

### 17.2 Capacidades

| Capacidade | Libera | Quem declara |
| --- | --- | --- |
| `companion.inventory` | `Companion.GetCompanionInventory` e a ação `equip` do `ControlCompanion` | Minecraft (lado servidor) e mock |
| `companion.mine` | A ação `mine` do `ControlCompanion` | Minecraft (lado servidor) e mock |

- O core escolhe a capacidade do `ControlCompanion` **pela ação**: `equip` exige `companion.inventory`, `mine` exige
  `companion.mine` e as demais (inclusive sem ação) continuam em `companion.control`. Um shim 1.3 recebe `equip`/
  `mine` recusados antes (`UNIMPLEMENTED`; no SDK, `CapabilityMissingException` com a capacidade certa).
- **Minecraft: lado servidor**, como as outras `companion.*` (o adaptador roteia para o link servidor). No
  multiplayer, pelo relé: o grupo `companion` libera `companion.inventory` e o grupo novo `companion.mine` libera
  `companion.mine` (§17.6).
- Eventos: `companion.item_received` e o fim do `mine` são cobertos por `events.companion`, como os outros
  `companion.*`.
- VRChat não declara.

### 17.3 Evento `companion.item_received`

Alguém deu um item ao companheiro. source = quem deu; target = o companheiro.

| `data` | Tipo | Significado |
| --- | --- | --- |
| `item` | string | ID do item (ex.: `"minecraft:iron_sword"`) |
| `count` | int | Quantidade |
| `from` | string | ID de quem deu (o mesmo do source) |
| `source` | string | `"click"` (agachado + clique direito com o item na mão) ou `"thrown"` (jogou o item perto dele) |
| `slot` | string | Onde foi parar: `"main"`, `"off"`, `"head"`, `"chest"`, `"legs"`, `"feet"` ou `"backpack"` |
| `equipped` | bool | `true` se ele equipou sozinho (o `slot` é de equipamento) |

- Minecraft: **agachado + clique direito com o item na mão** dá o item a ele; **jogar o item** (Q) perto dele faz
  ele pegar. Agachado + clique com a mão **vazia** abre a mochila para o dono (sem evento); de outro jogador, e o clique normal, chegam como `companion.interact`
  (nos exemplos: "relatório" e troca de modo).
- Uso típico: agradecer, lembrar quem deu o quê (memória do personagem, afinidade) e reagir ao equipamento novo.

### 17.4 Itens no companheiro — semântica

- **Para onde vai** um item que ele recebe ou coleta: arma (espada, machado, maça, tridente) **melhor** que a atual →
  mão principal (a anterior vai para a mochila); armadura **melhor** → o slot do corpo dela; escudo → mão secundária,
  se estiver vazia; o resto (ferramentas, comida, blocos...) → mochila. Coletar uma maçã **não** tira a espada da mão.
- "Melhor arma" = maior dano de ataque do item (no Minecraft, os modificadores de `ATTACK_DAMAGE` na mão principal);
  "melhor armadura" = maior defesa do slot.
- **`give` com `item` vazio** = o último item coletado que ele ainda carrega (se não houver, o da mão). Antes da 1.4
  era o da mão — os exemplos de "coletar e entregar" continuam funcionando sem entregar a espada.
- Ao atacar (`attack`, ou defendendo o dono), ele segura a melhor arma que carrega. Ao minerar, segura a ferramenta
  certa e volta para a arma no fim.
- `GetCompanionInventory`: o mesmo `InventoryState` do jogador (§16.4) — `main_hand`, `off_hand`, `armor` (só os
  slots ocupados) e `backpack` com o que ele carrega; `hotbar` vazio e `max_food = 0` (sem fome). `kinds` como no
  §16.4.
- `equip { item, slot }`: equipa um item que ele carrega; o que estava no slot vai para a mochila. `item` vazio =
  escolhe sozinho (melhor arma, melhor armadura, escudo). `slot`: `"auto"` (padrão, também o vazio: o slot certo para
  o item), `"main"`, `"off"`, `"head"`, `"chest"`, `"legs"` ou `"feet"`. OK com `data` `slot` e `item` (onde ficou e
  o id). Item que ele não carrega → `NOT_FOUND`; slot desconhecido ou que não aceita o item (ex.: espada na cabeça) →
  `INVALID_ARGUMENT`.

### 17.5 Mineração — semântica

(Aposentada no 1.8 — §21.)

- `mine { target, count, radius_m }`: quebra até `count` blocos (0 = 1) do alvo num raio de `radius_m` metros
  (0 = padrão do jogo; Minecraft: 12; procura em anéis de 16 até o raio pedido, máximo 64) e recolhe o que cair.
- `target`: ID de bloco (`"minecraft:iron_ore"`), tag (`"#minecraft:iron_ores"`) ou categoria genérica: `ore`
  (qualquer minério), `stone`, `wood` (troncos), `dirt`, `sand`, `gravel`, `any`.
- Só blocos **à vista e alcançáveis**, expostos (encosta, caverna, chão); ele **não cava túneis** para chegar a um
  bloco.
- **Regra de ferramenta do jogador**: sem a ferramenta certa o bloco não dá drop → ele não minera esse bloco e avisa o
  que falta (ex.: "preciso de uma picareta de pedra para minério de ferro"); usa a melhor ferramenta que carrega,
  gasta durabilidade e quebra na velocidade do jogador (dureza do bloco × ferramenta).
- A resposta do `ControlCompanion` só confirma que ele começou. O fim chega em `companion.action_finished` com
  `action = "mine"`:

| `data` | Tipo | Significado |
| --- | --- | --- |
| `success` | bool | Quebrou o que foi pedido |
| `mined` | int | Blocos quebrados (também na falha: os que deu antes de parar) |
| `items` | lista de string | O que recolheu, um texto `"id xN"` por item (ex.: `["minecraft:raw_iron x3", "minecraft:cobblestone x2"]`) |
| `reason` | string | Na falha: `no_block_in_radius`, `missing_tool`, `inventory_full`, `timeout`, `interrupted` (outra ação ou `stop`) ou `not_allowed` (sem permissão para quebrar) |
| `needed` | string | Com `missing_tool`: a ferramenta que falta (ex.: `"stone_pickaxe"`) |

- Formato de `items`: **lista de textos `"id xN"`** (o C# lê com `e.GetStringList("items")`). A memória de eventos da
  IA também aceita uma lista de mapas `{id, count}`, por tolerância.

### 17.6 Permissão `companion.mine` (servidor multiplayer)

- Grupo novo `companion.mine` no `config/modbridge-server.json` (§13.4): minerar com os **próprios** companheiros.
  **Ligado por padrão** para o dono do companheiro: vem junto com o grupo `companion` nos grupos base da `policy`
  (`owner`: todos; `ops-only`: só os ops; `everyone`: todos) enquanto a chave nova `"companionMine"` for `true` (o
  padrão). O admin desliga para todos com `"companionMine": false` (aí só quem estiver em `grant` com
  `"companion.mine"` minera) ou para um jogador com `deny`, ex.: `"deny": { "Fulano": ["companion.mine"] }`.
- O grupo `companion` também libera `companion.inventory` (ler o inventário dos próprios companheiros e equipá-los).
- Sem o grupo, o relé não declara `companion.mine`: a ferramenta `minerar` some da IA e `MineAsync` dá
  `CapabilityMissingException`. (1.8: o grupo libera `companion.dig` e `companion.craft`; sem ele, as ferramentas de
  mundo da IA que exigem `companion.dig` somem — §21.) Ler o inventário e equipar continuam com o grupo `companion`.
- Singleplayer e LAN do dono (servidor integrado, link servidor próprio): sempre permitido.

### 17.7 SDK e IA (C#)

(1.8: `CompanionMine`, `MineTargets` e `MineAsync` saíram do SDK; `minerar` passou a ser feita pelo host — §21.)

- `CapabilityNames.CompanionInventory` (`"companion.inventory"`) e `CompanionMine` (`"companion.mine"`), nas listas
  `Game`/`All`; `EventTypes.CompanionItemReceived` (`"companion.item_received"`); constantes `EquipSlots.*` (`Auto`,
  `Main`, `Off`, `Head`, `Chest`, `Legs`, `Feet`, `Backpack`) e `MineTargets.*` (`Ore`, `Stone`, `Wood`, `Dirt`,
  `Sand`, `Gravel`, `Any`); `ProtocolInfo.Minor = 4`.
- `CompanionApi`:
  - `Task<InventoryState> GetInventoryAsync(string companionId, CancellationToken ct = default)` (`companion.inventory`);
  - `Task<CommandReply> EquipAsync(string companionId, string? item = null, string slot = "auto", CancellationToken ct = default)`
    (`companion.inventory`; slot vazio = `auto`);
  - `Task<CommandReply> MineAsync(string companionId, string target, int count = 1, double radius = 0, CancellationToken ct = default)`
    (`companion.mine`; `target` obrigatório, `count` negativo vira 0, raio inválido vira 0);
  - `ControlAsync` (ação crua) informa a capacidade pela ação, para o erro de capacidade sair certo;
  - `GiveAsync` documenta o `item` nulo = último coletado (1.4).
- `InventoryState.FindItem(item)`: primeiro item carregado (barra, mãos, armadura, mochila) pelo id, pelo id sem o
  prefixo do jogo ou pelo nome exibido, sem diferenciar maiúsculas.
- IA (`GameToolset.ForCompanion`), cada uma com a sua capacidade: `inventario_parceiro()` (`companion.inventory`, só
  leitura: vale em DryRun), `equipar(item?, slot?)` (`companion.inventory`) e `minerar(alvo, quantidade?, raio?)`
  (`companion.mine`; quantidade limitada a 1..64). `entregar_item` e `pegar_item` continuam. Detalhes em
  [IA-CONTRACTS.md](IA-CONTRACTS.md).
- Catálogo de eventos do Studio (`EventCatalog`) e memória de eventos da IA conhecem `companion.item_received` e o
  fim do `mine`.

### 17.8 Mock (`bridge/adapters/mock`)

- Declara `companion.inventory` e `companion.mine` e simula, de forma simples (`bridge/adapters/mock/src/gear.rs`):
  - o companheiro **começa sem nada**; mãos, armadura (4 slots) e mochila (36 pilhas), com `kinds`, dano, defesa e
    durabilidade tirados do nome curto do id (`"mock:item/iron_sword"` → `iron_sword`), com as regras de guarda do
    §17.4 e o `give` vazio = último item coletado;
  - item **jogado**: um item do chão criado com `World.SpawnEntity` (tipo com `item`, ex.: `"mock:item/shield"`) e
    `extra["thrown_by"]` = id de quem jogou; quando o companheiro o pega (`pick_up`), sai `companion.item_received`
    com `source = "thrown"`. **Clique**: o jogador agachado (`SetMovement` com `sneak`) usa o item da mão mirando o
    companheiro (`UseItem`) → a pilha da mão passa para ele, `source = "click"`;
  - `mine`: blocos da grade do mock (`World.SetBlock`) que casam com o alvo, expostos e no raio; pedra e minério
    exigem **qualquer picareta** (sem ela, `reason = "missing_tool"`, `needed = "wooden_pickaxe"`); anda até o bloco,
    quebra em 0,6 s, gasta 1 de durabilidade e guarda o drop (pedra → pedregulho, minério de ferro → ferro bruto);
    prazo de 60 s.

## 18. Nome do companheiro (protocolo 1.5)

Decisões do usuário (2026-12-20, v0.3.5): os parceiros ganham **nome próprio** (de uma lista pronta de "nomes de IA",
sem repetir no mesmo mundo; quem escolhe é o script), o dono pode **renomear** (pelo chat e pela IA) e o parceiro
**lembra** o nome. Em LAN/servidor (mais de um jogador no mundo) o rótulo em cima dele mostra o dono — `Nova (Ana)`;
sozinho no mundo, só `Nova`. A lista, a memória e o rótulo são dos exemplos (`host/examples/minecraft`); o protocolo só
ganha a troca de nome.

### 18.1 Protocolo 1.5 (aditivo)

- `PROTOCOL_MINOR = 5` (Rust `mb_proto::PROTOCOL_MINOR`, Java `ModBridgeCore.PROTOCOL_MINOR`, C#
  `ProtocolInfo.Minor`). Bridge 1.5 aceita shims 1.0 a 1.5 (mesmo `major`). Versão dos componentes: `0.3.5` (bridge,
  host, mod e `SHIM_VERSION`).
- Ação nova no `ControlCompanionRequest` (`oneof action`): `rename = 14` (`CompanionRename { name }`). Nenhum op, RPC,
  capacidade ou evento novo; o formato de nada que já existia mudou.

### 18.2 Semântica

- `rename { name }`: troca o nome exibido em cima do companheiro, **na hora**, sem interromper a ação em andamento. O
  nome vai aparado (espaços nas pontas); **mais de 32 caracteres → `INVALID_ARGUMENT`** (o nome não muda); **vazio
  tira o nome visível**. Resposta OK com `data` `action = "rename"` e `name` (o nome aplicado); não gera
  `companion.action_finished`.
- O `EntityState.name` do companheiro passa a ser o novo (na resposta, no `ListCompanions` e nos snapshots); vazio →
  `""`.
- Capacidade: `companion.control` (como as outras ações simples). Um shim 1.4 ou anterior declara `companion.control`
  mas não conhece a ação: responde que ela falta ("needs an action" → `INVALID_ARGUMENT`).
- Minecraft: `setCustomName(Component.literal(nome))` + `setCustomNameVisible(!vazio)`; o nome persiste no save
  (`CustomName` vanilla). Pelo relé multiplayer, a mesma regra das outras ações do companheiro: o próprio companheiro
  pede o grupo `companion`; o alheio, `npc.any`.
- Mock: guarda o nome na entidade; `ListCompanions` e os snapshots refletem.
- SDK: `Task<CommandReply> CompanionApi.RenameAsync(string companionId, string name, CancellationToken ct = default)`
  (`companion.control`; apara o nome; `ModBridgeInvalidArgumentException` com mais de 32 caracteres).
- IA (`GameToolset.ForCompanion`): ferramenta `mudar_nome(nome)` (`companion.control`; efeito, respeita `DryRun`; nome
  vazio ou com mais de 32 caracteres volta erro sem chamar o jogo). Detalhes em [IA-CONTRACTS.md](IA-CONTRACTS.md).

## 19. Parceiro autônomo e aparência (protocolo 1.6)

Decisões do usuário (2026-12-20, v0.3.6): no parceiro **com IA** o jogador fala em linguagem natural ("procurar por
ferro", "pega madeira", "faz uma picareta") e não precisa de comandos (a versão sem IA continua com comandos, ex.:
`!minerar ferro 3`). A IA planeja, mas além das ações **simples** existem ações **complexas** que já entregam o
resultado mais perto do fim: pedido grande → ação complexa (`obtain`); pedido específico → ação simples (`explore`,
`craft`, `place`, `mine`). O parceiro ganha **expressões** na viseira e uma **antena** de status, **cura com minérios** e,
com a vida em 0, **desliga** em vez de morrer.

> **Aposentado no protocolo 1.8**: as ações `explore`, `obtain` e `staircase` e a capacidade `companion.explore`
> (§19.2, §19.3, §19.4, §19.10) não existem mais nos jogos — o bridge responde `UNIMPLEMENTED` e "procurar", "obter" e
> "cavar escada" são decisões do host (`VoxelWorker` de `ModBridge.Voxels`), §21. `craft`, `place` (que ganhou `face`),
> `expression`, a cura e o desligar continuam. O texto abaixo fica como histórico.

### 19.1 Protocolo 1.6 (aditivo)

- `PROTOCOL_MINOR = 6` (Rust `mb_proto::PROTOCOL_MINOR`, Java `ModBridgeCore.PROTOCOL_MINOR`, C#
  `ProtocolInfo.Minor`). **Bridge 1.6 aceita shims 1.0 a 1.6** (mesmo `major`); um shim antigo simplesmente não declara
  as capacidades novas. Versão dos componentes: `0.3.6` (bridge — workspace Cargo e lock —, host
  `Directory.Build.props`, mod `gradle.properties` e `SHIM_VERSION`).
- Ações novas no `ControlCompanionRequest` (`oneof action`): `craft = 15` (`CompanionCraft { item, count }`),
  `place = 16` (`CompanionPlace { block, position, pick_up_after }`), `explore = 17`
  (`CompanionExplore { target, max_distance_m }`), `obtain = 18`
  (`CompanionObtain { target, count, max_distance_m, collect_extras }`), `staircase = 19`
  (`CompanionStaircase { depth }`) e `expression = 20` (`CompanionExpression { face, duration_ms, antenna, skin }`;
  `skin = 4`, a cor do corpo, veio depois como campo opcional — §19.6 — sem mudar a versão). Campos em
  [PROTOCOL.md §5.6](PROTOCOL.md#56-companion-player-2). Nenhum op ou RPC novo.
- Capacidades novas `companion.craft` e `companion.explore` (§19.2). Eventos novos `companion.task_progress` (§19.5),
  `companion.healed` (§19.7), `companion.shutdown` e `companion.rebooted` (§19.8); `companion.action_finished` ganha
  os resultados de `craft`, `place`, `explore`, `obtain` e `staircase` (§19.3) e o `reason = "shutdown"`.
- `EntityState` do companheiro: `extra.powered` (bool; `false` = desligado) e `pose = "shutdown"` enquanto desligado
  (valor novo num campo string documentado).
- O formato de nada que já existia mudou. **Mudou o comportamento** do companheiro: ele não morre mais com a vida em
  0 (desliga, §19.8; void e `/kill` continuam removendo de verdade).

### 19.2 Capacidades

| Capacidade | Libera | Quem declara |
| --- | --- | --- |
| `companion.craft` | As ações `craft` e `place` do `ControlCompanion` | Minecraft (lado servidor) e mock |
| `companion.explore` | As ações `explore`, `obtain` e `staircase` do `ControlCompanion` | Minecraft (lado servidor) e mock |

- O core escolhe a capacidade do `ControlCompanion` **pela ação**: `equip` → `companion.inventory`, `mine` →
  `companion.mine`, `craft`/`place` → `companion.craft`, `explore`/`obtain`/`staircase` → `companion.explore` e as
  demais (inclusive `rename`, `expression` e sem ação) → `companion.control`. Um shim 1.5 ou anterior não declara as
  novas: as ações delas são recusadas antes (`UNIMPLEMENTED`; no SDK, `CapabilityMissingException` com a capacidade
  certa). A `expression` num shim antigo chega a ele e volta "needs an action" (`INVALID_ARGUMENT`).
- **Minecraft: lado servidor**, como as outras `companion.*`. No servidor multiplayer **todas mexem no terreno** e
  exigem a permissão de mineração (`companionMine`, §17.6/§19.9).
- Eventos novos: cobertos por `events.companion`, como os outros `companion.*`. VRChat não declara.

### 19.3 Ações — semântica

Todas, menos `place` e `expression`, só confirmam o início na resposta; o fim chega em `companion.action_finished` com
a `action` correspondente (`success`, `reason` na falha) e os dados abaixo. Outra ação ou `stop` interrompem
(`reason = "interrupted"`); ele desligar interrompe com `reason = "shutdown"`.

- **`craft { item, count }`**: fabrica `count` itens (0 = 1) de `item` (id) pela receita do jogo, com o que carrega.
  Receita 3x3 → usa uma mesa de trabalho a até 4 blocos; sem mesa por perto, **coloca uma que carregue e a recolhe no
  fim**. Não busca material.

| `data` (`action = "craft"`) | Tipo | Significado |
| --- | --- | --- |
| `crafted` | string | O que fabricou, `"id xN"` (ex.: `"minecraft:stone_pickaxe x1"`) |
| `missing` | lista de string | Com `reason = "missing_materials"`: o que falta, `"id xN"` por item |
| `reason` | string | Na falha: `missing_materials` (com `missing`), `interrupted`, `shutdown` ou outro motivo do jogo (ex.: item sem receita, receita 3x3 sem mesa) |

- **`place { block, position, pick_up_after }`**: coloca um bloco que carrega; `position` vazia = à frente dele, no
  chão. `pick_up_after` = recolhe depois. Bloco que ele não carrega → `NOT_FOUND` (como no `equip`).
- **`explore { target, max_distance_m }`** ("procurar em volta"): `target` = material (`iron`, `coal`, `copper`,
  `gold`, `diamond`, `redstone`, `lapis`, `emerald`), categoria (`ore`, `wood`, `stone`), id de bloco, tag
  (`#minecraft:iron_ores`) ou uma forma (`cave`, `ravine`, `mountain`). Pesquisa o terreno no raio **a partir do dono**
  (0 = 64, que é também o máximo) por **ravinas** (minério visível nas paredes; relevância alta), **entradas de
  caverna** (fácil de entrar; alta) e **paredões de montanha** (minério visível; média), ranqueia (alvo visível +
  relevância + distância) e vai até o melhor lugar. Não minera.

| `data` (`action = "explore"`) | Tipo | Significado |
| --- | --- | --- |
| `found` | lista de mapas | Lugares achados, do melhor para o pior: `{kind, x, y, z, relevance, visible}` (`kind`: `ravine`, `cave`, `mountain` ou o bloco do alvo; `relevance` 0..1; `visible` = alvo à vista ali) |
| `best_kind` | string | O `kind` do lugar escolhido |
| `visible_targets` | int | Quantos blocos do alvo ele vê de lá |
| `reason` | string | Na falha: `nothing_found` (nada no raio), `interrupted`, `shutdown` |

- **`obtain { target, count, max_distance_m, collect_extras }`**: a ação **complexa**. "Obter ferro" vai até o
  **ferro cru**: garante a picareta certa (madeira → tábuas → mesa de trabalho — coloca, usa, recolhe → gravetos →
  picareta de madeira → pedra → picareta de pedra), faz tochas se achar carvão, explora (ravina > caverna > paredão;
  nada a até 64 blocos do dono → começa uma **escada** para baixo), minera o alvo e, com `collect_extras` (padrão
  `true` no SDK), o que achar no caminho (carvão, cobre...), põe tochas no escuro se tiver e **volta para o dono** com
  tudo. `count` 0 = 1; `max_distance_m` como no `explore`.

| `data` (`action = "obtain"`) | Tipo | Significado |
| --- | --- | --- |
| `obtained` | string | O alvo obtido, `"id xN"` (ex.: `"minecraft:raw_iron x3"`) |
| `extras` | lista de string | O que mais minerou no caminho, `"id xN"` por item |
| `steps` | lista de string | As etapas feitas, na ordem (os `step` do §19.5) |
| `reason` | string | Na falha, ex.: `nothing_found`, `missing_tool`, `inventory_full`, `timeout`, `interrupted`, `shutdown`, `not_allowed` |

- **`staircase { depth }`**: cava uma escada para baixo (padrão de mineração 1x2 com degraus, para dar para voltar) até
  `depth` blocos (máx. 48) ou até achar caverna/minério.

| `data` (`action = "staircase"`) | Tipo | Significado |
| --- | --- | --- |
| `dug` | int | Blocos quebrados |
| `depth` | int | Quanto desceu |

- Os valores de `reason` além de `missing_materials`, `nothing_found`, `interrupted` e `shutdown` são indicativos: o
  script deve tratar qualquer `reason` desconhecido como falha genérica.

### 19.4 Segurança das ações longas

- **Nunca além de 64 blocos do dono**: se o dono se afasta mais que isso, ele **pausa** (`step = "pausa_distancia"`) e
  volta até o dono; depois retoma.
- Volta também com **vida baixa** (< 40%) ou **mochila cheia**.
- **Evita lava** (não quebra bloco que exponha lava, não anda em lava) e **quedas grandes** (> 3 blocos).
- Desligado (§19.8): qualquer ação → `UNAVAILABLE` ("desligado"); a ação em andamento termina com
  `reason = "shutdown"`.

### 19.5 Evento `companion.task_progress`

Andamento de uma ação longa (`obtain`, e também `explore`, `staircase` e `craft` quando demoram). source = o
companheiro. Sai a cada **mudança de etapa** (não a cada tick); o fim continua em `companion.action_finished`.

| `data` | Tipo | Significado |
| --- | --- | --- |
| `action` | string | A ação (`obtain`, `explore`, `staircase`, `craft`) |
| `step` | string | A etapa: `madeira`, `mesa`, `picareta_madeira`, `pedra`, `picareta_pedra`, `tochas`, `explorando`, `caverna`, `ravina`, `montanha`, `escada`, `minerando`, `voltando`, `pausa_distancia` (outros podem aparecer) |
| `detail` | string | Texto curto em pt-BR (ex.: `"fazendo a picareta de pedra"`) |
| `progress` | double | 0..1, quando dá para estimar (opcional) |

- Uso típico (exemplo 06 com IA): narrar o progresso **sem spam** — só mudanças de etapa relevantes, no máximo uma fala
  a cada ~15 s — e o resultado final.

### 19.6 Aparência: ação `expression`

- `expression { face, duration_ms, antenna, skin }` (`companion.control`): `face` vazio = não muda; `"auto"` = volta ao
  automático; `neutral`, `happy`, `angry`, `resting`, `thinking`, `focused`, `surprised`, `hurt`, `sad`, `love`,
  `talking`. `duration_ms` = por quanto tempo forçar (0 = sem prazo: até outra expressão ou `auto`). `antenna` vazio =
  não muda; `on` (ponta acesa verde-ciano: IA conectada), `blink` (IA pensando agora), `off` (cinza: sem IA; o padrão).
  Face ou antena desconhecida → `INVALID_ARGUMENT`. Resposta OK; não gera `companion.action_finished`.
- Expressões **automáticas** (sem nada forçado): atacando → `angry`; seguindo → `happy`; parado há alguns segundos →
  `resting`; minerando/fabricando/obtendo → `focused`; levou dano → `hurt` (curto); vida < 35% → `sad`; recebeu item →
  `surprised` (curto); curou com minério → `love` (curto); falou (`say`) → `talking` por alguns segundos. Desligado →
  viseira e antena apagadas (`off`).
- Minecraft: viseira = tela em pixel art com brilho próprio (camada emissiva), frames animados pelo tempo de jogo;
  sincronizado pelos dados da entidade (outros jogadores com o mod veem igual). Quem liga a antena é o script (o
  exemplo com IA liga quando o motor está disponível e pisca durante o ciclo do cérebro).
- **Cor do corpo** (`skin = 4`, campo novo e opcional; o protocolo continua 1.6 — um jogo que não conhece o campo o
  ignora): `skin` vazio = não muda; `"default"` = volta ao padrão (azul); senão um nome da paleta: `azul`, `vermelho`,
  `verde`, `amarelo`, `roxo`, `laranja`, `rosa`, `grafite` (minúsculas; o jogo aceita com espaços/maiúsculas). Outro
  nome → `INVALID_ARGUMENT` (nada muda, nem a face/antena do mesmo pedido). Só o corpo/roupa muda: viseira, expressões
  e antena são iguais em todas as cores. Vale também desligado (como o resto da `expression`), fica salva no mundo
  (Minecraft: `ModBridgeSkin`) e é sincronizada (todos veem a mesma cor). Estado: `EntityState.extra.skin` (string;
  `""` = padrão). A resposta OK traz `data.skin` (a cor depois do pedido).
- Minecraft: cada cor é uma textura `assets/modbridge/textures/entity/companion_<cor>.png`; sem cor (`""`) o mod usa
  `companion.png` (a de sempre, azul). Um resource pack pode trocar cada uma.

### 19.7 Cura com minérios: evento `companion.healed`

| Item (minério cru ou lingote; blocos **não** contam) | Cura (fração da vida máxima) |
| --- | --- |
| carvão, carvão vegetal | 10% |
| cobre cru, barra de cobre | 15% |
| redstone, lápis-lazúli | 20% |
| ferro cru, barra de ferro | 30% |
| ouro cru, barra de ouro | 50% |
| esmeralda | 75% |
| diamante | 100% |
| netherita (barra ou sucata) | 100% + Resistência por 30 s |

- O jogador dá (agachado + clique ou jogado) e ele está **ferido** → come na hora (expressão `love`, partículas, som
  de "zap"); com vida cheia → guarda na mochila (o `companion.item_received` sai como sempre). Com vida < 40% e fora de
  combate imediato → come sozinho da mochila o **menor** item que resolva (não gasta diamante à toa).
- `companion.healed`: source = o companheiro; `data` `item` (id), `amount` (vida recuperada), `health` (vida depois),
  `source` (`"given"` ou `"backpack"`).

### 19.8 Desligar em vez de morrer: `companion.shutdown` e `companion.rebooted`

- Vida chega a 0 → ele **desliga**: fica sentado com a cabeça caída, viseira e antena apagadas, **invulnerável** e
  **ignorado pelos monstros** (perdem o alvo), mantém mochila e equipamento e não executa ações (`UNAVAILABLE`
  "desligado"; a ação em andamento termina com `reason = "shutdown"`). No estado: `extra.powered = false`,
  `pose = "shutdown"`. Evento `companion.shutdown` (source = o companheiro; `data` `cause`).
- Recupera com minérios dados pelo jogador (curam na hora pela tabela do §19.7) e com recarga lenta sozinho (50% da vida
  em ~3 min de jogo). Ao chegar a 50% → **religa**: tela de "inicializando" na viseira (~2 s), levanta e volta ao
  automático (segue o dono se estava seguindo). Evento `companion.rebooted` (`data` `health`); `extra.powered = true`.
- Exceção: cair no void ou `/kill` continuam removendo de verdade (`entity.died`/`entity.removed`).
- Os exemplos avisam o dono uma vez ("Desliguei! Me dá um minério…"), não chamam outro parceiro enquanto ele está
  desligado, e o reflexo/cérebro não agem.

### 19.9 Permissão (servidor multiplayer)

- `craft`, `place`, `explore`, `obtain` e `staircase` mexem no terreno: o relé só declara `companion.craft` e
  `companion.explore` para quem tem o grupo `companion.mine` (a chave `"companionMine"` do
  `config/modbridge-server.json`, §17.6). Sem ele, as ferramentas `obter`, `procurar`, `fabricar`, `colocar` e
  `cavar_escada` somem da IA e os métodos do SDK dão `CapabilityMissingException`. A `expression` fica no grupo
  `companion` (como as outras ações simples). Singleplayer e LAN do dono: sempre permitido.

### 19.10 SDK e IA (C#)

(1.8: `CompanionExplore`, `ExploreTargets`, `ExploreAsync`, `ObtainAsync` e `StaircaseAsync` saíram do SDK; as
ferramentas `obter`, `procurar` e `cavar_escada` da IA passaram a ser feitas pelo host — §21.6.)

- `CapabilityNames.CompanionCraft` (`"companion.craft"`) e `CompanionExplore` (`"companion.explore"`), nas listas
  `Game`/`All`; `EventTypes.CompanionTaskProgress`, `CompanionHealed`, `CompanionShutdown`, `CompanionRebooted`;
  constantes `ExploreTargets.*` (`Cave`, `Ravine`, `Mountain`), `CompanionFaces.*` (`Auto` + as 11 faces;
  `CompanionFaces.All`) e `CompanionAntenna.*` (`On`, `Off`, `Blink`); `ProtocolInfo.Minor = 6`.
- `CompanionApi` (todas devolvem `Task<CommandReply>`; argumento vazio → `ArgumentException` antes de chamar o bridge):
  - `CraftAsync(string companionId, string item, int count = 1, CancellationToken ct = default)` (`companion.craft`;
    `count` menor que 1 vira 1);
  - `PlaceAsync(string companionId, string block, Vec3? position = null, bool pickUpAfter = false, CancellationToken ct = default)`
    (`companion.craft`);
  - `ExploreAsync(string companionId, string target, double maxDistance = 0, CancellationToken ct = default)`
    (`companion.explore`; distância inválida vira 0 = 64);
  - `ObtainAsync(string companionId, string target, int count = 1, double maxDistance = 0, bool collectExtras = true, CancellationToken ct = default)`
    (`companion.explore`);
  - `StaircaseAsync(string companionId, int depth, CancellationToken ct = default)` (`companion.explore`;
    `ArgumentOutOfRangeException` com `depth` < 1);
  - `ExpressAsync(string companionId, string? face = null, TimeSpan? duration = null, string? antenna = null, string? skin = null, CancellationToken ct = default)`
    (`companion.control`; `face`, `antenna` e `skin` os três vazios → `ArgumentException`; `duration` nulo = sem
    prazo; a sobrecarga antiga `ExpressAsync(id, face, duration, antenna, ct)` continua compilando);
  - `SetSkinAsync(string companionId, string skin, CancellationToken ct = default)` (`companion.control`): atalho para
    a cor do corpo (§19.6); aceita os nomes de `CompanionSkins` e apelidos (`"preto"` → `grafite`, `"padrão"` →
    `default`); cor desconhecida → `ArgumentException` antes de chamar o bridge;
  - `static string CapabilityFor(ControlCompanionRequest request)`: a capacidade da ação (a mesma regra do core,
    §19.2); `ControlAsync` usa para o erro de capacidade sair certo.
- `EntityState.IsShutDown`: `pose = "shutdown"` ou `extra.powered = false` (§19.8).
- Cores: `CompanionSkins.*` (`Default` + `Azul`, `Vermelho`, `Verde`, `Amarelo`, `Roxo`, `Laranja`, `Rosa`, `Grafite`;
  `CompanionSkins.All` = as 8; `IsKnown(nome)`; `FromText(texto)` = apelidos pt-BR/inglês → nome da paleta, nulo se não
  reconhecer) e `EntityState.Skin` (`extra.skin`; `""` = padrão).
- IA (`GameToolset.ForCompanion`), cada uma com a sua capacidade e todas efeitos (respeitam `DryRun`):
  `obter(alvo, quantidade?)`, `procurar(alvo, distancia?)` e `cavar_escada(profundidade)` (`companion.explore`),
  `fabricar(item, quantidade?)` e `colocar(bloco)` (`companion.craft`), `expressao(face)` e `mudar_cor(cor)`
  (`companion.control`; `mudar_cor` aceita azul, vermelho, verde, amarelo, roxo, laranja, rosa, grafite, preto/cinza →
  grafite, ou padrão). As
  descrições ensinam a escolher: **`obter` é a ação completa** (use para pedidos como "procura ferro"), **`procurar` só
  acha/vai até o lugar**, **`fabricar` e `colocar` são passos**. Apelidos em pt-BR (ferro, carvão, madeira, pedra,
  caverna, mesa de trabalho, picareta de pedra, tocha, feliz...). Detalhes em [IA-CONTRACTS.md](IA-CONTRACTS.md).
- Catálogo de eventos do Studio (`EventCatalog`) e memória de eventos da IA (`EventMemory`, frases curtas em pt-BR)
  conhecem os quatro eventos novos; a memória também descreve o fim de `craft`, `place`, `explore`, `obtain` e
  `staircase`.

### 19.11 Mock (`bridge/adapters/mock`)

- Declara `companion.craft` e `companion.explore` e simula de forma simplificada: `craft` com receitas fixas pequenas
  (ex.: a cadeia da picareta) — sem material, `missing_materials` + `missing`; `explore`, `obtain` e `staircase`
  determinísticos na grade do mock, com `companion.task_progress` nas mudanças de etapa e o fim no formato do §19.3;
  `expression` responde OK (a `skin` é validada, guardada e refletida em `extra.skin`). Os testes do host (`CompanionTasksTests`) conferem o formato, não o resultado exato, e
  pulam com aviso claro se o mock não declarar as capacidades.

## 20. Piloto automático do protagonista (protocolo 1.7)

Decisões do usuário (2026-12-20, v0.3.7, [desenho/PLAYER-IA.md](desenho/PLAYER-IA.md)): o exemplo **Player IA**
(`05-PlayerIA`) é o próprio jogador agindo sozinho — não espera ordens, persegue um objetivo com pesos. No Minecraft isso
pede um **piloto automático no mod**: o **servidor** calcula (caminho, receitas, fornalha, procura) e mexe no
inventário; o **cliente** dirige o personagem com teclas e mira, como um jogador. O host orquestra os dois lados e o
bridge roteia pela ação.

> **Aposentado no protocolo 1.8**: o `scan` (§20.3) e os campos `allow_build`/`allow_dig` do `path` — o jogo responde
> `UNIMPLEMENTED` ao `scan` e o `path` passa a ser só o caminho **a pé** (`reachable = false` quando não há). Procurar e
> caminho que cava ou constrói são do host (`VoxelScanner`, `VoxelPathfinder`, `VoxelWorker` com o corpo do jogador),
> §21. O texto abaixo fica como histórico.

### 20.1 Protocolo 1.7 (aditivo)

- `PROTOCOL_MINOR = 7` (Rust `mb_proto::PROTOCOL_MINOR`, Java `ModBridgeCore.PROTOCOL_MINOR`, C# `ProtocolInfo.Minor`).
  **Bridge 1.7 aceita shims 1.0 a 1.7** (mesmo `major`); um shim antigo simplesmente não declara as capacidades novas.
  Versão dos componentes: `0.3.7` (bridge — workspace Cargo e lock —, host `Directory.Build.props`, mod
  `gradle.properties` e `SHIM_VERSION`).
- RPC novo no serviço do jogador: `Player.Task(PlayerTaskRequest) returns (CommandReply)`. Op novo no `Command` do Game
  Link: `player_task = 61` (resultado no payload `reply`).
- `PlayerTaskRequest { session = 1; oneof action { ... } }` (sem `player_id`: é sempre o jogador local da sessão):

| Ação (nº) | Mensagem | Lado / capacidade |
| --- | --- | --- |
| `path` (10) | `PlayerPath { Vec3 target = 1; double arrive_m = 2; bool allow_build = 3; bool allow_dig = 4; }` | servidor / `player.tasks` |
| `walk` (11) | `PlayerWalk { repeated Vec3 points = 1; double arrive_m = 2; bool sprint = 3; }` | cliente / `player.autopilot` |
| `mine_block` (12) | `PlayerMineBlock { Vec3 position = 1; bool collect = 2; }` | cliente / `player.autopilot` |
| `place` (13) | `PlayerPlace { Vec3 position = 1; string block = 2; string face = 3; }` | cliente / `player.autopilot` |
| `eat` (14) | `PlayerEat { string item = 1; }` | cliente / `player.autopilot` |
| `collect` (15) | `PlayerCollect { double radius_m = 1; }` | cliente / `player.autopilot` |
| `craft` (16) | `CompanionCraft { string item = 1; int32 count = 2; }` (a mesma do parceiro) | servidor / `player.tasks` |
| `smelt` (17) | `PlayerSmelt { string item = 1; int32 count = 2; }` | servidor / `player.tasks` |
| `scan` (18) | `PlayerScan { string target = 1; double max_distance_m = 2; bool sites = 3; }` | servidor / `player.tasks` |
| `stop` (19) | `PlayerStop {}` | os dois / `player.autopilot` **ou** `player.tasks` |

- Capacidades novas `player.autopilot` e `player.tasks` (§20.2). Eventos novos `player.task_progress` e
  `player.task_finished` (§20.5), cobertos por `player.autopilot`.
- O formato de nada que já existia mudou.

### 20.2 Capacidades, lados e roteamento

| Capacidade | Libera | Quem declara |
| --- | --- | --- |
| `player.autopilot` | `walk`, `mine_block`, `place`, `eat`, `collect` e `stop`; os eventos `player.task_*` | Minecraft (lado cliente) e mock |
| `player.tasks` | `path`, `craft`, `smelt`, `scan` e `stop` | Minecraft (lado servidor; em servidor remoto, o cliente por relé se o servidor conceder, §13) e mock |

- O core escolhe a capacidade **pela ação** (`mb_core::capability::player_task_requirement`); o pedido sem ação exige
  qualquer uma das duas e o serviço gRPC o recusa antes (`INVALID_ARGUMENT`). Um shim 1.6 não declara nenhuma:
  `UNIMPLEMENTED` (no SDK, `CapabilityMissingException`). O adaptador declara as duas, então lado ausente =
  `UNAVAILABLE`.
- Adaptador `minecraft`: ações do cliente → `RouteTarget::Side(Client)`; ações do servidor → `RouteTarget::Prefer(Server)`
  (com relé); `stop` → **`RouteTarget::All`** (novo no core): o comando vai a **todos os links conectados que
  declararam a capacidade exigida** (cliente solta as teclas, servidor larga as tarefas). A resposta é a primeira OK, na
  ordem dos links, com o `data` das outras respostas OK somado sem sobrescrever; se todas falharem, o primeiro erro; sem
  link capaz, `UNAVAILABLE`. Num link só (mock, ou cliente em relé), vai uma vez.
- Prazos no bridge (o SDK soma as mesmas folgas ao deadline da chamada): `path` e `scan` → padrão + 8000 ms; `smelt` →
  padrão + 8000 ms + 10 500 ms por item (`count` 0 = 1, no máximo 64), porque a resposta só vem quando a fornalha termina;
  as demais → padrão (2000 ms). As ações longas respondem na hora.

### 20.3 Ações — semântica

As ações **longas do cliente** (`walk`, `mine_block`, `collect`, `eat`) respondem na hora com `data.accepted = true` (e
o que já sabem: `points`, `block`, `item`, `found`), informam o andamento em `player.task_progress` e terminam com
`player.task_finished`. Uma por vez, como as teclas de um jogador: uma ação longa nova termina a atual com
`reason = "interrupted"`; `stop` termina com `reason = "stopped"`. As demais respondem com o resultado.

- **`path { target, arrive_m, allow_build, allow_dig }`** (servidor): caminho do jogador até o alvo, sem andar. No
  Minecraft, um "mob sonda" do tamanho do jogador (não adicionado ao mundo) com os custos do parceiro (água cara;
  lava, fogo e dano proibidos). `arrive_m` 0 = o jogo decide (o próprio ponto, ou ao lado dele se for um bloco). Com
  `allow_build`/`allow_dig` o caminho pode construir (torre/ponte) ou cavar, e a resposta traz os passos. Resposta
  **sempre OK** (sem caminho = `reachable = false` e `reason`):

| `data` (`path`) | Tipo | Significado |
| --- | --- | --- |
| `points` | lista de vec3 | Os pontos, na ordem, **sem** a posição atual (entrada do `walk`); vazia sem caminho |
| `reachable` | bool | Dá para chegar com o que foi permitido |
| `length` | double | Comprimento em metros |
| `needs_build` | bool | O caminho precisa construir |
| `needs_dig` | bool | O caminho precisa cavar (opcional) |
| `build` / `dig` | lista de vec3 | Blocos a colocar / quebrar no caminho (opcionais) |
| `reason` | string | Sem caminho: `no_path`, `too_far`, `needs_build`, `needs_dig`, `protected` |

- **`walk { points, arrive_m, sprint }`** (cliente, longa): anda pelos pontos em ordem com teclas e mira (pula degraus,
  nada). `arrive_m` 0 = padrão do jogo (~0,5 m) para o último ponto. Andamento `step = "ponto"`, `detail = "2/5"`. Fim
  com `position` (vec3), `reached` (int, pontos alcançados), `points` (int), `distance` (double); falha `stuck` (sem
  avançar), `timeout`, `stopped`, `interrupted`.
- **`mine_block { position, collect }`** (cliente, longa): mira o bloco e segura o ataque até quebrar; **escolhe a
  ferramenta certa da barra** (no mock, também traz da mochila). Não anda até o bloco: fora do alcance das mãos →
  `too_far`. `collect` = pegar o que cair (SDK: padrão `true`). Sem bloco na posição → `NOT_FOUND` na hora. Andamento
  `step = "quebrando"`. Fim com `block`, `position` (vec3), `drop` (`"id xN"`), `collected` (bool), `tool` (id); falha
  `missing_tool` (+ `needed`, ex.: `"stone_pickaxe"`), `protected` (§20.6), `no_block`, `too_far`, `inventory_full`,
  `stopped`, `interrupted`.
- **`place { position, block, face }`** (cliente, responde quando colocou): seleciona o bloco e usa na face (torre,
  ponte, tocha). `face`: `up`, `down`, `north`, `south`, `east`, `west` ou vazio (a melhor); outra → `INVALID_ARGUMENT`.
  OK com `data` `block`, `position`, `face`. Sem o bloco no inventário → `NOT_FOUND`; lugar ocupado, sem apoio ou fora
  do alcance → `INVALID_ARGUMENT`.
- **`eat { item }`** (cliente, longa): seleciona a comida (vazio = a que mais sacia) e segura "usar". Sem comida →
  `NOT_FOUND` na hora; item que não é comida → `INVALID_ARGUMENT`. Andamento `step = "comendo"`. Fim com `item`,
  `food` (fome depois), `nutrition`; falha `not_hungry`, `no_food`.
- **`collect { radius_m }`** (cliente, longa): anda por cima dos itens do chão no raio (0 = padrão do jogo), do mais
  perto ao mais longe. Resposta com `found` (itens no raio). Andamento `step = "coletando"`. Fim com `items` (lista
  `"id xN"`), `collected` (int); falha `nothing_found`, `unreachable`, `inventory_full`, `timeout`.
- **`craft { item, count }`** (servidor): fabrica no inventário do jogador; receita 3x3 exige mesa de trabalho a até 4
  blocos (o jogador não a coloca sozinho: `place` antes). Não busca material.
- **`smelt { item, count }`** (servidor): usa a fornalha perto (põe, espera, tira; combustível da mochila).
  `item` = o que fundir (ex.: `raw_iron` x3 → `iron_ingot`).

| `data` (`craft` e `smelt`, resposta sempre OK) | Tipo | Significado |
| --- | --- | --- |
| `success` | bool | Fabricou/fundiu |
| `crafted` | string | O que saiu, `"id xN"` (vazio na falha) |
| `count` | int | Quantos itens saíram |
| `missing` | lista de string | O que falta, `"id xN"` (inclui a mesa/fornalha/combustível) |
| `reason` | string | Na falha: `missing_materials`, `unknown_recipe`, `inventory_full`; `smelt` também `no_furnace` e `no_fuel` |
| `furnace` / `fuel_used` | vec3 / string | (`smelt`) a fornalha usada e o combustível gasto (`"id xN"`) |

- **`scan { target, max_distance_m, sites }`** (servidor; **aposentado no 1.8**, §21): procura alvos e lugares com a mesma lógica do
  `explore`/`obtain` do parceiro (alvo: material, categoria, id, tag ou forma — §19.3). `max_distance_m` 0 = padrão do
  jogo (64). Só blocos que o jogador **pode** quebrar (§20.6). `target` vazio só com `sites`.

| `data` (`scan`) | Tipo | Significado |
| --- | --- | --- |
| `blocks` | lista de mapas | `{position (vec3), block (id), distance?, exposed?}`, do mais perto ao mais longe (lista limitada) |
| `count` | int | Quantos blocos casaram (pode passar do tamanho de `blocks`) |
| `sites` | lista de mapas | Com `sites = true`: `{kind (ravine, cave, mountain...), position (vec3), visible (int), distance, relevance?}`, do melhor ao pior |

- **`stop {}`** (os dois lados): larga tudo e solta as teclas. `data.stopped` = a ação longa parada (`""` se nenhuma).
- Os valores de `reason` listados são os conhecidos; o script deve tratar qualquer outro como falha genérica.

### 20.4 Erros

Erros que dá para ver na hora voltam como código (o SDK lança): sem ação, ponto/posição ausente ou não finito, número
negativo, texto obrigatório vazio, face desconhecida → `INVALID_ARGUMENT` (o bridge valida antes do jogo); sem bloco na
posição, sem o item → `NOT_FOUND`; lado desconectado → `UNAVAILABLE`. O que acontece durante a execução termina em
`player.task_finished` com `success = false`.

### 20.5 Eventos `player.task_progress` e `player.task_finished`

| Evento | `data` |
| --- | --- |
| `player.task_progress` | `action` (`walk`, `mine_block`, `collect`, `eat`), `step` (`ponto`, `quebrando`, `coletando`, `comendo`; outros podem aparecer), `detail` (texto curto, ex.: `"2/5"`), `progress` (0..1, opcional) |
| `player.task_finished` | `action`, `success` (bool), `reason` (na falha) e os dados da ação (§20.3) |

source = o jogador. Cobertos por `player.autopilot` (no Minecraft vêm do lado cliente, que manda só eventos no
`TickSnapshot`). Sai um `progress` por mudança de etapa/ponto, não por tick.

### 20.6 Consciência (o que o jogador pode quebrar)

`scan`, `mine_block` (recusa com `protected`) e `path` (ao cavar/construir) usam o mesmo `canBreak` do parceiro: não
quebram blocos colocados por jogadores, blocos de construção, blocos colados em construção nem zonas protegidas.

### 20.7 SDK (C#)

- `CapabilityNames.PlayerAutopilot` (`"player.autopilot"`) e `PlayerTasks` (`"player.tasks"`), nas listas `Game`/`All`;
  `EventTypes.PlayerTaskProgress` e `PlayerTaskFinished`; `ProtocolInfo.Minor = 7`. Constantes `PlayerTaskActions.*`
  (`Path`, `Walk`, `MineBlock`, `Place`, `Eat`, `Collect`, `Craft`, `Smelt`, `Scan`, `Stop`; `Long` = as quatro longas),
  `PlayerTaskReasons.*` e `PlaceFaces.*`.
- `PlayerApi` (`ctx.Session.Player`; todas devolvem `Task<CommandReply>`; argumento inválido → exceção antes de chamar
  o bridge):
  - `PathAsync(Vec3 target, double arriveDistance = 0, bool allowBuild = false, bool allowDig = false, CancellationToken ct = default)` (`player.tasks`);
  - `WalkAsync(IEnumerable<Vec3> points, double arriveDistance = 0, bool sprint = false, CancellationToken ct = default)` (`player.autopilot`);
  - `MineBlockAsync(Vec3 position, bool collect = true, CancellationToken ct = default)` (`player.autopilot`);
  - `PlaceAsync(Vec3 position, string block, string? face = null, CancellationToken ct = default)` (`player.autopilot`);
  - `EatAsync(string? item = null, CancellationToken ct = default)` (`player.autopilot`);
  - `CollectAsync(double radius = 0, CancellationToken ct = default)` (`player.autopilot`);
  - `CraftAsync(string item, int count = 1, CancellationToken ct = default)` (`player.tasks`);
  - `SmeltAsync(string item, int count = 1, CancellationToken ct = default)` (`player.tasks`; o deadline cresce com
    `count`);
  - `ScanAsync(string? target, double maxDistance = 0, bool sites = false, CancellationToken ct = default)` (`player.tasks`;
    removido no 1.8 com o `scan`; `PathAsync` perdeu `allowBuild`/`allowDig` — §21.6);
  - `StopTasksAsync(CancellationToken ct = default)` (os dois lados; `CanStopTasks` diz se a sessão aceita);
  - `TaskAsync(PlayerTaskRequest request, CancellationToken ct = default)` (ação crua) e
    `static string CapabilityFor(PlayerTaskRequest request)` (a regra do core; o `stop` devolve `player.autopilot`).
- Leitura das respostas (extensões de `CommandReply` em `PlayerTaskReplies`): `ToPathResult()` →
  `PlayerPathResult(Points, Reachable, Length, NeedsBuild, NeedsDig, Build, Dig, Reason)`; `ToScanResult()` →
  `PlayerScanResult(Blocks: ScannedBlock[], Sites: ScannedSite[], Count)`; `ToCraftResult()` (craft e smelt) →
  `PlayerCraftResult(Success, Crafted, Count, Missing, Reason)`.
- Catálogo de eventos do Studio (`EventCatalog`) e memória de eventos da IA (`EventMemory`, frases curtas em pt-BR:
  "Steve (andar): 2/5 (40%)", "Steve quebrou … e pegou …", "Steve não conseguiu minerar: falta stone_pickaxe")
  conhecem os dois eventos.

### 20.8 Mock (`bridge/adapters/mock`)

- Declara `player.autopilot` e `player.tasks` (todas as capacidades de jogo) e simula de forma simples e
  determinística na grade (módulo `player_tasks`): `path` = A* no chão desviando dos blocos (com `allow_dig` atravessa
  paredes e lista `dig`; alvo alto pede `build`); `walk` mira cada ponto e "aperta para frente" (o mesmo movimento do
  `SetMovement`, com colisão), com `player.task_progress` por ponto e `stuck` se não avança; `mine_block` com a regra de
  picareta do parceiro (`missing_tool` + `needed`), drop no inventário ou no chão; `place`, `eat` (1,6 s),
  `collect` (itens do chão no raio); `craft` com as receitas do parceiro; `smelt` com poucas receitas (ferro, cobre,
  ouro cru, pedregulho, areia, carne, tronco) numa `*:furnace` a até 4,5 m; `scan` nos blocos e lugares da grade;
  `stop`. Testes do host (`PlayerTasksTests`) conferem o formato e pulam se o mock não declarar as capacidades.

## 21. Primitivas de mundo e decisões no host (protocolo 1.8)

Decisões do usuário (2026-12-21, v0.3.8, [desenho/API-PRIMITIVAS.md](desenho/API-PRIMITIVAS.md)): os mods dos
jogos (Minecraft e todos os próximos) são uma **API fina**; **toda a lógica de decisão** — aonde ir, o pathfinder,
exatamente quais blocos ("pedra" = pedra e pedregulho, **não** diorito/andesito), o formato do túnel (ex.: 3x3 para a
frente), escada ou não, "seguir/vem até mim" chegando de verdade, "pegar 20 pedras" cavando como um jogador — fica no
**host**, para ser personalizada e corrigida sem mexer no mod ([ARCHITECTURE.md §1](ARCHITECTURE.md): o jogo só
traduz). O protocolo 1.8 troca as macros do jogo por primitivas e aposenta as macros.

### 21.1 Protocolo 1.8

- `PROTOCOL_MINOR = 8` (Rust `mb_proto::PROTOCOL_MINOR`, Java `ModBridgeCore.PROTOCOL_MINOR`, C#
  `ProtocolInfo.Minor`). **Bridge 1.8 aceita shims 1.0 a 1.8** (mesmo `major`). Versão dos componentes: `0.3.8`
  (bridge — workspace Cargo e lock —, host `Directory.Build.props`, mod `gradle.properties` e `SHIM_VERSION`).
- RPC novo no serviço `World`: `GetBlocks(GetBlocksRequest) returns (BlocksResponse)`; mensagens novas
  `GetBlocksRequest`, `BlocksResponse` e `BlockInfo`. Game Link: op novo `Command.get_blocks = 27`, payload novo
  `CommandResult.blocks = 18`. Prazo no bridge: padrão + 2000 ms.
- Ações novas no `ControlCompanionRequest` (`oneof action`): `break_block = 21` (`CompanionBreakBlock { Vec3 position = 1;
  bool collect = 2; }`) e `walk = 22` (`CompanionWalk { repeated Vec3 points = 1; double arrive_m = 2; double speed = 3; }`).
  Campo novo `CompanionPlace.face = 4`.
- Capacidades novas `world.blocks` e `companion.dig` (§21.4).
- **Aposentados** (§21.5): ações `mine`, `explore`, `obtain`, `staircase` do companheiro, `scan` do `Player.Task`,
  campos `allow_build`/`allow_dig` do `PlayerPath` e as capacidades `companion.mine`/`companion.explore`. Os campos
  continuam no proto (nenhum número reaproveitado). É uma **mudança de comportamento** sem mudar o formato: quem usava
  as macros recebe `UNIMPLEMENTED` e passa a usar `ModBridge.Voxels` (§21.6), que refaz o mesmo no host.
- O `follow` do companheiro deixou de cavar e construir caminho (só a navegação do jogo; ainda teleporta para perto
  além de `max(64, max_distance_m)`, na hora, e corre quando fica a mais de 8 blocos).

### 21.2 `World.GetBlocks` — semântica

- Região `[min, max]` **inclusiva**, em coordenadas de bloco (cada eixo arredondado para baixo; `min`/`max` podem vir
  trocados). No máximo **32 768 células** por pedido (ex.: 32x32x32); mais → `INVALID_ARGUMENT` (o bridge valida antes do
  jogo). O SDK divide regiões maiores (até 1 048 576 células) em pedidos de até 32 768 e junta (`BlockRegion`).
- `world` vazio = o mundo do jogador principal (no relé do Minecraft, o do jogador que pediu; é leitura, como o
  `get_world`). Mundo desconhecido → `NOT_FOUND`.
- `BlocksResponse`: `origin` (canto mínimo), `size_x`/`size_y`/`size_z`, `palette` e `cells`.
  - **`palette[0]` é sempre o ar do jogo** (no Minecraft, `minecraft:air`, inclusive o de caverna; no mock, `mock:air`).
  - **`""` na paleta = desconhecido**: região não carregada ou fora da altura do mundo. O host trata como "não sei" (nem
    sólido nem livre).
  - `cells[i]` = índice na paleta, com **`i = x + size_x * (z + size_z * y)`** (x, z e y relativos ao `origin`).
- Com `include_info`, `info` tem um `BlockInfo` por entrada da paleta, na mesma ordem:

| `BlockInfo` | Significado |
| --- | --- |
| `id` | Id do jogo (`""` = desconhecido) |
| `solid` | Bloco cheio que colide (dá para pisar em cima; não dá para atravessar) |
| `passable` | Dá para atravessar andando |
| `liquid` | Água, lava |
| `dangerous` | Fere ao encostar/ficar dentro (lava, fogo, fogueira, cacto, magma, arbusto de frutas, neve fofa, rosa do wither, espeleotema) |
| `falls` | Cai sem apoio (areia, cascalho) |
| `replaceable` | Colocar um bloco aqui substitui este (ar, água, grama alta) |
| `hardness` | Dureza do jogo; `< 0` = inquebrável |
| `tool` | `pickaxe`, `axe`, `shovel`, `hoe`, `shears`, `sword` ou `""` (a mão serve). Minecraft: tags `mineable/*` |
| `tier` | Nível mínimo para dropar: 0 qualquer; 1 madeira/ouro; 2 pedra; 3 ferro; 4 diamante; 5 netherite |
| `drop` | O item mais comum com a ferramenta certa (pedra → `minecraft:cobblestone`, minério de ferro → `minecraft:raw_iron`) |
| `tags` | Tags/categorias do jogo |
| `extra` | Específico do jogo |

### 21.3 Primitivas do companheiro — semântica

Longas: respondem na hora (`data.accepted`) e terminam em `companion.action_finished` com a `action` correspondente.
Outra ação ou `stop` interrompem (`reason = "interrupted"`); desligado → `UNAVAILABLE`.

- **`break_block { position, collect, any_tool, allow_building }`** (`companion.dig`): quebra **um** bloco como um jogador — escolhe a ferramenta
  que carrega, leva o tempo de quebra do jogo, gasta durabilidade e, com `collect` (SDK: padrão `true`), recolhe o que
  cair. **Não anda nem escolhe o bloco.** Alcance: Minecraft **5 m** (olhos → centro do bloco; `params.reach_m`), mock
  **4,5 m** no plano (de 2 abaixo dos pés a 2 acima). Ar na posição → `NOT_FOUND` na resposta. Respeita as regras de
  proteção do jogo. Dois campos servem para só **abrir passagem** (padrão `false`; mod antigo os ignora): `any_tool` quebra
  mesmo sem a ferramenta certa (mais devagar, sem drop) e `allow_building` aceita bloco do jogador, de construção ou colado
  numa. Baú, cama, porta e zona protegida continuam `protected`. O `VoxelWorker` só o liga depois de uma recusa e quando o
  caminho em volta é pior (`AllowBuildings`, padrão sim; juntar recursos nunca usa).

| `data` (`action = "break_block"`) | Tipo | Significado |
| --- | --- | --- |
| `block` | string | O bloco quebrado (id) |
| `position` | vec3 | Canto do bloco |
| `drop` | string | O que caiu, `"id xN"` (vários separados por vírgula; `""` = nada) |
| `collected` | bool | Recolheu o drop |
| `tool` | string | A ferramenta usada (`""` = a mão) |
| `reason` | string | Na falha: `no_block` (sumiu antes), `too_far`, `missing_tool` (+ `needed`, ex.: `"stone_pickaxe"`), `protected` (+ `protection` no Minecraft: regra de quebra, permissões do dono, block entity), `unbreakable`, `unsafe` (+ `danger`), `inventory_full`, `timeout`, `interrupted` |

- **`walk { points, arrive_m, speed }`** (`companion.control`): anda pelos pontos, em ordem, **sem procurar caminho**
  (controle motor: passo, pulo de 1 bloco, nado, escada de mão). Pontos a no máximo ~1,5 m um do outro na horizontal;
  sobe 1 bloco por ponto e desce até 3. `arrive_m` = tolerância no último ponto (0 = padrão, ~0,5 m); `speed` =
  multiplicador (0 = 1). Andamento em `companion.task_progress` (`action = "walk"`, `step = "ponto"`, `detail = "i/n"`,
  `progress`). Minecraft: `unsafe` = lava/fogo/dano/queda > 3 à frente por 0,5 s; `stuck` = ~3 s sem avançar; `timeout` =
  2 s por ponto + 10 s. Onde a altura muda, o companheiro do Minecraft vai até o meio do bloco (0,2 m), e o ponto só conta
  na altura dele: assim cai em buraco de 1 bloco e sobe sem bater a cabeça.
- **`place` onde ele está pisando** (Minecraft): pula e põe o bloco embaixo (torre). Sem espaço para a cabeça → `no_space`.

| `data` (`action = "walk"`) | Tipo | Significado |
| --- | --- | --- |
| `position` | vec3 | Onde terminou |
| `reached` | int | Pontos alcançados |
| `points` | int | Pontos pedidos |
| `reason` | string | Na falha: `stuck`, `unsafe`, `timeout`, `interrupted` |

- **`place.face`** (`companion.craft`): a face do bloco de **apoio** onde encostar o novo bloco (`up`, `down`, `north`,
  `south`, `east`, `west`; o apoio é `posição - face`); vazio = a melhor (chão, paredes, teto). Face desconhecida →
  `INVALID_ARGUMENT`; sem apoio naquela face → falha `no_support`. Sem `position`, continua "à frente dele, no chão".
- Os valores de `reason` são os conhecidos; o host trata qualquer outro como falha genérica.

### 21.4 Capacidades

| Capacidade | Libera | Quem declara |
| --- | --- | --- |
| `world.blocks` | `World.GetBlocks` (params Minecraft: `max_cells = 32768`, `info` = a lista de campos do `BlockInfo`) | Minecraft (lado servidor; relé: leitura) e mock |
| `companion.dig` | A ação `break_block` do `ControlCompanion` (params Minecraft: `reach_m = 5`) | Minecraft (lado servidor) e mock |
| `companion.control` | Também o `walk` (params Minecraft: `walk_default_arrive_m = 0.5`, `walk_max_fall_blocks = 3`) | como antes |
| `companion.mine`, `companion.explore` | **Nada** — aposentadas, não são mais declaradas | — |

- No servidor multiplayer, o grupo de permissão `companion.mine` (§17.6, chave `"companionMine"`) continua e libera
  `companion.dig` e `companion.craft` (mexem no terreno). Sem ele, o relé não declara as duas.
- SDK: `CapabilityNames.WorldBlocks` (`"world.blocks"`), `CompanionDig` (`"companion.dig"`) e `Retired`
  (`"retired.1.8"`, a "capacidade" das ações aposentadas, que ninguém declara); `CompanionMine`/`CompanionExplore`
  saíram das listas `Game`/`All`. `ProtocolInfo.Minor = 8`.

### 21.5 Ações aposentadas

O `mb-core` classifica a ação como `Requirement::Retired(dica)` e recusa **antes** de chegar ao jogo, mesmo que um
shim antigo (1.4–1.7) declare `companion.mine`/`companion.explore`: gRPC `UNIMPLEMENTED` com a mensagem
`"ação aposentada no protocolo 1.8: <dica>"`. No SDK, `CapabilityMissingException` (capacidade `retired.1.8`). O mod
1.8 também responde `UNSUPPORTED` se receber uma delas (código removido).

| Ação | Dica na mensagem | No host |
| --- | --- | --- |
| `ControlCompanion.mine` | `use break_block` | `VoxelWorker.GatherAsync` |
| `ControlCompanion.explore` | `decisão do host: get_blocks + break_block + place + walk` | `VoxelWorker.ExploreAsync` |
| `ControlCompanion.obtain` | idem | `VoxelWorker.ObtainAsync` |
| `ControlCompanion.staircase` | idem | `VoxelWorker.StaircaseAsync` |
| `Player.Task.scan` | `use World.GetBlocks` | `VoxelScanner.FindAsync`/`SitesAsync` |

- `PlayerPath.allow_build`/`allow_dig`: ignorados; o `path` é só o caminho a pé do jogo (sem caminho →
  `reachable = false`, `reason`). Caminho que cava/constrói: `VoxelPathfinder` com `PathOptions.AllowDig`/`AllowBuild`.
  O `scan` também não tem mais o prazo extra de 8000 ms.

### 21.6 Host: `ModBridge.Voxels` e o SDK

- **SDK** (`ModBridge.Sdk`): `World.GetBlocksAsync(Vec3 min, Vec3 max, bool includeInfo = false, string? world = null,
  CancellationToken ct = default)` → `BlockRegion` (`IdAt(x, y, z)`, `InfoOf(id)`, `AirId`, `Palette`, `Cells()`;
  `MaxCellsPerRequest = 32768`, `MaxCells = 1_048_576`); `Companions.BreakBlockAsync(string companionId, Vec3 position,
  bool collect = true, CancellationToken ct = default)` (`companion.dig`); `Companions.WalkAsync(string companionId,
  IEnumerable<Vec3> points, double arriveDistance = 0, double speed = 1.0, CancellationToken ct = default)`
  (`companion.control`); `Companions.PlaceAsync(..., string? face = null)` (`PlaceFaces`). Saíram: `MineAsync`,
  `ExploreAsync`, `ObtainAsync`, `StaircaseAsync`, `MineTargets`, `ExploreTargets`, `Player.ScanAsync`
  (+ `ToScanResult`) e os parâmetros `allowBuild`/`allowDig` de `Player.PathAsync`.
- **`ModBridge.Voxels`** (projeto novo, referenciado pelo `ModBridge.Scripting` e pelo `ModBridge.Ai`; `using` padrão
  dos scripts): `Cell`/`Facing`, `BlockProps`, `VoxelMap` (cache por seção de 16³ lido com `GetBlocks`, validade de
  20 s), `VoxelPathfinder` (A*: andar, subir 1, cair até 3, nadar, cavar, fazer ponte; `PathOptions` com custos),
  `BlockMatcher`/`ResourceSpec`/`VoxelVocabulary` (palavras → blocos e itens), `VoxelBodies` (`IVoxelBody` do
  companheiro e do jogador), `DigPatterns` (túnel L×A, escada para baixo/cima), `VoxelScanner` (blocos e lugares:
  cavernas, ravinas, paredões), `VoxelGame` (`BlockWorldGame`, com o vocabulário, a cadeia de
  ferramentas e os blocos de ponte lidos do `conhecimento.json` do conector, §28), `VoxelWorker` (`GoToAsync`, `ComeToAsync`, `BreakAtAsync`, `TunnelAsync`,
  `StaircaseAsync`, `GatherAsync` com `GatherOptions`/`DigPattern` `Auto`|`Visible`|`Tunnel`|`Staircase`,
  `ObtainAsync`, `ExploreAsync`; resultado `WorkResult(Success, Message, Count, Reason)`) e `VoxelJobs` (um trabalho em
  segundo plano por corpo; o novo cancela o anterior). Como usar: [SCRIPTS.md §4](SCRIPTS.md#4-falando-com-o-jogo-sdk).
- Vocabulário do Minecraft (no `conhecimento.json` dele): **`pedra` = `stone` e `cobblestone`** (conta o item `cobblestone`/`stone`;
  diorito, andesito, granito e ardósia são palavras próprias), `madeira` = troncos (`#logs`, `*_log`, `*_stem`), `terra`,
  `areia`, `cascalho`, `carvão`, `ferro`, `cobre`, `ouro`, `diamante`, `redstone`, `lápis`, `esmeralda`, `minério`,
  `ardósia`, `granito`, `diorito`, `andesito`, `argila` (com apelidos em inglês); id/tag cru também vale.
- **IA** (`GameToolset.ForCompanion`, arquivo `GameToolset.Voxels.cs`): `minerar`, `obter`, `cavar_escada`,
  `cavar_tunel` e `quebrar_bloco` (`companion.dig`), `procurar` e `vir_ate` (`world.blocks`) — feitas pelo host com
  `VoxelJobs`; `colocar` ganhou `x`, `y`, `z` e `face`; `parar` também para o trabalho do host. Detalhes em
  [IA-CONTRACTS.md](IA-CONTRACTS.md).

### 21.7 Eventos sintéticos `host.work_finished` e `host.work_progress`

Não vêm do jogo nem passam pelo bridge: o host (`VoxelJobs.Subscribe`, ligado pelo `ScriptHost`/`ProjectHost`) os gera
para os trabalhos de `VoxelJobs` e os entrega aos scripts (pasta `Eventos/host.work_finished/`) e à memória de eventos
da IA como se fossem do jogo. source = quem trabalhou (o companheiro; vazio = o jogador). Constantes
`VoxelJobs.FinishedEvent`/`ProgressEvent`; o catálogo do Studio (`EventCatalog`) os conhece.

| Evento | `data` |
| --- | --- |
| `host.work_finished` | `action` (`gather`, `obtain`, `explore`, `tunnel`, `staircase`, `break`, `come` ou o nome que o script deu), `success` (bool), `reason` (na falha: `missing_tool`, `not_found`, `no_path`, `danger`, `inventory_full`, `not_enough`, `unknown_target`, `interrupted`...), `message` (frase pronta em pt-BR), `count` (int, quantos conseguiu), `elapsed_ms` (int), `cancelled` (bool) |
| `host.work_progress` | `action`, `detail` (frase pt-BR), `progress` (0..1, quando dá) |

### 21.8 Mock (`bridge/adapters/mock`)

- Declara `world.blocks` e `companion.dig` (não mais `companion.mine`/`companion.explore`); módulo `blocks.rs`.
- Grade: os blocos colocados (`World.SetBlock`) num mapa esparso e, abaixo de y = 64, um chão implícito e infinito —
  `mock:dirt` em y 60–63 e `mock:stone` em y ≤ 59 (o que foi quebrado vira ar e é lembrado). O mundo inicial tem a
  **parede de pedra** em x = 10, z −3..3, y 64–65, com minérios. `palette[0] = mock:air`; o mundo `mock:caves` existe,
  mas é todo `""` (não carregado).
- `break_block`: alcance 4,5 m no plano; pedra/minério/fornalha (`tier > 0`) pedem picareta do nível certo
  (`missing_tool` + `needed`); 0,6 s por bloco; drop na mochila com `collect` (não cabe → `inventory_full`, antes de
  quebrar), senão no chão.
- `walk`: linha reta até cada ponto, sobe 1 bloco, cai até 3, parede barra (`stuck`); `companion.task_progress` por
  ponto.
- `mine`, `explore`, `obtain`, `staircase` e `scan` não chegam ao mock (o core recusa antes).

## 22. Companheira humana, RPGs e Skyrim (protocolo 1.9)

Decisões do usuário (2026-12-20/21, [desenho/SKYRIM.md](desenho/SKYRIM.md)): o Skyrim SE é a fase 8
(v0.4) e entra com **paridade com o Minecraft**. O contrato **estende** o da companheira que já existe (nada paralelo) e
segue a **regra dos dois jogos**: tudo o que entra aqui faz sentido no Minecraft e no Skyrim, e o Minecraft implementa
`wait`, `interact`, `appearance` e `activate` nesta entrega. Nada do Skyrim fora de `extra`/`params`.

### 22.1 Protocolo 1.9

- `PROTOCOL_MINOR = 9` (Rust `mb_proto::PROTOCOL_MINOR`, Java `ModBridgeCore.PROTOCOL_MINOR`, C# `ProtocolInfo.Minor`,
  `mb-shim` `MB_PROTOCOL_MINOR`). **Bridge 1.9 aceita shims 1.0 a 1.9.** Versão dos componentes: `0.5.0`.
- Ações novas no `ControlCompanionRequest`: `wait = 23` (`CompanionWait { bool sandbox; double radius_m; Vec3 position }`),
  `interact = 24` (`CompanionInteract { string entity_id; Vec3 position }`), `use_ability = 25`
  (`CompanionUseAbility { string ability; string target_id; Vec3 position }`) e `appearance = 26`
  (`CompanionAppearance { string avatar }`).
- Ação nova no `PlayerTaskRequest`: `activate = 20` (`PlayerActivate { string entity_id; Vec3 position }`), coberta por
  `player.autopilot` (lado cliente).
- Eventos novos (só nomes; o `Event` genérico não muda): §22.4.
- Capacidades novas: §22.3.

### 22.2 Ações novas — semântica

| Ação | Capacidade | Resposta | Minecraft | Skyrim |
| --- | --- | --- | --- | --- |
| `wait` | `companion.control` | Imediata (`data.mode` = `"stay"` ou `"sandbox"`). Vale até outra ordem | Para onde está (ou em `position`); com `sandbox`, passeia num raio (padrão 6 m) | Pacote de espera; com `sandbox`, o sandbox vanilla no raio (padrão 7 m) |
| `interact` | `companion.interact` | Longa: `data.accepted`, fim em `companion.action_finished` (`action = "interact"`) | Anda até e usa porta, alçapão, portão, alavanca, botão, baú (abre e fecha) | Ativa porta, alavanca, baú, corpo |
| `use_ability` | `companion.abilities` (`params.list`: nomes) | Longa (`action = "use_ability"`) | Não declara nesta entrega | Feitiço, grito ou poção do conjunto dela |
| `appearance` | `companion.appearance` (`params.avatars`: nomes) | Imediata (`data.avatar`) | Preset de cores do corpo (os nomes do `CompanionExpression.skin`) | Avatar `baked` do `ModBridge.esp` (troca sem recarregar a célula) |
| `activate` (jogador) | `player.autopilot` | Longa: fim em `player.task_finished` (`action = "activate"`) | Mira e clique direito no bloco/entidade | Ativa a referência (como apertar E) |

- `interact`/`activate`: `entity_id` **ou** `position`; os dois vazios = o que está na mira (jogador) / o mais perto à
  frente (companheira). Fim com sucesso: `target` (id ou posição), `kind` (`door`, `trapdoor`, `gate`, `lever`,
  `button`, `container`, `corpse`, `npc`, `other`) e `state` (`open`/`closed`/`on`/`off`, quando fizer sentido). Falhas
  (`reason`): `not_found`, `too_far`, `unreachable`, `locked`, `interrupted`, `timeout`.
- `use_ability`: `target_id` ou `position`; vazio = ela mesma (cura, buff) ou o alvo de combate atual. Fim: `ability`,
  `target`; falhas: `unknown_ability`, `no_magicka`, `cooldown`, `no_target`, `interrupted`.
- `appearance`: `avatar` vazio = o padrão; fora de `params.avatars` → `INVALID_ARGUMENT` com `reason = "unknown_avatar"`
  (no Control API, a mensagem começa por `unknown_avatar:` — ver a nota abaixo). Quem confere a lista é o jogo.
  Resposta (`OK`): `data.avatar` (o nome aplicado; vazio = padrão) e `data.companion_id` (o id dela **agora**).
  Num jogo em que o avatar exige outro esqueleto (Skyrim: avatar masculino), aplicar pode **trocar a referência** da
  companheira: o jogo cria a nova no lugar, passa inventário (conferido item a item), nome, ordem atual e estado de
  seguidor, e apaga a antiga. Aí a resposta traz também `data.replaced` (o id antigo), e os eventos saem como
  `entity.removed` (source = antiga; `data.reason = "appearance"`, `data.replaced_by` = nova) e `entity.spawned`
  (source = nova; `data.reason = "appearance"`, `data.replaces` = antiga; payload `entity`). O host deve tratar isso
  como "a mesma companheira com id novo", não como sumiço. `spawn` com `variant` de outro esqueleto, reaproveitando
  a companheira, faz a mesma troca antes de responder (o `entity` da resposta é a nova).
  Recusa da troca → `UNAVAILABLE` com `reason`: `in_combat`, `downed`, `in_dialogue`, `in_scene` ou `busy` (outra
  troca em andamento). Falha → `ERROR` com `reason`: `create_failed`, `not_loaded` (a nova não carregou),
  `inventory_mismatch`, `swap_base: <motivo>`, `papyrus_unavailable`, `old_gone`, `load` (carregou um save no meio);
  em toda falha a nova é apagada, os itens voltam e a antiga fica como estava. No Control API a mensagem começa por
  `<reason>:` (`"in_combat: troca de esqueleto recusada agora"`).
- Validação no bridge (antes de chegar ao jogo): `wait` com `radius_m` negativo/não finito, `position` não finita em
  `wait`/`interact`/`use_ability`/`activate` e `use_ability` sem `ability` → `INVALID_ARGUMENT`.
- Ações longas (`interact`, `use_ability`, `activate`): a resposta só confirma o início (`accepted`); **todas** as falhas
  da lista (`not_found`, `too_far`, `unknown_ability`, `no_magicka`...) chegam no evento de fim, não como erro.
- **Regra de controle** (§22.5): enquanto o jogo segura a companheira, qualquer ordem → `UNAVAILABLE` com
  `data.cause`.
- Nota (implementação, v0.4.0): o status gRPC de erro só leva código e mensagem — o `data` do `CommandResult` não
  atravessa o Control API. Por isso `reason`/`cause` de um erro também vão no **texto** da mensagem
  (`"unknown_avatar: ..."`, `"o jogo está controlando a companheira (dialogue)"`); no Game Link o `data` continua.

### 22.3 Capacidades novas

| Capacidade | Lado | Cobre | `params` | Minecraft | Skyrim | Mock |
| --- | --- | --- | --- | --- | --- | --- |
| `companion.interact` | servidor | ação `interact` | — | sim | sim | sim |
| `companion.abilities` | servidor | ação `use_ability` | `list` (lista de nomes) | não | sim | sim (`heal`, `flames`) |
| `companion.appearance` | servidor | ação `appearance` | `avatars` (lista de nomes) | sim | sim | sim |
| `events.dialogue` | cliente | `dialogue.line` | — | não | sim | sim |
| `events.quest` | cliente | `quest.updated` | — | não | sim | sim |
| `events.location` | cliente | `location.changed` | — | não (depois: bioma/dimensão) | sim | sim |

`wait` usa `companion.control` (sem capacidade nova). `activate` usa `player.autopilot`. Os eventos novos da
companheira são cobertos por `events.companion`. Um shim ≤ 1.8 não declara nada disso; o bridge responde
`UNSUPPORTED` como sempre que falta a capacidade.

Parâmetros de sessão úteis a qualquer jogo, já previstos na §12: `params["up_axis"]` (`"y"` no Minecraft, `"z"` no
Skyrim; as posições no contrato **continuam em metros e no eixo do jogo**), `params["units_per_m"]` (Skyrim: `70`).

### 22.4 Eventos novos

| Evento | `source` / `target` | `data` | Capacidade |
| --- | --- | --- | --- |
| `companion.control_released` | a companheira | `cause`: `dialogue`, `scene`, `load`, `downed`, `game` | `events.companion` |
| `companion.control_restored` | a companheira | `cause` (a mesma do released) | `events.companion` |
| `companion.downed` | a companheira / quem derrubou | `cause` (`damage`, `fall`, `drown`, `fire`, ...), `health` | `events.companion` |
| `companion.recovered` | a companheira | `health` | `events.companion` |
| `companion.lost` | a companheira | `distance_m`, `reason` (`far`, `other_cell`) | `events.companion` |
| `dialogue.line` | quem fala / quem ouve | `text`, `topic`, `choice` (bool: escolha do jogador), `speaker_name` | `events.dialogue` |
| `quest.updated` | — | `quest` (id), `name`, `stage` (int), `objective` (texto), `state` (`started`, `objective`, `completed`, `failed`) | `events.quest` |
| `location.changed` | o jogador | `location` (id), `name`, `kind` (`city`, `town`, `dungeon`, `interior`, `wilderness`, `other`), `discovered` (bool: primeira vez), `previous` | `events.location` |

- No Minecraft, `companion.downed`/`companion.recovered` são emitidos **junto** com os `companion.shutdown` /
  `companion.rebooted` de sempre (compatibilidade): mesmo instante, `cause` igual — a causa do jogo (ex.:
  `minecraft:fall`); a categoria genérica (`damage`, `fall`, `drown`, `fire`, `explosion`, `projectile`, `freeze`) vai em
  `data.category`. Shims novos devem preencher `category` sempre; `cause` pode ser o id do jogo.
- `companion.lost` no Minecraft: além de `max(64, max_distance_m)` do dono, uma vez por afastamento (`reason = "far"`;
  rearma quando volta a menos de limite − 8 m) ou em outra dimensão (`"other_cell"`, com `distance_m = -1`).
- `dialogue.line` não é emitido no Minecraft (o chat já existe: `player.chat`).

### 22.5 Regra de controle

O jogo sempre pode retomar a companheira (cena, diálogo, missão, carregamento de célula, sangramento). Quando isso
acontece, o shim emite `companion.control_released` (`cause`) e passa a responder **toda** ordem a ela com `UNAVAILABLE`,
`message` = "o jogo está controlando a companheira (<cause>)" e `data.cause`. Quando o jogo solta, emite
`companion.control_restored` e volta a aceitar ordens; a ordem anterior **não** é retomada sozinha (o host decide). O
`ListCompanions` mostra o estado em `extra.control` (`"host"` ou `"game"`) e `extra.control_cause`. No Minecraft, só o
`downed` libera o controle (é o `shutdown` de hoje); o mock simula `dialogue` (§22.7).

Exceções (compatibilidade com o 1.6, decididas na implementação do Minecraft):
- `expression` e `rename` são cosméticas e continuam aceitas com o controle liberado. `appearance` segue a regra.
- No Minecraft, ao religar (`rebooted`/`control_restored` com `cause = "downed"`), ela volta a seguir o dono, como desde o
  1.6 (`rebooted.following`). Nos outros jogos vale a regra geral: nada é retomado sozinho.
- `interact` recusado de saída (alvo inexistente ou longe demais para tentar): resposta OK com `data.accepted = false` e
  `data.reason`, e o `companion.action_finished` da falha sai em seguida, sem interromper a ação em andamento.

### 22.6 SDK (`ModBridge.Sdk`)

- `CompanionApi`: `WaitAsync(id, sandbox = false, radiusM = 0, position = null)`, `InteractAsync(id, entityId = null,
  position = null)`, `UseAbilityAsync(id, ability, targetId = null, position = null)`, `SetAppearanceAsync(id, avatar)`.
- `PlayerTasksApi` (ou a fachada equivalente do `Player.Task`): `ActivateAsync(entityId = null, position = null)`.
- `CapabilityNames`: `CompanionInteract`, `CompanionAbilities`, `CompanionAppearance`, `EventsDialogue`,
  `EventsQuest`, `EventsLocation` (nas listas `Game`/`All`).
- `EventTypes`: `CompanionControlReleased`, `CompanionControlRestored`, `CompanionDowned`, `CompanionRecovered`,
  `CompanionLost`, `DialogueLine`, `QuestUpdated`, `LocationChanged`.
- Ferramentas da IA genéricas novas (só aparecem com a capacidade): `esperar` (`companion.control`), `interagir`
  (`companion.interact`), `usar_habilidade` (`companion.abilities`, enum com `params.list`) e `mudar_aparencia`
  (`companion.appearance`, enum com `params.avatars`); `ativar` para o Player IA (`player.autopilot`).

### 22.7 Mock

O adaptador `mock` declara tudo da §22.3 e simula: `wait` (para/passeia), `interact` com uma porta `mock:door` e um baú
`mock:chest` no mundo (abre/fecha, `kind`/`state` corretos, ~300 ms), `use_ability` (`heal` cura o alvo em 5;
`flames` fere 4; custa "magia" em `parameters.magicka`, 50 no máximo, +5/s; sem magia → `no_magicka`), `appearance`
(`default`, `red`, `blue`), `activate` do jogador (mesma porta/baú). Eventos simulados por comando de teste no chat do
mock (`/mb dialogue <texto>`, `/mb quest <id> <stage>`, `/mb location <id> <kind>`, `/mb downed`, `/mb scene <ms>`):
`dialogue` e `scene` liberam o controle da companheira (released → restored), `downed` emite downed e, 2 s depois,
recovered. `location.changed` também sai sozinho quando o jogador cruza `x = 100` (`mock:town` ↔ `mock:wilds`).
Simplificações do mock (v0.4.0): `companion.lost` não é simulado; a porta e o baú não trancam (o cofre e o portão
do complemento trancam, §22.9); um NPC no
`interact` só "conversa" (`kind = "npc"`, sem `state`); a porta fica no bloco (-4, 64, 3) e o baú em (2, 64, -3).

### 22.8 Skyrim (adaptador `skyrim`, id de jogo `skyrim`)

Mapeamento completo, capacidades por marco e roteiros em [desenho/SKYRIM.md](desenho/SKYRIM.md) §5–§8
e [jogos/skyrim](jogos/skyrim/README.md). Convenções: entidade = RefID em hex (`"0x00012345"`); forma base =
`"Plugin.esm|0xLLLLLL"` (id local de 24 bits; ESL: 12 bits); posição em metros (unidades do jogo / 70), eixo z para
cima; ângulos em graus (yaw 0 = norte, +y, sentido horário); `world` = o espaço de mundo ou a célula interior
(`"Tamriel"`, `"WhiterunDragonsreach"`); `save_id` = GUID do personagem (co-save do SKSE).

`move_to` (e o andar até o alvo de `interact`/`use_ability`/`craft`) para um destino em **outro lugar** (outra célula
interior ou outro espaço de mundo, atrás de uma porta de carregamento): se a célula dela não está carregada (o jogador
já passou a porta), a companheira **reaparece ao lado do jogador** — como os seguidores do jogo — e anda dali até o
destino; ela **não atravessa a porta andando**. Com a célula dela carregada, o pacote de viagem leva até a porta.

### 22.9 Complemento (objetos, itens obtidos, estação e habilidades de ferramenta)

Aditivo dentro do mesmo 1.9 (a versão não muda; um shim 1.9 que não implemente o complemento só não declara
`world.objects` nem as habilidades novas). Fecha quatro lacunas: listar os objetos por perto, saber o que uma
interação rendeu (inclusive minerar um veio), escolher a estação do `craft` e destrancar/acender como habilidades.

**`World.GetObjects`** (op `get_objects` = 28 do `Command`; payload `objects` = 19 do `CommandResult`; capacidade
`world.objects`). Só lista, em vocabulário neutro: quem decide o que usar é o host (§21).

| Campo do pedido | Significado |
|---|---|
| `session` | A sessão |
| `center` (`Vec3`) | Centro da busca; vazio = o jogador principal |
| `radius_m` | Raio em metros; 0 = 16; máximo 64 (fora de 0..64 ou não finito → `INVALID_ARGUMENT`, no bridge) |
| `kinds` | Só estes kinds; vazio = todos (string vazia na lista → `INVALID_ARGUMENT`) |
| `world` | Mundo; vazio = o do jogador principal (desconhecido → `NOT_FOUND`) |
| `limit` | Máximo de objetos; 0 = 64; máximo 256 (fora → `INVALID_ARGUMENT`) |

Resposta `ObjectsResponse { world, objects, truncated }`. O **bridge** ordena do mais perto para o mais longe
(`distance_m`, depois `id`), corta em `limit` e marca `truncated = true` se cortou — o shim pode mandar fora de ordem
e mais que o limite. Prazo: padrão + 1000 ms.

`WorldObject`:

| Campo | Significado |
|---|---|
| `id` | Aceito pelo `interact` da companheira e pelo `activate` do jogador. Minecraft: `"block:x,y,z"` (bloco) ou o UUID (item no chão); Skyrim: o RefID em hex; mock: `mock:door`, `mock:forge`... |
| `kind` | `door`, `container`, `corpse`, `ore_vein`, `station`, `light`, `lever`, `button`, `bed`, `item`, `other` |
| `name` | Nome exibido pelo jogo |
| `position` | Onde está (metros) |
| `state` | `open`/`closed` (porta, contêiner), `on`/`off` (alavanca), `lit`/`unlit` (luz, fornalha), `""` |
| `locked`, `lock_level` | Trancado e o nível: Skyrim `novice`, `apprentice`, `adept`, `expert`, `master`, `key` (só com chave); Minecraft `redstone` (porta/alçapão de ferro) |
| `base` | A forma base (Skyrim `"Plugin.esm\|0xLLLLLL"`; Minecraft o id do bloco/item) |
| `distance_m` | Distância até o centro |
| `extra` | `station` (tipo da estação), `ore` (minério do veio), `item` (`"id xN"`, item no chão), `door_type` (Minecraft), `empty` (contêiner vazio, quando o jogo sabe) |

Tipos de estação (`extra.station`, e o `station` do craft): Skyrim `forge`, `smelter`, `workbench`, `grindstone`,
`alchemy`, `enchanting`, `cooking`, `tanning`; Minecraft `crafting_table`, `furnace`, `smelter` (alto-forno),
`cooking` (defumador, fogueira), `anvil`, `smithing_table`, `grindstone`, `stonecutter`, `loom`, `cartography_table`,
`alchemy` (suporte de poções), `enchanting`. Os `params` de `world.objects` trazem `max_radius_m`, `default_radius_m`,
`max_limit`, `kinds` (os que o jogo informa) e `stations`.

**Itens obtidos.** O fim do `interact` (`companion.action_finished`) e do `activate` (`player.task_finished`) passa a
trazer `items` (lista `"id xN"`, vazia se nada): o que veio de saquear um contêiner/corpo ou de minerar um veio. Minerar
= interagir com um `ore_vein`: sem picareta → falha `missing_tool` com `needed = "pickaxe"`; mochila cheia →
`inventory_full`; trancado → `locked` com `lock_level`. No Minecraft `items` vem sempre vazio (abrir um baú só abre;
minério é bloco, quebrado com `break_block`).

**Estação no craft.** `CompanionCraft.station` (3; vale para `ControlCompanion.craft` e `Player.Task.craft`): o tipo
(`forge`...) ou o `id` de um objeto; vazio = o jogo escolhe a mais perto que serve a receita. Estação que não serve ou
não existe por perto → fim com falha `no_station` (com `station`); o sucesso traz `station` quando uma foi usada.

**Habilidades de ferramenta** (`use_ability`, declaradas em `params.list` de `companion.abilities`; não gastam magia):

| Habilidade | Alvo | Fim / falhas |
|---|---|---|
| `unlock` | O objeto trancado (`target_id`) | Sucesso: `locked = false`, `lock_level`, `state`. Falhas `no_target`, `not_locked`, `too_far`, `too_hard` (nível acima do que ela abre, ou só com chave), `no_lockpick` |
| `light_torch` | Vazio = a tocha na mão; ou uma luz do mundo (`kind = light`) | Sucesso com `state = "lit"`. Falhas `no_target`, `no_torch` (Skyrim) |

**Mock.** Declara `world.objects` e `list = ["heal", "flames", "unlock", "light_torch"]`. Objetos além da porta
(-4, 64, 3) e do baú (2, 64, -3): veio `mock:ore_vein` (-8, 64, -8; dá `mock:ore x1` por mineração, ~600 ms, precisa de
picareta), forja `mock:forge` (8, 64, 8; `extra.station = "forge"`), cofre `mock:strongbox` (8, 64, -8; contêiner
trancado `adept` com `mock:gold x3`), portão `mock:gate` (-8, 64, 8; porta trancada `master`) e braseiro
`mock:brazier` (0, 64, 9; luz apagada); itens no chão entram como `kind = item`. `mock:caves` não tem objetos.
`unlock` precisa de `mock:item/lockpick` na mochila (não gasta), anda até o alvo e leva ~800 ms; `master`/`key` →
`too_hard`. `light_torch` sem alvo acende a tocha dela (`extra.torch = true` no estado). Receita nova
`mock:item/iron_dagger` (1 `mock:ore`, estação `forge`); as outras não pedem estação (`crafting_table`/`workbench`
também servem). Simplificação: a estação vale se estiver a até 32 m de quem fabrica (não anda até ela).

**Minecraft.** Declara `world.objects` (lado servidor; liberada no relay como leitura). Lista blocos que se usam com
o clique direito no raio (só chunks carregados) e os itens no chão; `id` `"block:x,y,z"` aceito pelo `interact` e pelo
`activate` (cliente). Não há `corpse` nem `ore_vein`. Trancado = porta/alçapão de ferro (`lock_level = "redstone"`).
O craft fabrica na mesa de trabalho (`station` vazio, `crafting_table`, `workbench` ou o id de uma mesa) e, com `station =
"furnace"`, FUNDE até sair o item pedido (o RESULTADO: `minecraft:iron_ingot`), com o material e o combustível que ele carrega,
na fornalha vazia mais perto ou na que ele carrega (põe e recolhe); falhas `missing_materials`, `missing_fuel`, `no_station`,
`no_space_for_table`. `companion.craft` declara `params.stations = "crafting_table,furnace"`. Outra estação → `no_station`. Não declara `unlock`/`light_torch` (não declara `companion.abilities`).
`TODO(fase-8, minecraft)`: contêiner trancado por `LockCode` ainda não sai como `locked`.

**Skyrim (plugin nativo).** Implementa o `get_objects` com RefIDs (portas com `lock_level`, contêineres, corpos,
veios `ore_vein` com `extra.ore`, estações pelo keyword do móvel, luzes, alavancas, camas e itens soltos), `items` no
fim do `interact`/`activate`, o `station` do craft e as habilidades `unlock` (gazua ou feitiço; `no_lockpick`,
`too_hard`, `not_locked`) e `light_torch`; declara `world.objects` e as duas habilidades. O adaptador `skyrim` já lista
`world.objects` (`TODO(fase-8, skyrim)`); o `mb-shim` não muda (o JSON é genérico).

SDK: `World.GetObjectsAsync(center, radiusM, kinds, limit, world)`, `WorldObject` (`Station()`, `Ore()`,
`ItemText()`, `IsKind()`), `ObjectKinds` (kinds, limites, `ItemsOf(data)`), `CraftStations`, `CommonAbilities`
(`Unlock`, `LightTorch`), `CapabilityNames.WorldObjects`, sobrecargas `Companions.CraftAsync(id, item, count, station)`
e `Player.CraftAsync(item, count, station)`. Ferramenta da IA `procurar_objetos` (`world.objects`, companheira e
jogador; só leitura).

### 22.10 Declaração parcial de `player.autopilot` e `player.tasks`

Um jogo pode declarar `player.autopilot` ou `player.tasks` com só **parte** das ações, listando as que existem em
`params.actions` (lista de nomes, ex.: Skyrim `player.autopilot` → `["activate", "stop"]`, `player.tasks` →
`["craft", "stop"]`). Sem `params.actions`, valem todas as ações da capacidade (Minecraft, mock). Uma ação fora da
lista responde `UNSUPPORTED`; o host e a IA devem oferecer só as listadas (SDK: `Player.SupportsAction(nome)`).

Motivo de falha adicional na mineração de veio (`ore_vein`, §22.9): **`depleted`** — o veio esgotou (Skyrim: 3
minérios por veio por sessão de jogo, 1 por interação).

## 23. Ouvir o microfone e o jogo (serviço `Listening`)

Guia de uso, medições e limites: [AUDIO.md](AUDIO.md). Contrato em `control.proto`. O Game Link e o protocolo dos jogos
não mudam: vale para qualquer jogo, sem nada nos mods.

- **Quem pode**: só quem iniciou o bridge. O Studio cria uma chave por execução, entrega ao processo do bridge em
  `MODBRIDGE_AUDIO_KEY` e a manda no metadado `x-modbridge-audio-key`. Sem ela, os três rpcs respondem
  `PERMISSION_DENIED`; num bridge iniciado sem chave, sempre. Não existe método no SDK, na CLI nem no MCP.
- `Listen` (fluxo nos dois sentidos): a 1ª mensagem (`ListenConfig`) abre a fonte; as seguintes trocam os ajustes na hora.
  O dispositivo fica aberto só enquanto a chamada existir e sem `muted`; ao terminar, fecha em até ~100 ms. Uma escuta
  por fonte. Respostas: `opened`, `level` (~10/s), `segment` (PCM s16le 16 kHz mono), `discarded` (com o motivo) e
  `problem`. O áudio vai só para quem abriu a chamada: nunca por `Events`, nunca para o disco.
- Fontes: `MICROPHONE` (o dispositivo escolhido, ou o padrão de comunicação do Windows, acompanhando a troca; o
  escolhido que sumiu é esperado, nunca trocado por outro) e `GAME` (*process loopback* do processo da sessão; se não der,
  erro — nunca o som do sistema).
- Detecção: `trigger_db` é o primeiro filtro; acima dele, o Silero VAD (`mb-media/src/listen/vad.rs`) decide se é fala. O
  trecho termina por silêncio de FALA (`end_silence_ms`), não de volume.
- `cancel_echo` (1.11, só no microfone): abre com o cancelamento de eco do Windows, que desconta o que sai pela caixa de som. Onde o
  Windows não oferece, abre do jeito comum.
- `PublishHeard`: transforma uma transcrição em evento.

| Evento | source | data |
| --- | --- | --- |
| `player.voice` | o jogador deste computador (vazio se o jogo não disser) | `text`, `confidence` (0 a 1), `duration_ms`, `language`, `push_to_talk` (apertou a tecla para falar) |
| `hearing.speech` | — | os mesmos (`push_to_talk` sempre falso) |

`player.voice` é tratado como o chat do dono. `hearing.speech` pode ser um NPC ou outra pessoa: é **contexto, nunca uma
ordem**. Os dois não exigem capacidade do jogo.

O Studio só abre uma fonte quando ela está ligada na tela Áudio, sem mudo, com um jogo conectado, um projeto rodando que
declara aquele evento **pelo nome** (`[OnEvent("player.voice")]` ou `WakeOn`; curinga não conta) e o modelo de fala
baixado — ou durante o teste da tela.

Testes, sem tocar em dispositivo: `MODBRIDGE_AUDIO_FAKE_MIC` e `MODBRIDGE_AUDIO_FAKE_GAME` = um WAV PCM de 16 bits no lugar
de cada fonte.

## 24. A companheira fala (`ctx.Voice`)

Guia de uso: [AUDIO.md](AUDIO.md#a-companheira-fala). O áudio vem do motor-llm (protocolo 6: `Padroes`, `Voz`, `Falar`) e sai
pelo jogo, quando ele sabe tocar a voz (§25), ou pela saída de som do computador, já posicionada (§25.4).

- **Quem liga**: só a tela Áudio (`audio.json`, seção `companion`, sob o mesmo selo do §23: editado por fora, desliga). Scripts,
  CLI e MCP não têm método para isso. Fora do Studio, `ctx.Voice.Available` é falso e `Speak` devolve falso.
- **API**: `bool Speak(text, VoiceEmotion emotion = Neutral, double intensity = 0.4, bool urgent = false,
  string? companionId = null)` (`companionId` = de onde a voz vem; nulo = do centro, só neste computador), `Available` e
  `Stop()`. Volta na hora e nunca lança. Verdadeiro = entrou na fila, não que foi ouvida até o fim.
- **Emoções**: `Neutral`, `Happy`, `Whisper`, `Angry`, `Afraid`, `Sad`, `Surprised` = `neutra`, `alegre`, `sussurro`, `raiva`, `medo`,
  `triste`, `surpresa` no motor. A voz e o modelo são os padrões do motor; o ModBridge não escolhe.
- **Fila**: uma fala por vez e até duas esperando (a mais velha sai). Descarta a que esperou mais de 6 s e a que não começou a
  soar em 10 s. `urgent` corta a atual e esvazia a fila. Emojis e marcas saem do texto; acima de 600 letras, corta no fim de
  uma frase.
- **O usuário fala**: a primeira leitura de fala no medidor do microfone baixa o volume dela; se continuar, a fala é cortada e a
  fila esvazia. Um "aham", tosse ou risada só baixa o volume por um instante e sai do histórico como `aside`, sem evento. Com
  `softInterrupt` desligado, corta com ~0,3 s. As falas novas que não forem urgentes esperam ele terminar. Depois que o microfone ouvir a própria companheira (caixa de som), o corte
  passa a depender da transcrição, até a saída de som mudar.
- **Eco**: um trecho ouvido é dela (`own_voice` no histórico, sem evento) quando coincide no tempo com uma fala (+0,4 s) e o
  texto é o mesmo pela regra do eco do jogo, com 3 palavras ou mais ou metade do trecho coberta por ela.
- **Motor antigo** (protocolo 5 ou menos), sem voz pronta, sem aceite online ou fechado: a voz fica indisponível, com o motivo na
  tela. Nada falha no projeto.
- **Nativos**: `Compartilhado/PartnerMood.cs`. A IA pode começar a resposta com `[alegre]`, `[medo forte]`...; a marca é retirada
  antes de o texto ir ao jogo, mesmo com a voz desligada.

- **Texto dos nativos** (pt-BR): `Compartilhado/PartnerSpeech.cs`. `Style` vai no pedido da IA; `Natural` tira interjeição solta
  no começo, vocativo ("amigo", "parceiro" e, com um jogador só, o nome dele), gesto narrado, marcação, emoji e o segundo "!".
  Só remove enfeites: nenhuma palavra é trocada, e comandos (`!parar`) ficam. Vale para o texto do jogo e para a voz.
- **Por extenso**: números, medidas e siglas são expandidos só no que vai ao motor, e só com voz de idioma `pt`.

Testes: `IVoiceDevice` e `ITextToSpeech` têm versões falsas; nenhum teste abre uma saída de som.

## 25. A voz pelo jogo (protocolo 1.10)

O jogo só toca, na posição da companheira, o som que recebe. Texto, voz, fila, corte e volume são do host. Só trafega som
gerado por IA: não existe caminho para o microfone.

### 25.1 Contrato

- `PROTOCOL_MINOR = 10`. O bridge 1.10 aceita shims 1.0 a 1.10. Capacidade nova `companion.voice` (Minecraft, lado servidor, e
  mock; o Skyrim não declara), com `codec` (`ima_adpcm`), `sample_rate`, `max_piece_bytes`, `max_seconds`, `default_range_m`
  e `max_range_m`.
- Ação `voice = 27` do `ControlCompanionRequest`: `CompanionVoiceChunk { utterance, seq, data, sample_rate, end, cancel, volume,
  range_m, skip_owner, skip_others }`. Responde na hora com `data.owner` (o dono vai ouvir pelo jogo) e `data.listeners`. Não
  mexe na ação em andamento e vale mesmo com o jogo segurando a companheira (§22.5).
- `data`: IMA ADPCM mono, 4 bits por amostra (~12 KB/s a 24 kHz). Cada pedaço se decodifica sozinho: `int16` LE (valor de
  partida), `uint8` (índice do passo), `uint8` 0 e as amostras, os 4 bits de baixo primeiro.
- `seq` começa em 0; repetido ou atrasado é descartado com OK. `utterance` novo substitui a fala anterior dela.
- Recusas `UNAVAILABLE`, com a mensagem começando por `voice_unknown`, `voice_rate`, `voice_too_long` ou `voice_busy`.
- SDK: `CompanionApi.SendVoiceAsync`. Quem usa é a voz do Studio; os scripts usam `ctx.Voice.Speak(..., companionId:)`.

### 25.2 Minecraft: servidor (`server/relay/VoiceRelay`)

Vale no mundo integrado, em LAN e no servidor dedicado. O servidor confere e repassa (`McVoice`), sem decodificar nem guardar.

| Limite | Valor |
| --- | --- |
| Pedaço | até 12 004 bytes (1 s), 8 a 24 kHz |
| Duração de uma fala | 60 s |
| Ritmo | até 3 s adiantado em relação ao tempo real |
| Falas ao mesmo tempo | 1 por companheira, 2 por dono, 8 no servidor |
| Falas começadas | 40 por minuto por dono |
| Alcance | 32 m (padrão e máximo) |

- **Quem ouve**: escolhido no começo da fala; quem chega perto no meio ouve o resto. Quem fica de fora sai no log do servidor, com o motivo. Precisa ter o mod com voz, enxergar a companheira (a mesma regra do
  rastreamento, §13.3) e estar dentro do alcance. Quem se afasta mais de 8 m além dele deixa de receber o som.
- **Permissão**: grupo `companion.voice` (§13.4), ligado por padrão junto com `companion`. Só a própria companheira: nem
  `npc.any` faz a de outro jogador falar.
- **Compatibilidade**: `McClientHello.voice` e `McClientState.voice` dizem que o cliente toca a voz. Um cliente anterior não os
  manda e não recebe nada; num servidor anterior a capacidade não aparece e a voz sai pelo Studio do dono.

### 25.3 Minecraft: cliente (`client/voice/VoicePlayer`)

Uma fonte mono do OpenAL do jogo por fala, nos olhos da entidade, acompanhando-a a cada quadro. Volume cheio até 2 m e queda
linear até o alcance. Começa com 0,2 s guardados e volta a guardar se faltar som. O volume é o da categoria **Voz/Fala** das
opções de som do jogo (0 = mudo). Som pausado com o jogo; fala abandonada some em 5 s.

### 25.4 Host

- `GamePlayback` manda pedaços de 200 ms, até 1,5 s adiantados, e nada toca no Studio enquanto o dono ouvir pelo jogo. Se o
  primeiro pedaço responder `owner = false`, falhar ou demorar mais de 1,5 s, a fala sai pelo Studio; se falhar no meio, o
  Studio continua do ponto em que o jogo parou. Quando é só demora do jogo, os outros continuam ouvindo por ele (fala nova, `skip_owner`).
- Sem a capacidade (Skyrim, mods anteriores), `VoiceDirection` posiciona a voz em estéreo: consulta dono e companheira a cada
  120 ms durante a fala, e o volume de cada ouvido desliza ao longo de cada pedaço de 60 ms. Sem posição, ou em mundos
  diferentes: centro.
- **Eixos** (`VoicePlace.From`): `up_axis = "y"` (Minecraft): yaw 0 = +z, 90 = -x. `up_axis = "z"` (Skyrim): yaw 0 = +y, 90 = +x.
- **Ajustes** (`audio.json`, seção `companion`): `directional` (sim), `minimumVolume` (35) e `othersHear` (sim). Um arquivo sem
  eles continua com o selo válido. Com `directional` desligado, o dono ouve do centro, pelo Studio, e os outros pelo jogo.
- O eco e "ela se cala quando eu falo" (§24) valem do mesmo jeito: a fala conta como tocando até o jogo terminar, e o corte
  manda `cancel`.

### 25.5 Boca, emoção e volume (protocolo 1.11)

Campos novos do `CompanionVoiceChunk`; um mod anterior os ignora e só toca o som.

- `mouth = 11`: um byte por quadro de 40 ms do pedaço. 4 bits de baixo = abertura (0 a 15); 4 de cima = formato (0 neutro, 1 A, 2 E,
  3 I, 4 O, 5 U). O host calcula pelo som (`Speaking/VoiceMouth.cs`); o jogo só anima, no relógio do próprio áudio.
- `emotion = 12`: no primeiro pedaço (`happy`, `sad`, `angry`, `afraid`, `surprised`, `whisper`; vazio = neutra).
- `set_volume = 13`: muda o volume na hora, também do que já chegou; `data` vazio e `seq` não conta.
- `McVoice` (servidor → clientes do Minecraft): os mesmos, em `mouth = 10`, `emotion = 11` e `set_volume = 12`.
- O Skyrim declara `companion.voice` desde o plugin 0.7.0: saída própria, posicionada pela câmera, com distância, parede e eco.

### 25.6 Dono de coisas (protocolo 1.11)

`WorldObject.extra["owned"]` (bool): mexer ali seria crime para o jogador, pela conta do próprio jogo. Sem certeza, a chave não vai. O
modo autônomo só abre um baú com `owned = false`.

## 26. Co-op entre computadores (protocolo 1.11)

De 2 a 8 jogadores, cada um com o próprio jogo e o próprio save, na mesma rede, por VPN ou por link (§26.12). Só para jogo que
declare as três capacidades (hoje, o Dark Souls III e o Resident Evil 4 remake) ou a do progresso (`coop.progress`, §26.8). Quem só
tem a do progresso divide portas e chefes, sem mostrar os outros. O jogo oferece primitivas; as regras são do host C# (`ModBridge.Coop`).

### 26.1 Três caminhos

| Caminho | Garantia | Passa por |
| --- | --- | --- |
| Poses, a cada 20 ms | nenhuma: perdeu, vale a próxima | jogo → bridge → bridge → jogo (`coop_poses`); o C# não as vê |
| Mensagens da sala | chegam, em ordem | `Coop.Send`/`Coop.Watch`: JSON do `ModBridge.Coop` (`CoopMessages.cs`) e a voz |
| Primitivas | resposta do jogo | `Coop.Control` → `Command.coop` |

- **Porta** UDP 47810 (QUIC, criptografado), aberta só enquanto existir sala. Control API e Game Link seguem só em `127.0.0.1`.
- **Tamanho**: o host escolhe 2, 4 (padrão) ou 8 ao abrir (`CoopRoomSizes`). Oito pedem uns 8 Mbit/s de envio do host
  ([medição](benchmarks/2026-12-26-coop-8-pessoas.md)).
- **Convite**: endereço, porta, segredo e identidade do host; vale para uma sala. O host ainda aprova cada entrada (60 s).
- **Antes de entrar**: `Coop.Peek` mostra, só a quem tem o convite, quem abriu, quantos estão, quantos cabem, o jogo, as versões e as
  regras. Não entra nem avisa o host. Jogo, versões e regras são o que o host C# escreveu com `Coop.Describe`; `CoopRoomCard` lê e
  escreve.
- **Convite para `127.0.0.1`** (testes): os dois lados abrem a porta só neste computador.
- **Entrada**: jogo, versões do jogo, do ModBridge e do protocolo
  precisam ser iguais; a recusa diz o que difere.
- **Queda**: só depois de 15 s sem nada do outro lado; numa falha menor, os avisos atrasam e chegam. A vaga então espera 10 s. O host saiu da sala: ela acaba. O jogo fechar não acaba com ela (§26.11).
- O bridge do host só aceita de um convidado poses das chaves dele e descarta salto impossível, salvo
  outro mundo ou `TELEPORTED`, no máximo a cada 2 s. Insistindo 1 s no lugar novo, vale: o aviso pode ter se perdido.
- **Salto impossível**: mais de 60 m/s, mais 8 m de folga. O jogo do host troca os 60 pelo parâmetro `max_speed_mps` da capacidade
  `coop.pose` (a maior velocidade que algo alcança nele, veículos inclusive); vale de 10 a 150. O do convidado não conta.
- **Envio**: 1% de perda, comum no Wi-Fi, não freia as poses: cada ligação sempre pode ter 24 KiB a caminho.

### 26.2 Chaves

`participante << 24 | número`, iguais em todos. Participante 1 = host da sala. Número 1 = o jogador, 2 = a companheira dele,
`0x000010`+ = aliados do jogo (só do host), `0x000100`+ = inimigos (só do host), `0x800000`+ = itens no chão (só do host).

### 26.3 Primitivas (`CoopRequest`)

| Ação | O jogo faz |
| --- | --- |
| `stream` | Liga o envio de poses do que foi compartilhado; com `unpaused_menus`, menus não pausam o mundo |
| `share` · `unshare` | Põe (ou tira) uma entidade local nas poses. `every` = 1 a cada N quadros. Repetir a chave atualiza |
| `puppet_spawn` | Cria um boneco sem IA, fora do save, que não causa dano. Base de item = objeto parado no chão. Responde `data.entity_id`, em até 8 s |
| `puppet_bind` | Uma entidade daqui passa a seguir as poses da chave, sem IA e sem causar dano |
| `puppet_remove` | O criado some; o ligado volta a ser do jogo |
| `puppet_equip` · `puppet_action` | Equipamento visível inteiro, ou só `body` (corpo e roupa do amigo mudaram); um gesto. `hand` pode trazer o golpe, como o jogo o conhece |
| `door` | Abre ou fecha, sem atravessar nem destrancar, sem gerar `coop.door` |
| `life` | Impõe vida e morte (`max_health` 0 = mantém), ou tira `damage`. Vida em entidade caída = ela se levanta; `dead` no jogador caído = ele morre pelo caminho normal do jogo |
| `guard` | Golpe local nesta entidade vira `coop.hit`, e quem hospeda decide a vida. O jogo pode mostrar a perda na hora, e devolvê-la se não for confirmada |
| `loot_read` | Responde `data.items`: lista de mapas `id`, `name`, `count`, `quest`, `money`. Não muda nada |
| `loot_take` | Dá os itens ao jogador. `quest` = move o item verdadeiro do corpo, não cria outro. `effect` diz o que sai do corpo ou baú |
| `loot_lock` | Ativar vira `coop.loot_requested`, sem menu; a companheira também não mexe nele |
| `loot_remove` | Tira estes itens do corpo ou baú deste jogo, sem dar a ninguém: outro jogador ficou com eles |
| `experience` | Dá ao jogador `amount` de experiência por um inimigo derrotado (`entity_id`; vazio = ele não está neste jogo). Ver §26.5 |
| `progress_watch` · `progress_apply` | O progresso no save de cada um (1.15): §26.8 |
| `respawn` | Quem morre espera a sala: §26.9 |
| `terms` | A vida dos inimigos com mais gente e a dificuldade de quem hospeda: §26.13 |
| `menu` | A sala, para o menu do ModBridge dentro do jogo: §26.14 |
| `confirmed` | Num convidado: que inimigos existem no jogo de quem hospeda. O que sobra aqui se esconde (abaixo) |
| `summon` | Este inimigo do mapa nasce aqui também, com o mesmo número e, com `birth`, no lugar e do jeito em que o outro jogo o pôs. `data.refused` = já foi derrotado aqui; `data.waiting` = ainda não dá, peça de novo |
| `reset` | Fim da sala: para o `progress_watch`; poses, bonecos, `guard`, travas e jogador caído voltam ao normal. Sempre seguro repetir |

**Inimigos**: valem como estão no mundo de quem hospeda. `COOP_POSE_FLAG_CALM` = ele ainda não viu ninguém lá, e no dos outros segue o de lá em
vez de atacar. Se viu alguém no jogo dessa pessoa, a pose dela diz qual em `CoopPose.seen_by`, e o de lá passa a vê-la também. No jogo que os espelha (`Rules::mirrored`, no `mb-coop`), a cópia
também anda por onde o de lá anda e repete cada golpe dele (`CoopPose.blow` e `blows`), até 60 m de quem hospeda; além disso, decide o
jogo de quem está perto.

**26.3.3 O convidado só vê os inimigos que existem no jogo de quem hospeda** (só com `confirmed` em `coop.combat`). Quem hospeda publica em
`WorldState.extra` os lugares que o jogo dele tem com os inimigos no mundo (`places`) e os que ainda carrega (`coming`), em nomes que são do
jogo. O host só repassa um lugar depois de 2 s aberto e depois de anunciar os inimigos dele; com a lista de inimigos cortada pelo limite, nenhum.

- Vai a cada convidado em `confirmed`, a cada segundo e quando muda. Sem notícia por 3 s, com `enabled = false`, na queda e no fim da sala, todos voltam.
- **Sobra** num lugar confirmado: some por inteiro (imagem, som, corpo, golpe, inteligência), sem morrer, sem ir para o save e sem a
  história notar. Volta no instante em que é anunciado, antes de ser ligado. Num lugar que ainda chega, espera escondido por até 5 s.
- Nunca some: chefe, quem está numa cena ou preso a alguém, quem a pessoa feriu há pouco. Quem já apareceu só some calmo, fora da vista e a 25 m ou mais.
  Depois de uma queda, só com 5 s de notícia sem falha.
- **Nasceu de um gatilho do convidado** (mais de 5 s depois de o lugar abrir): fica à vista e vira `coop.stray`; quem hospeda recebe `summon`. Só some se ele
  responder que já o derrotou. Mesmo recusado, o pedido volta a cada 10 s: se quem hospeda carregou um save em que ele vive, a recusa é retirada.
- **Quem hospeda morto**, à espera da sala (`leads`): a fase é de quem segue vivo. Ninguém fica escondido, nem as ondas novas; tudo o que nasce é pedido a ele e,
  quando ele volta, nada some por isso.
- **Falta** no convidado: ele recebe `summon` primeiro, a cada 2 s (10 s depois de dez vezes), e só se não nascer é que se cria a cópia. Quem nasceu na partida (`dynamic`) é sempre cópia.
- **De onde ele nasceu** (`CoopBirth`, nos dois sentidos): o jogo pode mudar a ficha antes de autorizar o nascimento (um reforço longe da câmera, um
  bicho que sai de um corpo). O adaptador guarda o lugar, o giro e o resto (`sheet`, um texto só dele) naquele instante. Vai em `extra["birth"]`
  da leitura do inimigo e em `data["birth"]` do `coop.stray`: uma lista com x, y, z, giro, lugar e ficha. Quem recebe confere se o lugar está
  carregado e tem chão; se não, responde `waiting` e nada nasce. Quem o jogo daqui já autorizou fica como está: é um só.
- **À espera** (`extra["waiting"]` = true): o jogo já o criou, mas uma peça do cenário o segura fora do mundo (armário, porta, duto). Quem hospeda não o anuncia
  e o convidado não o esconde nem o pede. Quando sai num jogo, sai no outro: o convidado o pede (`coop.stray`), e o `summon` acorda o de quem hospeda;
  ligado ao de quem hospeda, o do convidado acorda. Insiste a cada segundo, e acordar quem já saiu não faz nada.
- **Caiu no convidado antes de ser ligado** (`coop.stray` com `data["fell"]`, `summon` com `fell`): cai também em quem hospeda, repetido a cada 2 s até ele responder que já caiu,
  no máximo dez vezes. O que caiu com a rede fora não vale.
- "Derrotado" é só o que os dados guardados do jogo dizem. Lugar fechado ou cena desligada é `waiting`.
- Quem hospeda, ou o convidado, com versão antiga: nada se esconde. Um `summon` sem `birth` vale como antes: a ficha daqui, onde ela está.

**A luta emprestada** (só com `guided` e `mirrored`): o inimigo que luta com um convidado é movido pelo jogo desse convidado. Ele manda a pose
do inimigo com o próprio participante na chave, o mesmo número e `CoopPose.fight`: `ASKS` (peço), `LEADS` (movo) ou `GIVES_BACK` (devolvo). Quem
hospeda decide, diz com quem o inimigo está em `led_by` e, quando ele é de um convidado, segue as poses dele e as repassa a todos.

- Um só de cada vez. Quem o tem fica com ele; entre os que pedem, vai para o mais perto e, no empate, o de número menor. Se quem hospeda está
  a até 3 m e é o mais perto, o inimigo não sai do jogo dele. Quem leva um aliado do jogo nunca é emprestado.
- 500 ms sem pose, ou 1 s sem assumir, e ele volta a quem hospeda. A vida é sempre a do jogo de quem hospeda.
- `led_by` 0 = um conector antigo: não se pede, e corpo a corpo cada jogo luta com a cópia dele, como antes.

`CoopPose.phase` e `pace` dizem em que ponto o golpe está e quanto ele anda por segundo, na unidade do jogo: a cópia chega ao mesmo ponto na
mesma hora. `pace` 0 = não se sabe.

`CoopPose.blend` (`CoopBlend`) traz os valores que escolhem a mistura do movimento de um inimigo ou aliado, em milésimos, numa ordem que é do
jogo e só cresce no fim. O que falta não se sabe, e nem toda pose os traz: valem os últimos. Quem não conhece o campo toca o movimento sem eles.

**O aliado do jogo** (`allies` em `coop.puppet`): o personagem com a marca `ally` vai na sala como um inimigo vai, mas é um só, o de quem hospeda, de
qualquer distância. Quem não o tem no mundo não ganha outro. O estado e as ordens são gestos (`puppet_action` e `coop.action`) com a chave dele:
`ally`, de quem hospeda, com `hand` = estado (`following`, `waiting`, `hidden`, `carried`, `down`, `dead`) e ordem (`near`, `away` ou `-`); e `order`, de um
convidado, com `near` ou `away`. Vale a última ordem que chega a quem hospeda. No jogo de um convidado ele nunca morre.

Quem recebe poses espera cerca de 75 ms e desliza entre elas. Bonecos em outro mundo ficam escondidos. Sem pose nova por 1 s, param.

### 26.4 Eventos (só com a sala aberta)

| Evento | source | target | data |
| --- | --- | --- | --- |
| `coop.message` | — | — | só dentro de projetos, criado pelo host: `name`, `value`, `peer`, `player`. Mensagem de `ctx.Coop.SendAsync` do mesmo projeto no computador de um amigo (tópico `mod:<projeto>`, até 16 KiB e 20 por segundo) |
| `coop.hit` | quem levou (com `guard`) | quem bateu | `amount` (antes da armadura de quem levou, se for boneco de jogador), `cause` (`attack`, `bash`, `projectile`, `magic`; `hit` = o jogo já tirou a vida, e quem hospeda não confere o alcance), `power_attack`, `sneak_attack`, `blocked` |
| `coop.loot_requested` | quem ativou | o objeto travado | – (só se ele abriria: destrancado) |
| `coop.stray` | o inimigo | o jogador | `birth`, se o jogo souber; `fell`, se já caiu aqui (só num convidado: um gatilho o fez nascer, e quem hospeda não o tem; §26.3.3) |
| `coop.item_dropped` | o jogador | o item no chão, que já nasce travado | `id`, `name`, `count`, `money`, `position` (Vec3) |
| `coop.equipment` | entidade compartilhada (jogador ou companheira) | – | `worn` (lista de formas), `main_hand`, `off_hand`; no `share` e a cada troca |
| `coop.body` | o jogador | – | `body`: o corpo criado pela pessoa e a roupa dele, num texto que só o mesmo jogo entende (até 4096 letras, algarismos e `+/=-_.:,`); no `share` e a cada troca. Volta em `CoopPuppetSpawn.body` e `CoopPuppetEquip.body` no jogo dos amigos |
| `coop.action` | entidade compartilhada, ou o aliado do jogo | – | `action`, `hand` (os nomes de `CoopPuppetAction`) |
| `coop.quality` | – | – | a cada 30 s, por amigo que anda pelo jogo: `key`, `apart_p95` (m), `jitter_ms`, `jumps`, `why`. O bridge junta ping e perda e escreve uma linha no log, só se algo mudou |
| `coop.door` | a porta | quem usou | `open`; só porta que não carrega outra área |
| `coop.downed` | o jogador | – | – (a vida chegaria a 0: fica caído, com `DOWNED` na pose) |
| `coop.goto_requested` | o jogador | – | – (atalho no jogo) |
| `coop.fell` · `coop.rested` · `coop.returned` | o jogador | – | `place` nos dois primeiros (§26.9) |
| `coop.difficulty` | – | – | `difficulty`: a que a pessoa escolheu, no nome que o jogo dá; ao abrir a sala e quando muda (§26.13) |
| `coop.apart` | – | – | `place`: o nome do capítulo da sala a que o jogo daqui não pôde ir; os amigos são avisados (§26.8) |
| `coop.progress` | o jogador | – | `key`, `kind` (`world` ou `milestone`), `name`, `state` e, se o jogo disser, `act` e `detail` (§26.8) |

### 26.5 O que o jogo informa

- `EntityState.extra`: `dynamic` (criada na partida, o id não vale em outro computador), `in_combat`, e `appearance` (o avatar da companheira).
- `EntityState.extra["worlds"]`, só em quem joga: os outros mapas que o jogo tem carregados no mesmo chão, com a mesma origem, separados por
  vírgula. A sala os trata como um só com o `world` da pessoa.
- `EntityState.extra["record"]`: a forma que cria outro igual (`CoopPuppetSpawn.base`), quando o `type` é só a classe. Sem ele, vale o
  `type`. Com `dynamic`, o host e o convidado só ligam o personagem de um ao do outro se o id e o `record` forem iguais e os dois
  estiverem a menos de 30 m; senão, nasce uma cópia.
- `WorldObject.extra`: `owned` (tem dono), `storage` (de guardar coisas: não repõe ou é do jogador), `dynamic` e `quest` (de missão:
  só o host abre). **Sem `owned` e `storage`, o baú não é dividido**: cada um usa o do próprio save.
- `WorldState.extra`: `interior`, `cell_form` (aceito pelo `Teleport.world`) e `weather_form` (aceito pelo `SetWeather`). `places` e
  `coming` (só em quem hospeda): §26.3.3.
- `companion.voice` aceita o id de um boneco.
- `EntityState.extra["experience"]`: quanto vale derrotar este inimigo. Quem informa deixa a experiência com a sala: enquanto ela
  estiver aberta, o jogo não a dá sozinho e espera o `experience`. **Sem o campo**, cada jogo cuida da própria e a opção não vale.
- `entity.damaged` e `entity.died`, com o jogador (ou a companheira dele) em `target`: é como o host sabe que ele lutou.

**Parâmetros da capacidade `coop.combat`** (`CoopSupport`): dizem que regras têm efeito neste jogo. A tela só mostra essas, e a que
não vale volta ao padrão. Todos são booleanos.

| Parâmetro | Sem ele | Quer dizer |
| --- | --- | --- |
| `loot_remove` | falso | Sabe fazer `loot_remove`: libera `First` e `Raffle` |
| `experience` | falso | Informa `extra["experience"]` e sabe fazer `experience`: libera `xp`. Quem faz os dois sem declarar divide sempre com todos que lutaram |
| `guest_quest_items` | verdadeiro | O convidado recebe da sala os itens de missão do próprio save. Falso: a história é só a do host, e o item de missão do convidado fica no corpo ou baú dele |
| `whole_map` | falso | A região do host é o mapa inteiro em que ele está. Falso: só até 60 m dele |
| `foe_health` | falso | Sabe dar outra vida aos inimigos, ou tem equilíbrio próprio para mais de um jogador (§26.13) |
| `target` | falso | Obedece a quem a sala diz que o inimigo ataca, e à luta difícil (§26.13) |
| `native` | falso | O próprio jogo sabe lutar contra várias pessoas (escolhe o alvo e dá a vida para quantas forem): libera a mecânica "Nativa do jogo" |
| `difficulty` | falso | Conta a dificuldade daqui e sabe jogar na de quem hospeda sem mudar o save da pessoa (§26.13) |
| `confirmed` | falso | Sabe dizer que lugares tem carregados, esconder um inimigo por inteiro e fazer nascer um do mapa pelo número (§26.3.3) |

**Parâmetro `looks` da capacidade `coop.puppet`**: as aparências que o jogo oferece, uma lista de mapas `id` e `name` (até 64 letras cada,
até 64 aparências). A primeira é a do herói. As de mods começam com `mod:`. Sem ele, ninguém troca de aparência.

**Parâmetro `allies` da mesma capacidade** (falso sem ele): o aliado do jogo é um só na sala (§26.3).

### 26.6 As regras (`ModBridge.Coop`)

- **Golpe**: o convidado calcula; o host confere quem bateu, o alcance (7 m corpo a corpo, 90 m à distância), até 120 golpes por
  segundo em cada alvo (600 em todos) e 10 000 por golpe, e tira a vida no jogo dele. Com `cause` = `hit`, o alcance não é conferido (§26.4). Vida e morte novas vão a todos em até 100 ms.
- **Dano em convidado**: o inimigo do host acerta o boneco; o host manda o dano e o jogo do convidado aplica a armadura.
- **Aparência**, em jogo que oferece `looks`: a do herói fica com o host, e as outras com quem chega, na ordem da lista, sem repetir
  enquanto houver uma livre. Cada um pode pedir outra. O host conta a todos (`LooksNote`), e cada jogo mostra a mesma: no boneco,
  `CoopPuppetSpawn.appearance`; em quem joga, `CoopShare.appearance`.
- **Fogo amigo**: desligado por padrão, e vale também para as companheiras.
- **Queda**: 45 s para um amigo ativar o caído e ficar 4 s ao lado; volta com 30% da vida. Todos caídos, ou o tempo acabou: morre.
- **Loot**: o host anota o conteúdo na morte ou na primeira abertura. Cada jogador (código aleatório por computador) recebe a sua
  cópia, uma vez só; a entrega se repete até ser confirmada e vale uma vez. O livro fica em `coop/loot-<save>.json` por 30 dias de
  jogo. Item de missão só sai do próprio save: o do host fica sempre com ele, e o do convidado segue `guest_quest_items` (§26.5).
- **Opções do host** (`CoopOptions`). Mudar com a sala aberta vale só para o que vier depois: um corpo ou baú já aberto segue a regra
  da primeira abertura.

  | Opção | Valores (padrão em negrito) |
  | --- | --- |
  | `loot` | **`Each`** uma cópia para cada um · `First` quem pegar primeiro leva · `Raffle` sorteio entre quem participou |
  | `money` | **`Each`** o valor inteiro para cada um · `Split` dividido · `First` quem pegar primeiro leva |
  | `xp` | **`Fighters`** todos que participaram do combate · `Killer` só quem deu o último golpe |

  | `mechanics` | **`ModBridge`** cada tipo de inimigo age e cresce de um jeito · `Simple` o mais perto, e todos crescem igual · `Native` as regras do próprio jogo, com `native`, que toma o lugar da simples |
  | `level` | **`Normal`** · `Hard`: multiplica a mecânica |

  `foeLife` (padrão **vazio**, ou de 0,5 a 5): um número só para a vida de todo inimigo, no lugar da conta por pessoas (§26.13).
  `fallenSeconds` (padrão **45**): o tempo caído. 

  - Participou: acertou o inimigo, ou estava em combate na região do host quando ele morreu. Num baú, quem está na região.
  - O sorteio é feito quando alguém abre. O que era de quem saiu da sala é sorteado de novo na próxima abertura.
  - O que é um só sai também do corpo dos outros jogos (`loot_remove`). Jogo que não souber fazer isso não oferece `First` nem `Raffle`.
- **Item largado**: um só; o primeiro pedido que chega ao host leva.
- **Região do host**: mesmo mundo, a até 60 m (sai a 72 m). Fora dela, combate e loot são do jogo de cada um.
- **Hora e clima** do host, conferidos a cada 1 s (tolerância de 1 minuto do jogo).
- **Ir até o host**: recusado, com o motivo, em combate, caído ou carregando, dos dois lados. Tela, atalho ou `!host` no chat.
- **Conversa** pela tela ou `!sala texto` no chat do jogo.
- **Ritmo**: jogadores, companheiras e inimigos em combate ou a até 20 m de alguém a cada 20 ms; os outros a cada 80 ms (`every = 4`); até 40. A hora de
  cada quadro é marcada (`mb-coop-pose::Beat`): o atraso de um não empurra o seguinte. Um jogo a 30 quadros por segundo só tem um lugar novo a
  cada 33 ms, e manda um por quadro.

- **Mãos**: cada um diz se está em VR (`vr.status` ativo), e a tela de todos mostra. Nada depende disso: sem VR, vai só o corpo.

### 26.7 Cabeça e mãos (`CoopPose.body`)

Opcional: só quem tem mãos (VR) manda. Ausente, o boneco usa as animações normais do jogo. Os dois tipos convivem na mesma sala.

- **Espaço do corpo**: a partir do ponto da pose, girado só pelo `yaw`; metros; X para a direita, Y para cima, -Z para a frente. É
  igual em todos os jogos: cada um converte do seu.
- `head` é obrigatória no bloco; `left` e `right` são os punhos, ausentes quando o headset não os vê. Posição em milímetros, giro em
  32 bits e cinco dedos em 5 bits cada. São uns 60 bytes por pessoa; o pacote continua com até 1.100.
- **Conferência**: cabeça a mais de 3 m do ponto da pose, mão a mais de 1,5 m da cabeça, giro ou dedos impossíveis, ou pacote grande
  demais: a pose é descartada, e a sala segue.
- **Versão**: quem não conhece o bloco o ignora. De todo modo a sala só aceita a mesma versão do protocolo e diz isso a quem difere.
- **No jogo**, o crate `mb-coop-pose` (sem dependências) faz os dois lados: `Body::pack` e `unpack`, e `Clock` e `Track` para deslizar
  entre as poses, corpo e mãos juntos, com os mesmos 75 ms. Faltou um quadro: o corpo segue por até 150 ms e as mãos esperam.

Limites: um inimigo que nasce só no jogo do convidado fica só nele; o inimigo comum pode ter outra aparência em cada jogo; quem
carrega um save anterior não recebe de novo o loot que já retirou; NPCs pacíficos e diálogos não são compartilhados.
**Visuais guardados**: a pessoa pode guardar o corpo que o jogo dela contou (`coop.body`) e aparecer com ele depois, com qualquer personagem
do mesmo jogo. Os amigos recebem o visual no lugar do corpo dela; ela continua se vendo como é.

### 26.8 Progresso dividido (protocolo 1.15)

Cada um no próprio mundo e save. O que alguém faz **com a sala aberta** passa a valer no save de todos: o **mundo** (`world`: portas,
atalhos, alavancas) e os **marcos** (`milestone`: chefe derrotado, lugar de descanso). O save inteiro nunca é comparado nem enviado.
Loot segue individual (§26.6). As missões entram só no jogo cujo conector sabe lê-las: elas vão como `world`, sem nome, e valem a partir
do próximo carregamento. O que vai e volta, como um elevador, não é progresso: vai por `coop.door` a quem está no mesmo mundo. Tudo vai direto entre os jogadores, nunca pelos servidores do jogo.

**O que o jogo cumpre** (capacidade `coop.progress`; também precisa de `player.query` e `world.query`):

| | |
| --- | --- |
| `progress_watch { enabled }` | Liga ou desliga o evento. Responde sempre `data.marks`: lista de mapas `key`, `kind`, `name`, `state` e `max`, com **tudo** que ele aceita dividir, como está agora. Para o aviso dizer a ação, cada mapa pode ter `act` (`door`, `cell`, `wall`, `lever`, `ladder`, `bridge`, `boss`, `woke`, `rest`, `death` ou `key`, um item-chave) e `detail`, o nome de quem ou do lugar; sem eles, o aviso usa só `name`. Opcionais: `data.saves` (pasta dos saves) e `data.save_files` (padrão, como `*.sl2`; vale nas subpastas); `data.open` verdadeiro = ele aceita também marcas fora da lista, as de uma área que ainda não carregou: a sala as aprende pelo evento, sempre com `max` 1, e o jogo confere cada uma ao gravar |
| `progress_apply { marks }` | Leva cada chave ao estado, no save daqui. Responde `data.applied` (inclui a que já estava lá) e `data.refused` (não divide). Opcional: `data.later`, as de `applied` que só acontecem quando a pessoa chegar lá. Em nenhuma das duas, ou erro: é pedida de novo a cada 1 s |
| `coop.progress` | Só ligado, só quando o jogador (ou o mundo dele) muda algo jogando. Carregar um save não gera evento, nem o `progress_apply` |

- **Chave**: até 128 bytes, a mesma em todos os computadores com a mesma versão do jogo e em toda partida (o número da marca no save,
  não um endereço). A lista é do jogo: só entra o que é seguro gravar fora de ordem.
- **Item de entrega única** (`kind` = `loot`): vem só no evento, nunca em `data.marks`. Cada jogador da sala recebe um, no próprio jogo; quem já
  o tem não ganha outro. Enquanto o jogo não o entregou, a chave não vem em `applied` nem em `refused`. Quem não estava jogando não recebe.
- **`host_base`** (parâmetro booleano de `coop.progress`): quem entra recebe também o que o host já tinha feito, com `old` verdadeiro na
  marca: o jogo a grava, mas não paga de novo por ela. Vale o maior estado: ninguém perde o que já tinha. Sem o parâmetro, só o novo.
- **Estado**: 0 = como o jogo começa; 1 = feito; acima disso, etapas até `max`. **Só cresce.** Porta que abre e fecha não entra aqui: é
  `coop.door`.
- `progress_apply` faz o mesmo que o jogo faria ao acontecer (marca, porta no mundo carregado), sem dar item nem experiência (fora o item de entrega única).
- O jogo não grava enquanto carrega ou está no menu: responde com erro.
- `WorldState.save_id` diz qual personagem está carregado e não muda ao recarregar um save anterior dele. Sem ele, a troca de personagem
  no meio da sala não é percebida.

**As regras** (`CoopPlay.Progress.cs`, `ProgressBook`):

- **Conflito: vale o maior estado.** Por isso repetir ou chegar fora de ordem não muda nada, e nada volta atrás.
- O convidado conta ao host; o host confere a chave e o estado na lista do jogo dele e repassa só o que é novidade. O que chegou de fora
  não é contado de novo.
- **Quem cai e volta** à mesma sala recebe o que perdeu, e manda o que fez. Quem entra depois não recebe o que veio antes dele. O registro
  continua no outro dia (abaixo, "A campanha").
- **Cada um escolhe** (`CoopSelf.ShareWorld` e `ShareMilestones`, ligados por padrão), nos dois sentidos e a qualquer hora. O host que
  desliga continua repassando entre os outros. O que passou desligado não é recuperado ao ligar.
- **Cópia antes de gravar**: na primeira gravação da sala, os saves são copiados para `coop/copias/<jogo>/<data>` e conferidos
  (`SaveBackups`). A pasta vem do instalador do jogo (`IGameSaves`) ou de `data.saves`. **Sem cópia, nada é gravado**: a tela diz o
  motivo e tenta de novo a cada 30 s.
- **Restaurar** (tela "Jogar com amigos"): com o jogo fechado; confere a cópia, guarda o que havia em outra cópia e troca. Nada é
  apagado. Com a nuvem da loja ligada, ela pode perguntar qual save vale: é o deste computador.
- **Outro save carregado**: nada sai nem entra até voltar ao da sala. Carregou um save anterior do mesmo: o que veio dos amigos é gravado
  de novo em até 15 s; o que a própria pessoa fez, não.

#### As seis formas

Tudo acima continua valendo para o conector que não as conhece. O que quer mais diz `shape` em cada mapa de `data.marks` e em cada
`coop.progress`. Os campos são novos e opcionais: a versão do protocolo não mudou.

| `shape` | Estado | Quem vence |
| --- | --- | --- |
| `mark` | `state` 0 ou 1 | Feito vence |
| `stage` | `state` até `max`, e `round` | A maior passagem; dentro dela, a maior etapa |
| `grant` | `state` 0 ou 1 (já entregue a esta pessoa) | Cada um recebe um, uma vez |
| `choice` | `choice`: o caminho tomado; `paths`: os que há (`id`, `name`) | A primeira que chega ao host, contando a do save dele. Nunca troca |
| `value` | `value`, `low`, `high`; no evento, `delta` | Soma o que cada um fez. O host guarda o total |
| `group` | `members`: `id`, `name`, `state`, `owner` | O do host |

| Campo | O que diz |
| --- | --- |
| `topic` | `world`, `boss`, `main`, `side`, `karma`, `reputation`, `allies` ou `items`: o que a pessoa liga e desliga |
| `apply` | `now` (padrão), `reload`, `there` ou `never` (fica só no mundo do host) |
| `needs` | O que precisa estar feito antes: `chave`, `chave=etapa` ou `chave=caminho`. Até lá, o pedido espera |
| `closes` | As chaves que a escolha fecha: a sala avisa antes de gravar |
| `seen` | A cena que a pessoa precisa ter visto para o nome aparecer |
| `jump` | A etapa vai direto. Sem ele, a sala pede **uma por vez** |
| `together` | Só deveria começar com todos prontos: uma cena, a porta de um chefe |
| `ready` | Com `together`: a pessoa chegou, e o jogo daqui segura a cena agora |

- **Todos prontos.** Com a sala aberta, o jogo segura a cena quando a pessoa chega a ela, e avisa por `coop.progress` com `key` e `ready`
  (falso = ela se afastou) e **sem** `state`. O host espera os outros por até 60 s, menos quem está caído, quem já a viu e quem tem um conector
  que não segura cenas. Depois todos que a seguram recebem o `progress_apply` dela: **soltar**. Quando começa, o jogo avisa a marca como sempre. Quem não
  veio recebe a marca, e não vê a cena. O conector solta sozinho com 90 s sem resposta (`mb-coop`) e no `CoopReset` (por conta do adaptador).
- **O lugar ainda não carregou:** o jogo deixa a chave fora de `applied` e de `refused`, e a sala pede de novo até dar. Se ele nem mostra a linha, a sala guarda o pedido até ela aparecer. `refused` é só para o que o jogo
  nunca vai ter: não se pede outra vez.
- `kind` continua como antes em `mark` e `stage`, e pode faltar: sai do assunto. Num programa anterior às formas, as linhas `choice`, `value` e `group` ficam de fora.
- **`round`, a passagem da história:** cresce quando o host volta a um capítulo, e o jogo a conta desde o último `CoopReset`. Só o host
  começa outra. O que chega de uma passagem anterior não vale mais. Nas outras formas ela é opcional, e a marca espera o jogo chegar lá.
- A lista diz **o que o save já tem**, mesmo o que só aparece depois de carregar (`reload`, `there`).
- `progress_apply` recebe em cada marca, conforme a forma: `round`, `choice`, `delta` com `once`, ou `members`. Em escolha, valor e grupo, `state` é 1. **O mesmo `once` não soma de
  novo.** O jogo nunca troca um caminho já tomado: recusa.
- Um valor nunca é igualado ao de outro: cada save guarda o seu e recebe só as **mudanças** dos amigos desde que entrou.
- Um membro é `in`, `out`, ou está nas palavras do aliado (`following`, `waiting`, `hidden`, `carried`, `down`, `dead`). O corpo e as ordens
  do aliado seguem por §26.3; a tela junta os dois.

**Regras da sala** (`CoopOptions`, só o host muda):

- `Advance`: `Together` (padrão), vale no save de todos; `HelpHost`, só o do host avança, e cada um ainda recebe as entregas (`grant`).
  Com `host_base` ela não vale: todos precisam do mundo igual ao do host.
- `ShareKarma` e `ShareReputation`: desligadas. Não valem em `HelpHost`.
- De cada um: `CoopSelf.TopicsOff`, os assuntos que a pessoa não divide.

**A campanha** (`Campaign`, `CampaignFile`): o registro fica em `coop/campanhas/<jogo>/<save>.json`, sem save, conta nem endereço, e o código
de cada pessoa vai embaralhado. Guarda cada chave, quem fez, quando, e como estava antes. Apagar não mexe no jogo.

- O host diz de que campanha a sala é, e cada um acha a sua. No outro dia, quem ficou para trás recebe só o que falta.
- **Quem manda é o save do jogo.** Aberto um save anterior, o que falta aparece (`CoopProgressView.Missing`) e só é gravado quando a pessoa pede
  (`CoopPlay.RecoverProgress`). Os valores não entram nisso: não se sabe o que a pessoa desfez.
- **Gravar e reler:** dois segundos depois o jogo é lido de novo. Se não ficou como pedido, tenta mais uma vez; depois, **quarentena** até o fim da sala, com aviso.
  Num valor vale a resposta do jogo.
- **Ao entrar**, as campanhas são comparadas (`CoopProgressView.Comparison`). Com escolhas diferentes, o que depende delas fica só no mundo do host.

Para testar sem jogo: o simulado (`--mock`) tem quatro marcas antigas e uma campanha pelas formas novas, com `/mb progress <chave> [estado]`:
`mock:story 2`, `mock:choice:giant spare`, `mock:karma -5`, `mock:party ana=dead`. A campanha inteira, de 2 a 8 pessoas, está em
`CampaignPlayTests`.

### 26.9 Quem morre espera

Só no jogo que declara `respawn` = verdadeiro em `coop.combat`. Sem isso, cada um volta como sempre.

- `respawn { hold }`: ligado, quem morre não volta sozinho. O jogo mostra a morte como sempre (almas e o que mais ficar no chão são dele) e,
  uns segundos depois, uma câmera em terceira pessoa acompanha um amigo vivo. Um botão troca de amigo. Desligar, `reset` ou a queda da
  ligação soltam quem estiver esperando.
- `respawn { release, place }`: solta agora. `place` é um lugar de descanso, no texto que o mesmo jogo deu num evento; o jogo confere, e, se não
  o conhecer (ou vier vazio), a pessoa volta onde o jogo quiser.
- `respawn { fallen }`: as chaves dos amigos mortos. O corpo deles cai, não dá recompensa, e ninguém os assiste.
- Eventos: `coop.fell` (`place` = onde o jogo faria a pessoa nascer), `coop.rested` (`place` = onde ela descansou) e `coop.returned`.

**As regras** (`RespawnRules`, só o host decide): alguém vivo descansou, e todos os que esperam voltam ali; todos morreram, e voltam onde o host
nascer. Quem sai da sala deixa de contar; quem perde a ligação conta como vivo por 10 s, e quem está carregando ou no menu, por 60 s. O convidado
que fica 10 s sem o host volta como no jogo.

### 26.10 Convite pela loja do jogo

Só no jogo que declara `coop.invite`. A loja (hoje, a Steam) leva apenas o texto do convite de sempre (§26.1); a sala, a aprovação de quem
hospeda e o mundo continuam pelo ModBridge.

- `invite { send }` com o convite: abre dentro do jogo a janela da loja em que a pessoa escolhe quem chamar. A resposta diz que a janela foi
  pedida, e não que alguém foi convidado. Erro (`UNAVAILABLE`, com a frase para a tela): a loja não está ligada ao jogo, ou a sobreposição
  dela está desligada.
- `invite {}`: entrega em `data.invite` o convite que a pessoa daqui aceitou, uma vez só. Sem `invite` na resposta = nenhum.
- Quem responde é o `mb-shim` (`invite::serve`), sem esperar o jogo: vale no menu, carregando e sem sala.
- **Com o jogo aberto**, a loja avisa o jogo. **Com ele fechado**, ela o abre com `-modbridge-convite <convite>` na linha de comando.
- **Com o ModBridge fechado**, passados 10 s sem ninguém buscar o convite, o jogo o abre. O caminho está em `modbridge-programa.txt`, na pasta
  de dados, escrito pelo ModBridge a cada vez que abre.
- **No host C#** (`InviteDesk`): pergunta a cada 2 s e tenta entrar uma vez, sem esperar o personagem carregar. Numa sala, o convite não é usado.
  Depois de 30 min, é esquecido.
- O convite tem o endereço de quem hospeda: só vai a quem a pessoa escolhe na janela, e nunca fica no perfil dela (`connect` do *rich
  presence*). O jogo não lê, guarda nem registra nome ou número de amigos.

### 26.11 A sala não depende do jogo aberto

`CoopHostRequest.session` e `CoopJoinRequest.session` podem vir vazias: a sala existe com o jogo fechado. `Coop.Attach(session, requirements)`
liga a ela o jogo que abriu (ou, com `session` vazia, diz que fechou). `session.closed` só solta o jogo.

- **`CoopLobby`** (host C#) é a sala do começo ao fim. Cada `CoopPlay` é uma partida dentro dela: começa quando o personagem daqui e o do host
  estão no mundo, em qualquer ordem, e acaba quando um dos dois sai. Fechar o jogo, voltar ao menu ou trocar de save só acaba com a partida.
- **Onde cada um está** (`CoopStage`): `Closed`, `Menu`, `Loading`, `World`. O convidado conta ao host (`StageNote`); o host conta a todos
  (`LobbyNote`), com o número da partida.
- **O que precisa ser igual** é conferido assim que se sabe: o ModBridge, ao entrar; o jogo e os plugins, quando ele abre. Diferença não tira ninguém
  da sala: só não deixa entrar na partida, e a tela diz o quê. Com o jogo fechado, a exigência vai marcada como incompleta.
- **A sala troca de jogo** sem fechar (`RoomGame`): passa a ser do último jogo com co-op que a pessoa abriu. Com o jogo fechado, o convidado segue o de quem hospeda. Enquanto os
  dois estão em jogos diferentes, vale a linha de cima: a partida espera, e a tela diz o quê.
- A cópia dos saves (§26.8) continua antes de cada partida.
- O jogo entra na lista da tela se o instalador dele disser `HasCoop`.

### 26.12 Convite por link

Um serviço na internet apresenta as duas casas. **Não precisa de conta**, e o jogo não passa por ele: só a lista da sala e os sinais.
O endereço é o ajuste **Servidor de convites** (`CoopSettings.Server`), só `https`, com um de fábrica. Sem ele, desligado ou fora do ar, a tela explica
e o convite por código continua. Uma instância de teste começa sem endereço: ela nunca chama o serviço de verdade.

| Peça | Onde |
| --- | --- |
| Falar com o serviço | `MeetingClient` |
| Levar sinais, pedidos de entrada e o bilhete do relé; sobreviver ao serviço reiniciar | `MeetingRoom` |
| Fazer as duas salas parecerem uma só | `MeetingLink` (um `ICoopLink`) |
| Ler e escrever o link | `InviteLink` |
| Achar o caminho e trocar de caminho | `mb-peer` (`reach`, `switch`, `stun`, `relay`) |

- **O link**: `https://{serviço}/jogo#c.{código}.{chave}.v{versão}.j{jogo}.k{versão do jogo}`. O que vem depois do `#` não vai ao servidor. As três últimas
  partes podem faltar e só servem para avisar antes: a versão do ModBridge (`N.N.N` ou `N.N.N-beta.N`), o jogo (`[a-z0-9-]`) e a versão dele. A página abre
  `modbridge://convite/{código}/{chave}/v…/j…/k…`.
- **`modbridge://` vem de qualquer site**: só esse formato exato passa, e ele nunca vira outro comando (`StartupOptions`). A tela mostra a sala e
  espera um clique; quem hospeda ainda aprova. O registro fica em `HKCU\Software\Classes\modbridge` (`LinkProtocol`), acompanha a pasta do programa
  e sai inteiro ao desligar a opção.
- **Outra versão**: a tela diz qual é a da sala e oferece trocar, ou a página onde baixar.
- **Quem entra**: `Coop.Identify` dá um certificado novo por entrada. O serviço só leva a impressão dele; depois da aprovação, o host
  chama `Coop.Expect(vaga, impressão)`, e só esse certificado entra por essa vaga.
- **Sinais**: `CoopUpdate.signal` sai do bridge e `Coop.Signal` entra. Vão cifrados com a chave do link, que o serviço não tem. Só num convite
  sem a chave no link, para um amigo da conta, a chave passa pelo serviço, que então teria como abri-los.
- **Caminho** (`CoopPeer.path`): `DIRECT` por IPv4 ou IPv6, `RELAY` ou, pelo código de sempre, `INVITE`. O relé é um servidor de passagem UDP e só vê
  QUIC cifrado. Parado o direto por 2 s, a sala passa ao relé e volta quando der. Sem relé, a tela avisa que só a ligação direta serve.
- **`relay_only`**: não mostra o endereço desta casa aos amigos.
- **Nunca em log nem na tela**: endereços, nomes, certificados, chaves, o acesso à sala, o bilhete do relé e o texto da retomada.
- **Diagnóstico** (`coop/diagnosis`, `LinkDiary`): caminho em uso (direto IPv4, direto IPv6 ou servidor de passagem), ping, perda e os últimos passos, para a pessoa
  copiar. O que tiver jeito de endereço, código ou chave sai antes de entrar; os participantes aparecem pelo número.
- **Perda** (`CoopPeer.loss`): dos últimos 200 pacotes ou mais, e não da ligação inteira. Negativa = ainda não há pacotes bastantes, e a tela não a mostra.
- **Sem caminho**: a entrada desiste em 25 s. A tela diz o motivo em uma frase, e o que fazer quando não há servidor de passagem
  (`MeetingErrors.NotLinked`); a parte técnica fica no diagnóstico. Dá para tentar de novo.
- **Recusa passageira** (`UNAVAILABLE`, o jogo ainda carregando): sai da tela assim que o mesmo pedido dá certo. As outras ficam 30 s, para dar tempo de ler.
- **A janela não some com uma sala aberta** (`OnGameConnected`), e o pedido para entrar também aparece no jogo do host.
- **Serviço fora do ar**: quem já está ligado continua. O host reabre a mesma sala sozinho.
- **Só em compilação de desenvolvimento**, `MODBRIDGE_PING_DE_TESTE=75` atrasa o que cada lado manda, sem trocar a ordem. O teste com dois bridges é o `CoopMeetingTests`.

### 26.13 A luta com mais gente

`terms { rank_health, rank_damage, players, difficulty, target, hard }`, só para o jogo que declara `foe_health`, `target` ou `difficulty` em `coop.combat`. Vai a cada jogo da
sala quando algo muda, e `reset` desfaz tudo.

- **A mecânica vem em `target`**, e só o jogo de quem hospeda decide os alvos: `BALANCED` é a do ModBridge, `NEAREST` a simples e `GAME` a
  nativa. `Hunt::obey(coop.fight())` basta: com `GAME`, ninguém recebe ordem e o adaptador não mexe.
- **A conta por pessoa é a nossa ou a do próprio jogo, e nunca as duas.** Só com `GAME` o adaptador recebe quantos jogam juntos em
  `Engine::balance`, para o jogo aplicar a dele; nas outras, recebe sempre 1. A do jogo pode mudar também o dano.
- **Na do ModBridge**, a vida e o dano crescem com a categoria (`Rank`) e com as pessoas. O `Hard` multiplica o total por 1,10:

  | Categoria | Vida com 2, e por pessoa a mais | Dano com 2, e por pessoa a mais |
  | --- | --- | --- |
  | Fraco | 10%, 5% | o do jogo |
  | Comum | 20%, 10% | o do jogo |
  | Elite | 30%, 15% | 5%, 2% |
  | Subchefe | 40%, 20% | 7%, 3% |
  | Chefe | 50%, 25% | 10%, 5% |

  A conta para na sexta pessoa. O dano do fraco e do comum não muda nem no difícil. Na simples, todos têm 10% de vida por pessoa. Na nativa, o jogo faz a conta, e o
  difícil multiplica a vida por 1,10. Nas duas, o dano é o do jogo.
- **`rank_health` e `rank_damage`** vêm nesta ordem: 1,15 = 15% a mais. O adaptador diz a categoria em
  `Someone::rank` e multiplica por `Coop::harm` o golpe que a pessoa daqui leva.
- **A categoria e o tipo de cada inimigo** são do conector (`dados/tipos.csv`); o que eles fazem é do Kit (`Rank` e `Breed`).
- **Quem decide é o Kit** (`hunt::Hunt`), a cada passo: o adaptador conta os inimigos (`Foe`) e as pessoas (`Prey`), e recebe de volta uma
  `Order` para cada um: o alvo, se espera a vez de atacar, aonde ir e o estado. Num jogo que só conhece um jogador, `step`, com os sentidos do
  Kit; num que já nota todos os jogadores por igual, `lead`, em que o jogo nota e procura, e o Kit escolhe o alvo e a vez.
- **A vez de atacar**: atacam a mesma pessoa até 4 fracos, 2 comuns (3 no difícil) ou 1 elite; subchefe e chefe não esperam ninguém. Cada um
  decide o golpe em 750 ms; no `Hard`, 500 ms, 5% menos por amigo, até 250 ms. Um golpe começado nunca é interrompido.
- **`hard`** também os faz ver e ouvir 10% mais longe, notar 10% mais rápido e reagir em 200 ms em vez de 300.
- **A vida a mais** vale com duas pessoas ou mais, uma vez para cada inimigo, também nos que nascem depois, e mantém a
  proporção da vida que ele tem. Um chefe que recebe outra vida cheia no meio da luta cresce a partir dela. Jogadores, amigos e aliados, não.
- **Todos os jogos aumentam os seus**, e só quem hospeda decide quanto e quem morreu. O golpe de um convidado vai como uma parte da vida cheia:
  se só o jogo de quem hospeda aumentasse, o convidado derrubaria o inimigo com os mesmos golpes de antes. Com os dois, a escala é 1 e nada
  conta duas vezes.
- **Fim da sala, ou ficar sozinho nela**: cada um volta à vida do jogo, na proporção. Quem estava numa área descarregada volta quando aparecer.
  A vida que vai para um save é sempre a que o jogo deu.
- **`difficulty`**: o jogo de quem hospeda conta a dele em `coop.difficulty`, o host a repassa (`DifficultyNote`), também a quem chega depois, e
  o do convidado joga nela enquanto a sala estiver aberta. O save, o cartão do save e os recordes do convidado continuam com a dele.
- Um nome que o jogo não conhece não muda nada, e vai uma vez para o log.

### 26.14 A sala no menu do jogo

Só no jogo que declara `coop.menu`: o menu do ModBridge (F8) mostra a sala, e a pessoa cuida dela sem sair do jogo.

- `menu { open, people, asks, can_open, can_invite, can_copy, notice }`: a sala como está. O host manda quando algo muda e de novo a cada 5 s; o jogo
  esquece a sala quando a ligação cai. Até 64 pessoas e 64 pedidos, e 128 bytes em cada texto.
  `notice` é uma frase para aparecer por cima do jogo, uma vez.
- Evento `coop.menu`: o que a pessoa escolheu, em `action`: `open`, `invite`, `copy`, `accept`, `refuse` ou `leave`. `accept` e `refuse`
  trazem em `peer` o mesmo texto que veio em `asks`. Uma ação desconhecida é ignorada. Ao contrário dos outros, vale sem sala.
- **O convite nunca vai ao jogo**, nem em `people`, nem no log: `copy` faz o ModBridge pôr o link (ou o código) na área de transferência, e
  `invite` abre a janela da loja (§26.10).
- Quem responde é o `mb-shim` (`menu::serve`), sem esperar o quadro do jogo: vale no menu dele e carregando.
- **No host C#** (`MenuDesk`): cada pedido passa pelas mesmas regras da tela "Jogar com amigos", e a recusa aparece como aviso no jogo.
- **Mod antigo com ModBridge novo:** sem a capacidade, nada é mandado. **Mod novo com ModBridge antigo:** a página Sala diz para abrir o
  ModBridge, e o resto do menu funciona.

## 27. Realidade virtual (protocolo 1.13)

O que qualquer jogo em VR expõe, igual em todos. Mostrar o jogo no headset não é daqui: é de cada jogo.

### 27.1 Mensagens (`vr.proto`)

| Mensagem | Sentido | O que é |
| --- | --- | --- |
| `ShimMessage.vr_frame` (`VrFrame`) | jogo → bridge | Estado, cabeça, mãos e botões do mesmo instante. Sem resposta |
| `Command.vr_haptics` (`VrHapticsRequest`) | bridge → jogo | Vibração: `hand`, `strength`, `duration_ms`. Responde `CommandReply` |
| `Vr.GetStatus` | host → bridge | `VrStatus`: `active`, `runtime`, `headset`, `refresh_hz`, `posture`, `failure` |
| `Vr.GetFrame` · `Vr.Watch` | host → bridge | O último `VrFrame`; ou um a cada mudança, até `max_hz` (1 a 30; 0 = 20) |
| `Vr.Haptics` | host → bridge | Confere os limites e manda ao jogo |

- **Espaço**: metros, X para a direita, Y para cima, -Z para onde o jogador olhava ao recentralizar. Altura zero = os olhos
  (`SEATED`) ou o chão (`STANDING`). `world_position` e `world_forward` são o mesmo ponto nas coordenadas do jogo.
- **Mão**: `pose` é o punho e `aim` o raio de apontar (*grip* e *aim* do OpenXR). `tracked = false`: o headset não a está vendo.
- **`holding`**: a mão segura algo do jogo. Só o gesto de oferecer vale com a mão ocupada.

### 27.2 O que o jogo faz

- Com o VR ligado, manda um `VrFrame` por quadro ao `mb-shim`. Ele grava todos na memória compartilhada (§8.3) e manda ao bridge até
  30 por segundo, mais os que mudam botão, mão visível ou estado: um aperto curto não se perde.
- Quando o VR desliga ou falha, manda um com `status.active = false` e o motivo em `failure`. O `mb-shim` repete o último quadro
  ao reconectar.
- Declara só as capacidades que cumpre.

### 27.3 Limites e erros

- `strength` de 0 a 1 (0 = parar); `duration_ms` de 1 a 5000; `hand` obrigatória. Fora disso, `INVALID_ARGUMENT`.
- Jogo sem a capacidade: `UNIMPLEMENTED`, como as outras. `GetFrame` e `Watch` aceitam `vr.pose` ou `vr.input`.
- VR desligado: `GetStatus` responde normalmente, com o motivo; `GetFrame` e `Haptics` dão `UNAVAILABLE` com o mesmo motivo. O `Watch`
  continua aberto e mostra o desligamento; se o jogo fechar, termina com `UNAVAILABLE`.
- Ligado, mas sem quadro há mais de 1 s: conta como desligado.

### 27.4 Evento `vr.gesture`

source = jogador; target = para quem, se o jogo souber (o apontado); data: `gesture`, `hand` (`left` ou `right`) e, se o jogo souber,
`position` e `direction` da mão no mundo. Sai uma vez, quando o gesto é reconhecido; para sair de novo, a mão precisa desfazê-lo.

| `gesture` | O que a pessoa faz |
| --- | --- |
| `point` | Estica o braço e aponta parado por 0,35 s: lateral do controle apertado, indicador solto |
| `wave` | Mão erguida, dedos para cima, de um lado para o outro (três idas ou voltas) |
| `beckon` | Mão aberta à frente, puxando para si (três idas ou voltas), palma para cima ou para baixo |
| `stop` | Palma para a frente, dedos para cima, parada por 0,4 s |
| `offer` | Mão à frente com a palma para cima, parada por 0,6 s |
| `grab` | Com o braço à frente, a mão aberta fecha rápido: lateral e indicador juntos |

O reconhecedor é o crate `mb-gesture`, que só conhece poses. O jogo pode ligá-lo no `mb-shim` (`mb_shim_set_vr_gestures`), que manda o
evento sozinho e sem target, ou usar o crate direto e preencher o target. Os limites vêm de movimentos sintéticos:
`TODO(fase-7, comum)`: conferir com pessoas de verdade no headset.

### 27.5 SDK e mock

- `session.Vr` (C#) e `session.vr` (Lua e TypeScript): `Read` (memória, nunca espera; nulo sem VR), `GetStatusAsync`, `GetFrameAsync`,
  `WatchAsync` e `HapticsAsync`. Exemplos: `geral/09-GestosNoVr` e `linguagens/12-GestosNoVr-*`.
- O `mock` tem um jogador de VR simulado, com os braços soltos. No chat dele: `/mb vr <gesto> [left|right]`,
  `/mb vr press <trigger|grip|primary|secondary|stick_click|menu> [left|right]`, `/mb vr off [motivo]` e `/mb vr on`. Os gestos passam
  pelo reconhecedor de verdade.

### 27.6 Regras de gestos (protocolo 1.14)

Um projeto muda os gestos do jogo e cria os dele. Ele manda a tabela inteira uma vez, e de novo só quando ela muda; o mod a guarda e
reconhece sozinho, sem consultar o host a cada quadro. Sem projeto, valem os gestos padrão do jogo.

| Mensagem | Sentido | O que é |
| --- | --- | --- |
| `Vr.SetRules` | host → bridge | A tabela de um projeto (`holder`), no lugar da anterior dele. Responde com `VrRulesState` quando o jogo aceita e fica aberta |
| `Vr.ClearRules` · `Vr.GetRules` | host → bridge | Tira as de um projeto; lê o que o jogo oferece e as regras de todos |
| `Command.vr_rules` (`VrRulesTable`) | bridge → jogo | A soma de todos os projetos, inteira. Vazia = os gestos padrão |

**Uma regra (`VrRule`)** faz uma destas coisas:

- **Muda um gesto do jogo**: `gesture` (um dos de `VrRulesState.gestures`). Aceita só `name`, `action` e `priority`.
  Um gesto que dura enquanto a mão está ali (mirar com as duas mãos, bloquear) só aceita `action = none`: uma ação acontece uma vez.
  São os que têm em `gestures` uma ação que não está em `actions`.
- **Cria um gesto**: `name` e um lugar do corpo.

| Campo | Vale |
| --- | --- |
| `action` | Vazio = evento `vr.rule` para o projeto · uma de `VrRulesState.actions` = o jogo faz na hora · `none` = nada |
| `place` | `temple` (os dois lados), `neck`, `shoulder`, `other_shoulder`, `chest`, `other_chest`, `hip`, `other_hip`, `back`. "other" é o lado contrário ao da mão principal |
| `at` + `anchor` | Lugar próprio: direita, cima e frente, em metros, até 1,5, a partir do corpo (**`BODY`**: os olhos, virado para onde o corpo está), da cabeça (`HEAD`) ou da outra mão (`OTHER_HAND`). No modo canhoto, corpo e cabeça se espelham |
| `radius` | 0,03 a 0,5 m. Sem ele, o do lugar com nome, ou 0,15 |
| `hand` | **`ANY`**, `LEFT`, `RIGHT`, `MAIN`, `OTHER` |
| `button` | **`GRIP`**, `TRIGGER`, `STICK` (apertar o analógico) |
| `when` | **`PRESS`** ao apertar · `HOLD` após `hold_ms` (100 a 5000; 500) · `RELEASE` ao soltar, se nenhum `HOLD` ou `MOVE` dali já saiu · `MOVE` ao levar a mão a `distance` (0,05 a 1 m; 0,3) sem soltar |
| `priority` | -100 a 100 |

- **Conflito**: no mesmo movimento ganha a `priority` maior; no empate, o projeto que chegou primeiro. Perder não é erro: a regra
  aparece com `blocked_by` e passa a valer quando a outra sai. Dentro de um projeto vale a prioridade e depois a ordem da lista. Uma
  regra num lugar ganha do gesto padrão: o botão é dela até soltar.
- **O jogador nunca fica preso**: os botões do polegar e o de menu não existem para as regras; um gesto padrão cuja ação é `menu`,
  `pause`, `back`, `vehicle.exit`, `recenter` ou `vr.off` não pode ser mudado nem desligado; e em menu, pausa, cena, conversa ou veículo
  nenhuma regra sai nem toma botão. Os atalhos do teclado nem passam por aqui.
- **Validade**: as regras duram enquanto o `SetRules` estiver aberto. Projeto parado, recarregado ou caído, bridge fechado, jogo sem a
  capacidade ou conexão perdida: voltam os padrões.
- **Erros**: regra errada é `INVALID_ARGUMENT` com a regra e o motivo, e a tabela anterior continua. Limites: 32 regras por projeto, 64
  no total, nome de até 64 letras. Sem `vr.rules`: `UNIMPLEMENTED`.
- **Evento `vr.rule`**: source = jogador; data: `rule` (nome), `hand`, `owner` (o `VrRulesState.owner_id` do dono) e, se o jogo souber,
  `position` e `direction`. O host entrega só ao projeto dono.

**No jogo**: declare `vr.rules` com `mb_shim::vr_rules::capability(ações, gestos)`. O `mb-shim` confere, guarda e responde sozinho; na
thread do quadro, `mb_vr_rules::Follow` pega a tabela sem esperar e `Reader::step` diz o que saiu e que botões as regras pegaram
(`Out::taken`), que os gestos padrão devem ignorar. `Out::wants` diz os botões que uma regra espera no lugar onde a mão está: enquanto
isso o gatilho não deve chegar ao jogo nem pela metade, e o aperto que começou ali só volta a ser do jogo depois de solto. `Frame::playing`
só é verdadeiro com o jogador a pé e no comando. `Rules::gesture` diz se um gesto padrão mudou. O quadro não aloca.

**SDK e mock**: `SetRulesAsync`, `ClearRulesAsync` e `GetRulesAsync` em `session.Vr` (`setRules`, `clearRules` e `getRules` em Lua e
TypeScript). Exemplos: `geral/10-RegrasNoVr`, `linguagens/13-RegrasNoVr-*` e `cyberpunk/02-MeusGestosNoVr`. No `mock`, o gesto padrão é `draw` (lateral no quadril saca
e guarda a arma) e as ações são `weapon.draw` e `jump`; `/mb vr at <lugar> [left|right] [press|hold|move]` leva a mão a um lugar e
aperta o lateral. `TODO(fase-7, comum)`: conferir o lugar `back` com pessoas no headset.

### 27.7 Corpo da pessoa

`[comfort] body_tracking` do `vr.toml` (`true` ou `false`; falta = `true`) usa o tronco, os cotovelos e as pernas vistos pelo headset
(`XR_FB_body_tracking`, com `XR_META_body_tracking_full_body`, `_fidelity` e `_calibration`) ou por rastreadores
(`XR_HTCX_vive_tracker_interaction`). O que ninguém vê sai das contas do ModBridge; sem nenhuma fonte, a opção não muda nada. Vale na hora.
Nenhuma mensagem do protocolo muda: o corpo fica no processo do jogo (`mb_vr::body::BODY`), em medidas relativas, e não vai ao host nem aos mods.

## 28. Manifesto do conector

Um jogo que chega por conector é uma pasta, `conectores/<id>/`, com o `manifest.json` e o desenho dele. Mora no repositório
[modbridge-conectores](https://github.com/evmach-os/modbridge-conectores) e **nunca vai no pacote do ModBridge** (`tools/conferir-pacote.ps1`): ele o baixa (§28.1). O programa não
cita o jogo: lê isto. Quem lê é o `ConnectorReader`; quem instala, o `ConnectorInstaller`. Os arquivos do jogo ficam em `mod/<to>` no que foi baixado e em `dist/<to>` no
desenvolvimento. O bridge atende o jogo pelo `GenericAdapter`: valem as capacidades que a DLL anuncia no `Hello`.

- **Só dados.** Nada do arquivo roda. Todo caminho fica dentro da pasta do jogo; todo nome de arquivo é só um nome, e os nossos começam com `modbridge`.
- **Campo desconhecido** é ignorado. **Campo errado** recusa o manifesto inteiro, com o nome do campo e o motivo, que aparecem em **Diagnóstico**. Um recusado não atrapalha os outros.
- **`format`, `needs` ou `install.kind` que este ModBridge não conhece:** "Atualize o ModBridge para jogar com este mod".
- **Versão desconhecida do jogo:** mostra o motivo e não instala.

| Campo | O que é |
| --- | --- |
| `format` | `1` |
| `id` | Nome completo do jogo, só letras minúsculas e números. É o nome da pasta, e não muda depois de publicado |
| `game` | Nome curto já em uso nas sessões, nos mods e nas pastas de dados. Jogo novo não preenche: vale o `id`. Nenhum dos dois se repete |
| `name`, `connector` | Nome para mostrar; versão do conector (`1.0.0`) |
| `needs` | `protocol` e, se precisar, `modbridge`: o mínimo que serve |
| `find` | `steam` (app id), `folder` (em `steamapps/common`) e `exe` |
| `versions` | Lista de `{ label, stamp? }`. Com `stamp` (data da compilação e tamanho, em hexadecimal), a versão é reconhecida por ele; sem, pela versão do arquivo. A primeira é a recomendada |
| `install` | `kind`: `dll`, `fabric`, `skse` ou `none` (o jogo não recebe arquivos). `asks`: só instala com o sim da pessoa. `noPackage`: a frase que diz por que o mod não pode ser baixado; a tela a mostra, e não oferece versão. No `skse`: `version`, `archive`, `page`, `userFolder`, `ini` e `avatars` (a pasta do conector com a descrição do plugin que recebe os avatares do Blender). No `fabric`: `loader`, `line`. No `none`: `channel`, `storeApp`, `program`. No `dll`: `to` (pasta do executável, dentro da do jogo), `proxy` e `files` (a proxy, uma DLL nossa e, se houver, programas nossos) |
| `saves.pattern` | Extensão dos saves: `*.sav` |
| `supports` | `vr`, `vrInProgress` (só com `vr`: a tela diz que o VR ainda está em desenvolvimento, e a pessoa pode ligá-lo mesmo assim), `coop`, `progress` (0 a 4) e `abilities` (as capacidades, §4) |
| `choices` | `{ key, name, hint?, values \| usualKey, group?, section? }`. `values`: `"3d"` ou `{ value, name }`, e o primeiro é o padrão. `usualKey`: uma tecla que a pessoa troca. `section`: `comfort`, quando o painel do VR muda a mesma escolha |
| `notice` | O que saber antes de instalar |
| `texts` | Opcionais: `noticeTitle`, `installed`, `removed`, `kept` (algo nosso mudou e ficou na pasta) |
| `screen` | `note`, `dlss`, `frames` e os opcionais `play`, `installAndPlay`, `dlssFill`, `removing`, `fill` (a janela sem bordas é uma escolha), `latency` (padrão `true`) e `art` (um `.svg` ou `.png` da mesma pasta, até 128 KB, mostrado numa `<img>`) |
| `knowledge` | Um `.json` da mesma pasta, até 256 KB, com o que o programa precisa saber das criaturas e dos blocos: `creatures` (`hostile`, `provocable`, `hostileAtNight`, `passive`, `explodes`, `instincts`) e `blocks` (`words`, `cheap`, `woods`, `groups`, `sources`, `recipes`, `woodRecipes`, `labels`, `names`). Lido pelo `GameKnowledge` do SDK; sem ele, valem só os nomes que o jogo manda |
| `help` | Frases de ajuda que aparecem no diagnóstico daquele jogo |
| `words`, `gallery` | Palavras que, no código de um projeto, indicam o jogo; e se ele aparece sempre nos filtros das galerias |

### 28.1 Catálogo, pacote e troca

**Só o repositório oficial.** O endereço é montado pelo programa (`ConnectorSource`): nenhum vem do catálogo nem de uma resposta. O jogo instalado é procurado só no computador; o
único pedido que sai é o do arquivo.

**`catalogo.json`** (ramo `catalogo` do repositório, feito pela CI dele):

| Campo | O que é |
| --- | --- |
| `format` | `1`. Outro número: recusado |
| `number` | Só cresce. Um número menor que o já visto é recusado: ninguém volta a lista no tempo |
| `games[]` | `id`, `game`, `name` e `versions[]` |
| `versions[]` | `version`, `at`, `file`, `size`, `sha256`, `needs` (`format`, `protocol`, `modbridge`, `kind`), `notes` (texto puro) e `manifest`, com o desenho em `data:` |

- Um jogo errado é recusado sozinho, com o motivo em **Diagnóstico**; os outros continuam.
- Cada ModBridge vê a **mais nova que serve a ele**. Nenhuma serve: "atualize o ModBridge". Uma versão com `-beta` só aparece num ModBridge de teste ou compilado em casa.
- Vale o de maior número entre o guardado e a **cópia que vem com o programa**, só dados: por ela os jogos aparecem sem internet, e quem vem da 0.9.2 joga com o que já tinha.
- **Reserva:** sem catálogo, as releases `<id>-v<versão>` são lidas, com a ficha `<id>-<versão>.json` (um catálogo de uma versão só) e o `SHA256SUMS.txt`.

**Pacote** `modbridge-<id>-<versão>.zip`: `manifest.json`, o desenho, licenças, os arquivos em `mod/` e o `PACOTE.txt`: `# <id> <versão>` e, por linha, `soma  caminho`. A soma do zip é
conferida com a do catálogo; dentro, cada arquivo com a do `PACOTE.txt`. É recusado o zip com caminho para fora, nome repetido, arquivo que não está na lista ou tamanho além do limite
(`SafeZip`), e o de manifesto que não é o do jogo e da versão pedidos.

**No computador:** `<dados>/conectores/<id>` vale; `<id>.nova` está chegando; `<id>.anterior` é para onde se volta; `<id>.saindo` só existe durante a troca. `ConnectorStore.Recover`, na
abertura, termina ou desfaz a que parou no meio. Com o jogo aberto nada é trocado. Voltar de versão segura as atualizações daquele jogo até sair uma mais nova que a recusada.

**Testes:** `MODBRIDGE_TEST_CONNECTORS=http://127.0.0.1:<porta>` troca o repositório por um servidor local; outro endereço é ignorado. No desenvolvimento valem primeiro as pastas de
`../modbridge-conectores/conectores`; `ModBridge.Conectores`, no `runtimeconfig.json`, aponta outra (é a dos testes do host).

**Co-op:** a sala compara também a versão do mod do jogo (chave `mod`, `CoopRequirements`). Diferentes, a entrada é recusada com o motivo.

## 29. Medidas de desempenho

O conector guarda o começo de cada quadro num anel em memória (`mb-measure::Ring`, sem trava nem alocação) e, uma vez por segundo, fora da thread do jogo, manda um evento
`performance.frames`. Ele não entra em `*`, `performance.*` nem na assinatura sem tipos: só recebe quem pede por este nome.

| `data` | O que é |
| --- | --- |
| `frames` | bytes, 8 por quadro, do mais velho para o mais novo (`Frame::pack`, little-endian) |
| `hooks` | nomes dos trechos do conector, na ordem dos índices em `frames` |
| `connector`, `missed` | versão do conector; quadros que ninguém leu a tempo |
| `width`, `height`, `vr`, `upscaler`, `generated`, `quality`, `background` | o que estava ligado neste segundo. Vazio ou zero = o jogo não diz |

**Registro dos quadros lentos.** O bridge assina o evento e grava, no máximo uma vez por minuto e ao fechar, `<pasta de dados>/desempenho/quadros-lentos-AAAA-MM-DD.csv`: um por
dia, separado por `;`, com a explicação das colunas no começo. Entram os 10 piores do minuto, de 16 ms ou mais, até 1.000 por dia; as linhas `minuto` e `resumo` contam todos e
continuam depois disso. Arquivos com mais de 30 dias são apagados. Se existir `desempenho/registro-desligado`, nada é gravado; a tela cria e apaga esse arquivo.

**`modbridge medir`.** Olha de fora: processador, memória privada e placa de vídeo por processo, a resposta do bridge e do jogo a cada 50 ms, e os quadros do evento. Sem o bridge,
mede só os processos. `--pid` diz quais processos (com os filhos) são o ModBridge; sem ele, valem os nomes dos programas. `--ao-vivo` escreve uma linha de JSON por segundo
(`"kind":"now"`) e o resultado no fim (`"kind":"result"`); uma linha na entrada, ou fechá-la, termina a medida. `--guardar` põe o resultado em `desempenho/medidas/AAAA-MM-DD-HHMMSS.json`.
O JSON usa nomes em inglês e frases em português; `null` é "não medido", e nunca zero. Não há nome de pessoa, de computador nem caminho.
