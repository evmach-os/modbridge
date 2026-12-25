# VRChat 02 — Chatbox

**Mensagens de status no chatbox** (o balão de texto acima do avatar): a cada 8 s, um item diferente — o
**relógio**, o **tempo online** e **frases em rodízio**. Exemplo simples de **ações síncronas** (`Acoes/Sincronas/`)
com código **compartilhado**.

| Arquivo | Papel |
| --- | --- |
| `Principal/StatusRotation.cs` | Marca o início, roda o próximo item a cada 8 s (`ctx.Actions.Run`) e chama `Chatbox.Flush` a cada tick. |
| `Acoes/Sincronas/ShowClock.cs` | `[Action("mostrar-relogio")]`: "Agora são 21:37" (argumento opcional `prefixo`). |
| `Acoes/Sincronas/ShowUptime.cs` | `[Action("mostrar-tempo-online")]`: "Online há 1 h 05 min". |
| `Acoes/Sincronas/NextPhrase.cs` | `[Action("proxima-frase")]`: a próxima frase da lista (ou o argumento `frase`). |
| `Compartilhado/Chatbox.cs` | Fila de uma mensagem só, com **limite de 1 mensagem a cada 1,5 s**, corte em 144 caracteres / 9 linhas. |
| `Compartilhado/StatusClock.cs` | Início do projeto e formatação de durações. |

O que mostra:

- `Player.ChatAsync` no VRChat escreve no **chatbox** (`/chatbox/input`, envio imediato) — não é um chat de
  comandos;
- **limite do VRChat**: mensagens rápidas demais são descartadas (e o chatbox pode ficar bloqueado por um tempo).
  `Chatbox.Post` só agenda; o envio sai do `Flush`, no máximo uma vez a cada 1,5 s, e a mensagem mais nova
  substitui a que ainda não saiu;
- ações síncronas: sem `await`, chamadas ao jogo com `ctx.Fire` (erros vão para o log);
- todas as ações funcionam pelo botão **"Executar ação"** do Studio (aperte várias vezes seguidas e veja o limite
  agir: só a última sai).

Capacidades: `player.chat` (sem ela, as mensagens só aparecem no log).

## Como rodar no VRChat

1. Abra o VRChat e **ative o OSC**: Menu de Ação (tecla **R** no desktop) → **Opções** → **OSC** → **Ativado**.
   Veja o [guia do VRChat](../../../../docs/jogos/vrchat/README.md).
2. Inicie o bridge e rode o projeto no Studio (sessão `vrchat-1`) ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/02-Chatbox`.
3. O chatbox aparece acima do seu avatar para quem está perto (e para você, olhando num espelho). Ele precisa
   estar ligado nas opções do VRChat (Chatbox ligado, que é o padrão).

**Mock:** roda igual (as mensagens viram eventos `player.chat` no mock).

Compatível com outros jogos: sim (`player.chat` é genérico; em outros jogos as mensagens vão para o chat normal —
o limite de 1,5 s continua valendo, o que também evita spam).
