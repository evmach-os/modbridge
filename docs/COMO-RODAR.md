# ModBridge — Como rodar (guia geral)

Este guia vale para **qualquer jogo**: requisitos, compilação, o bridge, o host de scripts, o
ModBridge Studio, as ferramentas de benchmark e E2E, variáveis de ambiente, portas, logs e
solução de problemas. O que é específico de cada jogo (instalar o mod, versões, limitações) fica
em [docs/jogos/](jogos/README.md), e cada página de jogo aponta para cá no que for comum.

Outros guias gerais: [SCRIPTS.md](SCRIPTS.md) (como escrever scripts e projetos),
[STUDIO.md](STUDIO.md) (a IDE), [MIDIA.md](MIDIA.md) (prints e clipes) e [IA.md](IA.md) (IA local pelo motor-llm).

## Sumário

1. [O que roda onde](#1-o-que-roda-onde)
2. [Requisitos](#2-requisitos)
3. [Compilar](#3-compilar)
4. [Rodar o bridge](#4-rodar-o-bridge)
5. [Primeira execução: controle virtual (ViGEmBus)](#5-primeira-execução-controle-virtual-vigembus)
6. [`modbridge status`](#6-modbridge-status)
7. [Rodar o host de scripts](#7-rodar-o-host-de-scripts)
8. [Rodar o ModBridge Studio](#8-rodar-o-modbridge-studio)
9. [Benchmark de latência](#9-benchmark-de-latência)
10. [Roteiros ponta a ponta (E2E)](#10-roteiros-ponta-a-ponta-e2e)
11. [Testes automáticos](#11-testes-automáticos)
12. [Variáveis de ambiente](#12-variáveis-de-ambiente)
13. [Portas, nomes e arquivos](#13-portas-nomes-e-arquivos)
14. [Logs](#14-logs)
15. [Jogos sem shim: input e captura](#15-jogos-sem-shim-input-e-captura)
16. [Solução de problemas](#16-solução-de-problemas)
17. [IA local (motor-llm)](#17-ia-local-motor-llm)

## 1. O que roda onde

Três processos, sempre na mesma máquina (por padrão tudo escuta só em `127.0.0.1`):

```
 jogo + shim (mod)  ──Game Link (TCP 47800)──►  modbridge-bridge  ◄──Control API (pipe / TCP 47900)──  host ou Studio
                                                  └─ mb-media: teclado/mouse/controle virtuais, captura de tela e áudio
```

| Processo | O que é | Precisa estar aberto para... |
| --- | --- | --- |
| `modbridge-bridge` | Sidecar em Rust. Junta os jogos (sessões) e atende o host. | Tudo. Abra-o primeiro. |
| Jogo com o shim | O mod do jogo (hoje só o Minecraft tem). Abre a sessão `<jogo>-<n>`. | Comandos de jogador, mundo, NPCs, companheiro, percepção e eventos. |
| `--mock` | Jogo simulado dentro do bridge (sessão `mock-1`). | Escrever e testar scripts sem abrir jogo nenhum. |
| `ModBridge.Host` ou ModBridge Studio | Rodam os seus scripts (C#, Lua ou TypeScript; os dois últimos usam o `mb_script.dll`). | Executar scripts/projetos. |
| `MotorLLM.exe` (opcional) | O **motor-llm**: roda modelos de linguagem/visão nesta máquina (pipe `motor-llm` / TCP 47950). | Só para a IA local (`ctx.Ai()`, cérebros). Sem ele tudo roda; a IA cai nas respostas reserva ([§17](#17-ia-local-motor-llm)). |

O input virtual e a captura (`input.*`, `media.*`) são do bridge e funcionam em qualquer jogo,
**mesmo sem shim** (ver a página de cada jogo em [docs/jogos/](jogos/README.md)).

## 2. Requisitos

| Item | Versão | Para quê / observação |
| --- | --- | --- |
| Windows | 10 ou 11, x64 | O `mb-media` (SendInput, ViGEmBus, Windows Graphics Capture, WASAPI) e o named pipe são do Windows. Em outro sistema o bridge compila, mas Input/Media respondem `UNIMPLEMENTED`. |
| Rust | 1.98 ou mais novo (o workspace declara `rust-version = "1.98"`, pedido pelo conversor de TypeScript); a v0.1 foi verificada com **1.99**. Toolchain **MSVC** (`x86_64-pc-windows-msvc`) | Compilar o bridge. Precisa do Visual Studio Build Tools com a carga "Desenvolvimento para desktop com C++". O `protoc` vem embutido (`protoc-bin-vendored`). |
| .NET SDK | 10 (o `global.json` da raiz pede 10.0.100 ou mais novo da linha 10.0) | Host, SDK, Studio, ferramentas e testes. O `Grpc.Tools` traz o próprio `protoc`. |
| JDK | 25 (Microsoft Build of OpenJDK recomendado) | **Só para o Minecraft** (compilar e rodar o mod em desenvolvimento). O Gradle vem pelo wrapper. |
| WebView2 Runtime | Evergreen (já vem no Windows 11) | **Só para o ModBridge Studio**. Sem ele, a janela do Studio explica e dá o link oficial; o bridge, a bandeja e o projeto ativo seguem funcionando. |
| Visual C++ Redistributable | **não precisa** | O bridge é compilado com o runtime C estático (`bridge/.cargo/config.toml`): roda num Windows limpo. |
| Internet no primeiro build do Studio | — | O build baixa o editor Monaco do registro npm (com hash conferido) e guarda em cache em `obj/`. |
| Driver ViGEmBus | 1.17 ou mais novo (opcional) | Só para o controle virtual (`input.gamepad`). O bridge oferece instalar com o seu aceite ([§5](#5-primeira-execução-controle-virtual-vigembus)); o `ModBridge.exe` já leva o instalador oficial (sem internet). |
| Python 3 | opcional | Só para regerar o modelo do companheiro do Minecraft (`blockbench/tools/`). |
| motor-llm (`MotorLLM.exe`) + GPU | opcional | Só para a IA local ([§17](#17-ia-local-motor-llm), [IA.md](IA.md)). Os exemplos usam `gemma-4-E2B-it` (visão) e `Qwen3.5-0.8B` (rápido), um em cada placa (`gpu:0`, `gpu:1`). |

A captura de áudio só do processo do jogo (`process_only`) usa o *process loopback* do WASAPI
(Windows 10 2004 ou mais novo); se falhar, o bridge cai para o áudio do sistema inteiro e registra
no log.

Versões exatas de todas as dependências: [CONTRACTS.md §2](CONTRACTS.md#2-versões-fixadas).

## 3. Compilar

### Bridge (Rust)

```powershell
cd bridge
cargo build --release
```

Gera `bridge\target\release\modbridge-bridge.exe` (o sidecar) e `bridge\target\release\modbridge.exe`
(o CLI). Para desenvolvimento, `cargo build` gera os mesmos binários em `bridge\target\debug\`
(os testes do host procuram o executável lá). Use release para medir latência.

Opcional: coloque a pasta no `PATH` da sessão para chamar `modbridge` e `modbridge-bridge` direto:

```powershell
$env:Path += ";$PWD\target\release"
```

Sem compilar antes, também dá para rodar direto do código-fonte (dentro de `bridge/`):

```powershell
cargo run --release -p modbridge-bridge-app --bin modbridge-bridge -- --mock
cargo run --release -p modbridge-bridge-app --bin modbridge -- status
```

### Host, SDK, Studio e ferramentas (.NET)

```powershell
dotnet build host/ModBridge.sln
```

Os comandos `dotnet run --project ...` das seções seguintes compilam sozinhos o que precisarem.

### Mod do jogo

Depende do jogo: veja a página dele em [docs/jogos/](jogos/README.md) (no Minecraft:
`python ferramentas/pacote.py minecraftjavaedition`, no repositório
[modbridge-conectores](https://github.com/evmach-os/modbridge-conectores), ao lado deste).

## 4. Rodar o bridge

```powershell
modbridge-bridge            # ou: bridge\target\release\modbridge-bridge.exe
modbridge-bridge --mock     # com o jogo simulado (sessão mock-1)
modbridge bridge --mock     # o mesmo, pelo CLI
```

Quando todos os listeners estão abertos, o bridge escreve **uma** linha no stdout:

```
MODBRIDGE_READY control_pipe=modbridge-control control_tcp=127.0.0.1:47900 gamelink=127.0.0.1:47800
```

(`control_pipe=-` quando o pipe está desligado; as portas são as reais, mesmo se você pediu `:0`.)
Ferramentas e testes esperam essa linha. **Ctrl+C** encerra limpo (manda `Goodbye` para os shims);
fechar o stdin não encerra.

Opções (as mesmas em `modbridge-bridge` e `modbridge bridge`):

| Opção | Padrão | O que faz |
| --- | --- | --- |
| `--control-pipe <NOME>` | `modbridge-control` | Nome do named pipe do Control API (`\\.\pipe\<NOME>`) |
| `--control-tcp <HOST:PORTA>` | `127.0.0.1:47900` | Endereço TCP do Control API (aceita `tcp://`; porta `0` = o sistema escolhe) |
| `--no-control-pipe` | — | Não abre o named pipe (só TCP) |
| `--gamelink <HOST:PORTA>` | `127.0.0.1:47800` | Endereço do Game Link, onde os shims dos jogos conectam (porta `0` = o sistema escolhe) |
| `--mock` | — | Cria a sessão simulada `mock-1` ao iniciar |
| `--no-prompt` | — | Nunca pergunta nada no console (testes, CI, serviços) |
| `--no-media` | — | Não inicializa o `mb-media`: Input e Media respondem `UNAVAILABLE` |
| `--log-level <NÍVEL>` | `info` | `error`, `warn`, `info`, `debug` ou `trace` (no stderr). `MODBRIDGE_LOG` tem precedência |
| `--help`, `--version` | — | Ajuda e versão |

Pipe ou TCP? Os dois ficam abertos ao mesmo tempo. Os clientes .NET (host, Studio, ferramentas)
tentam o pipe e caem para o TCP; para forçar um deles, use `--control` (host/ferramentas) ou
`MODBRIDGE_CONTROL` (`pipe://modbridge-control` ou `tcp://127.0.0.1:47900`).

**Com `--mock` e um jogo real ao mesmo tempo** existem duas sessões (`mock-1` e, por exemplo,
`minecraft-1`). Aí requisições com `session` vazio falham com `FAILED_PRECONDITION`: rode o bridge
sem `--mock` ou escolha a sessão (`--session minecraft-1` no host, ou a sessão no Studio).

## 5. Primeira execução: controle virtual (ViGEmBus)

O teclado e o mouse virtuais usam `SendInput` e não precisam de nada instalado. O controle
virtual (Xbox 360) precisa do driver **ViGEmBus**, que o ModBridge **não instala por conta
própria**:

1. Ao iniciar, o bridge verifica se o driver está instalado, rodando e na versão mínima (1.17).
2. Se faltar e houver console interativo (e sem `--no-prompt`), ele pergunta:
   `Instalar o driver ViGEmBus para o controle virtual? [s/N]`. A resposta fica guardada em
   `%LOCALAPPDATA%\ModBridge\bridge.json` e não é perguntada de novo.
3. Só com o aceite ele pega o instalador oficial — a cópia que vem **dentro do `ModBridge.exe`** (`drivers/`), ou
   a de `MODBRIDGE_VIGEM_INSTALLER`, ou baixa — para `%LOCALAPPDATA%\ModBridge\downloads\`, confere SHA-256 e
   assinatura digital, executa com elevação (o Windows mostra o UAC) e detecta de novo.
4. Recusou ou falhou? **Tudo continua funcionando**, exceto `input.gamepad`. O motivo aparece no
   log, em `modbridge status` e em `GetInputStatus` (`gamepad_reason`).

Para instalar depois (pergunta antes; `--yes` aceita direto):

```powershell
modbridge setup gamepad
modbridge setup gamepad --yes
```

O controle fica disponível na próxima vez que o bridge iniciar. Para conferir que ele existe,
abra `joy.cpl` (Controladores de jogo do Windows): aparece um "Xbox 360 Controller". Para refazer a
pergunta, apague a chave `gamepad` de `bridge.json`. Detalhes: [CONTRACTS.md §9](CONTRACTS.md#9-vigembus-controle-virtual).

## 6. `modbridge status`

Com o bridge rodando, em outro terminal:

```powershell
modbridge status
modbridge status --control tcp://127.0.0.1:47900
```

Mostra: o ping host ↔ bridge; as sessões (`[minecraft-1] jogo=... versão=...`, lados conectados,
instância, PID, capacidades e o ping bridge ↔ jogo); e o estado do input e da captura (inclusive
o motivo quando o controle virtual está indisponível, ou "desativados" com `--no-media`). Sem
`--control`, usa `MODBRIDGE_CONTROL` e depois tenta o pipe e o TCP.

É o primeiro comando a rodar quando "nada funciona": diz se o bridge está de pé, se o jogo
conectou e quais capacidades a sessão tem.

## 7. Rodar o host de scripts

O `ModBridge.Host` é um app de console: conecta no bridge (tenta a cada segundo até conseguir),
**espera uma sessão de jogo**, carrega os scripts, entrega ticks e eventos e recarrega ao salvar.
Pode ser aberto antes do bridge e do jogo.

### Modo de scripts soltos (um arquivo = um script)

```powershell
dotnet run --project host/src/ModBridge.Host                              # usa host/scripts
dotnet run --project host/src/ModBridge.Host -- --scripts C:\meus-scripts
dotnet run --project host/src/ModBridge.Host -- --session minecraft-1 --print-events
dotnet run --project host/src/ModBridge.Host -- --once 200                # 200 ticks e sai (código 1 se houve erro)
dotnet run --project host/src/ModBridge.Host -- --help
```

| Opção | Padrão | O que faz |
| --- | --- | --- |
| `--scripts <pasta>` | `host/scripts` (procurada a partir do diretório atual e do app) | Pasta dos scripts |
| `--session <id>` | a única sessão conectada | Sessão de jogo a usar |
| `--control <endereço>` | `MODBRIDGE_CONTROL`, depois pipe e TCP | `pipe://nome` ou `tcp://host:porta` |
| `--tick-ms <ms>` | `50` | Intervalo do `OnTick` |
| `--print-events` | — | Imprime todos os eventos recebidos |
| `--once [N]` | `N = 100` | Roda N ticks e sai; código de saída 1 se houve erro de script |
| `--no-watch` | — | Não recarrega ao salvar |
| `--no-state` | — | Não salva/restaura o estado em `<scripts>/.state` |
| `--verbose`, `-v` | — | Log de depuração |
| `--help`, `-h` | — | Ajuda |

**Ctrl+C** encerra limpo: chama `OnStop` de cada script e salva o estado em `<scripts>/.state/`
(restaurado na próxima execução; apague a pasta para zerar). Um segundo Ctrl+C força a saída.
Se a sessão fechar (jogo fechado), o host continua de pé e retoma quando o jogo voltar.

### Modo projeto (`--project`)

Um **projeto** é uma pasta com `modbridge.project.json` e as pastas `Principal/`, `Eventos/`,
`Acoes/`, `Conexoes/` e `Compartilhado/` (ver [SCRIPTS.md](SCRIPTS.md) e [STUDIO.md](STUDIO.md)).
É o formato que o ModBridge Studio cria e abre, e o host também roda projetos pela linha de
comando:

```powershell
dotnet run --project host/src/ModBridge.Host -- --project C:\projetos\MeuProjeto
```

As demais opções (`--session`, `--control`, `--tick-ms`, `--print-events`, `--once`...) valem
igual. O estado de cada componente fica em `<projeto>/.state/`.

> `--project` faz parte do modo projeto definido em [STUDIO-CONTRACTS.md](STUDIO-CONTRACTS.md)
> e chega junto com o ModBridge Studio. Se `dotnet run --project host/src/ModBridge.Host -- --help`
> ainda não listar a opção, a sua cópia do repositório é anterior a essa integração.

## 8. Rodar o ModBridge Studio

A IDE para escrever, validar e executar os projetos:

```powershell
dotnet run --project host/src/ModBridge.Studio
```

Requisitos extras: WebView2 Runtime e, no primeiro build, internet para baixar o Monaco. O Studio
se conecta ao mesmo bridge que o host (o endereço do Control API fica nas configurações) e roda o
projeto aberto contra a sessão escolhida, inclusive o `mock-1`. Guia completo: [STUDIO.md](STUDIO.md).

### Pacote pronto (`ModBridge.exe`) e modo portátil

Para usar sem compilar: baixe o **`ModBridge.exe`** da release (ou gere com `tools/publish.ps1`). É um arquivo só,
com tudo dentro — Studio, .NET 10, bridge (sem precisar do Visual C++ Redistributable), exemplos e o
instalador do ViGEmBus. Na primeira execução ele se extrai (cerca de 250 MB) e abre direto. O mod do seu jogo é baixado por
ele, na tela **Jogar** ([STUDIO.md](STUDIO.md#o-mod-de-cada-jogo-tela-jogar)).

| Modo | Como | Onde ficam os dados |
| --- | --- | --- |
| Normal | abra o `ModBridge.exe`: na primeira vez, ele pergunta onde guardar os dados | **`%ProgramData%\Evmach\ModBridge`** (recomendado) ou `dados\` ao lado do `.exe`; pacote extraído: `%TEMP%\.net\ModBridge` |
| **Portátil** (pen drive, outra máquina) | deixe o **`ModBridge-portatil.cmd`** (vem no `.zip` da release) ao lado do `.exe` e abra por ele | tudo em **`dados\`** ao lado do `.exe` (o pacote extraído em `dados\.net`) |

A pergunta só aparece quando não existe nem `dados\` ao lado do `.exe` nem a pasta no ProgramData. A pasta que existir é a que vale
(primeiro a do lado); para escolher de novo, feche o app e mova ou renomeie a pasta. No ProgramData, só o seu usuário do Windows e os
administradores leem os dados. `%LOCALAPPDATA%\ModBridge`, a pasta das versões até a 0.6, só continua em uso para quem já a tinha e abre o
app com o Windows, direto na bandeja; na primeira abertura normal, vem a pergunta.

O que o modo portátil liga: a pasta `dados` ao lado do `ModBridge.exe` (o `.cmd` cria). Abrir o `.exe` direto, com a
pasta lá, também usa `dados\` para as configurações e os arquivos do ModBridge — só a extração do pacote é que vai para
`%TEMP%`.

**Pacote completo** (`ModBridge-<versão>-completo.zip`): o ModBridge e o motor-llm (IA local, [§17](#17-ia-local-motor-llm))
na mesma pasta. Cada um pergunta onde guardar os dados: junto do programa, os dois usam a mesma `dados\`. Os modelos de IA não vêm junto. O ModBridge acha o `MotorLLM.exe` ao lado dele;
abrir o motor continua opcional, e quem não quer IA pode apagá-lo. Os nomes que cada um grava em `dados\` são diferentes.
O `tools/publish.ps1` monta o `.zip` quando acha o motor em `../motor-llm/portable` (ou em `-MotorDir`).

**Quem já usava antes:** na primeira vez, o Studio oferece copiar as configurações, o áudio, os avatares e a memória dos personagens de `%LOCALAPPDATA%\ModBridge`, que fica como está.

Do Windows, o pacote só precisa do **WebView2 Runtime** para o editor (vem no Windows 11 e na maioria dos Windows 10).
Sem ele, a janela explica e dá o link; o bridge, a bandeja e o projeto ativo seguem funcionando.

## 9. Benchmark de latência

Mede ida e volta do `Ping` host → bridge (sem sessão) e host → bridge → jogo (com sessão). Use
**release** em tudo:

```powershell
# bridge em release, em outro terminal (acrescente --mock para medir sem jogo)
bridge\target\release\modbridge-bridge.exe --no-prompt

dotnet run -c Release --project host/tools/ModBridge.Bench -- --label minecraft-pipe
dotnet run -c Release --project host/tools/ModBridge.Bench -- --count 5000 --control tcp://127.0.0.1:47900 --label tcp
```

| Opção | Padrão | O que faz |
| --- | --- | --- |
| `--count <N>` | `2000` | Pings medidos por série |
| `--warmup <N>` | `200` | Pings de aquecimento por série |
| `--label <rótulo>` | `local` | Rótulo do relatório |
| `--out <arquivo.md>` | `docs/benchmarks/<data>-<rótulo>.md` | Onde gravar o relatório |
| `--control <end.>` | pipe, depois TCP | `pipe://nome` ou `tcp://host:porta` |
| `--session <id>` | a única conectada | Sessão do ping com sessão |
| `--no-session` | — | Mede só host → bridge |
| `--payload <bytes>` | `0` | Tamanho do payload do Ping |
| `--help`, `-h` | — | Ajuda |

Imprime p50/p95/p99/máx/média. Meta: **p95 < 5 ms** (sem contar a espera pelo tick). Como ler e
registrar: [benchmarks/README.md](benchmarks/README.md). Resultados da v0.1:
[pipe](benchmarks/2026-12-19-minecraft-26-4-1-pipe.md) e [TCP](benchmarks/2026-12-19-minecraft-26-4-1-tcp.md).

## 10. Roteiros ponta a ponta (E2E)

`host/tools/ModBridge.E2E` roda roteiros contra o **jogo real** (hoje, o Minecraft). Precisa do
bridge rodando e de uma sessão `minecraft` conectada; vários roteiros usam comandos do jogo
(`/summon`, `/fill`), então o mundo precisa ter **cheats** ligados.

```powershell
dotnet run --project host/tools/ModBridge.E2E -- client       # singleplayer completo
dotnet run --project host/tools/ModBridge.E2E -- server       # servidor dedicado
dotnet run --project host/tools/ModBridge.E2E -- capture frame.png
```

| Roteiro | O que faz |
| --- | --- |
| `server` | Lado servidor (servidor dedicado com o mod). É o padrão sem argumento |
| `client` | Singleplayer completo: protagonista, ataque, item, companheiro, percepção |
| `walk` | Velocidade da caminhada controlada numa plataforma aberta |
| `items` | Companheiro pega e entrega um item |
| `hear` | Audição: som de dano a 3 m do companheiro |
| `interact` | Clique direito real (SendInput) no companheiro → `companion.interact` |
| `useon` | Usar item em alvo (roteiro auxiliar; não aparece no cabeçalho do `Program.cs`) |
| `show <png>` | Companheiro acenando na frente do jogador + captura de tela |
| `capture <png>` | Captura um quadro da janela do jogo (WGC → memória compartilhada → PNG) |
| `capturetitle <t>` | Captura e para a janela cujo título contém `<t>`. **Não exige sessão**: serve para qualquer jogo |
| `audio` | Captura 2 s de áudio (WASAPI loopback) e lê pelo `AudioReader` |
| `gamepad` | Controle virtual (ViGEmBus): A + analógico por 3 s |
| `villagers` | Três aldeões perto do jogador |
| `respawn` | Tela de morte: Tab + Enter via SendInput e confere que voltou |
| `weather` | `SetWeather` rain/thunder/clear lido de volta em `GetWorld` |
| `los` | Visão: aldeão atrás de uma parede some do "seen" do companheiro |
| `status <png>` | `/modbridge status` (precisa do Fabric API) + captura |

Cada passo imprime `PASS`/`FAIL`; no fim, `RESULTADO: N PASS, M FAIL` e a contagem de eventos. O
E2E conecta pelo endereço padrão (use `MODBRIDGE_CONTROL` para mudar). Resultado da v0.1:
[VERIFICACAO-v0.1.md](VERIFICACAO-v0.1.md). Preparação do mundo: [jogos/minecraft](jogos/minecraft/README.md#mundo-de-teste).

## 11. Testes automáticos

```powershell
cd bridge; cargo test --workspace; cd ..                 # unitários Rust (+ integração com mock)
cargo build --manifest-path bridge/Cargo.toml            # gera o bridge de debug para os testes .NET
dotnet test --solution host/ModBridge.sln                # integração C# contra o bridge com --mock
```

Os testes .NET sobem o bridge sozinhos (`--mock --no-prompt --no-media`, portas livres) a partir
de `MODBRIDGE_BRIDGE_EXE` ou de `bridge/target/{debug,release}/`; sem o executável, os testes que
precisam dele são pulados. Estratégia completa e checklists manuais: [TESTING.md](TESTING.md).

## 12. Variáveis de ambiente

| Variável | Quem lê | Valor | Padrão |
| --- | --- | --- | --- |
| `MODBRIDGE_CONTROL` | SDK (host, Studio, Bench, E2E, seus programas) e `modbridge status` | `pipe://<nome>` ou `tcp://host:porta` | tenta `pipe://modbridge-control`, depois `tcp://127.0.0.1:47900` |
| `MODBRIDGE_GAMELINK` | shim do jogo (no Minecraft, também `-Dmodbridge.gamelink`, que tem precedência) | `host:porta` ou `tcp://host:porta` | `127.0.0.1:47800` |
| `MODBRIDGE_LOG` | bridge | filtro do `tracing` (`EnvFilter`), ex.: `debug`, `info,mb_media=trace` | o `--log-level` |
| `MODBRIDGE_HOME` | bridge, `modbridge setup gamepad` e o Studio | pasta de dados (configurações, estado, prints, logs); o modo portátil a define como `dados\` ao lado do `ModBridge.exe` | `%LOCALAPPDATA%\ModBridge` |
| `MODBRIDGE_VIGEM_INSTALLER` | bridge | instalador do ViGEmBus já disponível (antes da cópia do pacote e do download) | — |
| `DOTNET_BUNDLE_EXTRACT_BASE_DIR` | .NET (`ModBridge.exe`) | onde o pacote se extrai; o `ModBridge-portatil.cmd` usa `dados\.net` | `%TEMP%\.net` |
| `MODBRIDGE_BRIDGE_EXE` | testes de integração .NET | caminho do `modbridge-bridge.exe` | `bridge/target/debug/` ou `release/` |
| `MOTORLLM_ENDERECO` | cliente do motor-llm (`ModBridge.Llm`: host, Studio, scripts) | `pipe://<nome>` ou `tcp://host:porta` | `ai.address` do projeto, senão tenta `pipe://motor-llm`, depois `tcp://127.0.0.1:47950` |

Exemplo (PowerShell): `$env:MODBRIDGE_CONTROL = "tcp://127.0.0.1:47900"`.

## 13. Portas, nomes e arquivos

| O quê | Padrão | Como mudar |
| --- | --- | --- |
| Control API (named pipe) | `\\.\pipe\modbridge-control` | `--control-pipe` no bridge; `MODBRIDGE_CONTROL` nos clientes |
| Control API (TCP) | `127.0.0.1:47900` | `--control-tcp`; `MODBRIDGE_CONTROL=tcp://...` |
| Game Link | `127.0.0.1:47800` | `--gamelink` no bridge; `MODBRIDGE_GAMELINK` no shim |
| Quadros da captura de tela | memória compartilhada `Local\ModBridge.Frames` | — |
| Áudio capturado | memória compartilhada `Local\ModBridge.Audio` | — |
| Config/estado do bridge | `%LOCALAPPDATA%\ModBridge\bridge.json` (decisão do ViGEmBus) e `downloads\` | `MODBRIDGE_HOME` |
| Configurações do Studio | `%LOCALAPPDATA%\ModBridge\studio.json` | — |
| motor-llm (named pipe) | `\\.\pipe\motor-llm` | `MOTORLLM_ENDERECO=pipe://...`; `ai.address` no `modbridge.project.json` |
| motor-llm (TCP) | `127.0.0.1:47950` | `MOTORLLM_ENDERECO=tcp://...`; `ai.address` no `modbridge.project.json` |
| Estado dos scripts | `host/scripts/.state/` (modo antigo) ou `<projeto>/.state/` | `--no-state` desliga |

A memória compartilhada é `Local\`: o host precisa rodar na **mesma sessão do Windows** que o
bridge (o mesmo usuário logado, não outra sessão RDP).

Segurança: o Control API e o Game Link não têm autenticação. Deixe-os em `127.0.0.1` (o padrão).
Se precisar abrir para a rede (por exemplo, `--gamelink 0.0.0.0:47800` para um jogo em outra
máquina), faça isso só em rede confiável.

## 14. Logs

| Componente | Onde | Dica |
| --- | --- | --- |
| Bridge | **stderr** do `modbridge-bridge` (o stdout fica só com a linha `MODBRIDGE_READY`) | `--log-level debug` ou `MODBRIDGE_LOG`; para arquivo, redirecione o stderr (no `cmd`: `modbridge-bridge.exe 2> bridge.log`) |
| Falha nativa do bridge | stderr: `FALHA FATAL do modbridge-bridge: exceção 0x... no endereço 0x...` + backtrace | Guarde essa saída num relato de problema |
| Host | console do `ModBridge.Host` | `--verbose`; erros de compilação aparecem como `Arquivo.cs(linha,coluna): error CS...` |
| Studio | painel **Console** (scripts e compilação) e painel **Problemas** | — |
| Shim do Minecraft | log do jogo, linhas com o prefixo `[ModBridge]` (em dev: `modbridge-conectores/conectores/minecraftjavaedition/fabric/run/logs/latest.log`) | ver [jogos/minecraft](jogos/minecraft/README.md) |

## 15. Jogos sem shim: input e captura

Baldur's Gate 3 e The Witcher 3 ainda não têm shim (fases 9 e 10), e o Cyberpunk 2077 e o Dark Souls III sem a DLL ficam iguais: o bridge não
cria sessão para eles e as capacidades de jogo (`player.*`, `npc.*`, `world.*`...) não existem. Mas
o input virtual e a captura do bridge atuam no **sistema operacional** e já funcionam em qualquer
janela:

| Capacidade | O que faz | Detalhe |
| --- | --- | --- |
| `input.keyboard` | Teclas e texto via `SendInput` (por scan code, que é o que os jogos leem) | `focus_window` traz a janela do jogo para frente antes |
| `input.mouse` | Movimento relativo/absoluto, botões e roda | Jogos com raw input recebem o delta bruto; com `focus_window`, o cursor é centralizado na janela antes de cliques |
| `input.gamepad` | Controle Xbox 360 virtual (ViGEmBus) | Só se o driver estiver instalado ([§5](#5-primeira-execução-controle-virtual-vigembus)) e o jogo aceitar controle |
| `media.screen` | Captura da janela (Windows Graphics Capture) para `Local\ModBridge.Frames` | Alvo por `window_title` (contém, sem diferenciar maiúsculas) ou `process_id` |
| `media.audio` | Áudio do sistema, ou só do processo do jogo, para `Local\ModBridge.Audio` | `process_id` + `process_only = true` para só o jogo |

O valor de cada jogo (título da janela, nome do processo, se aceita controle) está na página dele
em [docs/jogos/](jogos/README.md).

### Preparação

1. Abra o bridge **sem** `--mock` (a opção C abaixo é a exceção) e o jogo, de preferência em
   **janela** ou **tela cheia sem bordas** (a captura de tela cheia exclusiva pode vir preta).
2. `modbridge status` deve mostrar "sessões: nenhuma", as capacidades do bridge (`input.*`,
   `media.*`) e o estado do input (com o motivo, se o controle virtual estiver indisponível).
3. Descubra o título exato da janela e o PID do jogo:

   ```powershell
   Get-Process | Where-Object MainWindowTitle | Select-Object Id, ProcessName, MainWindowTitle
   ```

### Opção A: sem escrever código

```powershell
dotnet run --project host/tools/ModBridge.E2E -- capturetitle "<parte do título>"
```

Liga a captura da janela, pede um quadro e mostra `PASS`/`FAIL` com a resolução. Não precisa de
sessão.

### Opção B: um programa seu com o SDK (sem sessão)

O `ModBridgeClient` fala com o Input e o Media do bridge sem precisar de sessão. Crie um console
.NET 10 que referencia `host/src/ModBridge.Sdk/ModBridge.Sdk.csproj` (`dotnet new console` +
`dotnet add reference <caminho>`):

```csharp
using ModBridge.Protocol.V1;
using ModBridge.Sdk;

const string janela = "<parte do título>";
await using var client = await ModBridgeClient.ConnectAsync();          // pipe → TCP

Console.WriteLine(await client.Input.GetStatusAsync());                 // teclado, mouse, controle (e motivo)

await client.Input.TapKeyAsync("I", focusWindow: janela);               // toca uma tecla na janela do jogo
await client.Input.SendGamepadAsync(new GamepadState { LeftY = 1 },     // analógico esquerdo para frente por 1 s
    hold: TimeSpan.FromSeconds(1), releaseAfter: true);

var status = await client.Media.StartScreenCaptureAsync(
    new StartScreenCaptureRequest { WindowTitle = janela, Fps = 10 });
using var frames = client.Media.OpenFrameReader(status);
await client.Media.CaptureFrameAsync(TimeSpan.FromSeconds(2));
if (frames.TryReadLatest(out var frame))
    Console.WriteLine($"quadro {frame.Width}x{frame.Height}");
await client.Media.StopScreenCaptureAsync();
```

### Opção C: pelo host ou pelo Studio

O host e o Studio precisam de uma sessão para rodar scripts. Enquanto o jogo não tem shim, abra
o bridge **com `--mock`**: a sessão `mock-1` serve só de "âncora" e o script usa apenas
`ctx.Client.Input` e `ctx.Client.Media`, sempre com o título da janela do jogo. Não use
`ctx.Session.Player`, `Npcs`, `World`... nesse modo: eles agiriam no jogo simulado, não no seu.

```csharp
public sealed class ControleSemShim : ModScript
{
    private const string Janela = "<parte do título>";

    public override async Task OnStart(ScriptContext ctx)
    {
        var input = await ctx.Client.Input.GetStatusAsync(ctx.CancellationToken);
        ctx.Log.Info($"teclado={input.Keyboard} mouse={input.Mouse} controle={input.Gamepad} {input.GamepadReason}");
        await ctx.Client.Media.StartScreenCaptureAsync(
            new StartScreenCaptureRequest { WindowTitle = Janela, Fps = 10 }, ctx.CancellationToken);
    }

    public override async Task OnTick(ScriptContext ctx)
    {
        if (!ctx.Time.Every("tecla", TimeSpan.FromSeconds(10))) return;
        await ctx.Client.Input.TapKeyAsync("I", focusWindow: Janela, ct: ctx.CancellationToken);
    }

    public override Task OnStop(ScriptContext ctx) =>
        ctx.Client.Media.StopScreenCaptureAsync(CancellationToken.None);
}
```

Cuidados: o input vai para a janela em primeiro plano, então o `focus_window` tira o foco do
terminal ou do Studio a cada envio; muitos jogos pausam ou ignoram input quando perdem o foco;
jogo rodando como administrador só recebe input de um bridge também elevado (ver
[§16](#16-solução-de-problemas)).

## 16. Solução de problemas

### O host (ou o Studio, ou `modbridge status`) não alcança o bridge

- O bridge está rodando? Procure a linha `MODBRIDGE_READY` no terminal dele.
- O bridge foi aberto com outro `--control-pipe`/`--control-tcp`, ou com `--no-control-pipe`?
  Aponte o cliente para o mesmo endereço (`--control` ou `MODBRIDGE_CONTROL`).
- `MODBRIDGE_CONTROL` ficou definida de uma sessão anterior com um valor velho? Confira com
  `$env:MODBRIDGE_CONTROL` e apague com `Remove-Item Env:MODBRIDGE_CONTROL`.
- O bridge não sobe porque a porta está ocupada (outro bridge aberto)? Feche o outro ou use
  portas diferentes nos dois lados.
- Host e bridge em usuários/sessões do Windows diferentes não enxergam o pipe nem a memória
  compartilhada: rode os dois na mesma sessão.

### A sessão do jogo não aparece

- `modbridge status` mostra "sessões: nenhuma"? O shim ainda não conectou. O shim tenta de novo
  sozinho (0,5 s → 1 s → 2 s → 4 s → 5 s); espere alguns segundos.
- O bridge usa outro `--gamelink` que o shim? Os dois precisam do mesmo endereço
  (`MODBRIDGE_GAMELINK` no shim).
- Veja o log do jogo (no Minecraft, `[ModBridge]`): mostra se conectou, se o `Hello` foi recusado
  (versão de protocolo) e por quê.
- O jogo ainda não tem shim (BG3, Witcher 3)? Então **não haverá sessão**: só input e
  captura funcionam ([§15](#15-jogos-sem-shim-input-e-captura)). Veja a página do jogo em
  [docs/jogos/](jogos/README.md).
- O host fica em "esperando uma sessão de jogo..." até a sessão existir; isso é normal.
- Com duas sessões (por exemplo `--mock` + jogo), o host para com `FAILED_PRECONDITION ... (use
  --session <id>)`: escolha a sessão.

### `UNIMPLEMENTED` × `UNAVAILABLE`

| Erro (exceção no SDK) | Significa | O que fazer |
| --- | --- | --- |
| `UNIMPLEMENTED` (`CapabilityMissingException`) | O jogo **não tem** essa capacidade (nem a sessão nem o adaptador a declaram). Ex.: `world.block` num jogo sem blocos; `input.*` fora do Windows | Confira `ctx.Session.Capabilities.Has(...)` antes de usar e adapte o script |
| `UNAVAILABLE` (`ModBridgeUnavailableException`) | A capacidade existe, mas **agora** não está disponível: o lado que a implementa não está conectado (ex.: lado cliente do Minecraft fora de um mundo), o link caiu, ou o bridge está com `--no-media` | Temporário: entre no mundo, espere reconectar, ou rode o bridge sem `--no-media` |
| `FAILED_PRECONDITION` | `session` vazio com 0 ou 2+ sessões | Escolha a sessão |
| `NOT_FOUND` | Sessão ou entidade inexistente | Confira o ID (a entidade pode ter morrido ou sumido) |
| `DEADLINE_EXCEEDED` (`ModBridgeTimeoutException`) | O jogo não respondeu em 2 s | O jogo está pausado, travado ou no depurador (ver abaixo) |

### Comandos expiram (`DEADLINE_EXCEEDED`)

O shim aplica os comandos no tick do jogo. Se o jogo não está fazendo tick (menu de pausa,
janela sem foco com pausa automática, carregando, parado no depurador), o comando expira. No
Minecraft singleplayer, desligue a pausa ao perder o foco com **F3 + P**.

### Teclado/mouse virtuais vão para a janela errada ou não chegam

- Use `focus_window` com um pedaço do título da janela do jogo. O bridge escolhe a melhor
  correspondência (igual > começa com > contém; desempate pela maior janela) e centraliza o cursor
  nela antes de cliques.
- **Trava de primeiro plano do Windows**: se você estiver digitando ativamente em outra janela, o
  Windows pode recusar trazer o jogo para frente. O bridge devolve um erro claro ("o Windows não
  permitiu trazer a janela para o primeiro plano") em vez de mandar a entrada para a janela
  errada. Pare de digitar, clique no jogo uma vez ou tente de novo.
- **Jogo rodando como administrador**: o Windows (UIPI) não deixa um processo sem elevação mandar
  input para uma janela elevada. Rode o bridge com o mesmo nível do jogo (ou o jogo sem elevação).
- Para descobrir o título exato das janelas:
  `Get-Process | Where-Object MainWindowTitle | Select-Object Id, ProcessName, MainWindowTitle`.

### Controle virtual não aparece

`modbridge status` mostra o motivo (`gamepad_reason`): driver ausente, você recusou, ou a
instalação falhou. Instale com `modbridge setup gamepad` e **reinicie o bridge**. Confira no
`joy.cpl`. Lembre que nem todo jogo lê controle (o Minecraft Java não lê).

### Captura de tela vazia ou parada

O Windows Graphics Capture só entrega quadro quando a tela muda; `CaptureFrame` devolve o último
publicado se a imagem estiver parada. Janela minimizada não é capturada; fechar a janela encerra a
captura. Confira `frames_written` em `GetMediaStatus` / `modbridge status`.

### O Studio não abre ou abre em branco

- **WebView2 Runtime ausente** (comum no Windows 10): instale o "Microsoft Edge WebView2 Runtime"
  (versão Evergreen) do site da Microsoft e abra o Studio de novo.
- **Build falha baixando o Monaco**: o primeiro build precisa de internet para baixar o
  `monaco-editor` do registro npm; se o hash não conferir, o build para com mensagem clara. Tente
  de novo com rede; depois disso o pacote fica em cache em `obj/`.

### IA: motor-llm fechado

A barra de status do Studio (ou o log) diz "IA: motor-llm fechado": o `MotorLLM.exe` não está aberto, ou
escuta em outro endereço. Abra o app (no Studio: bandeja → "Abrir motor-llm", quando o caminho é conhecido) ou
aponte `MOTORLLM_ENDERECO`/`ai.address` para o endereço certo. Enquanto isso os projetos rodam normalmente: as
chamadas `...OrDefault...` devolvem a resposta reserva e os cérebros usam o `Fallback`. Mais casos em
[IA.md §14](IA.md#14-solução-de-problemas).

### Firewall

Com os endereços padrão (`127.0.0.1`), o Firewall do Windows não interfere. Ele só pergunta se
você fizer o bridge escutar em outro endereço (ex.: `0.0.0.0`): permita o `modbridge-bridge.exe`
só em rede privada e, de preferência, só com a porta necessária.

## 17. IA local (motor-llm)

A IA local é **opcional**: o host e o Studio pedem texto e decisões a modelos que rodam **nesta máquina**, no app
**motor-llm** (`MotorLLM.exe`, na bandeja). Por padrão nada sai do computador; modelos online (`provedor:modelo`)
são opcionais e só com o aceite explícito no motor ([IA.md §4.2](IA.md#42-modelos-online-opcional)). O bridge Rust
não participa: quem fala com o motor é o host C# (`ModBridge.Llm` + `ModBridge.Ai`). Guia completo: [IA.md](IA.md).

1. Abra o `MotorLLM.exe`. Ele escuta no pipe `\\.\pipe\motor-llm` e no TCP `127.0.0.1:47950`.
2. Tenha os modelos que o projeto usa. Os exemplos de `host/examples/ia/` declaram dois perfis na seção `ai` do
   `modbridge.project.json`: `visao` (`gemma-4-E2B-it`, placa `gpu:0`, carregado ao iniciar) e `rapido`
   (`Qwen3.5-0.8B`, placa `gpu:1`, com reserva em `visao`). Com uma placa só, troque `gpu:1` por `gpu:0` (ou
   apague o `device` para usar o configurado no motor).
3. Rode o bridge (pode ser `--mock`) e um exemplo:

```powershell
bridge\target\debug\modbridge-bridge.exe --mock
dotnet run --project host/src/ModBridge.Host -- --project host/examples/ia/01-OQueEstouVendo
```

No Studio, o item **IA** da barra de status mostra o motor e o modelo; o painel **IA** mostra cada chamada (system,
contexto, prompt, print, resposta) e os cérebros; o diálogo **IA e modelos** escolhe a IA padrão e carrega/descarrega
modelos ([STUDIO.md](STUDIO.md)).

Endereço do motor, nesta ordem: `ai.address` do projeto → `MOTORLLM_ENDERECO` (`pipe://nome` ou
`tcp://host:porta`) → pipe `motor-llm` → TCP `127.0.0.1:47950`.

**Sem o motor** (app fechado, outra máquina, sem GPU), tudo continua rodando: `IsAvailableAsync` responde `false`,
as variantes `...OrDefault...` devolvem a resposta reserva com um aviso no log e os cérebros usam o `Fallback`.
Os exemplos `ia/` rodam contra o `mock` com e sem o motor.
