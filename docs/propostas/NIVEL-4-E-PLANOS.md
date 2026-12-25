# Nível 4 "Refletir" e Planos — proposta aprovada (implementação)

> Decisões do usuário (20/12/2026): ações complexas viram **planos híbridos** (habilidades simples no mod, sequência no
> ModBridge, visível/editável no Studio; o `obtain` do mod fica como atalho/reserva). O nível 4 roda **5 s depois de
> aceitar uma ordem**, quando um **passo para (~15 s) ou falha**, **a cada ~60 s** em tarefa longa e **depois de cada
> luta**. Pode **mudar o caminho sozinho avisando** no chat; **mudar o objetivo** pedido só **perguntando**. Ajustes de
> pesos pela IA = **sugestões** para aprovar no Studio. Esta seção 9 é a fonte da verdade entre as frentes.

| Nível | Quando | Faz |
|---|---|---|
| 1 Reflexo | todo tique | reage (pesos) |
| 2 Escolher | situação mudou | tática (motor) |
| 3 Deliberar | pedido/conversa | entende e **monta um plano** (receita pronta ou composto pela IA) |
| **4 Refletir** | gatilhos acima | confere se o plano está dando certo e decide: **seguir, reforçar, ajustar, replanejar, desistir** ou **perguntar**; grava **lições** |

## 9. Contratos (namespace `ModBridge.Scripting`, pasta `host/src/ModBridge.Scripting/Plans/`)

### 9.1 Planos

```csharp
public sealed record PlanStep(
    string Id,                                    // "picareta_madeira" (único no plano)
    string Skill,                                 // habilidade registrada: "obter", "fabricar", "minerar", ...
    IReadOnlyDictionary<string, object?> Args,    // argumentos da habilidade (nomes pt-BR, como as ferramentas da IA)
    string Description,                           // pt-BR, curto: "Fazer uma picareta de madeira"
    IReadOnlyList<string>? SkipIf = null,         // condições (E): todas verdadeiras → pula ("tem:stone_pickaxe")
    IReadOnlyList<string>? DoneWhen = null,       // sucesso extra além do resultado da habilidade ("tem:raw_iron>=3")
    TimeSpan? Timeout = null,                     // padrão 5 min
    IReadOnlyList<PlanStep>? Alternatives = null); // se falhar: tenta estas, em ordem

public sealed record Plan(
    string Id,              // "obter_ferro#3"
    string Goal,            // pt-BR: "Conseguir 3 de ferro"
    IReadOnlyList<PlanStep> Steps,
    string Origin,          // "receita" | "ia" | "reflexao"
    string? Recipe = null); // nome da receita de origem

public sealed record SkillResult(bool Success, string? Reason = null, IReadOnlyDictionary<string, object?>? Data = null);

public interface ISkillContext
{
    ScriptContext Ctx { get; }
    PlanRun Run { get; }
    PlanStep Step { get; }
    void Report(string detail, double? progress = null); // andamento (zera o relógio de "parado")
}

public interface IPlans   // ctx.Plans
{
    void RegisterSkill(string name, string description, Func<ISkillContext, ActionArgs, CancellationToken, Task<SkillResult>> run);
    void RegisterCondition(string name, Func<ScriptContext, string? arg, bool> test);  // "tem" → test(ctx, "stone_pickaxe>=1")
    void RegisterRecipe(string name, string description, Func<ScriptContext, ActionArgs, Plan> build);
    IReadOnlyList<SkillInfo> Skills { get; }     // nome + descrição (vão para a IA compor planos)
    IReadOnlyList<RecipeInfo> Recipes { get; }
    PlanRun Start(string agent, Plan plan, PlanStartOptions? options = null); // um plano ativo por agente (o novo cancela o velho)
    PlanRun? Active(string agent);
    event Action<PlanEvent>? Changed;            // passo começou/terminou/falhou/parado, revisão, fim
}

public sealed record PlanStartOptions(string? Order = null, string? OrderFrom = null, string? Said = null, bool Reflect = true);

public sealed class PlanRun
{
    public string RunId { get; }
    public string Agent { get; }
    public Plan Plan { get; }                    // o atual (muda na revisão)
    public int CurrentIndex { get; }
    public PlanStatus Status { get; }            // Running | Succeeded | Failed | Cancelled | WaitingAnswer
    public string? Order { get; }                // o pedido original (texto) e de quem
    public IReadOnlyList<PlanStepRecord> History { get; }   // passos feitos: status, tempo, motivo, alternativa usada
    public IReadOnlyList<PlanRevision> Revisions { get; }   // o que o nível 4 mudou e por quê
    public Task<PlanStatus> Completion { get; }
    public void Revise(Plan newPlan, string reason, string? said);   // troca os passos restantes (mantém o histórico)
    public void Adjust(string stepId, IReadOnlyDictionary<string, object?> args, string reason, string? said);
    public void Cancel(string reason);
}
```

- **Condições** (strings): `nome:arg` ou `nome`; a lista é E. Nomes que todo projeto do Minecraft registra (nos nativos):
  `tem:<item>[>=n]` (mochila/mão), `perto_do_dono`, `noite`, `dia`, `vida>=<pct>`. Condição desconhecida = falsa + log.
