# mb-shim

Cliente Game Link reaproveitável dos **shims nativos** (Skyrim primeiro; depois BG3, Witcher 3, Cyberpunk). O plugin
C/C++ linka `mb_shim.lib` (staticlib) e fala com o bridge pela API C de [`include/mb_shim.h`](include/mb_shim.h);
mensagens entram e saem em **JSON canônico do proto3**. Contrato: [CONTRACTS §6](../../../docs/CONTRACTS.md) (Game Link)
e §22; desenho do Skyrim: [modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/README.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/theelderscrolls5skyrimspecialedition/README.md).

O comportamento copia o shim de referência (Minecraft, `GameLinkConnection.java`):

- **Rede numa thread própria** (std puro, sem tokio): conecta, manda `Hello`, espera o `HelloAck` (5 s), responde
  `LinkPing` na hora, manda o próprio `LinkPing` quando fica ocioso (`heartbeat_interval_ms` do `HelloAck`), derruba a
  conexão sem mensagem do bridge por `link_timeout_ms` e reconecta com backoff **0,5 / 1 / 2 / 4 / 5 s**, para sempre.
  Uma segunda thread por conexão escreve a fila de saída.
- **Nada bloqueia o jogo** (só `mb_shim_destroy` espera, no máximo ~1,5 s pelo `Goodbye`). Pode chamar tudo da
  thread principal, uma vez por frame.
- **Filas com teto**: comandos 4096 (acima disso o comando volta `UNAVAILABLE`), saída 8192 (descarta a mais antiga;
  se for snapshot, `mb_shim_take_resync` volta a dar 1), eventos pendentes 1024 (descarta o mais antigo).
- **Snapshots**: o mb-shim numera `seq` (recomeça em 1 por conexão) e preenche `side`. `mb_shim_take_resync` dá 1
  depois de conectar e a cada `ResyncRequest`: mande `full = true`.
- **Eventos** (`mb_shim_emit_event`): saem no próximo snapshot ou, sem snapshot em 50 ms, num `TickSnapshot` só com
  eventos (`gameTimeMs` = o do último snapshot). Logo depois de conectar, esperam até 1 s pelo snapshot completo
  (um delta antes do completo faria o bridge pedir resync à toa).
- **VR** (`mb_shim_send_vr_frame`, CONTRACTS §27): chame a cada quadro. Todos vão para a memória compartilhada; ao bridge vão até 30
  por segundo, mais os que mudam botão ou estado. O último é repetido ao reconectar. `mb_shim_set_vr_gestures` liga o
  reconhecedor (`mb-gesture`), que manda `vr.gesture`.
- **Comandos vencidos** na fila (passaram do `timeoutMs`, padrão 2000 ms) não chegam ao jogo: o mb-shim responde
  `RESULT_CODE_TIMEOUT`. Resultados de comandos de uma conexão anterior (ou duplicados) são descartados.

## JSON

Mapeamento canônico do proto3 (serde gerado pelo `pbjson` a partir de `proto/modbridge/v1`): nomes em lowerCamelCase,
`int64`/`uint64` como string (na entrada também número), `oneof` pelo nome do campo, enums pelo nome (na entrada também
número), `bytes` em base64, campos vazios omitidos na saída. Na entrada, snake_case também vale; **campo desconhecido é
erro** (vai para o log e a chamada é ignorada).

```json
{"requestId":"7","timeoutMs":"2000","controlCompanion":{"companionId":"0x00012345","follow":{"minDistanceM":2}}}
{"requestId":"7","code":"RESULT_CODE_OK","reply":{"data":{"ok":{"boolValue":true}}}}
{"gameTimeMs":"123000","full":true,"entities":[{"ref":{"id":"0x00000014"},"position":{"x":1,"y":2,"z":3}}]}
{"type":"companion.downed","source":{"id":"0x00012345"},"data":{"cause":{"stringValue":"bleedout"}}}
```

## Configuração

`mb_shim_create` recebe um JSON (ver o header). Endereço do Game Link: `address` do JSON → variável
`MODBRIDGE_GAMELINK` → `[link] address` do `modbridge.toml` → `127.0.0.1:47800`. Formatos: `host:porta`,
`tcp://host:porta`, `[::1]:porta`, `:porta`, `porta`.

