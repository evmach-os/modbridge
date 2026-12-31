# Minecraft — como rodar

**Situação:** verificado em 2026-12-19 — singleplayer, servidor dedicado e multiplayer
([v0.1](../../VERIFICACAO-v0.1.md), [v0.2](../../VERIFICACAO-v0.2.md)), IA local ([v0.3](../../VERIFICACAO-v0.3.md)).
É o jogo de referência do ModBridge. **Para só usar** (sem compilar nada), vá direto para
[Instalar e jogar](#instalar-e-jogar-pelo-modbridgeexe).

Esta página cobre só o que é específico do Minecraft. Para o resto, veja os guias gerais:

- [COMO-RODAR.md](../../COMO-RODAR.md): requisitos, compilar e rodar o bridge, host, Studio,
  benchmark, E2E, variáveis de ambiente, portas, logs e solução de problemas gerais.
- [SCRIPTS.md](../../SCRIPTS.md): como escrever scripts e projetos.
- [STUDIO.md](../../STUDIO.md): a IDE.
- Detalhes internos do mod (threads, handlers, mixins, pacotes): [modbridge-conectores/conectores/minecraftjavaedition/README.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/minecraftjavaedition/README.md).

## Versões suportadas

| Item | Versão |
| --- | --- |
| Minecraft | **Java Edition 26.4.1** (o mod aceita a linha `~26.4`) |
| Fabric Loader | **0.20.1** ou mais novo |
| Java | **25** (para compilar/rodar em desenvolvimento: JDK 25; o launcher oficial traz o próprio Java) |
| Fabric API | Opcional (`0.170.0+26.4.1` testado). Só acrescenta o comando `/modbridge status` |
| Mod ModBridge | `0.5.0` (`modbridge-0.5.0.jar`, mod id `modbridge`; vai dentro do `ModBridge.exe`) — protocolo 1.9 |

O mod depende só do Fabric Loader (e do Mixin que vem com ele). Nenhum outro mod é necessário.

## Início rápido (ambiente de desenvolvimento)

Três terminais, na raiz do repositório:

```powershell
# 1) bridge, SEM --mock (com --mock haveria duas sessões)
bridge\target\release\modbridge-bridge.exe

# 2) Minecraft de desenvolvimento (baixa o jogo e o Fabric na primeira vez)
cd ..\modbridge-conectores\conectores\minecraftjavaedition\fabric
.\gradlew.bat runClient            # no Git Bash: ./gradlew runClient

# 3) quando estiver dentro de um mundo: conferir e rodar os scripts
modbridge status                   # minecraft-1 com SIDE_CLIENT e SIDE_SERVER
dotnet run --project host/src/ModBridge.Host
```

Ao entrar num mundo, o mod abre as duas conexões e o bridge cria a sessão `minecraft-1`. Os
mesmos scripts que rodam no `mock` passam a controlar o jogo. Em vez do host, você pode abrir o
projeto no [Studio](../../STUDIO.md) e escolher a sessão `minecraft-1`.

Compilar o bridge e o host: [COMO-RODAR.md §3](../../COMO-RODAR.md#3-compilar).

## Tarefas do Gradle

Em `modbridge-conectores/conectores/minecraftjavaedition/fabric` (`gradlew.bat` no PowerShell/cmd, `./gradlew` no Git Bash). O Gradle 9.9.4
vem pelo wrapper; ele precisa de um **JDK 25** (`JAVA_HOME`).

| Comando | O que faz |
| --- | --- |
| `gradlew runClient` | Cliente de desenvolvimento. Em singleplayer, lado cliente + servidor integrado numa sessão só |
| `gradlew runServer` | Servidor dedicado de desenvolvimento (só o lado servidor) |
| `gradlew runClient -PwithFabricApi` | O mesmo, com o Fabric API no runtime de dev (testa `/modbridge status`). Vale também para `runServer` |
| `gradlew runClient --args="--quickPlaySingleplayer <pasta-do-mundo>"` | Abre direto num mundo salvo em `modbridge-conectores/conectores/minecraftjavaedition/fabric/run/saves/<pasta-do-mundo>` |
| `gradlew runClient -Pmodbridge.gamelink=127.0.0.1:47801` | Bridge em outra porta (repassado ao jogo como `-Dmodbridge.gamelink`) |
| `gradlew build` | Gera `modbridge-conectores/conectores/minecraftjavaedition/fabric/build/libs/modbridge-<versão>.jar` (hoje `modbridge-0.3.3.jar`) |

Os runs de desenvolvimento usam a pasta `modbridge-conectores/conectores/minecraftjavaedition/fabric/run/` (mundos em `run/saves/`, log em
`run/logs/latest.log`, servidor em `run/server.properties` e `run/world/`).

## Configuração do mod

| O quê | Como | Padrão |
| --- | --- | --- |
| Endereço do Game Link | `-Dmodbridge.gamelink=host:porta` (tem precedência) ou variável `MODBRIDGE_GAMELINK` (aceita `tcp://host:porta`) | `127.0.0.1:47800` |
| Endereço nos runs do Gradle | `-Pmodbridge.gamelink=...`, `-Dmodbridge.gamelink=...` no Gradle, ou `MODBRIDGE_GAMELINK` | — |
| Raio de rastreamento do snapshot | `-Dmodbridge.trackRadius=<metros>` | `64` |
| Limiar de mudança de posição | `-Dmodbridge.positionEpsilon=<metros>` | `0.01` |
| Limiar de mudança de rotação | `-Dmodbridge.rotationEpsilon=<graus>` | `0.5` |

O endereço do Game Link tem que bater com o `--gamelink` do bridge. Sem o bridge, o jogo funciona
normalmente e o mod só fica tentando reconectar (0,5 s → 5 s).

## Instalar e jogar (pelo `ModBridge.exe`)

O jeito normal, sem compilar nada. O `.exe` já traz o mod.

1. **Baixe o ModBridge**: o `.zip` da [release mais recente](https://github.com/evmach-os/modbridge/releases/latest); extraia e abra o `ModBridge.exe`
   (para levar num pen drive, abra pelo `ModBridge-portatil.cmd`, que vem junto —
   [modo portátil](../../COMO-RODAR.md#pacote-pronto-modbridgeexe-e-modo-portátil)).
2. **Instale o Fabric Loader** no seu Minecraft: abra o instalador oficial ([fabricmc.net/use/installer](https://fabricmc.net/use/installer/)),
   escolha **Minecraft 26.4.1** e **Loader 0.20.1** (ou mais novo) e clique em **Instalar**. Ele cria o perfil
   `fabric-loader-…-26.4.1` no launcher. O Fabric API é **opcional** (só acrescenta o comando `/modbridge status`).
3. **Instale o mod pelo ModBridge**: abra o `ModBridge.exe` → **Jogar** → cartão **Minecraft**. Ele mostra os
   perfis Fabric encontrados (e a pasta `mods` de cada um); clique em **Instalar** no perfil. O ModBridge copia o
   `modbridge-<versão>.jar` do pacote e remove versões antigas. Sem Fabric, o cartão diz **"Falta o loader de mods"** e dá
   o link e a versão exata. Com o mod no lugar, ele mostra **"Mod instalado"** (ou **"Mod desatualizado"**, com o botão
   **Atualizar**).
4. **Jogue**: abra o launcher do Minecraft com o perfil do Fabric e entre num mundo. Com o ModBridge aberto (na
   janela ou na bandeja), o cartão passa a **Conectado** e a barra de status mostra "Minecraft 26.4.1: conectado".
   **Servidor multiplayer**: o mesmo jar na pasta `mods` do servidor Fabric deixa cada jogador controlar o que é dele
   ([Lados e sessão](#lados-e-sessão)).
5. **Rode scripts**: no Studio, **Exemplos** → grupo **Minecraft** (ou **IA local**) → **Abrir cópia** → **Executar**
   (F5). Para rodar sozinho sempre que o jogo abrir, marque o projeto como **ativo**.

Para atualizar o mod depois de baixar um ModBridge novo: **Jogar** → **Atualizar**. Para remover: **Remover**.

## Instalar à mão (compilando o mod)

1. Gere o jar: `cd ..\modbridge-conectores\conectores\minecraftjavaedition\fabric; .\gradlew.bat build` → `modbridge-conectores\conectores\minecraftjavaedition\fabric\build\libs\modbridge-<versão>.jar`.
2. Instale o **Fabric Loader 0.20.1** para o Minecraft **26.4.1** com o instalador oficial do
   Fabric (ele cria um perfil no launcher).
3. Copie o jar para a pasta `mods` da instalação (no launcher oficial: `%APPDATA%\.minecraft\mods`).
4. Opcional: coloque também o jar do Fabric API (`0.170.0+26.4.1`) para ter `/modbridge status`.
5. Abra o bridge e depois o jogo pelo perfil do Fabric. Para outro endereço do Game Link,
   acrescente `-Dmodbridge.gamelink=host:porta` nos argumentos da JVM do perfil, ou defina
   `MODBRIDGE_GAMELINK` antes de abrir o launcher.

**Servidor dedicado:** um servidor Fabric (Loader 0.20.1, Minecraft 26.4.1) com o mesmo jar em
`mods/`. O bridge precisa rodar na máquina do servidor (ou o servidor apontar o Game Link para
ele).

## Lados e sessão

O mod abre **duas conexões** com o mesmo `instance_id` (um por JVM) e o bridge as junta numa sessão
só:

| Lado | Abre quando | Fecha quando | Capacidades |
| --- | --- | --- | --- |
| `SIDE_SERVER` | um servidor (integrado ou dedicado) termina de iniciar | o servidor para | `player.query`, `player.teleport`, `world.*`, `npc.*`, `companion.*`, `perception.*`, `events.*` (25) |
| `SIDE_CLIENT` | há um jogador local dentro de um mundo | 2 s depois de sair do mundo | `player.movement`, `player.look`, `player.jump`, `player.use_item`, `player.attack`, `player.chat`, `player.inventory`, `player.equip` (8) |

O que isso significa na prática:

| Situação | Sessões | Observação |
| --- | --- | --- |
| Singleplayer (`runClient` + mundo) | `minecraft-1` com os dois lados | O caso normal: tudo disponível |
| Cliente no menu principal | nenhuma (ou só a do servidor, se houver) | Comandos do protagonista → `UNAVAILABLE` |
| Servidor dedicado (`runServer`) | `minecraft-1` só com `SIDE_SERVER` | Não há jogador local: comandos do protagonista → `UNAVAILABLE` |
| Cliente (outra JVM) entrando no servidor dedicado com o mod | **duas** sessões: a do servidor e a do cliente | Escolha a sessão no host (`--session`) ou no Studio |
| Cliente com o mod num servidor **sem** o mod | só o lado cliente | Só movimento, câmera, pulo, ataque, uso de item, chat, inventário e troca de item |

### Singleplayer × servidor dedicado

- **Singleplayer pausa**: com o menu (Esc) aberto ou, por padrão, quando a janela perde o foco, o
  servidor integrado para de fazer tick e os comandos expiram (`DEADLINE_EXCEEDED`). Desligue a
  pausa ao perder o foco com **F3 + P** (fica salvo em `options.txt` como `pauseOnLostFocus:false`).
- **Servidor dedicado vazio**: o servidor pausa quando fica sem jogadores
  (`pause-when-empty-seconds`, 60 s no `run/server.properties` de desenvolvimento) e, mesmo antes
  disso, sem jogador perto os chunks não ficam carregados e as entidades não fazem tick. Comandos
  de movimento de NPC só têm efeito visível com um jogador por perto.
- **Primeiro `runServer`**: se o servidor parar pedindo o EULA, aceite editando
  `modbridge-conectores/conectores/minecraftjavaedition/fabric/run/eula.txt` (`eula=true`).
- **Conectar o `runClient` ao `runServer`**: Multijogador → `localhost`. O
  `run/server.properties` de desenvolvimento usa `online-mode=false`, porque a conta do cliente de
  desenvolvimento é offline.

### Identidade do mundo (`save_id`)

Protocolo 1.3: o `WorldState` do `world.query` (e do `TickSnapshot`) traz a identidade estável do save, que o host
usa como chave da memória "por mundo"
([CONTRACTS §16.6](../../CONTRACTS.md#166-identidade-do-mundo-worldstatesave_id-e-save_name)):

| Campo | No Minecraft |
| --- | --- |
| `save_name` | Nome do mundo (`LevelName` do `level.dat`, o que aparece na lista de mundos). No dedicado, em geral o `level-name` do `server.properties` |
| `save_id` | `<pasta do save>-<semente>`: a pasta é `saves/<pasta>` no singleplayer e a do `level-name` no dedicado; a semente é a do mundo, em base 36 sem sinal (ex.: `Novo_mundo-1d6a3qpn9u8e`) |

- A pasta vai saneada: sem acentos, o que não for `[A-Za-z0-9._-]` vira `_`, pontos e `_` das pontas saem e o
  tamanho fica em até 64 caracteres; se não sobrar nada (nome só com caracteres não latinos), vira `save-<hash>`.
  Ex.: pasta `Mundo Mágico` com semente `-123` → `Mundo_Magico--123`.
- É o mesmo em todas as dimensões e entre reinícios. Renomear o mundo (Editar mundo) muda só o `save_name`; copiar
  o save para outra pasta muda o `save_id`. A semente junto evita que dois servidores com a pasta `world` se
  confundam.
- Vale no singleplayer/LAN (servidor integrado) e no servidor dedicado com o mod. Pelo relé multiplayer o
  `world.query` é respondido pelo servidor, então o valor é o dele (o `TickSnapshot.world` da visão do cliente pelo
  relé vem sem esses campos). Num servidor sem o mod não há `world.query`: o host usa `minecraft-padrao`.

## Mundo de teste

Os testes manuais e os roteiros E2E usam um mundo fixo, para que posições e resultados sejam
sempre os mesmos. Receita completa (cenário com sino, parede e observadores):
[TESTING.md §4](../../TESTING.md#4-mundo-de-teste-fixo-minecraft). Resumo:

| Opção | Valor |
| --- | --- |
| Semente | `modbridge` |
| Tipo | Superplano clássico (o jogador pisa em y = −60) |
| Modo / dificuldade | Criativo / Fácil |
| **Permitir comandos (cheats)** | **Sim** — vários roteiros E2E usam `/summon` e `/fill` via `Player.Chat` |
| Regras | Sem spawn natural de mobs, sem ciclo do dia e do clima |

Para abrir direto nele: `.\gradlew.bat runClient --args="--quickPlaySingleplayer <pasta-do-mundo>"`
(a pasta dentro de `run/saves/`). Um mundo sem cheats pode virar LAN com "Permitir comandos" para
os roteiros que precisam.

Roteiros E2E: [COMO-RODAR.md §10](../../COMO-RODAR.md#10-roteiros-ponta-a-ponta-e2e)
(`client` para singleplayer, `server` para o servidor dedicado).

## Capacidades

Declaradas pelo mod (`modbridge-conectores/conectores/minecraftjavaedition/fabric/src/main/java/com/evmach/modbridge/core/Capabilities.java`):

| Capacidade | Lado | No Minecraft |
| --- | --- | --- |
| `player.query` | servidor | Jogadores com posição, rotação, vida e tags (`player`; `local` para o dono do mundo integrado) |
| `player.movement` | cliente | Substitui as teclas de movimento por `duration_ms`; `strafe` positivo = direita; `sprint`, `sneak` |
| `player.look` | cliente | Rotação absoluta, delta, olhar para posição ou entidade, com **mira suave** (`duration_ms`, abaixo). Convenção `minecraft`: yaw 0 = +Z (sul), 90 = −X (oeste); pitch −90 = para cima, +90 = para baixo (limitado a ±90°) |
| `player.jump` | cliente | Pulo de 1 tick (o jogo decide se pode pular) |
| `player.teleport` | servidor | Qualquer entidade; troca de dimensão com `world` |
| `player.use_item` | cliente | Interagir com entidade/bloco ou usar o item da mão pedida; `hold_ms` segura o botão |
| `player.attack` | cliente | Alvo por ID ou o que estiver na mira (como o clique esquerdo) |
| `player.chat` | cliente | Mensagem no chat; começando com `/` vira comando, **com as permissões do jogador** |
| `player.inventory` | cliente | Protocolo 1.3: barra de atalhos (9 slots, teclas 1 a 9, vazios com `id ""`), slot selecionado, as duas mãos, armadura, mochila (slots 9 a 35 ocupados) e fome (`FoodData`, 0 a 20). Cada item traz `kinds` (`food`, `sword`, `bow`, `arrow`, `shield`...) e, na comida, `nutrition`/`saturation`; na besta, `charged` |
| `player.equip` | cliente | Protocolo 1.3: selecionar o slot da barra (0 a 8; 9 ou mais → `INVALID_ARGUMENT`) e trocar as mãos (a tecla F; espectador → falha) |
| `player.autopilot` | cliente | Protocolo 1.7: o piloto automático que dirige o personagem com teclas e mira — `walk` (`WalkAsync`), `mine_block` (`MineBlockAsync`), `place` (`PlaceAsync`), `eat` (`EatAsync`), `collect` (`CollectAsync`), `activate` (protocolo 1.9: mira e clique direito) e `stop`; eventos `player.task_progress`/`player.task_finished` — [abaixo](#piloto-automático-do-jogador-protocolo-17) |
| `player.tasks` | servidor | Protocolo 1.7: o que o piloto automático calcula no servidor — `path` (`PathAsync`, só o caminho a pé desde a 1.8), `craft` (`CraftAsync`), `smelt` (`SmeltAsync`) e `stop`. O `scan` foi aposentado no protocolo 1.8 (procurar é do host) |
| `world.query` | servidor | Hora, clima, dimensões e (protocolo 1.3) a identidade do save, `save_id`/`save_name` ([abaixo](#identidade-do-mundo-save_id)). Parâmetros: `up_axis = "y"`, `day_length_ms = 1200000` |
| `world.time` | servidor | Hora do dia em ms (1 dia = 1 200 000 ms = 24 000 ticks), mantendo o número do dia |
| `world.weather` | servidor | `clear`, `rain`, `thunder` + duração (o clima é global no 26.x) |
| `world.block` | servidor | Colocar/remover bloco por id; propriedades do estado em `extra` |
| `world.blocks` | servidor | Protocolo 1.8: `GetBlocksAsync` lê os blocos de uma região (até 32 768 células por pedido; o SDK divide) com as propriedades de cada tipo — o "olho" do host — [abaixo](#mundo-de-blocos-o-mod-é-a-api-o-host-decide-protocolo-18). No relé é leitura |
| `world.spawn` | servidor | Tipo (`minecraft:husk`...), posição, rotação, nome; `extra`: `persistent`, `no_ai`, `finalize`, `name_visible` |
| `world.despawn` | servidor | Remove a entidade |
| `npc.query` | servidor | Mobs (exceto jogadores e o companheiro); filtros por raio, tipo e limite |
| `npc.goals` | servidor | Goals da IA (classe, prioridade, rodando) e o evento `entity.goal_changed` |
| `npc.move_to` | servidor | Navegação do mob com multiplicador de velocidade e distância de parada |
| `npc.follow` | servidor | Segue um alvo; `max_distance_m` > 0 teleporta o NPC para perto quando passa disso (como os pets) |
| `npc.attack` | servidor | Define o alvo de ataque do mob |
| `npc.look_at` | servidor | Olha para posição/entidade por 3 s |
| `npc.animation` | servidor | Animações genéricas mapeadas para o vanilla: `swing`/`attack`/`wave`, `swing_offhand`, `hurt`, `jump`, `sit`, `crouch`/`sneak`, `celebrate`, `love`/`heart`, `angry`, `happy`, `poof`; `stop`/`none` encerram |
| `npc.say` | servidor | `<Nome> texto` para jogadores no raio (padrão 32 m) |
| `companion.spawn` | servidor | Entidade própria `modbridge:companion` com modelo e animações próprios |
| `companion.control` | servidor | `follow` (para a `min_distance_m` — padrão 4,5 — e só volta a andar quando o alvo passa de min + 2,5 m: fica a ~4,5–7 blocos sem colar nem recalcular o caminho a cada passo; desde a 0.3.5), `move_to`, `attack`, `pick_up`, `give`, `say`, `look_at`, `play_animation`, `stop`. Protocolo 1.4: `give` sem item entrega o último item que ele coletou (não a espada da mão). Protocolo 1.5: `rename` (`RenameAsync`) troca o nome em cima dele — [abaixo](#nome-do-parceiro-protocolo-15). Protocolo 1.6: `expression` (`ExpressAsync`) força uma expressão da viseira e liga/pisca/apaga a antena — [abaixo](#parceiro-autônomo-protocolo-16). Protocolo 1.8: `walk` (`WalkAsync`: anda pelos pontos, sem procurar caminho); o `follow` só usa a navegação do jogo (não cava nem constrói). Protocolo 1.9: `wait` (`WaitAsync`: para; com `sandbox`, passeia num raio, padrão 6 m) — [abaixo](#companheira-e-jogador-no-protocolo-19) |
| `companion.inventory` | servidor | Protocolo 1.4: o que o companheiro carrega (`Companions.GetInventoryAsync`: mãos, armadura e mochila; sem barra e sem fome) e a ação `equip` (`EquipAsync`: equipa um item que ele carrega; sem item, escolhe sozinho) — [abaixo](#itens-e-mineração-do-parceiro-protocolo-14) |
| `companion.dig` | servidor | Protocolo 1.8: `break_block` (`BreakBlockAsync`): quebra **um** bloco a até 5 m, como um jogador (ferramenta, tempo, durabilidade, drop). Não anda nem escolhe. No multiplayer, permissão `companion.mine` |
| `companion.craft` | servidor | Protocolo 1.6: `craft` (`CraftAsync`: fabrica pela receita do jogo com o que carrega; 3x3 usa/coloca e recolhe a mesa de trabalho) e `place` (`PlaceAsync`: coloca um bloco que carrega). No multiplayer, permissão `companion.mine` — [abaixo](#parceiro-autônomo-protocolo-16). Protocolo 1.8: `place` ganhou `face` |
| `companion.interact` | servidor | Protocolo 1.9: `interact` (`InteractAsync`): anda até e usa porta, alçapão, portão, alavanca, botão ou baú/barril (abre e fecha) — [abaixo](#companheira-e-jogador-no-protocolo-19) |
| `companion.appearance` | servidor | Protocolo 1.9: `appearance` (`SetAppearanceAsync`): preset de cores do corpo; `params.avatars` = `default` + a paleta do `skin` (`azul`, `vermelho`, `verde`, `amarelo`, `roxo`, `laranja`, `rosa`, `grafite`) |
| `perception.vision` | servidor | Campo de visão + linha de visada por raycast (padrões: 120°, 24 m) |
| `perception.hearing` | servidor | Sons tocados no servidor, com atenuação e oclusão por blocos (padrão 16 m) |
| `events.entity` | servidor | `entity.spawned`, `entity.removed`, `entity.died`, `entity.damaged`, `entity.target_changed`, `entity.goal_changed`, `player.chat` |
| `events.perception` | servidor | `perception.changed` |
| `events.companion` | servidor | `companion.interact` (clique direito no companheiro), `companion.action_finished` (1.6: `craft`, `place`; 1.8: `break_block`, `walk`), `companion.item_received` (1.4: alguém deu um item a ele), `companion.task_progress`, `companion.healed`, `companion.shutdown` e `companion.rebooted` (1.6); 1.9: `companion.downed`/`companion.recovered` (junto com shutdown/rebooted), `companion.control_released`/`control_restored` (`cause = "downed"`) e `companion.lost`; `action_finished` também de `interact` e `wait` |

**Mira suave (protocolo 1.3).** O olhar do protagonista gira como o de um jogador: sem `duration`, o tempo sai do
ângulo (100 a 250 ms, acelera e freia); `duration: TimeSpan.Zero` gira na hora (como antes da 1.3); outro valor usa
esse tempo (até 5 s). O `await` de `LookAsync`/`TurnAsync`/`LookAtAsync`/`LookAtEntityAsync` só termina quando a mira
chega (com `LookAtEntityAsync`, a mira acompanha o alvo durante o giro); um `look` novo no meio substitui o anterior
(resposta com `replaced = true`). Em laços apertados de mira, ou para "estalar" a câmera, passe `TimeSpan.Zero`.

```csharp
var inv = await ctx.Session.Player.GetInventoryAsync(ct: ct);              // player.inventory
if (inv.FindInHotbar(ItemKinds.Bow) is { } bow && inv.Has(ItemKinds.Arrow))
{
    await ctx.Session.Player.SelectSlotAsync(bow.Slot, ct: ct);            // player.equip (tecla 1 a 9)
    await ctx.Session.Player.LookAtEntityAsync(alvoId, ct: ct);            // mira suave, termina quando chega
    await ctx.Session.Player.UseItemAsync("main", TimeSpan.FromSeconds(1), ct: ct); // puxa e solta o arco
}
```

`companion.mine` e `companion.explore` (as macros `mine`, `explore`, `obtain` e `staircase`) foram **aposentadas no
protocolo 1.8**: o mod não as declara mais e o bridge responde `UNIMPLEMENTED` — [abaixo](#mundo-de-blocos-o-mod-é-a-api-o-host-decide-protocolo-18).

Do bridge (valem com ou sem o mod): `input.keyboard`, `input.mouse`, `input.gamepad`,
`media.screen`, `media.audio`. A captura com `session = minecraft-1` encontra a janela pelo PID que o
mod informa; o input usa `focus_window: "Minecraft"`.

`companion.abilities` (`use_ability`), `events.dialogue`, `events.quest` e `events.location` (protocolo 1.9) **não**
são declaradas no Minecraft: o bridge responde `UNSUPPORTED`.

### Companheira e jogador no protocolo 1.9

O que a fase 8 (Skyrim, [CONTRACTS.md §22](../../CONTRACTS.md#22-companheira-humana-rpgs-e-skyrim-protocolo-19))
acrescenta ao Minecraft — a "regra dos dois jogos": o mesmo contrato vale aqui e no Skyrim.

- **`wait`** (`companion.control`): resposta imediata com `data.mode` (`stay` ou `sandbox`) e `position`. Sem
  `sandbox`, fica parado no ponto (com `position`, anda até lá antes), olha o dono e pega o que jogarem perto; com
  `sandbox`, passeia a esmo a até `radius_m` (0 = 6 m, máximo 32) do ponto. Vale até outra ordem
  (`companion.action_finished` com `action = "wait"` e `interrupted`/`stopped`).
- **`interact`** (`companion.interact`): `entity_id`, senão `position`, senão o objeto mais perto à frente dela (até
  4 m). Anda até ~3 m com a navegação do jogo e usa: porta, alçapão e portão (abre se fechado, fecha se aberto),
  alavanca (liga/desliga), botão (aperta) e contêiner (baú, barril, baú do ender, caixa de shulker: abre a tampa por
  ~1,5 s e fecha; não mexe no conteúdo). Entidade: chega perto e acena. Resposta `accepted`; alvo inexistente ou a
  mais de 48 m → `accepted = false` com `reason` (`not_found`/`too_far`) e o `action_finished` da falha, sem
  interromper a ação em andamento. Fim: `target`, `kind` (`door`, `trapdoor`, `gate`, `lever`, `button`,
  `container`, `npc`, `other`), `state` (`open`/`closed`/`on`/`off`), `block`; falhas `not_found`, `unreachable`,
  `locked` (porta/alçapão de ferro), `timeout` (30 s), `interrupted`.
- **`appearance`** (`companion.appearance`): troca a cor do corpo (o mesmo que `expression.skin`); vazio = `default`.
  Nome fora de `params.avatars` → `INVALID_ARGUMENT` com `data.reason = "unknown_avatar"`.
- **`activate` do jogador** (`player.autopilot`, cliente): mira suave e clique direito no bloco/entidade
  (`entity_id`, senão `position`, senão o que está na mira). Não anda: fora do alcance do jogador → `too_far`.
  Responde na hora; `player.task_finished` (`action = "activate"`) logo depois do clique (o baú abre a tela em
  seguida), com `target`, `kind`, `state` (o previsto pelo cliente) e `block`; falhas `not_found`, `too_far`,
  `unreachable` (outro bloco na frente), `locked`, `rejected`, `timeout`.
- **Regra de controle**: no Minecraft só o desligar libera o controle (`cause = "downed"`). No mesmo instante do
  `companion.shutdown` saem `companion.downed` (`cause` igual à do shutdown, `category` genérica — `fall`, `drown`,
  `fire`, `explosion`, `projectile`, `damage` —, `health`; `target` = quem derrubou) e
  `companion.control_released`; ao religar, junto do `companion.rebooted`, `companion.recovered` e
  `companion.control_restored`. Enquanto isso toda ordem (menos `expression` e `rename`, como no 1.6) responde
  `UNAVAILABLE`, "o jogo está controlando a companheira (downed)", `data.cause`. O `ListCompanions` mostra
  `extra.control` (`host`/`game`) e `extra.control_cause`.
- **`companion.lost`**: além de `max(64, max_distance_m do follow)` do dono (`reason = "far"`, `distance_m`) ou em
  outra dimensão (`"other_cell"`, `distance_m = -1`), uma vez por afastamento (rearma a menos de limite − 8 m).

### Mundo de blocos: o mod é a API, o host decide (protocolo 1.8)

Regra do ModBridge: **o jogo só traduz**. Desde a 0.3.8 o mod não decide mais aonde ir, que bloco quebrar nem que
formato cavar; ele oferece **primitivas** e o host (C#, biblioteca `ModBridge.Voxels`) monta o comportamento em cima
delas — dá para corrigir e personalizar no projeto sem recompilar o mod ([proposta](../../propostas/API-PRIMITIVAS.md),
[CONTRACTS §21](../../CONTRACTS.md#21-primitivas-de-mundo-e-decisões-no-host-protocolo-18)).

| Primitiva (SDK) | Capacidade | O que o mod faz |
| --- | --- | --- |
| `World.GetBlocksAsync(min, max, includeInfo)` | `world.blocks` | Lê a região: paleta (`minecraft:air` primeiro; `""` = chunk não carregado) e, com `includeInfo`, as propriedades de cada tipo (sólido, atravessável, líquido, perigoso, cai, dureza, ferramenta pelas tags `mineable/*`, nível, drop, tags) |
| `Companions.BreakBlockAsync(id, posição)` | `companion.dig` | Quebra **um** bloco a até 5 m (olhos → centro), com a ferramenta que carrega; `too_far` se longe, `missing_tool` + `needed`, `protected` (construções/permissões) |
| `Companions.WalkAsync(id, pontos)` | `companion.control` | Anda pelos pontos sem pathfinding (passo, pulo, nado; `stuck` ~3 s sem avançar, `unsafe` diante de lava/queda > 3) |
| `Companions.PlaceAsync(id, bloco, posição, face: "up")` | `companion.craft` | Põe um bloco encostado na face do apoio (`no_support` se não há) |
| `Companions.FollowAsync(id)` | `companion.control` | Só a navegação do jogo; preso, o host traz com `ComeToAsync` |

O host decide com o `VoxelWorker` (o mesmo para o parceiro e para o jogador): **"pedra" = pedra e pedregulho** (não
diorito/andesito/granito, que são palavras próprias), "pega 20 pedras" junta o que está à vista e, sem nada, cava um
**túnel 3x3** para a frente (ou escada para baixo se na frente só há terra), minério em túnel 1x2, "vem até mim" vem
pelo pathfinder do host (cava e faz ponte se precisar), "obter ferro" faz a picareta que faltar, procura e volta. Com
IA, as ferramentas do parceiro são feitas pelo host:

| Ferramenta da IA | Capacidade | O que faz |
| --- | --- | --- |
| `minerar(alvo, quantidade?, raio?, formato?, largura?, altura?, direcao?)` | `companion.dig` | Junta como um jogador (`GatherAsync`): à vista primeiro; senão túnel (3x3 para pedra/terra, 1x2 para minério) ou escada |
| `obter(alvo, quantidade?)` | `companion.dig` | A ação completa (`ObtainAsync`): ferramenta, busca, mineração e volta ao dono |
| `procurar(alvo, distancia?)` | `world.blocks` | Só acha e vai (`ExploreAsync`): material ou caverna/ravina/paredão |
| `cavar_escada(profundidade, largura?, direcao?)` | `companion.dig` | Escada para baixo (até 64 degraus) |
| `cavar_tunel(comprimento, largura?, altura?, direcao?)` | `companion.dig` | Túnel reto (ex.: 3x3) |
| `quebrar_bloco(x, y, z)` | `companion.dig` | Vai até alcançar e quebra um bloco exato |
| `vir_ate(alvo?)` | `world.blocks` | "Vem aqui": chega até o dono (ou `alvo`) pelo caminho do host |
| `colocar(bloco, x?, y?, z?, face?)` | `companion.craft` | Põe um bloco onde pedirem |

Cada uma começa um trabalho em segundo plano (`VoxelJobs`; `parar` também o interrompe) e o fim chega como o evento
`host.work_finished` — [IA.md §6](../../IA.md#6-ferramentas-de-jogo), [SCRIPTS.md §4](../../SCRIPTS.md#mundo-de-blocos-o-host-decide-protocolo-18).

```csharp
var s = ctx.Session;
var opcoes = new GatherOptions { Pattern = DigPattern.Tunnel, Width = 3, Height = 3 };
var r = await VoxelJobs.Start(s, parceiroId, "gather", (w, c) => w.GatherAsync("pedra", 20, opcoes, c), ct);
await s.Companions.SayAsync(parceiroId, r.Message, ct: ct);                  // "peguei 20 de pedra"
```

Limites: o parceiro não funde, então picaretas de ferro ou melhores não saem da cadeia de ferramentas
(`missing_tool`: dê a ferramenta a ele); o host só enxerga chunks carregados.

### Itens e mineração do parceiro (protocolo 1.4)

**Como dar itens ao parceiro** (dois jeitos, os dois geram o evento `companion.item_received`):

1. **Agachado + clique direito nele com o item na mão** (`source = "click"`). Agachado com a mão **vazia** e o
   clique normal continuam sendo `companion.interact` (nos exemplos: o "relatório" e a troca de modo).
2. **Jogar o item perto dele** (tecla Q; `source = "thrown"`): ele pega sozinho.

Ele **equipa sozinho** o que for melhor: arma (espada, machado, maça, tridente) com mais dano que a atual → mão
principal (a anterior vai para a mochila); armadura com mais defesa → o slot do corpo; escudo → mão secundária, se
estiver vazia; ferramentas, comida e o resto → mochila. Pegar uma maçã do chão não tira a espada da mão. Ao atacar,
ele segura a melhor arma que tiver; ao minerar, a ferramenta certa (e volta para a arma no fim). O evento diz onde o
item foi parar (`slot`: `main`, `off`, `head`, `chest`, `legs`, `feet` ou `backpack`) e se ele equipou (`equipped`).

**Mineração**: a ação `mine` do mod (1.4, `companion.mine`) foi **aposentada no protocolo 1.8**; minerar agora é do
host ([acima](#mundo-de-blocos-o-mod-é-a-api-o-host-decide-protocolo-18)), que escolhe os blocos e manda quebrar um a
um. A ferramenta continua seguindo **a regra do jogador**: sem a picareta certa o minério não dá drop, então o
`break_block` falha com `missing_tool` + `needed` (ex.: `stone_pickaxe` para minério de ferro) e o host tenta fazer a
ferramenta; ele usa a melhor que carrega, gasta durabilidade e quebra na velocidade de um jogador.

```csharp
var c = ctx.Session.Companions;
var inv = await c.GetInventoryAsync(parceiroId, ct);                       // companion.inventory
if (inv.FindItem("minecraft:iron_sword") is { } espada)
    await c.EquipAsync(parceiroId, espada.Id, EquipSlots.Main, ct: ct);     // ou EquipAsync(parceiroId) = escolhe sozinho
await VoxelJobs.Start(ctx.Session, parceiroId, "gather", (w, k) => w.GatherAsync("ferro", 5, null, k), ct); // host
await c.GiveAsync(parceiroId, ct: ct);                                      // sem item: o último que ele coletou
```

**Servidor multiplayer:** ler o inventário e equipar vêm com o grupo `companion`; minerar (desde a 1.8, quebrar
blocos: `companion.dig`, e também `companion.craft`) exige o grupo
**`companion.mine`** no `config/modbridge-server.json`, ligado por padrão para todo dono de companheiro (vem junto
com `companion` enquanto `"companionMine": true`, o padrão). O admin desliga para todos com `"companionMine": false`
(só quem estiver em `grant` com `"companion.mine"` continua) ou para um jogador com
`"deny": { "Fulano": ["companion.mine"] }`. Em singleplayer e na LAN do dono, sempre vale.

### Nome do parceiro (protocolo 1.5)

`Companions.RenameAsync(id, nome)` (ação `rename`, capacidade `companion.control`) troca o nome que aparece em cima
do parceiro, na hora, sem interromper o que ele está fazendo; `ListCompanions` e o estado da entidade passam a
mostrar o novo, e o nome fica salvo no mundo. Até **32 caracteres** (mais → `ModBridgeInvalidArgumentException`);
nome **vazio** tira o nome visível. No multiplayer, vale a mesma regra das outras ordens ao parceiro (o dono, com o
grupo `companion`). Para a IA, a ferramenta `mudar_nome(nome)` — [IA.md §6](../../IA.md#6-ferramentas-de-jogo) e
[CONTRACTS §18](../../CONTRACTS.md#18-nome-do-companheiro-protocolo-15).

```csharp
var sozinho = (await ctx.Session.Player.GetPlayersAsync(ct)).Count <= 1;
await ctx.Session.Companions.RenameAsync(parceiroId, sozinho ? "Nova" : "Nova (Ana)", ct);   // LAN: mostra o dono
```

Nos exemplos `04` e `06`, cada parceiro ganha um nome próprio de uma lista de "nomes de IA" (sem repetir no mesmo
mundo), o dono troca com `!nome <novo>` (e, com IA, pedindo) e o rótulo mostra o dono quando há mais de um jogador
no mundo (`Nova (Ana)`).

### Parceiro autônomo (protocolo 1.6)

**Ações complexas e passos.** As ações complexas da 1.6 que decidiam dentro do mod — `obtain` ("obter ferro"),
`explore` ("procurar em volta") e `staircase` (escada) — foram **aposentadas no protocolo 1.8** e refeitas no host
(`VoxelWorker.ObtainAsync`, `ExploreAsync`, `StaircaseAsync`;
[acima](#mundo-de-blocos-o-mod-é-a-api-o-host-decide-protocolo-18)). No mod ficaram os passos:

| Ação (SDK) | Capacidade | O que faz |
| --- | --- | --- |
| `CraftAsync(id, item, count)` | `companion.craft` | Fabrica pela receita do jogo com o que carrega; receita 3x3 usa uma mesa a até 4 blocos ou coloca a que carrega e a recolhe no fim. Faltou material → `missing_materials` + `missing` |
| `PlaceAsync(id, bloco, posição?, face: ...)` | `companion.craft` | Coloca um bloco que carrega (sem posição = à frente dele, no chão; `face` = a face do apoio, 1.8) |

O fim chega em `companion.action_finished` (`crafted`/`missing`) —
[CONTRACTS §19](../../CONTRACTS.md#19-parceiro-autônomo-e-aparência-protocolo-16). Com IA, o jogador só fala
("procura ferro", "faz uma picareta") e a IA escolhe entre `obter` (pedido grande, feito pelo host) e os passos
(`procurar`, `fabricar`, `colocar`, `minerar`, `cavar_tunel`...) — [IA.md §6](../../IA.md#6-ferramentas-de-jogo).

```csharp
var c = ctx.Session.Companions;
await c.CraftAsync(parceiroId, "minecraft:stone_pickaxe", ct: ct);          // companion.craft
var dono = await VoxelJobs.OwnerOfAsync(ctx.Session, parceiroId, ct);
_ = VoxelJobs.Start(ctx.Session, parceiroId, "obtain", (w, k) => w.ObtainAsync("ferro", 3, dono, null, k)); // host
```

**Servidor multiplayer:** `place`, `craft` e `break_block` mexem no terreno e exigem a mesma permissão da mineração
(`companion.mine`, `"companionMine"` no `config/modbridge-server.json`); sem ela, `companion.craft` e `companion.dig`
não são declaradas.

**Expressões e antena.** A viseira é uma tela com expressões animadas em pixel art (com brilho próprio):
`neutral` (pisca), `happy`, `angry`, `resting` (zZ), `thinking` (…), `focused`, `surprised`, `hurt`, `sad`, `love`
(coração), `talking`. Sozinho, ele escolhe pela ação: atacando → `angry`; seguindo → `happy`; parado → `resting`;
minerando/fabricando/obtendo → `focused`; levou dano → `hurt`; vida < 35% → `sad`; recebeu item → `surprised`;
curou com minério → `love`; falou → `talking`. A **antena** mostra a IA: `on` (acesa) = conectada, `blink` = pensando,
`off` (cinza, o padrão) = sem IA. Scripts forçam com `ExpressAsync` (capacidade `companion.control`); tudo é
sincronizado para os outros jogadores com o mod.

```csharp
await c.ExpressAsync(parceiroId, CompanionFaces.Thinking, TimeSpan.FromSeconds(10), CompanionAntenna.Blink, ct);
await c.ExpressAsync(parceiroId, CompanionFaces.Auto, antenna: CompanionAntenna.On, ct: ct);  // volta ao automático
```

**Cores do parceiro.** O corpo (macacão, emblema do "2", calça, luvas e mochila) tem 8 cores prontas: `azul` (a de
sempre, padrão), `vermelho`, `verde`, `amarelo`, `roxo`, `laranja`, `rosa` e `grafite`. A viseira, as expressões e a
antena são iguais em todas. A cor vai pela mesma ação de aparência (`expression`, campo `skin`; `"default"` volta ao
padrão), vale também desligado, fica salva no mundo e todos os jogadores com o mod veem a mesma. No estado:
`extra.skin` (`""` = padrão) — no SDK, `EntityState.Skin`. Nos nativos **Parceiro** e **Parceiro (IA)**: opção `cor`
no Studio (`auto` = cada parceiro ganha uma cor diferente), `!cor vermelho` no chat ou, com IA, só pedir ("muda tua cor
pra verde"; a IA usa a ferramenta `mudar_cor`) — a cor pedida fica lembrada nos próximos mundos.

```csharp
await c.SetSkinAsync(parceiroId, CompanionSkins.Verde, ct);      // companion.control
await c.SetSkinAsync(parceiroId, CompanionSkins.Default, ct);    // volta ao azul padrão
```

Para personalizar as cores com um **resource pack**, troque as texturas (64x64, o mesmo layout de UV de
`companion.png`): `assets/modbridge/textures/entity/companion_<cor>.png` (uma por cor: `companion_vermelho.png`,
`companion_verde.png`...) e `assets/modbridge/textures/entity/companion.png` (a do parceiro sem cor escolhida). A
viseira acesa e a antena são camadas à parte (`companion_face_*.png`, `companion_antenna_on.png`). As texturas do mod
são geradas por `blockbench/tools/gen_texture.py` (a paleta de cada cor fica em `SKINS`).

**Cura com minérios.** Dar a ele (agachado + clique, ou jogando perto) um minério cru ou lingote quando está ferido
cura na hora (`companion.healed`, `source = "given"`): carvão 10%, cobre 15%, redstone e lápis 20%, ferro 30%, ouro
50%, esmeralda 75%, diamante 100%, netherita 100% + Resistência por 30 s (blocos não contam). Com vida cheia, guarda
na mochila; com vida < 40% fora de combate, come sozinho da mochila o menor item que resolva (`source = "backpack"`).

**Desligar em vez de morrer.** Com a vida em 0 ele **desliga** (`companion.shutdown`): fica sentado, cabeça caída,
viseira e antena apagadas, invulnerável e ignorado pelos monstros, com a mochila e o equipamento; qualquer ação →
`ModBridgeUnavailableException` ("desligado"), e a ação em andamento termina com `reason = "shutdown"`. Minérios dados
pelo jogador curam na hora; sozinho, recarrega 50% da vida em ~3 min de jogo. Em 50% **religa** (`companion.rebooted`:
tela de "inicializando", levanta e volta a seguir o dono). Cair no void ou `/kill` ainda removem de verdade. No estado
da entidade: `extra.powered` e `pose = "shutdown"`.

### Piloto automático do jogador (protocolo 1.7)

O **próprio jogador** age sozinho, como um jogador de verdade (exemplo `05-PlayerIA`, [proposta](../../propostas/PLAYER-IA.md);
contrato em [CONTRACTS §20](../../CONTRACTS.md#20-piloto-automático-do-protagonista-protocolo-17)). O mod divide o
trabalho em dois lados, e o bridge roteia pela ação:

- **Servidor** (`player.tasks`) calcula e mexe no inventário: `PathAsync` (caminho **a pé** até um alvo com um "mob
  sonda" do tamanho do jogador — água cara, lava/fogo/dano proibidos; desde a 1.8 sem `allowBuild`/`allowDig`),
  `CraftAsync` (no inventário do jogador; 3x3 exige mesa a até 4 blocos) e `SmeltAsync` (fornalha perto: põe, espera,
  tira; combustível da mochila; a resposta vem quando termina). O `ScanAsync` foi aposentado no 1.8: procurar, e caminho
  que cava ou constrói, são do host (`VoxelScanner`, `VoxelPathfinder` e `VoxelWorker` com `VoxelBodies.Player`).
- **Cliente** (`player.autopilot`) dirige o personagem com teclas e mira: `WalkAsync` (anda pelos pontos, pula e nada),
  `MineBlockAsync` (mira e segura o ataque; escolhe a ferramenta da barra), `PlaceAsync` (torre, ponte, tocha),
  `EatAsync` e `CollectAsync` (anda por cima dos itens do chão). As longas respondem na hora e terminam em
  `player.task_finished` (andamento em `player.task_progress`).
- `StopTasksAsync` vai aos **dois** lados: solta as teclas e larga as tarefas.
- **Consciência**: `mine_block` (recusa com `reason = "protected"`) e o `break_block` do parceiro usam o mesmo
  `canBreak` — não mexem em blocos de jogadores, de construção, colados em construção nem em zonas
  protegidas.

```csharp
var player = ctx.Session.Player;
var path = (await player.PathAsync(alvo, arriveDistance: 2, ct: ct)).ToPathResult();     // servidor
if (path.Reachable)
    await player.WalkAsync(path.Points, sprint: true, ct: ct);                          // cliente: fim em player.task_finished
await player.MineBlockAsync(minerio, ct: ct);                                             // escolhe a picareta da barra
var craft = (await player.CraftAsync("minecraft:stone_pickaxe", ct: ct)).ToCraftResult(); // success, crafted, missing
var ferro = await VoxelJobs.Start(ctx.Session, "", "gather", (w, k) => w.GatherAsync("ferro", 3, null, k), ct); // host, corpo do jogador
```

## Aprendizado (reflexos)

O **reflexo** é o componente de aprendizado do ModBridge (`[Reflex]`, pasta `Reflexos/` do projeto): a cada ~150 ms,
com ou sem IA, ele olha a situação, escolhe uma ação por **pesos que aprende** com o que acontece depois (impactos com
crédito causal) e, com a IA ligada, o motor-llm escolhe a tática quando a situação muda de verdade (nível 2) — a
proposta completa está em [APRENDIZADO-3-NIVEIS.md](../../propostas/APRENDIZADO-3-NIVEIS.md). Para o parceiro do
Minecraft há um **pacote pronto** (`CompanionLearning`, em
`host/src/ModBridge.Scripting/Learning/Companion/`; o que é do Minecraft, no
`conhecimento.json` do conector):

| Peça | O que é |
| --- | --- |
| `MobKinds` (SDK) | Categoria por tipo: `hostil` (zumbi, esqueleto, creeper, bruxa, slime, phantom, afogado, husk, stray, bogged, parched, frostbite, saqueadores, vindicador, evocador, devastador, vex, blaze, ghast, cubo de magma, hoglin, zoglin, piglin bruto, esqueleto wither, guardião, shulker, warden, breeze, creaking...), `provocavel` (enderman, piglin-zumbi, piglin, lobo, abelha, golem de ferro, lhama, urso polar, panda, golfinho, cabra, náutilo; a aranha de dia), `passivo`, `jogador`, `parceiro`. `MobKinds.Category("minecraft:enderman")` → `"provocavel"` |
| `CompanionLearning.CombatPerception` | O que o parceiro percebe (`CompanionSense`), lido pelas APIs do SDK com cache (listas 120 ms, inventário 1 s, hora 5 s): a ameaça mais urgente (quem bateu, creeper chiando, a mais perto) com tipo, categoria, distância, frente/atrás, quantas, em quem mira (estado + `entity.target_changed`), creeper chiando, provocável irritado; minha vida e se levei golpe; o dono (distância, vida, atacado há pouco); na água / água / queda / lava perto; noite; mão (espada/machado/arco/nada/outro), escudo, arco + flechas |
| `CompanionLearning.CompanionCombatActions` | `atacar`, `fugir`, `recuar`, `pular` (esquiva de lado), `ir_para_agua`, `bloquear`, `arco` — com condição, intervalo, duração, alvo e executor pelo `CompanionApi` (`attack`, `move_to`, `look_at`, `stop`, `equip`); `nada` vem do núcleo |
| `CompanionLearning.CompanionImpacts` | A tabela abaixo (editável no Studio, painel **Aprendizado**) |
| `CompanionLearning.UseDefaults(r)` | Bom senso inicial (creeper → recuar; provocável → não atacar; warden → fugir; vida < 30% → fugir...) e travas (nunca atacar o dono, um jogador ou outro parceiro; emergência: vida < 15% com ameaça perto → fugir) |
| `CompanionReflex` | Classe base com tudo isso já declarado: o projeto só ajusta (`Adjust`) |

**Características** (o nome é o que aparece no Studio e no bom senso `"caracteristica=valor"`): `ameaca_tipo`
(`creeper`, `zombie`, `enderman`...), `ameaca_categoria`, `ameaca_distancia` (`0-2`, `2-4`, `4-8`, `8-16`, `16+`),
`ameaca_direcao` (`frente`/`atras`), `ameacas` (`1`, `2`, `3+`), `ameaca_mira` (`mim`, `dono`, `outro`, `ninguem`),
`creeper_chiando`, `provocavel_irritado`, `minha_vida` (`0-30`, `30-60`, `60-100`), `fui_atacado`, `dono_distancia`
(`0-4` ... `24+`), `dono_vida`, `dono_atacado`, `na_agua`, `agua_perto`, `queda_perto`, `lava_perto`, `noite`, `mao`,
`escudo`, `arco_flechas` (sim/não = `sim`/`nao`) e a combinação `ameaca_tipo×ameaca_distancia`. Chave da situação
(quando muda, o nível 2 pode ser chamado): tipo, categoria e distância da ameaça, creeper chiando, dono atacado e minha
vida. Perigo crítico (sem exploração): minha vida ou a do dono < 30%.

| Impacto (id) | Evento | Valor |
| --- | --- | --- |
| `eu_ferido` | `entity.damaged`, vítima = eu | −1 por coração (`PerAmount(−0,5)`: 1 coração = 2 pontos) |
| `dono_ferido` | `entity.damaged`, vítima = o dono | −2 por coração |
| `dano_em_hostil` | `entity.damaged`, atacante = eu, vítima hostil | +0,5 por coração |
| `matei_hostil` | `entity.died`, matador = eu, morto hostil | +3 |
| `bati_em_provocavel` | `entity.damaged`, atacante = eu, vítima provocável | −1 |
| `provocavel_mira_em_mim` / `provocavel_mira_no_dono` | `entity.target_changed` de um provocável para mim / o dono | −1 |
| `desliguei` | `companion.shutdown` | −10 |
| `dono_morreu` | `entity.died`, morto = o dono | −15 |
| `dono_vida_baixa` | contínuo: dono com vida < 30% | −0,1/s |
| `longe_do_dono` | contínuo: dono a mais de 24 blocos | −0,05/s |
| `queda` / `lava` | `entity.damaged` em mim com `cause` `minecraft:fall` / `minecraft:lava` | −2 / −5 |

O mod ajuda com extras no estado: `extra.swelling` (creeper chiando: `getSwellDir() > 0` ou aceso), `extra.angry`
(neutro bravo, enderman "assustador" ou mob com alvo) e, só no companheiro, `in_lava`, `water_near` + `water_pos`,
`lava_near` e `drop_near` (varredura pequena de blocos). Os eventos trazem o tipo da outra entidade (`type`,
`attacker_type`, `killer_type`, `target_type`) para os filtros por categoria.

**Limites de hoje.** O protocolo não tem "erguer o escudo" nem "pular" para o companheiro: `bloquear` = equipar o
escudo na mão secundária, parar e virar para a ameaça; `pular` = esquiva de lado (`move_to` curto). O ataque do
companheiro é corpo a corpo: `arco` só entra na lista quando o jogo declara o parâmetro `ranged = true` em
`companion.control` (com o arco na mão, o `attack` atira).

```csharp
// Reflexos/PartnerReflex.cs — o reflexo de combate do parceiro, com o pacote pronto
using ModBridge.Scripting;

[Reflex("parceiro-combate")]
public sealed class PartnerReflex : CompanionReflex
{
    // Quem é o parceiro (nulo = não age); sem isto, o companheiro do jogador local.
    protected override Func<ScriptContext, string?>? CompanionSelector => _ => Partner.CompanionId;

    protected override void Adjust(ReflexBuilder<CompanionSense> r, ScriptContext ctx)
    {
        r.Enabled(ctx.Options.Get("reflexos", true));
        r.Training(ctx.Options.Get("treinoReflexos", false));
        r.Prior("ameaca_tipo=spider", "atacar", 1.5);                     // bom senso próprio por cima do padrão
        r.Impact("dono_ferido").On(EventTypes.EntityDamaged).Victim(Who.Owner).PerAmount(-1.5); // troca um impacto
        r.Choose(c => c.Motor(sessionOfBrain: "parceiro")                 // nível 2 (só com IA)
                       .Role("Você é o parceiro robô do jogador no Minecraft; escolha a melhor reação."));
    }
}
```

Os nativos **Parceiro** e **Parceiro (IA)** já trazem esse reflexo (`host/nativos/*/Reflexos/PartnerReflex.cs`),
ligado pela opção `reflexos` e com modo treino pela `treinoReflexos`.

## Exemplos

Além dos exemplos genéricos de [`host/examples/geral/`](../../../host/examples/geral) (rodam aqui sem mudança), há
seis projetos feitos para o Minecraft em [`host/examples/minecraft/`](../../../host/examples/minecraft) — 3 simples +
3 complexos; o 06 vem em duas versões, sem IA e com IA (esta só abre na galeria com a IA local ativa). Cada um
tem um `LEIAME.md` com o que mostra, as capacidades, como rodar em **singleplayer** e num **servidor** e a linha
`Compatível com outros jogos`. Todos conferem as capacidades e degradam com um aviso (por exemplo, num servidor
remoto sem o grupo `world`), e também rodam contra o `mock` sem erros.

| Exemplo | Tipo | O que faz | Capacidades principais |
| --- | --- | --- | --- |
| [`01-Movimentacao`](../../../host/examples/minecraft/01-Movimentacao/LEIAME.md) | simples | O protagonista percorre uma rota relativa ao início (olhar + andar, trechos corridos), destrava com pulo ou passo de lado, volta ao ponto de partida e manda o resumo no chat | `player.query`, `player.movement`, `player.look` (+ `player.jump`, `player.chat`) |
| [`02-NpcGuarda`](../../../host/examples/minecraft/02-NpcGuarda/LEIAME.md) | simples | Cria um `minecraft:villager` "Guarda" perto do jogador; ronda, nota o jogador (visão ou distância), olha e cumprimenta com tempo de espera; é removido ao parar | `world.spawn`, `npc.query`, `npc.move_to` (+ `perception.vision`, `npc.look_at`, `npc.say`, `npc.animation`) |
| [`03-PensarEReagir`](../../../host/examples/minecraft/03-PensarEReagir/LEIAME.md) | simples | Máquina de estados calmo → alerta → fugindo → lutando, movida por mobs hostis, dano e sons; foge com vida baixa, luta encurralado e registra cada "pensamento" | `player.query`, `npc.query`, `events.entity`, `perception.*`, `player.*` |
| [`04-SegundoPlayer`](../../../host/examples/minecraft/04-SegundoPlayer/LEIAME.md) | complexo | Companheiro "player 2": segue, coleta e entrega itens, defende o dono dos hostis que percebe, recua com vida baixa, fica ocioso com animações e falas; modos por clique; reencontra o companheiro ao reconectar | `companion.*`, `player.query` (+ `npc.query`, `perception.vision`, `events.*`) |
| [`05-AcaoReacao`](../../../host/examples/minecraft/05-AcaoReacao/LEIAME.md) | complexo | Reflexos integrados: autodefesa com recarga, esquiva ao levar dano, reforço do companheiro, rotina noturna (`!amanhecer` com `world.time`), modo construtor pelo chat (`!construir`), comer com vida baixa | `player.*`, `npc.query`, `events.entity`, `world.query` (+ `world.time`, `companion.control`) |
| [`06-MemoriaDoParceiro`](../../../host/examples/minecraft/06-MemoriaDoParceiro/LEIAME.md) | complexo (sem IA) | O "player 2" com **memória persistente**: lembra o dono em qualquer mundo (memória global), os lugares marcados pelo chat em cada mundo (`!marcar casa`, `!ir casa`), entregas, ameaças, vitórias e quedas com o dia do jogo e o que sente por cada jogador (presentes e pancadas); cumprimenta pelo nome ao voltar e conta o que lembra (`!lembra`); JSON ou SQLite em `.state/`. Protocolo 1.4: minera, pega, entrega e equipa pelo chat (`!minerar <alvo> [quantidade]`, `!pegar [item]`, `!me-da <item> [quantidade]`, `!inventario`, `!equipar [item]`), agradece e lembra quem deu cada item e só defende o dono se tiver arma | `companion.*`, `player.query` (+ `world.query`, `npc.query`, `events.*`) |
| [`06-MemoriaDoParceiroIA`](../../../host/examples/minecraft/06-MemoriaDoParceiroIA/LEIAME.md) | complexo (com IA) | O mesmo parceiro com um cérebro de IA que conversa no chat lembrando do que já aconteceu (`WithMemory`), anota combinados e muda a opinião pelas ferramentas de memória; episódios antigos viram resumo. Protocolo 1.4: atende pedidos como "minera 5 de ferro", "me dá 1 pão" e "usa a espada" com as ferramentas `minerar`, `equipar`, `inventario_parceiro` e `entregar_item` | as do 06 + a IA local (motor-llm) |

No **multiplayer** (servidor com o ModBridge, pelo relé): andar, olhar, pular, golpear, usar item, chat, ler o
inventário e trocar o item da mão são sempre permitidos (grupo `self`; são do lado cliente); companheiro e NPCs próprios dependem dos grupos `companion` e `npc.own`
(padrão da política `owner`); o parceiro minerar exige `companion.mine` (também padrão da `owner`); hora e clima exigem `world`. Sem o grupo, a chamada falha com
`CapabilityMissingException` ("sem permissão"); limite atingido, `ModBridgeUnavailableException` — os exemplos
tratam os dois com um aviso. Para rodar:

```powershell
dotnet run --project host/src/ModBridge.Host -- --project host/examples/minecraft/04-SegundoPlayer
```

## Limitações conhecidas

- **O Minecraft Java não lê controles** sem mod: o controle virtual (ViGEmBus) funciona, mas o jogo
  o ignora. Ele foi verificado pelo XInput do Windows (`joy.cpl`) e serve aos outros jogos.
- **`Chat` com `/comando` roda com as permissões do jogador**: num mundo sem cheats, comandos de
  operador (`/summon`, `/time`, `/fill`) são recusados.
- **Servidor dedicado sem jogadores** não faz tick das entidades (ver acima).
- **Multiplayer em JVMs separadas** gera uma sessão por processo; não há fusão entre máquinas.
- O lado cliente não acompanha entidades: todo o estado vem do lado servidor. Num servidor sem o
  mod, não há NPCs, mundo nem eventos.
- Rastreamento limitado a 64 m de algum jogador (ajustável com `-Dmodbridge.trackRadius`), mais
  todos os companheiros.

## Solução de problemas (Minecraft)

Problemas gerais (bridge inalcançável, `UNIMPLEMENTED` × `UNAVAILABLE`, foco, firewall):
[COMO-RODAR.md §16](../../COMO-RODAR.md#16-solução-de-problemas).

| Sintoma | Causa provável | O que fazer |
| --- | --- | --- |
| `gradlew` falha com erro de versão do Java | Gradle rodando com JDK diferente do 25 | Aponte `JAVA_HOME` para um JDK 25 e abra um terminal novo |
| A sessão `minecraft-1` não aparece | Ainda no menu principal, bridge fechado ou em outra porta | Entre num mundo; procure `[ModBridge]` em `run/logs/latest.log`; confira `--gamelink` × `MODBRIDGE_GAMELINK` |
| `modbridge status` mostra só `SIDE_SERVER` | Servidor dedicado, ou o cliente ainda não entrou no mundo | Esperado no servidor dedicado; no cliente, entre no mundo |
| Comandos do protagonista dão `UNAVAILABLE` | Lado cliente desconectado (fora de um mundo, ou servidor dedicado) | Entre no mundo com o cliente que tem o mod |
| Comandos expiram (`DEADLINE_EXCEEDED`) | Jogo pausado (Esc ou perda de foco) | F3 + P para não pausar ao perder o foco; feche o menu |
| `FAILED_PRECONDITION` no host | Duas sessões: bridge com `--mock`, ou cliente e servidor em JVMs separadas | Bridge sem `--mock`, ou `--session minecraft-1` |
| NPC não anda no servidor dedicado | Nenhum jogador por perto | Entre no servidor e fique perto do NPC |
| `/summon`, `/time`... via `Chat` recusados | Mundo sem cheats | Crie o mundo com "Permitir comandos" ou abra para LAN com comandos |
| `/modbridge status` não existe | Fabric API ausente | Normal: o comando só existe com o Fabric API (`-PwithFabricApi`) |
| Amigo na LAN/servidor não vê o parceiro | O handshake do relé não terminou para ele: sem o mod, outra versão do mod, ou o relé não respondeu | Desde a 0.3.4 o próprio jogo avisa no chat: o convidado vê "[ModBridge] Este servidor não respondeu ao ModBridge…" (ou "recusou…"), e o dono do mundo LAN vê "[ModBridge] Fulano entrou sem o ModBridge…" depois de 20 s. Confira o `modbridge-<versão>.jar` na pasta `mods` dos dois (mesma versão) e as linhas `relé` do `logs/latest.log` dos dois. Se aparecer "outro id numérico", os dois têm conjuntos de mods diferentes |
| O jogo não carrega o mod ("incompatível") | Versão errada do Minecraft, do Loader ou do Java | Minecraft 26.4.x, Fabric Loader ≥ 0.20.1, Java ≥ 25 |
| Controle virtual não faz nada | O Minecraft Java não lê controle | Use `Player.*` ou teclado/mouse virtuais |
| O parceiro não minera (`reason = "missing_tool"`) | Falta a ferramenta do nível certo (como para o jogador) | Dê a ele a ferramenta do `needed` (ex.: `stone_pickaxe` para minério de ferro): agachado + clique direito com ela na mão, ou jogue-a perto dele |
| O parceiro não acha o que pedi (`not_found`/`not_enough`) | Nada do alvo à vista e a escavação de busca (túnel/escada) não encontrou dentro do limite | Peça outro formato (`GatherOptions.Pattern`, ou "cava um túnel"), chegue perto de uma encosta/caverna, ou mude o vocabulário do host (`Vocabulary.Define`) |
| `BreakBlockAsync` (ou as ferramentas `minerar`/`obter`) dá `CapabilityMissingException` num servidor | Sem o grupo `companion.mine` (`deny` para você ou `"companionMine": false`) ou servidor com mod anterior à 0.3.8 | Peça ao admin para liberar (tirar o `deny`, ou pôr você em `grant`); o servidor precisa do mod 0.3.8 ou mais novo |
| "ação aposentada no protocolo 1.8" (`UNIMPLEMENTED`) | Script antigo chamando `mine`/`explore`/`obtain`/`staircase`/`scan` | Use `ModBridge.Voxels` (`VoxelWorker`/`VoxelJobs`) — [SCRIPTS.md §4](../../SCRIPTS.md#mundo-de-blocos-o-host-decide-protocolo-18) |
