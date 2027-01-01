# O jogo é a API, o host decide — primitivas de mundo (protocolo 1.8) — proposta aprovada (implementada)

> Decisões do usuário (21/12/2026, v0.3.8): os mods dos jogos (o Minecraft e **todos os próximos**) são uma **API
> fina**. **Toda a lógica de decisão** — aonde ir, o pathfinder, exatamente quais blocos ("pedra" = pedra e
> pedregulho, **não** diorito/andesito), o formato do túnel (ex.: 3x3 para a frente), escada ou não, "seguir/vem até
> mim" chegando de verdade, "pegar 20 pedras" cavando como um jogador — fica no **host**, para poder ser personalizada
> e corrigida sem mexer no mod. É a regra de [ARCHITECTURE.md §1](../ARCHITECTURE.md): o jogo só traduz; nada de
> lógica de mod no shim.
>
> Contrato: [CONTRACTS §21](../CONTRACTS.md#21-primitivas-de-mundo-e-decisões-no-host-protocolo-18) ·
> protocolo: [PROTOCOL §13](../PROTOCOL.md#13-primitivas-de-mundo-e-decisões-no-host-protocolo-18) · uso:
> [SCRIPTS §4](../SCRIPTS.md#mundo-de-blocos-o-host-decide-protocolo-18).

## 1. Problema

Até o protocolo 1.7 o mod do Minecraft oferecia **macros**: `mine` (minerar à vista num raio), `explore` (procurar
ravina/caverna/paredão), `obtain` (a ação completa "obter ferro"), `staircase` (escada 1x2), o `scan` do jogador e um
`path` que cavava e construía. Cada macro decidia sozinha, dentro do jogo, o que fazer. Consequências:

- **A IA não conseguia escolher blocos.** Pedida "pega 20 pedras", ela só podia chamar `mine` com a categoria
  `stone` — e o mod decidia que `stone` incluía diorito, andesito e granito. Perguntada, a própria IA respondia que
  não conseguia escolher os blocos porque o mod só expunha macros.
- **Formas fixas.** O túnel era sempre do jeito do mod (escada 1x2; "sem cavar túneis" no `mine`); não dava para pedir
  um túnel 3x3 para a frente nem dizer "escada não, túnel reto".
- **"Vem até mim" não vinha.** O `follow` construía/cavava caminho com regras próprias do mod e, quando travava, não
  havia como o host intervir.
- **Corrigir custava caro.** Qualquer ajuste (uma palavra, um custo de caminho, uma regra de segurança) pedia mudar o
  Java, recompilar o mod, distribuir o `.jar` — e repetir tudo em cada jogo novo.

## 2. Princípio

- **O jogo é a API**: lê estado, aplica **uma** ação simples e emite eventos. Ele sabe o que só ele sabe (que bloco
  está onde, as propriedades do bloco, a regra de ferramenta, o tempo de quebra, a proteção de construções, a física
  do passo) e **não decide** nada além disso.
- **O host decide**: procurar, planejar caminho, escolher os blocos, a ordem, o formato, quando desistir, o que falar.
  Fica em C# (`ModBridge.Voxels`), igual para todos os jogos de blocos, testável sem o jogo e trocável por projeto.
- As primitivas são **genéricas** (nada de nomes do Minecraft no proto; o mock implementa as mesmas).

## 3. As três etapas (feitas)

1. **Primitivas — protocolo 1.8.** `World.GetBlocks` (região até 32 768 células: paleta + índices +, opcionalmente,
   `BlockInfo` com sólido, atravessável, líquido, perigoso, cai, dureza, ferramenta, nível, drop e tags), as ações do
   companheiro `break_block` (quebra **um** bloco ao alcance, como um jogador) e `walk` (anda por pontos sem
   pathfinding), o `face` do `place`, capacidades `world.blocks` e `companion.dig`; op `get_blocks` (27) e payload
   `blocks` (18) no Game Link. Implementadas no Minecraft (`BlockReader`, `CompanionBreakTask`, `CompanionWalkTask`) e
   no mock (`blocks.rs`).
2. **Macros reescritas no host.** A biblioteca `ModBridge.Voxels` refaz, em cima das primitivas, tudo o que as macros
   faziam — e mais: `VoxelWorker.GatherAsync` (o antigo `mine`, agora cavando túnel/escada quando nada está à vista),
   `ExploreAsync` (`explore`), `ObtainAsync` (`obtain`), `StaircaseAsync` (`staircase`), `TunnelAsync` (novo: L×A),
   `ComeToAsync` (o "vem até mim" que o `follow` não fazia), `GoToAsync` e `BreakAtAsync`; `VoxelScanner` (o antigo
   `scan`) e `VoxelPathfinder` (o `path` que cava e constrói). As ferramentas da IA (`minerar`, `obter`, `procurar`,
   `cavar_escada`) passaram a usar o host, e vieram `cavar_tunel`, `quebrar_bloco` e `vir_ate`.
3. **Lógica de decisão apagada do mod.** Saíram do Java `CompanionMining`, `CompanionExploreTask`,
   `CompanionObtainTask`, `CompanionStaircaseTask`, `CompanionTerrain`, `CompanionTargets` e `CompanionPathBuilder`
   (o `follow` ficou só com a navegação do jogo), além do `scan` e do `allow_build`/`allow_dig` do `path` do jogador.
   As ações aposentadas (`mine`, `explore`, `obtain`, `staircase`, `scan`) continuam no proto (números nunca
   reaproveitados), mas o bridge as recusa antes do jogo: `UNIMPLEMENTED`, "ação aposentada no protocolo 1.8: <dica>"
   (`Requirement::Retired` no `mb-core`); as capacidades `companion.mine` e `companion.explore` não são mais declaradas.

## 4. O que cada camada tem agora

| Camada | Tem | Não tem mais |
| --- | --- | --- |
| **Mod** (Minecraft) | `get_blocks` (`BlockReader`), `break_block` (ferramenta, tempo, durabilidade, drop, regra única de quebra/proteção → `protected`), `walk` (passo, pulo, nado; `stuck`/`unsafe`), `place` com `face`, `craft`, `follow` só com a navegação do jogo; o piloto do jogador (`walk`, `mine_block`, `place`, `path` a pé, `craft`, `smelt`) | Escolher blocos, procurar, cavar túnel/escada, construir caminho |
| **Bridge** | Rota, capacidades (`world.blocks`, `companion.dig`), prazo do `get_blocks` (+2000 ms), validação do limite de células, recusa das aposentadas | Prazo extra do `scan` |
| **SDK** (`ModBridge.Sdk`) | `World.GetBlocksAsync` → `BlockRegion` (divide regiões grandes), `Companions.BreakBlockAsync`, `WalkAsync`, `PlaceAsync(face)`, `CapabilityNames.WorldBlocks`/`CompanionDig`/`Retired` | `MineAsync`, `ExploreAsync`, `ObtainAsync`, `StaircaseAsync`, `Player.ScanAsync`, `MineTargets`, `ExploreTargets`, `allowBuild`/`allowDig` |
| **Host** (`ModBridge.Voxels`) | `VoxelMap`, `VoxelPathfinder`, `VoxelScanner`, `DigPatterns`, `VoxelGame` (vocabulário, cadeia de ferramentas), `VoxelBodies` (parceiro e jogador), `VoxelWorker`, `VoxelJobs` (+ eventos `host.work_finished`/`host.work_progress`) | — |
| **IA** (`ModBridge.Ai`) | `minerar`, `obter`, `procurar`, `cavar_escada`, `cavar_tunel`, `quebrar_bloco`, `vir_ate` (trabalhos do host); `colocar` com `x, y, z, face`; `parar` também para o trabalho do host | Ferramentas que chamavam as macros |

## 5. Como personalizar (sem mexer no mod)

- **Vocabulário** — o que cada palavra significa: `VoxelGame.For(sessão).Vocabulary.Define(chave, nome, blocks, items,
  underground, bestY, aliases)`. Ex.: fazer "pedra" aceitar também ardósia:

  ```csharp
  var jogo = VoxelGame.For(ctx.Session);
  var pedra = jogo.Vocabulary.Define("pedra", "pedra",
      blocks: "minecraft:stone|minecraft:cobblestone|minecraft:deepslate|minecraft:cobbled_deepslate",
      items: "minecraft:cobblestone|minecraft:cobbled_deepslate",
      aliases: ["pedregulho", "stone"]);
  ```

  `VoxelGame.For(sessão)` é o mesmo objeto na sessão inteira: a mudança vale para os scripts, as ferramentas da IA e
  os `VoxelJobs`. O padrão do Minecraft (`MinecraftVoxelGame`) já separa `pedra` (pedra e pedregulho) de `diorito`, `andesito`,
  `granito` e `ardósia`.
- **Formato** — `GatherOptions { Pattern = DigPattern.Tunnel | Staircase | Visible | Auto, Direction, Width, Height,
  Radius, MaxDigStages, MaxDepth }`: "pega 20 pedras num túnel 3x3 para o norte" é
  `new GatherOptions { Pattern = DigPattern.Tunnel, Width = 3, Height = 3, Direction = Facing.North }`.
- **O que pode quebrar** — `VoxelWorker.CanBreak = (célula, bloco) => ...` (além das regras do jogo, que respondem
  `protected`); `AllowDig`/`AllowBuild` ligam e desligam cavar e fazer ponte no caminho.
- **Caminho** — `PathOptions` do `VoxelPathfinder`: `WalkCost`, `DigCost`, `BuildCost`, `WaterCost`, `MaxDrop`,
  `MaxNodes`, `NoBreak`, `CanBreak`.
- **Comportamento inteiro** — herdar `VoxelGame` (`ToolTier`, `EnsureToolAsync`, `CheapBlocks`) ou escrever o seu
  laço com `VoxelMap` + `VoxelScanner` + `VoxelPathfinder` + as primitivas.

## 6. Como um jogo novo se integra

1. **No mod/shim**, só as primitivas: declarar `world.blocks` e responder `get_blocks` (paleta com o ar primeiro,
   `""` para o não carregado, `cells` na ordem `x + size_x*(z + size_z*y)`, `BlockInfo` com as propriedades do jogo);
   declarar `companion.dig` e implementar `break_block` (um bloco, ao alcance, com as regras do jogo e os motivos de
   falha do contrato); `walk` e `place` (com `face`) em `companion.control`/`companion.craft`. Para o jogador, as
   primitivas do piloto (`player.autopilot`).
2. **No host**, uma subclasse de `VoxelGame` com o vocabulário do jogo (ids, tags, palavras em pt-BR e inglês), o nível
   das ferramentas e a cadeia para fabricá-las, e os blocos baratos de ponte; registrar em `VoxelGame.For` pelo nome do
   jogo (hoje: `minecraft`, `mock`; outro nome cai no `VoxelGame` genérico, que já entende as palavras comuns por nome
   de bloco).
3. **Nada mais**: `VoxelWorker`, `VoxelJobs` e as ferramentas da IA funcionam iguais. Jogo que não é de blocos (Skyrim,
   Witcher...) não declara `world.blocks`/`companion.dig` e as ferramentas de mundo somem sozinhas.

## 7. Limites conhecidos

- **O parceiro não funde.** Sem fornalha, ferramentas de ferro ou melhores não saem da cadeia de ferramentas
  (`missing_tool`, "precisa de lingote (fornalha); o parceiro não funde"): dê a ferramenta a ele. Picaretas de madeira
  e pedra ele faz sozinho.
- **O pathfinder só vê o que está carregado.** Regiões não carregadas voltam `""` e contam como "não sei" (nem chão
  nem ar); caminhos longos andam em trechos e replanejam.
- **Leitura tem custo.** Cada `GetBlocks` é um pedido ao jogo (até 32 768 células); o `VoxelMap` guarda seções de 16³
  por ~20 s e o worker carrega só a caixa do trecho.
- **O mock é um modelo simplificado**: chão implícito (`mock:dirt` em y 60–63, `mock:stone` abaixo), a parede de pedra
  com minérios em x = 10, alcance de quebra de 4,5 m no plano, sem física de verdade — serve para testar formato e
  fluxo, não para medir o comportamento no Minecraft.
- O `follow` do jogo não cava nem constrói: quando ele trava, quem resolve é o host (`ComeToAsync`/`vir_ate`; os nativos
  do parceiro já fazem isso sozinhos).
