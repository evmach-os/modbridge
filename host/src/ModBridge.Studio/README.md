# ModBridge Studio

IDE em janela própria (WPF + WebView2, .NET 10) para **escrever, validar, salvar e executar** os projetos de
interação do ModBridge em C# — e o app do usuário final: um único `ModBridge.exe` que sobe o bridge como processo
filho, fica na bandeja, roda o **projeto ativo** sozinho quando um jogo conecta e instala o mod de cada jogo.
Contrato: [`docs/STUDIO-CONTRACTS.md`](../../../docs/STUDIO-CONTRACTS.md) (§4 e §8); IA local:
[`docs/IA-CONTRACTS.md`](../../../docs/IA-CONTRACTS.md) (§5 e §6).

## Como rodar

```powershell
dotnet run --project host/src/ModBridge.Studio                 # janela
dotnet run --project host/src/ModBridge.Studio -- --tray       # só a bandeja (como no "iniciar com o Windows")
dotnet run --project host/src/ModBridge.Studio -- --project D:\Projetos\MeuProjeto
```

- Requer o **Microsoft Edge WebView2 Runtime** (Evergreen; já vem no Windows 11). Sem ele, a janela mostra um aviso
  com o link de download da Microsoft.
- **Primeiro build precisa de internet**: o Monaco Editor não fica no repositório (veja abaixo). Depois, nada usa a rede.
- O app inicia o **bridge** sozinho (`BridgeSupervisor`): em desenvolvimento ele é achado em
  `bridge/target/{release,debug}/modbridge-bridge.exe` (compile com `cargo build` em `bridge/`) ou em
  `MODBRIDGE_BRIDGE_EXE`; se já houver um bridge respondendo no pipe padrão, o app só se anexa a ele.
- Argumentos: `--tray` (inicia escondido na bandeja; a janela e o WebView2 só são criados ao abrir o Studio) e
  `--project <pasta>` (abre o projeto). **Instância única**: rodar o `ModBridge.exe` de novo só repassa os argumentos à
  instância aberta (mostra a janela / abre o projeto) e sai.
