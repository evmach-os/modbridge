# IA 05 — Conselho de IAs

O cérebro **Piloto** decide a **próxima ação do jogador** — andar, pular, olhar, parar ou esperar — por **votação
entre duas IAs locais**: o perfil `visao` (Gemma, `gpu:0`) e o `rapido` (Qwen, `gpu:1`) recebem o mesmo pedido em
paralelo e vence a maioria. Ele começa **só registrando** (`DryRun`): decide, registra e não mexe no jogador até
você rodar **assumir-controle**.

| Arquivo | Papel |
| --- | --- |
| `Cerebros/Piloto.cs` | `[Brain("piloto", EveryMs = 4000, WakeOn = ["entity.damaged"], DryRun = true)]`, `Piloto : Brain<Piloto.Plano>`: contexto + votação; `ActAsync` traduz o `Plano` em comandos do jogador. |
| `Acoes/Sincronas/TakeControl.cs` | `[Action("assumir-controle")]`: `ctx.Brains.SetDryRun("piloto", false)` e acorda o piloto. |
| `Acoes/Sincronas/ReleaseControl.cs` | `[Action("soltar-controle")]`: volta a só registrar e solta as teclas. |
| `Acoes/Assincronas/AskCouncil.cs` | `[Action("consultar-conselho")]`: `VoteAsync<Piloto.Plano>(["visao", "rapido"])` e mostra cada voto e o acordo no log, sem agir. |

A decisão é tipada, só com campos de opções:

```csharp
public enum Acao { Andar, Pular, Olhar, Parar, Esperar }
public enum Direcao { Frente, Tras, Esquerda, Direita }
public sealed record Plano(Acao Acao, Direcao Direcao);   // JSON: {"acao": "Andar", "direcao": "Frente"}
```

Por que sem um campo "motivo": a votação compara o JSON inteiro de cada voto, e um texto livre quase nunca sai
igual de dois modelos — todo voto viraria empate. Com opções, os modelos podem concordar de verdade.

O que mostra:

- `Brain<T>`: decisão tipada (JSON no esquema de `Plano`, enums como listas de opções) e `ActAsync` com o objeto pronto;
- `p.Vote("visao", "rapido")`: várias IAs decidindo juntas — contexto montado uma vez, maioria vence, empate = a
  ordem da lista, perfil que falha conta como voto com erro;
- `DryRun` no atributo e `ctx.Brains.SetDryRun(...)` em tempo de execução (o painel IA → Cérebros tem o mesmo
  botão, "só registrar");
- `ShouldThink`, `Fallback`, `OnStartAsync` e `OnStopAsync` (solta as teclas ao parar);
- por que **não** há `p.Screen()` aqui: o `Qwen3.5-0.8B` não enxerga imagem; com print, o voto dele cairia na reserva
  (`visao`) e os dois votos viriam do mesmo modelo.

Perfis: **`visao`** (padrão) = `gemma-4-E2B-it` na `gpu:0`, carregado ao iniciar; **`rapido`** = `Qwen3.5-0.8B` na
`gpu:1`, reserva `visao`. Os dois com temperatura 0 e até 100 tokens (o JSON do plano é curto). A placa de cada
modelo é configurada **no motor-llm** (tela Modelos → dispositivo): é nela que ele gera. Para o Qwen ficar na `gpu:1`,
configure lá; o `device` do perfil só faz o ModBridge avisar no log quando a placa do motor for outra. Com uma placa só,
deixe os dois na `gpu:0` (e troque o `device` do `rapido` para `gpu:0`, para não ver o aviso).

Capacidades: `player.query` (sem ela o piloto pula os ciclos). Agir: `player.movement`, `player.jump`,
`player.look`. Contexto: `world.query`, `npc.query`; `events.entity` para acordar com dano.

Sem o motor-llm: os ciclos caem no `Fallback` — depois de um dano, o piloto para o jogador (se estiver no controle);
no resto, não faz nada. `consultar-conselho` avisa "o conselho não respondeu".

## Como rodar

1. Abra o **EvMachMotorLLM.exe** com os dois modelos baixados (na tela Modelos dele, ponha o `Qwen3.5-0.8B` na
   `gpu:1`, se tiver duas placas). O `gemma-4-E2B-it` carrega sozinho ao iniciar o projeto, pelo `preload`; o Qwen, no
   primeiro voto.
2. Rode o projeto (galeria → **IA local**, ou
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/ia/05-ConselhoDeIAs`).
3. Rode **consultar-conselho** para ver os votos no log. No painel **IA → Chamadas**, cada ciclo aparece como uma
   votação (`vote`), com o voto de cada perfil.
4. Quando as decisões parecerem boas, rode **assumir-controle**: o piloto passa a andar, pular e olhar. Para
   devolver, **soltar-controle**.

Compatível com outros jogos: sim (só usa a API genérica do jogador; o passo de 1,5 s, o giro de 45° e o ritmo de 4 s
podem ser ajustados em `Piloto` — e o lado de cada sinal de strafe/giro segue a convenção de cada jogo).
