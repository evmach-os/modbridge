# VRChat 04 — Guia virtual

Seu avatar vira **guia de passeio**: segue um roteiro de paradas — gira, anda, **narra no chatbox** e faz
**emotes** — e pode ser **pausado e retomado** por um toggle do avatar, ao ficar AFK ou pelo Studio. Exemplo
complexo com **conexão**, **ação assíncrona**, **ações síncronas**, **ação de evento** e código **compartilhado**.

| Arquivo | Papel |
| --- | --- |
| `Conexoes/StartTour.cs` | Confere as capacidades (avisa o que falta) e dispara `passeio`; ao encerrar, solta o movimento. |
| `Acoes/Assincronas/RunTour.cs` | `[Action("passeio", Concurrency = Replace)]`: parada por parada, com a parada atual no `ctx.State`. |
| `Acoes/Sincronas/TogglePause.cs` | `[Action("pausar-retomar")]`: alterna a pausa (ou força com o argumento `pausado`). |
| `Acoes/Sincronas/EndTour.cs` | `[Action("encerrar-passeio")]`: `ctx.Actions.Cancel("passeio")` e volta para a primeira parada. |
| `Eventos/entity.parameters_changed/PauseByParameter.cs` | Toggle `MB_Pausar` → pausa/retoma; `AFK` → pausa (e retoma ao voltar). |
| `Compartilhado/Tour.cs` | O roteiro: `TourStop(título, falas, giro, caminhada, emote, pulo)`. Edite à vontade. |
| `Compartilhado/Guide.cs` | Pausa (um `TaskCompletionSource`), andar em trechos, giro relativo, narração com limite, emote. |

O que mostra:

- **ação assíncrona longa e cancelável**: cada `await` recebe o `ct`; `Concurrency = Replace`, `ctx.Actions.Cancel`;
  `finally` que sempre solta o movimento e volta o emote a 0;
- **pausa sem cancelar**: o passeio espera em `Guide.WaitWhilePausedAsync` e continua da mesma fala;
- **tarefas em paralelo**: o emote (`VRCEmote` = n → espera → 0) toca enquanto o guia narra;
- **chatbox com limite** (1 mensagem a cada 1,5 s) e tempo de leitura entre as falas;
- **olhar só relativo** do VRChat (`Player.TurnAsync`); se o jogo recusar, segue sem girar;
- hot reload: a parada atual fica no `ctx.State` da ação — mude o roteiro, salve e o passeio continua.

Capacidades: `player.movement` (obrigatória). Opcionais: `player.look` (girar), `player.chat` (narração),
`player.jump` e `entity.parameters` (emotes e pausa pelo avatar). Sem elas, o exemplo avisa ao conectar e segue
sem a parte correspondente.

## Como rodar no VRChat

1. **Ative o OSC**: Menu de Ação (tecla **R** no desktop) → **Opções** → **OSC** → **Ativado**. Veja o
   [guia do VRChat](../../../../docs/jogos/vrchat/README.md).
2. Vá para um mundo com espaço livre (o roteiro anda alguns metros e gira) e rode o projeto no Studio (sessão
   `vrchat-1`) ou `dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/04-GuiaVirtual`.
3. **Pausar pelo avatar:** crie no avatar um parâmetro **bool `MB_Pausar`** com um toggle no Expression Menu
   (ou troque `Guide.PauseParameter`). Ligado = pausado.
4. Pelo Studio: "Executar ação" → `pausar-retomar`, `encerrar-passeio` ou `passeio` (argumentos `parada`, `repetir`).

**Mock:** roda igual (o jogador do mock anda, gira e "fala" no chat; emotes só se o mock declarar
`entity.parameters`).

Compatível com outros jogos: sim (só a API genérica; em jogos sem `entity.parameters` não há emotes nem pausa
pelo avatar, e os números de emote/nomes de parâmetros são do VRChat — ajuste em `Tour.cs`/`Guide.cs`).
