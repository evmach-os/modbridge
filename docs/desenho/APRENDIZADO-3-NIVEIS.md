# Aprendizado em três níveis — proposta unificada (modbridge + motor-llm)

> Estado: **aprovada e implementada** (v0.3.6; níveis 1–3 aqui e nível 4 em [NIVEL-4-E-PLANOS.md](NIVEL-4-E-PLANOS.md)). Junta o componente de aprendizado do modbridge
> (pesos por característica + crédito causal) com a proposta de três níveis do motor-llm (Reflexo, Escolher,
> Deliberação). A parte que cabe ao motor está detalhada em [MOTOR-LLM-ESCOLHER.md](MOTOR-LLM-ESCOLHER.md).

## 1. Visão geral

| Nível | Onde roda | Quando | Tempo | O que faz | Aprende |
|---|---|---|---|---|---|
| **1. Reflexo** | modbridge (componente `[Reflex]`) | todo tick (padrão 150 ms), sempre — com ou sem IA | microssegundos de CPU | age na hora: erguer o escudo, recuar, atacar, fugir, pular, ir para a água | **pesos por característica × ação**, com crédito causal; aprende também **observando** as escolhas do nível 2 |
| **2. Escolher** | motor-llm (Gemma 4 **E4B**, o mesmo do principal) | só quando a situação **muda de verdade** (ameaça nova, dono ferido, ameaça entrou na faixa perto…); prazo ~150 ms | ~50–150 ms de placa | escolhe a **tática** dos próximos 1–3 s numa lista de ações já filtrada; **sem fala** | **camada aprendida sobre o "resumo" do LLM**, por tarefa, com as recompensas mandadas pelo modbridge |
| **3. Deliberação** | motor-llm (o `[Brain]` de hoje) | chat, planos, "o que faço agora" | 0,4 s a alguns segundos | conversa, planeja, usa ferramentas (obter, procurar, fabricar…), tarefas úteis perto do dono | não muda pesos; lembra pela memória do modbridge (inclusive frases do que os níveis 1 e 2 aprenderam) |

**Quem é dono do quê.** O modbridge é quem **vê o mundo** (percepção) e quem **sabe o resultado** (impactos e crédito):
ele calcula uma vez e alimenta os dois aprendizados — os pesos locais (nível 1) e a camada do motor (nível 2, pelo
`Resultado`). O motor nunca precisa saber o que é "dano" ou "morte": recebe a frase da situação, a lista de ações e,
depois, a recompensa de cada decisão com o porquê.

**Sem IA** (Parceiro sem IA, motor fechado, ocupado ou atrasado): só o nível 1 decide — e ele já aprendeu observando
o nível 2 quando a IA estava ligada.

## 2. Uma situação do começo ao fim (creeper)

