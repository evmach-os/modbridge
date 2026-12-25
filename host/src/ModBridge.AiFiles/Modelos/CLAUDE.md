@AGENTS.md

## Claude Code neste projeto

> Bloco gerado pelo ModBridge Studio {{versao}}: é recriado quando o ModBridge atualiza. As suas regras vão na seção
> "Suas instruções" abaixo (fora dos marcadores) ou no `AGENTS.md`.

- **Instruções do projeto:** o `AGENTS.md` (importado acima) é a fonte única. Comece pelo `.modbridge/ai/GUIA.md`; a API
  exata está em `.modbridge/ai/REFERENCIA-API.md` e o jogo em `.modbridge/ai/JOGO.md`.
- **Skills (comandos prontos)** em `.claude/skills/`: {{skills}}. Cada uma é uma receita de `.modbridge/ai/receitas/`.
- **Servidor MCP `modbridge`** em `.mcp.json`, já aprovado e com as ferramentas liberadas em `.claude/settings.json`
  (`enabledMcpjsonServers` e `permissions.allow`; o Claude Code só pede para confiar na pasta na primeira vez). Use
  `verificar_projeto` depois de cada mudança e `rodar_projeto` (com `mock = true` primeiro) antes de dizer que terminou.
- Não edite `.modbridge/ai/` nem os blocos entre `modbridge:inicio`/`modbridge:fim`: são recriados.
