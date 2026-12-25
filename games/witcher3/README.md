# ModBridge — The Witcher 3 (fase 10)

> Veja também: [guia de uso do Witcher 3](../../docs/jogos/witcher3/README.md) (o que já funciona e
> como rodar) e o [guia geral](../../docs/COMO-RODAR.md).

**Status:** preparado, sem código de jogo. O adaptador `bridge/adapters/witcher3`
(`mb-adapter-witcher3`) é um stub que declara **zero capacidades**. Esta pasta guarda o
WitcherScript próprio (esqueleto), a config da DLL e o plano técnico.

O Witcher 3 vem depois do BG3 porque tem ferramentas oficiais (**REDkit** e o compilador de
**WitcherScript** do próprio jogo), mas a ponte entre script e código nativo é pouco documentada.

## Regra: só código próprio + ferramentas oficiais

- **Sem** extenders ou carregadores de terceiros (nenhum "script extender", nenhum loader de
  ASI/plugins de terceiros) e sem depender de outros mods.
- **Pode**: WitcherScript compilado pelo próprio jogo, REDkit (oficial), a pasta `mods` do jogo,
  bibliotecas gerais em Rust.

## Abordagem técnica

Duas peças próprias, cada uma fazendo o que a outra não consegue:

| Peça | Faz | Não consegue |
| --- | --- | --- |
| **WitcherScript** (`modbridge.ws`) | Usa a API de alto nível do jogo: atores, NPCs, IA, animações, criação de entidades, tempo e clima | Abrir socket, falar com o bridge |
| **DLL Rust** (proxy DLL) | Rede (Game Link), filas, hooks, leitura de memória | Chamar com segurança a lógica de jogo que só existe em script |

```
 witcher3.exe
   └─ importa <proxy>.dll ── nossa DLL Rust ── repassa ──► System32\<proxy>.dll
        ├─ mb-loader ────── versão do executável, pattern scan, hooks                 (fase 8, comum)
        ├─ funções nativas registradas no RTTI do jogo ◄──── chamadas pelo modbridge.ws
        │    ModBridge_PollCommand / PushResult / PushEntity / PushEvent ...
        └─ cliente Game Link ══ TCP 127.0.0.1:47800 ══► bridge sidecar (sessão "witcher3-1")

 mods\modModBridge\content\scripts\local\modbridge.ws
   └─ CModBridge.OnTick (timer no jogador): drena comandos, aplica, envia estado e eventos
```

1. **Proxy DLL própria** carregada pelo `witcher3.exe`; inicia o shim numa thread própria.
2. **Funções nativas para o WitcherScript**: a DLL registra funções próprias no sistema de tipos
   (RTTI) do motor, antes de o jogo compilar os scripts. O `.ws` as declara com
   `import function` e as chama no tick. Este é o ponto pouco documentado.
3. **Tick no script**: um timer no jogador chama `CModBridge.OnTick`, que drena a fila de
   comandos da DLL, aplica na thread do jogo e devolve resultados, entidades e eventos. A rede
   continua na DLL; o script nunca espera a rede.
4. **Sem substituir arquivos do jogo**: o gancho no jogador usa as anotações nativas do compilador
   de scripts (`@addField`, `@addMethod`, `@wrapMethod`, suportadas pelo jogo desde o patch 4.04,
   a confirmar na versão alvo), em vez de editar scripts vanilla.
5. **REDkit** para conteúdo: template de NPC do companheiro e, se preciso, animações.
6. **Game Link** igual ao do Minecraft (`Hello{game:"witcher3", side: SIDE_BOTH}`).

### Como o shim é carregado