- `mcp --project <pasta>`: **servidor MCP** por stdio para as ferramentas de IA — sem janela e fora da instância única
  (seção [Servidor MCP](#servidor-mcp-modbridgeexe-mcp)).

## Distribuição: um único `ModBridge.exe`

```powershell
./tools/publish.ps1             # dist/ModBridge.exe + .sha256 + ModBridge-portatil.cmd (build rápido, sem compressão)
./tools/publish.ps1 -Compress   # .exe menor (build e primeira execução mais lentos; é o que a release usa)
./tools/publish.ps1 -SkipBridge -SkipMod   # reaproveita bridge/target/release e o jar já compilados
```

- Etapas (com o tempo de cada uma): bridge em release (`cargo build --release`), mod do Minecraft (`gradlew build`,
  JDK 25), montagem em `host/obj/publish/bundle/{bridge/*.exe, mods/minecraft/<jar>, drivers/<instalador ViGEmBus>}`
  (o instalador oficial é baixado uma vez para `tools/.cache/`, com o SHA-256 conferido) e `dotnet publish -r win-x64
  --self-contained -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true
  -p:EnableCompressionInSingleFile=<-Compress> -p:ModBridgeBundleDir=<montagem>` (sem ReadyToRun, sem trimming).
- O `.csproj` inclui `$(ModBridgeBundleDir)\**` como conteúdo (saída e publish, com os caminhos relativos) **só
  quando a propriedade é passada**; sem ela é o build de desenvolvimento normal.
- Layout dentro do pacote (relativo a `AppContext.BaseDirectory`, extraído na primeira execução):
  `bridge/modbridge-bridge.exe`, `bridge/modbridge.exe`, `mods/minecraft/modbridge-<versão>.jar`,
  `drivers/ViGEmBus_<versão>.exe`, `examples/**`, `nativos/**` (de `host/nativos`), `wwwroot/**` (com `wwwroot/monaco/vs/**`).
- **Sem dependências instaladas**: o .NET 10 inteiro vai dentro; o bridge é compilado com o runtime C estático
  (`bridge/.cargo/config.toml`), sem `VCRUNTIME140.dll`; o instalador do ViGEmBus vai em `drivers/` (o controle
  virtual instala sem internet, ainda com o seu aceite e o UAC). Só o **WebView2 Runtime** (que vem no Windows 11 e
  na maioria dos Windows 10) precisa existir para o editor; sem ele, a janela explica e dá o link, e o bridge, a
  bandeja e o projeto ativo seguem funcionando.
- **Modo portátil**: uma pasta `dados` ao lado do `ModBridge.exe` liga o modo portátil — configurações, prints,
  clipes, logs, `bridge.json` e downloads ficam nela (`ModBridgeHome`, via `MODBRIDGE_HOME`, que o bridge filho
  herda). Abrindo pelo `ModBridge-portatil.cmd` (que cria a pasta), a extração do pacote do .NET também vai para
  `dados\.net` (`DOTNET_BUNDLE_EXTRACT_BASE_DIR`), em vez de `%TEMP%`. Para levar num pen drive: `ModBridge.exe` +
  `ModBridge-portatil.cmd`.
- Ícone do app: `Assets/modbridge.ico` (16–256 px; também a base dos ícones de estado da bandeja, desenhados em tempo
  de execução com um selo colorido).

## Segundo plano e bandeja

- **Bridge**: processo filho do app (Job Object: morre junto), reiniciado se cair (até 5 vezes por minuto; depois
  "falhou" e o botão **Reiniciar o bridge** no painel Execução). O Studio conecta no endereço do bridge
  supervisionado quando o endereço das configurações está vazio e reconecta quando ele reinicia; com um endereço
  configurado (ou "Conectar" manual a um bridge externo) vale o configurado.
- **Projeto ativo** (`activeProject`): roda sozinho (`ProjectAgent`) quando um jogo conecta — mesmo com a janela
  fechada — se "rodar o projeto ativo automaticamente" estiver ligado (ou se o usuário pediu **Executar** na
  bandeja/painel). Sem projeto ativo, abrir um pergunta se ele passa a ser; já havendo um, só um aviso oferece a troca.
- **Um executor por vez**: o agente e a execução manual nunca rodam juntos. **F5** pausa (para) o agente e executa
  pelo Studio, com a escolha de sessão; **Shift+F5** para a execução manual e, se o projeto ativo estiver para rodar
  automaticamente, o agente volta (o mesmo vale quando a execução manual termina por outro motivo: sessão caiu, outro
  projeto aberto). Console, Problemas e Eventos mostram o que estiver rodando: o agente manda compilações
  (`run/built`, só para o projeto aberto), erros (`run/scriptError`, script `agente: X`), o log (categoria `agente`) e
  os eventos do host dele (quando a assinatura do painel não cobre aquela sessão).
- **Bandeja** (`NotifyIcon`): ícone por estado — cinza (bridge parado/iniciando), azul (bridge ok, nenhum jogo), verde
  (jogo conectado), verde com ponto (scripts rodando), vermelho (bridge caiu/falhou); dica com uma linha por jogo
  (`GameStatus.Summary`, até 127 caracteres, limite do Windows); notificação quando um jogo conecta/desconecta (opção,
  padrão ligada); com a IA local ligada, a dica ganha a linha da IA (`AiStatus.Summary`, ex.: "IA: pronta — gemma-4-E2B-it
  na VRAM (gpu:0)"). Menu: **Abrir Studio** · **Projeto ativo: &lt;nome&gt;** (Executar / Parar / Abrir no Studio) ·
  **IA: …** (o resumo; abre o diálogo "IA e modelos") · **Abrir motor-llm** (só com o motor fechado e o caminho
  conhecido) · **Iniciar com o Windows** (✓; `HKCU\...\Run` com `"ModBridge.exe" --tray`) · **Sair**. Clique no ícone
  abre o Studio.
- **Fechar a janela** com "fechar para a bandeja" (padrão ligado) só esconde (na primeira vez, uma notificação
  explica). **Sair** encerra de verdade: pergunta antes se houver arquivos não salvos e então para o agente (OnStop
  dos scripts), o monitor e o bridge.

## Servidor MCP (`ModBridge.exe mcp`)

`"<ModBridge.exe>" mcp --project "<pasta>"` atende o Model Context Protocol por stdio (o comando é o contrato com os
arquivos de IA dos projetos — `.mcp.json`, `.vscode/mcp.json`, `.cursor/mcp.json` — e não muda). Guia do usuário, configuração
de cada ferramenta e a lista das 12 ferramentas: [`docs/STUDIO.md` §12](../../../docs/STUDIO.md#12-servidor-mcp).

- **Entrada:** `App.OnStartup` desvia para `App.Mcp.cs` antes da instância única quando o primeiro argumento é `mcp`;
  nada do app normal é criado (janela, WebView2, bandeja, bridge supervisionado). O WPF só mantém o processo vivo
  (`ShutdownMode="OnExplicitShutdown"`) e sai com o código do servidor quando o cliente fecha o stdin. O
  `ModBridge.Host` tem o mesmo modo (`ModBridge.Host mcp --project <pasta>`).
- **stdio num WinExe:** o cliente MCP abre o processo com stdin/stdout/stderr redirecionados para pipes; os handles
  padrão existem mesmo sem console, e `Console.OpenStandardInput/Output` os usam direto (sem `AttachConsole`, sem
  janela de console). O stdout é só do protocolo: logo no início o `Console.Out` passa a apontar para o stderr; o log
  vai para o stderr e para `<dados>/mcp.log`.
- **Biblioteca:** `host/src/ModBridge.Mcp` — protocolo mínimo feito à mão em `Rpc/` (JSON-RPC por linha: `initialize`,
  `notifications/initialized`, `ping`, `tools/list`, `tools/call`, `notifications/cancelled`; listas vazias para
  `resources/*` e `prompts/list`), ferramentas em `ModBridgeTools.cs`; testes em `host/tests/ModBridge.Mcp.Tests`.
- **Quem está rodando:** o `ProjectHost` grava `<projeto>/.state/execucao.json` enquanto roda (dono `studio` no F5,
  `segundo-plano` no agente, `host` no `ModBridge.Host`, `mcp` no servidor; aberto sem compartilhar escrita e apagado ao
  fechar, até se o processo morrer) e copia o log para `.state/execucao.log` (`ProjectRunMarker`). O `rodar_projeto`
  recusa rodar de novo um projeto marcado; `ler_logs` lê esse log.
- **Jogo simulado:** `rodar_projeto(mock=true)` sobe um bridge próprio (`BridgeSupervisor`, `--mock --no-prompt
  --no-media --no-vrchat`, pipe e portas novos, `MODBRIDGE_HOME` temporário; morre junto pelo Job Object) — não mexe no
  bridge do app.

## Status do jogo (mod instalado → conectado → scripts rodando)

O `GameStatusMonitor` junta a instalação no disco (`IGameModInstaller.Detect`, a cada 30 s ou ao pedir) e as sessões
do bridge (`ListSessions` a cada 2 s + eventos `session.opened/closed`):

| Estado | Quando |
| --- | --- |
| `modNotInstalled` | jogo não encontrado ou mod não está nas pastas do jogo |
| `modInstalled` | mod no disco, jogo fechado (ou sem o mod carregado) |
| `connected` | há sessão desse jogo no bridge (o mod está executando) |
| `scriptsRunning` | conectado e há scripts rodando nessa sessão (projeto ativo no agente ou execução pelo Studio) |

Jogos sem instalador que conectam (ex.: `mock`) também aparecem. No Studio: segmento na **barra de status** com o
jogo conectado (clique abre o painel) e o diálogo **Jogos e mods** (botão na barra de ferramentas):
um cartão por jogo com o estado, a detecção (perfis/destinos, versão do loader, versão do mod instalado e a do pacote),
**Instalar / Atualizar / Remover** por destino e o link de ajuda quando falta o loader (Fabric); e o cartão **Controle
virtual** (ViGEmBus pelo `Input.GetInputStatus` do bridge) com **Instalar driver**, que antes pede um consentimento
explícito (o que é o ViGEmBus, que precisa de administrador/UAC, que só o controle virtual depende dele) e depois
reinicia o bridge para detectar o driver.

## IA local (motor-llm)

O ModBridge usa só IAs locais do **motor-llm** (`MotorLLM.exe`); o motor é opcional (sem ele nada quebra).

- **Status** (`AiStatusMonitor` do Runtime, no `AiService` do app): consulta `Saude` do motor a cada 3 s (1 s enquanto
  um modelo carrega; motor fechado responde rápido); avisa só quando muda. Resumos: "IA: pronta — X na VRAM (gpu:0)",
  "IA: carregando X (40%)", "IA: motor-llm aberto, nenhum modelo carregado", "IA: motor-llm fechado", "IA: desligada".
  Com `aiEnabled` desligado o monitor não consulta nada. O Studio usa o endereço padrão do motor (`MOTORLLM_ENDERECO` →
  pipe `motor-llm` → TCP 47950); o `ai.address` do projeto vale para os scripts e para os testes.
- **Caminho do motor**: quando o processo `MotorLLM` é visto rodando, o caminho do executável (`MainModule`, ou
  `QueryFullProcessImageName` se o processo for elevado) vai para `motorLlmPath`. **Abrir motor-llm** (diálogo e
  bandeja) inicia esse executável; `startMotorWithStudio` o abre junto com o app (se o motor não estiver aberto).
- **Barra de status**: item **IA** (ponto colorido + modelo pronto, "fechado" ou "desligada"); clique abre "IA e modelos".
- **Painel IA** (embaixo, ao lado de Console/Problemas/Eventos): **Chamadas** — o rastro (`AiTrace`) das chamadas dos
  scripts, cérebros e dos testes (hora, origem, perfil → modelo, resultado, ms, tokens, resposta; ao expandir:
  system, contexto, prompt, miniatura do print, resposta, pensamento, ferramentas e métricas; até 300 chamadas, miniatura
  só nas 30 últimas), **Cérebros** — os cérebros do projeto em execução (F5; sem ela, o projeto ativo em segundo
  plano): iniciar/parar, acordar, "só registrar" (dry run) e a última decisão, ao vivo pelos ciclos — e **Memória** — a
  memória dos personagens do projeto aberto (`ctx.Memory`, `ModBridge.Memory`): lista por mundo (a global à parte) com
  as contagens e "atualizado há…"; ao escolher uma, resumo, fatos, relações (afinidade de -1 a 1 em barra + selo) e
  episódios (mais novos primeiro: tipo, sobre, importância); apagar um item e **Limpar memória** (confirma). Com o
  projeto aberto rodando no Studio (F5 ou segundo plano) usa o `ProjectHost.Memory` dele, ao vivo, relida a cada 3 s com
  a aba visível; parado, abre um `MemoryStore` temporário na pasta do projeto (`ScriptProject.CreateMemoryOptions()`,
  formato da seção `memory` do manifesto: JSON em `.state/memoria` ou SQLite em `.state/memoria.db`) e o descarta — nada
  é criado só para olhar.
- **"IA e modelos"** (barra de ferramentas, barra de status, painel IA, bandeja): o único lugar da **IA padrão**
  (`aiDefaultModel`). Uma página: motor (abrir, ligar, abrir junto), IA padrão com o teste (`modelo:padrao`; com sessão de jogo,
  "com print" e "com a situação", reserva e rastro; sem sessão, direto ao motor), a IA própria dos painéis de criar, modelos
  online, modelos do computador (Carregar — placa padrão/gpu:0/gpu:1/cpu, com progresso — e Descarregar) e, em Avançado, placas
  com VRAM livre e o caminho do motor.
- **IA deste projeto** (primeira linha de **Opções**, `Services/AiManifest.cs`): a opção `ai-model` do projeto ou, sem ela, o
  modelo do perfil padrão. O resto do manifesto fica igual, e a primeira gravação guarda o arquivo de antes em
  `.studio/modbridge.project.antes-ia.json` (nunca trocado nem apagado).
- **Perfis de IA do código** (Opções › Avançado): editor da seção `ai` (perfil padrão, endereço, rastro, e por perfil modelo,
  placa, preload, system, limites, chamadas/min e reserva), com teste por perfil.
- **Qual IA responde** (`ai-choice.js`): a dos painéis de criar, se houver → a do projeto → a padrão → a do motor-llm. A dos painéis
  fica em `localStorage` (`mb.agentModels`); as chaves antigas (`mb.mod`, `mb.coding`, `mb.blender`) são lidas uma vez e ficam.
- **Painel Execução** (direita): começa fechado; a escolha fica em `mb.sidePanel`. Sozinho, só abre com mais de um jogo conectado e
  nenhum escolhido.
- **Explorador**: grupo **Cérebros** (`Cerebros/`, ícone próprio); **Novo arquivo** oferece **Cérebro** (`fs/newFile`
  kind `brain`, modelo do `ProjectTemplates`).
- **Exemplos**: grupo `ia` ("IA local", depois de Mídia), 01–03 simples e 04+ complexos. Versões do mesmo exemplo
  (mesmo número na mesma categoria, ex.: `minecraft/06-MemoriaDoParceiro` e `06-MemoriaDoParceiroIA`) ficam num cartão
  só, com a escolha **sem IA** / **com IA**. Exemplo que usa a IA (categoria `ia` ou `"requiresAi": true` no manifesto)
  só abre com a IA ativa (ligada e o motor-llm respondendo — `enabled && available` do `AiStatusDto`): sem ela, o botão
  fica desligado com a dica "Precisa da IA local ativa (IA e modelos…)" e um atalho para o diálogo; o cartão muda na hora
  com `ai/status`. O `examples/copy` confere a mesma regra (consulta o motor antes de recusar).

## Arquivos de IA e "Abrir com IA"

Proposta: [docs/propostas/ARQUIVOS-IA.md](../../../docs/propostas/ARQUIVOS-IA.md); guia do usuário em
[docs/STUDIO.md §11](../../../docs/STUDIO.md#11-arquivos-de-ia-e-abrir-com-ia).

- **Gerador:** `ModBridge.AiFiles` (biblioteca `net10.0`, sem WPF; testes em `tests/ModBridge.Studio.Tests/AiFilesTests.cs`).
  `AiFilesGenerator.Generate(AiFilesRequest)` grava `AGENTS.md`/`CLAUDE.md` (bloco entre `<!-- modbridge:inicio vX -->` e
  `<!-- modbridge:fim -->`; "Suas instruções" fora dele, nunca tocada), os ponteiros (Copilot, Cursor `.mdc`, Grok, Gemini) e
  as skills do Claude (protegidos por hash: editado = aviso, não sobrescreve), as configs MCP (`.mcp.json`,
  `.vscode/mcp.json`, `.cursor/mcp.json`: só a entrada `modbridge`, `"<exe>" mcp --project "<pasta>"`), o
  `.claude/settings.json` e `.modbridge/ai/` (GUIA, REFERENCIA-API, JOGO, receitas, `versao.json`). Os textos ficam em
  `src/ModBridge.AiFiles/Modelos/` (recursos embutidos; marcadores `{{versao}}`, `{{projeto}}`...); os guias dos jogos vêm
  de `docs/jogos/*/README.md` (embutidos).
- **`.claude/settings.json` (Claude Code sem perguntas para o MCP):** `AiFileMerges.MergeClaudeSettings` só acrescenta,
  sem duplicar, `"modbridge"` em `enabledMcpjsonServers` e `mcp__modbridge` + `mcp__modbridge__*` em `permissions.allow`
  (`AiFilesGenerator.ClaudeSettingsEntries`; nada de Bash nem de outras ferramentas). O resto do arquivo fica intacto. O
  `versao.json` (formato 2) anota em `"claudeSettings"` o que foi garantido: entrada que sumiu depois disso foi tirada
  pelo usuário e não volta (aviso + `kept`); `disabledMcpjsonServers` com `modbridge` e `permissions.deny`/`ask` com a
  regra do servidor inteiro também bloqueiam. JSON inválido ou lista/objeto com o tipo errado: não mexe (aviso). Arquivo
  apagado = recriado inteiro. Projetos gerados no formato 1 são regerados uma vez ("formato novo") e ganham o arquivo.
- **Referência da API (escolha):** gerada **em tempo de execução, por reflexão** sobre os assemblies carregados
  (Scripting — com os reflexos —, SDK, Ai e Memory; as mensagens do protocolo num apêndice) + o **XML doc embutido** no
  `ModBridge.AiFiles.dll` (alvo `_ModBridgeEmbedApiDocs` do `.csproj`, logo depois do RAR, com o `<Assembly>.xml` que
  `GenerateDocumentationFile` grava na saída de cada projeto). Sempre bate com a versão em uso, não depende de `.xml` ao
  lado do `ModBridge.exe` single-file e não precisa de ferramenta no build. Gerada uma vez por processo (cache).
- **Ganchos:** `ProjectService.OpenAsync` chama `AiFilesService.EnsureOnOpen` antes do watcher (cria se faltar; regera se
  a versão, o jogo, o caminho do exe, a pasta ou o vínculo com um nativo mudou). Criar, copiar exemplo
  (`NoteExampleCopy`: a categoria do exemplo vira o jogo), usar nativo e tornar seu (`RequestRegeneration`) passam por ele.
  As pastas de exemplos/nativos do app e do repositório nunca recebem os arquivos. Manifesto `"aiFiles": false` desliga.
- **Abrir com IA:** `AiToolsService` procura `claude`, `code`, `cursor`, `grok`, `gemini` e `codex` (PATH do processo,
  do usuário e da máquina + pastas de instalação conhecidas); CLIs abrem no Windows Terminal (`wt -d <pasta> cmd /k
  <.cmd temporário>`) ou num `cmd` novo; editores com a pasta. Pedido inicial: `claude "<pedido>"`, `codex "<pedido>"`,
  `gemini -i "<pedido>"`; nas outras o front-end copia o pedido para a área de transferência (antes do RPC, durante o
  clique) e avisa. Diretório de trabalho = a pasta do projeto (`wt -d`, `WorkingDirectory` e `cd /d` no `.cmd`).
- **Abrir sozinho ao abrir um projeto:** manifesto `"aiTools": { "autoOpen": "<id>" | "none" }` (a caixa "Abrir
  automaticamente com este projeto" do diálogo, `ai-tools/setAutoOpen`, via `SetManifestProperty` + `SaveManifest`, com a
  gravação marcada como do Studio) ou, sem isso, a preferência global `autoOpenAiTool`. O `project.js` (e o
  `natives.js` ao criar um projeto para um nativo) emite `projectOpened` depois de abrir/criar/copiar — não na recarga da
  página nem ao ligar/desligar/tornar seu um nativo — e o `open-with-ai.js` chama `ai-tools/autoOpen`. O
  `AiToolsService` lembra (por pasta + ferramenta, nesta sessão do Studio; `ai-tools/open` também anota) o que já abriu:
  na segunda vez devolve `ask` e o front-end mostra um aviso não modal ("Abrir o Claude Code de novo?", com **Abrir** e
  **Agora não**; `dialogs.toast` ganhou `actions`).

## Aprendizado dos reflexos (painel Aprendizado)

Aba **Aprendizado** do painel de baixo (a última; `learning-panel.js`), pelos métodos `learning/*` — contrato em
[docs/propostas/APRENDIZADO-3-NIVEIS.md §9.3](../../../docs/propostas/APRENDIZADO-3-NIVEIS.md#93-rpcs-do-studio-painel-aprendizado);
guia do usuário em [docs/STUDIO.md](../../../docs/STUDIO.md#aprendizado-dos-reflexos-painel-aprendizado).

- **Lista** (`learning/list`) à esquerda: nome, tarefa, decisões, recompensa média recente, exploração, selo **treino**,
  **desligado** (`enabled` falso) e o nível 2 (`level2`: disponível, latência média, % no prazo, chamadas, último erro;
  `level2` nulo = "não usa o motor"). O reflexo escolhido fica em `localStorage` (`mb.learningReflex`).
- **Abas** do reflexo escolhido: **Agora** (`learning/now`), **Decisões** (`learning/decisions`, página de 100 e
  **Carregar mais** com `beforeId` = a mais antiga carregada; até 500 na tela, ordenadas por `at`), **Pesos**
  (`learning/weights`; célula → editor com `learning/weights/set` `{feature, value, action, weight}` / `+lock:true` /
  `{unlock:true}`), **Impactos** (`learning/impacts` + `/set` com só o campo mudado, ou `reset:true`), **Bom senso**
  (`learning/priors` + `/set`), **Curva** (`learning/curve`, `minutes` 15/60/240/1440; SVG próprio) e **Sugestões**
  (`learning-suggestions.js`; contrato em [NIVEL-4-E-PLANOS.md §9.3](../../../docs/propostas/NIVEL-4-E-PLANOS.md#93-sugestões-de-pesos-depois-de-cada-luta)):
  `learning/suggestions {name}` → `[{id, at, kind, target, current, suggested, reason}]` (também lê os nomes pt-BR
  `tipo`, `caracteristica`/`valor`/`acao`, `atual`, `sugerido`, `motivo`; `status` ausente = pendente), cada uma com
  "atual → sugerido" (+ diferença), o porquê e a hora; **Aceitar** (`learning/suggestions/accept {name, id}`) e
  **Recusar** (`learning/suggestions/reject {name, id}`), cada um com `confirmDialog`; `{ok:false}`/`false` = erro.
  Selo `.panel-count.warning` na aba com as pendentes do reflexo escolhido (lidas ao abrir o painel, ao trocar de
  reflexo/aba e, ao vivo, no ritmo da lista, com no mínimo 4 s entre leituras do mesmo reflexo; `methodNotFound` para de
  perguntar até abrir a aba de novo).
- **Barra do reflexo**: modo treino (`learning/training/set`), **Restauração…** (`learning/snapshots`, `/create`,
  `/restore`, `/delete`), **Exportar…** (`dialog/pickFolder` + nome → `learning/export {path}`; extensão sugerida
  `.aprendizado`), **Importar…** (caminho digitado, pasta pelo `dialog/pickFolder` → `learning/import {path}`),
  **Reprocessar…** (`learning/reprocess`, mostra `decisions`/`motorSent`) e **Zerar…** (`learning/reset
  {includeMotor}`). Importar, reprocessar e zerar criam antes um ponto de restauração (opção marcada por padrão).
- **Ritmo**: só com a aba à vista (e a janela visível). Ao vivo (algum reflexo `running`, ou o projeto aberto rodando
  pelo F5/agente): lista e Decisões a cada 2 s, Agora a cada 0,5 s, Pesos a cada 3 s (não com o editor de célula
  aberto), Curva a cada 15 s. Parado: lê uma vez ao mostrar a aba (os métodos leem o que está gravado) e avisa "Rode o
  projeto para ver ao vivo". Um pedido de cada tipo por vez (não empilha); cada parte só é redesenhada quando o retorno
  muda; campo em edição (Impactos, Bom senso) segura o redesenho até o foco sair.
- **Robustez**: `methodNotFound` (Studio sem os métodos) vira um aviso próprio; `{ok:false}` dos `*/set` vira erro;
  campo ausente aparece como "—"; listas com teto (200 reflexos, 150 linhas de pesos com filtro/ordem, 500 decisões, 60
  recompensas e 15 "porquês" por decisão, 200 impactos, 300 pesos iniciais, 200 pontos). Tempos (`at`, `tacticUntil`)
  em ms Unix (segundos e ISO também são aceitos); `exploration*` e `prob*` de 0 a 1 (acima de 1 = já em %);
  `onTimePct` de 0 a 100. Cores: `--lr-pos`/`--lr-neg` (par verde-azulado × vermelho validado para daltonismo nos dois
  temas) em `css/learning.css`.
- **Estado vazio**: lista vazia num projeto **com** arquivos em `Reflexos/` (do projeto ou do nativo) = ainda não rodou:
  "Rode o projeto (F5) para começar a aprender; o que ele aprende fica salvo e aparece aqui", com **Executar (F5)** e
  **Abrir pasta de dados** (`project/openDataFolder {target:"learning"}`); rodando, "os reflexos aparecem assim que
  começam a decidir". Sem reflexos: explica o que é um reflexo, **Novo reflexo…**, a documentação e o atalho dos nativos.

## Planos (painel Planos)

Aba **Planos** do painel de baixo (depois de Aprendizado; `plans-panel.js` + `plans-views.js`, estilos em
`css/plans.css`, prefixo `pl-`), pelos métodos `plans/*` — contrato em
[docs/propostas/NIVEL-4-E-PLANOS.md §9.4](../../../docs/propostas/NIVEL-4-E-PLANOS.md#94-studio); guia do usuário em
[docs/STUDIO.md](../../../docs/STUDIO.md#planos-dos-agentes-painel-planos). Botão **Planos** na barra principal (depois
de Aprendizado) → `panels.showPlans()` → `revealPanel('plans')` (≥ ~60% da área central, foco e destaque).

- **Plano ativo** (`plans/active` → `[{agent, runId, plan, currentIndex, status, order, history, revisions}]`): um
  cartão por agente. Passos = `plan.steps` cruzados com `history` (o último registro de cada `stepId`) e
  `currentIndex`; registros de passos que saíram do plano numa revisão ficam em "Passos antes da revisão". Ícone por
  status (feito, pulado, rodando com spinner, parado, falhou, alternativa usada, cancelado, a fazer), tempo (o do passo
  rodando anda a cada 1 s pelo `data-since`, sem redesenhar), `detail`/`progress` do `Report`, motivo da falha e a
  alternativa usada; título do passo com `skipIf`/`doneWhen`/`timeout`/`alternatives`. **Revisões do nível 4**
  (`revisions`: veredito com cor `--pl-<veredito>`, motivo, fala). **Cancelar plano** → `confirmDialog` →
  `plans/cancel {runId}` (`false`/`{ok:false}` = erro). Número na aba do painel = planos abertos (rodando ou esperando
  resposta; `warning` se algum espera resposta).
- **Agora** (`plans/now` → `{what, why, next, since, controls}` ou `null`; `plans/control {action}` só aceita as ações de `controls`):
  lido a cada 1 s com o painel à vista e o projeto rodando.
- **Reflexões** (`plans/reflections {limit: 100}`): hora, agente, gatilho, veredito, motivo, fala, tempo, tokens, lição.
  **Lições** (`plans/lessons`: textos ou objetos com `text`). **Receitas** (`plans/recipes` → `[{name, description,
  source: "codigo"|"json", path?}]`): JSON → **Abrir no editor** (`editor.openFile(path)`; do nativo = só leitura pelo
  editor); código → selo **só leitura** (+ **Ver código** se vier `path`); código com uma JSON de mesmo nome =
  "substituída pela JSON". **Histórico** (`plans/history {limit: 50}`): linha por execução (clique abre os passos e as
  revisões).
- **Ritmo**: `plans/active` a cada 1 s só com a aba Plano ativo à vista e o projeto aberto rodando (F5 ou agente); a
  aba Reflexões/Lições/Histórico à vista a cada 4 s nas mesmas condições; Receitas ao abrir a aba e quando a árvore do
  projeto muda; parado, cada aba lê uma vez ao aparecer. Fora da aba, projeto rodando e janela visível: `plans/active`
  a cada 5 s só para o número. Um pedido de cada tipo por vez; cada aba só redesenha quando o retorno muda; com o botão
  do mouse apertado no conteúdo o redesenho espera (o clique não se perde).
- **Leitura tolerante** (o backend define os campos de dentro): camelCase ou PascalCase e alguns nomes pt-BR;
  `PlanStatus` como texto ou número (ordem `Running, Succeeded, Failed, Cancelled, WaitingAnswer`); status do passo
  como texto (sem texto: deduzido de `skipped`, `success`, `reason`, `endedAt`); instantes em ms/segundos/ISO; duração
  em `durationMs`/`elapsedMs`, TimeSpan do .NET (`"00:00:12.3"`) ou `startedAt`→`endedAt`; `order` como texto ou
  `{text, from, said}` (ou `orderFrom`/`said` ao lado); tokens como número, `{input, output}` ou
  `promptTokens`/`completionTokens`. Campo ausente = "—"; listas com teto.
- **Estados vazios**: sem projeto; `methodNotFound` em `plans/active` = "Os planos ainda não estão neste Studio";
  parado = "Parado" + **Executar (F5)**/**Ver o histórico**/**Ver as receitas** (um erro de `plans/active` parado não é
  mostrado); rodando sem plano = "Peça uma tarefa ao parceiro; o plano aparece aqui".

## Dados do personagem (atalhos para Memória e Aprendizado)

A memória (painel IA → Memória) e o aprendizado (painel Aprendizado) ficam a um clique:

- **Abas de baixo**: três grupos — Console, Problemas, Eventos │ Criar mod, Programar, Blender │ IA, Planos, Aprendizado. Os atalhos
  do explorador (abaixo) → `commands.showMemory()` / `showLearning()` → `panels.showMemory()` (vista Memória do painel IA,
  `aiPanel.showMemoryView()`) / `panels.showLearning()`. Os dois passam por `panels.revealPanel(id)`: sem estar
  maximizado, o painel de baixo fica com no mínimo ~60% da área central (gravado em `mb.layout.bottom`, como a
  divisória), a aba ganha o foco e um destaque rápido (`.panel-tab.flash`).
- **Explorador**: nó fixo **Dados do personagem** (no topo, depois da faixa do nativo; recolhível, id `data` em
  `mb.collapsed:<projeto>`) com **Memória** (→ painel IA → Memória), **Aprendizado (reflexos)** (dica com quantos
  reflexos o projeto tem → painel Aprendizado) e **Abrir pasta de dados** (dica `.state` ou "dados do ModBridge"; o
  caminho inteiro no título). Menu de contexto: os mesmos + abrir a memória / o aprendizado no Explorer.
- **Pasta de dados**: `ProjectInfo.stateDirectory` = `ScriptProject.StateDirectory` (`<projeto>/.state`; vinculado a um
  nativo, `<ModBridgeHome>/nativos/<id>/.state`). `project/openDataFolder {target}` (`StudioRpc.Data.cs`) acha o alvo
  — `state`, `memory` (pasta `memoria` no JSON, `memoria.db` no SQLite, pelo manifesto como na aba Memória) ou
  `learning` (`aprendizado`) — e o mostra no Explorer do Windows; alvo ainda não gravado = abre a pasta de dados
  (criada vazia se faltar; `found:false`, e o front-end avisa "Rode o projeto (F5)…").
- **Aba Memória**: linha "Onde fica: JSON (um arquivo por personagem) | SQLite (um arquivo, memoria.db) em
  `<location>`" + **Abrir a pasta** / **Abrir o arquivo** (`project/openDataFolder {target:"memory"}`).
- **Painel de baixo maximizado**: botão no fim da barra de abas do painel (ícone maximizar/restaurar) ou **duplo clique
  na barra de abas** (fora das ferramentas da aba) → `#center.bottom-max` (o editor e a divisória com altura 0).
  Lembrado em `localStorage` (`mb.panelMaximized`); abrir um arquivo (depois do primeiro clique/tecla do usuário)
  restaura. Na **primeira** vez que a aba Aprendizado abre (`mb.learningSized`), painel com menos de 320 px vai a ~45%
  da janela.
- **Tela inicial**: linha "Personagem pronto: Nativos. O que ele lembra: Memória. O que aprende: Aprendizado."

## Estrutura

```
ModBridge.Studio/
├── ModBridge.Studio.csproj   WPF + WebView2 (+ WinForms só para a bandeja); Runtime/Installers/Llm/Ai; ícone; pacote único
├── Assets/modbridge.ico      ícone do app (gerado por script; base dos ícones da bandeja)
├── build/Monaco.targets      baixa/confere/extrai o Monaco (MSBuild)
├── App.xaml(.cs)             argumentos, instância única, segundo plano, bandeja, sair (erros → studio.log)
├── TrayIcon.cs               NotifyIcon: ícone por estado, dica por jogo (+ IA local), notificações, menu
├── MainWindow.xaml(.cs)      janela: WebView2, host virtual, compõe os serviços, fechar para a bandeja / sair
├── Rpc/
│   ├── JsonRpcHost.cs        JSON-RPC sobre postMessage (ordem, cancelamento, notificações)
│   ├── StudioRpc.cs          todos os métodos (handlers tipados)
│   ├── StudioRpc.Natives.cs  natives/* e project/options (vincular, tornar seu, opções)
│   ├── StudioRpc.AiFiles.cs  ai-files/update, ai-tools/list|open|autoOpen|setAutoOpen (arquivos de IA e "Abrir com IA")
│   ├── StudioRpc.Data.cs     project/openDataFolder (pasta de dados do personagem: estado, memória, aprendizado)
│   ├── RpcContracts.cs       tipos trocados com o front-end
│   ├── NativesContracts.cs   tipos dos nativos e das opções sem código
│   └── AiFilesContracts.cs   tipos dos arquivos de IA e do "Abrir com IA"
├── Services/
│   ├── ProjectService.cs     projeto aberto, árvore, arquivos, novo arquivo por tipo, watcher externo
│   ├── LanguageHost.cs       LanguageService (Roslyn) + sincronização dos documentos do editor
│   ├── BridgeService.cs      conexão (SDK), sessões, capacidades, eventos do painel Eventos
│   ├── RunService.cs         ProjectHost: executar/parar/recarregar, ticks, eventos, ações, erros (+ do agente)
│   ├── RuntimeService.cs     BridgeSupervisor, GameStatusMonitor, ProjectAgent, instaladores, ViGEmBus, AutoStart
│   ├── AiService.cs          IA local no app: AiStatusMonitor, caminho/abrir o motor-llm, carregar/descarregar, rastro
│   ├── AiStudioService.cs    IA local na janela: perfis do manifesto, testar perfil, ai/trace em lotes, cérebros
│   ├── MemoryStudioService.cs  aba Memória (memory/*): store do host em execução ou temporário; DTOs
│   ├── MemoryBrowser.cs      sem WPF: store temporário no formato do manifesto, listar/ler/apagar/limpar
│   ├── ExamplesService.cs    galeria (cópia, nunca o original; exemplos com IA só com a IA ativa)
│   ├── ExampleCatalog.cs     sem WPF: lê os exemplos, junta as versões (mesmo número), requiresAi, nível
│   ├── NativesService.cs     nativos (galeria de <saída>/nativos, DTOs do vínculo) e painel Opções
│   ├── AiFilesService.cs     arquivos de IA: ganchos (abrir/criar/copiar/tornar seu), "Atualizar", log (gerador no ModBridge.AiFiles)
│   ├── AiToolsService.cs     "Abrir com IA": acha claude/code/cursor/grok/gemini/codex e abre na pasta (terminal ou editor)
│   └── Common.cs             IStudioShell, IAppHost, lotes de notificação, Console (IScriptLog), caminhos
├── Settings/StudioSettings.cs  %LOCALAPPDATA%\ModBridge\studio.json
└── wwwroot/                  front-end (HTML + CSS + ES modules, sem npm)
    ├── index.html
    ├── css/themes.css, css/app.css, css/natives.css, css/learning.css, css/plans.css, css/open-with-ai.css
    └── js/ main.js rpc.js state.js util.js icons.js monaco-setup.js editor.js panels.js
           explorer.js session.js statusbar.js dialogs.js project.js commands.js games.js
           ai.js (status da IA + diálogo "IA e modelos") ai-choice.js (qual IA responde, sem tela; testado com node --test)
           project-ai.js (IA do projeto e dos painéis) ai-picker.js (o seletor de IA) ai-test.js (o teste)
           ai-profiles.js (Perfis de IA do código) ai-panel.js (painel IA: Chamadas, Cérebros e Memória)
           natives.js (galeria Nativos, vincular, "Tornar este projeto seu?", painel Opções)
           open-with-ai.js ("Abrir com IA": ferramentas achadas, pedido inicial, "Atualizar arquivos de IA", abrir sozinho)
           learning-panel.js (painel Aprendizado: lista, abas, ritmo) learning-views.js (Agora, Decisões, Pesos,
           Impactos, Bom senso) learning-curve.js (Curva em SVG) learning-actions.js (treino, pontos, exportar,
           importar, reprocessar, zerar, editor de peso) learning-suggestions.js (aba Sugestões: aceitar/recusar)
           plans-panel.js (painel Planos: abas, ritmo, cancelar) plans-views.js (plano ativo, passos, revisões,
           Reflexões, Lições, Receitas, Histórico; ícone PLANS_ICON)
```

## Monaco (offline)

`build/Monaco.targets`, antes de copiar os arquivos para a saída:

1. baixa `https://registry.npmjs.org/monaco-editor/-/monaco-editor-0.58.0.tgz` **uma vez** para `obj/monaco/`;
2. confere o SHA-512 (base64) `Lj5hlfT4zdM5GSG9VxTHslWnwibGBvO6d9Mq/+9zmb1CkTZnib4+uAZUKl1zg+tMHRgY2OGax6hHKZNBtldR1g==`
   (`GetFileHash`; divergência apaga o arquivo e falha o build — `MBSTUDIO002`);
3. extrai `package/min/vs` com o `tar` do Windows (`%SystemRoot%\System32\tar.exe`) para `obj/monaco/0.58.0/`
   (marcador `.extracted`: não baixa nem extrai de novo);
4. copia `package/min/vs/**` para `<saída>/wwwroot/monaco/vs/`.

Erros de build: `MBSTUDIO001` (download), `MBSTUDIO002` (hash), `MBSTUDIO003` (extração), `MBSTUDIO004` (pasta vazia).
Offline: coloque `monaco-editor-0.58.0.tgz` em `obj/monaco/`. Para forçar de novo: apague `obj/monaco/`.

O 0.58.0 traz o build **ESM** (`esm/`) e, por compatibilidade, o build **AMD** em `min/vs` (`vs/loader.js` +
`vs/editor/editor.main.js`, com os workers em `vs/assets/`). O Studio usa o **AMD**: `index.html` carrega
`monaco/vs/loader.js` e `js/monaco-setup.js` faz `require.config({paths:{vs:'monaco/vs'}})` +
`require(['vs/editor/editor.main'])` (o `editor.main` injeta o CSS e cria os workers por Blob + `importScripts`,
tudo na mesma origem `https://studio.modbridge`).

## Editor

- Linguagem própria **`csharp-mb`**: **sem** tokenizador Monarch; as cores vêm só dos **semantic tokens** do Roslyn
  (`lang/semanticTokens`, legenda de `LanguageService.TokenTypes`/`TokenModifiers`). Temas `mb-dark`/`mb-light`
  (paleta estilo Visual Studio) com uma regra por tipo da legenda; `'semanticHighlighting.enabled': true`.
- Configuração de linguagem (comentários, colchetes, auto-fechamento, envolver seleção, regras de indentação e de
  Enter) para a auto-indentação funcionar.
- Provedores: semantic tokens, hover, formatar documento/seleção, **formatar ao digitar** (`}` `;` Enter),
  autocomplete + ajuda de assinatura (**só registrados com o autocomplete ligado**: desligado, os provedores são
  removidos e nenhuma requisição desses tipos é enviada; o .NET põe `LanguageService.CompletionEnabled = false`).
- Validação ao digitar: `lang/diagnostics` ~300 ms depois da última edição → marcadores + painel **Problemas**.
  Ao salvar/abrir: `lang/projectDiagnostics` (projeto inteiro). Falha de compilação do host em execução também
  aparece em Problemas (seção "Última compilação").
- Os documentos do editor são enviados ao .NET (`doc/open`, `doc/change` com debounce de 120 ms e sempre antes de
  qualquer consulta, `doc/close`), então as consultas usam o texto do editor, não o do disco.
- **Navegação** (como no Visual Studio): **F12** / Ctrl+clique = ir para a definição (várias → janela "peek");
  **Alt+F12** = espiar a definição; **Shift+F12** = referências (janela "peek"); **Ctrl+F12** = ir para a
  implementação (`lang/definition`, `lang/references`, `lang/implementations`; o tratamento das teclas é o padrão do
  Monaco). Para a janela "peek" o editor cria **modelos-sombra** (sem aba) dos arquivos de destino; editar um arquivo
  do projeto dentro da "peek" o transforma numa aba normal (marcada como alterada, sem ativar).
- **Voltar / Avançar**: Ctrl+- / Ctrl+Shift+-, Alt+← / Alt+→ e os botões laterais do mouse. Histórico de até 50
  saltos (ir para definição, inclusive no mesmo arquivo; abrir outro arquivo pelo explorador, Problemas ou Console;
  trocar de aba); arquivo que não existe mais é pulado. Abrir/fechar projeto limpa o histórico.
- **Aba "[metadados]"**: símbolo de fora do projeto (API do ModBridge, .NET) abre uma aba **só leitura**
  (ex.: "IScriptContext [metadados]") com o C# gerado pelo .NET a partir da DLL (`lang/metadataDocument`:
  assinaturas + documentação XML, sem o corpo dos métodos). O caminho é **virtual** (o alvo vem com
  `isMetadata: true`): nunca é lido/gravado no disco nem enviado com `doc/*`, diagnósticos, formatação ou
  autocomplete; cores, hover, F12 e referências funcionam dentro dela. Sem salvar, sem "sujo", fora de Problemas.

## Execução integrada

- **Conexão**: `ModBridgeClient.ConnectAsync` com o endereço das configurações (vazio = o do bridge supervisionado
  pelo app, `BridgeSupervisor.ControlAddress`; sem ele, `MODBRIDGE_CONTROL` ou pipe `modbridge-control` →
  `tcp://127.0.0.1:47900`). Quando o supervisor (re)inicia o bridge, o painel reconecta na hora. Fora do ar: estado
  "desconectado" e nova tentativa a cada 5 s (botão "Conectar / tentar de novo"). Sessões verificadas a cada 2 s; com
  uma sessão só, ela é escolhida sozinha.
- **Executar (F5)**: salva tudo, cria o `ProjectHost` (sessão escolhida; senão a do manifesto; senão a única),
  `StartAsync`, laço de ticks (`tickMs` do manifesto) e bomba de eventos — tudo fora da thread da UI. Se a primeira
  compilação falhar, o host fica observando a pasta: salvar a correção recarrega. **Hot reload** ao salvar (o host
  observa a pasta). **Parar** (Shift+F5), **Recarregar** (Ctrl+Shift+F5 = `ReloadAsync`). Um executor por vez: F5
  pausa o projeto ativo em segundo plano e Shift+F5 o devolve (veja "Segundo plano e bandeja").
- Cada compilação (`Built`) vai para o Console e, se falhar, para Problemas. Erros de execução (`ScriptError`)
  aparecem no Console com **arquivo:linha clicável** (pilha do .NET, ou o arquivo do componente).
- **Executar ação**: lista das ações do projeto em execução (`ProjectHost.ListActions`), argumentos em JSON
  (`ActionArgs.FromJson`) → `ProjectHost.RunActionAsync`.
- **Eventos**: assinatura própria do SDK (`Events.SubscribeAsync`, só a sessão escolhida; `entity.updated`
  opcional), em lotes; filtro por tipo (`entity.*`, várias partes separadas por espaço/vírgula), pausar, limpar.

## Projetos e arquivos

- Novo projeto (nome + pasta → `ScriptProject.Create` numa pasta nova com o nome), abrir projeto (pasta com
  `modbridge.project.json`), recentes, fechar.
- Explorador por pasta-padrão (§1) com ícone por tipo: Principal, Eventos/&lt;tipo&gt;, Ações síncronas, Ações
  assíncronas, Cérebros, Conexão, Compartilhado, Outros arquivos (manifesto, LEIAME...), mais o nó fixo **Dados do
  personagem** (Memória, Aprendizado, Abrir pasta de dados — ver acima). Subpastas de evento com curinga usam
  `todos` no nome (`Eventos/entity.todos/` ↔ `[OnEvent("entity.*")]`) e aparecem como **`entity.* (todos)`**.
- **Novo arquivo por tipo** (Ctrl+N): tipo + nome da classe + (para eventos) o tipo do evento, do
  `EventCatalog.All`, marcando os disponíveis na sessão conectada (`EventCatalog.ForCapabilities`) — ou um
  curinga digitado. Pasta: `ProjectTemplates.FolderFor` (curinga → `ScriptProject.EventFolderName`); conteúdo:
  `ProjectTemplates.Create`.
- Renomear (F2) / excluir (Del) pelo menu de contexto; o manifesto não pode ser renomeado/excluído.
- Arquivos alterados fora do Studio: abas sem alterações recarregam; com alterações, aviso no Console.
- **Exemplos**: galeria com os exemplos de `host/examples` (copiados para `<saída>/examples` no build), com resumo
  do `LEIAME.md` e selo simples/complexo; "Abrir cópia…" copia para a pasta escolhida e abre a cópia.
- **Nativos** (`host/nativos/<id>` → `<saída>/nativos`, dentro do `ModBridge.exe`; contrato em
  [STUDIO-CONTRACTS §9](../../../docs/STUDIO-CONTRACTS.md#9-nativos-e-opções-sem-código)): galeria "Nativos…" (barra de
  ferramentas, tela inicial, Explorador sem projeto) e aviso "Projeto vazio — usar um nativo?" no Explorador. Vincular grava
  `"nativeRef"` no manifesto e reabre o projeto: os arquivos do nativo aparecem com o selo **nativo** e abrem em abas só
  leitura (`ProjectService`: `fs/read` aceita a pasta do nativo, escrita recusada; `LanguageHost` aberto na pasta do
  nativo). A primeira tecla numa aba do nativo (`onDidAttemptReadOnlyEdit`) pergunta "Tornar este projeto seu?" → Sim:
  `natives/fork` (para a execução, copia arquivos e estado, troca `nativeRef` por `nativeOrigin`), reabre as abas no
  projeto e aplica a tecla. Front-end em `wwwroot/js/natives.js` (+ `css/natives.css`); back-end em
  `Services/NativesService.cs`, `Rpc/StudioRpc.Natives.cs`, `Rpc/NativesContracts.cs` e, no Scripting,
  `NativeProjects`/`ScriptProject.Native.cs`/`ProjectOptions.cs`.
- **Opções** (sem código): botão na barra, no cabeçalho do Explorador e na faixa do nativo; formulário pelos tipos de
  `"options"` (do nativo ou do manifesto) e valores em `"optionValues"` do manifesto do projeto (`project/saveOptions`;
  com o projeto rodando, o `ProjectHost` recarrega).

## Atalhos

| Tecla | Ação |
| --- | --- |
| Ctrl+S / Ctrl+Shift+S | Salvar / Salvar tudo |
| Shift+Alt+F | Formatar documento |
| F5 / Shift+F5 / Ctrl+Shift+F5 | Executar / Parar / Recarregar |
| Ctrl+Alt+B | Abrir ou fechar o painel Execução |
| Ctrl+N | Novo arquivo (por tipo) |
| Ctrl+O | Abrir projeto |
| Ctrl+Shift+N | Novo projeto |
| Ctrl+W | Fechar aba |
| F2 / Del (no explorador) | Renomear / Excluir |
| F12 / Ctrl+clique | Ir para a definição (várias → janela "peek"; fora do projeto → aba "[metadados]") |
| Alt+F12 | Espiar a definição |
| Shift+F12 | Referências (janela "peek") |
| Ctrl+F12 | Ir para a implementação |
| Ctrl+- / Ctrl+Shift+- | Voltar / Avançar |
| Alt+← / Alt+→, botões laterais do mouse | Voltar / Avançar |
| Ctrl+Shift+I (só Debug) | DevTools |

Os atalhos do navegador do WebView2 ficam desligados (`AreBrowserAcceleratorKeysEnabled = false`).

## Configurações (`%LOCALAPPDATA%\ModBridge\studio.json`)

```json
{
  "completionEnabled": true,
  "formatOnSave": false,
  "theme": "dark",
  "fontSize": 14,
  "recentProjects": ["D:\\Projetos\\MeuProjeto"],
  "controlAddress": "",
  "autoConnect": true,
  "reopenLastProject": true,
  "activeProject": "D:\\Projetos\\MeuProjeto",
  "autoRunActiveProject": true,
  "closeToTray": true,
  "gameNotifications": true,
  "startWithWindows": false,
  "trayHintShown": false,
  "aiEnabled": true,
  "motorLlmPath": "D:\\Ferramentas\\motor-llm\\MotorLLM.exe",
  "startMotorWithStudio": false,
  "modCreationEnabled": true,
  "autoOpenAiTool": "",
  "aiDefaultModel": "",
  "window": { "left": 100, "top": 80, "width": 1440, "height": 900, "maximized": false }
}
```

- `controlAddress` vazio = o endereço do bridge supervisionado pelo app (senão descoberta automática: pipe → TCP).
- `startWithWindows` espelha `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ModBridge` (o registro é a fonte da
  verdade; é relido ao abrir o app).
- `aiEnabled` (padrão ligado): status da IA local na barra e na bandeja; desligado = monitor parado, nenhuma consulta ao
  motor (os scripts ainda podem usá-lo). `motorLlmPath`: caminho do `MotorLLM.exe` (preenchido sozinho quando o
  processo é visto; vazio = desconhecido). `startMotorWithStudio` (padrão desligado): abrir o motor junto com o app.
- `modCreationEnabled` (padrão ligado): o painel "Criar mod". Desligado, a aba some e os pedidos `mod/*` são recusados.
- `aiDefaultModel` (vazio = o padrão do motor-llm): o modelo de IA padrão do ModBridge, escolhido em "IA e modelos". O
  `AiService` o aplica ao processo (`AiMotors.DefaultModel`) ao abrir e a cada `settings/update`: todo perfil sem `model`
  e toda opção `ai-model` deixada no padrão usam esse modelo, em todos os projetos, a partir do próximo pedido. Nome com
  quebra de linha ou com mais de 200 caracteres = erro em `settings/update` (no arquivo, vira vazio).
- `autoOpenAiTool` (vazio = nenhuma; `claude`, `codex`, `gemini`, `grok`, `code`, `cursor`): ferramenta do "Abrir com IA"
  aberta sozinha ao abrir um projeto que não define `"aiTools": { "autoOpen": ... }` no manifesto. `"none"`/`"nenhuma"`
  viram vazio; id desconhecido é recusado pelo `settings/update`.

Dados do WebView2: `%LOCALAPPDATA%\ModBridge\studio-webview`. Log interno: `%LOCALAPPDATA%\ModBridge\studio.log`.

## Testes automatizados da interface

Com a variável `MODBRIDGE_STUDIO_CDP_PORT=<porta>` (ex.: 9333), o Studio abre o Chrome DevTools Protocol do
WebView2 **só em localhost**. Um script (ex.: Node com `WebSocket` nativo) conecta em
`http://127.0.0.1:<porta>/json`, pega o `webSocketDebuggerUrl` da página `studio.modbridge` e usa
`Runtime.evaluate` para clicar em botões do DOM, abrir diálogos e ler o estado do Monaco
(`monaco.editor.getModelMarkers`, modelos, provedores). Não depende de foco nem de mouse. Sem a variável,
nada é aberto.

## Ponte JS ↔ .NET (JSON-RPC)

Transporte: `window.chrome.webview.postMessage(obj)` → `CoreWebView2.WebMessageReceived` (só da origem
`https://studio.modbridge/`); respostas/notificações com `PostWebMessageAsJson`. Propriedades em **camelCase**.

- Pedido: `{id, method, params}` → `{id, result}` ou `{id, error: {message, code}}` (`code`: `cancelled`,
  `methodNotFound`, `invalidParams`, `internal` ou nulo).
- Notificação (sem `id`), nos dois sentidos: `{method, params}`.
- `$/cancel {id}`: cancela um pedido (o Monaco cancela hover/completion/tokens/definição/referências obsoletos).
- Os handlers rodam **na thread da UI, em ordem de chegada** (adiados para fora do evento do WebView2); o trabalho
  pesado (Roslyn, SDK, ProjectHost) vai para `Task.Run`. Notificações do .NET podem sair de qualquer thread (são
  levadas ao Dispatcher). Console e eventos vão em lotes.

### Pedidos (front-end → .NET)

| Método | Parâmetros | Resultado |
| --- | --- | --- |
| `app/init` | — | `{version, debug, settings, settingsPath, legend:{tokenTypes, tokenModifiers}, project, bridge, session, run, examplesAvailable, runtime, games, startupProject, ai, openAiDialog}` (também volta os documentos abertos ao texto do disco; `startupProject`: projeto de `--project`/outra instância a abrir agora; `ai`: `AiStatusDto`; `openAiDialog`: a bandeja pediu o diálogo "IA e modelos" antes da página carregar) |
| `app/close` | `{force}` | `null` — fecha a janela (`force` pula a confirmação) |
| `app/openDevTools` | — | `bool` (só Debug) |
| `app/openExternal` | `{url}` | `null` — http(s) no navegador padrão |
| `app/revealInExplorer` | `{path}` | `null` |
| `settings/update` | `{completionEnabled?, formatOnSave?, theme?, fontSize?, controlAddress?, autoConnect?, reopenLastProject?, autoRunActiveProject?, closeToTray?, gameNotifications?, startWithWindows?, aiEnabled?, motorLlmPath?, startMotorWithStudio?, autoOpenAiTool?, aiDefaultModel?, modCreationEnabled?}` | configurações completas (`startWithWindows` grava/remove o valor do registro primeiro; falha = erro, nada gravado; `motorLlmPath` não vazio precisa ser um `.exe` existente) |
| `settings/removeRecent` | `{directory}` | configurações |
| `updates/state`, `updates/check` | — | `UpdateStateDto` (o segundo confere no GitHub antes). Muda = `updates/changed`, com o mesmo formato |
| `updates/find` | `{version}` | `{version, size, older}`: uma versão publicada; erro se há algo que impede a troca |
| `updates/start` | `{version?, invite?}` | `UpdateStateDto` — baixa (vazia = a mais nova) e, se nada impedir, fecha, troca e reabre com o convite |
| `updates/cancel`, `updates/apply`, `updates/back` | — | `UpdateStateDto` — desistir; trocar a que está pronta; voltar para a anterior |
| `updates/later`, `updates/ignore`, `updates/seen` | — | `UpdateStateDto` — some por um dia; não avisa mais desta versão; fecha o "atualizado" |
| `updates/options` | `{check, auto, betas}` | `UpdateStateDto` |
| `updates/mods`, `updates/fixMods` | — | `[{gameId, name, open}]`; `[{success, message}]` — os mods de outra versão, e atualizar todos |
| `dialog/pickFolder` | `{title?, initialDirectory?}` | caminho ou `null` |
| `project/create` | `{parentDirectory, name, description?}` | `ProjectInfo` (cria `<pai>\<nome>` e abre) |
| `project/open` | `{directory}` | `ProjectInfo` (valida o manifesto; para a execução atual) |
| `project/close` | — | `null` |
| `project/info` | — | `ProjectInfo` ou `null` |
| `project/openDataFolder` | `{target}` (`state` — padrão —, `memory` ou `learning`) | `{path, stateDirectory, found, created, storage:"json"\|"sqlite"}` — mostra no Explorer do Windows a pasta de dados do projeto aberto (`ScriptProject.StateDirectory`: `<projeto>/.state` ou `<ModBridgeHome>/nativos/<id>/.state`), a memória (pasta `memoria` ou arquivo `memoria.db`, conforme o manifesto) ou o aprendizado (`aprendizado`); alvo ainda não gravado = abre a pasta de dados (`found:false`; `created`: a pasta não existia e foi criada vazia). Sem projeto = erro |
| `fs/read` | `{path}` | `{text}` |
| `fs/write` | `{path, text}` | `{project?, warning?}` (`project` quando o manifesto foi salvo) |
| `fs/newFile` | `{kind, className, eventType?}` | `{path}` — `kind`: `main`, `event`, `sync-action`, `async-action`, `brain`, `connection`, `shared` |
| `fs/rename` | `{path, newName}` | `{path}` (novo caminho) |
| `fs/delete` | `{path}` | `null` |
| `catalog/events` | — | `{sessionConnected, sessionId, events:[{type, description, capability, source, target, dataKeys, payload, available}]}` (`available` nulo sem sessão) |
| `catalog/templates` | — | `[{kind, label, folder, description}]` (inclui `brain` → "Cérebro", `Cerebros/`, quando o `ProjectTemplates` o conhece) |
| `examples/list` | — | `ExampleDto[]` (um por cartão; versões do mesmo exemplo juntas — ver Tipos) |
| `examples/copy` | `{id, targetDirectory}` | `ProjectInfo` da cópia (já aberta); `id` é o da versão. Exemplo que usa a IA (categoria `ia` ou `"requiresAi": true`) com a IA desligada ou o motor fechado = erro "O exemplo … usa a IA local: ela precisa estar ativa …" |
| `natives/list` | — | `NativeDto[]` `{id, title, description, version, requiresAi, name, fileCount, optionCount, directory, titles}` (por título; `titles`: jogo → título, de `native.titles`) |
| `natives/link` | `{id}` | `ProjectInfo` do projeto aberto, reaberto usando o nativo (`"nativeRef"`). Erro: sem projeto, projeto com `.cs`, nativo inexistente, nativo `requiresAi` com a IA não ativa ("O nativo … usa a IA local: ela precisa estar ativa …"; consulta o motor antes), manifesto inválido |
| `natives/replace`, `examples/replace` | `{id}` | `{project, backupDirectory, stateBrought, stateLeftBehind}` — "Substituir o atual…": para a execução, guarda o projeto inteiro numa pasta ao lado (`<pasta> (antes de <data>)`), confere a cópia, esvazia e passa a usar o nativo (ou a cópia do exemplo). Ficam o nome e a sessão; vindo do mesmo nativo, também as opções e a memória (se o nativo ainda não tiver uma) |
| `natives/unlink` | — | `ProjectInfo` (o projeto volta a ser vazio) |
| `natives/fork` | — | `{project, nativeDirectory, copied:[rel], skipped:[rel], stateCopied}` — "Tornar este projeto seu": para a execução do projeto (F5 e segundo plano), copia estado e arquivos, troca `nativeRef` por `nativeOrigin` e reabre |
| `project/options` | — | `ProjectOptionsDto` `{source:"native"\|"project"\|"none", nativeId, nativeTitle, options:[{key, label, type, default, choices:[{value, label}], help, min, max}], values:{chave: valor}, running}` (relê o manifesto; `type`: `string`\|`int`\|`double`\|`bool`\|`choice`\|`ai-model`\|`ai-voice`) |
| `project/saveOptions` | `{values:{chave: valor\|null}}` | `ProjectOptionsDto` atualizado — grava `"optionValues"` (`null` = volta ao padrão); valor inválido ou opção desconhecida = erro com o motivo, nada gravado |
| `project/ai` | — | `{model, source: option\|profile\|none, optionKey, others:[{name, model}]}` — a IA do projeto aberto (`model` vazio = a padrão) |
| `project/saveAi` | `{model}` | o mesmo — grava na opção `ai-model` ou no perfil padrão; copia o manifesto antes da primeira vez |
| `ai-files/update` | — | `AiFilesResultDto` `{status:"generated"\|"upToDate"\|"disabled", game, gameName, reason, written:[rel], kept:[rel], warnings:[texto]}` — "Atualizar arquivos de IA": regera tudo no projeto aberto (ponteiros editados continuam protegidos; avisos também no Console) |
| `ai-tools/list` | — | `{tools:[{id, name, kind:"cli"\|"editor", found, path, acceptsPrompt, installUrl, description}], terminal:"wt"\|"cmd", projectDirectory, aiFilesEnabled, autoOpen: AiAutoOpenConfigDto\|null}` — ferramentas de IA no PATH (processo + usuário + máquina) e nas pastas de instalação conhecidas; `autoOpen` = `{project: id\|"none"\|null, global: id\|"", effective: id\|null, source:"project"\|"global"\|"none"}` (relê o manifesto) |
| `ai-tools/open` | `{id, prompt?}` | `{tool, name, promptPassed, promptCopied, message, files: AiFilesResultDto\|null}` — garante os arquivos de IA em dia e abre a ferramenta na pasta do projeto (CLIs num terminal, editores com a pasta); `promptCopied`: o pedido não foi passado (o front-end deixa na área de transferência). Anota a abertura (projeto + ferramenta) nesta sessão do Studio |
| `ai-tools/autoOpen` | — | `{action:"none"\|"opened"\|"ask"\|"notFound", tool, name, source, message, opened: AiToolOpenResultDto\|null}` — chamado pelo front-end logo depois de abrir/criar/copiar um projeto: abre sozinha a ferramenta de `"aiTools.autoOpen"` (manifesto) ou de `autoOpenAiTool` (global), se estiver no PATH; já aberta nesta sessão = `ask` (o front-end pergunta num aviso não modal e, no **Abrir**, chama `ai-tools/open`) |
| `ai-tools/setAutoOpen` | `{tool: id\|"none"\|null}` | `AiAutoOpenConfigDto` — grava `"aiTools": {"autoOpen": ...}` no manifesto (as outras chaves de `aiTools` e do manifesto ficam; nulo/vazio tira a chave e a seção vazia some); manifesto inválido = erro, nada gravado |
| `lang/semanticTokens` | `{path}` | `{data:int[]}` (LSP, relativo) |
| `lang/diagnostics` | `{path}` | `DiagnosticInfo[]` `{file, id, severity, message, startLine, startColumn, endLine, endColumn}` |
| `lang/projectDiagnostics` | — | `DiagnosticInfo[]` |
| `lang/format` | `{path}` | `TextEditInfo[]` `{startLine, startColumn, endLine, endColumn, newText}` |
| `lang/formatRange` | `{path, startLine, startColumn, endLine, endColumn}` | `TextEditInfo[]` |
| `lang/formatOnType` | `{path, line, column, ch}` | `TextEditInfo[]` (`ch`: `}` `;` `\n`) |
| `lang/completions` | `{path, line, column}` | `{items: CompletionItemInfo[], isIncomplete}` (vazio com autocomplete desligado) |
| `lang/resolveCompletion` | `{path, item}` | `CompletionItemInfo` (com `detail`/`documentation`) |
| `lang/signatureHelp` | `{path, line, column}` | `{signatures:[{label, documentation, parameters:[{label, documentation}]}], activeSignature, activeParameter}` ou `null` |
| `lang/hover` | `{path, line, column}` | `{markdown, startLine, startColumn, endLine, endColumn}` ou `null` |
| `lang/definition` | `{path, line, column}` | `NavigationTarget[]` `{path, startLine, startColumn, endLine, endColumn, isMetadata}` (1-based, `endColumn` exclusiva; `isMetadata`: símbolo fora do projeto, `path` virtual de `lang/metadataDocument`) |
| `lang/implementations` | `{path, line, column}` | `NavigationTarget[]` |
| `lang/references` | `{path, line, column, includeDeclaration}` | `NavigationTarget[]` |
| `lang/metadataDocument` | `{path}` | `{path, title, text}` ou `null` (C# só leitura gerado a partir da DLL: assinaturas + documentação XML; regenera pelo caminho virtual) |
| `bridge/status` | — | `BridgeStatus` |
| `bridge/connect` | `{address?}` | `BridgeStatus` (`address` não nulo = grava nas configurações) |
| `bridge/disconnect` | — | `BridgeStatus` (desliga a reconexão automática) |
| `session/details` | — | `SessionDetails` ou `null` |
| `session/select` | `{id}` | `SessionDetails` ou `null` (`id` nulo = nenhuma) |
| `events/configure` | `{includeEntityUpdates}` | `null` |
| `run/state` | — | `RunState` |
| `run/start` | — | `RunState` |
| `run/stop` | — | `RunState` |
| `run/reload` | — | `BuildResult` |
| `run/actions` | — | `{running, actions:[{name, kind:"sync"|"async", file, typeName, description}]}` |
| `run/action` | `{name, args}` (`args`: texto JSON de um objeto, ou nulo) | `{elapsedMs}` |
| `runtime/status` | — | `RuntimeStatus` |
| `runtime/log` | — | `[{time, level, category, message}]` — últimas linhas do segundo plano (bridge, agente, instalações; até 400) |
| `runtime/restartBridge` | — | `RuntimeStatus` (para e inicia o supervisor; anexado = reanexa) |
| `app/setActiveProject` | `{directory}` (`null` = nenhum) | `RuntimeStatus` (valida o manifesto; (re)inicia o agente conforme a opção) |
| `agent/start` | — | `RuntimeStatus` — roda o projeto ativo agora, mesmo com "rodar automaticamente" desligado (erro se houver execução pelo F5) |
| `agent/stop` | — | `RuntimeStatus` — para o agente até `agent/start` (e a execução pelo F5, se for o mesmo projeto) |
| `games/status` | — | `{games: GameCard[], bridgeState}` (detecção no disco agora + status ao vivo) |
| `games/refresh` | — | idem, forçando o monitor a checar disco e sessões |
| `games/install` | `{gameId, targetId}` | `{success, message, installedPath}` — copia o mod do pacote para o destino (remove versões antigas) |
| `games/uninstall` | `{gameId, targetId}` | `{success, message, installedPath}` |
| `gamepad/status` | — | `{bridgeReachable, gamepad, keyboard, mouse, reason, driverVersion, error, cliAvailable, installing}` (`Input.GetInputStatus`) |
| `gamepad/install` | — | `{success, exitCode, message, bridgeRestarted}` — `modbridge.exe setup gamepad --yes` (UAC); o front-end pede o consentimento antes |
| `ai/status` | — | `AiStatusDto` (último status do monitor, sem consultar o motor) |
| `ai/refresh` | — | `AiStatusDto` (consulta o motor agora) |
| `ai/loadModel` | `{model, device?, residency?}` | `AiStatusDto` depois de pronto (progresso por `ai/loadProgress`); `device`: `gpu:0`, `gpu:1`, `cpu` ou nulo (a do motor); `residency`: `default`, `disk`, `ram`, `vram`. IA desligada ou motor fechado = erro com a frase |
| `ai/unloadModel` | `{model}` | `AiStatusDto` |
| `ai/startMotor` | — | `{started, message}` — abre o `MotorLLM.exe` de `motorLlmPath` (não abre um segundo se o processo já existe) |
| `ai/online` | — | `AiOnlineStatusDto` `{supported, accepted, acceptedAt?, acceptedBy?, revokedAt?, textVersion, title, text, providers:[{id, name, hasKey, recommended}], error?}` — o aceite dos modelos online como o **motor** guarda (fonte única); nunca lança (motor fechado/v2: `supported: false` + `error`) |
| `ai/acceptOnline` | `{textVersion}` | `AiOnlineStatusDto` — registra o aceite no motor (origem `modbridge-studio`) com a versão do texto mostrado |
| `ai/revokeOnline` | — | `AiOnlineStatusDto` — revoga no motor (os pedidos online param na hora) |
| `ai/profiles` | — | `AiProfilesDto` `{defaultProfile, address, trace, profiles:[AiProfileDto], fromProject, warning}` — a seção `ai` do manifesto do projeto aberto (relida do disco); sem projeto: o padrão, `fromProject` falso |
| `ai/saveProfiles` | `AiProfilesDto` | `AiProfilesDto` — valida pelo `AiSettings.Parse` e grava só a propriedade `ai` do `modbridge.project.json` (as outras ficam, na mesma ordem; copia o manifesto antes da primeira vez); sem projeto = erro |
| `ai/test` | `{profile, prompt, withScreen, withContext}` | `{text, profile, model, elapsedMs, outcome, error, traceId, note, consentRequired}` (`consentRequired`: modelo online sem o aceite) — com sessão: `AiEnvironment` temporário (fonte `studio:teste`, marca `teste`); sem sessão: direto no motor (sem print/contexto/rastro; `note` explica) |
| `ai/trace` | `{max?}` | `AiCallDto[]` (as últimas, até 200; padrão 100; `provider`/`costUsd` nas chamadas a modelo online) |
| `ai/clearTrace` | — | `null` |
| `run/brains` | — | `BrainInfoDto[]` do host em execução (F5; sem ele, o projeto ativo); nada rodando = `[]` |
| `run/brainControl` | `{name, action}` | `BrainInfoDto[]` — `action`: `start`, `stop`, `wake`, `dryRunOn`, `dryRunOff` |
| `memory/list` | — | `MemoryListDto` — as memórias do projeto aberto: ao vivo (`ProjectHost.Memory` do projeto rodando no Studio, F5 ou segundo plano) ou do disco (store temporário, descartado); sem projeto = `source:"none"`, lista vazia |
| `memory/get` | `{world, name}` | `MemorySnapshotDto` ou `null` (não existe; nada é criado) |
| `memory/deleteFact` | `{world, name, key}` | `MemorySnapshotDto` atualizado (grava na hora) ou `null` |
| `memory/deleteEpisode` | `{world, name, id}` | `MemorySnapshotDto` atualizado ou `null` |
| `memory/deleteRelationship` | `{world, name, who}` | `MemorySnapshotDto` atualizado ou `null` |
| `memory/clear` | `{world, name}` | `MemoryListDto` atualizado — `MemoryStore.DeleteAsync`: apaga do disco e, ao vivo, esvazia a instância que os scripts seguram (continuam do zero); o personagem sai da lista |

Tipos:

- `ProjectInfo`: `{directory, name, description, sdkVersion, tickMs, session, manifestPath, folders:[{relativePath, kind, displayName, description, exists}], files:[{path, relativePath, name, group, eventType, eventFolder, native}], eventFolders:[{folder, eventType}], native, nativeOrigin, optionCount, isEmpty, stateDirectory}` —
  `group`: `main`, `events`, `sync-actions`, `async-actions`, `brains`, `connections`, `shared`, `root` ou `other`.
  `native`: o nativo que o projeto usa (`{id, title, description, version, requiresAi, directory, error}`; `error` se não
  foi encontrado) ou `null`; `files[].native`: arquivo do nativo (só leitura, `relativePath` relativo à pasta dele);
  `nativeOrigin`: `{id, version}` de um projeto tornado seu, ou `null`; `optionCount`: opções sem código; `isEmpty`: sem
  `.cs` próprios e sem nativo (pode usar um nativo); `stateDirectory`: a pasta de dados do personagem, absoluta
  (`<projeto>/.state` ou, com um nativo, `<ModBridgeHome>/nativos/<id>/.state`; pode ainda não existir), ou `null`.
- `BridgeStatus`: `{state:"disconnected"|"connecting"|"connected", address, error, sessions:[{id, game, gameVersion, connectedAtMs}], selectedSession, autoRetry}`.
- `SessionDetails`: `{id, game, gameVersion, capabilities:[{name, version, params}]}`.
- `RunState`: `{state:"stopped"|"starting"|"running"|"stopping", version, sessionId, projectDirectory, startedAtMs, message}`.
- `BuildResult`: `{success, version, durationMs, diagnostics:[{file, id, severity, message, line, column}], components:[{kind, name, typeName, file, eventType}]}`.
- `RuntimeStatus`: `{bridgeState:"stopped"|"starting"|"running"|"attached"|"crashed"|"failed", bridgeOwned, controlAddress,
  gameLinkAddress, bridgeMessage, agentState:"off"|"paused"|"idle"|"waitingForBridge"|"waitingForGame"|"running"|"error",
  agentSessionId, activeProject, activeProjectName, autoRun, manualRun, manualRunProject, manualRunSession,
  startWithWindows, closeToTray, gameNotifications, gamepadInstalling}` — `paused` = o agente estaria rodando, mas há
  uma execução pelo F5.
- `GameStatus`: `{gameId, displayName, state:"modNotInstalled"|"modInstalled"|"connected"|"scriptsRunning", modInstalled,
  modVersion, installedPath, connected, sessionId, gameVersion, sides:["client"|"server"|"both"], connectedSinceMs,
  scriptsRunning, summary}`.
- `GameCard`: `{gameId, displayName, status: GameStatus|null, install: {state:"notDetected"|"gameFound"|"loaderMissing"|
  "installed"|"outdated"|"notSupportedYet", message, helpUrl, installedVersion, installedPath, bundledVersion,
  bundledModFile, targets:[{id, displayName, modsDirectory, loaderVersion, installedModFile, installedModVersion,
  gameVersion}]}|null}` (`install` nulo = jogo sem instalador, ex.: `mock`).
- `AiStatusDto`: `{enabled, available, address, motorVersion, defaultModel, models:[{name, state, device, isDefault, image,
  json, tools, thinking, audio, video, isReady, isLoading, progress, bytesVram, bytesRam, error}], gpus:[{index, name,
  vramTotal, vramFree}], sessions, queued, summary, motorPath, canStartMotor, startMotorWithStudio}` — `state`: nome da
  situação no motor (`Desconhecida`, `Ausente`, `NoDisco`, `Carregando`, `NaRam`, `NaVram`, `Erro`); `progress` 0–1;
  bytes como números; `canStartMotor`: motor fechado e `motorPath` conhecido.
- `AiProfileDto`: `{name, model, device, preload, system, maxTokens, temperature, think, priority, imageTokens,
  contextTokens, conversationTokens, fallback:[perfil], timeoutMs, maxCallsPerMinute}` (o formato do JSON do manifesto; `timeoutMs` 0 = 20 s; `conversationTokens` 0 = conversa sem teto).
- `AiCallDto`: `{id, time, source, sessionId, profile, model, kind, system, context, prompt, imageCount, image, response,
  thinking, toolCalls:[{name, argumentsJson, result, executed, elapsedMs, error}], promptTokens, generatedTokens, ttftMs,
  elapsedMs, outcome, error, tag}` — `time` em ms (Unix); `image`: `data:image/jpeg;base64,...` (PNG se for PNG) ou nulo
  (sem imagem ou já fora do anel do `AiTrace`); `outcome`: `ok`, `fallback`, `error`, `cancelled`, `timeout`,
  `unavailable`, `rateLimited`.
- `BrainInfoDto`: `{name, typeName, file, profile, everyMs, wakeOn, running, dryRun, cycles, lastCycleAtMs, lastOutcome,
  lastDecision, description}` (`file` absoluto).
- `ExampleDto`: `{id, name, description, summary, level:"simples"|"complexo", fileCount, group, groupName, groupOrder,
  requiresAi, versions:[{id, label, name, description, summary, fileCount, requiresAi}], games}` — `games`: jogos em que
  funciona, vazio = qualquer jogo (o filtro da galeria, `game-filter.js`); os campos de cima são os da
  versão padrão (a primeira; as sem IA vêm antes); `versions` tem sempre ao menos uma; `label`: `sem IA` | `com IA` (ou
  o nome da pasta sem o número, se duas versões tiverem o mesmo).
- `MemoryListDto`: `{projectDirectory, source:"none"|"running"|"disk", storage:"json"|"sqlite"|null, location,
  memories:[{world, name, isGlobal, facts, episodes, relationships, hasSummary, updatedAtMs}], warning}` — `location`
  relativo ao projeto (`.state/memoria` ou `.state/memoria.db`; absoluto quando fica fora dele, num projeto que usa um
  nativo); ordem: por mundo, as globais (`world` = `_global`) por
  último, depois por nome; `warning`: seção `memory` do manifesto com erro (vale o padrão).
- `MemorySnapshotDto`: `{world, name, isGlobal, summary, facts:[{key, value}], episodes:[{id, time, text, kind, about,
  importance, source, gameDay}], relationships:[{who, affinity, meetings, firstSeenMs, lastSeenMs, notes}], updatedAtMs,
  source:"running"|"disk"}` — `value` é o JSON do fato; episódios mais novos primeiro; relações por afinidade (-1 a 1);
  tempos em ms (Unix).

#### Áudio (`audio/*`)

Contrato e regras em `docs/CONTRACTS.md` §23 e §24. Só a página chama estes métodos: nada no SDK, na CLI ou no MCP liga uma fonte.

| Método | Parâmetros | Resposta |
| --- | --- | --- |
| `audio/state` | — | `AudioStateDto` `{settings, microphone, game, models[], modelProblem, voice}`; `voice` = `{state: off/muted/unavailable/ready/speaking, reason, voice, model, online, emotions}`; cada fonte `{state: off/waiting/muted/listening, reason, device, testing}` |
| `audio/save` | `AudioSettings` inteiro | `AudioStateDto` |
| `audio/mute` | `{muted}` (o microfone) | `AudioStateDto` |
| `audio/test` | `{source: microphone/game/nulo}` (até 60 s; nada vai para a IA) | `AudioStateDto` |
| `audio/devices` | — | `[{id, name, isDefault}]` |
| `audio/history`, `audio/clearHistory` | — | as últimas 60 capturas (só em memória), — |
| `audio/downloadModel` | `{model}` | `AudioStateDto` |
| `audio/voiceRefresh` | — (consulta o motor de novo, ao abrir a tela) | `AudioStateDto` |
| `audio/voices` | — | as vozes salvas no motor-llm: `[{name, gender, ageGroup, isDefault}]` (motor fechado = erro) |
| `audio/voiceMute` | `{muted}` (a companheira) | `AudioStateDto` |
| `audio/voiceTest` | `{text}` (vazio = cala) | `AudioStateDto` |
| `audio/outputs` | — | as saídas de som, `[{id, name, isDefault}]` |

Notificações: `audio/changed` (`AudioStateDto`), `audio/level` (`{source, rmsDb, peakDb, state, speech, limited}`, ~10/s),
`audio/heard` (uma linha do histórico) e `app/openAudioDialog` (bandeja).

#### Criar mod (`mod/*`)

`Services/ModCreationService.cs`; DTOs em `Rpc/AuthoringContracts.cs`. Um trabalho por vez. Códigos de erro: `safety` (falta o
aceite do aviso; também em `run/start` de um mod criado aqui), `active` (o mod é o projeto ativo), `consent` (modelo online sem o aceite).

| Método | Parâmetros | Resposta |
| --- | --- | --- |
| `mod/state` | — | `ModStateDto` `{enabled, working, games[], question, card, directory, openMod, versions[], currentVersion, report, reportFrom, playing, played, rehearsed, worked, fixes, maxFixes, active}` |
| `mod/start` | `{request, game, profile, model}` | `ModStateDto` com `question` ou `card` |
| `mod/answer` | `{text}` (resposta, ou o que mudar no cartão) | `ModStateDto` |
| `mod/new`, `mod/cancel` | — | conversa nova; volta ao mod aberto |
| `mod/create` | `{directory}` (pasta de cima) | `ProjectInfoDto`: o projeto criado do cartão e aberto |
| `mod/write` | `{profile, model}` | `ModStateDto`, no fim: a primeira versão do código |
| `mod/fix` | `{text, profile, model}` | `ModStateDto`, no fim: corrige pelo que o usuário viu |
| `mod/safety`, `mod/accept` | —, `{signature}` | `{findings[{category, file, line, code}], signature, needsConsent}`; — |
| `mod/rehearse`, `mod/play` | `{profile, model}` (o modelo que corrige) | `ModStateDto` |
| `mod/worked`, `mod/stop` | — | `ModStateDto` |
| `mod/restore` | `{number}` | `ModStateDto` |

Do .NET para o front-end: `mod/step` (como `coding/step`), `mod/changed` (`ModStateDto`) e `mod/files` `{paths}` (gravados).

#### Programar (`coding/*`) e Blender (`blender/*`)

DTOs em `Rpc/AuthoringContracts.cs`. Códigos de erro: `consent` (modelo online sem o aceite), `existe` (falta confirmar), `parado`,
`desconectado`.

| Método | Parâmetros | Resposta |
| --- | --- | --- |
| `coding/state` | — | `CodingStateDto` `{directory, readOnly, busy, model, online, changes[], applied[], errors, warnings}` |
| `coding/run` | `{prompt, profile, model}` | `CodingStateDto`, no fim do pedido |
| `coding/stop`, `coding/reset` | — | para o pedido; esquece a conversa (as propostas ficam) |
| `coding/apply`, `coding/discard` | `{paths: string[]\|null}` (nulo = todos) | `{files, state}`; `CodingStateDto` |
| `coding/undo` | — | `{files, state}` |
| `blender/state` | — | `BlenderStateDto` `{installs[], addonVersion, connected, waiting, version, busy, paused, gameRunning, avatars[], mesh{text, fraction}, motion{text, fraction}}` |
| `blender/choose`, `blender/installAddon`, `blender/open`, `blender/connect`, `blender/disconnect` | `{path}`, —, `{file}`, —, — | `BlenderStateDto` |
| `blender/run` | `{prompt, profile, model, shareView, allowPython}` | `BlenderStateDto`, no fim do pedido |
| `blender/stop`, `blender/pause` | —, `{paused}` | `BlenderStateDto` |
| `blender/operation` | `{op, args}` (só `BlenderService.PanelOperations`) | o resultado da operação |
| `blender/capture` | — | `{dataUrl, width, height}` |
| `blender/pythonAnswer` | `{id, approved}` | — |
| `blender/meshStatus` | — | `{consentAccepted, providers[{id, name, isReady, notice, models[]}], default, ready[{taskId, provider, prompt, triangles, cost, model, canRefine, isRefined, canOptimize, optimization{use, similarity, trianglesBefore}}]}` |
| `blender/meshEstimate` | `MeshOrderDto` `{provider, model, prompt, imagePath, highQuality, paidConfirmed, shownCost, placement{name, sizeM, bone, character, turn, triangles, redistributable}}` | `{text, cost{credits, usd, source}}` |
| `blender/meshGenerate` | `MeshOrderDto` (gerador por API: `paidConfirmed` e `shownCost`, senão recusa) | `{ok, message, taskId, state}`, no fim |
| `blender/meshRefine` | `{taskId}` (peça com `canRefine`) | `{ok, message, taskId, state}`, no fim; a peça nova fica em "Gerados" |
| `blender/meshOptimize` | `{taskId, use}` (`near`, `normal` ou `far`; peça com `canOptimize`) | `{ok, message, taskId, state}`, no fim; a versão leve fica em "Gerados" |
| `blender/meshCancel` | — | `BlenderStateDto` |
| `blender/meshImport`, `blender/meshSave` | `{taskId, placement}`, `{taskId, path}` | `{ok, message, taskId, state}` |
| `blender/meshAnswer` | `{id, order}` (nulo = recusou) | — |
| `blender/motionStatus` | — | `{supported, notice, models[{id, name, description, isReady, tracksHands, maxSeconds, license}], ready[{taskId, name, seconds, fps, confidence, warning}]}` |
| `blender/motionVideo` | `{path}` (nulo = parar de servir) | `{url}`: a prévia do vídeo, só dentro do WebView2 |
| `blender/motionExtract` | `{order{videoPath, model, startSeconds, seconds, fps, personX, personY, inPlace, fixFeet, smoothing, loop, name}, apply, armature}` | `{ok, message, taskId, animation, state}`, no fim |
| `blender/motionCancel` | — | `BlenderStateDto` |
| `blender/motionApply`, `blender/motionSave` | `{taskId, armature, inPlace}`, `{taskId, path}` | `{ok, message, taskId, animation, state}` |
| `blender/send` | `{character, name, draft}` | `{installed, message, state}` |
| `blender/installAvatars`, `blender/removeAvatar` | —, `{name}` | `{installed, message, state}` |

Do .NET para o front-end: `coding/step` e `blender/step` `{kind, text, detail, ok, elapsedMs}`, `blender/changed`,
`blender/pythonAsk` `{id, code}`, `blender/meshAsk` `{id, description, placement}`, `blender/meshAskClosed` `{id}`,
`blender/meshProgress` e `blender/motionProgress` `{text, fraction}`, `blender/sendProgress` `{step, total, text}`.

### Notificações do front-end → .NET

| Método | Parâmetros | Efeito |
| --- | --- | --- |
| `doc/open` | `{path, text}` | documento aberto no editor (`LanguageService.SetDocument`) |
| `doc/change` | `{path, text}` | texto mudou (debounce de 120 ms; sempre enviado antes de uma consulta) |
| `doc/close` | `{path}` | aba fechada: volta o texto do disco (ou remove, se o arquivo não existe) |
| `app/dirty` | `{dirtyCount}` | quantos arquivos não salvos (para confirmar ao fechar a janela) |
| `app/closeCancelled` | `{dirtyCount}` | o usuário cancelou o fechamento |
| `$/cancel` | `{id}` | cancela um pedido |

### Notificações do .NET → front-end

| Método | Parâmetros |
| --- | --- |
| `console/lines` | `{lines:[{time, level:"debug"|"info"|"warning"|"error", category, message}], dropped}` |
| `events/batch` | `{events:[{timestampMs, time, type, session, source, target, data:{chave:texto}, text}], dropped}` |
| `bridge/status` | `BridgeStatus` |
| `session/changed` | `SessionDetails` ou `null` |
| `run/state` | `RunState` |
| `run/built` | `BuildResult` (a cada compilação do host, inclusive hot reload) |
| `run/scriptError` | `{script, phase, exceptionType, message, details, file, line, time}` |
| `project/changed` | `{paths:[...], full}` (arquivos alterados fora do Studio) |
| `app/closeRequested` | `{dirtyCount}` (Sair/fechar com arquivos não salvos: o front-end pergunta e chama `app/close {force:true}`) |
| `app/openProject` | `{directory}` (outra instância, `--project` ou a bandeja pediu: o front-end abre e pergunta se vira o projeto ativo) |
| `runtime/changed` | `RuntimeStatus` (só quando muda) |
| `games/changed` | `GameStatus[]` (monitor de jogos) |
| `ai/status` | `AiStatusDto` (só quando muda: motor abriu/fechou, modelo carregou, fila, preferências da IA) |
| `ai/loadProgress` | `{model, stage, progress, done, error}` (carregamento pedido pelo Studio; `progress` 0–1; `done` no fim, com `error` se falhou) |
| `ai/trace` | `{calls: AiCallDto[], dropped}` (chamadas novas, em lotes a cada 250 ms; até 50 por lote) |
| `run/brainCycle` | `{brain, number, triggerKind, eventType, outcome, decision, thinkMs, actMs, error, traceId, time}` (`BrainCycleInfo` em camelCase; um por ciclo do host em execução) |
| `app/openAiDialog` | `null` (a bandeja pediu o diálogo "IA e modelos") |