- **Runner:** sequencial; para cada passo: `SkipIf` → pula; roda a habilidade com timeout; `DoneWhen` confere; falha →
  alternativas em ordem; todas falharam → `Failed` (e o nível 4 é chamado antes de desistir, se ligado — **sem parar o
  agente**, veja "pensar enquanto age" em 9.2). **Parado** = sem `Report` nem fim por 15 s → evento `Stalled` (não
  cancela; o nível 4 decide). Cancelar a ação do projeto cancela o passo (o projeto manda o jogo parar).
- **Receitas em JSON** (editáveis no Studio): `Planos/*.json` no projeto (`{ "receita": "fazer_tochas", "descricao":
  "...", "objetivo": "Fazer {quantidade} tochas", "passos": [ { "id", "habilidade", "args", "descricao", "pular_se":
  [...], "pronto_quando": [...], "prazo_s", "alternativas": [...] } ] }`, com `{arg}` substituído pelos `ActionArgs`).
  Receitas em código e em JSON coexistem (JSON com o mesmo nome vence). No nativo vinculado, as JSON do nativo são só
  leitura (editar = "tornar seu").
- **Persistência:** histórico das últimas 50 execuções em `.state/planos/historico.jsonl` (para o Studio).

### 9.2 Nível 4 (Refletir)

```csharp
public sealed record ReflectionOptions
{
    public TimeSpan AfterOrder { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan StallAfter { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan LongTaskEvery { get; init; } = TimeSpan.FromSeconds(60);
    public bool AfterFight { get; init; } = true;
    public string? Profile { get; init; }          // perfil de IA (nulo = o do cérebro)
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromSeconds(5);
    public bool ThinkWhileActing { get; init; } = true; // pensar enquanto age (false = o modo antigo: o passo espera)
    public bool YieldToConversation { get; init; } = true; // a conversa do cérebro vem antes da reflexão
}
// No cérebro ([Brain]): override opcional
protected virtual ReflectionOptions? Reflection => null;               // null = sem nível 4
protected virtual string DescribeForReflection(ScriptContext ctx) => ""; // estado atual em texto (mochila, arredores...)
```

- **Gatilhos:** `AfterOrder` depois de um plano iniciado com `Order` (o "começou de verdade?"); `Stalled`; passo `Failed`
  (antes de o runner desistir); a cada `LongTaskEvery` com plano ativo; fim de luta (reflexo agiu e há 10 s sem ameaça)
  → revisão dos reflexos (sugestões, 9.3). Nunca dois ao mesmo tempo por agente; respeita `MinInterval`; sem IA (motor
  fechado/carregando) = não reflete (o runner segue sozinho).
- **Pensar enquanto age** (decisão do usuário, 20/12/2026; `ThinkWhileActing`, padrão `true`): nenhum gatilho deixa o
  agente parado esperando a IA.
  - Gatilhos por tempo, parado e luta: o passo continua; quando a decisão chega e muda algo (`ajustar`, `replanejar`,
    `desistir`, `perguntar`), o motor aplica — o passo rodando é interrompido do jeito de sempre (`Revise`/`Adjust`) e
    o novo começa — e a fala avisa a troca.
  - Passo que falhou (com as alternativas): o runner chama o nível 4 **em segundo plano** e tenta o passo **de novo na
    hora** (a ação provisória). A decisão, quando chega: `seguir`/`reforcar` (ou sem decisão) = não mexe, ele já está
    tentando; `ajustar`/`replanejar` = interrompe a tentativa e segue pelo novo; `desistir` = interrompe e o plano falha
    (`desistiu: motivo`); `perguntar` = a tentativa segue e o próximo passo espera a resposta (`não` = o plano falha, se
    ainda for o mesmo passo). Se a tentativa provisória também falhar antes da decisão, o plano falha — o mesmo que sem
    IA; a decisão que chegar depois é descartada. Até 3 reflexões por passo, como antes.
  - **Decisão velha:** o motor guarda onde o plano estava quando a IA começou (o plano e o passo atual). Se mudou
    (revisão, ajuste, o passo andou, o plano terminou), a decisão é descartada — sem fala, com `applied: false` e o
    motivo em `error` no registro; a lição fica. Exceção revalidada: nos gatilhos por tempo, `ajustar` um passo que
    ainda falta vale se o plano não foi revisado. `ajustar` com os mesmos argumentos não interrompe nada.
  - `ThinkWhileActing = false` = o modo antigo: o runner espera a decisão da falha (até 90 s) sem rodar nada.
- **A conversa vem antes** (`YieldToConversation`, padrão `true`): o mesmo motor-llm atende o chat do cérebro e a
  reflexão. Um evento de `WakeOn` (o chat) cancela a reflexão em curso — o pedido no motor também (`Cancelar`) — e ela é
  refeita depois do ciclo; enquanto o cérebro conversa, nenhuma reflexão nova começa (o gatilho volta a valer depois).
  Sem aviso de fim, a conversa vence sozinha em 2 min. O nível 2 (Escolher) não é afetado.
