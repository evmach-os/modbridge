# ModBridge v0.3 — Registro da verificação

Data: 2026-12-19. Mesma máquina das versões anteriores (Windows 11 Pro, .NET SDK 10.0.402, Rust 1.99, JDK 25,
Minecraft 26.4.1 + Fabric Loader 0.20.1), agora com o **motor-llm 0.1.0** (`EvMachMotorLLM.exe`) aberto, numa
**RTX 3080 Ti (12 GB)** e numa **GTX 1660 Super (6 GB)**. Modelos instalados: `gemma-4-E2B-it` (padrão, visão,
`gpu:0`) e `Qwen3.5-0.8B` (só texto).

Escopo: integração com a **IA local** (motor-llm), com as decisões do usuário — só IAs locais em perfis, IA só no
host C#, pasta nova `Cerebros/`, cliente `ModBridge.Llm` mantido no modbridge. Contrato: [IA-CONTRACTS.md](IA-CONTRACTS.md);
guia: [IA.md](IA.md). Implementado inteiro (5 agentes em paralelo) antes de qualquer compilação ou teste.

## 1. Compilação e testes automáticos

| Suíte | Resultado |
| --- | --- |
| .NET (solução inteira) | compilou **de primeira, 0 erros**; no fim, **0 avisos** |
| `ModBridge.Ai.Tests` (novo) | **140 passaram** — cliente do motor contra um **motor falso** (servidor gRPC em named pipe) e contra o **motor real** (pulam sem ele), camada de IA, recuperação de chamadas de ferramenta escritas como texto |
| `ModBridge.IntegrationTests` | aprovados — inclui cérebros (ciclo, pendente sem fila, cancelamento por evento, `ShouldWake`, limite, reserva, só registrar, hot reload descarregando), contexto e ferramentas de jogo contra o mock, os 5 exemplos `ia/` com e sem motor |
| `ModBridge.Studio.Tests` | aprovados — regras MB0007–MB0010, grupo `Cerebros/`, modelo "Cérebro" |
| `ModBridge.Runtime.Tests` | aprovados — `AiStatusMonitor` contra o motor falso e com o motor fechado |
| **Total .NET** | **462 testes, 0 falhas** (1 ignorado por design, o mesmo das versões anteriores) |
| Rust (`cargo test --workspace`) | 235 passaram, 0 falharam (o bridge não mudou nesta versão) |
| Mod Fabric | BUILD SUCCESSFUL (`day_start_hour` em `world.query`) |

## 2. No jogo real (Minecraft + motor-llm real)

| Verificação | Resultado |
| --- | --- |
| `ia/01` — **print + prompt + system + contexto numa linha** (`ctx.Ai().Prompt(…).WithScreen().WithSystem(…).WithContext()`) | ok — Gemma 4 em **~2 s** (1º token em 739 ms com a imagem); a resposta foi ao log e ao chat do jogo |
| `ia/02` — NPC que conversa (perfil `rapido`, Qwen) | ok — o aldeão mais próximo respondeu no jogo (1º token em 335 ms) |
| `ia/03` — decisão tipada (`DecideOrDefaultAsync<Reacao>`) com dano real (`/damage`) | ok — **Fugir** em ~1,5 s, justificativa com a vida real (17/20); com o modelo lento, a reserva (regra) agiu sem erro |
| `ia/04` — **cérebro** da Lia (ferramentas, print, conversa, `WakeOn` chat) | ok — "me segue" → `seguir`; "para aí" → `parar`; "diz oi pra todo mundo" → `falar` (**`<Lia> Oi pessoal` no chat**, print conferido); ciclos de 1,3–3,3 s; chat novo cancela o pensamento em curso |
| `ia/05` — **conselho de IAs** (voto Gemma × Qwen, decisão tipada) | ok — dois modelos reais votando; maioria e acordo no log |
| Studio — barra de status "IA: gemma-4-E2B-it"; diálogo **IA e modelos** (motor, caminho do executável detectado, 2 placas com VRAM livre, modelos, perfis do projeto, **Testar perfil** com print → resposta em 1,7 s) | ok (interface real, via DevTools Protocol) |
| Studio — painel **IA → Chamadas** (system, contexto enviado, miniatura do print, resposta, ms, tokens) e **Cérebros** (rodando, ritmo, ciclos, última decisão; **Acordar**, **Parar/Iniciar**, **só registrar**) | ok |
| Motor fechado | os projetos seguem (reservas, `Fallback` dos cérebros); pipe ausente falha em ms |

