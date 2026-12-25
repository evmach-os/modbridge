# IA 04 — Companheiro com cérebro

A companheira **Lia** segue o jogador e tem um **cérebro** (`Cerebros/Lia.cs`): a cada 5 s — e na hora em que o
jogador escreve no chat ou interage com ela — ela **vê a tela**, lê o **contexto do jogo** e a **memória**, decide e
**age** com as **ferramentas de companheiro** (seguir, parar, andar até, olhar, falar) e as **de memória** (anotar,
lembrar, guardar fato, opinião). A conversa continua entre um ciclo e outro — e o que importa fica na memória, que
sobrevive ao motor fechado, ao jogo e ao PC desligado.

Combine algo com ela ("amanhã a gente volta na mina, tá?") ou mostre um lugar ("aqui é a nossa casa"): ela anota.
Dias depois, "o que a gente combinou?" ou "vamos pra casa" — ela lembra e vai.

| Arquivo | Papel |
| --- | --- |
| `Principal/CallLia.cs` | Chama (ou reaproveita depois de um hot reload) a Lia, manda seguir o dono e grava o ID em `LiaState`; guarda o nome do jogador e conta um encontro na memória. Ao parar o projeto, ela vai embora. |
| `Compartilhado/LiaState.cs` | O ID da Lia e o nome do jogador, compartilhados entre o principal e o cérebro (com `lock`), e `LiaState.Memory(ctx)` = `ctx.Memory("Lia")`. |
| `Cerebros/Lia.cs` | `[Brain("lia", EveryMs = 5000, WakeOn = [...])]`, `Lia : Brain` (decisão = a fala): percepção com memória, ferramentas de companheiro e de memória, ação (fala + lembrança da conversa) e reserva. |
| `Acoes/Sincronas/WakeLia.cs` | `[Action("acordar-lia")]`: `ctx.Brains.Wake("lia")` — um ciclo agora, fora do ritmo. |

O ciclo do cérebro (o ModBridge roda sozinho):

1. `ShouldThink` — sem Lia na sessão, pula o ciclo;
2. `Perceive` — `p.Context(GameContext.Default | GameContext.Companions)` + a nota **"Memória de Lia"**
   (`memória.Describe(about: jogador, query: o que ele disse)`: o resumo, os fatos — lugares —, o que ela acha dele
   e as lembranças ligadas à mensagem) + `Conversation()` + o prompt do gatilho (chat, interação ou o timer) +
   `p.Screen()` quando alguém fala com ela e a cada 3 ciclos do timer (cada print fica no histórico da conversa; um
   a cada 5 s deixaria tudo mais lento);
3. a IA decide — com as ferramentas de `Tools(ctx)` =
   `GameToolset.ForCompanion(ctx.Session, id).WithMemory(LiaState.Memory(ctx))`;
4. `ActAsync` — a Lia fala o texto final (`"-"` = ficar quieta) e a conversa vira lembrança
   (*"Pedro disse "..."; respondi "..."."*).

## A memória da Lia

`ctx.Memory("Lia")` — **por mundo** (o save do singleplayer, ou o servidor; no mock, `mock-world`). Arquivo:
`.state/memoria/<mundo>/Lia.json`. Ela guarda:

| O quê | Quem escreve |
| --- | --- |
| Cada conversa no chat (episódio sobre o jogador) | o cérebro, no `ActAsync`, sempre |
| Combinados, planos, gostos (`anotar`) | a IA, quando acha que vale lembrar |
| Lugares (`guardar_fato`, chave `lugar:<nome>`, valor com a posição do contexto) | a IA, quando o jogador mostra um lugar |
| A opinião sobre o jogador (`opiniao`, de -0,3 a 0,3 por vez) | a IA, quando ele é gentil ou grosseiro |
| Encontros (um por execução do projeto) | `CallLia`, ao começar |

Para "vamos pra casa", a IA vê o fato `lugar:casa` na memória e chama `andar_ate` com a posição. Passando de 300
episódios, os mais velhos viram um resumo feito pelo motor-llm (sem ele, são cortados). Para gravar num arquivo SQLite
(`.state/memoria.db`), troque o manifesto para `"memory": { "storage": "sqlite" }`. No Studio, **IA → Memória**
mostra e deixa apagar fatos, episódios e a relação.

O que mostra:

- um componente **cérebro**: pasta `Cerebros/`, `[Brain]`, `SystemPrompt`, `Perceive`, `ActAsync`, `Fallback`;
- **memória num cérebro**: o `Describe` no `Perceive` (o mesmo texto de `WithMemory` num pedido avulso), as
  ferramentas de memória junto com as do jogo e a conversa guardada no `ActAsync`;
- **sem fila**: chat que chega enquanto ela pensa cancela a chamada e vira o próximo ciclo (o mais recente vale);
- **ferramentas de jogo**: só entram as que a sessão tem; erro do jogo vira resultado (`"erro: ..."`) para a IA;
- `ctx.Brains` (acordar), e o painel **IA → Cérebros** do Studio (iniciar, parar, acordar, "só registrar").

Perfis: **`visao`** (padrão, o do cérebro) = `gemma-4-E2B-it` na `gpu:0`, carregado ao iniciar, print de 140
tokens, até 120 tokens de resposta; **`rapido`** = `Qwen3.5-0.8B` na `gpu:1`, reserva `visao` (não usado aqui:
troque com `[Brain("lia", Profile = "rapido", ...)]` e tire o `Screen()`, porque ele não enxerga imagem).

Capacidades: `companion.spawn` (obrigatória). `companion.control` (seguir, falar e as ferramentas),
`events.companion` (interação), `player.chat` (chat); `media.screen` para o print; `player.query` (o nome do jogador
na memória), `world.query` (o mundo da memória e o contexto), `npc.query` para o contexto.

Sem o motor-llm: no chat e na interação a Lia responde uma de três frases prontas (o `Fallback`); nos ciclos do
timer, nada. Ela continua seguindo o jogador, e as conversas continuam sendo guardadas na memória (só a IA anota
combinados e lugares).

## Como rodar

1. Abra o **EvMachMotorLLM.exe** (o `gemma-4-E2B-it` tem visão e ferramentas).
2. Rode o projeto (galeria → **IA local**, ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/ia/04-CompanheiroComCerebro`).
3. Escreva no chat ("Lia, para aí!", "vem comigo", "aqui é a nossa casa", "amanhã a gente volta na mina") ou
   interaja com ela. No mock: ação **acordar-lia**, ou `Player.UseItem` olhando para ela.
4. No Studio, o painel **IA → Chamadas** mostra cada ciclo (print, contexto, memória, ferramentas chamadas e a
   fala); em **IA → Cérebros**, ligue "só registrar" para ela decidir sem agir; em **IA → Memória**, o que ela lembra.

Compatível com outros jogos: sim (só usa a API genérica de companheiro, as ferramentas de jogo e de memória, que se
ajustam às capacidades de cada sessão; o ritmo de 5 s está no `[Brain]`).
