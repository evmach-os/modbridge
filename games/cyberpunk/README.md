# ModBridge — Cyberpunk 2077 (fase 11)

> Veja também: [guia de uso do Cyberpunk](../../docs/jogos/cyberpunk/README.md) (o que já funciona e
> como rodar) e o [guia geral](../../docs/COMO-RODAR.md).

**Status:** preparado, só notas. O adaptador `bridge/adapters/cyberpunk` (`mb-adapter-cyberpunk`)
é um stub que declara **zero capacidades**. Não há arquivos de conteúdo nesta pasta porque, sem
redscript, o Cyberpunk não tem uma linguagem de script nativa que um mod próprio possa usar: tudo
passa pela DLL e pelo RTTI do motor. As notas de engenharia reversa ficam em
[docs/rtti-notes.md](docs/rtti-notes.md).

O Cyberpunk é o último jogo porque é o que mais exige engenharia reversa.

## Regra: só código próprio

- **Sem** RED4ext, red4ext-rs, redscript, Cyber Engine Tweaks (CET), ArchiveXL, TweakXL ou
  qualquer outro extender/biblioteca de modding de terceiros.
- **Pode**: o próprio executável e os dados oficiais do jogo, o sistema de reflexão (RTTI) do
  motor acessado pelo nosso código, bibliotecas gerais em Rust.

## Abordagem técnica

```
 Cyberpunk2077.exe
   └─ importa <proxy>.dll ── nossa DLL Rust ── repassa ──► System32\<proxy>.dll
        ├─ mb-loader ─────── versão do executável, pattern scan, hooks                 (fase 8, comum)
        ├─ acesso ao RTTI ── registro de tipos → classes, propriedades e funções por nome
        ├─ shim Cyberpunk ── hook no laço do jogo: drena comandos, aplica, monta snapshot
        └─ cliente Game Link ══ TCP 127.0.0.1:47800 ══► bridge sidecar (sessão "cyberpunk-1")
```

1. **Proxy DLL própria** carregada pelo executável; inicia o shim numa thread própria.
2. **RTTI da REDengine 4**: o motor registra em tempo de execução todos os tipos (classes,
   enums, structs), com nome, propriedades (nome, tipo, offset) e funções (nativas e de script).
   Achando o **registro de tipos** por pattern scan, o resto é resolvido **por nome**: offsets de
   propriedades e endereços de funções vêm do próprio jogo, o que sobrevive melhor a patches do
   que offsets fixos.
3. **Chamadas pelo RTTI**: a lógica de jogo que existe nos scripts oficiais (compilados em
   `r6\cache\final.redscripts`) pode ser **chamada** pela DLL através do RTTI, sem compilar
   script novo. Não adicionamos scripts (isso exigiria o compilador redscript, de terceiros).
4. **Tick**: hook num ponto de atualização por frame do jogo; comandos aplicados ali, rede em
   threads próprias.
5. **Companheiro**: NPC criado pelo sistema de spawn do próprio jogo a partir de um registro de
   personagem existente (TweakDB), com aparência existente. Modelo novo exigiria empacotar
   arquivos `.archive` com ferramentas não oficiais: fora do escopo.
6. **Game Link** igual ao do Minecraft (`Hello{game:"cyberpunk", side: SIDE_BOTH}`).

### Como o shim é carregado

| Item | Valor |
| --- | --- |
| Executável | `<jogo>\bin\x64\Cyberpunk2077.exe` |
| Proxy | DLL de sistema importada pelo executável. Candidatas: `version.dll`, `winmm.dll`, `dxgi.dll`. Carregadores populares de terceiros já usam alguns desses nomes; escolher outro ou encadear (`chain` no `modbridge.toml`) para conviver com eles |
| Config | `<jogo>\bin\x64\modbridge.toml` (mesmo formato de `games/witcher3/modbridge.toml`) |
| Log | `<jogo>\bin\x64\modbridge.log` |
| Conteúdo | Nenhum (sem scripts próprios, sem `.archive`) |

### Mapeamento previsto (genérico → Cyberpunk)

| API genérica | Cyberpunk |
| --- | --- |
| `Player` | `PlayerPuppet` do jogador local |
| `Npc` | `NPCPuppet` próximos; atitude, alvo e estado de IA em `extra` quando não couberem nos campos |
| `World` | Hora do dia e clima do jogo (sistemas de tempo e clima); spawn por registro de personagem |
| `Companion` | NPC de registro existente, controlado por comandos de IA do próprio jogo |
| Unidades | Metros; eixo vertical **Z** (documentar em `params["convention"]` de `player.look`) |

