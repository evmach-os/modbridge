# Arquivos de IA nos projetos — proposta aprovada

> Objetivo: qualquer pessoa abre um projeto do ModBridge (novo, exemplo copiado ou nativo "tornado seu") numa
> ferramenta de IA — Claude Code, GitHub Copilot, Cursor, Grok, Gemini CLI, Codex — e consegue criar e alterar o mod
> do zero, com a IA sabendo a estrutura, as regras e a API exata da versão instalada, e conseguindo verificar/rodar o
> que fez pelo MCP do ModBridge.

## 1. Decisões do usuário

- Ferramentas: **Claude, Copilot, Grok e Cursor** (pedido explícito), mais Gemini e Codex — `AGENTS.md` é a fonte
  única; os arquivos de cada ferramenta só apontam para ele (sem texto duplicado).
- Conteúdo: **guia + referência completa da API gerada automaticamente** (sempre bate com a versão) + catálogo de
  eventos/capacidades do jogo do projeto + guia do jogo.
- Atualização: **atualizam sozinhos sem perder o texto do usuário** — a parte gerada fica em `.modbridge/ai/` e entre
  marcadores; a seção "Suas instruções" nunca é tocada.
- Extras: **comandos prontos (skills)**, **servidor MCP do ModBridge**, **botão "Abrir com IA"** no Studio.

## 2. Arquivos criados no projeto

| Arquivo | Para | Conteúdo |
|---|---|---|
| `AGENTS.md` | fonte única (Codex, Copilot, Cursor, Grok Build, Zed, Windsurf…) | bloco gerado entre `<!-- modbridge:inicio v0.3.6 -->` e `<!-- modbridge:fim -->` (o que é o projeto, jogo, pastas-padrão e o que vai em cada uma, regras, como verificar/rodar, onde está a referência, receitas, armadilhas) + seção **"## Suas instruções"** fora dos marcadores (do usuário, nunca tocada) |
| `CLAUDE.md` | Claude Code | `@AGENTS.md` + notas do Claude (skills em `.claude/skills`, MCP em `.mcp.json`) + "Suas instruções" |
| `.claude/skills/<receita>/SKILL.md` | Claude Code | uma skill por receita (seção 4) |
| `.mcp.json` | Claude Code | servidor MCP `modbridge` |
| `.github/copilot-instructions.md` | GitHub Copilot | aponta para `AGENTS.md` + resumo das regras essenciais |
| `.vscode/mcp.json` | Copilot (VS Code) | servidor MCP `modbridge` |
| `.cursor/rules/modbridge.mdc` | Cursor | `alwaysApply: true`, aponta para `AGENTS.md` e `.modbridge/ai/` |
| `.cursor/mcp.json` | Cursor | servidor MCP `modbridge` |
| `.grok/rules/modbridge.md` | Grok Build (xAI) | aponta para `AGENTS.md` (o Grok Build já lê `AGENTS.md`; a regra reforça a referência) |
| `.grok/GROK.md` | CLIs comunitárias do Grok | mesmo conteúdo-ponteiro |
| `GEMINI.md` | Gemini CLI | aponta para `AGENTS.md` |
| `.modbridge/ai/GUIA.md` | todas | guia completo: ciclo de vida, `ScriptContext`, sessões, ações síncronas/assíncronas, eventos, cérebros (IA), reflexos (aprendizado), memória, opções, conexões, Studio, diagnósticos MB com como resolver |
| `.modbridge/ai/REFERENCIA-API.md` | todas | gerada: todos os tipos/membros públicos do SDK, Scripting, Ai e Learning com assinatura e o texto do XML doc |
| `.modbridge/ai/JOGO.md` | todas | guia do jogo do projeto (de `docs/jogos/<jogo>/README.md`) + catálogo de eventos (`EventCatalog`) + capacidades + `ItemKinds`/`MobKinds` quando Minecraft |
| `.modbridge/ai/receitas/*.md` | todas | as receitas em texto neutro (as skills do Claude reaproveitam) |
| `.modbridge/ai/versao.json` | o Studio | versão do ModBridge, jogo, data, hash dos arquivos gerados, caminho do exe usado no MCP |

