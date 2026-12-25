# VRChat 05 — Assistente de avatar

Um **assistente** que acompanha o que você faz no VRChat e reage: uma **máquina de estados** (ativo, ocioso,
ausente, sentado, desligado) alimentada pelos **parâmetros do avatar** e pela **velocidade** do jogador, com
**chatbox**, **emotes temporizados**, **detecção de AFK** e — se o bridge tiver captura de tela — um olhar na tela
para comentar **"está escuro aqui"**. Exemplo complexo que usa todas as pastas.

Versão **completa**, com IA: [05-PlayerIA](../05-PlayerIA/LEIAME.md) — o Player IA (anfitrião social), que é o próprio jogador e persegue um objetivo sozinho.

| Arquivo | Papel |
| --- | --- |
| `Principal/AvatarAssistant.cs` | A cada 1 s lê o jogador (velocidade, AFK, Seated) e reavalia o modo; emotes quando ocioso; `observar-ambiente` a cada 60 s; `Chatbox.Flush`. |
| `Eventos/entity.parameters_changed/ParameterWatcher.cs` | `MB_Assistente` liga/desliga; `AFK` → ausente; `Seated` → sentado; outros parâmetros = atividade. |
| `Acoes/Assincronas/TimedEmote.cs` | `[Action("emote", Concurrency = Queue)]`: `VRCEmote` = n por alguns segundos (argumentos `numero`, `segundos`). |
| `Acoes/Assincronas/LookAround.cs` | `[Action("observar-ambiente", Concurrency = Skip)]`: brilho médio da tela → comentário no chatbox. |
| `Conexoes/Greeting.cs` | Boas-vindas + aceno ao conectar; desliga a captura de tela ao sair (se foi ele que ligou). |
| `Compartilhado/Assistant.cs` | A máquina de estados (com prioridades) — cada entrada devolve a mudança de modo. |
| `Compartilhado/Reactions.cs` | O que fazer em cada mudança (mensagem + emote). |
| `Compartilhado/Chatbox.cs` | Chatbox com limite (1 mensagem a cada 1,5 s). |
| `Compartilhado/Vision.cs` | Captura sob demanda (320×180), `FrameReader` e luminância média dos pixels. |

Modos e reações:

| Modo | Quando | Reação |
| --- | --- | --- |
| ativo | atividade recente (andou, mexeu em gestos/toggles, falou) | "De volta à ação!" / "Voltei!" + aceno |
| ocioso | 30 s sem atividade | "Só observando por aqui..." e um emote a cada 40 s |
| ausente | `AFK` ligado | "Volto já! (AFK)" |
| sentado | `Seated` ligado | "Sentado e confortável." |
| desligado | toggle `MB_Assistente` desligado | "Assistente desligado." (ligar de novo: "Assistente ligado!" + comemorar) |

O que mostra:

- máquina de estados compartilhada entre componentes (com `lock`), com entradas de **eventos** e de **sondagem**;
- leitura de parâmetros do jogador: `EntityState.TryGetParameter<bool>(...)`, com `extra` como reserva (no VRChat,
  parâmetros só de leitura, como `AFK`, podem vir em `extra`);
- `World.SetEntityParametersAsync` com **dicionário**, emote em **fila** (`Concurrency = Queue`) e volta a 0 no
  `finally`;
- **visão sem API de mundo**: `media.screen` + `FrameReader` + conta de luminância; sem a capacidade, **degrada**
  (só avisa uma vez);
- chatbox com limite, como no exemplo 02.

Capacidades: nenhuma é obrigatória. `player.chat` (mensagens), `player.query` (velocidade/AFK), `entity.parameters`
(emotes, AFK/Seated pelo evento, toggle) e `media.screen` (iluminação) — o que faltar, o exemplo avisa ao começar
e segue sem.

## Como rodar no VRChat

1. **Ative o OSC**: Menu de Ação (tecla **R** no desktop) → **Opções** → **OSC** → **Ativado**. Veja o
   [guia do VRChat](../../../../docs/jogos/vrchat/README.md).
2. Inicie o bridge **com captura de tela** (sem `--no-media`) para o comentário de iluminação; ele captura a
   janela do VRChat (processo da sessão).
3. Rode o projeto no Studio (sessão `vrchat-1`) ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/05-AssistenteDeAvatar`.
4. Opcional: crie no avatar um parâmetro **bool `MB_Assistente`** (toggle no Expression Menu, ligado por padrão)
   para ligar/desligar o assistente pelo menu.
5. Teste: fique parado 30 s (ocioso), sente numa cadeira (sentado), entre num lugar escuro (comentário de
   iluminação em até 60 s), ou rode `observar-ambiente` pelo Studio.

**Mock:** roda igual (o bridge de teste sobe com `--no-media`, então sem comentário de iluminação; emotes só se o
mock declarar `entity.parameters`).

Compatível com outros jogos: sim (só a API genérica; `AFK`, `Seated`, `VRCEmote` e `MB_Assistente` são nomes do
VRChat — em outro jogo, troque as constantes de `Assistant.cs`; a parte de movimento e de tela funciona em
qualquer jogo).
