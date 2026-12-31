# ModBridge — Arquitetura

Este documento explica como as peças do ModBridge se encaixam e por quê. Os nomes, endereços e
valores fixos estão em [CONTRACTS.md](CONTRACTS.md); as mensagens, em [PROTOCOL.md](PROTOCOL.md).
Quando este texto e o CONTRACTS.md discordarem, vale o CONTRACTS.md.

## 1. Princípios

1. **Uma API para vários jogos.** O script fala com uma API genérica (`Player`, `World`, `Npc`,
   `Companion`, `Perception`, `Input`, `Media`, `Events`). Cada jogo entra por um adaptador que
   declara o que consegue fazer (capacidades).
2. **O jogo só traduz.** O código dentro do jogo (shim) lê estado, aplica comandos e emite
   eventos. Toda a lógica de mod fica nos scripts C#.
3. **O jogo nunca espera a rede.** Nada no shim bloqueia a thread do jogo.
4. **Nada de um jogo só no núcleo.** Nenhum nome, tipo ou constante do Minecraft em `mb-core`,
   `mb-server`, nos protos ou no `ModBridge.Sdk`. O que é de um jogo só vai em `extra` ou fica
   no adaptador. O adaptador `mock` prova que o núcleo funciona sem o Minecraft.
5. **Só mods próprios.** Sem extenders ou bibliotecas de modding de terceiros (seção 12).

## 2. Camadas

| Camada | Onde roda | Linguagem | Responsabilidade | Não pode |
| --- | --- | --- | --- | --- |
| **Shim** | Dentro do processo do jogo | Java (mod Fabric) no Minecraft; DLL Rust própria + script nativo do jogo (Osiris, WitcherScript) nos outros | Ler estado, aplicar comandos no tick do jogo, emitir eventos e snapshots | Ter lógica de mod; bloquear a thread do jogo; depender de mod de terceiros |
| **Bridge** | Processo separado (sidecar) `modbridge-bridge` | Rust | Protocolo, sessões, capacidades, roteamento, correlação de `request_id`, input virtual, captura de tela e áudio | Conhecer regras de um jogo fora do adaptador dele |
| **Host** | Processo separado `ModBridge.Host` | C# (.NET 10) | Scripts, biblioteca de comandos, hot reload, SDK tipado | Falar direto com o jogo: tudo passa pelo SDK e pelo bridge |

## 3. Visão geral

```mermaid
flowchart LR
    subgraph Host["Host (.NET 10)"]
        S["scripts/*.cs<br/>(IModScript)"] --> SC["ModBridge.Scripting<br/>Roslyn + ALC coletável<br/>biblioteca de comandos"]
        SC --> SDK["ModBridge.Sdk<br/>cliente gRPC + API tipada"]
        SDK -.lê.-> SHM[("Memória compartilhada<br/>Local\\ModBridge.Frames<br/>Local\\ModBridge.Audio")]
    end

    subgraph Bridge["Bridge (Rust, sidecar)"]
        SRV["mb-server<br/>Control API (gRPC)"] --> CORE["mb-core<br/>sessões · capacidades<br/>roteamento · eventos"]
        CORE --> AD["adaptadores<br/>mock · minecraft · bg3 · witcher3 · cyberpunk · darksouls3"]
        AD --> GL["mb-gamelink<br/>servidor TCP"]
        SRV --> MEDIA["mb-media<br/>SendInput · ViGEmBus<br/>WGC · WASAPI"]
    end

    subgraph Jogo["Processo do jogo"]
        SHIM["shim<br/>(mod Fabric / DLL própria)"]
    end

    SDK == "Control API<br/>gRPC · \\\\.\\pipe\\modbridge-control<br/>ou TCP 127.0.0.1:47900" ==> SRV
    SHIM == "Game Link<br/>TCP 127.0.0.1:47800<br/>protobuf + prefixo varint" ==> GL
    MEDIA -.escreve.-> SHM
    MEDIA -. "input do SO<br/>(janela em foco)" .-> Jogo
```

