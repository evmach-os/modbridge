# ModBridge — Roadmap

Fases até a v0.1 (Minecraft) e depois para Baldur's Gate 3, The Witcher 3 e Cyberpunk 2077.
Cada fase termina com algo demonstrável.

> **Status:** v0.1 verificada em 2026-12-19 ([VERIFICACAO-v0.1.md](VERIFICACAO-v0.1.md)).
> **v0.2** verificada em 2026-12-19 ([VERIFICACAO-v0.2.md](VERIFICACAO-v0.2.md)): ModBridge Studio (IDE),
> `ModBridge.exe` único com bandeja e bridge supervisionado, Minecraft multiplayer, VRChat via OSC
> (simulador e VRChat real), ferramentas de mídia e exemplos por jogo.
> **v0.3** (IA local pelo motor-llm + cérebros) verificada em 2026-12-19 ([VERIFICACAO-v0.3.md](VERIFICACAO-v0.3.md); guia: [IA.md](IA.md)).
> Como rodar cada jogo: [jogos/](jogos/README.md).

| Fase | Implementação | Verificação |
| --- | --- | --- |
| 0. Fundação | entregue | ok |
| 1. Fatia vertical no Minecraft | entregue | ok |
| 2. Controle do protagonista | entregue | ok |
| 3. Ambiente e NPCs | entregue | ok |
| 4. Percepção | entregue | ok |
| 5. Companheiro "player 2" | entregue | ok |
| 6. Scripting C# com hot reload | entregue | ok |
| 7. Endurecimento e v0.1 | entregue | ok |
| 8. Skyrim SE (v0.4, [plano](propostas/PLANO-SKYRIM.md)) | entregue | ok no jogo; IA local em parte ([relatório](VERIFICACAO-v0.4.md)) |
| 9. Baldur's Gate 3 | não iniciada | — |
| 10. The Witcher 3 | não iniciada | — |
| 11. Cyberpunk 2077 | em andamento: leitura, 3D e controles em VR | em parte no jogo 2.51 |
| 12. Dark Souls III | pronto, com co-op; sem VR | no jogo 1.15.2, offline |
| v0.2 — Studio (IDE), runtime/`.exe` e bandeja | entregue | ok |
| v0.2 — Minecraft multiplayer (protocolo 1.1) | entregue | ok |
| v0.2 — VRChat via OSC + parâmetros de entidade (protocolo 1.2) | entregue | ok (simulador e VRChat real) |
| v0.2 — Ferramentas de mídia (prints, clipes, replay) | entregue | ok |
| v0.3 — IA local (motor-llm) + cérebros | entregue | ok |
| v0.3.4–v0.3.9 — parceiro autônomo, aprendizado, planos, Player IA, primitivas de mundo (protocolo 1.8) | entregue | parcial (testes de integração) |
| v0.4 — IA online opcional (modelos `provedor:modelo` pelo motor-llm v3, com aceite no motor) | implementada | pendente (sem chamada real a provedor) |
| v0.4 — Studio: Programar com o motor-llm, Blender ao vivo, enviar para o Skyrim, 3D | entregue | parcial (falta com IA real; 3D local ok) |
| v0.5 — Áudio: a IA ouve o microfone e o som do jogo ([AUDIO.md](AUDIO.md)); parceira com IA mais obediente | entregue | parcial: falta microfone e jogo reais ([relatório](VERIFICACAO-v0.5.md)) |
| Próximo jogo completo sugerido: Luanti (mod Lua próprio) | não iniciada | — |

Decisões que mudaram em relação ao plano original: Minecraft **26.4.1** com Java 25 e nomes
oficiais da Mojang (por isso `LocalPlayer`, e não o `ClientPlayerEntity` dos nomes Yarn); host
em **.NET 10** (o .NET 8 sai de suporte em novembro de 2026); modelo do companheiro escrito em
código no formato de exportação "Modded Entity" do Blockbench, com um `.bbmodel` equivalente.

## v0.1 — Minecraft

### Fase 0 — Fundação

- [x] Repositório com as pastas dos quatro jogos desde o início: adaptadores stub de BG3,
      Witcher 3 e Cyberpunk declarando zero capacidades, e um README com a abordagem técnica de
      cada jogo (`games/*/README.md`)
