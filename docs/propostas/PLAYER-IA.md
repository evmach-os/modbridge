# Player IA — exemplo complexo (Minecraft e VRChat) — proposta aprovada

> Decisões do usuário (20/12/2026): o "Ação e reação" (05) vira a versão **simples** e o **Player IA** a versão
> **completa** do mesmo cartão (pasta `05-PlayerIA`, `requiresAi: true`; a galeria agrupa pelo número). O Player IA
> reaproveita TUDO do parceiro (cérebro níveis 1–4, planos e receitas, reflexos/aprendizado, memória, consciência de
> construções), mas **é o próprio jogador**: não espera ordens — começa com um **objetivo** e **pesos** e persegue o
> objetivo, recalculando rotas e pesos. Minecraft: **piloto automático no mod** com os mesmos nomes de habilidade do
> parceiro; objetivo **configurável** (padrão "chegar ao diamante") com pesos editáveis. VRChat: **anfitrião social**.
> Controle humano: **só pelo Studio** (o botão Parar para tudo). Ainda NÃO é nativo — só exemplo, mas completo.
>
> **Nota (protocolo 1.8, [API-PRIMITIVAS.md](API-PRIMITIVAS.md))**: o `scan` e os campos `allow_build`/`allow_dig` do
> `path` abaixo foram aposentados (o `path` é só o caminho a pé); procurar e caminho que cava/constrói são do host
> (`ModBridge.Voxels`). O resto do desenho continua.

## 1. Minecraft — piloto automático do protagonista (protocolo 1.7)

Arquitetura: o **servidor** (mod no servidor) calcula e mexe no inventário; o **cliente** (mod no cliente) dirige o
personagem com teclas/mira como um jogador. O host orquestra pelos dois lados (o bridge roteia por capacidade).

### 1.1 Proto (`proto/modbridge/v1/control.proto` — acrescentar; serviço do jogador ganha `rpc Task`)

```proto
// Protocolo 1.7: piloto automático do protagonista. Capacidades: "player.autopilot" (cliente: walk/mine_block/place/
// eat/collect) e "player.tasks" (servidor: path/craft/smelt/scan).
message PlayerTaskRequest {
  string session = 1;
  oneof action {
    PlayerPath path = 10;          // servidor: caminho do jogador até um alvo (pontos)
    PlayerWalk walk = 11;          // cliente: anda pelos pontos (teclas + mira), pula, nada
    PlayerMineBlock mine_block = 12; // cliente: mira e segura o ataque até quebrar; escolhe a ferramenta da barra
    PlayerPlace place = 13;        // cliente: seleciona o bloco e usa na face (torre/ponte/tocha)
    PlayerEat eat = 14;            // cliente: seleciona comida e segura usar
    PlayerCollect collect = 15;    // cliente: anda por cima dos itens no chão num raio
    CompanionCraft craft = 16;     // servidor: fabrica no inventário do jogador (3x3 exige bancada a até 4 blocos)
    PlayerSmelt smelt = 17;        // servidor: usa a fornalha perto (põe, espera, tira; combustível da mochila)
    PlayerScan scan = 18;          // servidor: procura alvos/lugares (mesma lógica do explore/obter do parceiro)
    PlayerStop stop = 19;          // cliente+servidor: larga tudo, solta as teclas
  }
}
message PlayerPath { Vec3 target = 1; double arrive_m = 2; bool allow_build = 3; bool allow_dig = 4; }
message PlayerWalk { repeated Vec3 points = 1; double arrive_m = 2; bool sprint = 3; }
message PlayerMineBlock { Vec3 position = 1; bool collect = 2; }
message PlayerPlace { Vec3 position = 1; string block = 2; string face = 3; } // face: up|down|north|...|"" = melhor
message PlayerEat { string item = 1; }                                       // vazio = a melhor comida
message PlayerCollect { double radius_m = 1; }
message PlayerSmelt { string item = 1; int32 count = 2; }                   // ex.: raw_iron x3 → iron_ingot
message PlayerScan { string target = 1; double max_distance_m = 2; bool sites = 3; } // alvo como no explore/mine
message PlayerStop {}
```

- Respostas: `CommandReply` com `data` (ex.: `path` → `points`, `reachable`, `length`, `needs_build`; `scan` →
  `blocks` [{position, block}], `sites` [{kind, position, visible, distance}]; `craft`/`smelt` → `crafted`, `missing`).
  As ações longas do cliente (`walk`, `mine_block`, `collect`, `eat`) terminam com o evento **`player.task_finished`**
  (`action`, `success`, `reason`, dados) e informam andamento por **`player.task_progress`**.