```toml
# modbridge.toml (todas as chaves opcionais)
[link]
address = "127.0.0.1:47800"
enabled = true          # false: o mb-shim nunca conecta

[log]
level = "info"          # error | warn | info | debug | trace
path = "ModBridge.log"  # relativo à pasta deste arquivo; "logPath" no JSON vence
```

Log: `tracing` em arquivo (passou de 5 MB → `<arquivo>.1`, que substitui o anterior) e, com depurador anexado,
`OutputDebugStringW` (DebugView / Visual Studio). O subscriber é global no processo.

## Uso em C/C++

```cpp
#include "mb_shim.h"

static MbShim *g_shim;

void OnPostLoad() {  // ex.: kMessage_PostLoad do SKSE
    g_shim = mb_shim_create(R"({
        "game": "skyrim", "gameVersion": "1.7.104", "shimVersion": "0.5.0",
        "instanceId": "8d7e0c1a-0000-4000-8000-000000000001", "side": "SIDE_BOTH",
        "configPath": "Data/SKSE/Plugins/ModBridge.toml",
        "capabilities": [ {"name": "companion.control", "version": 1} ]
    })");
}

void OnFrame() {  // thread principal, uma vez por frame
    while (char *cmd = mb_shim_poll_command(g_shim)) {
        std::string result = Apply(cmd);   // monta {"requestId":"...","code":"RESULT_CODE_OK",...}
        mb_shim_free(cmd);
        mb_shim_send_result(g_shim, result.c_str());
    }
    if (Every50ms()) {
        bool full = mb_shim_take_resync(g_shim) != 0;
        std::string snap = BuildSnapshot(full);  // {"gameTimeMs":"...","full":true,"entities":[...]}
        if (full || HasChanges(snap)) mb_shim_send_snapshot(g_shim, snap.c_str());
    }
}

void OnCompanionDowned() { mb_shim_emit_event(g_shim, R"({"type":"companion.downed"})"); }

void OnShutdown() { mb_shim_destroy(g_shim); g_shim = nullptr; }  // nunca de dentro do DllMain
```

Estado da conexão para a UI: `mb_shim_state` (`MB_STATE_*`) e `mb_shim_session_id` (liberar com `mb_shim_free`).

## Build e link

```
cargo build -p mb-shim --release --target-dir bridge/target/shim
→ bridge/target/shim/release/mb_shim.lib
```

- Libs de sistema que o consumidor linka (saída de
  `cargo rustc -p mb-shim --release --lib --crate-type staticlib -- --print native-static-libs`):
  **`kernel32.lib ntdll.lib userenv.lib ws2_32.lib dbghelp.lib`** (+ `/defaultlib:libcmt`).
- **Runtime C**: o workspace compila com `+crt-static` (`bridge/.cargo/config.toml`), então o `mb_shim.lib` espera o
  CRT estático (**`/MT`**, `MultiThreaded`). O plugin do Skyrim já usa `/MT` em Release; em Debug (`/MTd`) o linker
  avisa `LNK4098` (pode ignorar ou usar `/NODEFAULTLIB:libcmt`).
- O `.lib` tem ~26 MB porque leva a std do Rust inteira e line-tables; o linker só puxa o que é usado (a DLL final
  cresce bem menos).

## Testes

```
cargo test -p mb-shim --target-dir bridge/target/shim
```

- Unitários: JSON ida e volta (`Command` com oneof aninhado, `CommandResult` com `Value`/bytes/enum, `TickSnapshot`),
  framing varint, endereço/config/precedência, rotação do log.
- Integração (`tests/gamelink.rs`): um servidor Game Link mínimo (sem o mb-core) e o mb-shim pela API C: Hello
  aceito, comando chega, resultado volta, snapshot com `seq`/`side`/eventos, snapshot só de eventos em ~50 ms,
  `CapabilitiesUpdate`, `ResyncRequest`, queda + reconexão + resync, `Goodbye` do bridge, Hello rejeitado,
  comando vencido → `TIMEOUT`, `LinkPing` → `LinkPong`, `Goodbye` no destroy, `enabled = false`.