- [x] Adaptador `mock` no bridge, provando que o núcleo funciona sem o Minecraft
- [x] CI: cargo build/test, dotnet build/test, gradle build e lint do formato de TODO
- [x] v1 fechada de `common.proto`, `gamelink.proto` e `control.proto`
- [x] Geração de código nas três linguagens: Rust (`build.rs`), C# (`Grpc.Tools`), Java (plugin
      protobuf do Gradle)
- [x] `Ping` ponta a ponta host → bridge → resposta, com medição de latência
- [x] Regras registradas: nada do Minecraft em `mb-core`/`mb-server`/protos/SDK; unidades
      neutras (ms, m, graus, IDs string); regra dos dois jogos para campos novos

### Fase 1 — Fatia vertical no Minecraft

- [x] Mod Fabric conecta no bridge, envia `Hello` com capacidades e reconecta sozinho (backoff
      0,5 s → 5 s)
- [x] `GetPlayers` e `ListNpcs` retornam posição, rotação, vida e tipo
- [x] `TickSnapshot` com deltas por tick (50 ms), enviado só quando algo mudou
- [x] Host C# assina eventos e imprime no console
- [x] Benchmark `ModBridge.Bench` (Ping sem e com sessão, p50/p95/p99)
- [x] Números do benchmark registrados em `docs/benchmarks/` (meta p95 < 5 ms): p95 = 0,777 ms (pipe), 0,940 ms (TCP)

### Fase 2 — Controle do protagonista

- [x] Lado cliente: `SetMovement`, `Look`, `Jump`, `Attack`, `UseItem` aplicados no `LocalPlayer`
      a cada tick
- [x] `Chat` e comandos do jogo (mensagem começando com `/`)
- [x] `mb-media`: teclado e mouse virtuais (SendInput) e controle virtual (ViGEmBus), funcionando
      em qualquer jogo
- [x] Detecção do ViGEmBus na primeira execução (serviço/driver instalado e versão mínima 1.17);
      se faltar, pergunta ao usuário e só com o aceite roda o instalador oficial com elevação e
      verifica de novo
- [x] Recusa ou falha: desativa só `input.gamepad`, registra o motivo e permite instalar depois
      com `modbridge setup gamepad`
- [x] `mb-media`: captura de tela (Windows Graphics Capture) e de áudio (WASAPI loopback) para
      memória compartilhada
- [x] SDK C#: leitor do ring buffer de frames e de áudio

### Fase 3 — Ambiente e NPCs

- [x] `World`: tempo, clima, `SetBlock`, `SpawnEntity`, `Despawn`
- [x] Leitura de comportamento: goals ativos da IA (`GoalSelector`), alvo atual, pose e estado de
      animação
- [x] Comandos de NPC: `MoveTo` (navegação do mob), `Follow`, `AttackTarget`, `LookAt` (e
      `PlayAnimation`, `Say`)
- [x] Eventos: spawn, morte, dano, mudança de alvo, mudança de goal (`entity.*`)

### Fase 4 — Percepção

- [x] Visão: campo de visão configurável + raycast de linha de visada até cada entidade próxima
- [x] Audição: intercepta sons tocados no servidor e calcula quem ouve, por distância, atenuação
      e oclusão simples por blocos
- [x] `GetPerception(npc)` e evento `perception.changed`

### Fase 5 — Companheiro "player 2"

- [x] Tipo de entidade `modbridge:companion` com IA própria vazia (controlada pela API)
- [x] Modelo e animações próprios, escritos em código no formato "Modded Entity" do Blockbench
      (com `.bbmodel` equivalente), desenhados por renderer e sistema de animação próprios (sem
      GeckoLib)
- [x] `SpawnCompanion`, `ControlCompanion` (andar, seguir, atacar, pegar e entregar itens, falar)
- [x] Interação: clique direito gera o evento `companion.interact`, tratado pelo script C#

### Fase 6 — Scripting C# com hot reload

- [x] Compila `scripts/*.cs` com Roslyn ao salvar e carrega num `AssemblyLoadContext` coletável
- [x] Interface `IModScript` com `OnStart`, `OnTick`, `OnEvent`, `OnStop`; estado passado entre
      versões por um dicionário serializável
- [x] Biblioteca de comandos: ir até, patrulhar, seguir jogador, reagir a som
- [x] Erros de compilação no console com linha e coluna, sem derrubar o host

