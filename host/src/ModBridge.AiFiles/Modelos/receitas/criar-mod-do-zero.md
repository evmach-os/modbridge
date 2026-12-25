# Criar um mod do zero

Leva um pedido do usuário ("quero que...") até o projeto rodando: entender o pedido, conferir o que o jogo oferece,
escolher os componentes, criar arquivo por arquivo nas pastas certas, verificar, rodar e ajustar.

## Quando usar

- O usuário descreve um comportamento novo e o projeto está vazio ou quase vazio.
- Uma mudança grande que mexe em vários componentes. Para uma peça só, vá direto à receita dela (lista no passo 4).

## Passos

1. **Entenda o pedido.** Anote: o que acontece, quando (gatilho: chat, dano, clique, tempo, conexão), com quem (jogador,
   NPC, companheiro, mundo), se precisa de IA local, se precisa lembrar entre sessões e se o usuário quer ajustar algo
   sem código. Pergunte o que estiver ambíguo antes de escrever código.
2. **Veja o projeto.** `info_projeto` (jogo, componentes por pasta, se já roda no Studio) e o `modbridge.project.json`.
   - **Vinculado a um nativo** (`"nativeRef": "<id>"` no manifesto): o código é do nativo (fica na pasta do app, só
     leitura, e atualiza com o ModBridge); esta pasta só tem o manifesto. **Não crie nem edite `.cs` aqui.** Para mudar
     o código, o usuário precisa escolher **"Tornar este projeto seu"** no Studio (faixa do nativo no Explorador, ou a
     pergunta que aparece ao editar): os arquivos e o estado são copiados para o projeto, `"nativeRef"` vira
     `"nativeOrigin"` e o projeto deixa de atualizar sozinho. Sem isso, só dá para ajustar as opções
     (`"optionValues"`, ver [opcoes.md](opcoes.md)). Explique isso ao usuário e espere a decisão dele.
3. **Confira o jogo.** `listar_capacidades` e `listar_eventos` (ou [.modbridge/ai/JOGO.md](../JOGO.md)): o que o pedido
   usa existe neste jogo? Se faltar uma capacidade, diga ao usuário o que não dá para fazer e planeje um aviso no log
   em vez de erro. Leia [.modbridge/ai/GUIA.md](../GUIA.md) se ainda não leu.
4. **Escolha os componentes** (um por arquivo, cada um na sua pasta):

| O pedido fala de... | Componente | Onde | Receita |
| --- | --- | --- | --- |
| reagir a algo que o jogo avisa (chat, dano, clique) | handler de evento | `Eventos/<tipo>/` | [novo-evento.md](novo-evento.md) |
| uma operação com nome, instantânea | ação síncrona | `Acoes/Sincronas/` | [nova-acao.md](nova-acao.md) |
| uma sequência que espera o jogo (ir e depois falar) | ação assíncrona | `Acoes/Assincronas/` | [nova-acao.md](nova-acao.md) |
| algo que roda sempre, a cada X segundos | script principal (`ModScript`) | `Principal/` | [GUIA.md](../GUIA.md) |
| preparar quando o jogo conecta (criar o companheiro) | conexão (`IConnectionHandler`) | `Conexoes/` | [GUIA.md](../GUIA.md) |
| a IA decide ou conversa | cérebro | `Cerebros/` | [novo-cerebro.md](novo-cerebro.md) |
| reação em milissegundos que aprende | reflexo | `Reflexos/` | [novo-reflexo.md](novo-reflexo.md) |
| lembrar entre sessões | memória (`ctx.Memory`) | onde for usada | [memoria.md](memoria.md) |
| o usuário ajusta sem código | opções (`"options"`) | manifesto | [opcoes.md](opcoes.md) |
| código usado por vários componentes | helpers e tipos | `Compartilhado/` | [GUIA.md](../GUIA.md) |

5. **Escreva arquivo por arquivo.** Primeiro o `Compartilhado/` (tipos e constantes), depois ações, eventos, cérebros.
   Uma classe `public sealed` por arquivo, com o nome do arquivo. Use só membros que existem na
   [.modbridge/ai/REFERENCIA-API.md](../REFERENCIA-API.md). Confira capacidades antes de usar algo opcional e passe
   o `CancellationToken` em toda chamada ao jogo. Atualize `name` e `description` do manifesto para o que o mod faz.