A mesma figura em texto:

```
 scripts/*.cs
     │ (salvar = recompila)
     ▼
 ModBridge.Scripting ──► ModBridge.Sdk ══ Control API (gRPC) ══► mb-server ──► mb-core ──► adaptador ──► mb-gamelink
                              ▲                                       │                                     ║
                              │ lê                                    ▼                                     ║ Game Link
               Local\ModBridge.Frames / .Audio ◄──── escreve ──── mb-media ── SendInput/ViGEm ──► jogo      ║ (TCP 47800)
                                                                                                            ║
                                                                       shim dentro do jogo ◄════════════════╝
```

### Protocolos

| Canal | Entre | Transporte | Quem inicia |
| --- | --- | --- | --- |
| Control API | host ↔ bridge | gRPC sobre named pipe `\\.\pipe\modbridge-control`; TCP `127.0.0.1:47900` como fallback | host |
| Game Link | shim ↔ bridge | TCP local `127.0.0.1:47800`, protobuf com prefixo de tamanho varint | shim |
| Mídia | bridge → host | memória compartilhada `Local\ModBridge.Frames` e `Local\ModBridge.Audio` | bridge cria, host lê |

Os dois protocolos usam as mesmas mensagens protobuf (`proto/modbridge/v1/`). Um
`SetMovementRequest` que o host manda é o mesmo que chega ao shim dentro de um `Command`. O
Game Link existe para não colocar gRPC/Netty/HTTP2 dentro do jogo: Java, Rust e C++ falam
protobuf com prefixo de tamanho com uma dependência mínima.

## 4. Componentes

### Bridge (`bridge/`)

| Crate | Papel |
| --- | --- |
| `mb-proto` | Código gerado (prost + tonic) a partir de `proto/`. Módulo `mb_proto::v1`. |
| `mb-core` | Trait `GameAdapter`, registro de capacidades, sessões, roteamento de comandos, correlação de `request_id`, barramento de eventos, espelho de estado. Não conhece nenhum jogo pelo nome. |
| `mb-gamelink` | Servidor TCP do Game Link: framing varint, handshake `Hello`/`HelloAck`, heartbeat, filas de entrada e saída por conexão. |
| `mb-server` | Servidor gRPC do Control API (named pipe + TCP). Converte `ResultCode` e erros internos em status gRPC. |
| `mb-media` | Input virtual (SendInput, ViGEmBus), captura de tela (Windows Graphics Capture) e de áudio (WASAPI loopback) para memória compartilhada; fluxo de consentimento do ViGEmBus. |
| `mb-loader` | Pattern scan, hooks e leitura do PE, comuns aos jogos nativos (usado no Cyberpunk e no Dark Souls III; depois BG3 e Witcher 3). |
| `mb-gesture` | Poses do VR no tempo → gestos (apontar, acenar, chamar, parar, oferecer, pegar). Puro e sem dependências; o `mb-shim` o usa dentro do jogo. |
| `mb-vr-rules` | Regras de gestos do VR por projeto: lugares do corpo, gatilhos, ações, conflitos e a leitura por quadro, sem alocar. Serve ao `mb-core` (confere) e ao mod do jogo (reconhece). |
| `mb-coop-pose` | Cabeça e mãos do co-op: compactar, conferir e deslizar entre as poses. Puro e sem dependências; serve ao `mb-peer` e ao mod de cada jogo. |
| `adapters/*` | Um `GameAdapter` por jogo: `mock`, `minecraft` (v0.1), `cyberpunk` e `darksouls3` (as capacidades que a DLL anuncia), `bg3`, `witcher3` (stubs com zero capacidades), entre outros. |
| `bridge-app` | Binários `modbridge-bridge` (sidecar) e `modbridge` (CLI: `status`, `setup gamepad`, `bridge`). |

