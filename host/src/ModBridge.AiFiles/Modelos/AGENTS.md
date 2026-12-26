# Projeto ModBridge: {{projeto}}

> Bloco gerado pelo ModBridge Studio {{versao}} (entre os marcadores `modbridge:inicio`/`modbridge:fim`): é recriado quando o
> ModBridge atualiza. Escreva as suas regras na seção **"Suas instruções"**, fora dos marcadores — ela nunca é alterada.

**O que é:** um projeto do ModBridge — mods de jogos escritos em **{{linguagem}}** que falam com o jogo por uma
API genérica (SDK) através do bridge do ModBridge. O ModBridge Studio compila todos os `.cs` do projeto juntos e recarrega
o código a quente ao salvar. Não há `.csproj`: quem compila e roda é o ModBridge (pelo Studio ou pelo servidor MCP
`modbridge`).

- **Projeto:** {{projeto}} — {{descricao}}
- **Jogo:** {{jogo}} (`{{jogoId}}`, escolhido por {{jogoOrigem}})
- **Situação do código:** {{situacao}}
{{scripts}}
## Onde está cada coisa

| Arquivo | Para quê |
|---|---|
| `modbridge.project.json` | manifesto: nome, `tickMs`, `session`, perfis de IA (`ai`), memória (`memory`), opções (`options`/`optionValues`), `game`, `aiFiles` |
| `.modbridge/ai/GUIA.md` | **leia primeiro**: ciclo de vida, `ScriptContext`, sessões, ações, eventos, cérebros, reflexos, memória, opções, diagnósticos MB e armadilhas |
| `.modbridge/ai/REFERENCIA-API.md` | a API exata desta versão (todos os tipos e membros públicos, com assinatura e documentação). Procure por `Tipo.Membro` |
| `.modbridge/ai/JOGO.md` | guia do jogo, catálogo de eventos (tipos, `source`/`target`, chaves de `data`) e capacidades |
| `.modbridge/ai/receitas/` | passo a passo pronto para as tarefas comuns (lista abaixo) |

## Pastas-padrão (o que vai em cada uma)

{{pastas}}

Pastas ignoradas na compilação: `bin/`, `obj/`, `.state/` (estado e memória gravados) e `.studio/`. Arquivos `.cs` fora das
pastas-padrão também compilam, mas os diagnósticos MB exigem cada componente na pasta certa.

## Regras

1. **Use só a API do ModBridge** (`ctx`, `ctx.Session`, SDK). Antes de usar um membro, confira o nome e a assinatura na
   `REFERENCIA-API.md` — não invente métodos.
2. **Um componente por arquivo, na pasta certa:** evento em `Eventos/<tipo>/` com `[OnEvent("<tipo>")]` igual à pasta
   (curinga `*` vira `todos` no nome da pasta); ação síncrona em `Acoes/Sincronas/`; assíncrona em `Acoes/Assincronas/`;
   cérebro em `Cerebros/`; reflexo em `Reflexos/`; conexão em `Conexoes/`; código comum em `Compartilhado/`.
3. **Nunca bloqueie o tick:** nada de `.Result`, `.Wait()`, `GetAwaiter().GetResult()` ou `Thread.Sleep`. Ação síncrona
   dispara chamadas ao jogo com `ctx.Fire(...)`; o que precisa esperar vai numa ação assíncrona (`IAsyncAction`) com o
   `CancellationToken` recebido.
4. **Confira as capacidades** (`ctx.Session.Capabilities.Has(...)`) antes de usar algo opcional e avise no log quando
   faltar; o projeto deve rodar no jogo simulado (mock) sem erros.
5. **Estado pequeno e serializável** em `ctx.State` (sobrevive à recarga); nada de estático, timers ou `Task.Run` soltos.
6. **IDs de entidade são do jogo:** guarde o `Id` e trate "não encontrado" (a entidade pode ter sumido).
7. **IA local é opcional:** cérebros e `ctx.Ai()` precisam de reserva (`Fallback`, `...OrDefaultAsync`) para quando o
   motor-llm não está aberto.
8. **Não mexa** em `.state/`, `.modbridge/ai/` (gerado) nem no bloco gerado deste arquivo.

## Como verificar e rodar (servidor MCP `modbridge`)

O ModBridge expõe um servidor MCP com o nome `modbridge` (configurado em `.mcp.json`, `.vscode/mcp.json` e
`.cursor/mcp.json`). Depois de cada mudança:

1. `verificar_projeto` — compila e devolve os diagnósticos (MB e C#) com arquivo:linha:coluna e como resolver. Corrija até
   não sobrar erro.
2. `rodar_projeto` com `mock = true` — roda alguns segundos no jogo simulado e devolve logs, erros e eventos.
3. `rodar_projeto` (com o jogo aberto e o bridge rodando) — roda no jogo de verdade. `ler_logs`, `estado_do_jogo` e
   `enviar_chat` (para testar comandos de chat) ajudam a conferir. Se o projeto já roda no Studio, use `ler_logs`.
4. `buscar_documentacao`, `listar_eventos`, `listar_capacidades`, `ler_memoria` e `resumo_aprendizado` respondem dúvidas
   sem sair do projeto.

Sem o MCP: abra o projeto no ModBridge Studio, salve (recompila) e veja os painéis Problemas e Console; F5 executa.

## Receitas

{{receitas}}

## Armadilhas mais comuns

- Pasta de evento e `[OnEvent]` com tipos diferentes (MB0001) ou tipo fora do catálogo (MB0002): copie o tipo do `JOGO.md`.
- `await` dentro de `ISyncAction` (MB0004): mude para `IAsyncAction` ou use `ctx.Fire(...)`.
- Classe sem o atributo (`[OnEvent]`, `[Action]`, `[Brain]`, `[Reflex]`) ou abstrata/não pública: o runtime ignora (MB0006).
- Perfil de IA que não existe no manifesto (MB0008): declare em `ai.profiles` ou use `padrao`.
- Esperar resposta do jogo sem `CancellationToken`, ou logar a cada tick (use `ctx.Time.Every`).
- Projeto vinculado a um nativo: o código não está nesta pasta (veja "Situação do código" acima).
