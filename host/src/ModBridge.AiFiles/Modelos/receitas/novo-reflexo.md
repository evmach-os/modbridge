# Novo reflexo (aprendizado)

Cria um reflexo: o "cérebro reativo" que a cada tique (padrão 150 ms) percebe a situação, escolhe uma ação (ou
"nada") e aprende com o que acontece depois. Não usa a IA local; o aprendizado é gravado e continua na próxima execução.

> **API em evolução.** A classe base dos reflexos está mudando entre versões do ModBridge. Antes de escrever, confira
> em [.modbridge/ai/REFERENCIA-API.md](../REFERENCIA-API.md) as assinaturas de `ReflexAttribute`, `ReflexBrain<TSense>`,
> `ReflexBuilder<TSense>`, `Perception<TSense>`, `ImpactBuilder`, `Who` e `ctx.Reflexes`, e use só o que estiver lá.
> `buscar_documentacao("reflexo")` acha o resto.

## Quando usar

- Reação rápida a perigo imediato (atacar, recuar, fugir, bloquear) que deve **melhorar com a experiência**.
- Não serve para conversa nem tarefas longas: isso é de um cérebro ([novo-cerebro.md](novo-cerebro.md)) ou de ações
  ([nova-acao.md](nova-acao.md)). Os dois podem cuidar do mesmo personagem: com o reflexo agindo, a ação longa cede a vez.

## Passos

1. Defina o que o reflexo percebe num tique: uma classe (ou `record`) sua, o `TSense` (ex.: id do personagem, do dono,
   vida, a ameaça mais perto e a distância dela).
2. Crie `Reflexos/<Classe>.cs` com `[Reflex("nome", TickMs = 150)]` e a base `ReflexBrain<TSense>`. O nome é a chave
   do aprendizado gravado: trocar o nome recomeça do zero.
3. No `Configure(ReflexBuilder<TSense> r, ScriptContext ctx)` declare tudo (roda ao começar e a cada recarga):
   - **Percepção**: `r.Perception(Perception<TSense>.Create(lerAsync))` (lê o jogo a cada tique; nulo = nada a
     perceber) e as características: `Category` (texto), `Flag` (sim/não), `Buckets` (número em faixas: com
     `[0, 2, 4]`, 3 vira `2-4`, 5 vira `4+`, −1 vira `<0`), `Cross(a, b)` (combinação). Quem é quem: `Subject`
     (eu), `Owner` (dono), `Allies`; `Entities` (ids envolvidos, para o crédito causal); `Critical` (perigo crítico:
     sem exploração); `Key` (chave da situação).
   - **Ações**: `r.Action("nome", "descrição")` com `.When(...)` (quando pode), `.Cooldown(...)`, `.Duration(...)`
     (quanto tempo ocupa o corpo; padrão 600 ms), `.Target(...)` e `.Run((ctx, s, ct) => ...)`. "nada" existe sempre.
   - **Impactos** (o que é bom ou ruim): `r.Impact("id", "rótulo").On(tipoDeEvento).Victim(Who.Self).PerAmount(-0.5)`;
     também `Attacker(...)`, `Value(...)`, `Max`, `Window`, `HalfLife`, `Where(...)` e os contínuos
     `While<TSense>(...).PerSecond(...)`. Em `entity.damaged`/`entity.died`: vítima = `source`, causador = `target`.
   - **Bom senso e travas**: `r.Prior("caracteristica=valor", "acao", peso)`, `r.Bias("acao", peso)`,
     `r.Forbid("acao").When(...).Because("...")` (nunca), `r.Force("acao").When(...)` (emergência).
   - Opcionais: `r.Enabled(bool)`, `r.Training(bool)` (explora mais), `r.Character("Nome")` (as frases do que aprendeu
     vão para a memória global desse personagem), `r.Choose(c => c.Motor()...)` (nível 2: o motor-llm escolhe a tática).
4. Opções sem código combinam bem: `r.Enabled(ctx.Options.Get("reflexos", true))` (ver [opcoes.md](opcoes.md)).
5. De qualquer script: recompensa manual e consulta pelo `ctx.Reflexes` (ex.: `Reward(nome, valor, motivo)`,
   `IsActive(nome)`); confira os membros na referência.

## Arquivo-modelo

`Reflexos/ParceiroPerigo.cs`