### Fase 7 — Endurecimento e v0.1

- [x] Timeouts, reconexão e versão de protocolo checada no `Hello`
- [x] Testes de integração com o adaptador `mock` no bridge
- [x] Documentação do protocolo ([PROTOCOL.md](PROTOCOL.md)) e três scripts de exemplo
- [x] Benchmark repetido e registrado ([benchmarks/](benchmarks/))
- [x] Tag `v0.1.0`

## Depois da v0.1

Ordem: **Skyrim → BG3 → Witcher 3 → Cyberpunk** (o Skyrim entrou na frente em 2026-12-20: [PLANO-SKYRIM.md](propostas/PLANO-SKYRIM.md)). O Skyrim, o BG3 e o Witcher 3 têm ferramentas oficiais de conteúdo (Creation Kit,
Larian Toolkit, REDkit); o Cyberpunk, sem RED4ext, exige mais engenharia reversa. Em cada jogo,
o primeiro teste é o `mb-media` (input virtual e captura), que já funciona sem shim; depois o
teste de fumaça (conecta, `Hello`, lista o player); depois leitura de NPCs; só então comandos.

Os pontos de código marcados para cada fase podem ser achados com
`git grep -n "fase-8, "` (Skyrim e o comum), `git grep -n "fase-9, "`, `git grep -n "fase-10, "` e `git grep -n "fase-11, "`.

### Fase 8 — Skyrim Special Edition (v0.4)

Plano completo, marcos M0–M8 e roteiros de verificação: [PLANO-SKYRIM.md](propostas/PLANO-SKYRIM.md). O contrato
novo (companheira, diálogo, missão, local) é o **protocolo 1.9**. Usa o `mb-loader` (assinaturas) e o `mb-shim` (cliente
Game Link em Rust com API C), que ficam prontos para os jogos seguintes.

### Fase 9 — Baldur's Gate 3

Comum aos jogos nativos (`bridge/crates/mb-loader`; parte já entra com o Skyrim):

- [ ] Proxy DLL própria: repasse dos exports para a DLL original em `System32`, escolha do nome
      por jogo (a partir da tabela de imports do executável), início numa thread própria fora do
      `DllMain`
- [ ] Resolução de assinaturas por padrão de bytes (pattern scan) sobre as seções do executável,
      com cache por versão
- [ ] Hooks em Rust (detour com trampolim), instalação e remoção limpas
- [ ] Detecção da versão do executável; versão desconhecida → modo só leitura
- [ ] Cliente Game Link em Rust reaproveitável (mesmo framing do `mb-gamelink`), com filas que
      nunca bloqueiam a thread do jogo
- [ ] Log em arquivo e config `modbridge.toml` ao lado da DLL
- [ ] Teste de fumaça genérico: conecta, faz `Hello`, lista o player

Baldur's Gate 3 (`games/bg3`, `bridge/adapters/bg3`):

- [ ] Validar o `mb-media` no BG3 (teclado/mouse, controle virtual, captura)
- [ ] Localizar o Osiris e o mundo de entidades (ECS) no executável; ler o player
- [ ] Mapear personagens, status e eventos do Osiris para `Npc` e `Events`
- [ ] Goal Osiris `ModBridge` (fila de requisições e resultados via bancos do Osiris)
- [ ] NPC novo a partir de templates do Larian Toolkit para `Companion`
- [ ] Preencher a tabela de capacidades do adaptador e o teste de fumaça

### Fase 10 — The Witcher 3

- [ ] Validar o `mb-media` no Witcher 3
- [ ] Funções nativas expostas ao WitcherScript pela DLL (registro próprio no RTTI do jogo)
- [ ] `modbridge.ws` na pasta `mods` chamando essas funções no tick
- [ ] Mapear NPCs, IA e animações
- [ ] Preencher a tabela de capacidades e o teste de fumaça

### Fase 11 — Cyberpunk 2077

- [ ] Validar o `mb-media` no Cyberpunk
- [x] Localizar o registro de tipos do RTTI da REDengine 4
- [x] Ler player e NPCs
- [x] Chamar as funções do jogo
- [x] Spawn de NPC
- [x] Parceiro: segue, luta, sai de cena na história e volta
- [ ] Animações
- [x] Preencher a tabela de capacidades e o teste de fumaça

### Fase 12 — Dark Souls III

