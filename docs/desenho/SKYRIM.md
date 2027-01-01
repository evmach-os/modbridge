# Skyrim: como foi desenhado (v0.4)

> Proposta revisada em 2026-12-20 a partir do `PLANO-Skyrim.md` original. O Skyrim passa a ser o **próximo jogo**, antes
> de BG3, Witcher 3 e Cyberpunk: é mais antigo, tem um ecossistema de mods maduro e um loader estável (SKSE64), e
> obriga o ModBridge a provar tudo o que os outros RPGs vão pedir (DLL nativa + script do jogo, conteúdo próprio em
> plugin, companheira humana, diálogo, missões). **Não é só uma prova:** a meta é ficar pelo menos tão completo
> quanto o Minecraft (§5).

## 0. O que mudou em relação ao plano original

O desenho geral do plano original fica (SKSE como único loader, Papyrus só para ordens, estado contínuo no nativo,
companheira que continua seguidora vanilla sem o ModBridge, regra de liberação de controle, cérebro genérico, spike de
avatar, roteiros no jogo real). As mudanças:

| # | Plano original | Agora | Por quê |
| --- | --- | --- | --- |
| 1 | Skyrim **1.6.1170** + SKSE **2.2.6** | A versão **atual da Steam** no início da implementação. Hoje, pelo site do SKSE: jogo **1.7.104** + SKSE **2.3.1**. Conferida no R1 | A Bethesda lançou uma atualização em agosto de 2026 (a primeira em 2,5 anos). O SKSE só suporta a versão atual da Steam, e a Steam atualiza sozinha |
| 2 | Tabela fixa de offsets por versão | **Assinaturas** (o pattern scan do `mb-loader`, já implementado e testado) + cache gerado por versão (`games/skyrim/offsets/<versão>.toml`) | Atualização pequena do jogo muda endereços, raramente as sequências de bytes. Versão desconhecida → desliga com aviso claro |
| 3 | Contrato novo `companion.*` (`CompanionSpec`, `CompanionOrder`, `CompanionState`) | **Estender o contrato que já existe** (protocolo 1.9, aditivo — §6) | O protocolo já tem `SpawnCompanion`, `ControlCompanion` (follow, move_to, attack, say, stop...), `ListCompanions`, `companion.*` e as ferramentas da IA (`seguir`, `andar_ate`, `atacar`...). Um contrato paralelo duplicaria tudo |
| 4 | Escopo: companheira + cérebro + avatar | **Paridade com o Minecraft**: protagonista, mundo, NPCs, percepção, eventos, companheira, IA, Player IA, exemplos, nativos e Studio (§5) | Pedido do usuário |
| 5 | Duas DLLs (`ModBridgeSkse.dll` + `mb_shim.dll`) | **Uma DLL**: o `mb-shim` (Rust) entra como biblioteca estática na DLL do plugin | O SKSE tenta carregar toda DLL de `Data/SKSE/Plugins` e registra erro para a que não é plugin. Uma DLL também simplifica a instalação |
| 6 | `ModBridge.esp` com "fonte do Creation Kit" | `.esp` **gerado por código** a partir de uma descrição em texto (ferramenta própria `mb-esp`), com a flag ESL | O `.esp` é binário: sem diff nem revisão. Gerar por código segue a decisão do companheiro do Minecraft (modelo escrito em código). O Creation Kit fica só para compilar o Papyrus e inspecionar |
| 7 | Aparência inicial não definida | NPC com **template de um NPC vanilla** ("usar traços") | Um NPC novo precisa de FaceGen exportado pelo Creation Kit (senão aparece o "rosto escuro"). Com template, a cabeça vem dos arquivos vanilla. O avatar próprio vem depois (§10) |
| 8 | "Item de menu Desligar ModBridge" | **Poder menor "ModBridge"** + caixa de mensagem vanilla | O Skyrim vanilla não tem menu de mods. O MCM é do SkyUI, que é de terceiros |
| 9 | Fala como legenda (sem detalhe) | **Legenda do HUD vanilla** pela interface Scaleform do SKSE. Se não der, notificação | `Debug.Notification` mostra o texto no canto, sem cara de fala |
| 10 | Memória "por save" | Memória **por personagem**: um GUID gravado no co-save do SKSE (interface de serialização) vira o "mundo" do sistema de memória que já existe | Recarregar um save antigo não apaga o que ela lembra (R5 pede isso). O save do jogo não guarda nada nosso |
| 11 | README e lint ganham `skyrim`, `peak`, `avowed` | Só `skyrim` agora | PEAK e Avowed entram quando forem planejados |
| 12 | — | **Regra dos dois jogos**: tudo o que entra no contrato precisa fazer sentido também no Minecraft. O Minecraft implementa `wait`, `interact` e `appearance` (cores) nesta entrega | Sem isso o protocolo se molda ao Skyrim, que é o risco nº 1 do ROADMAP |
| 13 | Fases do ROADMAP: BG3 (8), Witcher 3 (9), Cyberpunk (10) | **Fase 8 = Skyrim**. BG3, Witcher 3 e Cyberpunk passam a 9, 10 e 11. O `mb-shim` é o "cliente Game Link em Rust reaproveitável" que a fase 8 já previa | O `mb-shim` serve depois aos três |

