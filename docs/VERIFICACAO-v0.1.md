# ModBridge v0.1 — Registro da verificação

Data: 2026-12-19. Máquina de desenvolvimento Windows 11 Pro (sessão RDP), Rust 1.99 (MSVC),
.NET SDK 10.0.402, Microsoft OpenJDK 25.0.5, Minecraft 26.4.1 + Fabric Loader 0.20.1 (dev, Loom
1.20.2), ViGEmBus 1.22.0 (driver 1.21.442.0).

A implementação inteira foi escrita antes de qualquer compilação ou teste; depois, tudo foi
compilado, testado e corrigido nesta ordem: testes automáticos, servidor dedicado, singleplayer
sem Fabric API, singleplayer com Fabric API, mídia, controle virtual, benchmark.

## 1. Testes automáticos

| Suíte | Comando | Resultado |
| --- | --- | --- |
| Rust (unitários + integração com mock + fake shim) | `cargo test --workspace` em `bridge/` | **156 passaram**, 0 falharam (5 manuais de mídia ignorados por padrão) |
| C# (integração contra o bridge com `--mock`, scripting, memória compartilhada) | `dotnet test --solution host/ModBridge.sln` | **47 passaram**, 0 falharam, 1 ignorado por design (o mock declara todas as capacidades) |
| Mod Fabric | `gradlew build` em `games/minecraft/` | BUILD SUCCESSFUL |

Os testes C# incluem: os 3 scripts de exemplo rodando contra o mock sem alteração, hot reload
com troca de comportamento em menos de 1 s e 100 recargas com todos os `AssemblyLoadContext`
descarregados (verificado por `WeakReference`).

## 2. Ponta a ponta com o Minecraft real

Ferramenta: `host/tools/ModBridge.E2E` (roteiros por fase). Mundo fixo: seed `modbridge`.

| Cenário | Resultado |
| --- | --- |
| Servidor dedicado com o mod, sem Fabric API | conecta (`SIDE_SERVER`, 23 capacidades); hora, bloco, spawn/listagem de NPCs com goals, animação, fala, alvo de ataque, companheiro, visão e `UNAVAILABLE` para comandos de cliente: ok. Movimento de NPC sem efeito visível por falta de jogador (ver §5) |
| Singleplayer sem Fabric API (cliente + servidor integrado numa só sessão) | roteiro completo **23/23** |
| Singleplayer **com** Fabric API (`-PwithFabricApi`, 53 mods) | roteiro completo **23/23**; `/modbridge status` mostra os dois lados conectados |
| Caminhada controlada (`SetMovement`, 2 s) | 8,63 m = **4,32 m/s** (vanilla: 4,317 m/s), parou no tempo pedido |
| Companheiro pega e entrega item | `pick_up` e `give` com `companion.action_finished` de sucesso |
| Audição | companheiro ouviu `entity.pig.hurt` a 4,0 m (volume 0,75) |
| Visão | companheiro vê jogador e aldeões; com uma parede de pedra entre ele e o aldeão, o aldeão sai do `seen`, e volta sem a parede |
| Clima | `SetWeather` rain, thunder e clear lidos de volta em `GetWorld` |
| Clique direito real via SendInput | `companion.interact` (fonte = jogador, alvo = companheiro, item na mão) |
| Teclado real via SendInput | Tab + Enter na tela de morte → jogador renasce |
| Captura de tela (WGC) | quadros BGRA lidos pelo `FrameReader` do SDK; modelo e textura do companheiro conferidos visualmente |
| Captura de áudio (WASAPI loopback) | 44,1 kHz, 2 canais, f32le, lidos pelo `AudioReader` |
| Controle virtual (ViGEmBus) | XInput do Windows leu botão A e analógico Y = 32767 durante o hold e neutro depois |
| Reconexão | bridge reiniciado com o jogo aberto: os dois links voltaram sozinhos numa sessão só |
| Hot reload contra o jogo | salvar → nova versão ativa em **486 ms**, estado preservado |
| Scripts de exemplo contra o jogo | 240 ticks, 0 erros de script |

### Critérios de pronto da v0.1

