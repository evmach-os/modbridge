# Verificação do plugin SKSE no Skyrim real (21/12/2026)

Skyrim SE 1.7.104 (Steam) + SKSE 2.3.1 compilado do código-fonte oficial (`.deps/skse-dist`) + `ModBridge.dll` 0.4.0 +
`ModBridge.esp`/`MB_*.pex` da frente ESP/Papyrus. Bridge: `bridge\target\release\modbridge-bridge.exe` (protocolo 1.9).
Os roteiros rodaram por um cliente de teste com o SDK .NET (`ModBridge.Sdk`), pelo Control API, e os prints são da
ferramenta de mídia do bridge (`CaptureScreenshot` da janela do jogo).

## Preparação (sem tocar em nada do usuário)

- Não havia `Documents\My Games\Skyrim Special Edition` nesta máquina (jogo nunca aberto): sem saves nem INIs para
  guardar. O teste criou `SkyrimCustom.ini` (`SLocalSavePath=Saves\ModBridgeTest\`, `bAlwaysActive=1`) e um
  `SkyrimPrefs.ini` (o padrão do jogo em janela 1280×720, com legendas) e **apagou a pasta inteira no fim**. Nenhum
  save foi gravado.
- `deploy-dev.ps1 -Activate` → 108 arquivos (SKSE, `.pex` do SKSE, DLL, toml, ESP, `MB_*.pex`, avatares) + `Plugins.txt`;
  `undeploy-dev.ps1` no fim apagou tudo (a pasta do jogo voltou ao que era; sobra só o `Data\ShaderCache` que o próprio
  jogo cria).
- O jogo não abria: faltavam DLLs do DirectX de 2010 (`X3DAudio1_7.dll`, `xinput1_3.dll`, `d3dx9_42.dll`), que a
  Steam instala na primeira execução pela loja. O instalador do DirectX pedia administrador (UAC recusado), então as três
  DLLs foram extraídas do redistribuível da própria Steam para a pasta do jogo, anotadas no manifesto do deploy e
  removidas pelo undeploy.
- A sessão é de Área de Trabalho Remota e o jogo recusa abrir ("This application cannot be run from remote
  desktop"): o plugin ganhou a opção de desenvolvimento `[dev] allow_remote_desktop` (desligada por padrão).
- `[dev] autostart = "coc WhiterunOrigin"` (com `autostart_delay_ms = 15000`); a caixa "Survival Mode" do primeiro
  carregamento foi fechada com clique pela API de mouse do bridge.

## R1 — sessão no bridge

`modbridge status` mostrou a sessão `skyrim` (1.7.104, lados ambos, pid do jogo) com 28 capacidades do plugin + as
genéricas de input/mídia: modbridge-status.txt. Log do plugin: `ModBridge.log`
(assinaturas resolvidas, `MB_Native` registrado, 12 sinks de eventos, companheira pronta, link conectado).

## R2 — protagonista: 29 ok, 0 falhas (r2.txt)

Estado do jogador e do mundo, mira suave (90° em 175 ms; 1000 ms; instantâneo), andar (9 m em 2 s), pulo, ataque, uso
da mão esquerda, notificação no HUD, comandos de console pelo chat, inventário, teleporte, hora (22 h lida de volta),
clima (chuva lido de volta).

| | |
| --- | --- |
| ![início](r2-0-inicio.png) | ![depois de andar](r2-1-andou.png) |
| ![notificação "Olá do ModBridge!"](r2-2-notificacao.png) | ![22 h com chuva](r2-3-noite-chuva.png) |

## R3 — mundo vivo: 9 ok, 0 falhas (r3.txt)

NPCs a 40 m com objetivo (pacote de IA) e distância, NPC detalhado, percepção do jogador (campo de visão + linha de
visada), spawn de uma galinha (`Skyrim.esm|0x0A91A0`) à frente, variável do grafo de animação gravada, percepção da
galinha, despawn, animação `IdleWave` num NPC.

![galinha criada pela API](r3-0-spawn.png)

## Eventos (r4.txt)

- `quest.updated`: `setstage C00 10` e as missões que o jogo inicia sozinho (nome, estágio, `started`/`objective`).
- `location.changed`: `coc` para um interior e de volta → `{location: Skyrim.esm|0x018A56, name: Whiterun, kind: city}`.
- `dialogue.line`: falante e tópico certos (guardas, Nazeem, Fralia...), **texto vazio** (a leitura da legenda não
  achou nada; pendente).
- `entity.spawned/removed/goal_changed/parameters_changed` aparecem nos três roteiros.

## Companheira (companheira.txt)

`SpawnCompanion` ("Lucy", `ModBridge.esp|0x800`), `ListCompanions` (`control=host`), `follow` (ela andou 9 m atrás
do jogador e parou a ~3 m), `look_at`, `say` (legenda no HUD), `stop`; toda ordem passou pelo `ModEvent` `MB_Order` e
voltou pelo `MB_Native.OrderDone` (log: `ordem concluída`), inclusive `interrupted` num `move_to` cortado por `stop`.
**Falhou:** `move_to` não levou ao destino (antes da correção do marcador "chegava" na hora; depois, não concluiu em
15 s). `wait` não foi testado: o bridge em uso recusou a ação.

| | |
| --- | --- |
| ![Lucy criada](c-0-spawn.png) | ![Lucy falando](c-2-fala.png) |

## Rodada 2 — implementado, não verificado

Por decisão do usuário (mudança de processo no meio da rodada 2), os testes em jogo ficam para **depois** de todo o
desenvolvimento. Tudo abaixo **compila** (`scripts/build.ps1`, `ModBridge.dll` 0.4.0) e está **implementado, não
verificado**. O ambiente de teste foi desfeito (`test-env.ps1 -Teardown`: undeploy, pasta `My Games\Skyrim Special
Edition` apagada — não existia antes —, Steam fechada) e o bridge de teste foi encerrado.

| Item | O que mudou | Roteiro |
| --- | --- | --- |
| Hello só com o verificado | Tabela `kCaps` em `Companion.cpp`: só `companion.spawn` está marcada; `[dev] declare_unverified` declara o resto para os testes | `sessions` |
| `move_to` | Marcador movido pelo `SetPos` do console (o `MoveRefrToPosition` não mudava o lugar usado pela IA); prazo pela distância (15–120 s) e `stop` ao estourar; log de depuração com marcador/célula/distância | `comp2` |
| `wait` | Resposta com `data.mode` (`stay`/`sandbox`); estados do Papyrus normalizados para minúsculas | `comp2` |
| Regra de controle | Sem mudança de código (diálogo pelo menu, cena e sangramento pelo `MB_SlotAlias`, carregamento pelo `Loading Menu`) | `ctl` |
| `companion.interact` | Alvo vazio = mira do jogador (`extra.crosshair_target`, evento de mira do SKSE); recusa de saída = `accepted: false` + `action_finished`; `too_far` acima de 64 m | `interact` |
| Combate / eventos | Sem mudança de código (`died`, `damaged`, `target_changed` já emitidos) | `combat` |
| `dialogue.line` texto | O `SubtitleManager` (assinatura) voltou zerado em jogo (`legendas: mgr ... [0 0 0 0 0 0]` no log de depuração): texto cai para a legenda do HUD (`hudmenu.swf`) | `events 60000 dialogue` |
| `select_slot` / `swap_hands` | Magia/grito no atalho → `equipspell`/`equipshout` do console | `hands` |
| `companion.appearance` | Avatares lidos do ESP (ARMO `Avatar <nome>`: `twist` 0x820, `seed_san` 0x823 — o log do jogo listou os dois); `SetSkin` na base e na base nivelada + `QueueNiNodeUpdate`; avatar no co-save (`AVTR`) e reaplicado ao carregar, junto com o nome | `avatar` (V1–V3, prints de frente); `avatar ... keep` + salvar/carregar (V8) |
| `perception.hearing` | Não feito: precisa de gancho no áudio (assinatura nova) | — |
| Cliente de teste | Movido para `modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/tools/ModBridge.SkyrimE2E`; ambiente em `modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/scripts/test-env.ps1` (`-Setup`/`-Launch`/`-Teardown`) | — |

### Observação parcial (antes da mudança de processo)

Uma execução do `comp2` rodou antes da ordem de parar (rodada2-parcial.txt). Fica registrada,
mas **não conta como verificação** (foi antes da última correção do `move_to`):

- `wait` parado (`mode=stay`, não saiu do lugar com o jogador a 10 m), `wait` sandbox (`mode=sandbox`, andou 4,6 m sem
  passar de 2,1 m do ponto) e `follow` depois do `wait` (voltou para 5,3 m do jogador).
- `move_to` ainda falhando com o marcador movido por `MoveRefrToPosition` ("arrived" em 0,5 s sem andar): motivou a
  troca pelo `SetPos`, que não chegou a ser testada.

| | |
| --- | --- |
| ![move_to (antes da correção)](c2-0-move-to.png) | ![wait sandbox](c2-1-sandbox.png) |

## Rodada 3 — complemento do 1.9 (implementado, não verificado)

Sem abrir o jogo (só compilar). Tudo **implementado, não verificado**; nenhuma capacidade nova entra no `Hello` fora do
modo dev (`kCaps` de `Companion.cpp` e de `Objects.cpp`).

| Item | O que foi feito | Roteiro |
| --- | --- | --- |
| `get_objects` / `world.objects` | `src/Objects.cpp`: referências das células (refData do SKSE), kinds do contrato, `locked`/`lock_level` (ExtraLock), estação pelo keyword, veio pelo modelo (tabela minério ← propriedade `Ore` do `MineOreScript`, lida do `Skyrim.esm` com o `mb-esp dump`) | `objects` |
| `items` no fim | `interact` da companheira (saque de contêiner/corpo, minério do veio) e `activate` do jogador (`player.task_finished`) | `loot`, `mine` |
| Mineração | Picareta pela lista `mineOreToolsList` do jogo (`missing_tool`, `needed = pickaxe`), peso (`inventory_full`), trancado (`locked` + `lock_level`); 3 coletas por veio na sessão | `mine` |
| `craft.station` | Companheira (`companion.craft`) e jogador (`player.tasks`): receitas COBJ, estação por tipo/RefID/vazio, `no_station` | `craft` |
| `unlock` / `light_torch` | `companion.abilities` com `params.list = ["unlock", "light_torch"]` | `unlock`, `torch` |
| ESP | `lucy` 0x826, `kael` 0x829 e `lucy_traje` 0x82C juntados ao `ModBridge.esp.toml` e o `.esp` regerado (`mb-esp build`/`verify`, testes do mb-esp ok). Conferido no ESP real: `twist` 0x820 e `seed_san` 0x823 (os trechos novos do mb-avatar trazem os dois trocados; o ESP manda) | `avatar` |

## Não verificado / pendente (para a fase de verificação)

Rodar, nesta ordem (detalhes e critérios no [README do plugin](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/theelderscrolls5skyrimspecialedition/plugin/README.md#roteiros-em-jogo-fase-de-verificação)):
`sessions` → `comp2` → `ctl` → `interact` (porta, baú, corpo) → `combat` → `hands` → `events 60000 dialogue` →
`avatar` (e `avatar ... keep` + salvar/carregar) → `objects` → `loot` → `mine` (numa mina) → `craft` (perto da forja)
→ `unlock` → `torch`. A cada roteiro que passar, marcar a capacidade como verificada em
`kCaps` (`src/Companion.cpp`) e no README.

Também pendentes: texto do objetivo em `quest.updated`; correr; ativar um NPC pela tecla E do teclado virtual não
abriu o diálogo (o jogo lê o teclado pelo DirectInput) — o roteiro `ctl` usa `activate player` pelo console.

## Fase de verificação v0.4

Mesmo ambiente isolado (`test-env.ps1`: `SLocalSavePath=Saves\ModBridgeTest\`, `bAlwaysActive=1`), jogo aberto pelo
`skse64_loader`, Riverwood/Whiterun. Cada print foi aberto e conferido; os que não mostravam a companheira foram
refeitos ou não contam. Logs dos roteiros e prints em [v04/](v04/); persistência do avatar em [v04/persist/](v04/persist/)
e troca de esqueleto em [v04/swap/](v04/swap/).

### Capacidades

| Capacidade | Resultado | Prova |
| --- | --- | --- |
| `companion.spawn` | verificado (rodada 1) | sessions.txt |
| `companion.control` (sem `move_to`) | **verificado** — `follow`, `wait` (stay/sandbox), `stop`, `attack`, recusa enquanto caída | comp2.txt, ctl.txt, [cb-0](v04/cb-0-ataque.jpg) |
| `companion.control` → `move_to` | **FALHOU** — só alcança ~3 m: mais longe o `PathToReference` do Papyrus desiste e a resposta é `unreachable` (falha honesta, não trava). Reimplementado na v0.5 com pacote de viagem (abaixo), ainda não verificado | comp2.txt, [c2-0](v04/c2-0-move-to.jpg) |
| `companion.interact` | **parcial / não verificado** — corpo (lobo): itens e `kind=corpse`; porta trancada → `locked` (certo); baú a 51 m nunca chegou (mesmo problema de caminho) | loot.txt, interact-porta.txt, interact-bau.txt |
| `companion.abilities` | **verificado** — `unlock`: `no_lockpick` → gazua → `not_locked`; `light_torch`: `no_torch` → acesa | [u-0](v04/u-0-destrancou.jpg), [t-0](v04/t-0-tocha.jpg), unlock.txt, torch.txt |
| `companion.craft` | **não verificado** — `no_station` e forja com sucesso no log, mas nenhum print dela na forja | craft.txt |
| `companion.appearance` | **verificado** — 5 avatares, `default`, `unknown_avatar`, spawn com `variant`, troca de esqueleto, persistência | abaixo |
| `events.companion` | **verificado** — `control_released/restored` (caída, carregamento), `downed/recovered`, `lost`, `action_finished`. Diálogo: o teste não consegue abrir o diálogo com ela (tecla E e `activate player` não abrem), então `released(dialogue)` não foi visto | ctl.txt, [ctl-1](v04/ctl-1-caida.jpg) |
| `events.dialogue` (texto) | parcial — texto presente em 3 de 6 falas do Heimskr | events-dialogue.txt |
| `world.objects` | **verificado** — tipos, base, estação, filtro | objects-riverwood.txt |
| `player.autopilot` (`activate`) | **verificado** — baú aberto pelo jogador, `kind=container` | loot.txt |
| `player.tasks` (`craft`) | **verificado** — forja, itens gastos e feitos | [cr-0](v04/cr-0-forja.jpg), craft.txt |
| `player.equip` (`select_slot`) | **verificado** — favorito com atalho 1 → `select_slot 0` devolve `Skyrim.esm\|0x012E49`; antes do conserto do `GetByType` (abaixo) todo atalho dava "vazio" | [h-favoritos](v04/persist/h-favoritos.jpg), hands-atalho.txt |
| `mine` | não feito (precisa de uma mina) | — |

### Avatares

- Os 5 avatares aparecem vestidos: [lucy](v04/av-lucy-frente.jpg), [kael](v04/av-kael-frente.jpg),
  [twist](v04/av-twist-frente.jpg), [lucy_traje](v04/av-lucy_traje-lado.jpg), [seed_san](v04/av-seed_san-lado.jpg);
  spawn com `variant=lucy`: [av-spawn-lucy](v04/av-spawn-lucy.jpg). Sem cabeça dupla e sem rosto/cabelo vanilla por
  trás (o avatar ocupa os slots 30/31). `default` volta à roupa vanilla dela: [p9-default](v04/persist/p9-default.jpg).
- Como funciona agora: o avatar é **vestido** (o ARMO entra no inventário e é equipado). O `SetSkin` foi removido —
  com "usar traços" o motor usa a pele do template e o outfit cobria o corpo. ARMO de avatar: não jogável, peso 0,
  sem armadura, fora de `player.inventory`/saque.
- Persistência (a cada 3 s um vigia confere `Worn` e veste de novo): troca de célula
  ([dentro da estalagem](v04/persist/p1-dentro-da-estalagem.jpg), [de volta](v04/persist/p2-de-volta.jpg)),
  salvar/carregar ([p3](v04/persist/p3-depois-de-carregar.jpg); Kael: [s5](v04/swap/s5-kael-depois-de-carregar.jpg)),
  combate ([p4a](v04/persist/p4a-em-combate.jpg), [p4](v04/persist/p4-depois-do-combate.jpg)), caída e volta
  ([p6](v04/persist/p6-depois-de-levantar.jpg)), armadura vestida por fora pelo console
  ([logo depois](v04/persist/p7-logo-depois-do-equip.jpg), [+5 s](v04/persist/p8-equip-mais-5s.jpg): o avatar fica por
  cima; o plugin não tem `equip` para a companheira, e uma roupa vestida por fora sai do lugar em até 3 s).
- Defeito conhecido (avatares atuais): saias e abas deixam a coxa atravessar; os prints de movimento da saia ficam para
  os avatares da rodada 5.
- **Troca de esqueleto** (base masculina `0x830`): avatar cujo ARMA só tem o modelo masculino usa a base masculina; a
  referência é trocada (inventário conferido item a item, nome, vaga/ordem, seguidor) e a resposta traz
  `companion_id`/`replaced`. Teste com um ESP de teste (o Kael sem o modelo feminino; o ESP versionado não muda):
  lucy → [kael na base masculina](v04/swap/s1-kael-masculino.jpg) (proporções masculinas, sem rosto escuro) →
  [lucy](v04/swap/s6-lucy-frente.jpg) → [default](v04/swap/s3-default.jpg) → kael → salvar/carregar → lucy; 5 trocas,
  inventário igual nas 5 (5 tipos de item, no log). Recusa enquanto caída (pela regra de controle, `downed`). Kael na
  base feminina (antes): proporções e animações femininas ([av-kael-frente](v04/av-kael-frente.jpg)).

### Física de tecido

`Cloth.cpp` lê `<avatar>.physics.json` v1. Testado com um arquivo temporário para a Lucy (4 cadeias de saia, 3
cápsulas, mais uma cadeia e um elo inválidos de propósito): os inválidos saem com aviso no log, as 4 cadeias ligam,
custo 14–24 µs por frame. Sem arquivo (Kael), nada é simulado. Os prints de movimento (combate, andar, correr, pular,
sentar, virar rápido) ficam para os avatares da rodada 5.

### Consertos desta fase

- `HasType`/`GetByType` do SKSE não acham `Worn`, `WornLeft`, `Hotkey` e `Count` no 1.7.104 → leitura pelo
  `GetType` virtual de cada item da lista (`player.inventory` `worn`, atalhos do `select_slot`, contagem de pilhas).
- Fechadura de porta de carregamento lida na porta ligada; `reason`/`kind`/`state` do Papyrus em minúsculas;
  `select_slot 0`; craft não escolhe mais a amoladeira; marcador do `move_to`/`wait` posicionado pelo Papyrus.
- `build.ps1` leva sempre o `esp\ModBridge.esp` para o `dist`; `deploy-dev.ps1` leva os `*.physics.json`.

### Fim

Teardown: jogo fechado, `undeploy-dev` (na primeira tentativa a DLL do SKSE ainda estava presa; a segunda tirou tudo),
`Plugins.txt` apagado (não existia), `Documents\My Games` apagada (não existia), `Data\ShaderCache` (criada pelo jogo
nos testes) apagada, Steam fechada, bridge fechado. A pasta do jogo ficou só com os arquivos da instalação.
Etapa pelo Studio: adiada pelo coordenador para a verificação final (o Studio também vai mudar).

## v0.5 — implementado, não verificado (roteiros para a rodada final)

Nada desta seção foi visto em jogo; só compila (`build.ps1 -SkipShim`, `build-papyrus.ps1`, `mb-esp verify`, E2E).

- **`move_to` por pacote de viagem:** `MB_PkgTravel` (0x831) / `MB_PkgTravelRun` (0x832) no alias `Companion`
  (template Travel vanilla, dados do `WEBountyCollectorPostTravel`), destino = alias `CompanionDest` (10) = o marcador
  próprio da vaga; ranks 4/5 da `MB_OrderFaction`. `GoTo` do Papyrus (chegada, progresso, `stuck`, prazo,
  `interrupted`, porta) é o mesmo para `move_to`, `wait` com posição, `interact`, `use_ability` e `craft`.
  Corrida com a ordem anterior: toda ordem latente confere `slotOrder` antes de mexer no rank, mas a chamada a outro
  objeto (`SetFactionRank`) pode intercalar threads do Papyrus entre a conferência e a escrita; por isso o laço do
  `GoTo` reafirma rank e alias enquanto a ordem for a última da vaga.
- **`dialogue.line`:** texto só de fonte com falante (legenda desse falante, nova; fala do jogador = tópico); a
  legenda do HUD (sem falante) saiu.
- **`get_objects`:** `state` de porta/contêiner pelo `GetOpenState` (Papyrus `open_state`); exterior pelo grid
  carregado (`TES::gridCells` pelo RTTI, conferido; senão o modo antigo com aviso no log).
- **`perception.hearing`:** avaliado, não feito (ver o README do plugin).
- **Kael masculino:** o print `swap/s1-kael-masculino.jpg` não prova o esqueleto (a pose de espera com arma pode ser
  igual nos dois sexos). Prova direta na rodada final: linha `corpo:` do log (sexo da base, `skeleton.nif` da raça,
  ossos de seio no 3D carregado — só o esqueleto feminino tem `NPC L Breast` —, alturas e escala) e prints dela parada
  e andando sem arma, Lucy e Kael no mesmo lugar e ângulo, lado a lado.

| Roteiro (`ModBridge.SkyrimE2E`) | Onde | Prova exigida |
| --- | --- | --- |
| `mv <pasta>` | lugar aberto (planície de Whiterun) | 10 m e 30 m andando e 60 m correndo: `success` a ≤ 2,5 m do alvo, com prints do caminho e da chegada com ela na tela; `wait` aos 3 s → `interrupted` e ela parada; destino 20 m no ar → `stuck` |
| `mvh <pasta> <x> <y> <z>` | Whiterun, mercado → alto da escadaria do Dragonsreach | `success`, ≤ 2,5 m no plano e \|dz\| ≤ 2 m, print dela lá em cima |
| `mvdoor <pasta> <porta>` | interior (Sleeping Giant Inn) com ela; o jogador sai | `success`, ela no mundo do jogador a ≤ 3 m, print dela lá fora |
| `chest50 <pasta>` | lugar aberto | baú a 50 m: `success`, `container`, `items`, ela a ≤ 3 m do baú, prints |
| `mine <pasta>` | numa mina | `missing_tool`; com picareta `items` e ela a ≤ 3 m do veio, print `m-0-veio` |
| `craft <pasta>` | Whiterun, perto da Warmaiden's | ela anda até a forja: `success`, `station_id`, ≤ 3 m da forja, print `cr-1-na-forja` |
| `cloth <pasta> [avatar]` | lugar aberto | log `tecido:` do avatar; prints parada/correndo/parou/assentou com a saia/capa mudando |
| `kael <pasta>` | lugar aberto | log `corpo:` Lucy feminino + ossos de seio sim, Kael masculino + ossos de seio não; prints `lucy-*`/`kael-*` lado a lado (parada de frente, de lado, andando, sem arma) |
| `events 60000 dialogue` | perto de NPCs conversando e num diálogo com um NPC | `text` não vazio e igual à legenda de quem fala, no print; nenhuma fala com texto de outro |
| `objs 48 door container` | Riverwood (exterior) e um interior | `state` `open`/`closed` (abrir uma porta e repetir: muda); log `grid de células: TES em …` e objetos de células sem atores |

### Física de tecido: teste do solver fora do jogo (v0.5)

O núcleo do solver saiu para `src/ClothSolver.h` (o mesmo código no plugin e no teste) e o `scripts/build.ps1` roda
`tests/cloth_solver_test.cpp` depois de compilar (falha = build falha). Saia de 4 cadeias × 4 ossos com elos e duas
coxas que balançam; roteiro parada → anda → vira 180° → corre → para → soluço de FPS (0,2 s e 0,4 s) → teleporte de
60 u → teleporte de 3000 u; quadros de 1/30, 1/60 e 1/144 s com o acumulador do plugin. Resultado (unidades; 70 = 1 m):

| Parâmetros (rigidez/amortecimento/ângulo) | Ponta andando | Ponta correndo | Tremor parada (u/quadro) | Penetração |
| --- | --- | --- | --- | --- |
| atuais 0,35/0,25/60 | 0,9–3,0 | 1,8–6,8 | 0,0000 | 0 |
| 0,06/0,10/30–45 | 5,7–7,6 | 10–17 | ≤ 0,0001 | 0 |
| 0,06/0,05/30–45 | 5,4–7,2 | 9–16 | ≤ 0,0001 | 0 |
| 0,02/0,10/30–45 | 11,6–15,1 | 12–25 | ≤ 0,0002 | 0 |
| 0,02/0,05/30–45 | 10,4–13,9 | 10–23 | ≤ 0,0004 | 0 |

Todos passam: valores sempre sãos, nenhuma partícula dentro de cápsula, parada sem tremor, assenta depois do
teleporte. Achados e consertos do teste: (1) a correção da colisão virava velocidade no Verlet e, com amortecimento
baixo, a saia quicava na coxa e tremia parada (0,1–0,2 u/quadro): o empurrão agora vai também para a posição anterior;
(2) colisão passou para o fim do passo (depois da rigidez, do cone, dos elos e de um novo ajuste de comprimento), em 2
passadas; (3) o reinício por teleporte caiu de 3 m para 1 m por quadro (70 u). Com 0,02/0,05 o balanço depois de um
tranco forte leva ~3–4 s para morrer (decai, não é instável): para rigidez 0,02, amortecimento ≥ 0,08. O comprimento
de um segmento chega a esticar ~7 u num único passo do teleporte de 60 u (a colisão vence o comprimento) e volta no
passo seguinte. A 30 FPS a ponta mede menos que a 144 (a raiz anda em saltos de 2 passos): em jogo, esperar menos
balanço com FPS baixo.

Em jogo (`[dev] cloth_reload = true`): o `<avatar>.physics.json` é relido quando muda (conferido a cada 1 s) e o log
(nível debug) traz a cada 10 s `tecido: ponta máx. (u) <cadeia>=<valor> ...`, para regular rigidez e amortecimento
com o jogo aberto.

## v0.5 — rodada final (22/12/2026)

Ambiente isolado (`scripts/test-env.ps1`), jogo sem foco e atrás das janelas, entrada só pelo plugin (`[dev]
chat_input`), prints da própria janela do jogo (abertos um a um antes de contar). Entre ~00:00 e a volta do usuário a
sessão do Windows ficou bloqueada (sem quadros na captura): nesse intervalo só provas por dados/log. Pasta do jogo
conferida com a lista de antes depois do teardown (102 arquivos, iguais). Logs e prints em [v05/](v05/).

### Movimento (`companion.control` `move_to`, `interact`, `craft`) — verificado

| Roteiro | Resultado | Prova |
| --- | --- | --- |
| `mv` (planície oeste do estábulo) | 10 m → 1,2 m em 5 s; 30 m → 0,9 m em 17 s; 60 m correndo → 0,1 m em 7 s; `wait` aos 3 s → `interrupted`; destino 20 m no ar → `stuck` | mv.txt, `v05/mv/*.jpg` |
| obstáculos (Whiterun, `mvpos`) | 45 m → 1,1 m em 44 s; 56 m → 1,1 m em 97 s; 25 m correndo → 0,0 m em 11 s; 27 m → 1,1 m em 41 s | `v05/obst/*.jpg` |
| `mvh` | desnível de 13,7 m em 73 m: 2,1 m no plano, dz 0,5 m, 25 s (o print da chegada ficou preto; os do caminho servem) | mvh.txt, `v05/mvh/` |
| `mvdoor` (Bannered Mare) | `success`, 1,0 m do alvo lá fora; ela **reaparece ao lado do jogador** e anda dali (não atravessa a porta andando; documentado no CONTRACTS §22.8 e no README) | mvdoor.txt, `mvdoor-la-fora.jpg` |
| `chest50` | `success`, `container`, itens saqueados, 1,9 m do baú | chest50.txt |
| `mine` | `missing_tool` (`needed=pickaxe`) sem picareta; com picareta minério em `items`, 1,8 m do veio; o jogador também minerou | mine.txt (o print não mostra ela) |
| `craft` | `no_station` na estação errada; o jogador forjou; ela andou até a forja da Warmaiden's e forjou a 1,0 m | craft.txt (ela pequena no print) |

Observação (não é falha do roteiro): depois de cancelar, ela às vezes ainda anda ~3,4 m antes de parar.
Consertos: pacote de corrida com a flag de velocidade preferida (PKDT 0x2000); marcador posto com `MoveTo` com
deslocamento; ela passa para o lado do jogador quando a célula dela já não está carregada; modo sobrevivência do Creation
Club desligado no ambiente de teste (`[dev] autostart_world`, só no toml do test-env — o tutorial de fome pausava o jogo).

### Proteção de `npc.animation` e o travamento

Um `JumpStandingStart` mandado logo depois de ela correr e ser parada travou o jogo uma vez (minidump: threads do
plugin ociosas, as do motor esperando umas pelas outras; o dump ficou fora do git). Não se repetiu em 2 tentativas
(`sae JumpStandingStart` com ela correndo, 1× e 3× seguidas). Agora o `npc.animation` só aceita `Idle*` seguros e
recusa com o motivo pulo, locomoção, sangramento, cambalear, ataques/abates pareados, montaria, móveis etc., e exige o
ator vivo, com 3D e fora de uma troca de base: anim-guard.txt (`JumpStandingStart` → recusado
`(jump)`, `moveStart` → `(movestart)`).

### Avatar: persistência, troca com inventário, esqueleto — verificado por dados

persist.txt: `extra.avatar` / `extra.avatar_worn` (novos no estado da companheira) = lucy vestida
depois de aplicar, de descarregar a célula e voltar, de salvar/carregar; troca lucy → kael → lucy → kael e kael depois
de salvar/carregar; nas 3 trocas, o log mostra o inventário da antiga (7 tipos) igual ao da nova. 20/20.

"vestindo de novo": acontece uma vez por troca de base (a referência nova ainda não marca o ARMO como vestido na 1ª
conferência), nunca em laço. Agora só veste de novo depois de 2 conferências seguidas e no máximo a cada 15 s.

Esqueleto do Kael: a prova antiga ("ossos de seio") não servia — os esqueletos vanilla do SE não têm nenhum nó
"breast" (contado na árvore inteira: 0 nos dois). Prova atual (kael.txt): base `0x830`, `sexo
masculino`, `Actors\Character\Character Assets\skeleton.nif` carregado (Lucy: `0x800`, feminino,
`skeleton_female.nif`) e a comparação visual lado a lado.

Pacote de espera: `MB_PkgWait` trazia do pacote vanilla copiado a flag "Weapon Drawn" (0x00800000) — ela esperava de
arma na mão. Tirada.

### Diálogo e objetos — verificado por dados

dialogo-carlotta.txt, dialogo-outros.txt: o jogador ativa o NPC
pelo plugin; `dialogue.line` com `speaker_name` e `text` da fala desse falante ("Life's hard enough..." da Carlotta,
"Bits and baubles..." da Fralia, "The finest cuts..." do Anoriath); falas ambientes sem legenda vêm com `text` vazio
(nunca com o texto de outro). `get_objects` no exterior pelo grid (`grid de células: TES em …`):
objs-whiterun.txt, objs-planicie.txt.

### Tecido — números do log

cloth-ajuste-log.txt: parada 1–2,6 u (pico 5) com os valores do dist; correndo até 24 u;
11–14 µs por frame; sem tremor numérico. Ajuste fino com print: depois dos `.nif` novos da Lucy.

### Avatares com print — verificado (r6c)

Roteiro `poses` (estrada de pedra a oeste do estábulo de Whiterun, 13 h, céu limpo; ~2,8 m; `MB_POSE_FOV=80`;
`MB_POSE_CLEAN=1` = sem grama nem HUD; `MB_POSE_CLOSE=1` = closes; corrida de 30 m com a velocidade dela medida em
volta de cada print) e câmera sem o "auto vanity" do jogo (INI isolado: depois de ~2 min sem entrada real o jogo ia para
a 3ª pessoa). Fotos finais com os avatares **r6c** em [v05/final/](v05/final/) (as da r6b ficaram em `v05/poses2/`):

- os 5 (`lucy`, `kael`, `lucy_traje`, `seed_san`, `twist`): parada de frente e de lado, close do rosto
  (`-close-cabelo`, 1,4 m) e do tecido (`-close-tecido`, 0,9 m), andando, de costas andando, correndo de lado e de
  costas, sentada com a câmera baixa (jogador agachado), virando;
- corrida provada pela velocidade no instante do print (`final-<avatar>.txt`): Lucy de costas 6,6/6,7/6,5 m/s, de lado
  3,1 e 6,5 m/s; Kael de costas e de lado ≥ 3 m/s; `correndo-2` pegou a desaceleração e não conta;
- Lucy à sombra (baia do estábulo): `lucy-sombra-close-cabelo.jpg`, `lucy-sombra-close-tecido.jpg`; ao sol, com a r6c,
  o cabelo não estoura mais e o vestido não tem mais brilho de plástico;
- Kael de costas com sol lateral (17h30): [final/sol-lateral/](v05/final/sol-lateral/) — as faces viradas para dentro
  no alto do trapézio não se notam em uso normal (nem a 1,4 m); só uma costura vertical fraca no meio das costas.

Tecido: o balanço nos prints correndo/parada não pareceu duro nem exagerado; valores mantidos (os do dist): Lucy 4
cadeias de saia, rigidez 0,055, amortecimento 0,09, elos 0,3; Kael 3 cadeias do casaco, rigidez 0,06, amortecimento
0,10, elos 0,3; gravidade 1,0, ângulo máx. 35°, raio 1,5.

Prints de movimento refeitos: `mvh` (mvh2.txt: 1,1 m, dz 0,3 m em 24 s; `mvh2/mvh-chegou-2.jpg` mostra ela
lá em cima, vista de baixo — o print automático da chegada sai preto porque o jogador é levado para outra célula; a 1ª
tentativa terminou `stuck` 15 m além do alvo e a 2ª chegou), mina (`mine2/m-0-veio.jpg`, ela no veio, 2,0 m).
**Forja: print falhou** (3 tentativas): ela forja a 0,4 m da bigorna da Warmaiden's, onde a ferreira Adrianne fica, e
a Adrianne tapa a vista de todos os ângulos tentados; os dados passam (craft2.txt).

### Etapa pelo Studio (S0–S11), por RPC sem foco — parcial

Studio Release da `main` com `MODBRIDGE_HOME` isolado, janela atrás das outras, comandado pelo JSON-RPC da própria
página (CDP do WebView2, `--remote-debugging-port`): studio.txt, print `studio/s4-studio.jpg`.

| # | Resultado |
| --- | --- |
| S0 | pasta do jogo listada (`studio-pasta-antes.txt`, 102 arquivos); não havia `My Games\Skyrim Special Edition` nem `Plugins.txt` |
| S1 | verificado: Skyrim 1.7.104 (Steam) achado, SKSE ausente, SKSE do pacote disponível |
| S2 | verificado: `skyrim/installSkse bundled` → SKSE 2.3.1 (126 arquivos), `skse64_loader.exe` e `skse64_1_7_104.dll` na pasta (o aceite é da interface; por RPC não há diálogo) |
| S3 | **parcial**: DLL, toml, 5 `MB_*.pex` e `ModBridge.esp` instalados, `*ModBridge.esp` no `Plugins.txt`, `bAlwaysActive=1`, `mb-esp dump` com `MB_PkgTravel`/`MB_PkgTravelRun`; **sem os avatares** — no desenvolvimento o instalador lê `modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/dist/Data/**` e as pastas `Meshes`/`Textures` da raiz do dist, mas o mb-avatar grava em `dist/avatar/{meshes,textures}` (só o `tools/publish.ps1` converte, no pacote) |
| S4 | verificado: `skyrim/launch` → "conectado (cliente + servidor)", sessão `skyrim-1`, 33 capacidades (o 1º launch abriu a Steam fechada e o jogo saiu; o 2º conectou) |
| S5 | **parcial**: os 6 exemplos Skyrim copiados pelo Studio abrem com 0 diagnósticos; os 2 "IA" não aparecem na lista com a IA local fechada; execução no jogo **não testada** |
| S6–S7 | **não testados**: o 3º launch (para entrar no mundo) parou em "This application cannot be run from remote desktop." — a sessão do usuário passou a ser por Área de Trabalho Remota; o Skyrim não roda assim |
| S8–S10 | **não testados** (Blender e jogo) |
| S11 | verificado: `games/uninstall` removeu os 9 arquivos, o `ModBridge.esp` do `Plugins.txt`, o `bAlwaysActive` e o SKSE instalado por ele; pasta do jogo igual à de antes (diff vazio); `Plugins.txt` vazio e a pasta `My Games\Skyrim Special Edition` (criados nesta etapa) apagados |

IA local: motor-llm fechado (`ai/status`) → tudo com IA **não testado**.

### Capacidades (kCaps) depois da v0.5

| Capacidade | Estado |
| --- | --- |
| `companion.spawn` | verificado (rodada 1) |
| `companion.control` | verificado (v0.4 + `move_to` v0.5) |
| `companion.interact` | verificado (v0.5: baú a 50 m, porta, veio) — passou a declarada |
| `companion.appearance` | verificado (v0.4 + persistência/troca com inventário v0.5 + prints r6c) |
| `companion.abilities` | verificado (v0.4) |
| `companion.craft` | verificado por dados (v0.5); o print dela na forja falhou (Adrianne na frente) — passou a declarada |
| `events.companion` | verificado (v0.4) |
| `npc.animation` | protegido (só `Idle*` seguros); efeito no print não conferido |
| `dialogue.line`, `get_objects` exterior | verificados por dados (v0.5) |
| Studio S6–S10, IA local | não testados |

## v0.5 — rodada complementar (22/12/2026, depois do commit da rodada final)

Esta rodada usou o Studio Debug da `main` com estas condições:
- `MODBRIDGE_HOME` temporário, comandado por JSON-RPC pela página (CDP), sem foco;
- jogo no ambiente isolado (`test-env.ps1`) e janela do jogo atrás das outras.

Prints e logs ficam em `v05/v06/` e `v05/studio/`. O relatório é [v05/RELATORIO.md](v05/RELATORIO.md), na seção
"Rodada complementar".

| # | Resultado |
| --- | --- |
| S3 | **Verificado.** `install.json` com 115 arquivos: 15 `.nif`, 89 `.dds`, 2 `.physics.json` (kael, lucy), 5 `.pex`, o esp, a dll e 2 `.toml`. |
| Área de trabalho remota | **Verificado.** `[game] allow_remote_desktop` (o `[dev]` ainda vale). A caixa do cartão grava no toml instalado e a escolha fica no Studio (`SkyrimAllowRemoteDesktop`). Com a sessão remota e a caixa desmarcada, aparece um aviso. Depois de desinstalar e instalar, a linha `allow_remote_desktop=true` voltou. O jogo aberto por "Abrir com SKSE" rodou na sessão remota. Teste: `AllowRemoteDesktop_WrittenToToml_SurvivesUpdate_LegacyDevKeyRead`. |
| S5 01 | **Verificado.** `wait` (9,3 m parada), sandbox e `follow`. |
| S5 02 | **Verificado.** Barril "Fechei o baú" e porta "Abri a porta" (39 s); uma porta no alto de um patamar deu `unreachable`. |
| S5 03 | **Parcial.** O Skyrim declara só `unlock`/`light_torch`; "Não sei curar aqui". |
| S5 04 | **Verificado.** Aparência seed_san (vestida), baú, porta, saque do lobo, comentário depois da luta. |
| S5 05 | **Parcial.** `activate` funciona (de perto: ok; de longe: `too_far`). `path`/`eat` são recusados ("só activate, craft e stop"). O revide nunca dispara: o exemplo usa `TargetId` = jogador, o contrário de §22 (`source` = atingido). |
| S5 06 | **Verificado.** `location.changed` (Bannered Mare), `quest.updated`, `dialogue.line`, `!locais`/`!missoes`/`!lembra`. |
| S6 | **Verificado.** O nativo "Companheira sem IA" (nome Lucy): `!abrir 00063F9C` no meio de uma luta com 2 lobos ficou para depois dela e abriu em 10 s. Antes do conserto abaixo, a ordem do exemplo 04 no fim de uma luta estourava o prazo (40 s). |
| S7 | **Verificado.** `!aparencia kael` e `!aparencia lucy`: o mesmo nome, a mesma memória (as trocas lembradas) e o corpo novo rastreado (`0xFF00083C → 0xFF000A9A → 0xFF000AB4`). |
| S8–S10 | **Verificado.** Blender 5.3.1 aberto pelo Studio, sem foco (fechado depois). "Vento" (base masculina, casaco de couro, cabelo). Com o jogo aberto: "gerado e guardado". Com o jogo fechado: "Copiar para o jogo" (26 arquivos + esp) e um novo envio atualizou o avatar. No jogo, a 6ª entrada da lista `vento (0xFE003840, masculino)`, e `!aparencia vento` vestiu a parceira. A base feminina quebra no `mb-blender` (`character.py:273`: `shoes` é `None` no spec da Lucy desde a r6). |
| IA local | **Parcial.** Instância própria do motor-llm (dados temporários, só a GTX 1660 SUPER visível, gemma-4-E2B-it). Pergunta simples: 0,6 s. 05-PlayerIA: ciclos de 5 s, mas sem `path` no Skyrim. 06-IA: 2 de 3 pedidos. Parceira com IA: **3 de 5 pedidos** ("espera" 19 s, "aparência kael" 12 s e "o que lembra" 17 s; "vem comigo" e "abre o barril" falharam), em 8 a 19 s. Os exemplos de IA pedem o E4B em `gpu:0`. |
| S11 | **Verificado.** Desinstalado pelo Studio e `test-env -Teardown`. A pasta do jogo ficou igual à lista de antes (102 arquivos, diff vazio). Apaguei o `Plugins.txt` vazio e a pasta `My Games` vazia, criados no teste. Steam, Studio, Blender e o meu motor ficaram fechados. |

Consertos:
- **Prazo das ordens em combate:** não corre enquanto o ator luta. No plugin, em `papyrus::Update`, o prazo anda junto. No Papyrus, `GoTo` empurra `start`/`lastProgress`. Recompilado; o `MB_ControlQuest.pex` está no dist.
- **Ambiente de teste:**
  - `[Interface] bShowTutorials=0`, porque o "Health Low" pausava o jogo;
  - `allow_remote_desktop` em `[game]`.

## Etapa pelo Studio (rodada final) — roteiro, não rodado

Studio da `main` (com o ramo do Studio juntado, 83e31c7 ou depois), guia em `docs/STUDIO.md` e
`docs/jogos/skyrim/README.md`. Perfil isolado e INIs guardados antes (regras de sempre); sem modelos online.

| # | Passo | Prova exigida |
| --- | --- | --- |
| S0 | Antes: lista de arquivos da pasta do jogo e cópia dos INIs | `pasta-antes.txt` |
| S1 | **Jogos e mods** → cartão do Skyrim: pasta, versão 1.7.104, situação do SKSE | print do cartão |
| S2 | **Instalar SKSE…** (origem: o build do código-fonte que vem no ModBridge; o `.7z` do Nexus exige conta), com o aceite | print do aceite; `skse64_loader.exe` e `skse64_1_7_104.dll` na pasta |
| S3 | **Instalar** (alvo 1.7.104) e **Ligar bAlwaysActive** | `Data\SKSE\ModBridge\install.json` com DLL, toml, `MB_*.pex`, `ModBridge.esp`, avatares (`.nif`, `.dds`, `.physics.json`); `*ModBridge.esp` no `Plugins.txt`; `SkyrimCustom.ini` com `bAlwaysActive=1`; `mb-esp dump` do ESP instalado com `MB_PkgTravel`/`MB_PkgTravelRun` |
| S4 | **Abrir com SKSE**, carregar o save de teste | cartão "Conectado", `modbridge status` com `skyrim-1` |
| S5 | **8 exemplos** da galeria (grupo Skyrim), cada um por **Abrir cópia…** + F5 no jogo: `01-EsperarEAcampar`, `02-PortasEBaus`, `03-MagiaDeCura`, `04-CompanheiraDeAventura`, `05-AcaoReacao`, `05-PlayerIA`, `06-MemoriaDaCompanheira`, `06-MemoriaDaCompanheiraIA` (os dois "IA" só com a IA local ativa; sem ela, o cartão desligado com "Precisa da IA local ativa" é o resultado esperado) | por exemplo: Console do Studio sem erro, a linha de log do efeito e um print do jogo com o efeito (ela esperando/acampando; porta/baú com `action_finished` — agora andando até eles; cura; reflexo do jogador; memória lembrada depois de recarregar) |
| S6 | **Parceiro nativo** (Nativos… → Parceiro sem IA; com IA se a IA local estiver ativa), jogo `auto` → companheira | ela segue; `!marcar casa` e um fato na memória |
| S7 | Troca Lucy ↔ Kael pelo nativo: `!aparencia lucy`, `!aparencia kael`, `!aparencia lucy` | **o mesmo parceiro**: mesma entrada em IA → Memória (os fatos do S6 continuam, `!lembra` responde), o nativo segue mandando nela depois de cada troca (`!seguir`, `!esperar`), eventos `entity.removed`/`entity.spawned` com `reason = appearance` e `replaced_by`/`replaces`, `companion_id` novo na resposta; log `corpo:` (Lucy feminino + ossos de seio, Kael masculino sem); prints de cada troca |
| S8 | **Enviar para o Skyrim** (painel Blender: personagem adulto e vestido, ou um modelo importado com autor/licença) com o jogo **fechado** | arquivos em `Data\Meshes\modbridge\avatar\<nome>` e texturas; o ESP ganhou o ARMO/ARMA do avatar a partir de `0x840` (os nossos `0x800`–`0x83F` intactos, `mb-esp dump`); cópia em `%LOCALAPPDATA%\ModBridge\avatares` |
| S9 | Abrir o jogo e `!aparencia <nome>` | nome na lista de aparência (`params.avatars`); print dela com o avatar novo |
| S10 | Com o jogo **aberto**, enviar outro avatar; fechar; **Copiar para o jogo** | "guardado" com o jogo aberto; depois de copiar, aparece na lista ao abrir de novo |
| S11 | **Desinstalar** pelo Studio; restaurar INIs; fechar | lista de arquivos igual a `pasta-antes.txt` (o SKSE e o que já estava voltam); `Plugins.txt` sem a linha |