## 1. Objetivo

O ModBridge controla o Skyrim Special Edition da Steam no mesmo nível do Minecraft. Ou seja, o mesmo script C# roda sem
mudança, contanto que o adaptador declare as capacidades que ele usa, e uma companheira própria pode agir sozinha com a
IA local. Ela continua funcionando como seguidora vanilla quando o ModBridge está desligado.

O que esta entrega prova pela primeira vez:

| Item | Serve depois para |
| --- | --- |
| Shim "DLL nativa + script do jogo" com um loader de terceiros aceito | BG3 (Osiris), Witcher 3 (WitcherScript) |
| `mb-shim`: cliente Game Link em Rust com API C | Todos os jogos que não são Java |
| Conteúdo próprio em plugin do jogo, gerado por código | Templates do Larian Toolkit, REDkit |
| Companheira humana com diálogo, cenas e liberação de controle | Os três RPGs |
| Eventos genéricos de diálogo, missão e local | Memória e cérebro em qualquer RPG |
| Avatar `baked` em esqueleto humanoide realista (`mb-avatar`) | Witcher 3, Cyberpunk |

## 2. Escopo

**Dentro**

- Skyrim Special Edition **da Steam** (com ou sem o conteúdo Anniversary: o executável é o mesmo), na versão atual da
  Steam, e o SKSE64 correspondente.
- Singleplayer.
- Paridade com o Minecraft (§5), uma companheira própria e avatar `baked` (§10).

**Fora**

- GOG (o build do SKSE para GOG fica atrás do da Steam), Epic e Game Store/Game Pass (o SKSE não suporta), Skyrim VR e
  o Skyrim "Legendary" de 32 bits.
- Voz sintetizada (fica para uma entrega de TTS local). Aqui a fala é legenda.
- Assumir seguidores vanilla (`possess`) e avatar carregado em tempo de jogo (`avatar.runtime`): o contrato prevê, mas
  não são implementados aqui.
- Compatibilidade com frameworks de seguidores de terceiros (o guia recomenda testar sem eles).
- Multiplayer (o Skyrim não tem).

## 3. Regra do projeto (atualização)

A regra "só mods próprios" ganha um segundo tipo de exceção, além do ViGEmBus:

> **Um loader de terceiros por jogo é aceito** quando é instalável num passo e não puxa outras dependências.
> Nenhuma biblioteca de modding de terceiros entra no shim. Loader aceito nesta entrega: **SKSE64**.

| Decisão | Escolha |
| --- | --- |
| SDK do shim | Só as interfaces do SKSE64 (mensagens, tarefas, Papyrus, serialização, Scaleform). Sem CommonLibSSE-NG e sem Address Library |
| Endereços do jogo | Assinaturas próprias (pattern scan do `mb-loader`) + cache por versão no repositório |
| Mods que não usamos | SkyUI/MCM, PapyrusUtil, ConsoleUtil, MfgFix, frameworks de seguidor, XPMSSE |
| Ferramentas de autoria (só na máquina de quem desenvolve ou gera o avatar) | Creation Kit (oficial da Bethesda, já permitido pela regra: traz o compilador Papyrus), Blender + exportador NIF, NifSkope |
| Esqueleto | Vanilla |
| Arquivos da Bethesda | Nunca redistribuídos. O `mb-avatar` lê os meshes vanilla da instalação do próprio usuário |