Só offline, na versão 1.15.2. O guia: [docs/jogos/darksouls3](jogos/darksouls3/README.md).

- [x] Fechar a internet para o jogo antes de qualquer outra coisa
- [x] Ler jogador, inimigos, inventário e área; comandos, teleporte e eventos
- [x] DLSS, quadros gerados e baixa latência em DirectX 11, no compartilhado
- [x] Instalar, remover e escolher a imagem pelo Studio; exemplos em C#
- [x] Co-op com progresso compartilhado: amigo, inimigos, chefes, fogueiras e portas
- [ ] Co-op provado com dois computadores
- [ ] VR

## v0.3 — IA local (motor-llm) + cérebros

Contrato: [IA-CONTRACTS.md](IA-CONTRACTS.md); guia: [IA.md](IA.md). Decisões: só IAs **locais** do motor-llm
(`MotorLLM.exe`), em perfis com nome — nada sai da máquina (a v0.4 abre modelos online opcionais, só com aceite); a IA mora só no host C# (o bridge Rust não muda);
o motor é opcional.

- `ModBridge.Llm`: cliente do motor (copiado do motor-llm e mantido aqui) + `proto/motorllm/v1`.
- `ModBridge.Ai`: perfis com reserva (`ai` no manifesto), pedido fluente (print + prompt + system + contexto),
  contexto do jogo, ferramentas de jogo, votação e roteador entre perfis, rastro de chamadas.
- Scripting: `ctx.Ai()`, `ctx.Llm()` e os **cérebros** (`Cerebros/`, `[Brain]`, `Brain<T>`), com ciclo por tempo e
  por evento, sem fila, `DryRun` e `Fallback`.
- Studio: item IA na barra de status, painel **IA** (Chamadas e Cérebros), diálogo **IA e modelos**, modelo de
  arquivo "Cérebro" e regras MB0007–MB0010; runtime com `AiStatusMonitor`.
- 5 exemplos em `host/examples/ia/` (rodam contra o `mock` com e sem o motor) e testes com o `FakeMotor`.

Pronto quando verificado: os testes passam sem o motor e com o `FakeMotor`; os exemplos `ia/` rodam com o motor
real (dois modelos, duas placas) e no jogo; o painel IA mostra o rastro de cada chamada.

## v0.4 — IA online opcional

