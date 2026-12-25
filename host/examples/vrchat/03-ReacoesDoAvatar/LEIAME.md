# VRChat 03 — Reações do avatar

O script **reage aos parâmetros do avatar**: quando você fica **AFK**, escreve "Volto já! (AFK)" no chatbox (e
"Voltei!" na volta); quando um **toggle seu** do avatar muda, toca um **emote**. Exemplo simples de **ação de
evento** (`Eventos/entity.parameters_changed/`) com uma **conexão** que lista os parâmetros.

| Arquivo | Papel |
| --- | --- |
| `Eventos/entity.parameters_changed/AvatarReactions.cs` | `[OnEvent("entity.parameters_changed")]`: AFK → chatbox; `MB_Acenar` → emote. |
| `Conexoes/ListParameters.cs` | Ao conectar: confere `entity.parameters` e lista os parâmetros do avatar (`EntityState.GetParameters()`). |
| `Compartilhado/Avatar.cs` | Nomes dos parâmetros, chatbox com limite (1 mensagem a cada 1,5 s) e emote (`VRCEmote` = n → espera → 0). |

O que mostra:

- o **evento `entity.parameters_changed`** (protocolo 1.2): `e.ChangedParameters`, `e.TryGetChangedParameter<bool>(...)`,
  `e.GetChangedParameter(nome, padrão)`;
- **ajustar parâmetros**: `World.SetEntityParameterAsync("VRCEmote", 1)` (a sobrecarga tipada) e a volta a 0 num
  `finally`, mesmo se o projeto parar no meio;
- trabalho demorado fora da fila de eventos: o emote roda com `ctx.Fire(...)`;
- ignorar as mudanças que o próprio script causou (`VRCEmote`), para não reagir a si mesmo.

Capacidades: `entity.parameters` (sem ela o evento não chega: o exemplo avisa ao conectar). Opcionais:
`player.chat` (chatbox), `player.query` (listar os parâmetros) e, sem `entity.parameters`, `npc.animation`
(emote por `PlayAnimation` com `"emote:<n>"`).

## Como rodar no VRChat

1. **Ative o OSC**: Menu de Ação (tecla **R** no desktop) → **Opções** → **OSC** → **Ativado**. Veja o
   [guia do VRChat](../../../../docs/jogos/vrchat/README.md).
2. Inicie o bridge e rode o projeto no Studio (sessão `vrchat-1`) ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/03-ReacoesDoAvatar`.
3. **AFK:** o parâmetro `AFK` é do próprio VRChat — liga quando o jogo marca você como ausente (no VR, ao tirar o
   headset; no desktop, depende das opções de AFK do VRChat).
4. **Toggle:** crie no seu avatar (Unity, VRChat SDK) um parâmetro **bool `MB_Acenar`** com um toggle no
   Expression Menu — ou troque `Avatar.ToggleParameter` pelo nome de um toggle que o avatar já tenha (veja a lista
   no log ao conectar). Ligou → acena (emote 1); desligou → comemora (emote 4).
5. Os números dos emotes (`VRCEmote`) dependem do avatar; nos avatares padrão: 1 acenar, 2 aplaudir, 3 apontar,
   4 comemorar, 5 dançar.

**Mock:** compila e conecta; os eventos só chegam quando alguém muda parâmetros no mock (ex.:
`World.SetEntityParameters` de outro script).

Compatível com outros jogos: sim (só a API genérica: `entity.parameters`, `player.chat`; os nomes `AFK`,
`VRCEmote` e `MB_Acenar` são do VRChat — em outro jogo, troque as constantes de `Avatar.cs`).