## 3. Problemas encontrados na verificação e corrigidos

| # | Problema | Correção |
| --- | --- | --- |
| 1 | **Hot reload não descarregava** a versão antiga com um cérebro de decisão tipada (9 de 9 contextos vivos) | O cache estático de acessores do `System.Text.Json` segurava os tipos do script. Ao descarregar uma versão, o host chama o gancho de limpeza que o hot reload do próprio .NET usa (`FrameworkCaches`); o `LlmJson` não guarda mais em cache tipos de assemblies coletáveis |
| 2 | Motor fechando no meio de uma resposta chegava ao script como **cancelamento** (a reserva não agia) | Vira `LlmUnavailableException` ("o motor-llm fechou a conexão no meio da resposta") |
| 3 | **Ferramentas não rodavam e o personagem "falava" a chamada** (`andar_ate{…}` dito em voz alta) — o Gemma 4 E2B às vezes escreve a chamada como texto, sem os marcadores | `LlmToolbox.TryParseTextCall`: reconhece `nome{…}`, `call:nome{…}`, `nome(…)`, `nome("texto")`, `nome arg1 arg2` e o nome sozinho; corrige os tipos pelo esquema; o laço de ferramentas executa a chamada em vez de devolvê-la como fala. Com ferramentas, o system ganha uma instrução curta |
| 4 | O modelo copiava `Dana #<id>` do contexto para `targetId` ("target not found") | As ferramentas aceitam `Nome #id` (fica o id); "seguir a si mesmo" vira seguir o dono |
| 5 | **Cérebro com conversa ficando lento** (5–10 s por ciclo: 28 mil tokens de histórico, um print por ciclo) | Teto de conversa por perfil (`conversationTokens`, padrão 8192): passou, recomeça do system → ciclos de 1,3–3,3 s. O exemplo manda print só quando falam com ela e a cada 3 ciclos |
| 6 | Qualquer bicho levando dano acordava o piloto e **cancelava a votação** | `Brain.ShouldWake(ctx, e)`: filtra os eventos de `WakeOn`; o piloto só acorda com dano no jogador |
| 7 | A hora no contexto da IA saía "00:00" no nascer do sol do Minecraft | `world.query` declara `day_start_hour` (Minecraft = 6); o contexto converte |
| 8 | Perfil com `device: gpu:1` deixava **duas cópias** do Qwen (o motor gera sempre na placa configurada nele; o pedido não escolhe a placa) | A pré-carga usa a placa do motor e avisa no log quando o perfil pede outra; a placa de cada modelo é configurada no motor-llm (tela Modelos) — documentado |
| 9 | Exemplo `ia/03` estourava o limite com o Qwen3.5-0.8B (o motor processa o prompt dele a ~100 tokens/s) | O exemplo decide com o Gemma (~1 s); medidas no [IA.md §11](IA.md#11-desempenho) |
| 10 | `Brain` antigo (`minecraft/03-PensarEReagir`) escondia o tipo novo `Brain` | Renomeado para `ThinkLoop` |

## 4. Limites conhecidos (do motor-llm, fora do escopo do modbridge)

- O pedido não escolhe a **placa**: o motor gera na placa configurada nele para cada modelo.
- **Áudio**: o motor ainda responde "sem suporte"; a API (`WithAudio`, `WithAudioClip`) já existe e passa a funcionar
  quando o motor aceitar.
- O **Qwen3.5-0.8B** processa o prompt a ~100 tokens/s neste motor: bom só para pedidos curtos.
- O VRChat real continua pendente de login no Steam (v0.2); o simulador segue verde.
