# ModBridge — Baldur's Gate 3 (fase 9)

> Veja também: [guia de uso do BG3](../../docs/jogos/bg3/README.md) (o que já funciona e como rodar)
> e o [guia geral](../../docs/COMO-RODAR.md).

**Status:** preparado, sem código de jogo. O adaptador `bridge/adapters/bg3` (`mb-adapter-bg3`)
é um stub que declara **zero capacidades**. Esta pasta guarda o lado de conteúdo do jogo (goal do
Osiris e notas de templates) e o plano técnico.

BG3 é o primeiro jogo depois do Minecraft porque tem ferramenta oficial de conteúdo (o **Larian
Toolkit**) e uma linguagem de história nativa (o **Osiris**) que já expõe personagens, status e
eventos.

## Regra: só código próprio + ferramentas oficiais

- **Sem** Script Extender (BG3SE), sem Native Mod Loader, sem bibliotecas de modding de
  terceiros. Tudo o que o Script Extender oferece (acesso a entidades, chamadas do Osiris) é
  reconstruído no nosso código.
- **Pode**: Larian Toolkit (oficial), o próprio Osiris do jogo, o gerenciador de mods oficial do
  jogo, bibliotecas gerais em Rust.

## Abordagem técnica

```
 bg3.exe / bg3_dx11.exe
   └─ importa <proxy>.dll ── nossa DLL Rust ── repassa ──► System32\<proxy>.dll
        ├─ mb-loader ─────── versão do executável, pattern scan, hooks           (fase 8, comum)
        ├─ shim BG3 ──────── fila de comandos aplicada no laço do jogo
        │    ├─ Osiris ───── recebe eventos (hook no despacho de eventos) e chama funções nativas
        │    └─ ECS ──────── lê componentes das entidades (posição, vida, status) para o TickSnapshot
        └─ cliente Game Link ══ TCP 127.0.0.1:47800 ══► bridge sidecar (sessão "bg3-1")

 Mod de conteúdo (pak feito no Larian Toolkit)
   ├─ Mods/ModBridge/Story/RawFiles/Goals/ModBridge.txt   goal do Osiris (ponte fina com a DLL)
   └─ Public/ModBridge/...                                template de personagem do companheiro
```

