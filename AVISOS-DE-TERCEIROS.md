# Avisos de terceiros

O que o ModBridge usa de outros autores. Os textos completos das licenças do que vai no programa estão em
[LICENCAS-DEPENDENCIAS.txt](LICENCAS-DEPENDENCIAS.txt).

## No repositório

| Item | Origem | Licença |
| --- | --- | --- |
| Silero VAD (`bridge/crates/mb-media/assets/silero-vad`) | <https://github.com/snakers4/silero-vad> | MIT ([texto](bridge/crates/mb-media/assets/silero-vad/LICENSE)) |
| Fala de teste (`bridge/crates/mb-media/assets/teste-fala`) | FLEURS pt_br, Google: <https://huggingface.co/datasets/google/fleurs>. Convertida para PCM de 16 bits. Só nos testes | CC BY 4.0 |
| Loader OpenXR 1.1.65 (`bridge/crates/mb-vr/vendor/openxr-loader`), com o JsonCpp | <https://github.com/KhronosGroup/OpenXR-SDK> | Apache-2.0 ou MIT ([textos](bridge/crates/mb-vr/vendor/openxr-loader/LICENSES)); JsonCpp: domínio público ou MIT |
| Gradle Wrapper (`games/minecraft/gradle/wrapper`) | <https://gradle.org> | Apache-2.0 |

## No programa distribuído

| Item | Para quê | Licença |
| --- | --- | --- |
| .NET 10, ASP.NET Core e WPF (Microsoft) | Studio e host | MIT |
| Roslyn, `Microsoft.CodeAnalysis.*` (Microsoft) | compilar e completar os scripts | MIT |
| Microsoft.Data.Sqlite (Microsoft) e SQLitePCLRaw | memória dos personagens | MIT e Apache-2.0 |
| SQLite | memória dos personagens | domínio público |
| Microsoft WebView2 SDK | a janela do Studio | BSD de 3 cláusulas |
| Lua (PUC-Rio), QuickJS-ng e oxc | projetos em Lua e TypeScript | MIT |
| Monaco Editor (Microsoft) | o editor do Studio | MIT |
| gRPC para .NET e Protocol Buffers (Google e autores do gRPC) | comunicação | Apache-2.0 e BSD de 3 cláusulas |
| protobuf-java (Google) | mod do Minecraft | BSD de 3 cláusulas |
| ViGEmBus (Nefarius Software Solutions) | driver do controle virtual, instalado só com o seu aceite | BSD de 3 cláusulas |
| Loader OpenXR (Khronos) e JsonCpp | VR | Apache-2.0 ou MIT; domínio público ou MIT |
| [Streamline](https://github.com/NVIDIA-RTX/Streamline), (c) 2022-2023 NVIDIA, e [FidelityFX SDK](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK), (c) 2026 AMD | VR: formatos usados para pausar a geração de quadros; nenhum código nem DLL deles vai junto | MIT |
| [FidelityFX Super Resolution 2](https://github.com/GPUOpen-Effects/FidelityFX-FSR2), (c) 2022-2023 AMD | `mb-fsr2`: nomes e ordem das constantes, para reconhecer o FSR 2 que um jogo já traz; nenhum código nem programa dela vai junto | MIT |
| [cyberpunk-vr-port](https://github.com/dariulone/cyberpunk-vr-port), (c) 2026 dariulone | VR do Cyberpunk: onde ficam pontos do motor e como chamar funções dele; o código é nosso | MIT |
| [REFramework](https://github.com/praydog/REFramework), (c) 2019 praydog | Resident Evil 4 (remake): o formato do sistema de tipos da RE Engine, as etapas do quadro e como desenhar o segundo olho; o código é nosso | MIT |
| [re4uhd-modern-controls](https://github.com/TuxLux40/re4uhd-modern-controls), (c) 2026 TuxLux40, e [re4-boshjerns-sdk](https://github.com/boshjerns/re4-boshjerns-sdk), (c) 2026 boshjerns | Resident Evil 4 (2005): onde ficam funções e dados do jogo; o código é nosso | MIT |
| [re4_tweaks](https://github.com/nipkownix/re4_tweaks), (c) 2021 nipkow | Resident Evil 4 (2005): nomes e lugares de dados do jogo; o código é nosso | zlib |
| Bibliotecas Rust | bridge | [LICENCAS-DEPENDENCIAS.txt](LICENCAS-DEPENDENCIAS.txt) |

O pacote completo inclui também o [motor-llm](https://github.com/evmach-os/motor-llm), com os avisos dele.

## Plugin do Skyrim (compilado por você)

O plugin **não vai nos pacotes prontos**. Os scripts de `games/skyrim/scripts` baixam estes códigos para o seu computador:

| Item | Para quê | Licença |
| --- | --- | --- |
| [SKSE64](https://github.com/ianpatt/skse64) (Ian Patterson, Stephen Abel, Brendan Borthwick e outros) | carregador do Skyrim e classes do jogo | a dos autores. O `skse64_license.txt` só proíbe o uso pela equipe do Skyrim Together e **não traz permissão expressa para redistribuir**: peça aos autores antes de distribuir o SKSE ou um plugin compilado com ele |
| [ianpatt/common](https://github.com/ianpatt/common), (c) 2006-2020 Ian Patterson | apoio ao SKSE | zlib |
| [Xbyak](https://github.com/herumi/xbyak), (c) 2007 MITSUNARI Shigeo | geração de código, vem com o SKSE | BSD de 3 cláusulas |
| [JSON for Modern C++](https://github.com/nlohmann/json), (c) Niels Lohmann | leitura de JSON | MIT |

## Avatares de exemplo

São do Skyrim: não ficam no repositório nem vão nos pacotes prontos. **Seed-san model by VirtualCast, Inc.**; VRM1 Constraint Twist Sample, (c) 2022 pixiv Inc.;
Lucy e Kael, gerados com o MPFB2 e recursos CC0 do MakeHuman (o rosto da Lucy, a partir de uma imagem gerada por IA). Fontes e termos:
[tools/mb-avatar/models/LICENSES.md](tools/mb-avatar/models/LICENSES.md).

## Ferramentas que não são distribuídas

Fabric Loader e Loom, o Creation Kit, o Blender e os jogos ficam na máquina de quem usa, cada um com a sua licença.
