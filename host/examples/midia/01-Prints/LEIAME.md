# Mídia 01 — Prints

Prints da janela do jogo **a cada 10 s** e **a cada morte** (`entity.died`), guardando só os **20 mais
recentes** deste projeto.

| Arquivo | Papel |
| --- | --- |
| `Principal/PeriodicPrints.cs` | A cada `Prints.Interval` pede um print; no início mostra a pasta de mídia (`GetMediaToolsStatusAsync`). |
| `Eventos/entity.died/PrintOnDeath.cs` | `[OnEvent("entity.died")]`: pede um print com o motivo ("zumbi derrubou o jogador"). |
| `Acoes/Assincronas/TakePrint.cs` | `[Action("tirar-print")]` (fila): `CaptureScreenshotAsync`, guarda o caminho em `ctx.State` e apaga os antigos. |
| `Compartilhado/Prints.cs` | Configuração (`WindowTitle`, `Interval`, `KeepLatest`), checagem de capacidade e pausa após falha. |

O que mostra:

- `ctx.Client.Media.CaptureScreenshotAsync(...)` com `ScreenshotOptions` (só o arquivo: `IncludeData = false`);
- retenção própria pelo estado (`ctx.State["prints"]`), que sobrevive ao hot reload;
- degradação suave: sem `media.screen`, ou sem janela para fotografar, o projeto avisa e segue rodando.

Capacidades: `media.screen` (do bridge; sem ela, nenhum print). Opcional: `events.entity` (prints nas mortes).

Para um jogo **sem shim**, ponha parte do título da janela em `Prints.WindowTitle` e rode o bridge com `--mock`
(a sessão `mock-1` serve só de âncora). No mock sem janela, os prints falham com um aviso e o projeto continua.

Privacidade: os prints ficam **só no seu computador**, em `%LOCALAPPDATA%\ModBridge\media\<sessão>\screenshots\`
(ou na pasta de `MODBRIDGE_MEDIA_DIR`). Fora a retenção deste projeto (20 arquivos), o bridge apaga os mais antigos
pelos limites de `bridge.json` → `media` (`max_disk_mb`, `max_age_hours`). Um print pega a janela inteira: cuidado
com chats e dados pessoais visíveis antes de compartilhar. Detalhes em [docs/MIDIA.md](../../../../docs/MIDIA.md).

Compatível com outros jogos: sim (os prints vêm do bridge e funcionam em qualquer janela; as mortes só onde houver `events.entity`)
