# Testar o projeto

Confere uma mudança do começo ao fim pelo servidor MCP `modbridge`: verificar (compilar), rodar no jogo simulado
(mock), rodar no jogo de verdade, lendo diagnósticos, logs e o estado do jogo. Faça isso antes de dizer que terminou.

## Quando usar

- Depois de criar ou mudar qualquer arquivo `.cs` ou o `modbridge.project.json`.
- Para investigar um "não funciona": o log, o estado do jogo e os eventos vistos dizem onde parou.

## Passos

1. **Situação**: `info_projeto` mostra a versão, o jogo, os componentes achados em cada pasta e se o projeto já está
   rodando no Studio ou em segundo plano. Com `"nativeRef"` no manifesto, o código é do nativo (só leitura; ver
   [criar-mod-do-zero.md](criar-mod-do-zero.md)).
2. **Verificar**: `verificar_projeto` compila tudo e devolve os diagnósticos com `arquivo:linha:coluna`. Corrija
   primeiro os erros do C# (`CSxxxx`), depois os avisos `MBxxxx` (cada um vem com como resolver; a lista completa está
   em [.modbridge/ai/GUIA.md](../GUIA.md)). Repita até não sobrar erro. Erro de compilação em qualquer arquivo = nada
   novo roda (a versão anterior continua, se houver). Nome que o compilador não acha (ex.: `CS0246`, `CS1061`): procure
   em [.modbridge/ai/REFERENCIA-API.md](../REFERENCIA-API.md) ou com `buscar_documentacao("nome")`; não invente.
3. **Jogo simulado**: `rodar_projeto(segundos: 20, mock: true)`. Não precisa do jogo aberto. A resposta traz os logs, os
   erros e os eventos vistos. Espere: as linhas do `OnStart`/`OnConnectedAsync`, nenhuma linha de erro de script e os
   avisos de capacidade que fizerem sentido. O mock tem todas as capacidades de jogo, mas não gera todos os eventos
   sozinho: um handler de evento pode não rodar ali.
4. **Jogo de verdade**: com o jogo aberto (no mundo, não no menu) e o bridge rodando, `rodar_projeto(segundos: 60)`.
   Sem jogo conectado, a resposta diz isso: peça ao usuário para abrir o jogo. Durante ou depois:
   - `estado_do_jogo`: jogador (posição, vida, item na mão), entidades perto e parceiros. Use para conferir o efeito
     (o NPC chegou? o companheiro existe?).
   - `enviar_chat("!seguir")`: manda uma mensagem como o jogador (precisa da capacidade de chat) para testar comandos
     de chat; depois, `ler_logs`.
   - `ler_logs(ultimas: 200)`: o log do projeto (o mesmo do painel Console do Studio).
   - `parar_projeto`: para a execução que o `rodar_projeto` começou, se ela ainda estiver de pé.
5. **Projeto já rodando no Studio** (ou em segundo plano): o `rodar_projeto` recusa. Não pare a execução do usuário sem
   pedir. O Studio recompila e recarrega a quente quando um arquivo é salvo: salve, chame `verificar_projeto`, teste
   com `enviar_chat`/`estado_do_jogo` e leia o resultado com `ler_logs`.
6. **Chat com uma chamada por vez**: se a sua ferramenta só faz uma chamada MCP de cada vez e o `rodar_projeto` só
   volta no fim, peça ao usuário para rodar o projeto no Studio (F5) e teste os comandos com `enviar_chat` + `ler_logs`.
7. **IA, memória e aprendizado**: sem o motor-llm aberto, cérebros caem no `Fallback` (aviso no log); isso é normal.
   `ler_memoria(personagem?)` mostra fatos, relações e lembranças gravados; `resumo_aprendizado(reflexo?)` mostra as
   decisões e o que os reflexos aprenderam.
8. Para enxergar o que o jogo informa, um componente de diagnóstico ajuda (arquivo-modelo abaixo); apague quando não
   precisar mais.

O que costuma aparecer e o que fazer:

