# Novo cérebro (IA local)

Cria um cérebro: um componente que, a cada ciclo, percebe o jogo, pede uma decisão à IA local (motor-llm, roda nesta
máquina) e age. O ModBridge roda o ciclo sozinho; sem o motor, vale a decisão reserva (`Fallback`).

## Quando usar

- Decisões que pedem "bom senso" ou linguagem: conversar, escolher a próxima tarefa, avaliar o perigo pela tela.
- Ritmo de segundos (o modelo demora). Para reagir em milissegundos e aprender com o resultado, veja
  [novo-reflexo.md](novo-reflexo.md). Para uma pergunta avulsa dentro de um handler, basta `ctx.Ai().AskOrDefaultAsync(...)`
  ou `ctx.Ai().DecideAsync<T>(...)` (ver [.modbridge/ai/GUIA.md](../GUIA.md)).

## Passos

1. Declare os perfis de IA na seção `"ai"` do `modbridge.project.json` (modelo de cada perfil e `defaultProfile`).
   Sem a seção, só existe o perfil `padrao` (o modelo padrão do motor). Use os modelos que o usuário tem no motor-llm;
   na dúvida, pergunte.
2. Crie `Cerebros/<Classe>.cs` com `[Brain("nome", ...)]` e a base:
   - `Brain<TDecisao>`: decisão **tipada** (o modelo só pode responder JSON no formato do record; enums viram listas
     de opções). Melhor para modelos pequenos.
   - `Brain` (= `Brain<string>`): texto livre e **ferramentas de jogo** (`Tools`).
3. Propriedades do atributo: `EveryMs` (ritmo, padrão 3000; `0` = só por evento ou à mão), `WakeOn` (eventos que
   disparam um ciclo na hora; aceita curinga), `Profile` (perfil do manifesto; nulo = o padrão), `DryRun` (decide e
   registra sem agir), `StartEnabled`, `MaxCallsPerMinute`, `Description`.
4. Escreva os membros: `Perceive(Perception p, BrainCycle cycle)` (obrigatório: `p.Context(...)`, `p.Screen()`,
   `p.Note(rotulo, texto)`, `p.Facts(obj)`, `p.Conversation()`, `p.Prompt(...)`, `p.Vote(...)`, `p.Skip()`);
   `ActAsync(decisao, ctx, cycle, ct)` (obrigatório: age); `SystemPrompt`; `Fallback(ctx, cycle, erro)` (sem IA;
   nulo = não age); e, se precisar, `ShouldThink`, `ShouldWake(ctx, e)` (filtra os eventos do `WakeOn`),
   `OnStartAsync`, `OnStopAsync` e `Tools(ctx)`.
5. Ferramentas (só com `Brain` de texto): `protected override GameToolset? Tools(ScriptContext ctx) =>
   GameToolset.ForCompanion(ctx.Session, id)` (também `ForNpc`, `ForPlayer`, `Empty`; `.Except("atacar")`;
   `.WithMemory(ctx.Memory("Lia"))` dá à IA as ferramentas de memória). No `SystemPrompt`, peça para CHAMAR a
   ferramenta, não só dizer que vai fazer.
6. Controle por script: `ctx.Brains.Start/Stop/Wake("nome", "motivo")`, `SetDryRun("nome", false)`, `IsRunning`.

## Arquivo-modelo

Trecho do `modbridge.project.json` (troque os modelos pelos que o motor-llm do usuário tem):

```json
"ai": {
  "defaultProfile": "rapido",
  "profiles": {
    "rapido": { "model": "Qwen3.5-0.8B", "maxTokens": 80, "temperature": 0 },
    "visao": { "model": "gemma-4-E2B-it", "maxTokens": 120, "imageTokens": 140 }
  }
}
```

`Cerebros/Sentinela.cs`