6. **Verifique a cada passo.** `verificar_projeto` depois de cada arquivo (ou de um grupo pequeno); corrija até zerar.
7. **Rode.** `rodar_projeto` com `mock = true`, depois no jogo; teste comandos com `enviar_chat`, confira com
   `estado_do_jogo` e `ler_logs` (detalhes em [testar-projeto.md](testar-projeto.md)). Ajuste e repita.
8. **Entregue.** Conte ao usuário o que foi criado (arquivos e pastas), como usar (comandos de chat, ações no Studio,
   opções no painel), o que foi testado (mock, jogo) e o que ficou de fora.

## Arquivo-modelo

Pedido: "quando eu escrever !dia ou !noite no chat, muda a hora do mundo". Gatilho = `player.chat` (evento); a
mudança = ação síncrona (instantânea, chamável também pelo Studio). Manifesto de um projeto novo:

```json
{
  "formatVersion": 1,
  "name": "Dia e noite no chat",
  "description": "!dia e !noite no chat mudam a hora do mundo.",
  "sdkVersion": "0.1",
  "tickMs": 50,
  "session": ""
}
```

`Eventos/player.chat/ComandosDoChat.cs`

```csharp
// ComandosDoChat — "!dia" e "!noite" no chat chamam a ação virar-dia. Mensagens sem "!" são ignoradas.
// A hora é em ms desde o início do dia; a duração do dia depende do jogo (no Minecraft, 1 200 000 ms = 20 min).

[OnEvent("player.chat")]
public sealed class ComandosDoChat : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var texto = (e.GetString("message") ?? string.Empty).Trim().ToLowerInvariant();
        switch (texto)
        {
            case "!dia":
                ctx.Actions.Run("virar-dia", ActionArgs.Of(("hora", 300_000L)));   // meio-dia no Minecraft
                break;
            case "!noite":
                ctx.Actions.Run("virar-dia", ActionArgs.Of(("hora", 900_000L)));   // meia-noite no Minecraft
                break;
        }

        return Task.CompletedTask;
    }
}
```

`Acoes/Sincronas/VirarDia.cs`

```csharp
// VirarDia — ação síncrona "virar-dia": muda a hora do mundo sem esperar a resposta do jogo (ctx.Fire).

[Action("virar-dia", Description = "Muda a hora do mundo (argumento \"hora\": ms desde o início do dia).")]
public sealed class VirarDia : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldTime))
        {
            ctx.Log.Warn("este jogo não tem world.time: não dá para mudar a hora.");
            return;
        }

        var hora = args.Get("hora", 300_000L);
        ctx.Log.Info($"hora → {hora} ms (mudança nº {ctx.State.Increment("mudancas")}).");
        ctx.Fire(() => ctx.Session.World.SetTimeAsync(hora, ct: ctx.CancellationToken), "mudar a hora");
    }
}
```

## Armadilhas

- Escrever tudo de uma vez e verificar só no fim: os erros se acumulam. Verifique arquivo por arquivo.
- Inventar membros da API: tudo que não está na REFERENCIA-API.md não existe nesta versão.
- Componente na pasta errada ou sem o atributo: o runtime ignora ou o Studio avisa (`MB0001`–`MB0010`).
- Bloquear o tick (`.Result`, `.Wait()`, `Thread.Sleep`) ou usar `await` numa ação síncrona.
- Nomes de um jogo só (`minecraft:...`) no caminho principal: o projeto deve rodar no mock sem erro.
- Projeto vinculado a nativo: criar `.cs` na pasta não muda o mod; primeiro "Tornar este projeto seu" (decisão do usuário).
- Não mexa em `.state/` (estado, memória, aprendizado do usuário) nem em `.modbridge/ai/` (gerado pelo ModBridge).

## Como conferir

1. `verificar_projeto`: zero erros e nenhum aviso MB sem explicação.
2. `rodar_projeto` com `mock = true`: carrega sem erro de script.
3. No jogo: `enviar_chat("!noite")` (o céu escurece; peça ao usuário para confirmar) e `enviar_chat("!dia")` volta.
4. `ler_logs`: `hora → 900000 ms (mudança nº 1).` e `hora → 300000 ms (mudança nº 2).`; sem `world.time`, o aviso.
