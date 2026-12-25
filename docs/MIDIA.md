# ModBridge — Ferramentas de mídia (prints, clipes de áudio e de vídeo)

> Para a IA **entender** o que você fala ou o que se fala no jogo (sem gravar arquivos), veja [AUDIO.md](AUDIO.md).

O bridge sabe **tirar prints**, **gravar clipes do áudio do jogo** e **gravar vídeo** (clipes contínuos e um
**replay buffer** dos últimos segundos). Tudo roda no processo do bridge, só com recursos do Windows, fica
**desligado até alguém pedir** e grava **só no seu computador**. Contrato: [CONTRACTS.md §15](CONTRACTS.md#15-ferramentas-de-mídia-prints-clipes-de-áudio-e-de-vídeo).

## Sumário

1. [Visão geral](#1-visão-geral)
2. [Capacidades](#2-capacidades)
3. [Prints](#3-prints)
4. [Clipes de áudio](#4-clipes-de-áudio)
5. [Clipes de vídeo e replay buffer](#5-clipes-de-vídeo-e-replay-buffer)
6. [Eventos `media.*`](#6-eventos-media)
7. [Pastas, nomes e retenção](#7-pastas-nomes-e-retenção)
8. [Privacidade](#8-privacidade)
9. [Medir a imagem no script (brilho, cor)](#9-medir-a-imagem-no-script-brilho-cor)
10. [Exemplos](#10-exemplos)
11. [Limites](#11-limites)
12. [Solução de problemas](#12-solução-de-problemas)

## 1. Visão geral

| Ferramenta | SDK (`client.Media` / `ctx.Client.Media`) | Saída | Evento |
| --- | --- | --- | --- |
| Print | `CaptureScreenshotAsync`, `CaptureScreenshotPngAsync`, `CaptureScreenshotJpegAsync` | PNG ou JPEG (arquivo e/ou bytes na resposta) | `media.screenshot` |
| Clipes de áudio | `StartAudioClipsAsync`, `StopAudioClipsAsync`, `AudioClipsAsync`, `RecordAudioClipsAsync` | WAV PCM 16 bits | `media.audio_clip` |
| Clipes de vídeo | `StartVideoClipsAsync`, `StopVideoClipsAsync`, `VideoClipsAsync`, `RecordVideoClipsAsync` | MP4 (H.264 + AAC opcional) | `media.video_clip` |
| Replay buffer | `StartVideoClipsAsync` (com `ReplaySeconds`) + `SaveReplayAsync` | MP4 | `media.replay_saved` |
| Estado | `GetMediaToolsStatusAsync` | `MediaToolsStatus` | — |
| Falhas | — | — | `media.error` |

Como funciona por dentro (mb-media): **Windows Graphics Capture** para a tela, **WASAPI process loopback** para o
áudio do jogo, **WIC** para PNG/JPEG e **Media Foundation** para H.264 + AAC em MP4 (com encoder por hardware quando
houver). Há **um** trabalho de clipes de áudio e **um** de vídeo por bridge: `StopAudioClipsAsync` e
`StopVideoClipsAsync` param o que estiver rodando, seja de quem for.

Alvo (prints e vídeo), na ordem de prioridade: a janela do jogo da **sessão**, um **processo** (`ProcessId`), um
**título de janela** (`WindowTitle`, contém, sem diferenciar maiúsculas) ou um **monitor**. Tudo vazio = a janela
da captura de tela ativa, ou a do jogo da única sessão. Para jogos **sem shim**, use o título da janela e rode o
bridge com `--mock` quando precisar do host/Studio (a sessão `mock-1` serve só de âncora; ver
[COMO-RODAR.md §15](COMO-RODAR.md#15-jogos-sem-shim-input-e-captura)).

## 2. Capacidades

| Capacidade | Cobre | Observação |
| --- | --- | --- |
| `media.screen` | prints (e a captura de tela em memória compartilhada) | do bridge; independe do jogo |
| `media.clips` | clipes de áudio, clipes de vídeo e replay | do bridge; **exige Media Foundation com encoder H.264** |

As constantes ficam em `MediaCapabilities` (`Screen`, `Audio`, `Clips`). A sessão traz as capacidades do jogo **e**
as do bridge, então nos scripts basta:

```csharp
if (!ctx.Session.Capabilities.Has(MediaCapabilities.Clips))
{
    ctx.Log.Warn("sem media.clips: o projeto segue sem vídeo.");
    return;
}
```

Sem a capacidade, os RPCs respondem `UNIMPLEMENTED` (`CapabilityMissingException`); com o bridge em `--no-media`,
`UNAVAILABLE` (`ModBridgeUnavailableException`). Os exemplos tratam os dois e seguem rodando.

## 3. Prints

```csharp
// PNG da janela do jogo, salvo na pasta de mídia, com os bytes na resposta (padrão).
var shot = await ctx.Client.Media.CaptureScreenshotPngAsync(ctx.Session, ct: ctx.CancellationToken);
ctx.Log.Info($"{shot.Width}x{shot.Height} → {shot.Path}");

// JPEG reduzido, sem arquivo, para mandar a uma IA.
var small = await ctx.Client.Media.CaptureScreenshotAsync(
    ScreenshotOptions.Jpeg(80) with { Session = ctx.Session.Id, MaxWidth = 768, SaveFile = false });
var base64 = small.ToBase64();   // small.MimeType == "image/jpeg"

// Janela de um jogo sem shim.
var other = await client.Media.CaptureScreenshotAsync(ScreenshotOptions.ForWindow("The Witcher 3"));
```

| `ScreenshotOptions` | Padrão | |
| --- | --- | --- |
| `Format` | `ImageFormat.Png` | `ImageFormat.Jpeg` com `JpegQuality` 1..100 (0 = 85) |
| `MaxWidth` / `MaxHeight` | 0 = tamanho nativo | mantém a proporção |
| `SaveFile` | `true` | grava em `...\screenshots\` e emite `media.screenshot` |
| `IncludeData` | `true` | `ScreenshotResult.Data` com os bytes |

`ScreenshotResult`: `Path`, `Data`, `Width`, `Height`, `Format`, `SizeBytes`, `Timestamp`, `MimeType`,
`Extension`, `ToBase64()`, `ReadBytesAsync()` e os testes `ScreenshotResult.IsPng(...)`/`IsJpeg(...)`. Pelo menos um
de `SaveFile`/`IncludeData` precisa estar ligado.

## 4. Clipes de áudio

Por padrão grava **só o áudio do processo do jogo** (process loopback) em clipes de **duração fixa de 3 s**:

```csharp
await ctx.Client.Media.StartAudioClipsAsync(AudioClipOptions.ForSession(ctx.Session));
// ...
await ctx.Client.Media.StopAudioClipsAsync();
```

Modo **por silêncio**: um clipe por trecho com som. Abre quando o nível passa do limiar, fecha depois de
`SilenceDuration` abaixo dele (ou ao atingir `ClipLength`); guarda ~100 ms antes do início para não cortar a
primeira sílaba; descarta clipes menores que `MinClipLength`. A energia é medida em janelas de 20 ms.

```csharp
var options = AudioClipOptions.SilenceSplit()            // 300 ms abaixo de −45 dB fecha; máx. 15 s; mín. 250 ms
    with { Session = ctx.Session.Id, IncludeData = true };
await ctx.Client.Media.StartAudioClipsAsync(options);
```

| `AudioClipOptions` | Padrão | `SilenceSplit()` |
| --- | --- | --- |
| `Mode` | `AudioClipMode.Fixed` | `AudioClipMode.Silence` |
| `ClipLength` | 3 s (duração de cada clipe) | 15 s (tamanho máximo) |
| `SilenceDuration` | — | 300 ms |
| `SilenceThresholdDb` | — | −45 dBFS |
| `MinClipLength` | — | 250 ms |
| `SystemAudio` | `false` (só o jogo) | `false` |
| `IncludeData` | `false` | `false` |

Cada clipe vira um evento `media.audio_clip`; leia com `e.ToAudioClip()` → `AudioClipInfo` (`Path`, `Duration`,
`Reason` = `fixed` \| `silence` \| `max` \| `stop`, `RmsDb`, `PeakDb`, `SampleRate`, `Channels`, `SizeBytes` e
`Data` com os bytes do WAV quando `IncludeData = true`). Num projeto, é só uma ação de evento:

```csharp
[OnEvent("media.audio_clip")]
public sealed class OnClip : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        if (e.ToAudioClip() is { } clip)
            ctx.Log.Info($"{clip.Duration.TotalSeconds:0.0} s, {clip.RmsDb:0} dB ({clip.Reason})");
        return Task.CompletedTask;
    }
}
```

Num programa próprio, `RecordAudioClipsAsync` assina os eventos **antes** de ligar (não perde o primeiro clipe) e
desliga ao sair do laço:

```csharp
await foreach (var clip in client.Media.RecordAudioClipsAsync(AudioClipOptions.SilenceSplit() with { Session = session.Id }, ct))
    Console.WriteLine(clip);
```

`IncludeData` manda o WAV dentro do evento (≈ 190 KB por segundo de áudio estéreo a 48 kHz): bom para
reconhecimento de fala ou IA sem tocar no disco; deixe desligado se não for usar os bytes.

## 5. Clipes de vídeo e replay buffer

```csharp
// Padrão: até 1280x720, 15 fps, com o áudio do jogo (AAC), clipes contínuos de 10 s e replay dos últimos 30 s.
await ctx.Client.Media.StartVideoClipsAsync(VideoClipOptions.ForSession(ctx.Session));

// Só o replay buffer (nada vai para o disco até salvar).
await ctx.Client.Media.StartVideoClipsAsync(VideoClipOptions.ReplayOnly(30) with { Session = ctx.Session.Id });
var replay = await ctx.Client.Media.SaveReplayAsync(20, "chefe derrotado");   // últimos 20 s → MP4
ctx.Log.Info($"{replay.Duration.TotalSeconds:0} s → {replay.Path}");

await ctx.Client.Media.StopVideoClipsAsync();
```

| `VideoClipOptions` | Padrão | |
| --- | --- | --- |
| `MaxWidth` × `MaxHeight` | 1280 × 720 | máximo 1280 × 720; mantém a proporção |
| `Fps` | 15 | máximo 15 |
| `ClipSeconds` | 10 | 0 = sem clipes contínuos (`ReplayOnly`) |
| `ReplaySeconds` | 30 | 0 = sem replay (`ClipsOnly`) |
| `IncludeAudio` | `true` | o áudio **do jogo** em AAC |
| `BitrateKbps` | 0 = 4000 | |

Valores acima dos limites dão `ArgumentOutOfRangeException` no próprio SDK, antes de chamar o bridge.

O **replay buffer** guarda as amostras **já codificadas** (H.264 com keyframe a cada 1 s + AAC) num anel em memória;
`SaveReplay` remuxa a partir do keyframe mais próximo para MP4, **sem recodificar** — é rápido e não pesa no jogo.
`SaveReplayAsync(0)` salva tudo o que houver. Cada clipe contínuo emite `media.video_clip`; cada replay salvo,
`media.replay_saved` (com `label`). Leia com `e.ToVideoFile()`/`e.ToMediaFile()` → `MediaFileInfo` (`Path`, `Kind`,
`Duration`, `Width`, `Height`, `Fps`, `HasAudio`, `SizeBytes`, `Label`).

## 6. Eventos `media.*`

Vêm do bridge; **sem `session`** quando a fonte é o sistema (alvo por título de janela, monitor ou
`SystemAudio`). O host de projetos entrega esses eventos normalmente (eventos sem sessão passam). Constantes em
`MediaEventTypes`; assine todos com `media.*` (`client.Media.MediaEventsAsync()`).

| Tipo | `data` | Leitura no SDK |
| --- | --- | --- |
| `media.screenshot` | `path`, `width`, `height`, `format`, `size_bytes` | `e.ToMediaFile()` |
| `media.audio_clip` | `path`, `duration_ms`, `reason`, `rms_db`, `peak_db`, `sample_rate`, `channels`, `size_bytes`, `data` (se `include_data`) | `e.ToAudioClip()` |
| `media.video_clip` | `path`, `duration_ms`, `width`, `height`, `fps`, `has_audio`, `size_bytes` | `e.ToVideoFile()` |
| `media.replay_saved` | idem `media.video_clip` + `label` | `e.ToVideoFile()` |
| `media.error` | `tool` (`screenshot` \| `audio_clips` \| `video`), `message` | `e.ToMediaError()` |

## 7. Pastas, nomes e retenção

```
%LOCALAPPDATA%\ModBridge\media\<sessão ou "sistema">\
├── screenshots\   2026-12-19_15-04-05.123.png
├── audio\         2026-12-19_15-04-07.480.wav
├── video\         2026-12-19_15-05-00.000.mp4
└── replay\        2026-12-19_15-06-12.250.mp4
```

- `MODBRIDGE_MEDIA_DIR` muda a raiz (ex.: um disco com mais espaço). `GetMediaToolsStatusAsync()` mostra a pasta em
  uso (`OutputDir`) e o uso de disco (`DiskUsedBytes` / `DiskLimitBytes`).
- Retenção em `bridge.json` (`%LOCALAPPDATA%\ModBridge\bridge.json`, ou em `MODBRIDGE_HOME`):

  ```json
  {
    "media": {
      "max_disk_mb": 2048,
      "max_age_hours": 24
    }
  }
  ```

  Padrões: 2048 MB e 24 h. A limpeza roda ao iniciar, a cada 5 min e quando um arquivo novo passa do limite (apaga
  os mais antigos). **Copie para outra pasta o que quiser guardar.**

## 8. Privacidade

- **Desligado até ser pedido**: nenhuma ferramenta grava nada sozinha; um script ou programa precisa chamá-la.
- **Só o áudio do jogo** por padrão (process loopback do processo da sessão): música, chamadas de voz e outros
  programas ficam de fora. O **áudio do sistema todo** (`SystemAudio = true`) só deve ser usado quando o usuário
  pedir explicitamente — ele pega tudo o que toca no computador. Se o jogo tem chat de voz embutido, as vozes dele
  fazem parte do áudio do jogo.
- **Tudo local**: os arquivos ficam na pasta de mídia do seu computador; nada é enviado para lugar nenhum pelo
  ModBridge. Se um script seu mandar bytes a um serviço (uma IA, por exemplo), isso é decisão do script.
- O replay buffer fica **só na memória** até `SaveReplay`.
- Prints e vídeos pegam a janela inteira: cuidado com chats, nomes de outros jogadores e dados pessoais antes de
  compartilhar.

## 9. Medir a imagem no script (brilho, cor)

Os bytes PNG/JPEG de um print são para **gravar, anexar ou mandar a uma IA** — o SDK não decodifica imagens. Para
medir a imagem dentro do script (tela escura? carregando? cor dominante?), use a captura de tela em memória
compartilhada (`media.screen`) com `ImageStats`, que trabalha direto nos pixels BGRA:

```csharp
var status = await ctx.Client.Media.StartScreenCaptureAsync(ctx.Session, maxWidth: 320, maxHeight: 180, fps: 2);
using var frames = ctx.Client.Media.OpenFrameReader(status);
var frame = await frames.WaitNextAsync(TimeSpan.FromSeconds(2), ctx.CancellationToken);
var stats = ImageStats.FromFrame(frame);
if (stats.IsDark() && stats.IsUniform())
    ctx.Log.Info("tela preta (carregando?)");
ctx.Log.Info(stats.ToString());   // brilho, contraste, cor média, frações escura/clara
```

`ImageStats`: `Brightness` (luma Rec. 709, 0..1), `Contrast` (desvio padrão da luma), `AverageRed/Green/Blue`
(0..255), `DarkFraction`, `BrightFraction`, `IsDark()`, `IsBright()`, `IsUniform()`. Em imagens grandes a
amostragem pula pixels (até ~65 mil amostras). Também há `ImageStats.FromBgra(pixels, largura, altura, stride)`.
Capturar em tamanho pequeno (320x180) basta para essas medidas e custa pouco.

## 10. Exemplos

Projetos completos em [`host/examples/midia/`](../host/examples/midia/) (abra no Studio ou rode com
`--project`); todos conferem as capacidades, rodam em qualquer jogo e, no mock (sem janela), só avisam:

| Projeto | O que faz |
| --- | --- |
| [`01-Prints`](../host/examples/midia/01-Prints/LEIAME.md) | Print a cada 10 s e a cada `entity.died`; guarda só os 20 mais recentes (lista no `ctx.State`). |
| [`02-ClipesDeAudio`](../host/examples/midia/02-ClipesDeAudio/LEIAME.md) | Clipes do áudio do jogo por silêncio; mostra duração e nível; usa os bytes do WAV do evento (`include_data`). |
| [`03-ReplayDeMomentos`](../host/examples/midia/03-ReplayDeMomentos/LEIAME.md) | Replay buffer de 30 s; salva um MP4 em mortes, interação com o companheiro, emote do VRChat (`VRCEmote`) ou "clip" no chat. |

```powershell
dotnet run --project host/src/ModBridge.Host -- --project host/examples/midia/03-ReplayDeMomentos
```

## 11. Limites

- Vídeo: no máximo **1280x720** (mantendo a proporção) e **15 fps**; taxa padrão de 4 Mbit/s.
- Prints: tamanho nativo da janela (reduza com `MaxWidth`/`MaxHeight`).
- Áudio: WAV PCM 16 bits na taxa/canais do dispositivo; clipes por silêncio de 250 ms a 15 s (padrões).
- Um trabalho de clipes de áudio e um de vídeo por vez, no bridge inteiro.
- Replay: o que está no buffer (até `ReplaySeconds`), começando no keyframe mais próximo (≤ 1 s de diferença).
- Só Windows.

## 12. Solução de problemas

| Sintoma | Causa provável | O que fazer |
| --- | --- | --- |
| `CapabilityMissingException` com `media.clips` | Windows sem Media Foundation (edições N/KN) ou sem encoder H.264 | Instale o "Media Feature Pack" do Windows. Os prints (`media.screen`) continuam funcionando. |
| `ModBridgeUnavailableException` em todas as ferramentas | Bridge iniciado com `--no-media` | Reinicie o bridge sem `--no-media`. |
| Print ou vídeo preto | Tela cheia exclusiva, janela minimizada ou protegida contra captura | Use janela ou tela cheia sem bordas; não minimize o jogo. |
| Erro ao fotografar/gravar a sessão `mock-1` | O mock não tem janela | Esperado. Use `WindowTitle` com a janela de verdade. |
| Nenhum clipe de áudio | Jogo em silêncio; limiar alto demais; process loopback indisponível (exige Windows 10 recente ou 11) | Confira se o jogo está tocando som; baixe o limiar (`SilenceSplit(thresholdDb: -55)`); veja `media.error`. |
| `SystemAudio` sem clipes | Sem dispositivo de saída, ou nada tocando (o loopback não entrega pacotes em silêncio) | Conecte/ative um dispositivo de áudio. |
| `SaveReplay` falha ou vem curto | Replay buffer desligado (`ReplaySeconds = 0`) ou recém-ligado | Ligue com `ReplaySeconds > 0` e espere alguns segundos. |
| Arquivos sumindo | Retenção (`max_age_hours` 24 h, `max_disk_mb` 2048 MB) | Aumente os limites em `bridge.json` ou copie os arquivos para outra pasta. |
| `ArgumentOutOfRangeException` ao ligar o vídeo | `Fps` > 15 ou tamanho > 1280x720 | Use valores dentro dos limites (0 = padrão). |

Os erros das ferramentas que acontecem depois de ligadas (ex.: a janela fechou no meio da gravação) chegam como
evento `media.error` — assine-o (`[OnEvent("media.error")]`) para avisar o usuário.