```csharp
// ParceiroPerigo — reflexo: a cada 200 ms o companheiro vê a ameaça mais perto, escolhe atacar, recuar ou nada, e
// aprende com o que vem depois (dano levado, dano no dono, abates). Não usa a IA local.

/// <summary>O que o reflexo percebe num tique.</summary>
public sealed record PerigoSense(string ParceiroId, string? DonoId, double VidaPct, string? AmeacaId, string? AmeacaTipo, double? AmeacaDistancia);

[Reflex("parceiro-perigo", TickMs = 200)]
public sealed class ParceiroPerigo : ReflexBrain<PerigoSense>
{
    protected override void Configure(ReflexBuilder<PerigoSense> r, ScriptContext ctx)
    {
        r.Enabled(ctx.Options.Get("reflexos", true));   // opção sem código; sem a opção, vale true

        r.Perception(Perception<PerigoSense>.Create(LerAsync))
            .Subject(s => s.ParceiroId)
            .Owner(s => s.DonoId)
            .Category("ameaca_tipo", s => s.AmeacaTipo)
            .Buckets("ameaca_distancia", s => s.AmeacaDistancia, [0, 2, 4, 8, 16], unit: "m")
            .Buckets("minha_vida", s => s.VidaPct, [30, 60], unit: "%")
            .Cross("ameaca_tipo", "ameaca_distancia")
            .Entities(s => new[] { s.AmeacaId })
            .Critical(s => s.VidaPct < 30);

        // Run dispara o comando e volta: o tique não espera a ação terminar.
        r.Action("atacar", "ataca a ameaça mais perto")
            .When(s => s.AmeacaId is not null && s.AmeacaDistancia < 4)
            .Cooldown(TimeSpan.FromMilliseconds(500))
            .Target(s => s.AmeacaId)
            .Run((c, s, ct) => c.Session.Companions.AttackAsync(s.ParceiroId, s.AmeacaId!, ct));
        r.Action("recuar", "volta para perto do dono")
            .When(s => s.DonoId is not null)
            .Duration(TimeSpan.FromSeconds(1))
            .Run((c, s, ct) => c.Session.Companions.FollowAsync(s.ParceiroId, s.DonoId, ct: ct));

        r.Impact("levei_dano", "eu levo dano").On(EventTypes.EntityDamaged).Victim(Who.Self).PerAmount(-0.5);
        r.Impact("dono_ferido", "o dono leva dano").On(EventTypes.EntityDamaged).Victim(Who.Owner).PerAmount(-1);
        r.Impact("abati", "derrubei uma ameaça").On(EventTypes.EntityDied).Attacker(Who.Self).Value(3);

        r.Prior("ameaca_distancia=0-2", "atacar", 1);
        r.Prior("minha_vida=<30", "recuar", 2);
        r.Forbid("atacar").When(s => s.VidaPct < 15).Because("vida baixa demais para brigar");
        r.Force("recuar").When(s => s.VidaPct < 10 && s.DonoId is not null).Because("emergência");
    }

    // Roda a cada tique: leia pouco. Nulo = nada a perceber agora (sem companheiro, desligado, sem capacidade).
    private static async Task<PerigoSense?> LerAsync(ScriptContext ctx, CancellationToken ct)
    {
        var caps = ctx.Session.Capabilities;
        if (!caps.HasAll(CapabilityNames.CompanionControl, CapabilityNames.NpcQuery))
        {
            return null;
        }

        try
        {
            var eu = (await ctx.Session.Companions.ListAsync(ct)).FirstOrDefault();
            if (eu is null || eu.IsShutDown)
            {
                return null;
            }

            var perto = await ctx.Session.Npcs.ListAsync(near: eu.Position, radius: 16, ct: ct);
            var ameaca = perto.Where(n => n.Alive && n.IsHostile).OrderBy(n => n.DistanceTo(eu)).FirstOrDefault();
            var dono = caps.Has(CapabilityNames.PlayerQuery) ? (await ctx.Session.Player.GetLocalAsync(ct)).Id : null;
            return new PerigoSense(eu.Id, dono, eu.HealthFraction * 100, ameaca?.Id, ameaca?.Type,
                ameaca is null ? null : eu.DistanceTo(ameaca));
        }
        catch (ModBridgeException)
        {
            return null;
        }
    }
}
```

## Armadilhas

- `MB0007`: reflexo fora de `Reflexos/`. `MB0005` (erro): dois `[Reflex]` com o mesmo nome. `MB0006`: `[Reflex]` numa
  classe que não deriva de `ReflexBrain<TSense>`, reflexo sem `[Reflex]`, abstrato ou não público.
- Sem `r.Perception(Perception<TSense>.Create(...))` o reflexo não monta (os atalhos `Category`, `Flag`... só somam).
- O tique tem que ser rápido: dispare o comando e volte. Erros seguidos ligam um modo seguro (só os pesos iniciais).
- Nomes de característica, ação e impacto não podem ter `=`, `|` nem `×`. O valor do `Prior` usa o texto da faixa
  (`"minha_vida=<30"`, `"ameaca_distancia=2-4"`): confira as faixas que o seu `Buckets` gera.
- Prefira mudar impactos, bom senso e modo treino pelo painel **Aprendizado** do Studio (fica no manifesto, seção
  `"learning"`) em vez de mexer em números no código a cada teste.
- Renomear o reflexo ou as características recomeça o aprendizado delas (o resto fica guardado por nome).
- Num projeto vinculado a um nativo, os reflexos do nativo são só leitura (ver [criar-mod-do-zero.md](criar-mod-do-zero.md)).

## Como conferir

1. `verificar_projeto`: sem erros e sem `MB0005`/`MB0006`/`MB0007`. Erro de tipo num membro do reflexo = confira a
   assinatura na REFERENCIA-API.md (a API muda).
2. `rodar_projeto` com `mock = true`: carrega sem erro de `Configure` no log.
3. No jogo, com um monstro por perto: `rodar_projeto` (ou o Studio) e `estado_do_jogo` para ver parceiro e ameaças.
4. `ler_logs` (decisões e erros) e `resumo_aprendizado("parceiro-perigo")`: decisões tomadas, recompensa média e o que
   ele está aprendendo. O aprendizado fica em `.state/aprendizado/<nome>/`. Mais em [testar-projeto.md](testar-projeto.md).