| No log ou no diagnóstico | O que fazer |
| --- | --- |
| `MB0001`/`MB0002`/`MB0009` | Tipo de evento: copie de `listar_eventos` ou do [JOGO.md](../JOGO.md); pasta = tipo (`todos` = `*`) |
| `MB0003`/`MB0004`/`MB0007` | Componente na pasta errada, ou `await` numa ação síncrona (ver [nova-acao.md](nova-acao.md)) |
| `MB0008` | Perfil de IA que não está em `"ai".profiles` do manifesto |
| `MB0020` | O nativo do `"nativeRef"` não foi encontrado: peça ao usuário para conferir no Studio |
| `CapabilityMissingException` | O jogo não tem a capacidade: confira com `Capabilities.Has(...)` antes e avise no log |
| `ModBridgeUnavailableException` | A capacidade existe, mas o lado do jogo não está conectado agora (entre no mundo) |
| `ModBridgeNotFoundException` | A entidade sumiu ou o ID está errado: busque de novo e trate o caso |
| `ModBridgeTimeoutException` | O jogo não respondeu (pausado, menu aberto, travado) |
| `FAILED_PRECONDITION` com 2+ sessões | Duas sessões (ex.: mock e jogo): defina `"session"` no manifesto |
| `AiUnavailableException` | Motor-llm fechado: o `Fallback`/`...OrDefaultAsync` deve cobrir |

## Arquivo-modelo

`Conexoes/Diagnostico.cs`

```csharp
// Diagnostico — ao conectar, mostra no log o jogo, a versão e as capacidades da sessão; ao parar, o motivo.
// O rodar_projeto e o ler_logs mostram estas linhas: é o jeito mais rápido de saber o que o jogo oferece agora.
// Apague quando não precisar mais.

public sealed class Diagnostico : IConnectionHandler
{
    public Task OnConnectedAsync(ScriptContext ctx)
    {
        var s = ctx.Session;
        var vez = ctx.State.Increment("conexoes");
        ctx.Log.Info($"diagnóstico: {s.Game} {s.GameVersion} (sessão {s.Id}), conexão nº {vez}.");
        ctx.Log.Info($"capacidades ({s.Capabilities.Count}): {string.Join(", ", s.Capabilities.Names)}");
        return Task.CompletedTask;
    }

    public Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        // reason: "reload" (hot reload), "shutdown" (parou) ou "session-closed" (o jogo caiu).
        ctx.Log.Info($"diagnóstico: parou ({reason}).");
        return Task.CompletedTask;
    }
}
```

## Armadilhas

- Rodar no jogo antes de verificar: um erro de compilação mantém a versão anterior e parece que "nada mudou".
- Ver só o fim do log: o erro que importa costuma ser o primeiro. Leia com `ler_logs` desde o começo da execução.
- Concluir pelo mock: ele confirma que compila e carrega, não que o efeito no jogo está certo. Teste no jogo quando
  puder, e diga ao usuário o que não deu para testar.
- Laço de chat: um teste com `enviar_chat` que dispara uma resposta no chat pode virar laço se o handler não ignorar
  as próprias mensagens (ver [novo-evento.md](novo-evento.md)).
- Projeto vinculado a nativo: dá para testar normalmente, mas não para editar o código (peça "Tornar este projeto seu").
- Não mexa em `.state/` (estado, memória e aprendizado gravados) para "limpar" um teste sem pedir ao usuário.

## Como conferir

1. `verificar_projeto`: zero erros (avisos MB explicados ou corrigidos).
2. `rodar_projeto` com `mock = true`: as linhas `diagnóstico: mock ...` e `capacidades (...)`, sem erro de script.
3. No jogo: `rodar_projeto` e `estado_do_jogo` batem com o que o mod deveria fazer; comandos de chat testados com
   `enviar_chat`.
4. `ler_logs`: o comportamento esperado aparece; erros de script e exceções, nenhum. Relate ao usuário o que foi
   testado (mock, jogo) e o que ficou de fora.
