# Mídia 02 — Clipes de áudio

Grava o **áudio do jogo** em clipes separados por **silêncio** e mostra, para cada clipe, a duração, o nível (RMS e
pico em dBFS) e por que ele fechou. Os bytes do WAV vêm **dentro do evento** (`include_data`).

| Arquivo | Papel |
| --- | --- |
| `Conexoes/AudioClipsSetup.cs` | Ao conectar: `StartAudioClipsAsync(AudioClipOptions.SilenceSplit() with { Session = ..., IncludeData = true })`. Ao encerrar: `StopAudioClipsAsync`. |
| `Eventos/media.audio_clip/OnAudioClip.cs` | `[OnEvent("media.audio_clip")]`: `e.ToAudioClip()` → duração, nível, motivo; com bytes, analisa o WAV sem ler o disco. |
| `Eventos/media.error/OnMediaError.cs` | `[OnEvent("media.error")]`: avisa quando os clipes de áudio falham. |
| `Compartilhado/Wav.cs` | Leitura mínima de WAV PCM 16 bits (cabeçalho + nível RMS das amostras). |

O que mostra:

- clipes por silêncio: um clipe por trecho com som, fechado depois de 300 ms abaixo de −45 dB (ou aos 15 s);
  trechos menores que 250 ms são descartados; ~100 ms antes do início entram no clipe (não corta a 1ª sílaba);
- eventos do bridge (`media.*`) chegando em handlers como qualquer evento do jogo;
- `include_data`: `clip.Data` traz o WAV inteiro (bom para reconhecimento de fala ou IA sem tocar no disco).
  Custa banda (≈ 190 KB por segundo de áudio estéreo a 48 kHz): ligue só quando for usar os bytes.

Capacidades: `media.clips` (do bridge; exige Media Foundation no Windows). Sem ela, o projeto avisa e segue.

Para um jogo **sem shim**, ponha o nome do processo (sem `.exe`) em `AudioClipsSetup.ProcessName` e rode o bridge com
`--mock`. No mock (sem processo com áudio), ligar os clipes falha com um aviso e o projeto continua.

Privacidade: por padrão só o áudio **do processo do jogo** é gravado (process loopback do Windows) — música,
chamadas de voz e outros programas ficam de fora. O áudio do sistema todo (`SystemAudio = true`) só deve ser ligado
quando o usuário pedir explicitamente. Os WAV ficam **só no seu computador**, em
`%LOCALAPPDATA%\ModBridge\media\<sessão>\audio\` (ou `MODBRIDGE_MEDIA_DIR`), apagados pela retenção do bridge
(`bridge.json` → `media`: `max_disk_mb`, `max_age_hours`). Se o jogo tem chat de voz embutido, as vozes dele fazem
parte do áudio do jogo. Detalhes em [docs/MIDIA.md](../../../../docs/MIDIA.md).

Compatível com outros jogos: sim (o áudio vem do processo do jogo pelo bridge; jogos sem shim usam `ProcessName`)