- **Consciência**: `scan`, `mine_block` (recusa `protected`) e `path` (cavar/construir) usam o mesmo `canBreak` do
  parceiro (blocos do jogador, de construção, colados em construção, zonas protegidas).
- Caminho no servidor: um "mob sonda" de tamanho de jogador (não adicionado ao mundo) com os custos do parceiro (água
  cara; lava/fogo/dano proibidos); `allow_build`/`allow_dig` devolvem também os passos de construção necessários.

### 1.2 SDK (`ModBridge.Sdk`)

`PlayerApi`: `PathAsync`, `WalkAsync`, `MineBlockAsync`, `PlaceAsync`, `EatAsync`, `CollectAsync`, `CraftAsync`,
`SmeltAsync`, `ScanAsync`, `StopTasksAsync` (capacidades certas por ação); `EventTypes.PlayerTaskProgress/Finished`;
`CapabilityNames.PlayerAutopilot/PlayerTasks`.

## 2. Exemplo Minecraft `host/examples/minecraft/05-PlayerIA` (requiresAi)

- **Habilidades** do jogador com os **mesmos nomes** das do parceiro, montadas sobre o piloto automático: `ir_ate`
  (path → walk; reconsulta no caminho), `minerar` (scan perto → path → mine_block, ferramenta certa), `obter` (cadeia
  completa: scan em anéis 16→64, escada se preciso), `fabricar` (vai até/coloca bancada; craft), `fundir` (fornalha:
  fabrica/coloca se preciso; smelt), `colocar`, `comer`, `coletar`, `procurar`, `cavar_escada`, `esperar`.
- **Receitas** em `Planos/` (as do nativo adaptadas) + `picareta_ferro` (fundir ferro) e `chegar_ao_diamante`.
- **Objetivo e pesos** (opções do manifesto): `objetivo` (choice: `diamante` [padrão], `recursos`, `abrigo`,
  `explorar`, `livre`) + `objetivoTexto` (texto livre que a IA interpreta) + pesos `pesoSeguranca`, `pesoFome`,
  `pesoFerramentas`, `pesoRecursos`, `pesoAbrigo`, `pesoExploracao` (0–10).
- **Sistema de utilidade** ("o que fazer agora"): a cada ciclo (e ao fim de cada plano) calcula a urgência de cada
  necessidade × peso (vida baixa/monstro → segurança; fome → comer; noite sem abrigo → abrigo; falta a ferramenta do
  próximo degrau → ferramentas; objetivo → recursos/exploração) e escolhe; troca de plano quando outra necessidade
  passa a pesar bem mais (histerese). O nível 3 (IA) decide entre empates, interpreta o `objetivoTexto` e compõe planos
  novos; o nível 4 (Refletir) confere e replaneja; os reflexos (nível 1, combate do jogador — os do 05 simples
  promovidos a `Reflexos/` com aprendizado) e o nível 2 (motor) cuidam do perigo.
- Narração no chat (opcional, opção `narrar`) e memória (lugares, lições, progresso entre sessões: "já tenho picareta
  de pedra; faltam 3 ferros").
- LEIAME completo (objetivo, pesos, como funciona, limites).

## 3. Exemplo VRChat `host/examples/vrchat/05-PlayerIA` (requiresAi) — anfitrião social

- Objetivo "conhecer pessoas e manter boas conversas"; pesos `pesoSocial`, `pesoExploracao`, `pesoDescanso`,
  `pesoRespeito` (opções).
- Percepção: jogadores por perto (o que o adaptador VRChat oferece), parâmetros do avatar, **visão** (print da tela +
  modelo de imagem, só quando útil e com intervalo) para "tem gente na frente?", "parede à frente?".
- Habilidades: `andar` (OSC, passos curtos com checagem pela visão), `virar`, `pular`, `falar` (chatbox),
  `gesto`/`emote` (parâmetros), `esperar`, `descansar` (AFK).
- Planos/receitas: `cumprimentar`, `puxar_assunto`, `explorar`, `descansar`; utilidade escolhe; nível 3 conversa;
  nível 4 reflete ("a pessoa saiu", "está ignorando — dar espaço"); memória das pessoas (como o 06 do VRChat).
- 05 simples do VRChat (Assistente de avatar) continua a versão sem IA; LEIAME aponta o completo.

## 4. Quem faz o quê

| Frente | Escopo |
|---|---|
| Protocolo + bridge + SDK | §1.1 e §1.2 (mock simples de cada ação com testes) |
| Mod servidor | `path`, `craft`, `smelt`, `scan`, consciência, eventos |
| Mod cliente | `walk`, `mine_block`, `place`, `eat`, `collect`, `stop`, eventos |
| Exemplo Minecraft | §2 |
| Exemplo VRChat | §3 |
