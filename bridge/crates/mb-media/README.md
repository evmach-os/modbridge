# mb-media

Parte **universal** do ModBridge: funciona com qualquer jogo, sem shim, e é a primeira coisa a
testar num jogo novo.

| Recurso | Tecnologia | Capacidade |
| --- | --- | --- |
| Teclado virtual | `SendInput` com scan codes (`KEYEVENTF_SCANCODE`) e texto Unicode | `input.keyboard` |
| Mouse virtual | `SendInput` (relativo, absoluto na área de trabalho virtual, botões, roda) | `input.mouse` |
| Controle Xbox 360 virtual | driver ViGEmBus via `vigem-client` (até 4 controles) | `input.gamepad` |
| Captura de tela | Windows Graphics Capture + Direct3D 11 → `Local\ModBridge.Frames` | `media.screen` |
| Captura de áudio | WASAPI loopback (dispositivo padrão ou só um processo) → `Local\ModBridge.Audio` | `media.audio` |
| Prints (PNG/JPEG) | WGC + WIC → bytes e/ou arquivo + evento `media.screenshot` | `media.screen` |
| Clipes de áudio (WAV) | WASAPI process loopback do jogo (sistema só se pedido) → WAV + `media.audio_clip` | `media.audio` |
| Clipes de vídeo + replay | WGC + Media Foundation (H.264 + AAC, MP4) → `media.video_clip` / `media.replay_saved` | `media.clips` |

A API pública segue exatamente `docs/CONTRACTS.md` §10.1 (`Media`, `MediaConfig`, `MediaError`,
`gamepad_setup::{run_setup, detect, DriverStatus}`). Fora do Windows o crate compila e tudo
devolve `MediaError::Unsupported`.