O README, o `games/README.md`, a §11 do CONTRACTS e o lint de TODO do CI ganham o jogo `skyrim`.

## 4. Arquitetura

```
 Studio / Host ──(Control API)──► bridge ──(Game Link TCP 47800)──► ModBridge.dll (plugin SKSE, uma DLL só)
                                    │                                 ├─ mb-shim (Rust, estático): rede, sessão, fila, eventos
                                    │                                 ├─ cola C++: interfaces do SKSE, assinaturas, leitura do mundo
                                    │                                 └─ aplica comandos na thread principal (tarefas do SKSE)
                                    │                                        │
                                    │                                        ▼
                                    │                          Papyrus (MB_*.pex) + ModBridge.esp (ESL)
                                    │                          (quest de controle, aliases, pacotes de IA, poder menor)
                                    └── mb-media (input, print, áudio) ◄── janela do jogo
```

| Peça | Onde | Faz |
| --- | --- | --- |
| `mb-shim` (crate nova) | `bridge/crates/mb-shim` | Cliente Game Link (mesmo framing do `mb-gamelink`, `Hello`, reconexão 0,5 s → 5 s), fila de comandos que nunca bloqueia a thread do jogo, eventos e snapshots, log e `modbridge.toml`. Expõe uma API C (`mb_shim.h`). Compila como `staticlib` |
| Plugin SKSE | `games/skyrim/plugin` | `ModBridge.dll`: cola C++20 (MSVC) com os headers do SKSE. O código-fonte do SKSE é baixado no build com hash, como o Monaco. Faz a leitura nativa do estado, aplica comandos, registra funções nativas para o Papyrus e assina os eventos do jogo. A ferramenta de build (cargo + `cc`, ou CMake + `staticlib`) sai do spike do M2; a preferência é cargo |
| Papyrus | `games/skyrim/papyrus` | `.psc` + `.pex` versionados, compilados pelo `PapyrusCompiler` do Creation Kit. O CI confere o manifesto de hash, porque não tem o CK. Só ordens: aliases, pacotes, diálogo, facções. Sem `OnUpdate` em laço |
| `ModBridge.esp` | `games/skyrim/esp` | Descrição em texto (NPC, quest de controle com aliases, pacotes, globais, poder, mensagem, armaduras de avatar) → `.esp` gerado pelo `tools/mb-esp` (C#), com a flag ESL (não ocupa vaga na ordem de carga) |
| Adaptador | `bridge/adapters/skyrim` | Declara as capacidades, traduz o `extra` do Skyrim, id de jogo `skyrim` |
| Instalador | `host/src/ModBridge.Installers` | Acha o jogo (Steam, appid 489830) e lê a versão do executável. Detecta o SKSE e, se faltar ou for de outra versão, **pergunta e instala com o aceite do usuário**, como no ViGEmBus: baixa o arquivo oficial da versão certa, confere o hash e copia para a pasta do jogo. Depois copia os arquivos do ModBridge, ativa no `Plugins.txt`, oferece `bAlwaysActive=1` e o botão "Abrir com SKSE"; também desinstala |
| `mb-avatar` | `tools/mb-avatar` | Python + Blender sem interface: glTF/VRM → esqueleto vanilla → `.nif` (§10) |

As regras de thread são as do Minecraft: a rede roda em thread própria dentro do `mb-shim`, e tudo o que toca o mundo é
aplicado na thread principal do jogo, uma vez por frame, a partir da fila.

**Versão do jogo.** O plugin declara a versão exata do runtime para a qual foi compilado. Numa versão diferente, o SKSE
não carrega o plugin, e o Studio mostra "Skyrim X ainda não suportado (ModBridge suporta Y)". Para o cache de
assinaturas, uma ferramenta local (`mb-sigcheck`) verifica todas as assinaturas contra o `SkyrimSE.exe` instalado e
gera o `offsets/<versão>.toml`. Depois de uma atualização da Steam, o caminho é: novo SKSE → `mb-sigcheck` → rebuild.

## 5. Paridade com o Minecraft

Cada capacidade do Minecraft, como ela vira no Skyrim e o marco em que entra (§11). "N/A" = não é declarada, porque o
jogo não tem o conceito.

Convenções do Skyrim no contrato: o eixo para cima é **z** (`params["up_axis"] = "z"`, já previsto na §12 do CONTRACTS).
A distância é convertida para metros (70 unidades ≈ 1 m) e o ângulo para graus. A entidade é identificada pelo RefID em
hex (`"0x00012345"`) e a forma base por `"Plugin.esm|0xLLLLLL"`.

| Capacidade | No Skyrim | Marco |
| --- | --- | --- |
| `player.query` | Nativo: posição, rotação, vida, célula/espaço de mundo; magia e vigor em `parameters` | M2 |
| `player.movement`, `player.jump`, `player.attack`, `player.use_item` | Nativo: entrada injetada nos controles do jogador a cada frame (golpe, golpe forte, bloquear, mão esquerda/feitiço) | M2 |
| `player.look` (mira suave 1.3) | Nativo: rotação por frame, mesma curva do Minecraft (100–250 ms) | M2 |
| `player.teleport` | Nativo (mover a referência) | M2 |
| `player.chat` | O Skyrim não tem chat: a mensagem vira notificação no HUD e `/...` executa um comando do console | M2 |
| `player.inventory`, `player.equip` | Inventário (nativo); equipar/desequipar; a "barra" é a lista de favoritos (1–8) e `SwapHands` troca as mãos | M2 |
| `player.autopilot` | O jogador passa a ser conduzido pela IA do jogo (`Game.SetPlayerAIDriven` + pacote no alias): `walk`, `mine_block` (veio de minério), `eat` (comida/poção), `collect` (itens, plantas). `place` é N/A | M6 |
| `player.tasks` | `path` (navmesh do jogo), `craft` (forja, bancada, alquimia, encantamento, cozinha, pelas receitas do jogo), `smelt` (fundição), `scan` (veios, plantas, baús, inimigos por perto) | M6 |
| `world.query`, `world.time`, `world.weather` | Hora (`GameHour`), clima, local/célula | M2 |
| `world.block` | N/A (não há blocos) | — |
| `world.spawn`, `world.despawn` | Colocar uma forma base na posição; desabilitar + apagar | M3 |
| `npc.query`, `npc.goals` | Atores carregados; o pacote ou procedimento de IA atual vira `goal`; alvo de combate | M3 |
| `npc.move_to`, `npc.follow`, `npc.attack`, `npc.look_at`, `npc.animation`, `npc.say` | Um conjunto de aliases de controle (quest com N vagas + pacotes), olhar para (vanilla), eventos de animação e idles, legenda no HUD | M3 |
| `perception.vision` | Campo de visão + linha de visada (nativo), com o nível de detecção do jogo (furtividade) em `extra` | M3 |
| `perception.hearing` | Sons tocados (hook no gerenciador de áudio) com distância e atenuação | M3 |
| `entity.parameters` (1.2) | Atributos do ator (vida, magia, vigor, habilidades) para leitura; variáveis do grafo de animação para leitura e escrita | M3 |
| `events.entity` | `spawned`/`removed` (células carregando), `died`, `damaged` (golpe + diferença de vida), `target_changed` (combate), `goal_changed` (pacote) | M2–M3 |
| Eventos novos de diálogo, missão e local | `dialogue.line`, `quest.updated`, `location.changed` (§6) | M3 |
| `companion.spawn`, `companion.control` | Companheira do `ModBridge.esp`; `rename` (nome exibido), `expression` (expressão facial vanilla + fonemas ao falar) e as ações novas `wait`, `interact`, `use_ability`, `appearance` | M4 |
| `companion.inventory` | Inventário dela; dar item pelo menu de troca vanilla ou soltando perto (igual ao Minecraft) | M4 |
| `companion.mine` | Minerar veios de minério com picareta (a mineração do Skyrim) | M5 |
| `companion.craft` | Forja, fundição, alquimia, cozinha, pelas receitas do jogo | M5 |
| `companion.explore` | `explore`: locais conhecidos, entradas de masmorra e veios por perto. `obtain`: cadeia completa (minerar → fundir → forjar). `staircase` é N/A | M5 |
| `events.companion` | `interact`, `action_finished`, `item_received`, `task_progress`, `healed` + os novos `control_released`, `control_restored`, `downed`, `recovered`, `lost` | M4 |
| Multiplayer (1.1) | N/A | — |
| `input.*`, `media.*` | Genéricos: já funcionam sem shim (teste R0) | M0 |
| Studio | "Jogos e mods" (instalar, status, abrir com SKSE), exemplos `host/examples/skyrim/`, nativos, Player IA | M6 |
| IA (níveis 1–4, planos, memória, aprendizado) | Reaproveitada. Muda só o que é de cada jogo: habilidades, planos e ferramentas específicas (§9) | M5–M6 |

> **Nota (protocolo 1.8, [API-PRIMITIVAS.md](API-PRIMITIVAS.md))**: `companion.mine` e `companion.explore` foram
> aposentadas — o jogo só oferece primitivas e as decisões (procurar, o que minerar, a cadeia minerar → fundir →
> forjar) ficam no host. Para o Skyrim, revisar estas linhas antes do M5: o shim expõe ações simples (minerar **um**
> veio, ir a um ponto, usar uma estação) e o planejamento vai para o host.

"Desliga em vez de morrer" no Minecraft equivale, no Skyrim, à companheira **essencial**: ela entra em sangramento,
levanta depois e emite `companion.downed` / `companion.recovered`.

## 6. Contrato: protocolo 1.9 (aditivo)

> O 1.8 virou as primitivas de mundo (v0.3.8, [API-PRIMITIVAS.md](API-PRIMITIVAS.md)); o contrato do Skyrim é o **1.9**.

Escrito em `docs/CONTRACTS.md`, nos protos e no `ModBridge.Sdk`. Nada do Skyrim fora de `extra`.

**Ações novas do `ControlCompanion`**

| Ação | Mensagem | Capacidade | Minecraft | Skyrim |
| --- | --- | --- | --- | --- |
| `wait` | `CompanionWait { sandbox, radius_m }` | `companion.control` | Fica parado ou anda à toa num raio | Pacote de espera / sandbox |
| `interact` | `CompanionInteract { entity_id }` | `companion.interact` | Porta, alavanca, botão, baú | Porta, alavanca, baú, corpo |
| `use_ability` | `CompanionUseAbility { ability, target_id, position }` | `companion.abilities` (`params.list`) | Não declara nesta entrega | Feitiço, grito ou poção do conjunto dela |
| `appearance` | `CompanionAppearance { avatar }` | `companion.appearance` (`params.avatars`) | As cores do corpo (o `skin` de hoje continua) | Troca entre avatares `baked` |

**Ação nova do `Player.Task`:** `activate` (ativar um objeto: porta, alavanca, baú; no Minecraft, clique direito num
bloco), coberta por `player.autopilot`.

**Eventos novos**

| Evento | Dados | Capacidade |
| --- | --- | --- |
| `companion.control_released` / `companion.control_restored` | `cause`: `dialogue`, `scene`, `load`, `downed`, `game` | `events.companion` |
| `companion.downed` / `companion.recovered` | `cause`, `health`. O Minecraft emite estes e também `shutdown`/`rebooted`, por compatibilidade | `events.companion` |
| `companion.lost` | `distance_m`, `reason` (`far`, `other_cell`) | `events.companion` |
| `dialogue.line` | source = quem fala, target = quem ouve; `text`, `topic`, `choice` (true = escolha do jogador) | `events.dialogue` |
| `quest.updated` | `quest`, `stage`, `objective`, `state` (`started`, `objective`, `completed`, `failed`) | `events.quest` |
| `location.changed` | `location`, `kind` (`city`, `dungeon`, `wilderness`, ...), `discovered` | `events.location` |

No Minecraft, `dialogue.line` não é emitido (o chat já existe). `location.changed` pode vir depois (bioma ou dimensão).

**Regra de controle:** o jogo sempre pode retomar a companheira (cena, diálogo, missão, carregamento). Quando isso
acontece, o shim emite `companion.control_released` e só volta a aplicar ordens depois de `companion.control_restored`.
Ordens que chegam nesse meio-tempo respondem `UNAVAILABLE` com a causa.

**Sessão:** o jogo é `skyrim`. O id do mundo é o GUID do personagem, gravado no co-save do SKSE.

## 7. Shim no Skyrim

- **Ciclo de vida** pelas mensagens do SKSE: com os dados carregados, conecta e manda o `Hello`. Novo jogo e save
  carregado abrem o "mundo", e gravar o save grava o GUID no co-save.
- **Comandos** aplicados na thread principal (interface de tarefas do SKSE, ou hook no laço de atualização, a decidir
  no spike do M2). Respostas e eventos voltam pela fila do `mb-shim`.
- **Leitura nativa** (por assinatura): jogador, atores carregados, células, inventário, atributos, linha de visada, sons.
- **Papyrus** só para o que o motor faz melhor: aliases e pacotes (`MB_Follow`, `MB_Wait`, `MB_Travel`, `MB_Sandbox`),
  combate, diálogo e facções. O nativo chama o Papyrus por evento ou função, e o Papyrus devolve o resultado por uma
  função nativa `MB_Native.*`.
- **Eventos do jogo:** morte, golpe, combate, célula carregando, ativação, abrir/fechar menus (diálogo), estágio de
  missão, tópico de diálogo, mudança de local.
- **Scaleform:** legenda no HUD vanilla (a confirmar no spike do M2; se não der, notificação).
- **Guia:** sempre abrir pelo `skse64_loader.exe` (o botão do Studio faz isso). `bAlwaysActive=1` faz o jogo continuar
  rodando sem foco, o que é necessário quando o Studio está na frente.

## 8. Companheira

- NPC do `ModBridge.esp` com template de um NPC vanilla (traços, voz de seguidor). É **essencial**, está nas facções de
  seguidor vanilla e tem inventário inicial simples. O nome é configurável no nativo (nome exibido via SKSE) e fica
  lembrado.
- Recrutamento pelo diálogo vanilla de seguidor. Sem o ModBridge, ela é uma seguidora comum.
- Com o ModBridge, a quest de controle põe a companheira num alias com pacotes de prioridade maior. Ordens do contrato:

| Ordem | Implementação |
| --- | --- |
| `follow` | Pacote `MB_Follow` (faixa de distância configurável, como os 4–7 blocos do Minecraft) |
| `wait` | `MB_Wait` na posição atual, ou `MB_Sandbox` num raio |
| `move_to` | `MB_Travel` até um marcador movido pelo shim |
| `attack` | Combate contra o alvo |
| `use_ability` | Conjura um feitiço/grito do conjunto dela, ou bebe uma poção |
| `interact` | Ativa o objeto (porta, alavanca, baú, corpo) |
| `pick_up`, `give` | Pega a referência do chão / entrega (menu de troca ou soltando perto) |
| `stop` | Larga a ação atual e fica onde está (mesma semântica do Minecraft; voltar a seguir é um `follow`) |
| `look_at`, `play_animation`, `expression` | Olhar para (vanilla), idles e eventos de animação, expressão facial |

- Liberação de controle: diálogo, cenas, carregamento de célula, sangramento.
- **Desligar:** o poder menor "ModBridge" abre uma caixa (Ligar / Desligar / Dispensar a companheira). Desligar para
  as quests e os scripts e solta a companheira. O guia documenta a remoção, e o save continua carregando sem o mod
  (R11).

## 9. Cérebro e IA

- **Nada de cérebro novo.** O nativo *Parceiro com IA* (níveis 1–4, planos, memória, aprendizado) vira **multi-jogo**:
  o núcleo é comum, e as habilidades, os planos (`Planos/*.json`) e as ferramentas específicas ficam por jogo. O mesmo
  vale para o *Parceiro sem IA* e para o Player IA. No Skyrim, o nativo aparece como "Companheira com IA / sem IA".
- **Ferramentas:** reaproveita as que existem (`andar_ate`, `seguir`, `parar`, `falar`, `olhar_para`, `atacar`,
  `pegar_item`, `entregar_item`, `animacao`, as de memória e as de tarefa). Entram as genéricas `esperar`, `interagir`,
  `usar_habilidade` e `mudar_aparencia`, e as do Skyrim via capacidades/`extra`: `curar_jogador`, `acender_tocha`,
  `abrir_fechadura`, `saquear_corpo`, `minerar_veio`, `forjar`. Como hoje, cada ferramenta só aparece quando o
  adaptador declara a capacidade dela.
- **Contexto do jogo:** print, posição e local, vida/magia/vigor dos dois, inimigos próximos, ordem atual, missão
  ativa, últimas falas de diálogo, últimos eventos, memória.
- **Memória por personagem** (§0, item 10): lugares visitados, missões, escolhas de diálogo do jogador, preferências.
- **Ritmo:** o dos cérebros atuais (por evento e por tempo), combate sempre antes de comentário. "Pensar enquanto age"
  (o agente continua a ação atual enquanto os níveis 3 e 4 pensam, e troca sozinho se a decisão mudar) está sendo
  feito agora no motor de planos e vale para o Skyrim sem trabalho extra.

## 10. Avatar `baked` (frente paralela desde o início)

O pipeline é o do plano original: entrada glTF/GLB ou VRM com rig humanoide → ajuste ao esqueleto vanilla (escala,
T-pose, sem mudar a orientação dos ossos do jogo) → pesos transferidos do corpo vanilla (lido da instalação do usuário
por um leitor de BSA próprio) → `.nif` → registro no `ModBridge.esp`.

O spike da **primeira semana da implementação** decide **como a aparência substitui a vanilla**. Candidato principal: a "pele" do
NPC (o campo de armadura usada como corpo) apontando para uma armadura de corpo inteiro do avatar. Em jogo, a troca é
`ActorBase.SetSkin` + `QueueNiNodeUpdate` (funções do SKSE) e não precisa recarregar a célula, que é o critério do plano
original. A cabeça (cobrir pelos slots ou usar uma parte de cabeça própria) também se decide no spike. O usuário final
recebe só os arquivos gerados. Para os dois avatares de teste, de proporções diferentes, precisamos de modelos com
licença que permita o uso.

## 11. Marcos

Segue o fluxo de sempre: levantar e perguntar tudo antes, fechar o **contrato primeiro** (curto e sequencial, porque
todas as frentes dependem dele), implementar as frentes **em paralelo** e só então compilar e testar.

| Marco | Conteúdo | Pronto quando |
| --- | --- | --- |
| M0 — Preparação | Skyrim, Creation Kit e SKSE instalados; R0 (`mb-media` no Skyrim sem shim) | Input virtual e captura funcionam no jogo |
| M1 — Contrato 1.9 | Protos, SDK, mock com companheira simulada, Minecraft com `wait`/`interact`/`appearance`, docs | Testes de integração passam com o mock |
| M2 — Shim base | `mb-shim`, plugin, assinaturas + `mb-sigcheck`, protagonista, mundo, eventos básicos, instalador | R1 e R2: os scripts de `examples/geral` que só usam capacidades declaradas rodam sem mudança |
| M3 — Mundo vivo | NPCs, percepção, parâmetros, spawn, eventos de diálogo/missão/local, `ModBridge.esp` gerado, Papyrus base | R3 |
| M4 — Companheira | Ordens, regra de controle, desligar, eventos da companheira | R4 e R8 por script, sem IA |
| M5 — Cérebro e habilidades | Nativos multi-jogo, habilidades e planos do Skyrim (minerar, forjar, explorar), ferramentas | R5 |
| M6 — Player IA e Studio | Autopilot/tarefas do jogador, Player IA no Skyrim, `host/examples/skyrim/` (3 simples + 3 complexos + pares com IA), "Jogos e mods" | R6 |
| M7 — Avatar (paralelo desde o início) | Spike de aparência na primeira semana; `mb-avatar` v1; dois avatares de teste; registro no `ModBridge.esp` | R7 |
| M8 — Verificação | Todos os roteiros, `VERIFICACAO-v0.4.md`, guia `docs/jogos/skyrim`, README/ROADMAP, tag `v0.4.0` | §12 todo verde |

**Frentes paralelas** (depois do M1): A) `mb-shim` + plugin + assinaturas; B) Papyrus + `mb-esp`; C) adaptador +
instalador (com o SKSE) + Studio; D) nativos multi-jogo + habilidades/planos/ferramentas + exemplos; E) `mb-avatar`, que
começa junto com o M1 (spike na primeira semana, sem depender do contrato); F) docs.

