# IA 02 — NPC que conversa

O jogador escreve no chat e o **NPC mais perto** (até 12 m) responde pela **IA local** — e **lembra** de quem
falou com ele e do que foi dito. Cada NPC tem duas lembranças:

- a **conversa** no motor-llm (`npc-<id>`): o modelo lembra o que já foi dito, e cada fala nova paga só o que é
  novo — mas ela some quando o motor fecha;
- a **memória persistente** do NPC (`ctx.Memory("<nome> (<id>)")`, deste mundo): cada fala vira um episódio sobre
  quem falou, e cada pessoa tem uma **relação** — afinidade de -1 a 1, encontros e notas. Ela sobrevive a tudo.

```csharp
var memoria = ctx.Memory($"{name} ({ShortId(npc.Id)})");               // a memória deste NPC, neste mundo
var result = await ctx.Ai("rapido").Conversation($"npc-{npc.Id}", Persona(name, npc.Type))
    .Prompt($"{who} disse: \"{message}\"")
    .WithMemory(memoria, about: who)                                     // o que ele lembra de quem falou
    .WithGameTools(GameToolset.Empty(ctx.Session).WithMemory(memoria))   // opiniao, anotar, lembrar, guardar_fato
    .SendAsync(ct);
memoria.Remember($"{who} disse \"{message}\"; respondi \"{result.Text}\".", kind: "conversa", about: [who]);
```

Fale "oi, tudo bem?" e depois volte: *"De novo por aqui, Ana?"*. Seja grosseiro e veja o tom mudar — na próxima
sessão, ele ainda lembra.

| Arquivo | Papel |
| --- | --- |
| `Eventos/player.chat/NpcAnswers.cs` | `[OnEvent("player.chat")]`: acha o NPC mais perto de quem escreveu, abre a memória dele, pede a fala à IA (conversa por NPC + `WithMemory` + ferramentas de memória), guarda a fala como lembrança e faz o NPC olhar e falar. Sem IA, frase pronta e a opinião pela regra de palavras. |
| `Acoes/Sincronas/SayHello.cs` | `[Action("dizer-oi")]` (argumento opcional `mensagem`): o jogador escreve no chat — útil no mock, que não tem teclado. |

## A memória do NPC

| O quê | Como | Quem escreve |
| --- | --- | --- |
| Cada fala | episódio `conversa` sobre quem falou (`Remember(..., about: [who])`): *"Ana disse "oi"; respondi "Bom dia!"."* | o script, sempre |
| Encontros | `Met(who)`: uma conversa nova depois de 5 min sem falar com aquele NPC | o script |
| Opinião (afinidade) | `Adjust(who, mudança, motivo)`, de -1 a 1; o motivo vira nota | com IA: **a IA**, pela ferramenta `opiniao` (gentil → sobe; grosseiro → desce); sem IA: a regra de palavras (grosseiro -0,2; gentil +0,1) |
| O que vale lembrar | `anotar`, `guardar_fato` | a IA, quando quiser (ex.: o jogador contou o nome do cachorro) |
| No pedido | `WithMemory(memoria, about: who)` = `Describe`: o que acha da pessoa, os encontros, o resumo, as lembranças que combinam com a mensagem e as recentes | — |

O nome da memória leva o ID (`Aldeão (mock-npc-1)`, `Villager (3f2a1b9c)`): no Minecraft os aldeões sem nome
próprio se chamam todos "Villager", e um não pode lembrar das conversas do outro. Episódios antigos (passando de 300)
viram um resumo feito pelo motor-llm; sem ele, os mais velhos e menos importantes são cortados.

**Arquivos:** `.state/memoria/<mundo>/<nome do NPC>.json` (no mock: `.state/memoria/mock-world/`). Para gravar
tudo num arquivo SQLite (`.state/memoria.db`), troque o manifesto para `"memory": { "storage": "sqlite" }` — a API
é a mesma. No Studio, **IA → Memória** mostra cada NPC, as relações e as conversas, e deixa apagar.

O que mostra:

- `ctx.Ai("rapido")`: escolher o perfil pelo nome (o Studio avisa, com a regra MB0008, se o perfil não existe);
- `Conversation(nome, system)`: histórico no motor, por nome — continua depois de um hot reload;
- `ctx.Memory(nome)`: memória persistente por personagem, `WithMemory(memória, about)` no pedido e as **ferramentas
  de memória** (`opiniao` decide a afinidade);
- `SendAsync` e `result.ToolCalls`: saber se a IA usou uma ferramenta (o log diz se ela mudou a opinião);
- reserva automática: o perfil `rapido` tem `"fallback": ["visao"]`; se o Qwen não estiver disponível (ou não tiver
  ferramentas), o Gemma responde no lugar, sem mudar o script (o painel IA mostra o resultado `fallback`);
- sem IA, o NPC responde do mesmo jeito (frase pronta) e a memória continua sendo escrita.

Perfis: **`rapido`** (padrão) = `Qwen3.5-0.8B` na `gpu:1`, falas de até 60 tokens, temperatura 0,7 (respostas
variadas), reserva `visao`; **`visao`** = `gemma-4-E2B-it` na `gpu:0`, carregado ao iniciar.

Capacidades: `player.query` e `npc.query` (obrigatórias para achar o NPC). Opcionais: `npc.look_at` (olhar para
quem falou), `npc.say` (a fala no jogo; sem ela, só no log), `player.chat` (a ação `dizer-oi`) e `world.query` (a
identidade do mundo; sem ela, a memória fica num mundo padrão do jogo).

Sem o motor-llm: para quem ele ainda não conhece, o NPC responde uma de três frases prontas, em rodízio; para quem
já conhece, uma frase com o nome e o humor ("De novo por aqui, Ana?", "Hmpf. O que você quer agora, Ana?"). A opinião
muda pela regra de palavras e a memória é escrita igual.

## Como rodar

1. Abra o **EvMachMotorLLM.exe**. Com duas placas, o `Qwen3.5-0.8B` vai para a `gpu:1` na primeira fala (ou carregue
   antes no Studio: **IA e modelos** → Carregar).
2. Rode o projeto (galeria → **IA local**, ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/ia/02-NpcQueConversa`).
3. Chegue perto de um NPC e escreva no chat do jogo. No mock, rode a ação **dizer-oi** (o aldeão e o lobo ficam a
   uns 7 m do jogador; mude a `mensagem` para testar gentil × grosseiro). Pare, rode de novo e fale outra vez: ele
   lembra (veja `.state/memoria/mock-world/`).

Compatível com outros jogos: sim (só usa a API genérica — chat, lista de NPCs, olhar e falar — e a memória; o raio de
12 m pode ser ajustado em `NpcAnswers.TalkRadius`).