O `GameAdapter` concentra tudo o que muda de um jogo para outro do lado do bridge: o nome do
jogo (`game`, igual a `Hello.game`), as capacidades conhecidas (constante do crate) e a regra de
roteamento (`route`, que devolve `RouteTarget::Any`, `RouteTarget::Side(lado)` ou
`RouteTarget::Local`). Com `Local`, o próprio adaptador responde em processo
(`execute_local`), como faz o `mock`. Há uma instância de adaptador por sessão, criada por uma
fábrica registrada pelo `bridge-app` no `AdapterRegistry`; um jogo sem adaptador registrado
recebe um adaptador genérico. O resto do bridge trata todos os jogos igual.

### Host (`host/`)

| Projeto | Papel |
| --- | --- |
| `ModBridge.Sdk` | Cliente gRPC (pipe com fallback TCP, `MODBRIDGE_CONTROL`), API tipada sobre os serviços, stream de eventos, leitores do ring buffer de frames e áudio. Não conhece nenhum jogo. |
| `ModBridge.Scripting` | Compilação com Roslyn, `AssemblyLoadContext` coletável, watcher de arquivos, `IModScript`, biblioteca de comandos (ir até, patrulhar, seguir jogador, reagir a som). |
| `ModBridge.Host` | App console que liga tudo e carrega `host/scripts/`. |
| `ModBridge.Bench` | Benchmark de latência (`Ping`), com p50/p95/p99. |
| `ModBridge.IntegrationTests` | Sobe o bridge com `--mock` e roda os cenários contra ele. |

### Shim do Minecraft (`modbridge-conectores/conectores/minecraftjavaedition/fabric/`)

Mod Fabric (pacote `com.evmach.modbridge`, mod id `modbridge`) para Minecraft 26.4.1 com nomes
oficiais da Mojang. Depende só do Fabric Loader e do Mixin que vem com ele; o Fabric API é
opcional (só `compileOnly`). Está dividido em duas partes:

- **núcleo**: link (cliente TCP, filas, reconexão), entrypoints, jogador, mundo, NPCs,
  snapshots e eventos de entidade;
- **features**: companheiro `modbridge:companion` (entidade, IA vazia controlada pela API,
  modelo e animações próprios, sem GeckoLib) e percepção (visão e audição).