- [x] Um script C# move o protagonista, lê os NPCs próximos e reage a um som, com o jogo rodando
- [x] Editar o script e salvar muda o comportamento em menos de 1 s, sem reiniciar jogo nem host
- [x] O companheiro aparece com modelo próprio, segue o jogador e responde a interação
- [x] `GetPerception` diz quem vê e quem ouve num cenário de teste
- [x] O mesmo script roda contra o `mock` sem nenhuma alteração
- [x] Ida e volta host → bridge → jogo abaixo de 5 ms (p95)

## 3. Latência

| Transporte | host → bridge (p95) | host → bridge → jogo (p50 / p95 / p99) | Relatório |
| --- | --- | --- | --- |
| Named pipe | 0,700 ms | 0,459 / **0,777** / 1,142 ms | [benchmarks/2026-12-19-minecraft-26-4-1-pipe.md](benchmarks/2026-12-19-minecraft-26-4-1-pipe.md) |
| TCP | 0,817 ms | 0,606 / **0,940** / 1,239 ms | [benchmarks/2026-12-19-minecraft-26-4-1-tcp.md](benchmarks/2026-12-19-minecraft-26-4-1-tcp.md) |

5000 pings por série, sem contar a espera pelo tick (o `LinkPing` é respondido na thread de rede
do jogo). Meta da v0.1: p95 < 5 ms.

## 4. Problemas encontrados na verificação e corrigidos

| # | Problema | Correção |
| --- | --- | --- |
| 1 | Sem Fabric API, a textura e os idiomas do mod não carregavam (o Fabric Loader sozinho não registra assets de mods como resource pack) | Carregador próprio: mixin em `BuiltInPackSource#loadPacks` adiciona um pack obrigatório com a raiz do mod (`client/resources/ModResourcePacks`); desligado quando o resource loader do Fabric API está presente |
| 2 | **Crash nativo do bridge** (access violation) ao iniciar uma captura de tela depois de outra | O cache de fábricas WinRT do `windows-rs` ficava pendurado quando todas as threads MTA saíam e o COM desmontava o apartamento; o `mb-media` agora mantém o MTA vivo com `CoIncrementMTAUsage`. Estresse: 18 sessões de captura seguidas sem falha |
| 3 | Primeiro relatório do controle virtual recusado (`win error 259`) logo após plugar | Repetição por até 1 s em erros transitórios do driver, sem recriar o alvo |
| 4 | `focus_window` pegava a primeira janela cujo título contivesse o texto (podia ser um editor) e o clique ia para a janela sob o cursor | Melhor correspondência (igual > começa com > contém, desempate pela maior janela) e cursor centralizado na janela antes de cliques |
| 5 | `GetWorld` devolvia o clima visual (interpolado) em vez do autoritativo | Lê `WeatherData` do servidor; o nível visual vai em `extra` |
| 6 | Animação do companheiro não aparecia em `EntityState.animation` nos snapshots | Interface `AnimatedEntity` no núcleo, implementada pelo companheiro |
| 7 | Lado do jogo desconectado devolvia `UNIMPLEMENTED` | `UNAVAILABLE` quando o adaptador declara a capacidade mas o lado que a traz não está conectado (CONTRACTS §4) |
| 8 | `dotnet test` no .NET 10 recusa o modo VSTest | `global.json` na raiz ativa o Microsoft Testing Platform; CI usa `dotnet test --solution` |

Também foi adicionado um registro de falhas fatais ao bridge (`bridge-app/src/crash.rs`): exceções
nativas não tratadas escrevem código, endereço e backtrace no stderr — foi o que localizou o #2.

## 5. Observações

- Servidor dedicado sem jogadores não faz tick das entidades (no 26.x os chunks de spawn não
  ficam carregados e o servidor pausa vazio): comandos de movimento de NPC só têm efeito visível
  com um jogador por perto.
- `Chat` com `/comando` executa com as permissões do jogador (mundos sem cheats recusam comandos
  de operador).
- `focus_window` depende da trava de primeiro plano do Windows: com o usuário digitando ativamente
  em outra janela, o Windows pode recusar o foco. O bridge devolve erro claro ("o Windows não
  permitiu trazer a janela para o primeiro plano") em vez de enviar a entrada para a janela errada.
- O Minecraft Java não lê controles nativamente; o controle virtual foi verificado pelo XInput do
  Windows. Ele serve aos jogos que aceitam controle (BG3, Witcher 3, Cyberpunk).
