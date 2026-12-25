# mb-adapter-vrchat — VRChat (OSC + OSCQuery)

Adaptador do VRChat (`game = "vrchat"`, CONTRACTS §14.2). **Não há mod no jogo**: o adaptador
roda dentro do bridge (como o mock) e conversa com o VRChat pelo **OSC** oficial (UDP), usando
o crate `rosc`. O descobrimento automático usa **OSCQuery** (mDNS com `mdns-sd` + um servidor
HTTP mínimo próprio).

Vem ligado por padrão no `modbridge-bridge`. Flags:

| Flag | Padrão | O que faz |
| --- | --- | --- |
| `--no-vrchat` | — | não inicia o adaptador |
| `--vrchat-osc-send <host:porta>` | `127.0.0.1:9000` | para onde vai o OSC (porta de entrada do VRChat) |
| `--vrchat-osc-listen <host:porta>` | `127.0.0.1:9001` | onde o OSC do VRChat é recebido **sem** OSCQuery |
| `--vrchat-no-oscquery` | — | sem anúncio mDNS: recebe em `--vrchat-osc-listen` |

Variável `MODBRIDGE_VRCHAT_LOOK_DPS`: calibração do olhar (veja abaixo).

## Como ativar o OSC no VRChat

1. No VRChat: **Menu de Ação** (segurar o botão de menu / `R` no desktop) → **Opções** →
   **OSC** → **Ativado**. Pronto; não há nada para instalar.
2. Ao trocar de avatar depois de ativar, o VRChat gera a configuração OSC do avatar. Se um
   avatar não mandar parâmetros, use **OSC → Redefinir configuração** no mesmo menu.
3. Com o OSCQuery ligado (padrão), o VRChat acha o bridge sozinho e mostra no HUD que vai
   mandar dados para `ModBridge-<pid>`. O Windows pode pedir permissão de rede na primeira
   vez (o mDNS usa a rede local); "Redes privadas" basta.

## Portas e OSCQuery

- **Envio** (bridge → VRChat): sempre para `--vrchat-osc-send` (`127.0.0.1:9000`).
- **Recebimento** (VRChat → bridge):
  - com OSCQuery (padrão): uma porta UDP própria (escolhida pelo sistema, em todas as
    interfaces) anunciada por mDNS como `_osc._udp.local.`, junto com o servidor HTTP
    (`_oscjson._tcp.local.`, instância `ModBridge-<pid>`). O servidor responde:
    - `GET /` → árvore com o contêiner `/avatar` (`/avatar/change`, `/avatar/parameters`) —
      é isso que faz o VRChat mandar a troca de avatar e os parâmetros para o bridge;
    - `GET /?HOST_INFO` → `NAME`, `OSC_IP` (`127.0.0.1`), `OSC_PORT`, `OSC_TRANSPORT = "UDP"`,
      `EXTENSIONS`.
    Assim o bridge convive com outros apps OSC (ninguém disputa a porta 9001).
  - sem OSCQuery (`--vrchat-no-oscquery`, ou se o mDNS não puder iniciar): `127.0.0.1:9001`.
- O adaptador também procura o OSCQuery do próprio VRChat (`VRChat-Client-*` em
  `_oscjson._tcp`) e lê `GET /avatar` para saber o avatar atual e os **tipos** e o **acesso**
  dos parâmetros (relido 1,5 s depois de cada `/avatar/change`). No Windows o VRChat só atende
  `127.0.0.1`.

## Sessão

- Abre a sessão `vrchat-<n>` (link em processo, `SIDE_BOTH`) quando o processo `VRChat.exe` é
  detectado (Windows, ToolHelp32, a cada 2 s) **ou** quando chega qualquer pacote OSC.
- Fecha quando o processo some **e** não há tráfego OSC por 10 s.
- `SessionInfo.extra`: `osc_active` (houve tráfego nos últimos 10 s), `avatar_id`, `oscquery`
  (anúncio ativo), `osc_send`.
- Capacidades: `player.query`, `player.movement`, `player.look` (`convention =
  "relative-only"`, `deg_per_sec`), `player.jump`, `player.chat` (`max_length = 144`,
  `commands = false`), `player.use_item`, `entity.parameters` (`writable` = nomes graváveis
  conhecidos do avatar, atualizado por `CapabilitiesUpdate`), `npc.animation` (só o próprio
  jogador, `emote:<n>`). Sem NPCs, mundo, percepção ou companheiro — para "ver", use
  `media.screen`. Sem inventário (protocolo 1.3: não declara `player.inventory` nem
  `player.equip`; protocolo 1.4: nem `companion.inventory` / `companion.mine`; protocolo 1.6:
  nem `companion.craft` / `companion.explore`).

## O que funciona (mapeamento OSC)

