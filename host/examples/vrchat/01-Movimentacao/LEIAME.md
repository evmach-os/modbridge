# VRChat 01 — Movimentação

O avatar **anda num quadrado**: vai para a frente por 2 s, gira 90°, e repete nos 4 lados; no fim de cada volta,
**pula**. Exemplo simples de **ação principal** (`Principal/`).

| Arquivo | Papel |
| --- | --- |
| `Principal/WalkSquare.cs` | A cada 2,5 s faz um passo: anda (`SetMovementAsync` com duração) ou gira (`TurnAsync(90)`); no fim da volta, `JumpAsync`. |

O que mostra:

- movimento com duração: o jogo solta o "analógico" sozinho no fim (se o script parar, o avatar para);
- **olhar só relativo**: no VRChat, `player.look` declara `params["convention"] = "relative-only"` — use
  `Player.TurnAsync(graus)`; `Player.LookAsync(yaw, pitch)` (rotação absoluta) volta `INVALID_ARGUMENT`;
- o passo atual no `ctx.State` (o hot reload continua o quadrado de onde parou);
- `OnStop` soltando o movimento.

Capacidades: `player.movement` (obrigatória); `player.look` (girar) e `player.jump` (pular) são opcionais — sem
elas, o exemplo avisa e segue sem a parte correspondente.

## Como rodar no VRChat

1. Abra o VRChat (no desktop, `--no-vr` funciona) e entre num mundo com espaço livre (ex.: sua Home).
2. **Ative o OSC**: Menu de Ação (tecla **R** no desktop) → **Opções** → **OSC** → **Ativado**. Veja o
   [guia do VRChat](../../../../docs/jogos/vrchat/README.md).
3. Inicie o bridge (o adaptador do VRChat já vem ligado) e rode o projeto no Studio (sessão `vrchat-1`) ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/01-Movimentacao`.

O tamanho do giro depende da calibração do adaptador (o OSC só "segura" o analógico da câmera por um tempo): se
o quadrado sair torto, ajuste `TurnDegrees`.

**Mock:** roda igual (o jogador do mock anda e gira).

Compatível com outros jogos: sim (só `player.movement`, `player.look` relativo e `player.jump`, da API genérica).
