# Mídia 03 — Replay de momentos

Liga um **replay buffer de 30 s** do jogo (vídeo até 1280x720 a 15 fps, com o áudio do jogo) e salva um **MP4 dos
últimos 20 s** quando algo marcante acontece:

- uma morte (`entity.died`);
- uma interação com o companheiro (`companion.interact`);
- um emote do VRChat (`entity.parameters_changed` com `VRCEmote` > 0);
- alguém escreve "clip" no chat (`player.chat`).

| Arquivo | Papel |
| --- | --- |
| `Conexoes/ReplaySetup.cs` | Ao conectar: `StartVideoClipsAsync(VideoClipOptions.ReplayOnly(30) with { Session = ... })`. Ao encerrar: `StopVideoClipsAsync`. |
| `Acoes/Assincronas/SaveMoment.cs` | `[Action("salvar-momento")]` (Skip): espera 3 s, `SaveReplayAsync(20, motivo)` e guarda o histórico no estado. |
| `Eventos/entity.died/OnDeath.cs` | Morte → momento. |
| `Eventos/companion.interact/OnCompanion.cs` | Interação com o companheiro → momento. |
| `Eventos/entity.parameters_changed/OnEmote.cs` | `VRCEmote` > 0 → momento. |
| `Eventos/player.chat/OnChatClip.cs` | "clip" no chat → momento. |
| `Eventos/media.error/OnVideoError.cs` | Avisa quando a gravação de vídeo falha. |
| `Compartilhado/Moments.cs` | Configuração (`WindowTitle`, `ReplaySeconds`, `SaveSeconds`, `AfterEvent`, `Cooldown`) e `Trigger(...)`. |

O que mostra:

- replay buffer: o bridge guarda os últimos segundos **já codificados** em memória e `SaveReplay` só remuxa para
  MP4 (sem recodificar), então salvar é rápido e não pesa no jogo;
- vários eventos diferentes levando à mesma ação, com `Cooldown` para não gerar um vídeo por morte numa batalha;
- o mesmo projeto roda em qualquer jogo: os eventos que o jogo não tem simplesmente não chegam.

Capacidades: `media.clips` (do bridge; exige Media Foundation com encoder H.264 no Windows). Sem ela, o projeto avisa
e segue sem replay. Eventos opcionais: `events.entity` (mortes e chat), `events.companion`, `entity.parameters`
(VRChat).

Para um jogo **sem shim**, ponha parte do título da janela em `Moments.WindowTitle` e rode o bridge com `--mock`. No
mock (sem janela), ligar o replay falha com um aviso e o projeto continua. Teste o salvamento manual pelo botão
"Executar ação" do Studio (`salvar-momento`).

Privacidade: o replay fica **só na memória** até um momento ser salvo; os MP4 ficam **só no seu computador**, em
`%LOCALAPPDATA%\ModBridge\media\<sessão>\replay\` (ou `MODBRIDGE_MEDIA_DIR`), apagados pela retenção do bridge
(`bridge.json` → `media`: `max_disk_mb`, `max_age_hours`). O vídeo inclui o **áudio do jogo** (não o do sistema);
desligue com `IncludeAudio = false` em `Moments.Options`. Cuidado com chats e nomes de outros jogadores antes de
publicar um vídeo. Detalhes em [docs/MIDIA.md](../../../../docs/MIDIA.md).

Compatível com outros jogos: sim (o vídeo vem do bridge; cada gatilho só dispara nos jogos que têm o evento — o emote é do VRChat)
