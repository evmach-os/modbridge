# ModBridge

Uma API única para controlar jogos por mod. Um script C# escrito contra a API genérica move o
protagonista, mexe no mundo, comanda NPCs e um companheiro, e enxerga e ouve o jogo. O mesmo
script roda em outro jogo sem mudança, desde que o adaptador desse jogo declare as capacidades
que o script usa.

A inteligência dos personagens vem do **[Motor LLM](https://github.com/evmach-os/motor-llm)**, um projeto irmão: um programa que
roda no seu PC modelos de linguagem, transcrição de fala, voz e geração de 3D. Ele foi feito tendo o ModBridge como principal
consumidor, e os dois conversam por gRPC (`\\.\pipe\motor-llm`). **O motor é opcional:** sem ele, só as funções de IA ficam
desligadas. Guia: [docs/IA.md](docs/IA.md).

*In English: one scripting API (C#, Lua or TypeScript) to control PC games through mods: Minecraft, Skyrim, VRChat, Cyberpunk 2077,
Dark Souls III and Resident Evil 4 (2005 and remake). It comes with an IDE and optional local AI provided by its sister project, [Motor LLM](https://github.com/evmach-os/motor-llm). The interface and docs are in Brazilian Portuguese.*

## Situação

| Componente | Situação | Guia |
| --- | --- | --- |
| Minecraft Java 26.4.1 (Fabric) | **v0.2.0 verificada** em 2026-12-19 — singleplayer, servidor dedicado e **multiplayer** com permissões ([v0.1](docs/VERIFICACAO-v0.1.md), [v0.2](docs/VERIFICACAO-v0.2.md)) | [docs/jogos/minecraft](docs/jogos/minecraft/README.md) |
| VRChat (Steam) | **v0.2.0** – **sem mod** (OSC oficial + OSCQuery: movimento, chatbox, parâmetros/emotes do avatar); verificado com o simulador e no **VRChat real** (v0.3.2) | [docs/jogos/vrchat](docs/jogos/vrchat/README.md) |
| Skyrim Special Edition (Steam) | **implementado** (v0.4 a v0.6): SKSE64 + plugin próprio; o Studio instala o SKSE (com aceite) e o ModBridge, abre pelo SKSE e remove. **Não vai nos pacotes prontos:** [compile o plugin](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/theelderscrolls5skyrimspecialedition/README.md) | [docs/jogos/skyrim](docs/jogos/skyrim/README.md) |
| Baldur's Gate 3 | planejado – fase 9 (hoje: só input virtual e captura, sem shim) | [docs/jogos/bg3](docs/jogos/bg3/README.md) |
| The Witcher 3 | planejado – fase 10 (idem) | [docs/jogos/witcher3](docs/jogos/witcher3/README.md) |
| Cyberpunk 2077 (só a versão 2.51) | **em desenvolvimento**: DLL própria, sem outros mods. Funciona no jogo real: ler o jogador e os NPCs; criar personagens, mandar andar, seguir, olhar, atacar e falar (legenda); teleportar, ler o inventário e sacar arma. O VR ainda está em teste | [docs/jogos/cyberpunk](docs/jogos/cyberpunk/README.md) |
| Dark Souls III 1.15.2 (Steam) | **funciona, só offline**: DLL própria. Ler e comandar o jogador e os personagens por perto, trocar de arma, usar itens, teleportar, avisar na tela, reagir a chefes derrotados e fogueiras; jogar com amigos, com chefes, fogueiras e portas valendo para todos; DLSS, quadros gerados e baixa latência do ModBridge em DirectX 11 | [docs/jogos/darksouls3](docs/jogos/darksouls3/README.md) |
| Resident Evil 4, remake (Steam, versão 22377325) | **em desenvolvimento**: DLL própria. VR testado só com headset simulado; a campanha inteira ainda não foi jogada | [docs/jogos/re4](docs/jogos/re4/README.md) |
| Resident Evil 4, 2005 (Steam, versão 1.1.0) | **em desenvolvimento**: DLL própria. Funciona nas primeiras áreas; a campanha inteira ainda não foi testada | [docs/jogos/re4-2005](docs/jogos/re4-2005/README.md) |
| ModBridge Studio (IDE) + `ModBridge.exe` | **v0.2.0 verificado**: IDE com Monaco e Roslyn, bandeja, bridge supervisionado, "Jogos e mods", mídia (prints, clipes, replay) | [docs/STUDIO.md](docs/STUDIO.md) |
| IA local (Motor LLM) + cérebros | **v0.3.0 verificada** em 2026-12-19 ([registro](docs/VERIFICACAO-v0.3.md)) – IA só local e opcional (`MotorLLM.exe`): `ctx.Ai()` com print, contexto e ferramentas do jogo, perfis com reserva, votação, cérebros em `Cerebros/`, painel IA no Studio | [docs/IA.md](docs/IA.md) |

Na verificação da v0.2: 235 testes Rust e 240 testes C# passando, Studio testado na interface real,
multiplayer com servidor dedicado e 3 clientes, mídia no jogo real e ida e volta host → bridge → jogo com
p95 de 0,93 ms (named pipe). Na da v0.3: 462 testes C# e 235 Rust passando; IA local no jogo real — print + prompt +
system + contexto numa linha (~2 s com o Gemma 4), decisões tipadas, cérebro de companheiro agindo por ferramentas e
votação entre dois modelos em duas placas.

> **Regra do projeto: só mods próprios.** Nenhum mod, extender ou biblioteca de modding de
> terceiros é dependência: nada de GeckoLib, Cyber Engine Tweaks, RED4ext, red4ext-rs,
> redscript ou Script Extender. Podem ser usadas ferramentas oficiais dos estúdios (Larian
> Toolkit, REDkit), recursos do sistema (SendInput, Windows Graphics Capture, WASAPI) e
> bibliotecas gerais (protobuf, tonic etc.). As exceções são o driver **ViGEmBus** do
> controle virtual e **um loader de terceiros por jogo** quando é instalável num passo e não puxa
> outras dependências (hoje: o **SKSE64** do Skyrim), ambos instalados só com o aceite do usuário.

## Os repositórios

| Repositório | O que mora nele |
| --- | --- |
| **modbridge** (este) | O programa, o bridge, o Studio e tudo o que serve a mais de um jogo |
| [modbridge-conectores](https://github.com/evmach-os/modbridge-conectores) | O mod de cada jogo, com versão própria. O ModBridge baixa sozinho o do seu |
| [motor-llm](https://github.com/evmach-os/motor-llm) | A IA local, opcional |

**Vai mexer no código? Baixe os três na mesma pasta, um ao lado do outro.** O ModBridge compilado acha os mods e o motor ao lado, e uma mudança no que é comum pode ser testada num jogo sem publicar nada.

## Arquitetura em um minuto

| Camada | Linguagem | Faz |
| --- | --- | --- |
| **Shim** (dentro do jogo) | Java no Minecraft; DLL Rust própria + script nativo do jogo nos outros | Lê estado, aplica comandos no tick, emite eventos. Sem lógica de mod |
| **Bridge** (sidecar) | Rust | Protocolo, sessões, capacidades, input virtual, captura de tela e áudio |
| **Host / Studio** | C# (.NET 10) | Roda os scripts e projetos (C#, Lua ou TypeScript) com hot reload; o Studio é a IDE |

```
 scripts / projetos C# ──► ModBridge.Host ou Studio ──(Control API: gRPC, pipe / TCP 47900)──► bridge
                                    ▲                                                            │
                                    └──── memória compartilhada (frames, áudio) ◄── mb-media ◄───┤
                                                                                                 │
                       shim no jogo ◄──(Game Link: TCP 47800, protobuf com prefixo varint)───────┘
```

Detalhes: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Início rápido (sem jogo, com o mock)

Requisitos: Windows 10/11, Rust (MSVC), .NET SDK 10 (lista completa em
[docs/COMO-RODAR.md §2](docs/COMO-RODAR.md#2-requisitos)).

```powershell
# 1) bridge com o jogo simulado (sessão mock-1)
cd bridge
cargo build --release
.\target\release\modbridge-bridge.exe --mock

# 2) em outro terminal, na raiz do repositório: host com os scripts de host/scripts
dotnet run --project host/src/ModBridge.Host
```

Edite e salve um arquivo de `host/scripts/`: o host recarrega em menos de 1 s. Próximos passos:

- rodar com um jogo de verdade: [docs/jogos/](docs/jogos/README.md) (comece pelo
  [Minecraft](docs/jogos/minecraft/README.md));
- tudo sobre o bridge, o host, o Studio, ferramentas, portas e problemas:
  [docs/COMO-RODAR.md](docs/COMO-RODAR.md);
- escrever scripts e projetos: [docs/SCRIPTS.md](docs/SCRIPTS.md).

## Documentação

**Geral**

| Documento | Conteúdo |
| --- | --- |
| [docs/COMO-RODAR.md](docs/COMO-RODAR.md) | Requisitos, compilação, bridge, ViGEmBus, `modbridge status`, host, Studio, benchmark, E2E, variáveis de ambiente, portas, logs, jogos sem shim, solução de problemas |
| [docs/VERSOES.md](docs/VERSOES.md) | Como sai uma versão nova |
| [docs/SCRIPTS.md](docs/SCRIPTS.md) | Escrever scripts e projetos: `IModScript`, `ScriptContext`, eventos, ações síncronas e assíncronas, capacidades, catálogo de eventos, boas práticas |
| [docs/STUDIO.md](docs/STUDIO.md) | Guia do ModBridge Studio: projetos, modelos, exemplos, editor, validação, autocomplete, execução, atalhos, configurações |
| [docs/MIDIA.md](docs/MIDIA.md) | Ferramentas de mídia do bridge: prints, clipes de áudio e de vídeo, replay, privacidade |
| [docs/IA.md](docs/IA.md) | Guia da IA local (Motor LLM): requisitos, `ctx.Ai()`, perfis, contexto e ferramentas do jogo, várias IAs, cérebros, Studio, desempenho, privacidade |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Camadas, fluxos, threads, sessões, mídia, hot reload, como os outros jogos entram |
| [docs/PROTOCOL.md](docs/PROTOCOL.md) | Referência do Control API, do Game Link e da memória compartilhada |
| [docs/CONTRACTS.md](docs/CONTRACTS.md) | Contrato fixo entre os componentes (endereços, nomes, capacidades, eventos, versões) |
| [docs/STUDIO-CONTRACTS.md](docs/STUDIO-CONTRACTS.md) | Contrato do Studio: modo projeto, serviços de linguagem, app, modelos, regras MB, exemplos |
| [docs/IA-CONTRACTS.md](docs/IA-CONTRACTS.md) | Contrato da IA local: cliente do motor, camada de IA, cérebros, runtime, Studio, testes, exemplos `ia/` |
| [docs/TESTING.md](docs/TESTING.md) | Estratégia de testes, mundo de teste fixo, checklists manuais |
| [docs/propostas/PLANO-UNIFICADO.md](docs/propostas/PLANO-UNIFICADO.md) | O que falta fazer, na ordem |
| [docs/VERIFICACAO-v0.1.md](docs/VERIFICACAO-v0.1.md) | Resultado da verificação da v0.1: testes, roteiros no jogo real, latência, correções |
| [docs/VERIFICACAO-v0.2.md](docs/VERIFICACAO-v0.2.md) | Resultado da verificação da v0.2: Studio, `.exe`, multiplayer, VRChat (simulador e jogo real), mídia |
| [docs/VERIFICACAO-v0.3.md](docs/VERIFICACAO-v0.3.md) | Resultado da verificação da v0.3: IA local no jogo real, cérebros, Studio, correções |
| [docs/benchmarks/](docs/benchmarks/README.md) | Benchmark de latência e relatórios |

**Por jogo**

| Documento | Conteúdo |
| --- | --- |
| [docs/jogos/](docs/jogos/README.md) | Índice dos guias por jogo |
| [docs/jogos/minecraft](docs/jogos/minecraft/README.md) | Versões, rodar em dev e no launcher, lados e sessão, mundo de teste, capacidades, limitações |
| [docs/jogos/vrchat](docs/jogos/vrchat/README.md) | Sem mod (OSC + OSCQuery), ativar o OSC, instalar e entrar para testar, portas, parâmetros/emotes, termos de uso, exemplos |
| [docs/jogos/skyrim](docs/jogos/skyrim/README.md) | Requisitos (Steam 1.7.104 + SKSE 2.3.1), instalar pelo Studio, abrir pelo SKSE, desligar pelo poder "ModBridge", desinstalar, versão desconhecida, limitações |
| [docs/jogos/bg3](docs/jogos/bg3/README.md) | Situação, input e captura sem shim, plano do shim, o que testar primeiro |
| [docs/jogos/witcher3](docs/jogos/witcher3/README.md) | Idem |
| [docs/jogos/cyberpunk](docs/jogos/cyberpunk/README.md) | Situação, uso com e sem a DLL, VR |
| [docs/jogos/darksouls3](docs/jogos/darksouls3/README.md) | Instalar, por que só offline, opções de imagem, mods |

Documentação técnica dos shims (para quem implementa): [games/README.md](games/README.md).

## Estrutura do repositório

```
modbridge/
├── proto/modbridge/v1/        common.proto · control.proto · gamelink.proto · coop.proto · vr.proto (fonte da verdade)
├── proto/motorllm/v1/         motorllm.proto (cópia exata do contrato do Motor LLM, a IA local)
├── bridge/                    workspace Rust
│   ├── crates/                mb-proto · mb-core · mb-gamelink · mb-server · mb-media · mb-loader · mb-peer · mb-gesture · mb-vr* · mb-framegen · …
│   ├── adapters/              mock · minecraft · skyrim · vrchat · cyberpunk* · darksouls3 · bg3 · witcher3
│   └── bridge-app/            binários `modbridge-bridge` (sidecar) e `modbridge` (CLI)
├── games/                     shims que rodam dentro de cada jogo (ver games/README.md)
│   ├── minecraft/             mod Fabric (Java 25, Minecraft 26.4.1, nomes oficiais Mojang)
│   ├── skyrim/                plugin SKSE64 (C++ + mb-shim), Papyrus, ModBridge.esp, scripts/fetch-deps.ps1 (fase 8)
│   ├── bg3/                   Osiris + templates do Larian Toolkit (fase 9)
│   ├── witcher3/              WitcherScript próprio (fase 10)
│   ├── cyberpunk/             só DLL própria + RTTI (fase 11)
│   └── darksouls3/            só DLL própria (fase 12)
├── host/                      solução .NET 10 (ModBridge.sln)
│   ├── src/ModBridge.Sdk/              cliente gRPC, API tipada, leitores de memória compartilhada
│   ├── src/ModBridge.Scripting/        Roslyn, AssemblyLoadContext coletável, modo projeto, biblioteca de comandos, cérebros
│   ├── src/ModBridge.Llm/              cliente do Motor LLM (IA local)
│   ├── src/ModBridge.Ai/               IA para jogos: perfis, contexto do jogo, ferramentas, votação, rastro
│   ├── src/ModBridge.Host/             app console que roda scripts e projetos
│   ├── src/ModBridge.Studio/           IDE (WPF + WebView2 + Monaco)
│   ├── src/ModBridge.Studio.Language/  serviços de linguagem C# (Roslyn) do Studio
│   ├── tools/ModBridge.Bench/          benchmark de latência (p50/p95/p99)
│   ├── tools/ModBridge.E2E/            roteiros ponta a ponta contra o jogo real
│   ├── tests/ModBridge.IntegrationTests/  testes contra o bridge com o adaptador mock
│   ├── tests/ModBridge.Studio.Tests/   testes do Studio e dos serviços de linguagem
│   ├── tests/ModBridge.Ai.Tests/       testes do cliente do motor e da camada de IA
│   ├── tests/ModBridge.Testing/        FakeMotor (Motor LLM falso para os testes)
│   ├── scripts/                        scripts soltos (recarregados ao salvar)
│   └── examples/                       projetos de exemplo: geral/ (8), minecraft/ (5), vrchat/ (5), midia/ (3), ia/ (5)
├── blockbench/                modelo do companheiro (.bbmodel) e ferramentas Python que o geram
├── docs/                      guias gerais, contratos, protocolo, roadmap, testes, benchmarks
│   └── jogos/                 um guia por jogo (minecraft · vrchat · skyrim · bg3 · witcher3 · cyberpunk · darksouls3)
├── global.json                fixa o .NET SDK 10 e o Microsoft Testing Platform
└── .github/workflows/ci.yml   cargo build/test · dotnet build/test · gradle build · lint de TODO
```

## Convenções rápidas

- Todo TODO segue `TODO(fase-N, jogo): descrição` (jogo: `comum`, `minecraft`, `bg3`,
  `witcher3`, `cyberpunk`, `darksouls3`). O CI recusa TODO fora do formato.
- Nenhum nome, tipo ou constante do Minecraft em `mb-core`, `mb-server`, nos protos ou no
  `ModBridge.Sdk`. O que for de um jogo só vai em `extra` ou fica no adaptador.
- Unidades neutras no protocolo: milissegundos, metros, graus, IDs como string.

## Contribuir

Veja [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) e [SECURITY.md](SECURITY.md).

## Licença

Licença dupla: **[AGPL-3.0](LICENSE)** ou licença comercial da Evmach Tecnologia Ltda (valores e condições sob consulta). Os seus scripts, projetos e personagens são seus. Os detalhes
estão em [LICENCA.md](LICENCA.md), e o que é de outros autores, em [AVISOS-DE-TERCEIROS.md](AVISOS-DE-TERCEIROS.md).

O ModBridge é um projeto independente. Não é afiliado, aprovado nem patrocinado por Mojang, Microsoft, Bethesda, VRChat, Larian
Studios, CD PROJEKT RED nem pela equipe do SKSE. As marcas são dos respectivos donos. Nenhum arquivo dos jogos é distribuído aqui, e
você precisa ter o jogo original. Respeite os termos de uso de cada jogo e de cada servidor.

**Sem garantia:** o programa é entregue "como está", e você usa por sua conta e risco. Faça cópia dos seus saves antes. A Evmach Tecnologia Ltda
e quem contribui não respondem por saves perdidos, contas suspensas ou mods de outras pessoas, nos termos de
[LICENCA.md](LICENCA.md#sem-garantia-e-limite-de-responsabilidade).
