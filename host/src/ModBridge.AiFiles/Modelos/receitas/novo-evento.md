# Novo evento

Cria uma classe que reage a um tipo de evento do jogo (chat, dano, morte, clique no companheiro...). O ModBridge chama
o `HandleAsync` dela uma vez para cada evento desse tipo que chegar.

## Quando usar

- O mod precisa reagir a algo que o jogo avisa: alguém escreveu no chat, uma entidade levou dano ou morreu, o jogador
  clicou no companheiro, o companheiro terminou uma tarefa, um som tocou.
- Para o que roda o tempo todo (a cada tick ou a cada X segundos), use um script principal em `Principal/`
  (`IModScript`/`ModScript`, ver [.modbridge/ai/GUIA.md](../GUIA.md)). Para uma operação com nome que outras partes
  chamam, veja [nova-acao.md](nova-acao.md).

## Passos

1. Ache o tipo exato do evento: ferramenta MCP `listar_eventos` (com o jogo conectado, mostra o que ele manda de
   verdade) ou o catálogo em [.modbridge/ai/JOGO.md](../JOGO.md). Anote da linha: a **capacidade** exigida (ex.:
   `player.chat` precisa de `events.entity`; `companion.interact` de `events.companion`; `sound.played` de
   `perception.hearing`), o que vem em `source`, em `target` e as chaves de `data`.
2. Confira se o jogo do projeto tem essa capacidade: `listar_capacidades` (ou a seção de capacidades do JOGO.md). Sem
   ela o evento nunca chega; avise o usuário em vez de escrever um handler que nunca roda.
3. Crie a pasta `Eventos/<tipo>/` com o tipo exato no nome (ex.: `Eventos/player.chat/`). Curinga: a palavra `todos`
   no lugar do `*` (o Windows não aceita `*` em nome de pasta): `Eventos/entity.todos/` com `[OnEvent("entity.*")]`;
   `Eventos/todos/` com `[OnEvent("*")]`.
4. Crie `Eventos/<tipo>/<NomeDaClasse>.cs`: uma classe `public sealed`, com construtor público sem parâmetros (o
   padrão), o atributo `[OnEvent("<tipo>")]` e a interface `IEventHandler`
   (`Task HandleAsync(ScriptContext ctx, GameEvent e)`). Uma classe por arquivo; o nome do arquivo = o da classe.
5. Leia o evento com os ajudantes do `GameEvent`: `e.SourceId`, `e.TargetId`, `e.GetString("chave")`,
   `e.GetDouble(...)`, `e.GetLong(...)`, `e.GetBool(...)`, `e.GetStringList(...)` e `e.Is("tipo")` (aceita curinga).
   As constantes dos tipos ficam em `EventTypes` (ex.: `EventTypes.PlayerChat`, `EventTypes.EntityDamaged`).
6. Antes de mandar algo ao jogo, confira a capacidade do comando
   (`ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat)`) e passe `ctx.CancellationToken` em toda chamada do SDK.
7. Opcional: filtro por entidade com `[OnEvent("companion.interact", EntityId = "...")]` (casa com `source` ou
   `target`); vários `[OnEvent]` na mesma classe são permitidos.

Nada vai no manifesto: o runtime acha o handler pelo atributo. Os usings comuns (`ModBridge.Sdk`, `ModBridge.Scripting`,
`System.Linq`, `System.Threading.Tasks`...) já são globais. Assinaturas exatas: [.modbridge/ai/REFERENCIA-API.md](../REFERENCIA-API.md).

## Arquivo-modelo

`Eventos/player.chat/ResponderOi.cs`

```csharp
// ResponderOi — reage ao chat: quando alguém escreve "oi", conta e responde.
//
// player.chat (capacidade events.entity): e.SourceId = quem escreveu; data "message" = o texto.
// A resposta sai pelo chat do jogador (capacidade player.chat) e volta como outro evento player.chat: por isso ela
// leva o prefixo [mod] e as mensagens com esse prefixo são ignoradas (senão o handler responderia a si mesmo).

[OnEvent("player.chat")]
public sealed class ResponderOi : IEventHandler
{
    private const string Prefixo = "[mod]";

    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var texto = e.GetString("message")?.Trim() ?? string.Empty;
        if (texto.StartsWith(Prefixo, StringComparison.Ordinal) ||
            !texto.Equals("oi", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // ctx.State sobrevive ao hot reload (os campos da classe, não).
        var vezes = ctx.State.Increment("ois");
        ctx.Log.Info($"{e.SourceId} disse oi ({vezes}ª vez).");

        if (!ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            return; // sem player.chat: fica só no log
        }

        try
        {
            await ctx.Session.Player.ChatAsync($"{Prefixo} Oi! Já são {vezes} ois.", ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            // Ex.: o jogador ainda não entrou no mundo. Não é erro do projeto: só avisa.
            ctx.Log.Warn($"não deu para responder no chat: {ex.Message}");
        }
    }
}
```

## Armadilhas

- `MB0001`: a pasta e o atributo precisam bater (`Eventos/player.chat/` com `[OnEvent("player.chat")]`; `todos` na
  pasta = `*` no atributo).
- `MB0002`: tipo fora do catálogo (erro de digitação, ex.: `player.message`): o handler nunca roda.
- `MB0006`: classe sem `[OnEvent]`, abstrata ou não pública: o runtime ignora a classe.
- Laço: responder no chat gera outro `player.chat`. Marque as suas mensagens (prefixo) e ignore-as.
- Nunca bloqueie: nada de `.Result`, `.Wait()`, `GetAwaiter().GetResult()` ou `Thread.Sleep`. Cada classe recebe um
  evento de cada vez (fila própria); trabalho longo vai para uma ação assíncrona (`ctx.Actions.Run("nome")`).
- Eventos podem se perder ou chegar de novo, e o código pode recarregar no meio: escreva o handler para poder rodar de
  novo sem estragar nada (confira o estado do jogo antes de agir, guarde marcos em `ctx.State`).
- O jogo pode recusar (entidade sumiu, capacidade ausente, jogo pausado): trate `ModBridgeException` com um aviso no
  log. Um erro sem tratamento vai para o log e não derruba o projeto, mas aquele evento se perde.
- Nomes de um jogo só (ex.: `minecraft:zombie`) ficam dentro de um `if (ctx.Session.Game == "minecraft")` ou em
  parâmetros, para o projeto continuar rodando no jogo simulado (mock).

## Como conferir

1. `verificar_projeto`: sem erros, e sem `MB0001`/`MB0002` no arquivo novo.
2. `rodar_projeto` com `mock = true`: compila e carrega sem erros no log. O jogo simulado pode não gerar esse evento
   sozinho; a resposta lista os eventos vistos.
3. No jogo: `rodar_projeto` (ou o projeto rodando no Studio) e provoque o evento. Para chat: `enviar_chat("oi")`.
4. `ler_logs`: deve aparecer `... disse oi (1ª vez).` e, com `player.chat`, a resposta `[mod] Oi! Já são 1 ois.` no
   chat do jogo. O passo a passo completo está em [testar-projeto.md](testar-projeto.md).