Decisão: **por padrão, nada sai do computador**. Modelos online (Anthropic, OpenAI, xAI, NVIDIA, Google, DeepSeek,
MiniMax, Z.ai, OpenRouter) entram **pelo motor-llm** (protocolo v3; `motor-llm/docs/ONLINE.md`) com o nome
`provedor:modelo`, e só depois do **aceite explícito** de que os dados saem do computador. Aceito uma vez, vale; um
modelo online pode virar o padrão. A **fonte da verdade do aceite é o motor** (o Studio mostra o texto dele e registra
a decisão); as chaves ficam só no motor. Guia: [IA.md §4.2](IA.md#42-modelos-online-opcional); contrato:
[IA-CONTRACTS §2.2](IA-CONTRACTS.md#22-modelos-online--contrato-versão-3-do-motor-llm).

- [x] `proto/motorllm/v1` e `ModBridge.Llm` sincronizados com o motor (v3: `LlmOnline`, `LlmOnlineConsentRequiredException`,
      `LlmModel.IsOnline/Provider`, `LlmMetrics.Provider/CostUsd`, `LlmException.Reason`).
- [x] `ModBridge.Ai`: perfis com modelo online e reserva local ↔ online (sem aceite, sem chave, cota, provedor fora →
      a reserva responde); `AiOnlineConsentRequiredException` com frase clara; provedor e custo no rastro.
- [x] Studio: "Modelos online" no diálogo IA e modelos (aceite com o texto do motor, revogar, provedores, "Usar como
      padrão"), selo do provedor e "dados saem do computador" nas listas, aceite ao escolher o primeiro online,
      provedor/custo no painel IA → Chamadas.
- [ ] Verificar com o motor real e uma chave de cada provedor (o motor só foi validado com um provedor falso).

## v0.5 e v0.6 — Ouvir e falar

- [x] v0.5: ouvir o microfone e o som do jogo ([AUDIO.md](AUDIO.md), CONTRACTS §23).
- [x] v0.6: a companheira fala pelo motor-llm, com voz local ou online e uma tomada por emoção (CONTRACTS §24).
- [x] v0.6: no Minecraft, a voz sai de onde ela está e quem joga junto também ouve (CONTRACTS §25, protocolo 1.10).
- [ ] Ouvir de ouvido no Minecraft e no Skyrim, com microfone de verdade ([VERIFICACAO-v0.6.md](VERIFICACAO-v0.6.md)).

## Riscos

| Risco | Impacto | Mitigação |
| --- | --- | --- |
| Protocolo moldado pelo Minecraft | Retrabalho grande ao entrar no próximo jogo | Adaptador `mock`, regra dos dois jogos, revisão do núcleo sem nomes de jogo, unidades neutras |
| Sem extenders de terceiros | Fases 8–10 bem mais longas: loader, hooks e acesso às entidades são nossos | `mb-loader` comum aos três jogos; começar cada jogo só por leitura de estado |
| Atualizações de jogo ou do Fabric Loader | Shim para de carregar ou assinaturas mudam | Versões fixadas ([CONTRACTS.md §2](CONTRACTS.md#2-versões-fixadas)); assinaturas por padrão de bytes em vez de offsets fixos; teste a cada atualização |
| Conflito com outros mods (Fabric API, mods do usuário) | Mixins se sobrepõem | Mixins pequenos e com prioridade definida; teste com e sem Fabric API |
| Hot reload vazando memória | Host fica lento depois de muitas recargas | `AssemblyLoadContext` coletável, sem referências estáticas ao script antigo, teste com 100 recargas |
| Thread do jogo bloqueada | Travadas e queda de FPS | Shim só enfileira comandos e aplica no tick; rede sempre em thread separada; `LinkPing` respondido na thread de rede |
| Captura de tela pesada | Consumo de CPU e latência | Memória compartilhada, quadros sob demanda, resolução reduzida por padrão (1280×720) |
| Usuário recusa o ViGEmBus | Sem controle virtual | Só `input.gamepad` é desativado; teclado e mouse via SendInput continuam; `modbridge setup gamepad` depois |
| Conflito de proxy DLL com outro mod (fase 8+) | Um dos dois não carrega | Nome de proxy escolhido por jogo, repasse em cadeia para a próxima DLL, documentado no README do jogo |
| IA local ausente, lenta ou sem memória de vídeo (v0.3) | Scripts e cérebros param de decidir | Motor opcional: `...OrDefault...` e `Fallback` dos cérebros; reserva entre perfis; timeout e limite de chamadas por perfil; contexto com teto de tokens; carregamento antecipado (`preload`) |
| IA online (v0.4): dados saindo sem querer, provedor fora, custo | Privacidade e gasto do usuário; cérebro sem resposta | Desligado por padrão; aceite explícito conferido **no motor** a cada pedido, revogável; chaves só no motor; reserva local nos perfis online; provedor e custo no rastro |

## Estratégia de testes

Resumo; detalhes em [TESTING.md](TESTING.md).

- **Unitários no Rust**: roteamento, capacidades, correlação de `request_id`, codec do Game Link.
- **Integração no C#**: o host roda os mesmos scripts contra o `mock` e contra o Minecraft.
- **Benchmark de latência**: na fase 1 e de novo na fase 7, com os números registrados em
  `docs/benchmarks/`.
- **Teste manual** de cada fase num mundo de teste fixo (seed `modbridge`, posição salva).
- **Compatibilidade**: com e sem Fabric API; 100 recargas de script; fluxo de consentimento do
  ViGEmBus.

## Critérios de pronto da v0.1

Marcados só depois de verificados (verificação de 2026-12-19:
[VERIFICACAO-v0.1.md](VERIFICACAO-v0.1.md)):

- [x] Um script C# move o protagonista, lê os NPCs próximos e reage a um som, tudo com o jogo
      rodando
- [x] Editar o script e salvar muda o comportamento em menos de 1 s, sem reiniciar o jogo nem o
      host
- [x] O companheiro aparece com modelo próprio, segue o jogador e responde a interação
- [x] `GetPerception` diz corretamente quem vê e quem ouve o jogador no cenário de teste
- [x] O mesmo script roda contra o `mock` sem nenhuma alteração
- [x] Ida e volta host → bridge → jogo abaixo de 5 ms (p95), sem contar a espera pelo tick
