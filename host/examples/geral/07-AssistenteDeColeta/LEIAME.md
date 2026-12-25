# 07 — Assistente de coleta

Um companheiro que **coleta itens e entrega ao jogador**, com dois modos alternados pela interação.

| Arquivo | Papel |
| --- | --- |
| `Principal/Assistant.cs` | Chama o assistente; no modo "coletar", roda `coletar` a cada 3 s; no modo "seguir", segue o jogador. Guarda o modo no `ctx.State`. |
| `Acoes/Assincronas/CollectNearestItem.cs` | `[Action("coletar", Concurrency = Skip)]`: pega o item mais próximo, espera terminar, entrega e espera de novo. |
| `Eventos/companion.interact/ToggleMode.cs` | Interagir com o assistente alterna seguir/coletar (e cancela a coleta em andamento). |
| `Eventos/companion.action_finished/ActionFinished.cs` | Avisa o compartilhado que uma ação do companheiro terminou. |
| `Compartilhado/Collector.cs` | Modo, ID do assistente e `Expect(...)`/`WaitAsync(...)`: esperar um evento dentro de uma ação assíncrona. |

O que mostra:

- **esperar um evento do jogo dentro de uma ação assíncrona** (registrar a espera antes de mandar o comando);
- `Concurrency = Skip` para não empilhar execuções;
- estado compartilhado entre componentes e a cópia no `ctx.State` para sobreviver ao hot reload;
- tratamento de "nada a fazer" (sem itens por perto) sem virar erro.

Capacidades: `companion.spawn` + `companion.control` (obrigatórias) e `events.companion` (troca de modo e fim
das ações; sem ela, a coleta espera o tempo-limite).

No mock, há uma maçã e um graveto no chão perto do jogador: o assistente pega os dois e entrega.
