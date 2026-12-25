# Nova ação

Cria uma ação com nome, que qualquer parte do projeto chama (`ctx.Actions`) e que o Studio executa pelo botão
"Executar ação". Há dois tipos: síncrona (roda inteira na hora) e assíncrona (espera o jogo e pode durar vários ticks).

## Quando usar

- Uma operação reaproveitada por vários componentes (handler de chat, cérebro, script principal) ou que o usuário quer
  disparar pelo Studio.
- **Síncrona** (`ISyncAction`, pasta `Acoes/Sincronas/`): decisão instantânea, alternar um modo, ajustar estado,
  disparar um comando sem precisar da resposta. Roda dentro do tick de quem chamou; comandos ao jogo saem com
  `ctx.Fire(...)` (sem `await`).
- **Assíncrona** (`IAsyncAction`, pasta `Acoes/Assincronas/`): sequências que esperam o jogo ("anda até lá **e
  depois** fala"), patrulhas, ondas de inimigos. Pode dar `await` e é cancelável pelo `ct`.
- Na dúvida: precisa de `await`, de esperar tempo ou de ler a resposta do jogo? Assíncrona. Senão, síncrona.

## Passos

1. Escolha o nome da ação (minúsculas com hífen, ex.: `mudar-clima`): é a chave em `ctx.Actions.Run("mudar-clima")`.
   Ele tem que ser único no projeto.
2. Crie o arquivo na pasta do tipo: `Acoes/Sincronas/<Classe>.cs` ou `Acoes/Assincronas/<Classe>.cs`.
3. Classe `public sealed` com `[Action("nome", Description = "...")]` e a interface:
   - síncrona: `ISyncAction` → `void Run(ScriptContext ctx, ActionArgs args)`;
   - assíncrona: `IAsyncAction` → `Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)`.
4. Argumentos: `args.Get("chave", padrao)` (converte números, textos, bools, enums; devolve o padrão se faltar ou não
   converter) ou `args.TryGet<T>("chave", out var v)`. No Studio, os argumentos são um objeto JSON
   (`{"clima": "thunder"}`).
5. Concorrência (o que fazer se chamarem de novo enquanto roda), em `Concurrency = ActionConcurrency.X`: `Replace`
   (padrão; na assíncrona cancela a anterior e começa a nova), `Queue`, `Parallel` ou `Skip`.
6. Na assíncrona, passe o `ct` da ação para toda chamada do SDK e todo `Task.Delay`. Na síncrona, use
   `ctx.CancellationToken` dentro do `ctx.Fire`.
7. Chame a ação de onde precisar:

```csharp
ctx.Actions.Run("mudar-clima", ActionArgs.Of(("clima", WeatherKinds.Thunder)));   // síncrona: roda agora
ctx.Actions.Run("chamar-npc");                                                      // assíncrona: começa em segundo plano
await ctx.Actions.RunAsync("chamar-npc", ActionArgs.Of(("fala", "Oi!")), ct);       // espera terminar (só em código async)
if (ctx.Actions.IsRunning("chamar-npc")) ctx.Actions.Cancel("chamar-npc");
```

Nada vai no manifesto. Também existem `ctx.Actions.Contains(nome)` e `ctx.Actions.List()`. Assinaturas:
[.modbridge/ai/REFERENCIA-API.md](../REFERENCIA-API.md).

## Arquivo-modelo

`Acoes/Sincronas/MudarClima.cs`

```csharp
// MudarClima — ação síncrona "mudar-clima": roda inteira na hora, dentro do tick de quem chamou.
// Não espera o jogo: o comando sai com ctx.Fire (sem await); se o jogo recusar, o erro vai para o log.
// Argumento opcional "clima": clear, rain ou thunder (WeatherKinds); padrão rain.

[Action("mudar-clima", Description = "Muda o clima do mundo (argumento \"clima\": clear, rain ou thunder).")]
public sealed class MudarClima : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldWeather))
        {
            ctx.Log.Warn("a sessão não tem world.weather: não dá para mudar o clima.");
            return;
        }

        var clima = args.Get("clima", WeatherKinds.Rain);
        ctx.State.Set("ultimoClima", clima);
        ctx.Log.Info($"clima → {clima}.");
        ctx.Fire(() => ctx.Session.World.SetWeatherAsync(clima, TimeSpan.FromMinutes(5), ct: ctx.CancellationToken), "mudar o clima");
    }
}
```

`Acoes/Assincronas/ChamarNpc.cs`

```csharp
// ChamarNpc — ação assíncrona "chamar-npc": traz o NPC mais perto até o jogador e, quando ele chega, faz ele falar.
// Cada espera é um await com o ct: cancela na hora por ctx.Actions.Cancel("chamar-npc"), por outra chamada
// (Concurrency = Replace), na recarga ou ao parar o projeto. Argumentos opcionais: "raio" (24) e "fala" ("Cheguei!").

[Action("chamar-npc", Description = "Traz o NPC mais perto até o jogador e faz ele falar ao chegar.",
    Concurrency = ActionConcurrency.Replace)]
public sealed class ChamarNpc : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.PlayerQuery, CapabilityNames.NpcQuery, CapabilityNames.NpcMoveTo))
        {
            ctx.Log.Warn("a sessão não tem player.query, npc.query e npc.move_to: não dá para chamar um NPC.");
            return;
        }

        var raio = args.Get("raio", 24.0);
        var fala = args.Get("fala", "Cheguei!");
        try
        {
            var jogador = await ctx.Session.Player.GetLocalAsync(ct);
            var npcs = await ctx.Session.Npcs.ListAsync(near: jogador.Position, radius: raio, ct: ct);
            var npc = npcs.Where(n => n.Alive && !n.IsHostile).OrderBy(n => n.DistanceTo(jogador)).FirstOrDefault();
            if (npc is null)
            {
                ctx.Log.Info($"nenhum NPC a até {raio:0} m.");
                return;
            }

            await ctx.Session.Npcs.MoveToAsync(npc.Id, jogador.Position, stopDistance: 2, ct: ct);
            for (var i = 0; i < 30; i++) // espera chegar: até 15 s, olhando a cada meio segundo
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                var agora = await ctx.Session.Npcs.TryGetAsync(npc.Id, ct);
                if (agora is null)
                {
                    ctx.Log.Warn("o NPC sumiu no caminho.");
                    return;
                }

                if (agora.DistanceTo(jogador.Position) <= 3)
                {
                    break;
                }
            }

            if (caps.Has(CapabilityNames.NpcSay))
            {
                await ctx.Session.Npcs.SayAsync(npc.Id, fala, ct: ct);
            }

            ctx.Log.Info($"{npc.Describe()} atendeu (chamada nº {ctx.State.Increment("chamadas")}).");
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para chamar o NPC: {ex.Message}");
        }
    }
}
```

## Armadilhas

- `MB0003`: ação na pasta errada (`ISyncAction` fora de `Acoes/Sincronas/`, `IAsyncAction` fora de `Acoes/Assincronas/`).
- `MB0004`: `await`, `.Result`, `.Wait()` ou `GetAwaiter().GetResult()` numa ação síncrona. Use `ctx.Fire(...)` ou
  transforme em assíncrona.
- `MB0005` (erro): duas `[Action]` com o mesmo nome no projeto.
- `MB0006`: classe sem `[Action]`, abstrata ou não pública: o runtime ignora.
- `ctx.Actions.Run` não espera nem devolve resultado. Para esperar uma assíncrona, `await ctx.Actions.RunAsync(...)`.
- Cancelamento (`Replace`, `Cancel`, recarga, parada) não é erro: não engula `OperationCanceledException` num
  `catch (Exception)` genérico, e não continue o laço depois dele.
- O estado de cada ação (`ctx.State`) é dela; para dividir dados entre componentes, use uma classe em `Compartilhado/`
  (campos estáticos zeram a cada recarga) ou guarde só IDs e números no `ctx.State`.

## Como conferir

1. `verificar_projeto`: sem erros e sem `MB0003`/`MB0004`/`MB0005`.
2. `rodar_projeto` com `mock = true`: carrega sem erros. Para executar a ação, chame-a de um handler ou do principal
   (ou peça ao usuário o botão "Executar ação" do Studio, com os argumentos em JSON).
3. No jogo (`rodar_projeto` ou o projeto rodando no Studio), dispare a ação (ex.: por um comando de chat com
   `enviar_chat`, ver [novo-evento.md](novo-evento.md)) e confira com `estado_do_jogo` (o NPC chegou?).
4. `ler_logs`: `clima → rain.` ou `... atendeu (chamada nº 1).`; sem a capacidade, o aviso correspondente. Mais em
   [testar-projeto.md](testar-projeto.md).