- **Pedido à IA** (conversa própria "refletir", não suja a do cérebro): o pedido original e de quem, o que foi dito, o
  plano (passos com status), histórico (motivos de falha), o andamento recente, `DescribeForReflection`, as habilidades
  disponíveis (nome + descrição), as **lições** já aprendidas. Resposta **JSON**:
  ```json
  { "veredito": "seguir|reforcar|ajustar|replanejar|desistir|perguntar",
    "motivo": "texto curto",
    "fala": "frase para o jogador (OBRIGATÓRIA em ajustar/replanejar/desistir/perguntar)",
    "ajuste": { "passo": "id", "args": { } },
    "plano": { "objetivo": "...", "passos": [ { "id", "habilidade", "args", "descricao", "pular_se", "pronto_quando" } ] },
    "licao": "opcional: o que aprender para a próxima vez" }
  ```
  Validação: habilidades só as registradas; `replanejar` não pode mudar o objetivo (se mudar → vira `perguntar`);
  `perguntar` põe o plano em `WaitingAnswer` e fala; a próxima mensagem do dono "sim/não" decide (o projeto chama
  `run.Answer(bool)`). Inválido → `seguir` + log.
- **Lições:** `licao` vira memória **global** do personagem (tipo `licao`, importância 0,7, até 30, as mais velhas
  saem); entram no prompt do nível 3 e do nível 4 ("Lições: ...").
- **Registro:** cada reflexão (gatilho, veredito, motivo, fala, tempo, tokens) vai para `.state/planos/reflexoes.jsonl`.

### 9.3 Sugestões de pesos (depois de cada luta)

- Entrada: as decisões do(s) reflexo(s) da luta (do `LearningCenter`: situação, ação, recompensas com as partes), os
  impactos e o bom senso atuais. Saída JSON: `[{ "tipo": "impacto"|"bom_senso", "reflexo", "id" (impacto) ou
  "caracteristica"+"valor"+"acao" (bom senso), "atual", "sugerido", "motivo" }]` (no máximo 3 por luta).
- Guardadas como **pendentes** por reflexo (`.state/aprendizado/<reflexo>/sugestoes.json`); **nada é aplicado sozinho**.
- RPCs: `learning/suggestions { name }` → `[{ id, at, kind, target, current, suggested, reason }]`;
  `learning/suggestions/accept { name, id }` (aplica pelo mesmo caminho do `impacts/set`/`priors/set`);
  `learning/suggestions/reject { name, id }`.

### 9.4 Studio

- Aba **"Planos"** no painel de baixo (com o maximizar): plano ativo (objetivo, pedido, passos com ícone de status,
  tempo, alternativa usada, motivo de falha), **revisões do nível 4** (veredito, motivo, fala), **reflexões** (linha do
  tempo), **lições**, **receitas** (lista; JSON editável abre no editor; as de código só leitura com "ver código").
  Botão "Cancelar plano". RPCs: `plans/active` → `[{ agent, runId, plan, currentIndex, status, order, history,
  revisions }]`; `plans/history { limit }`; `plans/reflections { limit }`; `plans/lessons`; `plans/recipes` →
  `[{ name, description, source: "codigo"|"json", path? }]`; `plans/cancel { runId }`.
- Aba **"Sugestões"** dentro de Aprendizado: lista com aceitar/recusar e o porquê.

### 9.5 Nativo "Parceiro com IA"

- **Habilidades** (`ctx.Plans.RegisterSkill`), com o andamento vindo do `companion.task_progress`: `obter` (o obtain
  do mod: atalho/reserva), `minerar`, `fabricar`, `colocar`, `procurar`, `cavar_escada`, `ir_ate` (lugar marcado ou
  coordenada), `seguir`, `entregar`, `equipar`, `esperar` (segundos), `falar`.
- **Condições**: `tem`, `perto_do_dono`, `noite`, `dia`, `vida`.
- **Receitas** (em JSON, `Planos/`): `obter_ferro` (garantir picareta de pedra — pula se tem; senão: obter madeira 3 →
  fabricar mesa (pula se tem) → fabricar picareta de madeira → obter pedra 3 → fabricar picareta de pedra — com
  alternativa "obter" do mod; procurar ferro; minerar ferro N; voltar), `obter_madeira`, `obter_pedra`, `obter_carvao`,
  `fazer_tochas`, `abrigo_noturno` (simples: cava/fecha um buraco com terra e tocha perto do dono, à noite).
- **Nível 3:** pedido de recurso/tarefa → **plano** (receita se houver; senão a IA compõe com as habilidades) iniciado
  com `Order`; ferramenta nova `fazer_plano(objetivo, quantidade?)` e `cancelar_plano()`; a ferramenta `obter` continua.
- **Nível 4** ligado (opção `reflexao`, bool, padrão true); `DescribeForReflection` = mochila, mão, vida, dono
  (distância), dia/noite, arredores curtos.
- Narração: o runner fala ao começar o plano e no fim; a reflexão fala quando muda; respeitar o "sem falar à toa".
- LEIAME: planos, reflexão, lições, receitas editáveis.