### Maior risco

O maior esforço de engenharia reversa dos quatro jogos: sem RED4ext, achar e usar o registro de
tipos, a chamada de funções pelo RTTI e um ponto de tick seguro é todo trabalho nosso, e cada
atualização do jogo pode quebrar assinaturas. Mitigação: resolver tudo por nome a partir do
registro de tipos (só o registro e poucas funções por assinatura), validar na inicialização,
modo só leitura em versão desconhecida e começar só por leitura de estado.

## Primeiro teste: `mb-media` (já funciona, sem shim)

O input virtual e a captura do `mb-media` atuam no sistema operacional e funcionam no Cyberpunk
hoje, sem nenhuma DLL. É a primeira coisa a testar:

1. Bridge sem `--mock`; jogo aberto.
2. `Media.StartScreenCapture { window_title: "Cyberpunk 2077" }` e leitura de quadros pelo SDK.
3. `Media.StartAudioCapture`.
4. `Input.SendKeys { focus_window: "Cyberpunk 2077", ... }`, `Input.SendMouse` e, com o driver
   ViGEmBus, `Input.SendGamepad` (o jogo tem suporte nativo a controle Xbox).

## Capacidades (a preencher)

Todas `não` até a fase 11. `input.*` e `media.*` vêm do bridge.

| Capacidade | Suporte | Ideia de implementação |
| --- | --- | --- |
| `player.query` | não | Posição, orientação e vida do `PlayerPuppet` pelo RTTI |
| `player.movement` | não | Input do jogo; avaliar |
| `player.look` | não | Câmera/orientação do jogador |
| `player.jump` | não | Avaliar |
| `player.teleport` | não | Teleporte do próprio jogo |
| `player.use_item` | não | Avaliar |
| `player.attack` | não | Avaliar |
| `player.chat` | não | Sem chat; mensagem na HUD |
| `world.query` | não | Hora, clima |
| `world.time` | não | Sistema de tempo do jogo |
| `world.weather` | não | Sistema de clima do jogo |
| `world.block` | não | — |
| `world.spawn` | não | Sistema de spawn de entidades por registro do TweakDB |
| `world.despawn` | não | Remoção pelo mesmo sistema |
| `npc.query` | não | `NPCPuppet` próximos |
| `npc.goals` | não | Estado de IA; avaliar |
| `npc.move_to` | não | Comando de IA de mover |
| `npc.follow` | não | Comando de IA de seguir |
| `npc.attack` | não | Comando de IA de combate/alvo |
| `npc.look_at` | não | Avaliar |
| `npc.animation` | não | Workspots/animações do jogo |
| `npc.say` | não | Avaliar |
| `companion.spawn` | não | Spawn de registro existente |
| `companion.control` | não | Mesmo caminho dos NPCs |
| `perception.vision` | não | Cálculo nosso ou sistema de percepção do jogo, se acessível |
| `perception.hearing` | não | Avaliar |
| `events.entity` | não | Hooks em funções de dano/morte resolvidas pelo RTTI |
| `events.perception` | não | Depende de `perception.*` |
| `events.companion` | não | Interação com o companheiro → `companion.interact` |

## Teste de fumaça (a escrever)

Igual nos três jogos: **conecta, faz `Hello`, lista o player.**

1. Bridge rodando; jogo aberto com a DLL; um save carregado.
2. Esperar a sessão `cyberpunk-1` em `ListSessions` (timeout de 60 s).
3. `GetCapabilities` contém `player.query`.
4. `GetPlayers` devolve o jogador com posição diferente de (0, 0, 0) e vida > 0.

Fica fora do CI (exige o jogo): teste opt-in, ligado por variável de ambiente.

## TODOs

- TODO(fase-8, comum): crate `bridge/crates/mb-loader` com proxy DLL, pattern scan e hooks em Rust, compartilhado por BG3, Witcher 3 e Cyberpunk; a DLL do Cyberpunk reaproveita tudo.
- TODO(fase-11, cyberpunk): localizar o registro de tipos do RTTI (ver docs/rtti-notes.md).
- TODO(fase-11, cyberpunk): ler player e NPCs.
- TODO(fase-11, cyberpunk): spawn de NPC e animações.
- TODO(fase-11, cyberpunk): escolher o nome da proxy DLL pela tabela de imports do `Cyberpunk2077.exe`.
- TODO(fase-11, cyberpunk): preencher a tabela de capacidades e a constante do adaptador `mb-adapter-cyberpunk`.
- TODO(fase-11, cyberpunk): escrever o teste de fumaça (conecta, `Hello`, lista o player).
