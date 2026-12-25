# IA 01 — O que estou vendo

A ação **`descrever-tela`** manda à **IA local** (o motor-llm, que roda o modelo nesta máquina) o **print** da
janela do jogo, o **pedido**, o **papel** da IA e o **contexto do jogo**, tudo numa linha:

```csharp
var text = await ctx.Ai().Prompt(question).WithScreen().WithSystem(Role).WithContext().AskOrDefaultAsync(string.Empty, ct);
```

A resposta vai para o log e para o chat do jogo (`[IA] ...`).

| Arquivo | Papel |
| --- | --- |
| `Principal/CheckMotor.cs` | Ao iniciar: diz se a IA está pronta (`ctx.Ai().IsAvailableAsync`) e qual modelo o perfil padrão usa. |
| `Acoes/Assincronas/DescribeScreen.cs` | `[Action("descrever-tela")]` (argumento opcional `pergunta`): print + prompt + system + contexto; resposta no log e no chat. |

O que mostra:

- `ctx.Ai()` com o perfil padrão do manifesto, sem configurar conexão nem modelo no código;
- o pedido fluente: `Prompt` → `WithScreen` → `WithSystem` → `WithContext` → `AskOrDefaultAsync`;
- `AskOrDefaultAsync`: nunca lança por causa da IA (só `OperationCanceledException`); devolve o valor reserva.

Perfis: (seção `ai` do `modbridge.project.json`) **`visao`** (padrão) = `gemma-4-E2B-it` na `gpu:0`, carregado ao
iniciar (`preload`), print de 140 tokens; **`rapido`** = `Qwen3.5-0.8B` na `gpu:1`, com reserva `visao` (não é usado
aqui; fica pronto para você testar com `ctx.Ai("rapido")`).

Capacidades: nenhuma obrigatória. `media.screen` (do bridge) para o print; `player.query`, `world.query`,
`npc.query` para o contexto; `player.chat` para escrever a resposta no chat. Faltou alguma? O pedido segue sem
aquela parte (sem print: o bloco `[Tela]` diz "indisponível").

Sem o motor-llm: a ação avisa "a IA local não respondeu" e o projeto segue rodando; o principal avisa uma vez que
o motor está fechado.

## Como rodar

1. Abra o **EvMachMotorLLM.exe** (bandeja do Windows). Ele carrega o `gemma-4-E2B-it` na primeira placa.
2. Rode o projeto no Studio (galeria → **IA local**) ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/ia/01-OQueEstouVendo`.
3. Execute a ação **descrever-tela** (Studio: painel Ações). O painel **IA → Chamadas** mostra o system, o
   contexto, a miniatura do print e a resposta de cada chamada.

No `mock` não há janela para o print: a IA responde só com o contexto (jogador, aldeão, zumbi...).

Compatível com outros jogos: sim (só usa `ctx.Ai()` e a API genérica; o print vem do bridge e o contexto entra
conforme as capacidades de cada jogo).
