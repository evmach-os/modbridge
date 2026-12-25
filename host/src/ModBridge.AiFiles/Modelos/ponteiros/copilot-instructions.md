# Instruções do projeto (GitHub Copilot)

<!-- Gerado pelo ModBridge Studio {{versao}}. Se você editar este arquivo, o ModBridge não o sobrescreve mais. -->

Este é um projeto do **ModBridge** ("{{projeto}}", jogo: {{jogo}}). As instruções completas estão no **`AGENTS.md`** na raiz
do projeto — leia e siga. A documentação gerada para esta versão está em `.modbridge/ai/`:

- `.modbridge/ai/GUIA.md` — como o projeto funciona (comece por aqui);
- `.modbridge/ai/REFERENCIA-API.md` — a API exata (confira cada tipo e membro antes de usar);
- `.modbridge/ai/JOGO.md` — o jogo, os eventos e as capacidades;
- `.modbridge/ai/receitas/` — passo a passo das tarefas comuns.

Regras essenciais:

1. C# com a API do ModBridge (`ctx`, `ctx.Session`); não invente métodos — confira na `REFERENCIA-API.md`.
2. Cada componente na pasta certa: `Eventos/<tipo>/` com `[OnEvent("<tipo>")]`, `Acoes/Sincronas/` (`ISyncAction`),
   `Acoes/Assincronas/` (`IAsyncAction`), `Cerebros/` (`[Brain]`), `Reflexos/` (`[Reflex]`), `Conexoes/`, `Compartilhado/`.
3. Nunca bloqueie o tick (`.Result`, `.Wait()`, `Thread.Sleep`); ação síncrona usa `ctx.Fire(...)`.
4. Confira as capacidades antes de usar algo opcional; o projeto deve rodar no jogo simulado sem erros.
5. Verifique com o servidor MCP `modbridge` (`.vscode/mcp.json`): `verificar_projeto` e depois `rodar_projeto` (`mock = true`).
6. Não edite `.modbridge/ai/` nem os blocos entre `modbridge:inicio`/`modbridge:fim`.