| Item | Valor |
| --- | --- |
| Executável | `<jogo>\bin\x64\witcher3.exe` (DX11) ou `<jogo>\bin\x64_dx12\witcher3.exe` (DX12) |
| Proxy | DLL de sistema importada pelo executável. Candidatas: `version.dll`, `dxgi.dll`, `dinput8.dll`, `winmm.dll` (escolher pela tabela de imports, sem colidir com outros carregadores) |
| Config | `modbridge.toml` ao lado da DLL (modelo nesta pasta) |
| Scripts | `<jogo>\mods\modModBridge\content\scripts\local\modbridge.ws` (o jogo só carrega pastas de mod que começam com `mod`) |
| Conteúdo REDkit | Onde o empacotamento do REDkit mandar (`mods\` ou `dlc\`) |

Layout de instalação:

```
<jogo>/
├── bin/x64/  (ou bin/x64_dx12/)
│   ├── <proxy>.dll          DLL do ModBridge (mb-loader + shim + Game Link)
│   ├── modbridge.toml
│   └── modbridge.log
└── mods/
    └── modModBridge/
        └── content/
            └── scripts/
                └── local/
                    └── modbridge.ws
```

Nesta pasta do repositório, `content/` corresponde a `mods/modModBridge/content/`.

### Cuidados com o WitcherScript

- O jogo compila **todos** os scripts na inicialização. Um `import function` sem a nativa
  registrada quebra a compilação; por isso as declarações estão comentadas no esqueleto e só
  serão ativadas quando a DLL registrar as funções.
- `modbridge.ws` fica em **ASCII** (sem acentos) para evitar problemas de codificação no
  compilador do jogo.
- Usar só a pasta `scripts/local/` (arquivos novos) e anotações; não sobrescrever arquivos
  vanilla, para conviver com outros mods de script.

### Mapeamento previsto (genérico → Witcher 3)

| API genérica | Witcher 3 |
| --- | --- |
| `Player` | Geralt/Ciri (`CR4Player`); movimento pelo input do jogo ou ações de movimento do ator |
| `Npc` | `CNewNPC`/`CActor`: posição, vida (stats), atitude, alvo, comportamento |
| `World` | Hora do dia e clima do jogo (`world.time`, `world.weather` viáveis); spawn de entidade a partir de template |
| `Companion` | NPC de template próprio (REDkit) controlado pela API |
| Eventos | Morte, dano, combate e mudança de alvo vindos de funções do ator interceptadas por anotação |
| Unidades | Metros; eixo vertical Z (documentar em `params["convention"]` de `player.look`) |

### Maior risco

A API de funções nativas é pouco documentada: registrar funções próprias no RTTI do motor, antes
da compilação dos scripts, sem extender de terceiros, exige engenharia reversa do registro de
funções e da convenção de chamada (pilha de script). Mitigação: começar por leitura (só script
lendo e a DLL apenas enviando), assinaturas por padrão de bytes e modo só leitura em versão
desconhecida.

## Primeiro teste: `mb-media` (já funciona, sem shim)

O input virtual e a captura do `mb-media` atuam no sistema operacional e funcionam no Witcher 3
hoje, sem nenhuma DLL. É a primeira coisa a testar:

1. Bridge sem `--mock`; jogo aberto.
2. `Media.StartScreenCapture { window_title: "Witcher 3" }` e leitura de quadros pelo SDK.
3. `Media.StartAudioCapture`.
4. `Input.SendKeys { focus_window: "Witcher 3", ... }`, `Input.SendMouse` e, com o driver
   ViGEmBus, `Input.SendGamepad` (o jogo tem suporte nativo a controle Xbox).

## Capacidades (a preencher)

Todas `não` até a fase 10. `input.*` e `media.*` vêm do bridge.

| Capacidade | Suporte | Ideia de implementação |
| --- | --- | --- |
| `player.query` | não | `thePlayer`: posição, rotação, vida |
| `player.movement` | não | Ações de movimento do ator ou input do jogo |
| `player.look` | não | Câmera do jogo |
| `player.jump` | não | Ação de pulo/esquiva |
| `player.teleport` | não | Teleporte do ator |
| `player.use_item` | não | Usar item do inventário |
| `player.attack` | não | Ataque leve/pesado |
| `player.chat` | não | Sem chat; mensagem na HUD |
| `world.query` | não | Mundo/área atual, hora, clima |
| `world.time` | não | Hora do dia do jogo |
| `world.weather` | não | Clima do jogo |
| `world.block` | não | — |
| `world.spawn` | não | Criar entidade a partir de template |
| `world.despawn` | não | Destruir entidade |
| `npc.query` | não | `CNewNPC` próximos |
| `npc.goals` | não | Comportamento/árvore de IA ativa |
| `npc.move_to` | não | Ação de mover do ator |
| `npc.follow` | não | Seguir ator |
| `npc.attack` | não | Atitude hostil + alvo |
| `npc.look_at` | não | Olhar para alvo |
| `npc.animation` | não | Evento/variável de comportamento ou animação direta |
| `npc.say` | não | Fala/texto flutuante |
| `companion.spawn` | não | Template próprio (REDkit) |
| `companion.control` | não | Mesmo caminho dos NPCs |
| `perception.vision` | não | Cálculo nosso (FOV + linha de visada) |
| `perception.hearing` | não | Avaliar |
| `events.entity` | não | Funções do ator envolvidas por anotação |
| `events.perception` | não | Depende de `perception.*` |
| `events.companion` | não | Interação com o companheiro → `companion.interact` |

## Teste de fumaça (a escrever)

Igual nos três jogos: **conecta, faz `Hello`, lista o player.**

1. Bridge rodando; jogo aberto com a DLL e o `modbridge.ws`; um save carregado.
2. Esperar a sessão `witcher3-1` em `ListSessions` (timeout de 60 s).
3. `GetCapabilities` contém `player.query`.
4. `GetPlayers` devolve o jogador com posição diferente de (0, 0, 0) e vida > 0.

Fica fora do CI (exige o jogo): teste opt-in, ligado por variável de ambiente.

## TODOs

- TODO(fase-8, comum): crate `bridge/crates/mb-loader` com proxy DLL, pattern scan e hooks em Rust, compartilhado por BG3, Witcher 3 e Cyberpunk; a DLL do Witcher 3 reaproveita tudo.
- TODO(fase-10, witcher3): funções nativas expostas ao WitcherScript pela DLL (registro no RTTI antes da compilação dos scripts).
- TODO(fase-10, witcher3): mapear NPCs, IA e animações para `Npc` e `Events`.
- TODO(fase-10, witcher3): gancho de tick no jogador por anotação (`@addField`/`@addMethod`/`@wrapMethod`), sem editar scripts vanilla.
- TODO(fase-10, witcher3): template de NPC do companheiro no REDkit.
- TODO(fase-10, witcher3): preencher a tabela de capacidades e a constante do adaptador `mb-adapter-witcher3`.
- TODO(fase-10, witcher3): escrever o teste de fumaça (conecta, `Hello`, lista o player).
