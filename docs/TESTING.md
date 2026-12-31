# ModBridge — Testes

Como o ModBridge é testado: o que é automático, o que é manual, em que mundo, com quais
critérios. O registro de verificação de cada fase fica na tabela do [ROADMAP.md](ROADMAP.md);
os números de latência, em [benchmarks/](benchmarks/README.md).

## 1. Visão geral

| Nível | Onde | Como rodar | Precisa do jogo? | No CI? |
| --- | --- | --- | --- | --- |
| Unitários Rust | `bridge/` (todos os crates) | `cargo test --workspace` em `bridge/` | não | sim |
| Integração C# contra o mock | `host/tests/ModBridge.IntegrationTests` | `dotnet test --solution host/ModBridge.sln` | não (usa `--mock`) | sim |
| IA local (motor-llm) | `host/tests/ModBridge.Ai.Tests` e `ModBridge.IntegrationTests/Ai/` | `dotnet test --solution host/ModBridge.sln` | não (usa o `FakeMotor`; `RealMotor/` se pula sem o motor) | sim |
| Mods dos jogos | [modbridge-conectores](https://github.com/evmach-os/modbridge-conectores) | `python ferramentas/pacote.py <id>`, `cargo test` | não | na CI de lá |
| Lint de TODO | repositório inteiro | job `todo-lint` do CI | não | sim |
| Benchmark de latência | `host/tools/ModBridge.Bench` | ver [benchmarks/README.md](benchmarks/README.md) | com e sem | não |
| Manual por fase | mundo de teste fixo | checklists da seção 5 | sim | não |
| Compatibilidade | Fabric API, hot reload, ViGEmBus | seções 6 a 8 | parcial | não |

Princípio: **o mesmo script roda contra o `mock` e contra o Minecraft sem mudança.** O mock pega
regressões do núcleo e do SDK sem abrir o jogo; o teste manual pega o que só o jogo mostra.

## 2. Unitários no Rust

Rodar tudo:

```powershell
cd bridge
cargo test --workspace
```

Um crate só: `cargo test -p mb-core` (ou `mb-gamelink`, `mb-server`, `mb-media`,
`mb-adapter-mock`, `mb-adapter-vrchat`).

O que precisa estar coberto:

| Área | Casos mínimos |
| --- | --- |
| Roteamento | O adaptador `minecraft` manda `set_movement`, `look`, `jump`, `use_item`, `attack`, `chat` para o link cliente e o resto para o servidor; lado ausente → `UNAVAILABLE`; stubs (`bg3`, `witcher3`) com zero capacidades |
| Capacidades | União das capacidades dos links + `input.*`/`media.*` do bridge; comando sem capacidade → `UNIMPLEMENTED` sem chegar ao link; `GetPerception` aceita `perception.vision` **ou** `perception.hearing`; capacidades somem quando o link cai |
| Sessões | (`game`, `instance_id`) iguais → mesma sessão, novo link; IDs `"<game>-<n>"`; `session` vazio com 0 ou 2+ sessões → `FAILED_PRECONDITION`; sessão inexistente → `NOT_FOUND`; sessão fecha com o último link |
| Correlação de `request_id` | Resultados fora de ordem chegam à requisição certa; timeout → `DEADLINE_EXCEEDED`; resultado atrasado é descartado; link caído com pendências → `UNAVAILABLE` |
| Codec do Game Link | Ida e volta de `ShimMessage`/`BridgeMessage` com prefixo varint; leitura parcial (mensagem partida em vários `read`); várias mensagens num `read`; varint de 1 a 5 bytes; frame acima do limite é recusado |
| Handshake | Sem `Hello` em 5 s → fecha; `major != 1` → `accepted = false` com `reason`; `HelloAck` com 1000/5000 ms |
| Erros | Cada `ResultCode` vira o status gRPC da tabela do [PROTOCOL.md §9](PROTOCOL.md#9-erros) |
| Eventos | Filtro por tipo exato e por prefixo (`entity.*`), por entidade (source ou target), por sessão; `entity.updated` só com `include_entity_updates` |
| Memória compartilhada | Offsets dos cabeçalhos de frames e áudio iguais ao [CONTRACTS.md §8](CONTRACTS.md#8-memória-compartilhada-mb-media-e-os-jogos-escrevem-modbridgesdk-lê); protocolo de `seq` (escrita parcial nunca é lida como válida); overrun do áudio |
| Gestos do VR (`mb-gesture`) | Cada gesto, nas duas mãos, de 45 a 120 quadros por segundo e virado para qualquer lado; o que não pode disparar: andar, correr, olhar em volta, atirar, socar, mexer no headset, passar pela pose de relance |
| Regras de gestos do VR (`mb-vr-rules`) | Lugares, gatilhos, modo canhoto, mão que some nas costas, conflitos, limites e mensagens de erro; com a tabela cheia, o quadro não aloca e mostra o tempo que levou |
| Co-op (`mb-peer`, `mb-coop-pose`, só em `127.0.0.1`) | Sala de 8 cheia, com e sem mãos juntos; o nono fica de fora; outra versão sabe o motivo; convite olhado sem entrar; pacote impossível (longe, grande, estragado) descartado sem derrubar a sala; limite de velocidade do jogo; deslizar de corpo e mãos |
| Progresso do co-op (§26.8, só em `127.0.0.1` e com saves de mentira) | Jogo simulado: só o que acontece com a sala aberta vira evento, nada volta atrás, o que veio de fora não gera eco. `PlayTests` (três jogadores): repasse, escolha de cada um, queda e volta, outro save, cópia que falha não grava. `SaveBackupsTests`: copiar e restaurar. `CoopProgressTests`: dois bridges de ponta a ponta |
| Dark Souls III (`mb-darksouls3-dll`, `darksouls3_e2e`) | O código da DLL sobre um jogo de mentira, ligado a um bridge: leituras, ordens, recusas e eventos. `darksouls3_ao_vivo` só faz algo com `MODBRIDGE_AO_VIVO`, com o jogo aberto offline numa partida de teste |
| Co-op do Cyberpunk (`mb-cyberpunk-coop`, `cyberpunk_coop_e2e`, só em `127.0.0.1`) | O código da DLL sobre um jogo de mentira, em dois bridges: corpo que anda, teleporta e volta se o jogo o apagar; golpe, morte e saque, também pela mão do VR; baús, avisos e nomes; personagem de missão que não morre nem se liga; tudo solto no fim da sala e na queda. Com as regras do C#: `CyberpunkCoopTests`, que pede `cargo build -p mb-cyberpunk-coop --example jogo_falso` e `MODBRIDGE_BRIDGE_EXE` |
| Co-op do Dark Souls III (`mb-darksouls3-coop`, `darksouls3_coop_e2e`, só em `127.0.0.1`) | O código da DLL sobre um jogo de mentira, em dois bridges: corpo que anda, volta se cair ou se o jogo o apagar, e some no fim; vida e morte do host; a imitação de um golpe não fere; marcas que valem nos dois saves, recusadas no carregamento. Com as regras do C#: `DarkSouls3CoopTests`, que pede `cargo build -p mb-darksouls3-coop --example almas_falsas` e `MODBRIDGE_BRIDGE_EXE`. `ARealGame_ReceivesAFriend` (o jogo como convidado) e `ARealGame_HostsAFriend` (como host) usam o jogo de verdade, aberto antes por quem testa e com save de teste: só rodam com `MODBRIDGE_DS3_AO_VIVO` (a pasta das anotações). `ARealGame_OverAWiredNetwork` põe o jogo de verdade como convidado de um host de verdade, com 75 ms no meio (`cargo build -p mb-peer --example fio`), e obedece a um arquivo de ordens (`filme` faz os inimigos do host repetirem uma luta gravada, e `grava` anota onde cada um esteve, para comparar os dois lados); só roda se houver um arquivo `rede-de-verdade` nessa pasta. A sala continua se o jogo fechar |

Regra: testes unitários não abrem o jogo, não pedem nada ao usuário e não dependem do driver
ViGEmBus. Testes do `mb-media` que exigem Windows ficam marcados para rodar só no Windows.

## 3. Integração no C# (contra o mock)

```powershell
cd bridge; cargo build -p modbridge-bridge-app; cd ..
$env:MODBRIDGE_BRIDGE_EXE = (Resolve-Path bridge/target/debug/modbridge-bridge.exe).Path
dotnet test --solution host/ModBridge.sln
```

Os testes sobem o executável apontado por `MODBRIDGE_BRIDGE_EXE` com o adaptador mock
(`--mock`, `--no-prompt`, portas livres) e esperam a linha `MODBRIDGE_READY ...` no stdout antes
de começar. No CI, o job `ponte` compila o executável, e as partes do host o baixam e definem a variável.

**No CI, um pull request leva no máximo 10 minutos ao todo**, e roda só o que os arquivos alterados podem afetar. A main não repete os testes: só guarda a
compilação das dependências, que os PRs reaproveitam. A tag de uma versão roda tudo.

- [partes-ci.py](../tools/partes-ci.py) decide as partes e divide o Rust entre máquinas. Na dúvida, roda: um arquivo que ele não conhece roda tudo, e um crate
  novo entra na parte `resto`. `python tools/partes-ci.py --conferir` testa a escolha.
- Host: [testes-host.ps1](../tools/testes-host.ps1) (`-Listar` mostra o que cada parte roda). A parte `resto` funciona do mesmo jeito.
- Os testes que desenham na placa por software, ou que param as threads do processo, rodam um de cada vez dentro do conjunto deles.

O que precisa estar coberto:

- `ListSessions` mostra `mock-1`; `GetCapabilities` traz as capacidades do mock e as do bridge.
- `Ping` sem sessão e com sessão (`link_rtt_us` preenchido).
- Um caminho feliz por serviço: `Player`, `World`, `Npc`, `Companion`, `Perception`, contra o mock.
- Erros: entidade inexistente → `NOT_FOUND`; `session` vazio com duas sessões →
  `FAILED_PRECONDITION`; capacidade ausente → `UNIMPLEMENTED`.
- `Events.Subscribe` com filtro de tipo e de entidade.
- As contas das telas do Studio, sem abrir o Studio: `node --test host/tests/ModBridge.Studio.Ui/*.mjs`.
- **Os scripts de exemplo de `host/scripts/` rodam contra o mock**: os mesmos que depois rodam
  contra o Minecraft, sem alteração.

### IA local (motor-llm)

Os testes de IA não precisam do motor de verdade: o `FakeMotor` (`host/tests/ModBridge.Testing`) é um servidor do
protocolo `motorllm.v1` num named pipe próprio, com respostas programáveis (`Responder`) e a lista dos pedidos
recebidos (`Requests`). Detalhes no [IA-CONTRACTS.md §7](IA-CONTRACTS.md#7-testes).

- `ModBridge.Ai.Tests`: o cliente (`Llm/`), a camada de IA sem bridge (`Ai/`: perfis, pedido, reserva, votação,
  roteador, rastro, memória, `PreviewAsync`) e `RealMotor/` — contra o motor real, pulado se o pipe `motor-llm` não
  existir.
- `ModBridge.IntegrationTests/Ai/`: contexto do jogo e ferramentas de jogo contra o mock, cérebros (ciclo, pendente
  sem fila, cancelamento por evento, limite, reserva, "só registrar", hot reload) e os exemplos `ia/`
  (`ExamplesAiTests`: compilam sem erro nem aviso, manifesto com os perfis `visao`/`rapido`, e rodam contra o mock
  **sem** o motor — `AiMotors.DefaultAddress` num pipe inexistente — e **com** o `FakeMotor`).
- Com o motor aberto, rode também os exemplos `ia/` à mão e confira o painel IA do Studio ([IA.md](IA.md)).

### Mesmo script, dois alvos

1. Rode o host com o bridge em `--mock` e anote o comportamento de cada script de exemplo.
2. Rode o host com o bridge sem `--mock` e o Minecraft conectado (sessão `minecraft-1`).
3. Os scripts não mudam. Diferenças aceitáveis: só as que vêm de capacidades declaradas de forma
   diferente (o script deve checar `GetCapabilities` e se adaptar).

## 4. Mundo de teste fixo (Minecraft)

Todos os testes manuais usam o mesmo mundo, para que posições, distâncias e resultados esperados
sejam sempre os mesmos.

### 4.1 Criar o mundo

No cliente de desenvolvimento (`cd modbridge-conectores/conectores/minecraftjavaedition/fabric; .\gradlew.bat runClient`):

| Opção | Valor |
| --- | --- |
| Nome | `ModBridge Teste` |
| Modo de jogo | Criativo (troque para Sobrevivência só nos testes de combate) |
| Dificuldade | Fácil |
| Permitir comandos | Sim |
| Tipo de mundo | Superplano, predefinição clássica (grama em y = −61; o jogador pisa em **y = −60**) |
| Semente | `modbridge` |
| Gerar estruturas | Não |
| Regras do jogo | Desligar: spawn natural de mobs, ciclo do dia, ciclo do clima |

O mundo fica em `modbridge-conectores/conectores/minecraftjavaedition/fabric/run/saves/ModBridge Teste` (ignorado pelo Git).

> A verificação da v0.1 (docs/VERIFICACAO-v0.1.md) usou uma variante mais simples: o mundo padrão
> da semente `modbridge` gerado pelo `runServer`, copiado para `run/saves/modbridge-test`, com
> `allowCommands` ligado, e aberto direto com
> `gradlew runClient --args="--quickPlaySingleplayer modbridge-test"`. Os roteiros do
> `ModBridge.E2E` funcionam nos dois. Guarde uma cópia
zipada **depois** do passo 4.2 e restaure antes de cada rodada de testes; ou recrie com os comandos
abaixo, que são a referência.

### 4.2 Montar o cenário

Rode no chat do jogo, na ordem:

```
/setworldspawn 0 -60 0
/time set noon
/weather clear
/tp @s 0.5 -60 0.5 0 0
/fill 5 -60 -3 5 -57 3 minecraft:stone
/setblock 0 -60 -6 minecraft:bell[attachment=floor,facing=north]
/summon minecraft:villager 0.5 -60 8.5 {NoAI:1b,PersistenceRequired:1b,CustomName:"obs_visivel",Rotation:[180f,0f]}
/summon minecraft:villager 10.5 -60 0.5 {NoAI:1b,PersistenceRequired:1b,CustomName:"obs_parede",Rotation:[90f,0f]}
/summon minecraft:villager -8.5 -60 0.5 {NoAI:1b,PersistenceRequired:1b,CustomName:"obs_costas",Rotation:[90f,0f]}
/summon minecraft:pig -4.5 -60 -4.5 {PersistenceRequired:1b,CustomName:"npc_porco"}
```

Mapa esquemático visto de cima, fora de escala (x cresce para a direita/leste, z cresce para
baixo/sul; no Minecraft, yaw 0 = olhando para +z):

```
            x: -8.5   -4.5    0.5     5    10.5
 z = -6                        S                    S = sino
 z = -4.5           P                               P = npc_porco
 z = -3..3                            #             # = parede de pedra (x = 5, z -3..3, 4 de altura)
 z =  0.5    C <               J      #    < B      J = jogador (olha para o sul)
                                                    C = obs_costas (olha para oeste: de costas para J)
                                                    B = obs_parede (olha para oeste: para J, mas a parede bloqueia)
 z =  8.5                      V ^                  V = obs_visivel (olha para o norte: para J)
```

| Entidade | Posição | Olhando para | Distância até o jogador | Distância até o sino |
| --- | --- | --- | --- | --- |
| Jogador | (0.5, −60, 0.5) | sul (+z), yaw 0 | — | ≈ 6 m |
| `obs_visivel` | (0.5, −60, 8.5) | norte, yaw 180 | 8 m | ≈ 14 m |
| `obs_parede` | (10.5, −60, 0.5) | oeste, yaw 90 | 10 m (parede no meio) | ≈ 11,7 m (som atravessa a parede) |
| `obs_costas` | (−8.5, −60, 0.5) | oeste, yaw 90 (de costas) | 9 m | ≈ 10,8 m (sem obstáculo) |
| `npc_porco` | (−4.5, −60, −4.5) | livre (tem IA) | ≈ 7 m | ≈ 4,7 m |

Os observadores têm `NoAI` para não saírem do lugar; o porco tem IA para os testes de navegação.

### 4.3 Parâmetros de percepção do cenário

Antes dos testes de percepção, fixe os parâmetros padrão (o protocolo não define valores
padrão, então o teste não depende deles):

```
SetPerceptionParams { observer_id: "" , params { fov_deg: 120, vision_range_m: 32, hearing_range_m: 24, occlusion: true, hearing_threshold: 0.05 } }
```

Resultado esperado, com o jogador parado na posição inicial e o sino tocado (clique direito no
sino):

| Observador | Vê o jogador? | Ouve o sino? |
| --- | --- | --- |
| `obs_visivel` | **sim**: `line_of_sight = true`, `angle_deg` ≈ 0 | sim, `occluded = false` |
| `obs_parede` | **não**: ausente de `seen` ou com `line_of_sight = false` (parede) | abafado: `occluded = true` e `volume` menor que o de `obs_costas` (ou não ouve, se ficar abaixo do limiar) |
| `obs_costas` | **não**: fora do campo de visão (`angle_deg` ≈ 180) | sim, `occluded = false` |

E, andando com o jogador para trás da parede (ex.: `/tp @s 7.5 -60 0.5`), `obs_parede` passa a
vê-lo e `obs_visivel` deixa de ver (a parede fica entre os dois), gerando `perception.changed`
com `gained_seen`/`lost_seen`.

## 5. Checklist manual por fase

Rode com o bridge **sem** `--mock`, o cliente de desenvolvimento no mundo de teste e o host
conectado. Anote o resultado na tabela de verificação do [ROADMAP.md](ROADMAP.md).

### Fase 0 — Fundação

- [ ] `cargo build --workspace`, `dotnet build host/ModBridge.sln` e `./gradlew build` passam.
- [ ] `modbridge-bridge --mock` imprime `MODBRIDGE_READY` e `Ping` funciona pelo bench.
- [ ] `git grep -n "Minecraft\|minecraft" -- bridge/crates/mb-core bridge/crates/mb-server proto host/src/ModBridge.Sdk`
      só encontra comentários de exemplo (nenhum tipo, constante ou lógica).

### Fase 1 — Fatia vertical

- [ ] Ao entrar no mundo, o log do jogo mostra `[ModBridge]` conectado nos dois lados;
      `modbridge status` mostra `minecraft-1` com `SIDE_CLIENT` e `SIDE_SERVER`.
- [ ] Fechar o bridge não trava o jogo (FPS estável); reabrir o bridge → o mod reconecta sozinho
      em até ~5 s.
- [ ] `GetPlayers` devolve o jogador em (0.5, −60, 0.5) com vida 20 e tag `local`.
- [ ] `ListNpcs` com `near` = jogador e `radius_m = 16` devolve os três observadores e o porco.
- [ ] O host assinado em `entity.*` imprime `entity.damaged` ao bater no porco.
- [ ] Parado, quase nenhum `TickSnapshot` chega (só quando algo muda); andando, chegam deltas.
- [ ] Benchmark com sessão registrado ([benchmarks/README.md](benchmarks/README.md)).

### Fase 2 — Protagonista e mídia

- [ ] `SetMovement { forward: 1, duration_ms: 2000 }` → o jogador anda ~8–9 blocos para o sul e
      para sozinho.
- [ ] `Look { rotation { yaw: 90 } }` → olha para oeste; `Look { entity_id: <obs_visivel> }` → olha
      para ele.
- [ ] `Jump`; `Attack` com o porco na mira → `entity.damaged`; `UseItem { hand: "main", hold_ms: 1000 }`
      com um arco → dispara.
- [ ] `Chat { message: "olá" }` aparece no chat; `Chat { message: "/time set night" }` executa.
- [ ] Servidor dedicado sem cliente (`.\gradlew.bat runServer`): a sessão só tem `SIDE_SERVER`,
      as capacidades do cliente não aparecem e comandos do protagonista respondem
      `UNAVAILABLE` (o adaptador declara a capacidade, mas o lado cliente não está conectado;
      [CONTRACTS.md §4](CONTRACTS.md#4-capacidades)). Um cliente que entrar nesse servidor a partir de outra
      JVM vira uma **outra** sessão (outro `instance_id`), só com o lado cliente.
- [ ] `SendKeys` (`W` com `hold_ms: 1000`, `focus_window: "Minecraft"`) → anda; `SendMouse`
      `MOVE_RELATIVE` → a câmera gira.
- [ ] `SendGamepad` (com o driver instalado): o Minecraft Java não lê controles sem mod, então
      confira no `joy.cpl` (Controladores de jogo do Windows) que o controle Xbox 360 virtual
      aparece e reage.
- [ ] `StartScreenCapture { session }` → `frames_written` cresce; o leitor do SDK lê um quadro
      BGRA8 de no máximo 1280×720.
- [ ] `StartAudioCapture { session }` → `audio_bytes_written` cresce enquanto o jogo toca som.

### Fase 3 — Ambiente e NPCs

- [ ] `SetTime` (0 e 600 000 ms), `GetWorld` reflete; `SetWeather` `rain` → `thunder` → `clear`.
- [ ] `SetBlock` coloca e remove um bloco; `SpawnEntity { type: "minecraft:husk" }` devolve o
      `EntityState`; `Despawn` remove.
- [ ] Em Sobrevivência, com um husk: `GetNpc` com goals mostra goals ativos (`running`) e
      `target` = jogador; eventos `entity.target_changed` e `entity.goal_changed` chegam.
- [ ] `MoveTo` leva o porco até (−4.5, −60, 10.5); `Follow` faz o porco seguir o jogador;
      `Follow { stop: true }` para.
- [ ] `AttackTarget` faz o husk atacar o porco; morte gera `entity.died` com `cause`.
- [ ] `LookAt`, `PlayAnimation` (uma animação listada no README do mod) e `Say` (mensagem para
      quem está no raio).

### Fase 4 — Percepção

- [ ] Cenário da seção 4.3: resultados da tabela conferem.
- [ ] `perception.changed` ao mover o jogador para trás da parede.
- [ ] Mudar `fov_deg` para 360 → `obs_costas` passa a ver o jogador.

### Fase 5 — Companheiro

- [ ] `SpawnCompanion { name: "P2" }` → aparece ao lado do jogador com o modelo próprio (não é
      skin de mob vanilla) e animações de andar e parado.
- [ ] Aparece em `ListCompanions` com a tag `companion` e **não** aparece em `ListNpcs`.
- [ ] `ControlCompanion`: `follow` (segue o dono), `move_to`, `attack` (husk), `pick_up` (item
      jogado no chão), `give` (o jogador recebe), `say`, `look_at`, `play_animation`, `stop`.
- [ ] `companion.action_finished` ao chegar no destino do `move_to`.
- [ ] Clique direito no companheiro → `companion.interact` com `hand`, `item` e `sneaking`
      (repetir agachado: `sneaking = true`).
- [ ] `DespawnCompanion` remove.

### Fase 6 — Hot reload

- [ ] Editar um script de exemplo e salvar → novo comportamento em menos de 1 s (o host mostra o
      tempo da recarga), sem reiniciar jogo nem host.
- [ ] Erro de sintaxe → console mostra arquivo, linha e coluna; a versão anterior continua
      rodando; corrigir → volta a funcionar.
- [ ] Estado preservado entre versões (ex.: um contador continua de onde parou).
- [ ] Teste de 100 recargas (seção 7).

### Fase 7 — Endurecimento

- [ ] Fechar o jogo → `session.closed`; o host continua de pé e retoma quando o jogo volta.
- [ ] Comando para um lado que travou (ex.: jogo pausado no depurador) → `DEADLINE_EXCEEDED` em
      ~2 s, sem afetar outros comandos.
- [ ] Os três scripts de exemplo rodam contra o mock e contra o Minecraft sem mudança.
- [ ] Benchmark repetido e registrado.

## 6. Com e sem Fabric API

O mod depende só do Fabric Loader (e do Mixin que vem com ele); o Fabric API é opcional.

| Execução | Comando | O que conferir |
| --- | --- | --- |
| Sem Fabric API (padrão) | `.\gradlew.bat runClient` | Checklists das fases 1–5 passam |
| Com Fabric API | `.\gradlew.bat runClient -PwithFabricApi` | Mesmos checklists (versão rápida: fases 1, 3 e 5); log sem erros ou avisos de conflito de mixin |
| Instalação real | Launcher com Fabric Loader 0.20.1, com e sem o jar do Fabric API na pasta `mods` | O mod carrega e conecta nos dois casos |

Se aparecer conflito de mixin, anote a classe e o método: a mitigação é deixar o mixin menor ou
ajustar a prioridade dele.

## 7. Hot reload: teste de 100 recargas

Objetivo: provar que recarregar não vaza memória nem fica mais lento.

1. Copie um script de exemplo para `host/scripts/HotReloadProbe.cs` e coloque nele uma constante
   que ele imprime no `OnStart`, por exemplo `const string Rev = "rev-0";`.
2. Rode o bridge com `--mock` e o host. Anote a memória do host depois da primeira carga:
   `dotnet-counters monitor -n ModBridge.Host System.Runtime` (contadores "GC Heap Size" e
   "Number of Assemblies Loaded"), ou `Get-Process ModBridge.Host | Select-Object PrivateMemorySize64`.
3. Rode o laço:

   ```powershell
   $f = "host/scripts/HotReloadProbe.cs"
   for ($i = 1; $i -le 100; $i++) {
       (Get-Content $f -Raw) -replace 'rev-\d+', "rev-$i" | Set-Content $f -NoNewline -Encoding utf8
       Start-Sleep -Milliseconds 1500
   }
   ```

4. Espere 10 s e meça de novo.

Critérios:

- [ ] O console mostra `rev-1` ... `rev-100`, cada recarga em menos de 1 s.
- [ ] "Number of Assemblies Loaded" volta ao patamar inicial (não cresce ~100).
- [ ] "GC Heap Size" depois de estabilizar fica dentro de ±10 % do valor inicial.
- [ ] Nenhuma exceção no host.

Apague `HotReloadProbe.cs` no fim.

## 8. ViGEmBus: fluxo de consentimento

Teste manual, de preferência no **Windows Sandbox** (Windows 11 Pro) ou numa VM, para ter uma
máquina sem o driver. Copie para lá um `modbridge-bridge.exe` e um `modbridge.exe` de release (se
faltar o Visual C++ Redistributable no Sandbox, instale-o ou compile com
`RUSTFLAGS="-C target-feature=+crt-static"`). Apague `%LOCALAPPDATA%\ModBridge\bridge.json` entre
os cenários.

| # | Cenário | Esperado |
| --- | --- | --- |
| A | Sem driver, console interativo, responder `n` (ou Enter) | O bridge segue; log com o motivo; `input.gamepad` ausente de `GetCapabilities`; `GetInputStatus.gamepad_reason` preenchido; `bridge.json` com `gamepad.decision = declined`; ao reiniciar, **não** pergunta de novo |
| B | Sem driver, `--no-prompt` | Não pergunta; `input.gamepad` ausente; `bridge.json` sem decisão gravada |
| C | Sem driver, stdin redirecionado (sem console) | Não pergunta |
| D | Sem driver, responder `s`, aceitar o UAC | Baixa para `%LOCALAPPDATA%\ModBridge\downloads\`, confere SHA-256 e assinatura, instala, detecta de novo; `input.gamepad` disponível; `SendGamepad` aparece no `joy.cpl` |
| E | Sem driver, responder `s`, **recusar** o UAC | Falha tratada: só `input.gamepad` desativado, motivo no log e em `gamepad_reason`; teclado, mouse e captura funcionam |
| F | Sem rede, responder `s` | Falha de download tratada como em E |
| G | Depois de A, rodar `modbridge setup gamepad` | Pergunta (ou não, com `--yes`), instala e grava `accepted` |
| H | Driver já instalado (≥ 1.17) | Não pergunta nada; `input.gamepad` disponível |

Na máquina de desenvolvimento, o driver pode ser removido em Configurações → Aplicativos
instalados ("Nefarius Virtual Gamepad Emulation Bus Driver"), mas o Sandbox é mais seguro.

## 9. Roteiros ponta a ponta automatizados (`ModBridge.E2E`)

`host/tools/ModBridge.E2E` executa os roteiros deste documento contra o jogo real (bridge rodando e
Minecraft conectado; mundo com cheats para os roteiros que usam `/summon` e `/fill`):

```
dotnet run --project host/tools/ModBridge.E2E -- client     # singleplayer completo
dotnet run --project host/tools/ModBridge.E2E -- server     # servidor dedicado
dotnet run --project host/tools/ModBridge.E2E -- los        # visão com e sem parede
```

A lista completa de roteiros está no topo de `Program.cs`. O resultado da v0.1 está em
[VERIFICACAO-v0.1.md](VERIFICACAO-v0.1.md).

### Voz com dois jogadores (`vozmp`)

Com o servidor dedicado (`runServer`) e dois clientes chamados `Alice` (op) e `Bob` (`runClient` com
`--args="--username Bob --gameDir <pasta própria> --quickPlayMultiplayer 127.0.0.1:25565"`), o roteiro põe a companheira
entre os dois e fala três vezes. Para medir sem caixa de som, abra cada cliente com `ALSOFT_DRIVERS=wave` e
`ALSOFT_CONF` apontando para um arquivo com `[wave]` e `file = <saída>.wav`: o jogo grava em estéreo o que tocaria.

## 10. Registro dos resultados

- Status por fase: coluna "Verificação" do [ROADMAP.md](ROADMAP.md) (`ok`, `falhou: <motivo>`).
- Latência: um arquivo por rodada em `docs/benchmarks/` ([como](benchmarks/README.md)).
- Falhas viram issues no `evmach-os/modbridge` com o rótulo da fase (`fase-N`).