## 12. Verificação (no jogo real)

| Roteiro | O que mostra |
| --- | --- |
| R0 — Sem shim | Teclado/mouse/controle virtuais e captura de tela e áudio no Skyrim |
| R1 — Instalação limpa | Versão atual da Steam + SKSE + "Instalar mod" do Studio; `modbridge status` mostra a sessão `skyrim` |
| R2 — Protagonista | Scripts gerais: ler estado, mover, mirar, atacar, inventário, eventos, print |
| R3 — Mundo vivo | NPCs, comandos de NPC, percepção, parâmetros, spawn, eventos de diálogo, missão e local |
| R4 — Ordens | Todas as ordens da companheira por script |
| R5 — Cérebro | Masmorra fixa (Embershard Mine, perto de Riverwood, que tem veios de minério): ela segue, defende, abre portas, minera, comenta o que vê e lembra depois de recarregar o save |
| R6 — Player IA | O jogador joga sozinho rumo a um objetivo do Skyrim (ex.: forjar uma espada de aço) |
| R7 — Avatar | Andar, correr, saltar, lutar, conjurar, sentar, montar, conversar, sem pose quebrada, e trocar de avatar em jogo |
| R8 — Controle | Diálogo e cena no meio de uma ordem: controle liberado e retomado |
| R9 — Sem ModBridge | Jogo aberto sem o bridge: seguidora normal, sem erros |
| R10 — Versão desconhecida | Executável de outra versão → aviso claro, nada quebra |
| R11 — Desinstalação | Desligar pelo poder, remover os arquivos, carregar o save |