As ferramentas de mídia (prints, clipes, replay) seguem `docs/CONTRACTS.md` §15 e estão descritas
em [Ferramentas de mídia](#ferramentas-de-mídia-contracts-15).

## Uso (mb-server / bridge-app)

```rust
let media = std::sync::Arc::new(mb_media::Media::new(mb_media::MediaConfig {
    interactive: !no_prompt,                         // --no-prompt => false
    home_dir: mb_media::MediaConfig::default_home_dir(), // MODBRIDGE_HOME ou %LOCALAPPDATA%\ModBridge
}));
media.init().await;                 // detecção do ViGEmBus (+ pergunta na 1ª execução)
let caps = media.capabilities();    // somadas às capacidades da sessão
```

Mapeamento de erros no `mb-server`: `Unavailable` → `UNAVAILABLE`, `InvalidArgument` →
`INVALID_ARGUMENT`, `Unsupported` → `UNIMPLEMENTED`, `Failed` → `INTERNAL`.

## Módulos

| Arquivo | Conteúdo |
| --- | --- |
| `src/lib.rs` | `Media`, `MediaConfig`, capacidades e status |
| `src/input/keyboard.rs` | nomes de teclas → VK (sem diferenciar maiúsculas), TAP/PRESS/RELEASE, texto |
| `src/input/mouse.rs` | ações de mouse, normalização 0..65535 sobre a área de trabalho virtual |
| `src/input/gamepad.rs` | `GamepadState` → relatório XInput, alvos ViGEm preguiçosos |
| `src/input/sendinput.rs` | montagem dos `INPUT` (scan code via `MapVirtualKeyW(MAPVK_VK_TO_VSC_EX)`) |
| `src/win.rs` | janelas (título/PID), foco (contorna a trava de foco), monitores |
| `src/gamepad_setup.rs` | detecção, consentimento, download, SHA-256, Authenticode, instalação |
| `src/capture/screen.rs` | thread de captura WGC, staging, redução, throttle de fps, sob demanda |
| `src/capture/scale.rs` | redução BGRA8 na CPU (média 2x2) |
| `src/capture/audio.rs` | WASAPI loopback (endpoint e process loopback) |
| `src/shm.rs` | `CreateFileMappingW` + protocolos de escrita §8.1/§8.2 e leitor de teste |
| `src/tools.rs` | fachada das ferramentas: alvo, print, clipes, replay, `MediaToolsStatus` |
| `src/events.rs` | `MediaEvent` (`media.*`) e o canal `broadcast` |
| `src/media_store.rs` | pasta de mídia, nomes com data/hora, retenção (`bridge.json` → `media`) |
| `src/capture/grab.rs` | WGC para as ferramentas (quadro mais recente na CPU, print avulso) |
| `src/capture/image.rs` | PNG/JPEG com WIC |
| `src/capture/pcm.rs` | fonte PCM s16 (process loopback estrito ou loopback do sistema) |
| `src/capture/segment.rs` | corte dos clipes de áudio (FIXED / SILENCE), lógica pura |
| `src/capture/wav.rs` | escritor WAV PCM 16 bits |
| `src/capture/clips_audio.rs` | thread dos clipes de áudio |
| `src/capture/color.rs` | BGRA → BGR (WIC) e BGRA → NV12 BT.709 (H.264) |
| `src/capture/mf.rs` | Media Foundation: `MFStartup`, encoders H.264/AAC (MFTs), MP4 em passthrough |
| `src/capture/replay.rs` | replay buffer, rotação dos clipes e parser Annex B, lógica pura |
| `src/capture/video.rs` | pipeline de vídeo (captura → NV12 → H.264/AAC → clipes + anel) |
| `src/capture/settings.rs` | validação/padrões dos pedidos das ferramentas |

## Teclado

Nomes aceitos (sem diferenciar maiúsculas; `_`, `-` e espaços ignorados; prefixos `VK_`/`KEY_`
opcionais): letras `A`–`Z`, dígitos `0`–`9`, `F1`–`F24`, `SPACE`, `ENTER`/`RETURN`,
`ESCAPE`/`ESC`, `TAB`, `BACKSPACE`, `SHIFT`/`LSHIFT`/`RSHIFT`, `CTRL`/`LCTRL`/`RCTRL`,
`ALT`/`LALT`/`RALT`, `LWIN`/`RWIN`, `UP`/`DOWN`/`LEFT`/`RIGHT`, `HOME`/`END`,
`PAGEUP`/`PAGEDOWN`, `INSERT`/`DELETE`, `CAPSLOCK`, `NUMLOCK`, `SCROLLLOCK`, `PAUSE`,
`PRINTSCREEN`, `NUMPAD0`–`NUMPAD9`, `MULTIPLY`, `ADD`, `SUBTRACT`, `DECIMAL`, `DIVIDE`,
`NUMPADENTER`, `MINUS`, `EQUALS`, `COMMA`, `PERIOD`, `SLASH`, `SEMICOLON`, `QUOTE`, `LBRACKET`,
`RBRACKET`, `BACKSLASH`, `GRAVE`, `OEM102`, `ABNT_C1`, `ABNT_C2`, teclas de mídia
(`VOLUMEUP`...) e os próprios caracteres `- = , . / ; ' [ ] \ `` ` ``.

* As teclas vão por **scan code** (com `KEYEVENTF_EXTENDEDKEY` quando necessário), porque muitos
  jogos leem scan codes/raw input. `SHIFT`/`CTRL`/`ALT` genéricos viram o lado esquerdo.
* `TAP` segura `hold_ms` (0 = 30 ms). `interval_ms` separa as ações (e os caracteres do texto).
* `text` é digitado com `KEYEVENTF_UNICODE` (`\n` vira ENTER, `\t` vira TAB).
* Se `focus_window` vier preenchido, a primeira janela visível cujo título contém o texto vai
  para o primeiro plano antes (restaura se minimizada; contorna a trava de foco com input
  "vazio", `AttachThreadInput` e, por último, um toque de ALT).
* A sequência roda numa tarefa própria: se o cliente cancelar no meio, as teclas ainda são
  soltas; em erro, toda tecla pressionada pela sequência é solta.
* Limitação do Windows (UIPI): um processo sem elevação não consegue mandar input para uma
  janela elevada.

## Mouse

`MOVE_RELATIVE` (pixels, sujeito à aceleração do Windows; jogos com raw input recebem o delta
bruto), `MOVE_ABSOLUTE` (coordenadas de tela na área de trabalho virtual, inclusive monitores à
esquerda/acima do primário), `BUTTON_TAP`/`PRESS`/`RELEASE` (`left` — padrão quando vazio —,
`right`, `middle`, `x1`, `x2`) e `WHEEL` (cliques × 120).

## Controle virtual (ViGEmBus)

* Conexão preguiçosa no primeiro `SendGamepad`; `pad_index` 0..3 cria/seleciona o controle.
* Botões: `A B X Y LB RB BACK START GUIDE LS RS DPAD_UP DPAD_DOWN DPAD_LEFT DPAD_RIGHT`.
  Analógicos em [-1, 1] → `i16` (y positivo = para cima), gatilhos em [0, 1] → `u8`.
* `hold_ms > 0` mantém o estado; `release_after` volta ao neutro depois (`hold_ms = 0` com
  `release_after` usa 30 ms).
* Sem driver → `UNAVAILABLE` com o motivo.

### Fluxo de consentimento (CONTRACTS §9)

1. `Media::init()` roda `gamepad_setup::detect()`: serviço `ViGEmBus` no SCM (ou a chave
   `HKLM\SYSTEM\CurrentControlSet\Services\ViGEmBus`), estado *running*, versão do arquivo do
   `ImagePath` (`\SystemRoot\`, `\??\` traduzidos) ≥ 1.17 e, como teste definitivo, conexão com
   `vigem-client`.
2. Se faltar o driver, `interactive = true`, stdin for um console e **não houver decisão** em
   `bridge.json`, pergunta: `Instalar o driver ViGEmBus para o controle virtual? [s/N]`
   (`s`/`sim`/`y`/`yes` aceitam; qualquer outra coisa recusa; 5 min sem resposta = sem decisão).
3. A resposta vai para `<home>/bridge.json`, preservando as outras chaves:
   ```json
   { "gamepad": { "decision": "accepted", "updated_at": "2026-12-19T12:00:00Z" } }
   ```
4. Aceite → baixa
   `https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe`
   para `<home>\downloads\` (URLMon; `curl.exe` do Windows como alternativa), confere o SHA-256
   `89220a78...014c6a`, confere a assinatura Authenticode (`WinVerifyTrust`) e que o assinante é
   **Nefarius Software Solutions e.U.**, executa com `ShellExecuteExW` verbo `runas` (UAC), espera
   terminar e detecta de novo por até 15 s. Cancelar o UAC dá o erro "usuário cancelou a
   elevação (UAC)".
5. Recusa ou falha → só `input.gamepad` fica fora das capacidades; o motivo vai para o log e
   para `InputStatus.gamepad_reason`, com a dica `modbridge setup gamepad`.

`modbridge setup gamepad [--yes]` chama `gamepad_setup::run_setup(home, assume_yes)`, que faz o
mesmo fluxo (perguntando, a menos de `--yes`) e devolve a versão do driver.

## Captura de tela

* Alvo, nesta ordem: processo da sessão (`target_pid`, passado pelo mb-server) → `process_id`
  (janela principal visível do processo: sem dono, com título, a maior) → `window_title`
  (contém, sem diferenciar maiúsculas) → `monitor_index` (0 = primário, depois por posição).
* `max_width`/`max_height`: 0/0 = 1280x720; só um 0 = aquele lado livre. A proporção é mantida e
  nunca há ampliação. `fps`: 0 = 30 (máx. 240).
* Borda amarela e cursor desligados quando o Windows permite (`IsBorderRequired`,
  `IsCursorCaptureEnabled`).
* Contínuo: publica o quadro mais recente no ritmo de `fps` (o WGC só entrega quadros quando a
  tela muda; `CaptureFrame` espera o próximo ou devolve o último publicado se a tela estiver
  parada). `on_demand = true`: só publica quando `CaptureFrame` pede (timeout padrão 1000 ms).
* Redimensionar a janela recria o frame pool; fechar a janela encerra a captura.

### Layout `Local\ModBridge.Frames` (CONTRACTS §8.1)

Cabeçalho de 64 bytes (`magic "MBFR"`, versão 1, `slot_count = 3`, `slot_size`, `write_seq`,
`latest_slot`), 3 cabeçalhos de slot de 64 bytes (`seq`, `timestamp_us`, `width`, `height`,
`stride`, `format = 1` BGRA8, `data_len`) e os dados (`64 + 3*64 + i*slot_size`). Escrita:
slot `(latest+1) % 3`, `seq = 0`, dados e campos, `seq = N` (release), `latest_slot = i`,
`write_seq = N` (release). O `slot_size` é o maior entre 1280*720*4 e o quadro reduzido do alvo.
Se o mapeamento precisar crescer enquanto o SDK ainda o segura, o bridge zera `magic` e
`slot_size` do antigo (o SDK reabre) e tenta por 2 s; senão reaproveita o existente e reduz os
quadros para caber. Ao reabrir um mapeamento existente a sequência continua crescente.

### Layout `Local\ModBridge.Audio` (CONTRACTS §8.2)

Cabeçalho de 64 bytes (`magic "MBAU"`, versão 1, `sample_rate`, `channels`, `format` 1 = f32le /
2 = s16le, `capacity` potência de 2 ≈ 4 s, `write_pos` monotônico, `last_write_us`) e o buffer
circular em `64 .. 64+capacity` (byte `k` em `64 + k % capacity`). Escritas em múltiplos de um
quadro de áudio; `write_pos` publicado com *release* depois da cópia. Pacotes marcados como
silêncio (`AUDCLNT_BUFFERFLAGS_SILENT`) viram zeros.

## Captura de áudio

* Padrão: loopback do dispositivo de saída padrão, pedindo f32le (1–2 canais) na taxa do mix com
  `AUTOCONVERTPCM`; se recusado, usa o formato do mix (f32 ou s16).
* `process_only = true` com `process_id` (ou o processo da sessão): *process loopback*
  (`ActivateAudioInterfaceAsync`, `PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE`, Windows 10
  2004+), s16le 48 kHz estéreo. Se falhar, cai para o loopback do dispositivo e registra no log.
* Troca/remoção do dispositivo padrão: a thread reabre o stream sozinha (recriando o mapeamento
  se o formato mudar).

## Ferramentas de mídia (CONTRACTS §15)

Tudo fica **desligado até ser pedido** (nenhuma thread, captura ou encoder roda antes de um
`CaptureScreenshot`/`StartAudioClips`/`StartVideoClips`). Entrega por **arquivo + evento**; o print
também pode voltar em bytes.

API em `Media`: `capture_screenshot`, `start_audio_clips`/`stop_audio_clips`,
`start_video_clips`/`stop_video_clips`, `save_replay`, `media_tools_status` e
`subscribe_media_events()` (`tokio::sync::broadcast::Receiver<MediaEvent>`). `MediaEvent` tem
`kind`, `session` (`None` = sistema), `timestamp_ms` e `data` (pares nome → `Value`, campos de
CONTRACTS §15); `MediaEvent::into_event()` dá o `Event` do protocolo — é o que o mb-server publica
em `core.events()`. Os tipos estão em `mb_media::media_event_kind`.

### Alvo (print e vídeo)

Processo da sessão (`target_pid`, preenchido pelo mb-server) → `process_id` → `window_title`
(contém) → `monitor_index` > 0 → nada informado: o alvo da captura de tela ativa, senão o monitor
primário. Com `session` vazio e uma única sessão aberta (com processo), o mb-server usa essa
sessão — no print e no vídeo, só quando a captura de tela não está ativa.

### Prints

* Um quadro WGC do alvo; se a captura de tela contínua estiver ativa **no mesmo alvo** e o último
  quadro dela tiver resolução suficiente, ele é reaproveitado (sem abrir outra captura).
* `max_width`/`max_height` (0 = nativo) reduzem mantendo a proporção. PNG ou JPEG
  (`jpeg_quality` 1–100, padrão 85) com WIC; o alfa é descartado (BGR 24 bits).
* `save_file` grava em `screenshots\` e emite `media.screenshot`; `include_data` devolve os bytes.
  Sem nenhum dos dois, os bytes voltam na resposta.

### Clipes de áudio (WAV PCM 16 bits)

* **Privacidade**: por padrão só o áudio **do jogo** (process loopback do `process_id` ou do
  processo da sessão, incluindo os filhos). Se não houver processo, ou o process loopback falhar,
  é **erro** — nunca cai sozinho para o áudio do sistema. O sistema todo (loopback do
  dispositivo padrão) só com `system_audio = true`.
* Captura própria (independe de `StartAudioCapture`). Quando ninguém toca som, o WASAPI não
  entrega pacotes; a fonte completa com silêncio para o tempo andar.
* `FIXED` (padrão): clipes de `clip_ms` (padrão 3000).
* `SILENCE`: RMS em janelas de 20 ms contra `silence_threshold_db` (padrão −45 dBFS); abre na
  primeira janela acima do limiar levando ~100 ms antes (*pre-roll*); fecha após `silence_ms`
  (padrão 300) abaixo do limiar, mantendo ~100 ms de silêncio no fim (motivo `silence`), ou ao
  atingir `clip_ms` (padrão 15000, motivo `max`); descarta clipes cujo trecho com som dura menos
  que `min_clip_ms` (padrão 250). Ao parar, o clipe em andamento sai com motivo `stop`.
* Evento `media.audio_clip`: `path`, `duration_ms`, `reason`, `rms_db`, `peak_db`, `sample_rate`,
  `channels`, `size_bytes` e `data` (bytes do WAV) se `include_data`.
* Se o processo do jogo terminar, os clipes param (com `media.error`).

### Clipes de vídeo e replay buffer (H.264 + AAC em MP4)

* Até **1280x720** (padrão; mantém a proporção, lados pares) e **15 fps** (padrão e máximo),
  `bitrate_kbps` padrão 4000. O último quadro é repetido quando a tela não muda (taxa constante),
  e o GOP é de `fps` quadros: **keyframe a cada 1 s**.
* Encoder H.264 de **hardware** quando houver (`MFTEnumEx` com `HARDWARE | SORTANDFILTER`,
  MFT assíncrono), senão o de software; se o de hardware falhar ou não produzir quadros em 3 s, o
  pipeline troca para o de software. Perfil Baseline (sem quadros B), CBR.
* `include_audio`: áudio **do jogo** (process loopback do processo da janela; alvo de monitor não
  tem áudio) em AAC-LC 128 kbit/s, 48 kHz estéreo. Sem process loopback, o vídeo segue sem áudio
  e sai um `media.error`.
* **Um único encode**: as amostras codificadas vão para (a) os **clipes contínuos**
  (`clip_seconds` > 0): um MP4 por clipe, escrito por `IMFSinkWriter` em *passthrough* e girado
  no primeiro keyframe depois de `clip_seconds` (evento `media.video_clip`); e (b) o **replay
  buffer** (`replay_seconds` > 0, máx. 600 s / 768 MB): anel em memória que descarta GOPs inteiros.
* `SaveReplay(seconds, label)`: copia os últimos `seconds` (0 = tudo) a partir do último keyframe
  **antes** do corte (o arquivo tem pelo menos o pedido) e remuxa em MP4 sem recodificar, numa
  thread própria; devolve `MediaFile` e emite `media.replay_saved` (+ `label`).
* Redimensionamento da janela: depois de 0,5 s no tamanho novo o pipeline reinicia (fecha o clipe,
  limpa o anel, recria o encoder). Janela fechada: a captura termina (`media.error`), mas o replay
  buffer continua disponível até o próximo `StartVideoClips`/`StopVideoClips`.
* Capacidade `media.clips`: o bridge declara quando o Media Foundation tem encoder H.264
  (sondado uma vez ao criar o `Media`; `MFStartup` fica vivo até o processo sair).

### Pasta de mídia e retenção

```text
%LOCALAPPDATA%\ModBridge\media\<sessão ou "sistema">\{screenshots,audio,video,replay}\
    2026-12-19_15-04-05.123.png        (hora local; replay: ..._<label>.mp4)
```

* `MODBRIDGE_MEDIA_DIR` troca a raiz (senão `<MODBRIDGE_HOME>\media`).
* `bridge.json` → `"media": { "max_disk_mb": 2048, "max_age_hours": 24 }` (criado com esses
  padrões se faltar; 0 = sem limite). Limpeza ao iniciar (`Media::init`), a cada 5 min (relendo
  `bridge.json`) e quando um arquivo novo passa do limite de disco: apaga os **mais antigos**
  primeiro. Só arquivos `.png/.jpg/.wav/.mp4` da pasta de mídia são considerados.
* `MediaToolsStatus` informa `output_dir`, `disk_used_bytes` e `disk_limit_bytes`.

## Como testar

Testes automáticos (não geram input real nem dependem de driver):

```text
cargo test -p mb-media
```

Incluem os protocolos de memória compartilhada (com leitor de teste que implementa o lado do
SDK, em buffer no heap e em mapeamentos reais com nomes únicos), mapeamento de teclas/botões,
normalização do mouse, redução de imagem, `bridge.json` e validação de argumentos da API. Das
ferramentas de mídia: cabeçalho WAV, corte por silêncio/fixo com PCM sintético (tom + silêncio),
seleção da retenção, anel do replay (corte/keyframe, limite de bytes), rotação dos clipes, parser
Annex B, conversão BGRA → NV12 e validação dos pedidos.

Testes manuais (`#[ignore]`, mexem no sistema de verdade; rode um por vez):

```text
cargo test -p mb-media --test manual -- --ignored --nocapture screen_capture_monitor0
cargo test -p mb-media --test manual -- --ignored --nocapture screen_capture_on_demand
cargo test -p mb-media --test manual -- --ignored --nocapture audio_capture_default_device
cargo test -p mb-media --test manual -- --ignored --nocapture gamepad_press_a      # precisa do ViGEmBus
cargo test -p mb-media --test manual -- --ignored --nocapture keyboard_types_in_notepad
cargo test -p mb-media --test media_tools_manual -- --ignored --nocapture --test-threads=1
```

`media_tools_manual` tira prints do monitor primário (PNG e JPEG), grava 5 s de clipes de vídeo
de 2 s e salva um replay de 3 s (os dois últimos precisam de `media.clips`).

Pelo bridge: `modbridge-bridge --mock` e, do host, `Input.SendKeys` / `Media.StartScreenCapture`
+ leitura com o `ModBridge.Sdk`; `modbridge status` mostra `InputStatus`/`MediaStatus`. Para o
controle virtual, `joy.cpl` (Controladores de jogo) mostra o "Xbox 360 Controller" e os botões.
Para refazer a pergunta da primeira execução, apague a chave `gamepad` de
`%LOCALAPPDATA%\ModBridge\bridge.json`.

## Notas de robustez (verificação da v0.1)

- **MTA vivo no processo inteiro.** O `windows-rs` guarda as fábricas de ativação WinRT num cache
  estático. Se todas as threads MTA chamassem `CoUninitialize`, o COM desmontaria o apartamento e
  o ponteiro em cache ficaria pendurado (era um access violation na segunda captura de tela). O
  `ComGuard::mta()` chama `CoIncrementMTAUsage` uma vez e nunca solta.
- **Primeiro relatório do controle virtual.** Logo após `plugin` + `wait_ready`, o ViGEmBus ainda
  pode recusar o primeiro `update` (`win error 259`); o crate repete por até 1 s em vez de recriar
  o controle.
- **Cliques vão para a janela sob o cursor.** Com `focus_window` e ações de botão/roda, o cursor é
  posto no centro da área cliente da janela focada antes dos cliques. A janela é escolhida pela
  melhor correspondência de título (igual > começa com > contém; desempate pela maior).