1. **Proxy DLL própria** (`mb-loader`): o executável importa uma DLL de sistema; colocamos a
   nossa com o mesmo nome em `<jogo>\bin\`, ela repassa os exports para a original e inicia o
   shim numa thread própria (nunca dentro do `DllMain`).
2. **Osiris**: o motor de história do jogo. A DLL localiza o Osiris no executável por pattern
   scan e:
   - intercepta o despacho de eventos (`Died`, `AttackedBy`, `StatusApplied`, `EnteredCombat`...)
     e os converte em eventos `entity.*`;
   - chama funções nativas do Osiris (mover personagem, aplicar status, criar personagem a partir
     de template, tocar animação) para atender comandos;
   - lê e escreve bancos (`DB_*`) definidos no nosso goal, que servem de fila de pedidos e
     resultados quando for mais simples resolver algo em regra do Osiris.
3. **Entidades (ECS)**: BG3 guarda personagens num mundo de entidades com componentes. Para o
   `TickSnapshot` (posição, rotação, vida, status) a DLL lê os componentes direto, sem passar pelo
   Osiris a cada tick. Este é o pedaço que o Script Extender faz hoje e que precisamos
   reconstruir.
4. **Tick**: um hook no laço de atualização do jogo drena a fila de comandos e monta o snapshot.
   A rede roda em threads próprias; o laço do jogo nunca espera.
5. **Game Link**: a DLL fala com o bridge sidecar como o mod do Minecraft (`Hello{game:"bg3",
   side: SIDE_BOTH}`), então host, SDK e scripts não mudam.

### Como o shim é carregado

| Item | Valor |
| --- | --- |
| Executáveis | `<jogo>\bin\bg3.exe` (Vulkan) e `<jogo>\bin\bg3_dx11.exe` (DirectX 11) |
| Proxy | DLL de sistema importada pelos dois executáveis. Candidatas: `version.dll`, `winmm.dll`, `dxgi.dll`. Evitar o nome usado por outros carregadores populares para conviver com eles |
| Config | `<jogo>\bin\modbridge.toml` (mesmo formato nos três jogos; ver `games/witcher3/modbridge.toml`) |
| Log | `<jogo>\bin\modbridge.log` |
| Conteúdo | `ModBridge.pak` gerado pelo Larian Toolkit, ativado no gerenciador de mods do jogo |

### Conteúdo nativo (Osiris + Larian Toolkit)

- `Mods/ModBridge/Story/RawFiles/Goals/ModBridge.txt`: esqueleto do goal. Bancos de pedidos e
  resultados, regras de evento que a DLL observa. Sem lógica de mod: só tradução.
- `Public/ModBridge/README.md`: notas para criar no Toolkit o template de personagem do
  companheiro ("player 2").
- O Toolkit gera o resto (`meta.lsx`, pastas de localização, empacotamento).

### Mapeamento previsto (genérico → BG3)

| API genérica | BG3 |
| --- | --- |
| `Player` | Personagem controlado (líder do grupo); os outros membros do grupo também com tag `player` |
| `Npc` | Personagens fora do grupo; status ativos em `extra["statuses"]` |
| `Companion` | Personagem criado a partir do template próprio do Toolkit |
| `World` | Nível atual (`world`), sem hora do dia livre nem clima controlável: `world.time` e `world.weather` devem ficar `não` |
| Movimento do protagonista | BG3 é clicar-para-mover / controle: `player.movement` provavelmente `não`; o script pode usar `Input.SendGamepad` (o jogo aceita controle) ou `Npc.MoveTo` no próprio personagem |
| Eventos | `Died` → `entity.died`; `AttackedBy` → `entity.damaged`; `StatusApplied`/`StatusRemoved` → `extra` de `entity.updated`; `EnteredCombat` → `entity.target_changed` |
| Unidades | O jogo já usa metros; rotação em graus convertida do quaternion/ângulo do jogo |

### Maior risco

Reconstruir sozinho o acesso a entidades que o Script Extender oferece: localizar o mundo de
entidades, o registro de tipos de componente e o layout dos componentes, sem documentação
oficial, e manter isso funcionando a cada patch. Mitigação: começar só por leitura, assinaturas
por padrão de bytes, validação na inicialização e modo só leitura em versão desconhecida.

## Primeiro teste: `mb-media` (já funciona, sem shim)

O input virtual e a captura do `mb-media` atuam no sistema operacional e funcionam no BG3 hoje,
sem nenhuma DLL. É a primeira coisa a testar:

1. Bridge sem `--mock`; jogo aberto.
2. `Media.StartScreenCapture { window_title: "Baldur's Gate 3" }` e leitura de quadros pelo SDK.
3. `Media.StartAudioCapture` (sistema, ou `process_id` + `process_only`).
4. `Input.SendKeys { focus_window: "Baldur's Gate 3", ... }`, `Input.SendMouse` e, com o driver
   ViGEmBus, `Input.SendGamepad` (o BG3 tem modo controle).

## Capacidades (a preencher)

Todas `não` até a fase 9. As capacidades `input.*` e `media.*` vêm do bridge e não dependem do
shim.

| Capacidade | Suporte | Ideia de implementação |
| --- | --- | --- |
| `player.query` | não | Ler grupo e personagem controlado no ECS |
| `player.movement` | não | Provavelmente fica `não` (ver mapeamento) |
| `player.look` | não | Câmera do jogo; avaliar |
| `player.jump` | não | Ação de pulo do jogo; avaliar |
| `player.teleport` | não | Função de teleporte do Osiris |
| `player.use_item` | não | Usar item via Osiris |
| `player.attack` | não | Ação de ataque via Osiris |
| `player.chat` | não | Sem chat; avaliar texto flutuante |
| `world.query` | não | Nível atual, lista de níveis |
| `world.time` | não | — |
| `world.weather` | não | — |
| `world.block` | não | — |
| `world.spawn` | não | Criar personagem/item a partir de template (Osiris) |
| `world.despawn` | não | Remover entidade (Osiris) |
| `npc.query` | não | Personagens no ECS |
| `npc.goals` | não | Estado da IA do jogo; avaliar |
| `npc.move_to` | não | Mover personagem (Osiris) |
| `npc.follow` | não | Seguir (Osiris) |
| `npc.attack` | não | Entrar em combate / atacar (Osiris) |
| `npc.look_at` | não | Avaliar |
| `npc.animation` | não | Tocar animação (Osiris) |
| `npc.say` | não | Texto flutuante / barks (Osiris) |
| `companion.spawn` | não | Template próprio do Toolkit |
| `companion.control` | não | Mesmo caminho dos NPCs |
| `perception.vision` | não | Linha de visada do próprio jogo, se exposta; senão, cálculo nosso |
| `perception.hearing` | não | Avaliar |
| `events.entity` | não | Eventos do Osiris |
| `events.perception` | não | Depende de `perception.*` |
| `events.companion` | não | Diálogo/uso do companheiro → `companion.interact` |

## Teste de fumaça (a escrever)

Igual nos três jogos: **conecta, faz `Hello`, lista o player.**

1. Bridge rodando; jogo aberto com a DLL; um save carregado.
2. Esperar a sessão `bg3-1` em `ListSessions` (timeout de 60 s).
3. `GetCapabilities` contém `player.query`.
4. `GetPlayers` devolve ao menos um jogador com posição diferente de (0, 0, 0) e vida > 0.

Fica fora do CI (exige o jogo): teste opt-in, ligado por variável de ambiente, ao lado dos testes
de integração do host.

## TODOs

- TODO(fase-8, comum): crate `bridge/crates/mb-loader` com proxy DLL (repasse de exports), resolução de assinaturas por pattern scan e hooks em Rust, compartilhado por BG3, Witcher 3 e Cyberpunk.
- TODO(fase-8, comum): cliente Game Link em Rust reaproveitável pela DLL (mesmo framing do `mb-gamelink`) e leitura de `modbridge.toml`.
- TODO(fase-9, bg3): escolher o nome da proxy DLL pela tabela de imports de `bg3.exe` e `bg3_dx11.exe`.
- TODO(fase-9, bg3): localizar o Osiris (despacho de eventos e chamada de funções nativas) por pattern scan.
- TODO(fase-9, bg3): mapear personagens, status e eventos do Osiris para `Npc` e `Events`.
- TODO(fase-9, bg3): localizar o mundo de entidades (ECS) e ler posição, rotação, vida e status para o `TickSnapshot`.
- TODO(fase-9, bg3): NPC novo a partir de templates do Larian Toolkit para `Companion`.
- TODO(fase-9, bg3): preencher a tabela de capacidades acima e a constante do adaptador `mb-adapter-bg3`.
- TODO(fase-9, bg3): escrever o teste de fumaça (conecta, `Hello`, lista o player).
