# games/ — shims dentro de cada jogo

> **Como rodar cada jogo** (passo a passo para quem usa): [docs/jogos/](../docs/jogos/README.md).
> Esta pasta é o código do shim de cada jogo.

Aqui fica o código e o conteúdo que rodam **dentro** de cada jogo (o shim). O shim só traduz:
recebe comandos genéricos do bridge pelo Game Link, aplica no tick do jogo e devolve estado e
eventos. Ele não tem lógica de mod, nunca bloqueia a thread do jogo e não depende de mod de
terceiros. O lado do bridge de cada jogo (capacidades e roteamento) fica em
`bridge/adapters/<jogo>/`.

| Jogo | Pasta | Shim | Carregamento | Conteúdo nativo | Fase | Situação |
| --- | --- | --- | --- | --- | --- | --- |
| Minecraft 26.4.1 | [minecraft/](minecraft/) | Mod Fabric em Java 25 (nomes oficiais Mojang), lados cliente e servidor | Fabric Loader 0.20.1 (Fabric API opcional) | Entidade `modbridge:companion` com modelo próprio | 0–7 | **v0.1** |
| Skyrim SE 1.7.104 (Steam) | [skyrim/](skyrim/README.md) | Plugin SKSE64 próprio (C++20 + `mb-shim` Rust estático) + Papyrus próprio | **SKSE64 2.3.1** (loader de terceiros aceito; instalado pelo Studio com o aceite do usuário) | `ModBridge.esp` gerado por código (`tools/mb-esp`); Creation Kit (oficial) para o Papyrus | 8 | em implementação |
| Baldur's Gate 3 | [bg3/](bg3/README.md) | DLL Rust própria + goal do Osiris | Proxy DLL própria | Osiris e templates do Larian Toolkit (oficial) | 9 | preparado |
| The Witcher 3 | [witcher3/](witcher3/README.md) | WitcherScript próprio + DLL Rust própria | Pasta `mods` + proxy DLL própria | WitcherScript e REDkit (oficial) | 10 | preparado |
| Cyberpunk 2077 | [cyberpunk/](cyberpunk/README.md) | Só DLL Rust própria, via RTTI | Proxy DLL própria (sem RED4ext) | Nenhum (sem redscript) | 11 | em desenvolvimento |
| Dark Souls III 1.15.2 | [darksouls3/](darksouls3/README.md) | Só DLL Rust própria | Proxy DLL própria | Nenhum | 12 | funciona, só offline |
| Resident Evil 4 (2005) 1.1.0 | [re4-2005/](re4-2005/README.md) | Só DLL Rust própria (32 bits) | Proxy DLL própria | Nenhum | 13 | em desenvolvimento |
| Resident Evil 4 (remake) | [re4/](re4/README.md) | Só DLL Rust própria | Proxy DLL própria | Nenhum | 13 | em desenvolvimento, com VR |

"Preparado" = pasta, README com a abordagem técnica, esqueletos com TODOs e adaptador stub no
bridge declarando zero capacidades.

## O que vale para todos

- **Regra "só mods próprios"**: nada de GeckoLib, Cyber Engine Tweaks, RED4ext, red4ext-rs,
  redscript ou bibliotecas de modding de terceiros. Ferramentas oficiais dos estúdios (Larian
  Toolkit, REDkit, Creation Kit) e recursos do sistema podem ser usados.
- **Loader de terceiros aceito** ([PLANO-SKYRIM §3](../docs/propostas/PLANO-SKYRIM.md#3-regra-do-projeto-atualização)):
  um por jogo, quando é instalável num passo e não puxa outras dependências. O instalador do Studio
  o instala só com o aceite do usuário (como o ViGEmBus) e o remove se foi ele quem instalou.
  Nenhuma biblioteca de modding de terceiros entra no shim. Aceito hoje: **SKSE64** (Skyrim).
- **Mesmo protocolo**: todo shim fala Game Link com o bridge (`127.0.0.1:47800`, protobuf com
  prefixo varint) e começa com `Hello`. Ver [docs/PROTOCOL.md](../docs/PROTOCOL.md).
- **`mb-media` primeiro**: o input virtual (teclado, mouse, controle) e a captura de tela e áudio
  do bridge funcionam em **qualquer** um dos quatro jogos **sem shim**. Em cada jogo novo, ele é
  a primeira coisa a testar.
- **`mb-loader` comum** (`bridge/crates/mb-loader`, fase 8): proxy DLL, pattern scan e hooks em
  Rust, compartilhados por BG3, Witcher 3, Cyberpunk e Dark Souls III.
- **Ordem**: comece cada jogo só por leitura (teste de fumaça: conecta, faz `Hello`, lista o
  player), depois NPCs, depois comandos.
- **TODOs** no formato `TODO(fase-N, jogo): descrição`, com `jogo` = `comum`, `minecraft`, `skyrim`,
  `bg3`, `witcher3`, `cyberpunk` ou `darksouls3`. Para listar os de uma fase: `git grep -n "fase-8, "`.

## Estrutura

```
games/
├── minecraft/                         mod Fabric (ver minecraft/README.md)
├── skyrim/                            plugin SKSE64 + Papyrus + ModBridge.esp (ver skyrim/README.md)
│   ├── scripts/fetch-deps.ps1         baixa e compila o SKSE 2.3.1 (código-fonte oficial) em plugin/.deps
│   └── dist/                          (ignorada) saída do build, no layout da pasta do jogo (Data\...)
├── bg3/
│   ├── README.md                      abordagem, capacidades, teste de fumaça, TODOs
│   ├── Mods/ModBridge/Story/RawFiles/Goals/ModBridge.txt   goal do Osiris (esqueleto)
│   └── Public/ModBridge/README.md      template de personagem do companheiro (Larian Toolkit)
├── witcher3/
│   ├── README.md
│   ├── modbridge.toml                 config da DLL (modelo, mesmo formato nos 3 jogos)
│   └── content/scripts/local/modbridge.ws   WitcherScript (esqueleto)
├── cyberpunk/
│   ├── README.md
│   └── docs/rtti-notes.md             notas de engenharia reversa do RTTI
└── darksouls3/
    ├── README.md                      capacidades e como a DLL entra no jogo
    └── docs/                          notas do que foi achado no executável
```