A fronteira entre as duas partes está em [CONTRACTS.md §10.2](CONTRACTS.md#102-java-mod-fabric-parte-núcleo--parte-features).

## 5. Fluxo de um comando

```mermaid
sequenceDiagram
    autonumber
    participant S as Script (host)
    participant B as Bridge (mb-server + mb-core)
    participant N as Shim: thread de rede
    participant G as Shim: thread do jogo (tick)

    S->>B: Player.SetMovement(session, forward=1, duration_ms=2000)
    B->>B: resolve sessão · confere capacidade player.movement
    B->>B: adaptador.route → link cliente · request_id = 42 · guarda pendência
    B->>N: Command{request_id=42, timeout_ms=2000, set_movement}
    N->>N: enfileira (não espera nada)
    Note over G: próximo tick
    G->>G: drena a fila · aplica no LocalPlayer
    G->>N: CommandResult{request_id=42, OK} na fila de saída
    N->>B: CommandResult
    B->>B: correlaciona 42 · remove pendência
    B-->>S: CommandReply{code=OK}
```

- O bridge correlaciona pelo `request_id` (único por link). Se o resultado não chega em
  `Command.timeout_ms` (padrão 2000 ms), o host recebe `DEADLINE_EXCEEDED`.
- O tempo de ida e volta tem duas partes: a de rede (meta p95 < 5 ms, medida com `Ping`) e a
  espera pelo próximo tick do jogo (até 50 ms no Minecraft), que não entra na meta.
- Se o link cai com comandos pendentes, eles terminam com `UNAVAILABLE`.

## 6. Fluxo de estado e eventos

```
 tick do jogo ──► diff com o tick anterior ──► TickSnapshot{entities alteradas, removed, world?, events[]}
                                                         │ (só é enviado se houver algo)
                                                         ▼
                                      bridge: atualiza o espelho de estado da sessão
                                                         │
                         ┌───────────────────────────────┼─────────────────────────────────┐
                         ▼                               ▼                                 ▼
              eventos do jogo (entity.*,      entity.updated por entidade         session.opened/closed
              sound.played, perception.*,     alterada (só se o assinante         (gerados pelo bridge)
              companion.*, player.chat)       pediu include_entity_updates)
                         └───────────────────────────────┴─────────────────────────────────┘
                                                         ▼
                                   Events.Subscribe (stream gRPC, filtro por tipo e entidade)
```

- O primeiro snapshot depois do `HelloAck` vem completo (`full = true`); depois só deltas. O
  bridge pede um completo de novo com `ResyncRequest` quando precisa (por exemplo, ao detectar
  um buraco em `seq`).
- As consultas (`GetPlayers`, `ListNpcs`, `GetNpc`, `GetWorld`, `GetPerception`) viram comandos e
  são respondidas pelo jogo, que é a fonte da verdade. O espelho de estado no bridge alimenta
  `entity.updated` e diagnósticos.

## 7. Minecraft: dois lados, uma sessão

No Minecraft, controlar o protagonista é trabalho do **cliente**; NPCs, mundo, companheiro e
percepção ficam no **servidor** (no single-player, o servidor integrado, no mesmo processo).

```
 Processo do Minecraft (uma JVM, instance_id = UUID gerado uma vez)
 ┌──────────────────────────────────────────────────────────────────────┐
 │ entrypoint client ── quando há LocalPlayer num mundo                 │
 │   Hello{game=minecraft, side=SIDE_CLIENT, instance_id=U,             │──┐
 │         caps: player.movement/look/jump/use_item/attack/chat}       │  │
 │                                                                      │  │   bridge: sessão (minecraft, U)
 │ entrypoint main ── quando um MinecraftServer inicia                  │  ├─► session_id = "minecraft-1"
 │   Hello{game=minecraft, side=SIDE_SERVER, instance_id=U,             │  │   links: CLIENT + SERVER
 │         caps: player.query/teleport, world.*, npc.*, companion.*,   │──┘   capacidades = união + input.* + media.*
 │               perception.*, events.*}                               │
 └──────────────────────────────────────────────────────────────────────┘
```

- O bridge junta conexões com o mesmo par (`game`, `instance_id`) numa única sessão. A primeira
  conexão cria a sessão; as seguintes entram como novos links.
- O adaptador `minecraft` roteia `set_movement`, `look`, `jump`, `use_item`, `attack` e `chat`
  para o link cliente e todo o resto para o link servidor. Lado ausente → `UNAVAILABLE` (na
  prática, as capacidades de um lado desconectado somem da sessão e o comando é recusado antes,
  com `UNIMPLEMENTED`; ver [PROTOCOL.md §4.4](PROTOCOL.md#44-sessões-e-lados)).
- Num servidor dedicado só existe o lado servidor: as capacidades do cliente não aparecem em
  `GetCapabilities` e os comandos do protagonista são recusados (`UNIMPLEMENTED`, capacidade
  ausente). Um cliente que entra nesse servidor roda em outra JVM, com outro `instance_id`, e
  vira **outra** sessão, só com o lado cliente. `UNAVAILABLE` aparece quando a capacidade existe
  mas o link daquele lado caiu.
- A sessão fecha quando o último link cai (evento `session.closed`).

## 8. Modelo de threads

### Shim (regra: a thread do jogo nunca bloqueia)

```
           thread de rede (leitura)            thread do jogo (tick)              thread de escrita
 Bridge ──► lê BridgeMessage ─────────────┐
            LinkPing → LinkPong ──────────┼─────────────────────────────────────► fila de saída ──► socket
            Command → fila de comandos ───┼─► drena no tick, aplica,
            ResyncRequest → flag ─────────┘   monta CommandResult ─────────────► fila de saída
                                              monta TickSnapshot (delta) ──────► fila de saída
                                              eventos de mixins → buffer do tick
```

- A rede roda em threads próprias. O tick só faz `poll` em filas sem bloqueio e coloca
  mensagens prontas na fila de saída.
- `LinkPing` é respondido na thread de rede, sem esperar o tick. Por isso o `Ping` com sessão
  mede a latência até o jogo sem a espera do tick.
- Comandos com duração (`SetMovement` com `duration_ms`, `UseItem` com `hold_ms`) viram estado
  no shim, reaplicado a cada tick até expirar ou ser substituído.
- Reconexão com backoff (0,5 s, 1 s, 2 s, 4 s, depois 5 s) em thread própria, para sempre. Sem
  bridge, o jogo segue normal.

### Bridge

- Runtime `tokio` multithread. Cada link do Game Link tem uma tarefa de leitura e uma de
  escrita (canal de saída). Comandos pendentes ficam num mapa `request_id → resposta` com
  timeout.
- Eventos vão para um canal de broadcast; cada `Subscribe` filtra o que recebe. Um assinante
  lento perde eventos antigos, mas nunca atrasa o Game Link.
- O `mb-media` usa threads próprias para captura (WGC) e áudio (WASAPI) e escreve direto na
  memória compartilhada; o gRPC só liga, desliga e consulta.

### Host

- Chamadas ao SDK são assíncronas. O host entrega `OnTick` e `OnEvent` aos scripts a partir do
  próprio laço; um script lento afeta só o host, nunca o bridge nem o jogo.
- A recompilação (Roslyn) roda fora do laço dos scripts; a troca de versão acontece entre dois
  ciclos.

## 9. Sessões e capacidades

- **Sessão** = um processo de jogo conectado, identificado por (`game`, `instance_id`). ID
  `"<game>-<n>"`, por exemplo `minecraft-1`, `mock-1`. Um bridge atende várias sessões ao mesmo
  tempo.
- **`session` vazio** numa requisição = a única sessão conectada. Com zero ou mais de uma sessão,
  o bridge responde `FAILED_PRECONDITION`; sessão inexistente → `NOT_FOUND`.
- **Capacidades** têm nome fixo e versão (`player.movement` v1, ...; lista em
  [PROTOCOL.md §7](PROTOCOL.md#7-capacidades)). O shim declara as suas no `Hello`; o bridge soma as
  próprias (`input.*`, `media.*`) conforme o que o `mb-media` tiver disponível.
- **Checagem antes de rotear:** comando cuja capacidade a sessão não declarou → `UNIMPLEMENTED`,
  sem chegar ao jogo. Scripts consultam `GetCapabilities` antes de usar algo opcional; é isso
  que permite o mesmo script rodar em jogos diferentes.
- **Adaptadores stub** (BG3, Witcher 3) declaram zero capacidades até a fase deles.

## 10. Adaptador `mock`

O `mock` é um jogo simulado dentro do processo do bridge, sem rede e sem Minecraft:

- `modbridge-bridge --mock` cria a sessão `mock-1` logo ao iniciar.
- Ele mantém um mundo pequeno em memória (jogador, NPCs, relógio, sons) e responde aos mesmos
  comandos, gera os mesmos tipos de evento e declara as capacidades que implementa. Os
  comandos passam pelo mesmo caminho do core (sessão, capacidade, roteamento); só no fim o
  adaptador os executa em processo (`RouteTarget::Local`) em vez de mandá-los por um link.
- Serve para três coisas: testes de integração do host (`ModBridge.IntegrationTests`), escrever
  scripts sem abrir o jogo e provar que o núcleo não depende do Minecraft. Se algo só funciona
  com o Minecraft, provavelmente vazou um conceito do Minecraft para o núcleo.
- Tem também um jogador de VR simulado, para testar gestos e botões sem headset (CONTRACTS §27.5).

## 11. Caminho da mídia (input virtual e captura)

O `mb-media` funciona em **qualquer** jogo, sem shim: ele atua no sistema operacional, não
dentro do jogo. Por isso é a primeira coisa a testar num jogo novo.

```mermaid
flowchart LR
    H["Host / SDK"] -- "Input.SendKeys / SendMouse / SendGamepad" --> M["mb-media"]
    M -- "SendInput (janela em foco ou focus_window)" --> W["Jogo"]
    M -- "ViGEmBus (Xbox 360 virtual)" --> W
    H -- "Media.StartScreenCapture / StartAudioCapture" --> M
    W -- "Windows Graphics Capture" --> M
    W -- "WASAPI loopback (sistema ou processo)" --> M
    M -- "escreve" --> F[("Local\\ModBridge.Frames<br/>3 slots, BGRA8")]
    M -- "escreve" --> A[("Local\\ModBridge.Audio<br/>buffer circular")]
    F -- "lê sem cópia extra" --> H
    A -- "lê com read_pos próprio" --> H
```

- **Frames**: três slots com protocolo de sequência (o escritor marca `seq = 0`, copia e
  publica `seq = N`; o leitor confere `seq` antes e depois de copiar). Resolução reduzida por
  padrão (1280×720 no máximo) e modo sob demanda (`on_demand` + `CaptureFrame`) para não gastar
  CPU à toa.
- **Áudio**: buffer circular com `write_pos` monotônico; cada leitor guarda o próprio
  `read_pos` e detecta overrun.
- **Alvo da captura**: a janela do processo da sessão (o bridge sabe o `process_id` pelo
  `Hello`), ou um `process_id`, título de janela ou monitor.
- O controle (ligar, desligar, status) passa pelo gRPC; os dados nunca passam pelo gRPC.

Layouts byte a byte: [CONTRACTS.md §8](CONTRACTS.md#8-memória-compartilhada-mb-media-e-os-jogos-escrevem-modbridgesdk-lê)
e [PROTOCOL.md §10](PROTOCOL.md#10-memória-compartilhada).

## 12. Hot reload dos scripts

Meta: salvar um `.cs` em `host/scripts/` e ver o novo comportamento em menos de 1 s, sem
reiniciar o jogo nem o host.

```
 salvar arquivo ─► watcher (agrupa eventos repetidos) ─► Roslyn compila todos os scripts em memória
                                                              │
                         erros? ── sim ─► console: arquivo(linha,coluna): erro CSxxxx ─► versão antiga continua rodando
                                  └ não ─► OnStop() na versão antiga ─► estado salvo num dicionário serializável
                                           ─► descarrega o AssemblyLoadContext antigo (coletável)
                                           ─► carrega o novo assembly num ALC novo ─► OnStart(estado)
```

- **`IModScript`**: `OnStart`, `OnTick`, `OnEvent`, `OnStop`. O estado passa de uma versão para
  a outra por um dicionário de valores serializáveis, nunca por objetos dos tipos antigos (isso
  impediria o descarregamento).
- **Sem vazamento**: nenhuma referência estática ao script antigo fica no host (handlers de
  evento, timers, tarefas são desligados no `OnStop`). O teste de 100 recargas
  ([TESTING.md](TESTING.md)) confere que a memória não cresce.
- **Biblioteca de comandos**: sequências reutilizáveis (ir até, patrulhar, seguir jogador,
  reagir a som) escritas sobre o SDK, então funcionam em qualquer jogo que tenha as capacidades.

## 13. Regra "só mods próprios" e a exceção ViGEmBus

Nenhum mod, extender ou biblioteca de modding de terceiros é dependência: nada de GeckoLib,
Cyber Engine Tweaks, RED4ext, red4ext-rs, redscript ou Script Extender. O motivo é controle: o
ModBridge não pode quebrar porque um projeto de terceiros atrasou uma atualização, e não pode
exigir que o usuário instale nada além dele.

Permitido:

- bibliotecas gerais (protobuf, tonic, tokio, `windows`, `vigem-client`...);
- ferramentas oficiais dos estúdios (Larian Toolkit, REDkit) e o conteúdo oficial dos jogos;
- recursos do sistema (SendInput, Windows Graphics Capture, WASAPI);
- no Minecraft: Fabric Loader e o Mixin que vem com ele. O Fabric API é opcional: o mod convive
  com ele e pode usá-lo se estiver instalado, mas não exige.

**Exceção: driver ViGEmBus** (controle virtual Xbox 360). Ele não é empacotado nem instalado à
força:

```mermaid
flowchart TD
    A["Bridge inicia (mb-media init)"] --> B{"Driver ViGEmBus instalado,<br/>rodando e ≥ 1.17?"}
    B -- sim --> OK["input.gamepad disponível"]
    B -- não --> C{"Já existe decisão<br/>em bridge.json?"}
    C -- declined --> OFF["input.gamepad desativado<br/>motivo no log e em InputStatus.gamepad_reason"]
    C -- não --> D{"Console interativo<br/>e sem --no-prompt?"}
    D -- não --> OFF
    D -- sim --> E["Pergunta: Instalar o driver ViGEmBus<br/>para o controle virtual? [s/N]"]
    E -- N --> G["grava gamepad.decision = declined"] --> OFF
    E -- s --> H["grava accepted · baixa instalador oficial v1.22.0<br/>confere SHA-256 + assinatura Authenticode"]
    H --> I["executa com elevação (UAC)"] --> J{"detecta de novo"}
    J -- ok --> OK
    J -- falhou --> OFF
    OFF -.-> K["mais tarde: modbridge setup gamepad"] --> H
```

Recusar ou falhar desativa **só** `input.gamepad`. Teclado e mouse (SendInput), captura e todo
o resto continuam funcionando.

## 14. Minecraft: ponto de entrada futuro via `-javaagent`

O shim do Minecraft foi escrito para que o Fabric seja só uma forma de entrar no jogo:

- o núcleo (link, filas, mapeamento de entidades, handlers de comando, snapshots, eventos) é
  escrito contra as classes vanilla e não importa nada do Fabric API;
- os entrypoints Fabric (`main` e `client`) e os mixins são finos: só chamam o núcleo nos
  pontos certos (tick, som tocado, spawn, dano...).

Um segundo ponto de entrada, um **Java agent** (`java -javaagent:modbridge-agent.jar ...`, sem
loader nenhum), pode ser adicionado depois sem reescrever o núcleo: o `premain` registra um
`ClassFileTransformer` que insere nos mesmos pontos as chamadas que hoje os mixins fazem (com
ASM embutido no próprio jar) e inicia o núcleo. Como a 26.4.1 não é ofuscada (nomes oficiais da
Mojang), esses pontos são fáceis de localizar e estáveis entre builds. Isso não faz parte da v0.1.

## 15. Como BG3, Witcher 3 e Cyberpunk entram

Nos três jogos o shim é uma **DLL própria em Rust carregada pelo jogo como proxy DLL**: a DLL
tem o nome de uma DLL de sistema que o executável importa (candidatas a confirmar por jogo:
`version.dll`, `winmm.dll`, `dxgi.dll`, `dinput8.dll`), repassa as funções originais para a DLL
real em `System32` e, numa thread própria (nunca dentro do `DllMain`), inicia o shim.

```
 jogo.exe ──importa──► <proxy>.dll (nossa) ──repassa──► System32\<proxy>.dll (original)
                            │
                            ├─ mb-loader: detecta versão do jogo, pattern scan, hooks
                            ├─ shim do jogo: lê entidades, aplica comandos no tick (hook no laço do jogo)
                            ├─ conteúdo nativo do jogo, quando existe (Osiris no BG3, WitcherScript no Witcher 3)
                            └─ cliente Game Link (Rust: mb-proto + mesmo framing) ══► bridge sidecar (TCP 47800)
```

- **`mb-loader`** (fase 8, comum aos jogos nativos): proxy DLL com repasse de exports, leitura do PE,
  resolução de assinaturas por padrão de bytes (pattern scan) em vez de offsets fixos, hooks,
  detecção de versão do executável (versão desconhecida → só leitura, sem hooks de escrita),
  log em arquivo e config `modbridge.toml` ao lado da DLL.
- **DLL + `GenericAdapter`**: o código específico do jogo fica na DLL dele, no conector. Ela diz no `Hello` o que sabe
  fazer e fala Game Link com o bridge sidecar, igual ao mod do Minecraft; o bridge não tem código de jogo nenhum, a não ser
  o do VRChat, que não aceita mods e é falado por OSC (`mb-adapter-vrchat`).
- **Ordem**: Skyrim (fase 8, [plano](propostas/PLANO-SKYRIM.md)) → BG3 (fase 9) → Witcher 3 (fase 10) → Cyberpunk (fase 11). Os dois primeiros têm
  ferramentas oficiais de conteúdo; o Cyberpunk, sem RED4ext, exige mais engenharia reversa.
- **Começar por leitura**: em cada jogo, primeiro `Hello` + `player.query` (teste de fumaça), depois
  NPCs, depois comandos.

| Jogo | Shim no jogo | Carregamento | Conteúdo nativo | Maior risco |
| --- | --- | --- | --- | --- |
| Baldur's Gate 3 | DLL Rust própria ligada ao Osiris e às estruturas de entidade | Proxy DLL própria | Goals do Osiris e templates de personagem via Larian Toolkit (oficial) | Reconstruir sozinho o acesso a entidades que o Script Extender oferece |
| The Witcher 3 | WitcherScript próprio (`.ws`, compilado pelo jogo) + DLL Rust para rede e hooks | Pasta `mods` do jogo + proxy DLL própria | WitcherScript e REDkit (oficial) | API de funções nativas pouco documentada |
| Cyberpunk 2077 | DLL Rust própria com acesso ao RTTI da REDengine 4 | Proxy DLL própria (sem RED4ext) | Nenhum script nativo utilizável sem redscript; tudo pelo RTTI | Maior esforço de engenharia reversa; atualizações quebram assinaturas |

Detalhes e TODOs de cada jogo: [games/bg3](../games/bg3/README.md),
[games/witcher3](../games/witcher3/README.md), [modbridge-conectores/conectores/cyberpunk2077](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/cyberpunk2077/README.md).

## 16. Decisões e alternativas descartadas

| Decisão | Alternativa descartada | Motivo |
| --- | --- | --- |
| Game Link com protobuf delimitado | gRPC dentro do jogo | Netty/HTTP2 no classpath do jogo conflita com outros mods e pesa no processo |
| Bridge sidecar em Rust | Lógica dentro do mod | Um núcleo para quatro jogos; o jogo só traduz |
| Scripts C# com Roslyn + ALC coletável | Scripts dentro do jogo | Hot reload sem reiniciar o jogo; mesma linguagem para todos os jogos |
| Modelo do companheiro em formato de entidade vanilla, renderer próprio | GeckoLib | Regra "só mods próprios" |
| Tempo em ms, distância em m, ângulo em graus | Ticks, blocos | Unidades neutras servem aos quatro jogos |
| Campos de um jogo só em `extra` | RPC exclusivo de um jogo | Protocolo não se molda ao Minecraft |
| Proxy DLL própria + `mb-loader` | RED4ext, Script Extender, CET | Regra "só mods próprios" |
