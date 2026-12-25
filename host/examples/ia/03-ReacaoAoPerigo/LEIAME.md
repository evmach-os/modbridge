# IA 03 — Reação ao perigo

Quando o **jogador leva dano** (`entity.damaged`), a **IA local** decide a reação — **fugir**, **lutar** ou
**ignorar** — olhando o contexto do jogo (vida, quem está por perto, o que aconteceu há pouco). A resposta não é
texto solto: é um objeto C# (`Reacao`), porque o motor só deixa o modelo escrever JSON no esquema do tipo.

```csharp
var reaction = await ctx.Ai()
    .Prompt($"Você levou {amount:0.#} de dano (causa: {cause}{from}). Fugir, lutar ou ignorar?")
    .WithContext(GameContext.Player | GameContext.Nearby | GameContext.RecentEvents)
    .DecideOrDefaultAsync(Reacao.ByRule(health, attacker is not null), ct);
```

| Arquivo | Papel |
| --- | --- |
| `Eventos/entity.damaged/ReactToDanger.cs` | `[OnEvent("entity.damaged")]`: só o jogador local, no máximo uma decisão a cada 2 s; decide e reage. |
| `Compartilhado/Reacao.cs` | `enum Escolha { Fugir, Lutar, Ignorar }`, `record Reacao(Escolha, Motivo)` e a regra simples `ByRule` (sem IA). |

O que mostra:

- `DecideOrDefaultAsync<T>`: decisão tipada (enum + texto) com um valor reserva que nunca lança;
- `WithContext(partes)`: escolher quais partes do contexto do jogo entram (`GameContext` é uma lista de bandeiras);
- `AppendSystem`: somar instruções ao system do perfil;
- `"timeoutMs": 5000` no perfil `visao`: reação que demora mais que isso vira reserva (a regra).

Perfis: **`visao`** (padrão) = `gemma-4-E2B-it` na `gpu:0`, carregado ao iniciar, temperatura 0 (decisões estáveis),
até 80 tokens, 5 s de limite; **`rapido`** = `Qwen3.5-0.8B` (não usado aqui). Por que o Gemma, e não o "rápido": medido
no jogo, com o contexto (~500 tokens) o Gemma decide em ~1 s; o Qwen3.5-0.8B do motor-llm processa o prompt a ~100
tokens/s e levou ~9 s (estourando os 5 s). O Qwen só é rápido com prompts curtos (veja o exemplo 02).

Capacidades: `player.query` (obrigatória) e `events.entity` (para receber o dano). Agir: `player.look`,
`player.movement` (fugir), `player.attack` (lutar). Contexto: `npc.query` e `world.query`, se houver.

Sem o motor-llm: vale a regra simples — vida abaixo de 40 % foge, se alguém bateu luta, senão ignora — com um aviso
no log (no máximo um por minuto).

## Como rodar

1. Abra o **EvMachMotorLLM.exe**.
2. Rode o projeto (galeria → **IA local**, ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/ia/03-ReacaoAoPerigo`).
3. Leve dano: no jogo, de um mob hostil ou de uma queda; no mock, chegue perto do **Zumbi** (ele ataca). Cada
   reação aparece no log com o motivo, e a chamada no painel **IA → Chamadas** (com o JSON devolvido).

Compatível com outros jogos: sim (só usa a API genérica e o evento `entity.damaged`; o limite de 40 % de vida e a
fuga de 2 s podem ser ajustados em `Reacao.ByRule` e `ReactToDanger`).