O save de teste é fixo: personagem criado pelo console a partir do menu (`coc Riverwood`), guardado na pasta de testes.
Medidas registradas: ida e volta host → bridge → jogo (p50/p95), tempo do evento à decisão do cérebro, versões do
executável e do SKSE, contagem de testes Rust e C#.

## 13. Riscos

| Risco | Mitigação |
| --- | --- |
| Atualização da Steam quebra o SKSE e o plugin (já aconteceu em agosto de 2026) | Assinaturas em vez de offsets, `mb-sigcheck`, aviso claro, guia (abrir pelo `skse64_loader`, que não dispara a atualização) |
| Engenharia reversa sem CommonLib nem Address Library: as estruturas do jogo são nossas | Lista fechada do que é lido no nativo. O resto pelo Papyrus. Os headers do SKSE já cobrem muitas classes. Spike no início do M2 |
| Papyrus lento (orçamento por frame) | Papyrus só para ordens. Estado contínuo no nativo |
| Erros no `.esp` gerado | Testes de ida e volta do gravador. O resultado é aberto no Creation Kit e no jogo |
| Scripts gravados no save | Scripts mínimos, sem laço de `OnUpdate`, desligar e desinstalação documentados (R11) |
| Rosto escuro do NPC novo | Template de NPC vanilla até o avatar |
| Pose quebrada no avatar | Spike primeiro. Dois avatares de proporções diferentes |
| Jogo pausa sem foco | `bAlwaysActive=1` oferecido pelo instalador |
| Conflito com mods de seguidor | Fora do escopo. O guia recomenda testar sem eles |

## 14. Decisões do usuário (2026-12-20)

- O Skyrim é o próximo jogo (fase 8), antes de BG3, Witcher 3 e Cyberpunk, e deve ficar **pelo menos tão completo quanto
  o Minecraft**. Só a versão da **Steam**.
- O Claude instala o Skyrim SE e o Creation Kit pela Steam (o login e a posse do jogo são do usuário).
- O **SKSE é instalado pelo Studio com o aceite do usuário**, como o ViGEmBus.
- O **avatar `baked` entra junto desde o início**, como frente paralela, com o spike de aparência na primeira semana.
- Testes no jogo real: o Claude abre o Skyrim pelo SKSE e o comanda, com personagem e saves de teste próprios. Os saves
  do usuário não são tocados.

## 15. O que fica pronto para os próximos jogos

`mb-shim` (Rust, API C) e `mb-sigcheck`; contrato da companheira 1.9 com SDK e testes; eventos de diálogo, missão e
local; nativos multi-jogo; `mb-avatar` v1 (glTF/VRM → esqueleto → `.nif`); roteiros de verificação de companheira
reaproveitáveis.