| t | Quem | O que acontece |
|---|---|---|
| 0 ms | Percepção | creeper a 3 blocos, atrás, chiando; minha vida 60%; dono a 5 blocos com 90%; espada na mão; tenho escudo. A **chave da situação** mudou (ameaça nova) |
| 0 ms | Nível 1 | pesos: recuar 2,1 · atacar 0,8 · bloquear 0,4 → **recua** na hora. Abre a decisão D1 (alvo: creeper #77) |
| 0 ms | Árbitro | a chave mudou e o motor está livre → pede **Escolher** com a frase canônica e as ações válidas (sem "arco": não tem flecha) |
| ~60 ms | Nível 2 | LLM: recuar 55%, atacar 30%, ir_para_agua 10%; a camada lembra que em 20 situações parecidas "recuar e depois atacar" deu certo → **atacar 60%**. Decisão D2 (alvo #77) vira a tática por 2 s |
| 1,5 s | Mundo | o creeper morre (`entity.died`, matador = parceiro); ninguém se feriu |
| 1,5 s | Impactos | "matei hostil" +3 → crédito: D2 recebe 75% (mesma entidade, mais recente), D1 25% |
| 10 s | Fechamento | D1 e D2 fecham. Nível 1 atualiza os pesos de recuar (D1) **e** de atacar (D2, observando). Nível 2 recebe `Resultado(D2, +2,25, partes: matou_hostil)` e a camada aprende |
| depois | Ponte com a IA | se ficar forte e com evidência: "Aprendi: contra creeper perto, recuar e atacar costuma dar certo" vai para a memória do principal |

**O enderman (cadeia atrasada):** o parceiro bate no enderman #812 (decisão D5, alvo #812). 8 s depois leva 6 de dano
**do #812** (`entity.damaged` traz o atacante). O crédito vai quase todo para D5 ("atacar enderman"), não para o
"pular" que veio no meio (alvo diferente). O evento `entity.target_changed` (o enderman passou a mirar nele) entra como
impacto antecipado pequeno.

## 3. Divisão de responsabilidades

| Assunto | modbridge | motor-llm |
|---|---|---|
| Percepção (números + frase canônica) | ✔ declara e gera | recebe a frase |
| Ações válidas (condições, proibições, intervalos) | ✔ filtra antes de perguntar | escolhe só entre as recebidas |
| Impactos, crédito causal e atrasado | ✔ calcula | recebe a recompensa final por decisão, com as partes |
| Aprendizado numérico rápido (nível 1) | ✔ pesos por característica | — |
| Aprendizado semântico ("parecido pelo sentido") | — | ✔ camada sobre o resumo do LLM (nível 2) |
| Exploração | ✔ decide quando pode (desliga no perigo; modo treino) | ✔ explora só entre as plausíveis quando permitido |
| Árbitro entre os níveis | ✔ | — |
| Memória de fatos e eventos | ✔ | — (usa no prompt) |
| Painéis | Studio → **Aprendizado** (reflexos + estado do nível 2) | motor → menu **Aprendizado** (tarefas, curva, decisões e o feedback vindo do modbridge) |
| Pontos de restauração / exportar | ✔ guarda o modelo local + o arquivo da tarefa do motor | ✔ exportar/importar/zerar a tarefa |
| Reprocessar ao mudar um impacto | ✔ recalcula as recompensas pelo histórico | ✔ reaprende a camada com as recompensas novas por decisão |

## 4. No modbridge: o componente de aprendizado

### 4.1 Declarar (tudo num lugar; o motor do aprendizado faz o resto)

```csharp
[Reflex("parceiro-combate", TickMs = 150)]          // tarefa no motor: "<jogo>/<projeto>/<nome>" (sobrescrevível)
public sealed class CombatReflex : ReflexBrain
{
    protected override void Configure(ReflexBuilder r, ScriptContext ctx)
    {
        r.Subject(s => Partner.Id);                                    // quem age (o parceiro); vazio = não age
        r.Perception(CompanionLearning.CombatPerception);               // pacote pronto (características + frase)
        r.Feature("noite", s => s.World.IsNight);                       // e/ou características próprias
        r.Cross("ameaca_tipo", "ameaca_distancia");                     // combinação explícita (opcional)

        r.Actions(CompanionLearning.CompanionCombatActions);            // atacar, fugir, recuar, pular, ir_para_agua, bloquear, arco, nada
        r.Action("chamar_dono", "pede ajuda ao dono")
         .When(s => s.Owner is { Distance: > 8 })
         .Cooldown(TimeSpan.FromSeconds(10)).Duration(TimeSpan.FromSeconds(1))
         .Target(s => s.Owner?.Id)
         .Run((ctx, s, ct) => Partner.SayAsync(ctx, "Socorro!", ct));

        r.Impacts(CompanionLearning.CompanionImpacts);                  // tabela padrão (seção 4.4)
        r.Impact("dono_ferido").On(EventTypes.EntityDamaged).Victim(Who.Owner).PerAmount(-2);

        r.Prior("ameaca_tipo=creeper", "recuar", +2);                   // bom senso inicial
        r.Forbid("atacar").When(s => s.Threat?.IsOwner == true);        // nunca
        r.Force("fugir").When(s => s.Self.HealthPct < 0.15);           // emergência: passa por cima de tudo

        r.Choose(c => c.Motor().OnChange("ameaca_tipo", "ameaca_distancia", "dono_atacado")
                       .Deadline(TimeSpan.FromMilliseconds(150)).MaxPerSecond(2));   // nível 2 (opcional)
    }
}
```

`Configure` roda uma vez (e a cada recarga); o que ele declara vira **dados** — é isso que o Studio mostra e edita.
`ctx.Reflexes`: `Reward(nome, valor, motivo)` (impacto manual), `IsActive(nome)`, `Start/Stop`, `Training(nome, bool)`,
`Reset(nome)`, `Snapshot(nome, rótulo)`.

### 4.2 Percepção

- **Características**: categóricas (`ameaca_tipo=creeper`), booleanas (`na_agua`), numéricas em **faixas**
  (`Buckets(0, 2, 4, 8, 16)` → `ameaca_distancia=2-4`) e **combinações** declaradas (`ameaca_tipo×ameaca_distancia`).
  Valor nulo = característica ausente (não pesa).
- **Entidades envolvidas** (ameaça, dono, alvo) ficam guardadas na situação para o crédito causal.
- **Chave da situação**: o subconjunto declarado em `OnChange` (padrão: tipo/categoria da ameaça, faixa de distância,
  dono atacado, faixa da minha vida) — quando muda, o árbitro pode chamar o nível 2.
- **Frase canônica** (para o nível 2): gerada pelas próprias características, sempre na mesma ordem e com os mesmos
  rótulos (manter o formato estável: o "parecido" do nível 2 vem do texto — mudar o formato faz ele recomeçar aos poucos) ("ameaça: creeper (hostil) a 2–4 blocos, atrás, chiando; minha vida: 30–60%; dono: a 4–8 blocos, vida
  60–100%, sem ser atacado; mão: espada; escudo: sim; lugar: superfície, noite"). Rótulo próprio por característica
  com `.Label("…")`; trecho extra livre com `r.Describe(s => "…")`.

### 4.3 Ações

`Action(nome, descrição)` com: `.When(condição)` (máscara), `.Cooldown`, `.Duration` (quanto tempo "ocupa o corpo"
antes de outra decisão), `.Interruptible(bool)`, `.Target(entidade)` (para o crédito causal), `.Run(executor)`.
"nada" existe sempre. A descrição vai para o nível 2 junto com o nome.

### 4.4 Impactos (o que é bom ou ruim)

Três tipos:
- **Por evento**: `On(tipo)` + filtros `Victim(Who.Self|Owner|Ally|Player|Any)`, `Attacker(...)`, `TargetCategory(Hostil|
  Provocavel|Passivo|Jogador)`, `TargetType("minecraft:enderman")`, escala `PerAmount(v)` (por coração/ponto) ou
  `Value(v)`, teto `Max(v)`, janela `Window(10 s)`, meia-vida do crédito `HalfLife(3 s)`, `Causal(true)`.
- **Contínuos**: `While(condição).PerSecond(v)` (ex.: dono com vida < 30%: −0,1/s; longe do dono > 24: −0,05/s).
- **Manuais**: `ctx.Reflexes.Reward(...)` de qualquer script.

Tabela padrão do Minecraft (`CompanionLearning.CompanionImpacts`, editável no Studio):

| Impacto | Valor |
|---|---|
| eu levo dano | −1 por coração |
| o dono leva dano | −2 por coração |
| dou dano num hostil | +0,5 por coração |
| mato um hostil | +3 |
| bato num provocável (enderman, lobo, abelha, golem, piglin-zumbi…) | −1 |
| um provocável passa a mirar em mim/no dono (`entity.target_changed`) | −1 |
| eu desligo (`companion.shutdown`) | −10 |
| o dono morre | −15 |
| dono com vida < 30% (contínuo) | −0,1/s |
| caí > 3 blocos / entrei em lava | −2 / −5 |

### 4.5 Bom senso e travas

- `Prior(característica=valor, ação, peso)`: pesos iniciais (o que vale antes de qualquer experiência).
- `Forbid(ação).When(...)`: nunca (sai da lista antes de qualquer nível decidir).
- `Force(ação).When(...)`: emergência — executa na hora, passa por cima dos níveis 2 e 3.
- **Travas** do Studio: travar um peso num valor (inclusive "−∞" = proibido naquela característica).

### 4.6 O motor do aprendizado (nível 1)

- **Modelo**: nota(ação) = viés(ação) + Σ peso(ação, característica=valor) das características presentes (+ combinações).
  Interface interna `ILearningModel` (Decide/Learn/Serialize) para trocar o modelo no futuro.
- **Decisão**: máscara (condições, proibições, intervalos) → `Force` → nota de cada ação → escolha (gulosa com
  exploração segura).
- **Crédito causal e atrasado**: cada decisão fica aberta por uma janela (padrão 10 s). Uma recompensa `r` que chega
  em `t` é dividida entre as decisões abertas com peso `2^(−(t − tᵢ)/meia-vida) × (1 se a entidade do impacto é o alvo
  da decisão, senão 0,25)`, normalizado. Ao fechar, a decisão tem o retorno `G` (com as partes: qual impacto, quanto).
- **Atualização**: `w ← w + α·(G − nota)·x`, com `α = 0,2/(1 + n/50)` (mínimo 0,02) por (ação, característica), `G`
  limitado a ±20 e pesos a ±10. Decisões do **nível 2 também atualizam** (aprende observando).
- **Exploração segura**: ε por chave de situação = max(0,02; 0,2/√(1+n)); **zero** em perigo crítico (minha vida < 30%
  ou do dono < 30%, ajustável) e só entre as ações **plausíveis** (nota ≥ melhor − 3). **Modo treino** (opção/Studio):
  ε × 3 e mínimo 0,1, ainda respeitando o perigo crítico.
- **Estabilidade**: mudar ações/características não apaga o resto (tudo guardado por nome); esquecimento lento opcional.

### 4.7 Árbitro (quem manda)

A cada tick:
1. `Force` casou → executa (nível 1, emergência). Cancela a tática do nível 2.
2. Há tática do nível 2 em vigor (dentro da duração e com a mesma chave) → mantém.
3. Senão o nível 1 decide; ação ≠ "nada" → executa na hora.
4. A chave mudou, o nível 2 está disponível, dentro do limite de chamadas → pede **Escolher** com as ações válidas e
   `exploracao = DESLIGADA` em perigo crítico (`TREINO` no modo treino). Chegou no prazo → vira a tática (troca a ação
   se for outra). Atrasou → ignora e manda `Resultado(executada=false)`.

Com o nível 1 ou 2 agindo (≠ "nada"), `ctx.Reflexes.IsActive` = true e a ação longa do principal (minerar, obter…) é
interrompida; depois de alguns segundos de calma o principal retoma.

### 4.8 Memória

- **Global por reflexo** (compartilhada por todos os parceiros desse projeto/nativo): `.state/aprendizado/<nome>/`
  (no nativo vinculado, dentro de `<ModBridgeHome>/nativos/<id>/.state/`). JSON ou SQLite, conforme o armazenamento
  da memória do projeto; gravação junto com a gravação automática da memória.
- Guarda: **modelo** (pesos, contagens, versão do esquema), **histórico** das últimas 5.000 decisões **com os eventos
  brutos de recompensa** (para reprocessar) e **estatísticas** (recompensa média por minuto, exploração).
- **Pontos de restauração**: criar com rótulo, voltar, apagar; **exportar/importar** um arquivo (inclui o arquivo da
  tarefa do motor quando o nível 2 está ativo).
- **Reprocessar**: ao mudar um impacto, recalcula `G` de cada decisão do histórico com a tabela nova, reaprende os pesos
  do zero a partir do bom senso e manda ao motor as recompensas novas por decisão (`Reprocessar`).
- **Ajustes do Studio** (impactos, bom senso, travas, modo treino) ficam no manifesto do projeto, seção `"learning"` —
  vale para projeto próprio e para nativo vinculado (sem virar cópia).

### 4.9 Ponte com a IA (nível 3)

A cada gravação, até 5 frases dos aprendizados mais fortes com evidência (n ≥ 8) viram memória **global** do personagem
(tipo `aprendizado`, substituídas a cada vez): "Aprendi: contra enderman, atacar costuma dar ruim (14 vezes)". O
principal vê isso no contexto como qualquer memória.

### 4.10 Studio: painel "Aprendizado"

- Lista dos reflexos do projeto: tarefa, decisões, recompensa média recente, modo treino, estado do nível 2 (motor
  com a capacidade? chamadas/s, latência, % no prazo).
- **Agora**: situação ao vivo (características), nota de cada ação, quem decidiu (1, 2 ou emergência).
- **Decisões**: linha do tempo; cada uma abre situação, ação, nível, alternativas com nota/probabilidade, explorou?,
  recompensas que chegaram depois (partes) e `G`; "por que fez isso?" (características que mais pesaram).
- **Pesos**: mapa característica × ação em cores; clicar para editar ou travar.
- **Impactos** e **Bom senso**: tabelas editáveis (valem na hora).
- **Curva**: recompensa média por minuto e taxa de exploração.
- **Pontos de restauração**, **Exportar/Importar**, **Reprocessar**, **Zerar**, **Modo treino**.

### 4.11 Pacote pronto do Minecraft (SDK)

- `MobKinds`: categoria por tipo — **hostil** (zumbi, esqueleto, creeper, bruxa, slime, phantom, afogado, husk, stray,
  saqueadores, vindicador, evocador, devastador, blaze, ghast, cubo de magma, esqueleto wither, guardião, warden,
  breeze, bogged…), **provocável** (enderman, piglin-zumbi, piglin, lobo, abelha, golem de ferro, lhama, urso polar,
  panda, golfinho, cabra; aranha de dia), **passivo**, **jogador**, **parceiro**.
- `CompanionLearning.CombatPerception`: ameaça (tipo, categoria, distância em faixas, direção frente/atrás, quantas,
  mirando em quem, creeper chiando, provocável irritado), minha vida, vida do dono, distância do dono, dono atacado
  recentemente, na água / água perto, queda perto, noite, mão (espada/machado/arco/nada), escudo, arco + flechas.
- `CompanionLearning.CompanionCombatActions`: atacar, fugir, recuar, pular, ir_para_agua, bloquear, arco, nada — com
  condições e executores pelo `CompanionApi`.
- `CompanionLearning.CompanionImpacts`: a tabela da seção 4.4.
- No mod: `extra.swelling` (creeper chiando) e `extra.angry` (provocável irritado) no estado das entidades.

## 5. No motor-llm (delegado)

Resumo — o detalhe e o contrato estão em [MOTOR-LLM-ESCOLHER.md](MOTOR-LLM-ESCOLHER.md). **Os ajustes de arquitetura
que o motor fez estão na seção 0 de lá** (sessão derivada sem o histórico, final = total, treino entre todas as
opções recebidas, zero neutro, média ponderada palpite × experiência, campos a mais, frase canônica estável).
1. **Escolher** no `Canal`: uma leitura (sem gerar texto) que devolve a probabilidade de cada ação, com a ficha
   (system) da sessão numa cópia própria, sem o histórico da conversa; prazo respeitado.
2. **Camada aprendida por tarefa** (por modelo — Gemma 4 E4B), por **nome** de ação.
3. **Resultado** (feedback do modbridge): recompensa por decisão, com as partes e "não executada"; parciais são só
   prévia, o **final traz o total**.
4. **Experiências guardadas** + **Reprocessar** com recompensas novas.
5. **Exploração** controlada pelo modbridge: auto (só entre as de palpite ≥ 10%) / desligada / treino (entre todas as
   opções enviadas — mande só as válidas e só fora de perigo).
6. **Furar a fila** de verdade (pausa a geração longa entre tokens).
7. **Menu "Aprendizado"** no motor: tarefas, experiências, curva, LLM × aprendido, últimas decisões **com o feedback
   que veio do modbridge**, zerar/exportar/importar; modo "Escolher" na Conversa para testar.
8. **Capacidades** `escolher` e `aprendizado` + versão do protocolo 2.
9. Fora do escopo: fala junto com a escolha (o modbridge não usa — decisão do usuário: **nunca**), retreinar o LLM.

## 6. Como provar que funciona

- **modbridge (sem motor)**: testes do aprendizado (bom senso vence no começo; recompensas mudam a escolha; crédito
  causal escolhe a decisão certa no caso do enderman; ε cai; perigo crítico não explora; reprocessar muda os pesos;
  pontos de restauração voltam; persistência sobrevive a recarregar); integração com o mock (projeto com `[Reflex]`
  aprende com eventos de dano).
- **modbridge + motor falso**: árbitro (prazo, atraso → `executada=false`, tática por duração, `Force` passa por cima),
  `Resultado` com as partes, nível 1 aprendendo ao observar o nível 2, capacidade ausente → só o nível 1.
- **motor** (lá): fidelidade das probabilidades, coerência com a geração por esquema, tempos, o teste "aqui, água cura"
  e persistência.
- **Jogo real**: creeper/esqueleto/enderman com o parceiro, painel Aprendizado ao vivo, curva subindo.

## 7. Quem faz o quê (modbridge, em paralelo)

| Frente | Escopo |
|---|---|
| Núcleo do aprendizado (agente do reflexo, já iniciado) | API (`[Reflex]`, `ReflexBuilder`, `ctx.Reflexes`), modelo, crédito, exploração, árbitro, memória (modelo, histórico, pontos, exportar, reprocessar), ponte com a IA, cliente do nível 2 (contrato proposto + motor falso), RPCs do painel, testes, docs |
| Studio: painel "Aprendizado" | front-end e ligação aos RPCs |
| Pacote do Minecraft | `MobKinds`, percepção, ações, impactos; extras do mod (`swelling`, `angry`); os `Reflexos/PartnerReflex.cs` dos nativos |
| motor-llm (outra sessão) | [MOTOR-LLM-ESCOLHER.md](MOTOR-LLM-ESCOLHER.md) |

O contrato do nível 2 entra na cópia `proto/motorllm/v1/motorllm.proto` do modbridge como **proposta**; quando o motor
implementar, a cópia volta a ser idêntica à de lá (se o motor mudar algum nome, ajusto o cliente).

## 8. Limites e futuro

- O aprendizado do motor é por modelo: trocar o E4B recomeça o nível 2 (o nível 1 continua).
- Nível 1 é linear: interações complexas só com combinações declaradas (o nível 2 cobre o "parecido pelo sentido").
- Futuro: personalidade por parceiro (ajuste individual sobre o global), imagem na escolha (visão), outros jogos com
  seus pacotes de percepção e impactos.

## 9. Contratos internos para a implementação (fonte da verdade entre as frentes)

> A seção 4.1 mostra a ideia; **esta seção manda** quando houver diferença. Namespace `ModBridge.Scripting` (núcleo,
> pasta `host/src/ModBridge.Scripting/Learning/`); pacote do Minecraft em `ModBridge.Scripting.Minecraft`
> (`host/src/ModBridge.Scripting/Learning/Minecraft/`); `MobKinds` no SDK ao lado de `ItemKinds`.

### 9.1 API pública do núcleo

```csharp
[AttributeUsage(AttributeTargets.Class)]
public sealed class ReflexAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public int TickMs { get; init; } = 150;
    public string? Task { get; init; }        // tarefa no motor; padrão "<jogo>/<projeto ou nativo>/<name>"
}

public abstract class ReflexBrain<TSense> where TSense : class
{
    protected abstract void Configure(ReflexBuilder<TSense> r, ScriptContext ctx);
}

public sealed class Perception<TSense> where TSense : class
{
    public static Perception<TSense> Create(Func<ScriptContext, CancellationToken, Task<TSense?>> sense); // nulo = nada a perceber
    public Perception<TSense> Category(string name, Func<TSense, string?> value, string? label = null);
    public Perception<TSense> Flag(string name, Func<TSense, bool?> value, string? label = null);
    public Perception<TSense> Buckets(string name, Func<TSense, double?> value, double[] edges, string? label = null, string? unit = null);
    public Perception<TSense> Cross(string a, string b);
    public Perception<TSense> Entities(Func<TSense, IEnumerable<string?>> involved);   // ids envolvidos (crédito causal)
    public Perception<TSense> Describe(Func<TSense, string?> extra);                    // trecho livre da frase canônica
    public Perception<TSense> Critical(Func<TSense, bool> isCritical);                  // sem exploração; padrão: nunca
    public Perception<TSense> Key(params string[] features);                            // chave da situação (nível 2)
    public Perception<TSense> Subject(Func<TSense, string?> selfId);                   // Who.Self
    public Perception<TSense> Owner(Func<TSense, string?> ownerId);                    // Who.Owner
    public Perception<TSense> Allies(Func<TSense, IEnumerable<string>> allyIds);       // Who.Ally
    public Perception<TSense> Categorize(Func<string /*tipo*/, string? /*categoria*/> category); // TargetCategory
}

public sealed class ActionSet<TSense> where TSense : class
{
    public static ActionSet<TSense> Create();
    public ActionSet<TSense> Add(string name, string description, Action<ReflexActionBuilder<TSense>> configure);
}

public sealed class ReflexActionBuilder<TSense> where TSense : class
{
    public ReflexActionBuilder<TSense> When(Func<TSense, bool> canRun);
    public ReflexActionBuilder<TSense> Cooldown(TimeSpan t);
    public ReflexActionBuilder<TSense> Duration(TimeSpan t);            // ocupa o corpo; padrão 600 ms
    public ReflexActionBuilder<TSense> Interruptible(bool yes = true);
    public ReflexActionBuilder<TSense> Target(Func<TSense, string?> entityId);
    public ReflexActionBuilder<TSense> Run(Func<ScriptContext, TSense, CancellationToken, Task> execute);
}

public enum Who { Any, Self, Owner, Ally, Player, Other }

public sealed class ImpactSet
{
    public static ImpactSet Create();
    public ImpactSet Add(string id, string label, Action<ImpactBuilder> configure);
}

public sealed class ImpactBuilder
{
    public ImpactBuilder On(string eventType);                  // por evento (GameEvent.Type)
    public ImpactBuilder Victim(Who who);                       // GameEvent.Source (quem sofreu)
    public ImpactBuilder Attacker(Who who);                     // GameEvent.Target (quem causou)
    public ImpactBuilder TargetCategory(string category);       // categoria da OUTRA entidade (Categorize)
    public ImpactBuilder TargetType(string type);
    public ImpactBuilder Where(Func<GameEvent, bool> filter);
    public ImpactBuilder Value(double v);
    public ImpactBuilder PerAmount(double v, string dataKey = "amount");  // v × data[dataKey] (por ponto; no Minecraft 1 coração = 2 pontos, então "−1 por coração" = PerAmount(−0,5))
    public ImpactBuilder Max(double v);
    public ImpactBuilder Window(TimeSpan t);                    // padrão 10 s
    public ImpactBuilder HalfLife(TimeSpan t);                  // padrão 3 s
    public ImpactBuilder Causal(bool yes = true);               // padrão true
    public ImpactBuilder While<TSense>(Func<TSense, bool> condition) where TSense : class; // contínuo
    public ImpactBuilder PerSecond(double v);
}

public sealed class ReflexBuilder<TSense> where TSense : class
{
    public ReflexBuilder<TSense> Enabled(bool on);
    public ReflexBuilder<TSense> Perception(Perception<TSense> p);
    // atalhos iguais aos da Perception: Category, Flag, Buckets, Cross, Entities, Describe, Critical, Key, Subject, Owner, Allies, Categorize
    public ReflexBuilder<TSense> Actions(ActionSet<TSense> set);
    public ReflexActionBuilder<TSense> Action(string name, string description);
    public ReflexBuilder<TSense> Impacts(ImpactSet set);
    public ImpactBuilder Impact(string id, string? label = null);
    public ReflexBuilder<TSense> Prior(string featureEqualsValue, string action, double weight); // "ameaca_tipo=creeper"
    public ReflexBuilder<TSense> Bias(string action, double weight);
    public ReflexRuleBuilder<TSense> Forbid(string action);   // .When(Func<TSense,bool>)
    public ReflexRuleBuilder<TSense> Force(string action);    // .When(Func<TSense,bool>)
    public ReflexBuilder<TSense> Choose(Action<ChooseBuilder> configure);
    public ReflexBuilder<TSense> Training(bool on);           // padrão do código; o Studio sobrescreve
}

public sealed class ChooseBuilder
{
    public ChooseBuilder Motor(string? model = null, string? sessionOfBrain = null); // modelo: o do perfil de IA do projeto
    public ChooseBuilder OnChange(params string[] features);   // padrão: Key da percepção
    public ChooseBuilder Deadline(TimeSpan t);                 // padrão 150 ms
    public ChooseBuilder MaxPerSecond(double n);                // padrão 2
    public ChooseBuilder Tactic(TimeSpan t);                    // padrão 2 s
    public ChooseBuilder Role(string text);                     // papel curto para o motor
}

// ctx.Reflexes
public interface IReflexes
{
    void Reward(string reflex, double value, string reason, string? entityId = null);
    bool IsActive(string? reflex = null);           // algum (ou esse) agindo agora (≠ "nada")
    void Start(string reflex); void Stop(string reflex);
    void Training(string reflex, bool on);
    void Reset(string reflex, bool includeMotor = false);
    Task<string> SnapshotAsync(string reflex, string label, CancellationToken ct = default);
}
```

### 9.2 Nível 2 — ponte com o motor (interface no Scripting, implementação no Ai)

```csharp
public interface IReflexChooser   // ModBridge.Scripting; implementado por MotorReflexChooser (ModBridge.Ai)
{
    bool IsAvailable(string? model);                       // motor vivo + capacidades escolher/aprendizado
    Task<ReflexChoice?> ChooseAsync(ReflexChoiceRequest request, CancellationToken ct);
    void Report(string decisionId, double reward, bool final, bool executed, IReadOnlyList<ReflexRewardPart> parts, string? note);
    Task ReprocessAsync(string? model, string task, IReadOnlyList<ReflexReprocessItem> items, CancellationToken ct);
    Task<byte[]?> ExportAsync(string? model, string task, CancellationToken ct);
    Task ImportAsync(string? model, string task, byte[] data, CancellationToken ct);
    Task ResetAsync(string? model, string task, CancellationToken ct);
}
public sealed record ReflexChoiceRequest(string Task, string Situation, IReadOnlyList<ReflexOption> Options,
    ReflexExploration Exploration, TimeSpan Deadline, string? Model, string? SessionId, string? Role);
public sealed record ReflexOption(string Name, string Description);
public enum ReflexExploration { Auto, Off, Training }
public sealed record ReflexChoice(string DecisionId, string Chosen, bool Explored, IReadOnlyDictionary<string, double> Probabilities,
    IReadOnlyDictionary<string, double> LlmProbabilities, int Experiences, int QueueMs, int ComputeMs, bool Late);
public sealed record ReflexRewardPart(string Impact, double Value, string? Detail);
public sealed record ReflexReprocessItem(string DecisionId, double Reward, IReadOnlyList<ReflexRewardPart> Parts);
```
O runner obtém o `IReflexChooser` pelo mesmo caminho por onde os cérebros LLM obtêm o ambiente de IA (sem IA ativa = nulo
= só o nível 1). O proto da seção 4 do MOTOR-LLM-ESCOLHER.md entra na cópia `proto/motorllm/v1/motorllm.proto`
(marcado como proposta) e o `MotorLlmClient` ganha `ChooseAsync`/`ReportOutcome`/gestão.

### 9.3 RPCs do Studio (painel "Aprendizado")

Todos com `{ name }` (nome do reflexo) salvo `learning/list`:

| Método | Parâmetros extras | Retorno |
|---|---|---|
| `learning/list` | — | `[{ name, task, running, enabled, training, decisions, avgRewardRecent, explorationRecent, level2: { available, model, calls, latencyMsAvg, onTimePct, lastError } }]` |
| `learning/now` | — | `{ at, decidedBy: "reflexo"\|"motor"\|"emergencia"\|"nenhum", currentAction, tacticUntil, critical, key, features: [{ name, label, value }], scores: [{ action, score, allowed, blockedBy, prob, probLlm }] }` |
| `learning/decisions` | `limit` (100), `beforeId` | `[{ id, at, level: 0\|1\|2, action, explored, key, features: [{ name, value }], alternatives: [{ action, score, prob, probLlm }], rewards: [{ impact, value, detail, at }], total, closed, executed, why: [{ feature, weight }] }]` |
| `learning/weights` | — | `{ actions: [..], bias: [{ action, weight }], rows: [{ feature, value, label, count, cells: [{ action, weight, count, locked, lockValue }] }] }` |
| `learning/weights/set` | `feature`, `value`, `action`, `weight?`, `lock?`, `unlock?` | `{ ok }` |
| `learning/impacts` | — | `[{ id, label, kind: "evento"\|"continuo"\|"manual", description, value, perAmount, windowS, halfLifeS, causal, enabled, defaultValue, overridden }]` |
| `learning/impacts/set` | `id`, `value?`, `windowS?`, `halfLifeS?`, `enabled?`, `reset?` | `{ ok }` |
| `learning/priors` | — | `{ priors: [{ feature, value, action, weight, defaultWeight, overridden }], rules: [{ kind: "proibir"\|"emergencia", action, description }] }` |
| `learning/priors/set` | `feature`, `value`, `action`, `weight?`, `reset?` | `{ ok }` |
| `learning/curve` | `minutes` (60) | `[{ at, avgReward, decisions, exploration }]` |
| `learning/training/set` | `on` | `{ ok }` |
| `learning/snapshots` | — | `[{ id, label, at, decisions, includesMotor }]` |
| `learning/snapshots/create` \| `/restore` \| `/delete` | `label` \| `id` \| `id` | `{ ok, id? }` |
| `learning/export` \| `learning/import` | `path` | `{ ok }` |
| `learning/reprocess` | — | `{ decisions, motorSent }` |
| `learning/reset` | `includeMotor` | `{ ok }` |

Sem projeto rodando: os métodos leem o que está gravado (modelo, histórico, ajustes); `now` devolve `decidedBy: "nenhum"`.
Ajustes (`*/set`, `training`) gravam no manifesto do projeto, seção `"learning": { "<reflexo>": { "impacts": {}, "priors":
{}, "locks": {}, "training": false } }`, e valem na hora com o projeto rodando.