| Comando | OSC |
| --- | --- |
| `SetMovement` | `/input/Vertical` (f, `forward`), `/input/Horizontal` (f, `strafe`), `/input/Run` (i, `sprint`); com `duration_ms` volta tudo a 0 no fim. `sneak` não existe no OSC (ignorado, com aviso) |
| `Look` (`delta.yaw`) | `/input/LookHorizontal` = ±1 por `|yaw| / graus_por_segundo` e depois 0 (yaw positivo = direita). `delta.pitch` é ignorado |
| `Look` absoluto / posição / entidade | `INVALID_ARGUMENT` (o OSC não expõe a orientação nem posições) |
| `Look.duration_ms` (protocolo 1.3) | ignorado: o tempo do giro vem de `deg_per_sec` |
| `Jump` | `/input/Jump` 1 → 0 após 100 ms |
| `Chat` | `/chatbox/input` (s texto, T enviar já, F sem som). Máximo 144 caracteres: o resto é cortado (aviso no log e na resposta, `data.truncated`). É o **chatbox**, não chat de comandos |
| `UseItem` | `/input/UseRight` (`hand` = `main`/vazio) ou `/input/UseLeft` (`off`), 1 → 0 após `hold_ms` (ou 100 ms) |
| `SetEntityParameters` (jogador local) | `/avatar/parameters/<nome>` com o tipo conhecido (OSCQuery do VRChat ou o último valor recebido); sem tipo conhecido, pelo `Value`: bool → `T/F`, int → `i`, double → `f`. Parâmetros embutidos de leitura (`VelocityX`, `Grounded`, …) → `INVALID_ARGUMENT` |
| `PlayAnimation` no jogador, `animation = "emote:<n>"` | `/avatar/parameters/VRCEmote` = n; volta a 0 após `duration_ms` (ou 1 s; com `loop` fica) |
| `GetPlayers` | o jogador local `vrchat-local`: `velocity` (de `VelocityX/Y/Z`, espaço local do avatar), `pose` (`afk`, `sitting`, `airborne`, `prone`, `crouching`, `standing` a partir de `AFK`, `Seated`, `Grounded`, `Upright`), `parameters` (graváveis) e `extra` (os de leitura + `avatar_id`, `osc_active`) |
| Todo o resto | `UNIMPLEMENTED` (capacidade não declarada) |

Recebido do VRChat:

- `/avatar/change <id>` → esquece os parâmetros do avatar anterior, evento
  `entity.parameters_changed` com `avatar_id` e `avatar_changed = true`, snapshot completo.
- `/avatar/parameters/<nome> <valor>` → cache + evento `entity.parameters_changed` (agrupado
  a cada 50 ms; `data.changed` = mapa nome → valor, inclusive os de leitura) e delta
  `TickSnapshot` do jogador local (`entity.updated` para quem assinar).

## Calibração do olhar

`/input/LookHorizontal` é um eixo de velocidade; o VRChat não documenta quantos graus por
segundo ele gira em 1.0. O padrão é **90 °/s** (`DEFAULT_LOOK_DEG_PER_SEC`, estimativa): um
`Look { delta.yaw = 45 }` segura o eixo por 500 ms. Para calibrar, gire 360° e meça; depois
ajuste `MODBRIDGE_VRCHAT_LOOK_DPS` (ou `VrchatConfig::look_deg_per_sec`). O valor efetivo
aparece em `player.look.params.deg_per_sec`.

## Limitações

- Sem posição nem rotação absoluta (o OSC do VRChat não as expõe); `Look` só relativo e só
  horizontal; o giro depende do modo (desktop/VR, giro suave/por passos).
- Chatbox não executa comandos e tem limite de taxa do próprio VRChat.
- Só o jogador local; outros jogadores, NPCs e mundo não existem no OSC.
- Botões (`Jump`, `Use*`) precisam voltar a 0 para o VRChat aceitar o próximo toque: o
  adaptador solta antes de apertar de novo.
- Fora do Windows não há detecção de processo (a sessão depende do tráfego OSC).

## Testar com o simulador

`mb_adapter_vrchat::sim::VrchatSimulator` faz o papel do jogo (UDP em `127.0.0.1`): recebe o
que o bridge manda e manda `/avatar/change` e `/avatar/parameters/*`.

```rust
let mut sim = VrchatSimulator::bind().await?;           // o "9000" do VRChat
let config = VrchatConfig {
    osc_send: sim.addr(),
    osc_listen: "127.0.0.1:0".parse()?,
    oscquery: false,
    detect_process: false,
    ..VrchatConfig::default()
};
let game = mb_adapter_vrchat::start(core.clone(), config).await?;
sim.set_target(game.osc_listen_addr().unwrap());
sim.send_avatar("avtr_teste", &[("Wave", OscType::Bool(true))]).await?; // abre vrchat-1
// ... comandos pelo core/gRPC ...
let jump = sim.expect_value("/input/Jump", &OscType::Int(1), Duration::from_secs(2)).await;
```

Testes: `cargo test -p mb-adapter-vrchat` (unidade + `tests/vrchat_sim.rs`; o teste com mDNS de
verdade é `#[ignore]`, rode com `-- --ignored`) e o ponta a ponta
`cargo test -p modbridge-bridge-app --test vrchat_e2e` (bridge completo pelas flags
`--vrchat-osc-send`, `--vrchat-osc-listen 127.0.0.1:0` e `--vrchat-no-oscquery`).

Manual, com o bridge rodando sem OSCQuery: `modbridge-bridge --vrchat-no-oscquery` e qualquer
ferramenta OSC mandando para `127.0.0.1:9001` abre a sessão; o que o bridge manda chega em
`127.0.0.1:9000`.