```csharp
// Sentinela — cérebro de IA local: a cada 4 s (e na hora em que alguém leva dano) olha o contexto do jogo, decide o
// nível de perigo e, se for perigo, avisa no chat. Brain<Decisao> = decisão tipada: ActAsync recebe o objeto pronto.
// Sem o motor-llm (fechado, erro, tempo esgotado) vale o Fallback. Os ciclos aparecem no Studio: painel IA → Cérebros.

[Brain("sentinela", EveryMs = 4000, WakeOn = ["entity.damaged"], Profile = "rapido",
    Description = "Olha os arredores e avisa o jogador quando vê perigo.")]
public sealed class Sentinela : Brain<Sentinela.Decisao>
{
    public enum Nivel
    {
        Calmo,
        Atencao,
        Perigo,
    }

    /// <summary>O JSON que o modelo escreve: {"nivel": "Perigo", "fala": "Zumbi atrás de você!"}.</summary>
    public sealed record Decisao(Nivel Nivel, string Fala);

    protected override string SystemPrompt =>
        "Você vigia o jogador num jogo. Diga o nível de perigo e uma fala curta em português, sem emojis.";

    // Sem jogador na sessão não há o que vigiar: o ciclo é pulado.
    protected override bool ShouldThink(ScriptContext ctx, BrainCycle cycle) =>
        ctx.Session.Capabilities.Has(CapabilityNames.PlayerQuery);

    protected override void Perceive(Perception p, BrainCycle cycle) =>
        p.Context(GameContext.Player | GameContext.Nearby | GameContext.RecentEvents)
            .Prompt(cycle.Trigger.Kind == BrainTriggerKinds.Event
                ? "Alguém levou dano agora. Qual o nível de perigo para o jogador?"
                : "Qual o nível de perigo para o jogador agora?");

    protected override async Task ActAsync(Decisao d, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        ctx.Log.Info($"sentinela: {d.Nivel} ({d.Fala})");
        if (d.Nivel != Nivel.Perigo || string.IsNullOrWhiteSpace(d.Fala) ||
            !ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            return;
        }

        try
        {
            await ctx.Session.Player.ChatAsync($"[sentinela] {d.Fala.Trim()}", ct: ct);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"a sentinela não conseguiu avisar: {ex.Message}");
        }
    }

    // Sem IA: depois de um dano, um aviso por regra; no timer, nulo = não age neste ciclo.
    protected override Decisao? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) =>
        cycle.Trigger.Kind == BrainTriggerKinds.Event ? new Decisao(Nivel.Atencao, "Cuidado, alguém se machucou por perto.") : null;
}
```

## Armadilhas

- `MB0007`: cérebro fora de `Cerebros/`. `MB0005` (erro): dois `[Brain]` com o mesmo nome. `MB0006`: `[Brain]` numa
  classe que não deriva de `Brain<T>`, ou cérebro abstrato/não público.
- `MB0008`: perfil desconhecido em `Profile = "x"`, `ctx.Ai("x")` ou `p.Profile("x")`: declare-o em `"ai".profiles`.
- `MB0009`: `WakeOn` com tipo de evento fora do catálogo (`listar_eventos`).
- `MB0010`: `Tools` num cérebro com decisão tipada: as ferramentas são ignoradas. Use `Brain` (texto) para ferramentas.
- O motor é opcional: o projeto tem que funcionar sem ele. Sempre escreva um `Fallback` sensato (ou nulo de propósito).
- `WakeOn = ["entity.damaged"]` acorda com o dano de QUALQUER entidade: filtre em `ShouldWake` (ex.:
  `e.TargetId == idDoJogador`), senão bichos levando dano interrompem a IA o tempo todo.
- Sem fila: estímulo que chega durante um ciclo vira "pendente" (um só) e evento de `WakeOn` enquanto a IA pensa
  cancela a chamada. Não conte com um ciclo por evento.
- Decisão tipada: prefira enums e campos curtos; modelos pequenos erram texto livre longo. `p.Screen()` só com perfil
  que enxerga imagem. Na votação (`p.Vote(...)`), só campos de opções (texto livre quase nunca empata).
- Não chame o nome da propriedade de `System`: é `SystemPrompt` (o outro esconderia o namespace `System`).

## Como conferir

1. `verificar_projeto`: sem erros e sem `MB0007`–`MB0010`.
2. `rodar_projeto` com `mock = true`: com o motor fechado, os ciclos caem no `Fallback` (aviso no log no máximo 1 por
   minuto); com o motor aberto, aparecem as linhas `sentinela: ...`.
3. No jogo: `rodar_projeto` (ou o Studio), provoque o gatilho (leve dano perto de um monstro) e veja `estado_do_jogo`.
4. `ler_logs`: `sentinela: Perigo (...)` e o aviso `[sentinela] ...` no chat. Se nada aparece, procure
   `AiUnavailableException` (motor fechado), `AiNotSupportedException` (modelo sem JSON/imagem) ou `rateLimited`.
   Mais em [testar-projeto.md](testar-projeto.md).