Nada de credenciais nem dados pessoais nos arquivos (nem caminhos com o nome do usuário além do caminho do exe no
MCP, que é necessário).

## 3. Quando são criados/atualizados

- **Novo projeto** (`project/create`), **copiar exemplo** (`examples/copy`), **tornar seu** (`natives/fork`): cria tudo.
- **Abrir projeto no Studio**: se `.modbridge/ai/versao.json` não existe → cria (projeto antigo); se a versão, o jogo ou
  o caminho do exe mudou → regera só o que é gerado: `.modbridge/ai/**`, o bloco entre marcadores de
  `AGENTS.md`/`CLAUDE.md`, os ponteiros e as configs MCP (atualizando só a entrada `modbridge`, preservando outras).
  Arquivos-ponteiro editados pelo usuário (hash diferente do gerado) não são sobrescritos — vira aviso no Studio.
- Desligar por projeto: manifesto `"aiFiles": false`. Botão "Atualizar arquivos de IA" (comando do Studio) força.
- Projeto **vinculado a nativo**: os arquivos ficam na pasta do projeto do usuário (que continua vinculado); o guia
  explica que o código é do nativo e que editar pede "tornar seu".
- Exemplos no repositório: não recebem os arquivos fisicamente (são gerados na cópia).

## 4. Receitas (skills)

`novo-evento`, `nova-acao` (síncrona e assíncrona), `novo-cerebro` (IA), `novo-reflexo` (aprendizado), `memoria`,
`opcoes`, `testar-projeto` (verificar → rodar no mock → rodar no jogo, pelo MCP), `criar-mod-do-zero` (do pedido ao
projeto rodando). Cada uma: quando usar, passos, arquivo-modelo, armadilhas, como conferir.

## 5. Servidor MCP do ModBridge

- Comando: `"<caminho do ModBridge.exe>" mcp --project "<pasta do projeto>"` (stdio). Também no `ModBridge.Host`
  (linha de comando) se existir.
- Ferramentas (nomes em pt-BR, descrições claras):
  - `info_projeto` — versão, jogo, componentes encontrados por pasta, se está rodando no Studio/segundo plano.
  - `verificar_projeto` — compila e devolve diagnósticos (MB e C#) com arquivo:linha:coluna e como resolver.
  - `buscar_documentacao(consulta)` — busca no guia, referência, jogo e receitas.
  - `listar_eventos(jogo?)`, `listar_capacidades()` — do catálogo e, com o bridge rodando, do jogo conectado.
  - `rodar_projeto(segundos = 30, mock = false)` — roda o projeto (no jogo conectado pelo bridge, ou no jogo simulado)
    pelo tempo pedido e devolve logs, erros e eventos vistos; recusa se o projeto já está rodando no Studio/segundo
    plano (diz isso e sugere `ler_logs`).
  - `parar_projeto`, `ler_logs(ultimas = 200)`.
  - `estado_do_jogo` — jogador (posição, vida, mão), entidades perto, parceiros (com o bridge rodando).
  - `enviar_chat(texto)` — manda uma mensagem como o jogador, se o jogo tiver a capacidade (para testar comandos tipo
    `!seguir`).
  - `ler_memoria(personagem?)`, `resumo_aprendizado(reflexo?)` — somente leitura.
- Nunca expõe credenciais; respostas curtas e estruturadas; tempo limite em tudo.

## 6. Botão "Abrir com IA" (Studio)

Na barra/menu do projeto: detecta as ferramentas instaladas (no PATH: `claude`, `code` (Copilot), `cursor`, `grok`,
`gemini`, `codex`) e abre a escolhida na pasta do projeto — CLIs num terminal (Windows Terminal se houver, senão
`cmd`), editores com a pasta. Opcional: um pedido inicial digitado no diálogo ("O que você quer fazer?") passado como
argumento quando a ferramenta aceitar. Antes de abrir, garante os arquivos de IA atualizados. Sem nenhuma ferramenta:
mostra quais existem e o link de instalação de cada uma.
