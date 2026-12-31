# ModBridge — Escrevendo scripts e projetos

Como escrever a lógica do seu "mod" em C# contra a API genérica do ModBridge. O mesmo código roda
em qualquer jogo cujo adaptador declare as capacidades que ele usa, e roda contra o `mock` sem o
jogo aberto.

- Como rodar o host, o bridge e o mock: [COMO-RODAR.md](COMO-RODAR.md).
- A IDE com modelos, validação e execução integrada: [STUDIO.md](STUDIO.md).
- Contratos exatos: [CONTRACTS.md](CONTRACTS.md) (capacidades §4, eventos §5) e
  [STUDIO-CONTRACTS.md](STUDIO-CONTRACTS.md) (modo projeto §1–§2).
- Referência de todas as RPCs: [PROTOCOL.md](PROTOCOL.md).
- IA local (motor-llm): guia em [IA.md](IA.md), contrato em [IA-CONTRACTS.md](IA-CONTRACTS.md); resumo no
  [§9](#9-ia-local-ctxai).
- Projetos em Lua, TypeScript e JavaScript: [§13](#13-lua-typescript-e-javascript).
- Memória persistente de personagem (`ctx.Memory`): guia em [MEMORIA.md](MEMORIA.md); resumo no
  [§10](#10-memória-de-personagem-ctxmemory).

## 1. Dois formatos

| | Scripts soltos (modo antigo) | Projeto |
| --- | --- | --- |
| Onde | Uma pasta de `.cs` (padrão `host/scripts/`) | Uma pasta com `modbridge.project.json` |
| Unidade | Cada arquivo é um script, compilado e recarregado sozinho | Todos os `.cs` do projeto num só assembly, recarregados juntos |
| Código comum | `_shared/` (cada script recebe a sua cópia) | `Compartilhado/` (uma cópia para o projeto inteiro) |
| Componentes | Classes `IModScript` | `IModScript` (principal) + handlers de evento + ações síncronas/assíncronas + cérebros + conexão |
| Como rodar | `ModBridge.Host` (padrão) | `ModBridge.Host --project <pasta>` ou o ModBridge Studio |
| Exemplos | `host/scripts/` (`ProtagonistDemo`, `WorldDemo`, `CompanionDemo`) | `host/examples/geral/` (8 projetos, só API genérica) e `host/examples/<jogo>/` (ex.: `minecraft/`, 5 projetos), `midia/` e `ia/` (IA local, 5 projetos) — [STUDIO.md §6](STUDIO.md#6-exemplos) |

Os dois formatos continuam suportados. Uma pasta **sem** `modbridge.project.json` é tratada como
scripts soltos. Comece por um projeto se for usar o Studio ou se a lógica tiver mais de um
arquivo.

Nos dois, estes usings já são globais: `System`, `System.Linq`, `System.Collections.Generic`,
`System.Threading`, `System.Threading.Tasks`, `ModBridge.Sdk`, `ModBridge.Scripting`,
`ModBridge.Protocol.V1`, `ModBridge.Llm` (cliente do motor-llm), `ModBridge.Ai` (IA para jogos, [§9](#9-ia-local-ctxai))
e `ModBridge.Memory` (memória de personagem, [§10](#10-memória-de-personagem-ctxmemory)).

## 2. O script principal: `IModScript`

```csharp
public sealed class Andarilho : IModScript          // ou herde de ModScript (métodos virtuais)
{
    public Task OnStart(ScriptContext ctx)           // ao carregar (inclusive depois de hot reload)
    {
        ctx.Log.Info($"oi, {ctx.Session.Game}! versão {ctx.Version}");
        return Task.CompletedTask;
    }

    public async Task OnTick(ScriptContext ctx)      // a cada tick do host (padrão 50 ms)
    {
        if (!ctx.Time.Every("contar", TimeSpan.FromSeconds(5))) return;
        var n = ctx.State.Increment("contagens");    // sobrevive ao hot reload
        var npcs = await ctx.Session.Npcs.ListAsync(ct: ctx.CancellationToken);
        ctx.Log.Info($"#{n}: {npcs.Count} NPCs");
    }

    public Task OnEvent(ScriptContext ctx, GameEvent e)   // eventos da sessão
    {
        if (e.Is("companion.interact")) ctx.Log.Info($"clicaram no companheiro {e.TargetId}");
        return Task.CompletedTask;
    }

    public Task OnStop(ScriptContext ctx) => Task.CompletedTask;  // recarga, remoção ou encerramento
}
```

- Todos os métodos têm implementação padrão: implemente só o que precisar.
- A classe precisa ser pública, não abstrata e ter construtor público sem parâmetros.
- O host chama os métodos de um mesmo script **um de cada vez**, nunca em paralelo. Ticks atrasados
  são agrupados (não empilham); eventos em excesso (mais de 1024 pendentes) são descartados com
  aviso.
- `ctx.StopReason` diz por que está parando: `Reload`, `Removed` ou `Shutdown`.
- Campos da classe e estáticos se perdem a cada recarga. O que precisa durar vai em `ctx.State`.
- O que o projeto cria com `SpawnEntityAsync` sai do jogo quando ele para ou falha ao iniciar. Numa recarga sai também, menos
  aquilo cujo ID está em `ctx.State`: a versão nova o reencontra. Companheiros não entram nisso, nem o que for criado por
  `ctx.Client.Raw`. Nos scripts avulsos (fora de um projeto), só ao parar tudo.

## 3. `ScriptContext`

| Membro | Para quê |
| --- | --- |
| `Session` | A sessão de jogo: fachadas `Player`, `World`, `Npcs`, `Companions`, `Perception`, e `Capabilities` |
| `Client` | O cliente do bridge: `Input` (teclado, mouse, controle virtual), `Media` (captura de tela e áudio), `Raw` (chamadas gRPC cruas) |
| `State` | Dicionário serializável em JSON, passado para a versão nova a cada recarga e salvo no encerramento: `Get<T>`, `TryGet`, `Set`, `GetOrAdd`, `Increment`, `Remove`, `Clear` |
| `Log` | `Info`, `Warn`, `Error`, `Debug` (aparece no console do host ou no painel Console do Studio) |
| `Commands` | Biblioteca de comportamentos por tick ([§5](#5-biblioteca-de-comandos-ctxcommands)) |
| `Actions` | Chama as ações do projeto: `Run`, `RunAsync`, `IsRunning`, `Cancel`, `List` (vazio no modo antigo) |
| `Fire(call, descrição?)` | Dispara uma chamada assíncrona **sem esperar**; se falhar, o erro vai para o log |
| `Time` | `TickCount`, `Elapsed`, `Delta`, `Now`, `Every(chave, intervalo)`, `ResetEvery(chave)` |
| `CancellationToken` | Cancelado quando esta versão do código termina; passe-o para toda chamada ao SDK |
| `Version`, `StopReason`, `IsStopping` | Versão carregada e motivo da parada |
| `ScriptName`, `FilePath` | Identificação do componente |
| `Ai(perfil?)` | IA local (motor-llm) com o perfil do projeto: `AskAsync`, `DecideAsync<T>`, `LookAsync`, `AskOrDefaultAsync`, `Prompt(...)` fluente, `Conversation(...)` ([§9](#9-ia-local-ctxai)) |
| `Llm()` | O cliente cru do motor-llm (`MotorLlmClient`), para quem quer controle total |
| `AiMemory()` | A memória de eventos recentes (`EventMemory`) que alimenta o contexto do jogo; `Note(texto)` acrescenta um fato |
| `Memory(nome, global?)` | Memória **persistente** de um personagem (fatos, lembranças, relações, resumo), gravada no projeto e lida de volta na próxima execução; por mundo ou global ([§10](#10-memória-de-personagem-ctxmemory)) |
| `Brains` | Controla os cérebros do projeto: `List`, `Start`, `Stop`, `Wake`, `SetDryRun`, `IsRunning` (vazio no modo antigo) |
| `Reflexes` | Os reflexos do projeto (`IReflexes`, [§6.8](#68-reflexos)): `Reward`, `IsActive`, `Start`, `Stop`, `Training`, `Reset`, `SnapshotAsync` (vazio no modo antigo) |
| `Plans` | Planos (`IPlans`, [§6.9](#69-planos)): `RegisterSkill`, `RegisterCondition`, `RegisterRecipe`, `Start(agente, plano)`, `StartRecipe`, `BuildRecipe`, `Active`, `ActiveRuns`, `Skills`, `Recipes`, evento `Changed` |
| `Options` | Opções sem código do projeto (painel "Opções" do Studio): `Get<T>(chave)`, `Get(chave, reserva)`, `TryGet`, `Has`, `IsSet`, `Keys`, `Definitions` (vazio no modo antigo) ([§11](#11-opções-sem-código-ctxoptions-e-nativos)) |

`Actions` e `Fire` valem também no modo antigo (lá `Actions` fica vazio).

## 4. Falando com o jogo (SDK)

Tudo passa pelo SDK (`ModBridge.Sdk`); nada fala direto com o jogo.

```csharp
var s = ctx.Session;
var ct = ctx.CancellationToken;

var me = await s.Player.GetLocalAsync(ct);                                  // player.query
await s.Player.SetMovementAsync(forward: 1, duration: TimeSpan.FromSeconds(2), ct: ct); // player.movement
var perto = await s.Npcs.ListAsync(near: me.Position, radius: 16, ct: ct); // npc.query
foreach (var npc in perto)
    await s.Npcs.SayAsync(npc.Id, "Olá!", ct: ct);                          // npc.say
await s.World.SetWeatherAsync("rain", TimeSpan.FromMinutes(5), ct: ct);    // world.weather
await s.World.SpawnEntityAsync("objeto:caneca", new Vec3 { X = x, Y = y, Z = z }, ct: ct);   // world.spawn; no Skyrim, um objeto seu enviado pelo Studio (STUDIO.md)

// Input e captura são do bridge (valem em qualquer jogo, inclusive sem shim)
await ctx.Client.Input.TapKeyAsync("SPACE", focusWindow: "Minecraft", ct: ct);
```

Erros viram exceções (todas herdam `ModBridgeException`):

| Exceção | Código gRPC | Quando |
| --- | --- | --- |
| `CapabilityMissingException` | `UNIMPLEMENTED` | O jogo não tem a capacidade |
| `ModBridgeUnavailableException` | `UNAVAILABLE` | A capacidade existe, mas o lado que a traz não está conectado agora |
| `ModBridgeNotFoundException` | `NOT_FOUND` | Sessão ou entidade inexistente |
| `ModBridgeTimeoutException` | `DEADLINE_EXCEEDED` | O jogo não respondeu em 2 s (pausado, travado) |
| `ModBridgeInvalidArgumentException` | `INVALID_ARGUMENT` | Argumento inválido |
| `ModBridgeFailedPreconditionException` | `FAILED_PRECONDITION` | `session` vazio com 0 ou 2+ sessões |

Ajudantes: `Vec3` (construtor `new Vec3(x, y, z)`, operadores, `DistanceTo`, `Lerp`, `Format`),
`EntityState` (`Id`, `IsPlayer`, `IsNpc`, `IsCompanion`, `DistanceTo`), `GameEvent`
(`Is`, `SourceId`, `TargetId`, `GetString`, `GetDouble`, `GetLong`, `GetBool`, `GetVec3`,
`GetStringList`, `Entity`, `Perception`, `ToHeardSound`), inventário (protocolo 1.3: `Player.GetInventoryAsync` →
`InventoryState` com `FindInHotbar`, `Has`, `CountOf`, `FoodFraction`; categorias em `ItemKinds`; trocar o item da mão
com `SelectSlotAsync`/`SwapHandsAsync`). Os métodos de olhar (`LookAsync`, `TurnAsync`, `LookAtAsync`,
`LookAtEntityAsync`) aceitam `duration:` (mira suave; nulo = automático, `TimeSpan.Zero` = instantâneo) e, no Minecraft,
só terminam quando a mira chega. Leitura de quadros e áudio da memória
compartilhada: `ctx.Client.Media.OpenFrameReader(...)` e `OpenAudioReader(...)`.

Companheiro com itens (protocolo 1.4, [CONTRACTS §17](CONTRACTS.md#17-equipamento-e-mineração-do-companheiro-protocolo-14);
minerar é do host desde o protocolo 1.8 — [abaixo](#mundo-de-blocos-o-host-decide-protocolo-18)):

| Método (`ctx.Session.Companions`) | Capacidade | O que faz |
| --- | --- | --- |
| `GetInventoryAsync(id)` | `companion.inventory` | `InventoryState` do companheiro: `MainHand`, `OffHand`, `Armor`, `Backpack` (barra vazia, sem fome). Ajudantes: `Has(kind)`, `CountOf(kind)` e `FindItem(id ou nome)` |
| `EquipAsync(id, item?, slot = "auto")` | `companion.inventory` | Equipa um item que ele carrega (`item` nulo = escolhe sozinho a melhor arma, armadura e escudo); `slot` em `EquipSlots` (`Auto`, `Main`, `Off`, `Head`, `Chest`, `Legs`, `Feet`). Resposta com `data` `slot` e `item`. Não carrega → `ModBridgeNotFoundException`; slot que não aceita o item → `ModBridgeInvalidArgumentException` |
| `GiveAsync(id, alvo?, item?, count)` | `companion.control` | Como antes; desde a 1.4, `item` nulo = o último item que ele coletou (não a espada da mão) |

```csharp
var c = ctx.Session.Companions;
var inv = await c.GetInventoryAsync(parceiroId, ct);
if (!inv.Has(ItemKinds.Weapon))
    await c.SayAsync(parceiroId, "Estou sem arma: me dá uma espada?", ct: ct);
```

Nome do companheiro (protocolo 1.5, [CONTRACTS §18](CONTRACTS.md#18-nome-do-companheiro-protocolo-15)):
`RenameAsync(id, nome)` (`companion.control`) troca o nome exibido em cima dele, na hora, sem interromper o que ele
está fazendo; o `EntityState.Name` (`ListAsync`, `TryGetAsync`, snapshots) passa a mostrar o novo. O nome vai aparado;
vazio tira o nome visível; mais de 32 caracteres (no Minecraft) → `ModBridgeInvalidArgumentException`. A resposta traz
o dado `name` (o nome aplicado). Para a IA, a ferramenta `mudar_nome(nome)` do `GameToolset.ForCompanion`
([IA.md §6](IA.md#6-ferramentas-de-jogo)).

```csharp
var c = ctx.Session.Companions;
var rotulo = (await ctx.Session.Player.GetPlayersAsync(ct)).Count > 1 ? $"{nome} ({dono})" : nome;   // LAN: mostra o dono
if ((await c.TryGetAsync(parceiroId, ct))?.Name != rotulo)
    await c.RenameAsync(parceiroId, rotulo, ct);
```

Parceiro autônomo e aparência (protocolo 1.6, [CONTRACTS §19](CONTRACTS.md#19-parceiro-autônomo-e-aparência-protocolo-16)):

| Método (`ctx.Session.Companions`) | Capacidade | O que faz |
| --- | --- | --- |
| `CraftAsync(id, item, count = 1)` | `companion.craft` | Fabrica pela receita do jogo com o que carrega (3x3: usa uma mesa a até 4 blocos ou coloca a que carrega e a recolhe). Faltou material → o fim traz `reason = "missing_materials"` e `missing` |
| `PlaceAsync(id, bloco, position = null, pickUpAfter = false, face = null)` | `companion.craft` | Coloca um bloco que carrega (sem posição = à frente dele, no chão). `face` (1.8, `PlaceFaces`: `up`, `down`, `north`, `south`, `east`, `west`; nulo = a melhor) = a face do bloco de **apoio** onde encostar |
| `ExpressAsync(id, face?, duration?, antenna?, skin?)` | `companion.control` | Expressão da viseira (`CompanionFaces`: `Happy`, `Thinking`, `Focused`...; `Auto` volta ao automático) por `duration` (nulo = até outra), a antena (`CompanionAntenna`: `On`, `Off`, `Blink`) e a cor do corpo (`skin`, veja `SetSkinAsync`). Os três nulos → `ArgumentException` |
| `SetSkinAsync(id, cor)` | `companion.control` | Cor do corpo (`CompanionSkins`: `Azul` — a padrão —, `Vermelho`, `Verde`, `Amarelo`, `Roxo`, `Laranja`, `Rosa`, `Grafite`; `Default` volta ao padrão). Aceita apelidos (`"preto"`/`"cinza"` → `grafite`, `"padrão"`); cor desconhecida → `ArgumentException`. Só o corpo muda (viseira, rosto e antena não), vale também desligado, fica salva no mundo e todos veem igual. A cor atual: `EntityState.Skin` (`""` = padrão) |
| `CapabilityFor(request)` (estático) | — | A capacidade que uma ação crua do `ControlAsync` exige |

O `Craft` só confirma o início; o fim chega em `companion.action_finished` (`crafted`/`missing`). As ações "obter",
"procurar" e "cavar escada" da 1.6 (`ObtainAsync`, `ExploreAsync`, `StaircaseAsync`) foram **aposentadas no protocolo
1.8**: agora são do host — [abaixo](#mundo-de-blocos-o-host-decide-protocolo-18). Eventos novos
do parceiro: `companion.healed` (comeu um minério: `item`, `amount`, `health`, `source` = `given`/`backpack`),
`companion.shutdown` (a vida chegou a 0 e ele **desligou** em vez de morrer: `cause`; qualquer ação dá
`ModBridgeUnavailableException` e a ação em andamento termina com `reason = "shutdown"`) e `companion.rebooted`
(religou: `health`). No estado: `Extra["powered"] = false` e `Pose = "shutdown"` enquanto desligado — o atalho é
`EntityState.IsShutDown` (ex.: `(await c.TryGetAsync(id, ct))?.IsShutDown == true`).

```csharp
var c = ctx.Session.Companions;
await c.CraftAsync(parceiroId, "minecraft:stone_pickaxe", ct: ct);         // fim em companion.action_finished

// Eventos/companion.shutdown/Avisar.cs — desligado, ele não age nem fala (UNAVAILABLE): avise de outro jeito
ctx.Log.Warn($"{e.SourceId} desligou ({e.GetString("cause")}): dê um minério a ele para religar");

// cor do corpo: só chama o jogo se mudar ("" = padrão, azul)
if ((await c.TryGetAsync(parceiroId, ct))?.Skin != CompanionSkins.Vermelho)
    await c.SetSkinAsync(parceiroId, CompanionSkins.Vermelho, ct);
```

Companheira humana e RPGs (protocolo 1.9, [CONTRACTS §22](CONTRACTS.md#22-companheira-humana-rpgs-e-skyrim-protocolo-19)) —
valem no Minecraft, no Skyrim e no mock (cada um declara o que tem):

| Método (`ctx.Session.Companions`) | Capacidade | O que faz |
| --- | --- | --- |
| `WaitAsync(id, sandbox = false, radiusM = 0, position = null)` | `companion.control` | Espera parada (ou em `position`); com `sandbox`, passeia/usa móveis no raio (0 = padrão do jogo). Resposta imediata (`data.mode` = `"stay"`/`"sandbox"`); vale até outra ordem |
| `InteractAsync(id, entityId = null, position = null)` | `companion.interact` | Anda até e usa o objeto como o jogador: porta, alçapão, portão, alavanca, botão, baú; no Skyrim também corpo. Os dois nulos = o mais perto à frente. Longa: fim em `companion.action_finished` (`action = "interact"`: `target`, `kind`, `state`; falha `not_found`, `too_far`, `locked`...) |
| `UseAbilityAsync(id, habilidade, targetId = null, position = null)` | `companion.abilities` | Feitiço, grito ou poção do conjunto dela; os nomes vêm em `GetParam(CapabilityNames.CompanionAbilities, "list")`. Alvo vazio = ela mesma ou o alvo do combate. Longa: fim `action = "use_ability"` (falha `unknown_ability`, `no_magicka`, `cooldown`, `no_target`) |
| `SetAppearanceAsync(id, avatar)` | `companion.appearance` | Troca a aparência (Minecraft: preset de cores; Skyrim: avatar do `ModBridge.esp`); os nomes vêm em `GetParam(CapabilityNames.CompanionAppearance, "avatars")`. Nome fora da lista → `ModBridgeInvalidArgumentException` (`unknown_avatar`) |

Complemento do 1.9 ([CONTRACTS §22.9](CONTRACTS.md#229-complemento-objetos-itens-obtidos-estação-e-habilidades-de-ferramenta)):

| Método | Capacidade | O que faz |
| --- | --- | --- |
| `World.GetObjectsAsync(center = null, radiusM = 0, kinds = null, limit = 0, world = null)` | `world.objects` | Os objetos por perto (`WorldObject`: `Id`, `Kind`, `Name`, `Position`, `State`, `Locked`, `LockLevel`, `Base`, `DistanceM`, `Extra`), do mais perto para o mais longe; `Truncated` = havia mais. Kinds em `ObjectKinds` (`Door`, `Container`, `Corpse`, `OreVein`, `Station`, `Light`, `Lever`, `Button`, `Bed`, `Item`, `Other`); `o.Station()` dá o tipo da estação (`CraftStations`). Centro nulo = o jogador; raio 0 = 16 (máximo 64); limite 0 = 64 (máximo 256). O `Id` vale no `InteractAsync`/`ActivateAsync` |
| `Companions.CraftAsync(id, item, count, station)` / `Player.CraftAsync(item, count, station)` | `companion.craft` / `player.tasks` | O craft numa estação (`CraftStations.Forge`... ou o `Id` de um objeto; nulo = a mais perto que serve). Não serve → `reason = "no_station"` |
| `Companions.UseAbilityAsync(id, CommonAbilities.Unlock, objetoId)` | `companion.abilities` | Destranca (falhas `no_lockpick`, `too_hard`, `not_locked`, `too_far`); só se o jogo declarou `unlock` em `params.list` (o mock e o Skyrim; o Minecraft não) |
| `Companions.UseAbilityAsync(id, CommonAbilities.LightTorch)` | `companion.abilities` | Acende a tocha na mão (ou uma luz, com o id dela); fim com `state = "lit"` |

O fim do `interact`/`activate` traz `items` (o que obteve ao saquear ou minerar; `ObjectKinds.ItemsOf(e.Data)`).
Minerar um veio (Skyrim, mock) é interagir com ele; sem picareta → `missing_tool` (`needed = "pickaxe"`).

```csharp
var veio = (await ctx.Session.World.GetObjectsAsync(kinds: [ObjectKinds.OreVein], ct: ct)).Objects.FirstOrDefault();
if (veio is not null)
    await ctx.Session.Companions.InteractAsync(lydiaId, veio.Id, ct: ct); // fim: items = ["...|0x... x1"]
await ctx.Session.Companions.CraftAsync(lydiaId, "Skyrim.esm|0x0001397E", 1, CraftStations.Forge, ct);
```

A ferramenta de IA `procurar_objetos` (`world.objects`; companheira e jogador) lista os objetos com o id para o
`interagir`/`ativar`.

**Regra de controle**: o jogo pode tomar a companheira a qualquer hora (diálogo, cena, carregamento, queda). Sai
`companion.control_released` (`cause`) e, até o `companion.control_restored`, **toda** ordem dá
`ModBridgeUnavailableException` (mensagem com a causa); o estado mostra `Extra["control"] = "game"` e
`Extra["control_cause"]`. A ordem anterior **não** volta sozinha: refaça no evento `companion.control_restored`. Outros
eventos novos: `companion.downed`/`companion.recovered` (no Minecraft, junto com `shutdown`/`rebooted`),
`companion.lost` (longe do dono: `distance_m`, `reason`), `dialogue.line` (`events.dialogue`), `quest.updated`
(`events.quest`) e `location.changed` (`events.location`). No mock, simule com o chat: `/mb dialogue <texto>`,
`/mb scene <ms>`, `/mb downed`, `/mb quest <id> <stage>`, `/mb location <id> <kind>`.

```csharp
var c = ctx.Session.Companions;
await c.WaitAsync(parceiroId, sandbox: true, ct: ct);                       // fica por perto, à toa
if (ctx.Session.Capabilities.Has(CapabilityNames.CompanionInteract))
    await c.InteractAsync(parceiroId, position: porta, ct: ct);            // fim em companion.action_finished

// Eventos/companion.control_restored/Retomar.cs — o jogo devolveu: o host decide o que fazer
await ctx.Session.Companions.FollowAsync(e.SourceId!, ct: ct);
```

Piloto automático do jogador (protocolo 1.7, [CONTRACTS §20](CONTRACTS.md#20-piloto-automático-do-protagonista-protocolo-17)):
o **próprio jogador** age sozinho, como um jogador (exemplo `05-PlayerIA`). Todas devolvem `CommandReply`; argumento
inválido → exceção antes de chamar o jogo.

| Método (`ctx.Session.Player`) | Capacidade | O que faz |
| --- | --- | --- |
| `PathAsync(alvo, arriveDistance = 0)` | `player.tasks` | Caminho **a pé** do jogo até o alvo (não anda). `reply.ToPathResult()` → `Points`, `Reachable`, `Length`, `Reason`. 1.8: sem `allowBuild`/`allowDig` — caminho que cava ou constrói é do host (`VoxelPathfinder`, abaixo) |
| `WalkAsync(pontos, arriveDistance = 0, sprint = false)` | `player.autopilot` | Anda pelos pontos com teclas e mira (pula, nada). Longa: fim em `player.task_finished` (`position`, `reached`; falha `stuck`) |
| `MineBlockAsync(posição, collect = true)` | `player.autopilot` | Mira e quebra o bloco com a ferramenta certa da barra (não anda até ele). Longa: fim com `drop`, `tool`; falha `missing_tool` + `needed`, `protected`, `too_far` |
| `PlaceAsync(posição, bloco, face = null)` | `player.autopilot` | Coloca um bloco do inventário (`PlaceFaces`; nulo = a melhor) |
| `EatAsync(item = null)` | `player.autopilot` | Come (nulo = a comida que mais sacia). Longa: fim com `food`; falha `not_hungry` |
| `CollectAsync(radius = 0)` | `player.autopilot` | Pega os itens do chão em volta. Longa: fim com `items` (lista `"id xN"`) |
| `CraftAsync(item, count = 1)` | `player.tasks` | Fabrica no inventário (3x3 exige mesa a até 4 blocos). `reply.ToCraftResult()` → `Success`, `Crafted`, `Missing`, `Reason` |
| `SmeltAsync(item, count = 1)` | `player.tasks` | Funde numa fornalha perto (responde quando termina; ~10 s por item). Lido como o `CraftAsync` (`no_furnace`, `no_fuel`) |
| `StopTasksAsync()` | uma das duas | Para tudo nos dois lados (solta as teclas); a ação longa termina com `reason = "stopped"` |
| `ActivateAsync(entityId = null, position = null)` | `player.autopilot` | 1.9: ativa um objeto como o jogador (porta, alavanca, baú, corpo; Minecraft: mira e clique direito). Os dois nulos = o que está na mira; não anda. Longa: fim com `target`, `kind`, `state`; falha `too_far`, `not_found`, `locked` |

As longas (`Walk`, `MineBlock`, `Collect`, `Eat`, `Activate`) respondem na hora; o andamento chega em `player.task_progress`
(`action`, `step` — `ponto`, `quebrando`, `coletando`, `comendo` —, `detail`, `progress`) e o fim em
`player.task_finished` (`action`, `success`, `reason`). Uma longa nova interrompe a anterior (`reason = "interrupted"`).
Nomes em `PlayerTaskActions` e `PlayerTaskReasons`. Procurar blocos (o antigo `ScanAsync`, aposentado no 1.8) e
juntar/cavar com o próprio jogador são do host: `VoxelScanner` e `VoxelWorker` com `VoxelBodies.Player(...)` (abaixo).

```csharp
var p = ctx.Session.Player;
if (ctx.Session.Capabilities.HasAll(CapabilityNames.PlayerTasks, CapabilityNames.PlayerAutopilot))
{
    var path = (await p.PathAsync(alvo, arriveDistance: 2, ct: ct)).ToPathResult();
    if (path.Reachable)
        await p.WalkAsync(path.Points, sprint: true, ct: ct);   // fim em player.task_finished
}

// Eventos/player.task_finished/Proximo.cs
if (e.GetString("action") == PlayerTaskActions.MineBlock && e.GetString("reason") == PlayerTaskReasons.MissingTool)
    ctx.Log.Warn($"preciso de {e.GetString("needed")}");
```

### Mundo de blocos: o host decide (protocolo 1.8)

Desde o protocolo 1.8 ([CONTRACTS §21](CONTRACTS.md#21-primitivas-de-mundo-e-decisões-no-host-protocolo-18),
[proposta](propostas/API-PRIMITIVAS.md)) o mod é só uma API: **lê** os blocos, **quebra um** bloco, **põe um** bloco e
**anda** por pontos. Aonde ir, o caminho, quais blocos servem ("pedra" = pedra e pedregulho, não diorito), túnel 3x3 ou
escada, "vem até mim" — tudo isso é do **host**, na biblioteca `ModBridge.Voxels` (já vem no `using` dos scripts). Assim
dá para mudar o comportamento no seu projeto, sem recompilar o mod.

Primitivas (SDK):

| Método | Capacidade | O que faz |
| --- | --- | --- |
| `World.GetBlocksAsync(min, max, includeInfo = false, world = null)` | `world.blocks` | Os blocos da região (inclusiva). Devolve `BlockRegion`: `IdAt(x, y, z)` (`""` = não carregado), `InfoOf(id)` (`Solid`, `Passable`, `Liquid`, `Dangerous`, `Falls`, `Hardness`, `Tool`, `Tier`, `Drop`, `Tags`; só com `includeInfo`), `AirId`, `Cells()`. Regiões grandes são divididas em pedidos de até 32 768 células |
| `Companions.BreakBlockAsync(id, posição, collect = true, ct, anyTool = false, allowBuilding = false)` | `companion.dig` | Quebra **um** bloco ao alcance (Minecraft 5 m), com a ferramenta que carrega. Não anda. Fim em `companion.action_finished` (`action = "break_block"`: `drop`, `tool`; falha `too_far`, `missing_tool` + `needed`, `protected`...) |
| `Companions.WalkAsync(id, pontos, arriveDistance = 0, speed = 1)` | `companion.control` | Anda pelos pontos **sem procurar caminho** (pontos a ~1,5 m; sobe 1, desce até 3). Fim `action = "walk"` (`reached`; falha `stuck`, `unsafe`) |
| `Companions.PlaceAsync(id, bloco, posição, face: ...)` | `companion.craft` | Põe um bloco encostado na face do apoio |

Em cima delas, o `VoxelWorker` faz o trabalho de um jogador, para o companheiro (`VoxelBodies.Companion(sessão, id)`)
ou para o próprio jogador (`VoxelBodies.Player(sessão)`, piloto automático). Todos devolvem `WorkResult` (`Success`,
`Message` — frase pronta em pt-BR —, `Count`, `Reason`):

| Método (`VoxelWorker`) | O que faz |
| --- | --- |
| `GoToAsync(alvo, arrive = 1.5)` | Vai até o ponto pelo pathfinder do host (cava e faz ponte se `AllowDig`/`AllowBuild`, os dois ligados por padrão); anda em trechos e replaneja |
| `ComeToAsync(entityId, distance = 2.5)` | "Vem até mim": chega perto da entidade de verdade (use quando o `follow` do jogo travar) |
| `BreakAtAsync(célula, approach = true)` | Vai até alcançar e quebra um bloco (`BodyResult`, com o `Reason` do jogo) |
| `TunnelAsync(direção, comprimento, width = 1, height = 2)` | Túnel reto L×A (ex.: 3x3); para na água/lava. `direção` nula = para onde está virado (`Facing.North`...) |
| `StaircaseAsync(direção, profundidade, width = 1)` | Escada para baixo |
| `GatherAsync(alvo, quantidade, opções = null)` | "Pega 20 pedras": o que está à vista primeiro (o mais perto, seguindo o veio); sem nada à vista, cava procurando. `GatherOptions`: `Pattern` (`DigPattern.Auto`, `Visible`, `Tunnel`, `Staircase`), `Direction`, `Width`/`Height` (0 = automático: 3x3 para material de volume, 1x2 para minério), `Radius` (24), `MaxDigStages` (48), `MaxDepth` (32) |
| `ObtainAsync(alvo, quantidade, returnTo = null, opções = null)` | A ação completa: fica com **pelo menos** a quantidade (o que já carrega conta), faz a ferramenta se faltar, procura, vai a caverna/ravina/paredão, cava escada até a camada boa e, com `returnTo`, volta |
| `AchieveAsync(item, quantidade, opções = null)` | Consegue um material **ou um item fabricado**, do zero: planeja de trás para frente (`VoxelGame.Goals`: ferramenta, materiais, fornalha), faz o primeiro passo e refaz a conta com a mochila de verdade até ter. Não volta nem entrega |
| `ExploreAsync(alvo, radius = 48)` | Só acha e vai: um recurso ou uma forma (`caverna`, `ravina`, `paredao`/`montanha`), sem minerar |

Propriedades: `Game` (o `VoxelGame`), `Vocabulary`, `Map` (`VoxelMap`), `Progress` (frase e fração), `CanBreak` (regra
extra de "pode quebrar"), `AllowDig`, `AllowBuild`, `Refused` (o que o jogo recusou com `protected`).

`VoxelJobs.Start(sessão, corpoId, nome, (w, c) => ...)` roda um trabalho em **segundo plano** (um por corpo: o novo
cancela o anterior; `corpoId` vazio = o jogador) e devolve o `Task<WorkResult>` — espere ou não. O fim e o andamento
chegam aos scripts como os eventos `host.work_finished` (`action`, `success`, `reason`, `message`, `count`,
`elapsed_ms`, `cancelled`) e `host.work_progress` (`action`, `detail`, `progress`); `VoxelJobs.Stop(sessão, corpoId)`
para. São esses trabalhos que as ferramentas da IA usam (`minerar`, `obter`, `cavar_tunel`... — [IA.md §6](IA.md#6-ferramentas-de-jogo)).

```csharp
var s = ctx.Session;
if (!s.Capabilities.HasAll(CapabilityNames.WorldBlocks, CapabilityNames.CompanionDig))
    return;                                                     // jogo sem o protocolo 1.8

// "pega 20 pedras" num túnel 3x3 para a frente, em segundo plano (o fim também chega em host.work_finished)
var opcoes = new GatherOptions { Pattern = DigPattern.Tunnel, Width = 3, Height = 3 };
var r = await VoxelJobs.Start(s, parceiroId, "gather", (w, c) => w.GatherAsync("pedra", 20, opcoes, c), ct);
await s.Companions.SayAsync(parceiroId, r.Message, ct: ct);   // "peguei 20 de pedra" ou o motivo

// "vem aqui" de verdade (cava e faz ponte se precisar), com o worker direto
await using (var w = new VoxelWorker(VoxelBodies.Companion(s, parceiroId)))
{
    w.Progress = (frase, fracao) => ctx.Log.Info(frase);
    var veio = await w.ComeToAsync(donoId, ct: ct);
}
```

**Personalizar.** O conhecimento do jogo é um `VoxelGame` (`VoxelGame.For(sessão)`, com as palavras,
receitas e blocos do `conhecimento.json` do conector), o MESMO objeto para a sessão inteira: o que o script muda vale também para as
ferramentas da IA (`minerar`, `obter`...) e para os `VoxelJobs`. Para trocar o jogo inteiro, `VoxelGame.Use(sessão,
new MeuJogo())`; `VoxelGame.For("minecraft")` (pelo nome) cria um avulso, que não afeta os outros.

```csharp
// "pedra" também aceita ardósia (e conta o pedregulho de ardósia)
var jogo = VoxelGame.For(s);
var pedra = jogo.Vocabulary.Define("pedra", "pedra",
    blocks: "minecraft:stone|minecraft:cobblestone|minecraft:deepslate|minecraft:cobbled_deepslate",
    items: "minecraft:cobblestone|minecraft:cobbled_deepslate",
    aliases: ["pedregulho", "stone", "rocha"]);

await using (var w = new VoxelWorker(VoxelBodies.Companion(s, parceiroId), jogo))
{
    w.CanBreak = (celula, bloco) => !bloco.Id.EndsWith("_planks");   // nunca quebrar tábuas (casas)
    w.AllowBuild = false;                                            // sem pontes
    var r = await w.GatherAsync(pedra, 20, ct: ct);
}

// num trabalho de VoxelJobs (o worker dele usa o mesmo VoxelGame da sessão: "pedra" já aceita ardósia)
_ = VoxelJobs.Start(s, parceiroId, "gather", (w, c) => w.GatherAsync("pedra", 20, null, c));
```

- **Palavras**: `Vocabulary.Define(chave, nome, blocks, items, underground, bestY, aliases)` troca ou cria; os padrões
  aceitam id, tag (`#minecraft:logs`) e `*` (`minecraft:*_log`), separados por `|`. `Vocabulary.Resolve(texto)` ignora
  acento, maiúscula, plural e artigo ("umas pedras") e aceita id/tag cru.
- **Caminho**: o `VoxelPathfinder` direto aceita custos em `PathOptions` (`WalkCost`, `DigCost`, `BuildCost`,
  `WaterCost`, `MaxDrop`, `MaxNodes`, `NoBreak`, `CanBreak`):

```csharp
var mapa = new VoxelMap(s);
var de = Cell.Of(eu.Position);
var ate = Cell.Of(alvo);
await mapa.EnsureAsync(de, ate, ct);
var caminho = VoxelPathfinder.FindTo(mapa, de, ate, 1.5, new PathOptions { AllowDig = true, DigCost = 10, WaterCost = 20 });
ctx.Log.Info($"{caminho.Reachable}: {caminho.Steps.Count} passos, {caminho.DigCount} blocos a cavar");
```

- **Procurar**: `VoxelScanner.FindAsync(mapa, centro, b => ..., raio)` (blocos, do mais perto ao mais longe) e
  `SitesAsync` (cavernas, ravinas, paredões).
- **Outro jogo**: herde `VoxelGame` (vocabulário, `ToolTier`, `EnsureToolAsync`, `CheapBlocks`).

Limites conhecidos: o parceiro não funde (sem fornalha), então ferramentas de ferro ou melhores falham na cadeia de
ferramentas (`missing_tool`); o mapa só enxerga o que está carregado (`""`); no mock o mundo é um modelo simplificado.

```csharp
// Eventos/host.work_finished/Avisar.cs — o fim de um trabalho do host (source = o corpo)
if (e.GetBool("success") == false && e.GetBool("cancelled") != true)
    ctx.Log.Warn($"{e.SourceId} ({e.GetString("action")}): {e.GetString("message")} [{e.GetString("reason")}]");
```

### Capacidades: confira antes de usar

Cada jogo declara o que sabe fazer. Um script portável confere antes:

```csharp
if (ctx.Session.Capabilities.Has(CapabilityNames.CompanionSpawn))
    await ctx.Session.Companions.SpawnAsync(/* ... */);
else
    ctx.Log.Warn("este jogo não tem companheiro; seguindo sem ele.");
```

Também há `HasAll`, `HasAny`, `Require` (lança se faltar) e `GetParam(capacidade, parâmetro)`.
Parâmetros úteis: `world.query` → `up_axis` (`"y"` no Minecraft e no mock; `"z"` previsto para
Witcher 3 e Cyberpunk e usado no Skyrim, com `units_per_m = 70`); `companion.abilities` → `list` e `companion.appearance` →
`avatars` (os nomes aceitos, 1.9); `player.look` → `convention` (como o jogo mede yaw/pitch).

| Grupo | Capacidades |
| --- | --- |
| Protagonista | `player.query`, `player.movement`, `player.look`, `player.jump`, `player.teleport`, `player.use_item`, `player.attack`, `player.chat`, `player.inventory`, `player.equip`, `player.autopilot`, `player.tasks` |
| Mundo | `world.query`, `world.time`, `world.weather`, `world.block`, `world.blocks`, `world.spawn`, `world.despawn` |
| NPCs | `npc.query`, `npc.goals`, `npc.move_to`, `npc.follow`, `npc.attack`, `npc.look_at`, `npc.animation`, `npc.say` |
| Companheiro | `companion.spawn`, `companion.control`, `companion.inventory`, `companion.dig`, `companion.craft`, `companion.interact`, `companion.abilities`, `companion.appearance` (`companion.mine` e `companion.explore` foram aposentadas no protocolo 1.8) |
| Percepção | `perception.vision`, `perception.hearing` |
| Eventos | `events.entity`, `events.perception`, `events.companion`, `events.dialogue`, `events.quest`, `events.location` |
| Bridge (qualquer jogo) | `input.keyboard`, `input.mouse`, `input.gamepad`, `media.screen`, `media.audio` |

O que cada jogo suporta: página do jogo em [docs/jogos/](jogos/README.md). RPC por capacidade:
[CONTRACTS.md §4](CONTRACTS.md#4-capacidades).

## 5. Biblioteca de comandos (`ctx.Commands`)

Comportamentos que avançam a cada tick, sem bloquear:

```csharp
var c = ctx.Commands;
c.Run(c.Repeat(() => c.Sequence(
        c.Move(forward: 1, duration: TimeSpan.FromSeconds(2)),
        c.Turn(90))),
    slot: "andar");                                 // um slot novo cancela o comportamento anterior do mesmo slot

c.Run(c.Patrol(npcId, [a, b, c2], pause: TimeSpan.FromSeconds(2)), slot: "guarda");
c.Run(c.FollowPlayer(companionId), slot: "seguir");
c.Cancel("guarda");
```

Disponíveis: `GoTo`, `GoToEntity`, `Patrol`, `FollowPlayer`, `ReactToSound`, `Move`, `Turn`,
`Wait`, `WaitUntil`, `Do`, `Sequence`, `All`, `Repeat`; e `Run(comportamento, slot)`,
`Cancel(slot)`, `CancelAll()`, `IsRunning(slot)`. Os comportamentos conferem as capacidades que
usam: se o jogo não tiver, terminam com aviso no log em vez de derrubar o script.

## 6. Modo projeto

### 6.1 Estrutura

```
MeuProjeto/
├── modbridge.project.json   manifesto
├── Principal/               scripts principais (IModScript)
├── Eventos/<tipo>/          um handler por tipo de evento ([OnEvent] + IEventHandler)
├── Acoes/Sincronas/         ações síncronas ([Action] + ISyncAction)
├── Acoes/Assincronas/       ações assíncronas ([Action] + IAsyncAction)
├── Cerebros/                cérebros de IA local ([Brain] + Brain<T>) — §6.7
├── Reflexos/                reflexos que aprendem ([Reflex] + ReflexBrain<T>) — §6.8
├── Planos/                  receitas de planos em JSON (não compiladas) — §6.9
├── Conexoes/                reação à sessão conectar/cair (IConnectionHandler)
└── Compartilhado/           helpers e tipos usados pelas outras pastas
```

```json
{
  "formatVersion": 1,
  "name": "Meu projeto",
  "description": "",
  "sdkVersion": "0.1",
  "tickMs": 50,
  "session": ""
}
```

`session` vazio = a única sessão conectada. A seção opcional `ai` declara os perfis de IA local
([IA.md §4](IA.md#4-perfis-ai-no-manifesto)). Todos os `*.cs` (recursivo, exceto `bin/`, `obj/`,
`.state/` e `.studio/`) são compilados **juntos**, então handlers, ações e helpers se enxergam. As
pastas são convenção (o runtime acha os componentes pelos tipos e atributos), mas o Studio usa
as pastas para modelos e validações (regras `MB0001`–`MB0010`, [STUDIO.md §4.2](STUDIO.md#42-validação-e-regras-mb)).

Estado: cada componente tem o seu `ctx.State`, preservado entre recargas pelo nome completo da
classe. Erro de compilação em qualquer arquivo mantém a versão anterior do projeto rodando.

### 6.2 Principal

Igual ao [§2](#2-o-script-principal-imodscript). Use para o que roda o tempo todo (`OnTick`) e
para preparar o mundo no `OnStart`.

### 6.3 Eventos

Um handler por pasta `Eventos/<tipo>/`, com o tipo no atributo:

```csharp
// Eventos/entity.died/ContarQuedas.cs
[OnEvent("entity.died")]
public sealed class ContarQuedas : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var total = ctx.State.Increment("mortes");
        ctx.Log.Info($"{e.SourceId} morreu ({e.GetString("cause")}); total: {total}");
        return Task.CompletedTask;
    }
}
```

- Curingas: `[OnEvent("entity.*")]` (pasta `Eventos/entity.*/`) ou `[OnEvent("*")]`.
- Vários `[OnEvent]` na mesma classe são permitidos.
- Cada classe tem a sua fila: `HandleAsync` recebe um evento de cada vez. Um erro vai para o log e
  não derruba nada.
- Filtro por entidade: `[OnEvent("companion.interact", EntityId = "...")]` (casa com `source` ou
  `target`).
- Tipos válidos: o catálogo do [§7](#7-catálogo-de-eventos). Tipo desconhecido gera o aviso
  `MB0002` no Studio.

### 6.4 Ações síncronas × assíncronas

Ações são operações **com nome**, chamáveis de qualquer parte do projeto (`ctx.Actions`) e pelo
botão "Executar ação" do Studio.

| | Síncrona (`ISyncAction`) | Assíncrona (`IAsyncAction`) |
| --- | --- | --- |
| Assinatura | `void Run(ScriptContext ctx, ActionArgs args)` | `Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)` |
| Duração | Roda **inteira na hora**, dentro do tick de quem chamou | Pode durar vários ticks |
| Espera o jogo? | **Não.** Comandos ao jogo saem com `ctx.Fire(...)` (sem `await`); a resposta não volta para a ação | **Sim.** Pode dar `await` em respostas do jogo, esperar tempo, esperar eventos |
| Cancelamento | Não se aplica (já terminou) | Pelo `ct` (`ctx.Actions.Cancel("nome")`, recarga, parada) |
| Use para | Decisões instantâneas, alternar modos, ajustar estado, disparar um comando | Sequências: andar até um ponto **e depois** falar, patrulhar, ondas de inimigos |
| Pasta | `Acoes/Sincronas/` | `Acoes/Assincronas/` |

Exemplo síncrono: alternar um modo e disparar um comando sem esperar.

```csharp
// Acoes/Sincronas/VirarDia.cs
[Action("virar-dia", Description = "Ajusta a hora do dia (ms desde o início do dia)")]
public sealed class VirarDia : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args)
    {
        if (!ctx.Session.Capabilities.Has(CapabilityNames.WorldTime)) return;
        var ms = args.Get("ms", 0L);
        ctx.State.Set("ultima_hora", ms);
        ctx.Fire(() => ctx.Session.World.SetTimeAsync(ms), "SetTime");   // sem await
    }
}
```

Exemplo assíncrono: patrulha que dura até ser cancelada.

```csharp
// Acoes/Assincronas/Patrulha.cs
[Action("patrulha", Description = "Leva um NPC por uma rota até ser cancelada",
        Concurrency = ActionConcurrency.Replace)]
public sealed class Patrulha : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var npcId = args.Get<string>("npc");
        var inicio = (await ctx.Session.Npcs.GetAsync(npcId, ct)).Position;
        Vec3[] rota = [inicio + new Vec3(5, 0, 0), inicio + new Vec3(5, 0, 5), inicio];

        while (!ct.IsCancellationRequested)
        {
            foreach (var ponto in rota)
            {
                await ctx.Session.Npcs.MoveToAsync(npcId, ponto, ct: ct);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
    }
}
```

Chamando ações:

```csharp
ctx.Actions.Run("virar-dia", ActionArgs.Of(("ms", 0L)));                 // síncrona: roda agora
ctx.Actions.Run("patrulha", ActionArgs.Of(("npc", id)));                 // assíncrona: começa em segundo plano
await ctx.Actions.RunAsync("patrulha", ActionArgs.Of(("npc", id)), ct);   // assíncrona: espera terminar
if (ctx.Actions.IsRunning("patrulha")) ctx.Actions.Cancel("patrulha");
```

`Run` não espera: a síncrona roda na hora, a assíncrona começa em segundo plano. `RunAsync`
devolve a tarefa da execução (para a síncrona, uma tarefa já concluída). Também há
`Contains(nome)` e `List()`, que devolve `ActionInfo(Name, Kind, Description, Concurrency, File)`.

**Concorrência** (`Concurrency` no atributo): o que acontece quando a ação é chamada de novo
enquanto ainda roda.

| Valor | Comportamento |
| --- | --- |
| `Replace` (padrão) | Assíncrona: cancela a execução em andamento (pelo `ct`) e começa a nova. Síncrona: espera a anterior terminar (igual a `Queue`) |
| `Queue` | Entra na fila: começa quando as anteriores terminarem |
| `Parallel` | Roda junto com as outras execuções (cuidado com estado compartilhado) |
| `Skip` | Ignora a chamada se já houver uma execução em andamento |

Cancelamento por `Replace`, `Cancel`, recarga ou parada não é tratado como erro.

Regras do Studio para ações: `MB0003` (ação na pasta errada), `MB0004` (`await`, `.Result`,
`.Wait()` ou `GetAwaiter().GetResult()` numa ação síncrona) e `MB0005` (dois `[Action]` com o mesmo
nome, erro).

### 6.5 Conexões

```csharp
// Conexoes/Conexao.cs
public sealed class Conexao : IConnectionHandler
{
    public Task OnConnectedAsync(ScriptContext ctx)
    {
        ctx.Log.Info($"conectado a {ctx.Session.Game} ({ctx.Session.Capabilities.Count} capacidades)");
        return Task.CompletedTask;
    }

    public Task OnDisconnectedAsync(ScriptContext ctx, string reason)
    {
        ctx.Log.Warn($"sessão caiu: {reason}");
        return Task.CompletedTask;
    }
}
```

Use para preparar o mundo quando o jogo conecta (criar o companheiro, ajustar a percepção) e para
limpar estado quando cai.

### 6.6 Compartilhado

Classes comuns (sem implementar as interfaces acima):

```csharp
// Compartilhado/Rotas.cs
public static class Rotas
{
    public static Vec3[] Quadrado(Vec3 centro, double lado) =>
    [
        centro + new Vec3(lado, 0, 0),
        centro + new Vec3(0, 0, lado),
        centro - new Vec3(lado, 0, 0),
        centro - new Vec3(0, 0, lado),
    ];
}
```

No projeto há **uma** cópia desse código para todos os componentes (no modo antigo, cada script
recebe a sua). Mesmo assim, campos estáticos são zerados a cada recarga: estado durável vai em
`ctx.State`.

### 6.7 Cérebros

Um **cérebro** é um componente que, a cada ciclo, **percebe** o jogo, pede uma **decisão** à IA local e **age**.
Fica em `Cerebros/`, com `[Brain]`, derivado de `Brain<TDecisão>` (decisão tipada, via JSON) ou de `Brain`
(texto livre ou só ferramentas):

```csharp
// Cerebros/Vigia.cs
[Brain("vigia", EveryMs = 3000, WakeOn = ["player.chat"])]
public sealed class Vigia : Brain<Vigia.Decisao>
{
    public sealed record Decisao(string Acao, string? Fala);

    protected override string SystemPrompt => "Você controla um personagem do jogo. Responda só com a decisão.";

    protected override void Perceive(Perception p, BrainCycle cycle) =>
        p.Context().Prompt("Decida o que fazer agora.");

    protected override Task ActAsync(Decisao d, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        ctx.Log.Info($"decisão: {d.Acao} {d.Fala}");
        return Task.CompletedTask;
    }

    // Motor fechado ou erro de IA: decisão reserva (null = não age neste ciclo).
    protected override Decisao? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) => null;
}
```

- Ciclo: no início, a cada `EveryMs` e a cada evento de `WakeOn`. **Sem fila**: o que chega durante um ciclo vira
  "pendente" e roda logo depois; evento de `WakeOn` que chega enquanto a IA pensa cancela essa chamada.
- `DryRun = true` decide e registra sem agir; `ctx.Brains.SetDryRun("vigia", false)` passa a agir.
- `Tools(ctx)` (só com `Brain`/`string`) entrega ferramentas de jogo ao modelo, ex.:
  `GameToolset.ForCompanion(ctx.Session, id)`.
- Detalhes (percepção, votação entre perfis, limites, Studio): [IA.md §8](IA.md#8-cérebros).

### 6.8 Reflexos

Fica em `Reflexos/`, com `[Reflex("nome", TickMs = 150)]`, derivado de `ReflexBrain<TSentido>` — o nível 1 do
aprendizado: age a cada tique, **com ou sem IA**, e aprende com o que acontece depois de cada decisão.
`Configure` declara tudo; o resto (decidir, explorar com segurança, dar crédito às decisões certas, gravar) é do motor
do aprendizado:

```csharp
// Reflexos/Guarda.cs
[Reflex("guarda", TickMs = 150)]
public sealed class Guarda : ReflexBrain<Guarda.Sentido>
{
    public sealed class Sentido { public string? MeuId { get; init; } public string? Ameaca { get; init; } public double? Distancia { get; init; } }

    protected override void Configure(ReflexBuilder<Sentido> r, ScriptContext ctx)
    {
        r.Perception(Perception<Sentido>.Create((c, ct) => LerAsync(c, ct)));   // nulo = nada a perceber agora
        r.Subject(s => s.MeuId);
        r.Category("ameaca", s => s.Ameaca, "ameaça");
        r.Buckets("distancia", s => s.Distancia, [0, 2, 4, 8, 16], "distância", "blocos");
        r.Action("recuar", "afasta-se da ameaça").When(s => s.Ameaca is not null).Run((c, s, ct) => RecuarAsync(c, ct));
        r.Impact("levei_dano", "eu levo dano").On(EventTypes.EntityDamaged).Victim(Who.Self).PerAmount(-0.5);
        r.Prior("ameaca=creeper", "recuar", 2);   // bom senso inicial
    }
}
```

- **Percepção**: características categóricas, sim/não (`sim`/`nao`), números em faixas (`2-4`) e combinações; quem é
  quem (`Subject`, `Owner`, `Allies`); perigo crítico (`Critical`: não explora).
- **Ações**: `When`, `Cooldown`, `Duration` (padrão 600 ms), `Target` (crédito causal), `Run` (só dispara o comando).
  "nada" existe sempre. `Forbid(ação).When(...)` = nunca; `Force(ação).When(...)` = emergência.
- **Impactos**: por evento (`On` + `Victim`/`Attacker` + `Value`/`PerAmount`), contínuos (`While(...).PerSecond`) e
  manuais (`ctx.Reflexes.Reward`).
- **Nível 2** (opcional): `r.Choose(c => c.Motor())` — o motor-llm escolhe a tática quando a situação muda.
- Prioridade: com o reflexo agindo, `ctx.Reflexes.IsActive("guarda")` é verdadeiro e os cérebros esperam.
- `ctx.Reflexes`: `Reward`, `IsActive`, `Start`/`Stop`, `Training`, `Reset`, `SnapshotAsync`.
- O aprendizado sobrevive ao hot reload e fica em `.state/aprendizado/<nome>/`; o Studio mostra e edita no painel
  **Aprendizado**. Para um companheiro há o pacote pronto (`CompanionReflex`).
- Detalhes (modelo, crédito, árbitro, memória): [IA.md §8.1](IA.md#81-três-níveis-reflexo-escolher-e-deliberação).

### 6.9 Planos

Uma ação complexa ("pega 3 de ferro") vira um **plano**: passos simples que o projeto sabe fazer (**habilidades**), em
sequência, com condições, prazo e alternativas. O projeto registra as peças; o ModBridge roda o plano e o Studio mostra
tudo na aba **Planos**. Contrato: [propostas/NIVEL-4-E-PLANOS.md §9.1](propostas/NIVEL-4-E-PLANOS.md).

```csharp
// Principal/Planos.cs — registra no OnStart (de novo a cada recarga)
public void OnStart(ScriptContext ctx)
{
    // Habilidade: recebe os argumentos do passo e o token do passo (prazo, cancelar, revisão).
    ctx.Plans.RegisterSkill("minerar", "minera um bloco: item, quantidade", async (s, args, ct) =>
    {
        var item = args.Get<string>("item") ?? "stone";
        var quantidade = args.Get("quantidade", 1);
        for (var i = 1; i <= quantidade; i++)
        {
            await MinerarUmAsync(s.Ctx, item, ct);        // cancelou = mande o jogo parar
            s.Report($"minerando {i}/{quantidade}", i / (double)quantidade); // zera o relógio de "parado"
        }

        return SkillResult.Ok();                           // ou SkillResult.Fail("sem picareta")
    });

    // Condição: "tem:raw_iron>=3" chama test(ctx, "raw_iron>=3"); "noite" chama test(ctx, null).
    ctx.Plans.RegisterCondition("tem", (c, arg) => TemNaMochila(c, arg));

    // Receita em código (uma em Planos/*.json com o mesmo nome vence).
    ctx.Plans.RegisterRecipe("obter_pedra", "pedra com picareta", (c, args) => new Plan("", $"Conseguir {args.Get("quantidade", 3)} pedras",
        [new PlanStep("pedra", "minerar", new Dictionary<string, object?> { ["item"] = "stone", ["quantidade"] = args.Get("quantidade", 3) }, "Minerar pedra")],
        PlanOrigins.Recipe));
}

// Em qualquer lugar (ação, cérebro, evento):
var run = ctx.Plans.StartRecipe("parceiro", "obter_ferro", ActionArgs.Of(("quantidade", 3)),
    new PlanStartOptions(Order: "pega 3 de ferro", OrderFrom: "Steve", Said: "Deixa comigo!"));
ctx.Plans.Changed += e => { if (e.Kind == PlanEventKind.Finished) ctx.Log.Info($"{e.Run.Plan.Goal}: {e.Run.Status}"); };
```

- **Agente**: qualquer nome (`"parceiro"`, `"jogador"`...); um plano ativo por agente — o novo cancela o velho.
- **Passo** (`PlanStep`): `Id`, `Skill`, `Args`, `Description`, `SkipIf` (condições, E: todas verdadeiras → pula),
  `DoneWhen` (confere o sucesso depois da habilidade; numa falha, se já confere, vale como feito), `Timeout` (padrão
  5 min), `Alternatives` (se falhar, tenta estas em ordem). Ids repetidos ganham `_2`, `_3`...
- **Condições**: `nome:arg`, `nome` ou `nome<op>valor` (`vida>=50` → `test(ctx, ">=50")`); `!` nega. Desconhecida ou
  com erro = falsa (e um aviso no log). Nos nativos do Minecraft: `tem`, `perto_do_dono`, `noite`, `dia`, `vida`.
- **Runner**: um passo por vez. Falhou com as alternativas → o nível 4, se ligado ([IA.md §8.3](IA.md#83-nível-4-refletir)),
  decide antes de desistir — sem parar o agente: o passo é tentado de novo enquanto a IA pensa, e a decisão troca o
  que ele faz se mudar algo; sem ele, o plano falha. **Parado** = 15 s sem `Report` nem fim → evento `Stalled` (não
  cancela). Prazo esgotado ou `Cancel` → o token da habilidade é cancelado (ela tem 2 s para parar).
- **`PlanRun`**: `Plan` (o atual), `CurrentIndex`, `Status` (`Running`, `Succeeded`, `Failed`, `Cancelled`,
  `WaitingAnswer`), `History` (passos feitos: estado, tempo, motivo, alternativa, andamento), `Revisions`, `Completion`;
  `Revise(plano, motivo, fala)` troca os passos que faltam (os feitos ficam; o objetivo vazio = o mesmo),
  `Adjust(passo, args, motivo, fala)` muda argumentos (o passo rodando recomeça), `Ask(pergunta, motivo, proposta?)` →
  `WaitingAnswer` até `Answer(sim)`, `Cancel(motivo)`.
- **Eventos** (`Changed`, na thread do plano): `Started`, `StepStarted`, `StepProgress`, `StepSkipped`,
  `StepSucceeded`, `StepFailed`, `Stalled`, `Revised`, `Adjusted`, `WaitingAnswer` (fale a pergunta, `Detail`),
  `Answered`, `Finished`.
- **Receitas em JSON** (`Planos/*.json`, editáveis no Studio; relidas sozinhas quando mudam). `{arg}` é trocado pelos
  argumentos (`"{quantidade}"` sozinho vira o valor, com o tipo); `"padroes"` dá os valores sem argumento. No projeto
  vinculado a um nativo, valem as do nativo (só leitura; para editar, "tornar seu").

```json
{
  "receita": "fazer_tochas",
  "descricao": "Faz tochas com carvão e graveto",
  "objetivo": "Fazer {quantidade} tochas",
  "padroes": { "quantidade": 4 },
  "passos": [
    { "id": "carvao", "habilidade": "obter", "args": { "item": "coal", "quantidade": 1 }, "descricao": "Conseguir carvão",
      "pular_se": ["tem:coal"], "prazo_s": 120,
      "alternativas": [ { "id": "carvao_mod", "habilidade": "obter_mod", "args": { "item": "coal" } } ] },
    { "id": "tochas", "habilidade": "fabricar", "args": { "item": "torch", "quantidade": "{quantidade}" },
      "pronto_quando": ["tem:torch>={quantidade}"] }
  ]
}
```

- **Histórico**: as últimas 50 execuções em `.state/planos/historico.jsonl` (no vinculado, na pasta de dados do
  nativo). A recarga (hot reload) cancela os planos em andamento; as habilidades são registradas de novo pela versão nova.

**O que ele faz agora.** `ctx.ShowNow(new ProjectNow(what, why, next, since, controls))` preenche a linha **Agora** do painel Planos;
`null` a esconde. `controls` são botões: o rótulo e o nome de uma ação do projeto.

```csharp
ctx.ShowNow(new ProjectNow("juntando madeira", "não temos nenhuma", "fazer uma picareta", DateTimeOffset.UtcNow,
    new Dictionary<string, string> { ["Parar"] = "pausar-autonomia" }));
```

## 7. Catálogo de eventos

Fonte: [CONTRACTS.md §5](CONTRACTS.md#5-eventos) e o mapa evento → capacidade do
[STUDIO-CONTRACTS.md §2](STUDIO-CONTRACTS.md#2-api-do-modo-projeto-modbridgescripting-namespace-modbridgescripting).
Um evento só chega se a sessão tiver a capacidade da coluna "Capacidade".

| Tipo | Capacidade | Origem | Conteúdo |
| --- | --- | --- | --- |
| `session.opened` / `session.closed` | nenhuma | bridge | data: `game`, `reason` |
| `entity.spawned` | `events.entity` | shim | payload `entity` (`e.Entity`) |
| `entity.removed` | `events.entity` | shim | source |
| `entity.died` | `events.entity` | shim | source = quem morreu, target = quem matou; data: `cause` |
| `entity.damaged` | `events.entity` | shim | source = atingido, target = atacante; data: `amount`, `cause` |
| `entity.target_changed` | `events.entity` | shim | source = NPC, target = novo alvo (vazio = nenhum) |
| `entity.goal_changed` | `events.entity` (goals vêm de `npc.goals`) | shim | source = NPC; data: `goal`, `running` (bool), `priority` |
| `entity.updated` | nenhuma (opt-in) | bridge | payload `entity`; só chega se a assinatura pedir `include_entity_updates` |
| `player.chat` | `events.entity` | shim | source = remetente; data: `message` |
| `player.task_progress` | `player.autopilot` | shim | (1.7) source = jogador; data: `action`, `step`, `detail`, `progress` (0..1, opcional) |
| `player.task_finished` | `player.autopilot` | shim | (1.7) source = jogador; data: `action`, `success`, `reason` (na falha) e os dados da ação (`walk`: `position`, `reached`; `mine_block`: `block`, `drop`, `collected`, `tool`, `needed`; `collect`: `items`; `eat`: `item`, `food`) |
| `sound.played` | `perception.hearing` | shim | source = emissor (se houver); data: `sound`, `position` (vec3), `volume`, `category` |
| `perception.changed` | `events.perception` | shim | source = observador; payload `perception`; data: `gained_seen`, `lost_seen`, `heard` |
| `companion.interact` | `events.companion` | shim | source = jogador, target = companheiro; data: `hand`, `item`, `sneaking` |
| `companion.action_finished` | `events.companion` | shim | source = companheiro; data: `action`, `success`, `reason` (na falha); no `mine` (1.4) também `mined`, `items` (lista `"id xN"`) e `needed` (com `reason = "missing_tool"`); 1.6: `craft` → `crafted`/`missing`, `explore` → `found`/`best_kind`/`visible_targets`, `obtain` → `obtained`/`extras`/`steps`, `staircase` → `dug`/`depth`; `reason = "shutdown"` se ele desligou |
| `companion.item_received` | `events.companion` | shim | (1.4) source = quem deu, target = companheiro; data: `item`, `count`, `from`, `source` (`click`/`thrown`), `slot` (`main`, `off`, `head`, `chest`, `legs`, `feet`, `backpack`), `equipped` |
| `companion.task_progress` | `events.companion` | shim | (1.6) source = companheiro; data: `action`, `step`, `detail`, `progress` (0..1, opcional) |
| `companion.healed` | `events.companion` | shim | (1.6) source = companheiro; data: `item`, `amount`, `health`, `source` (`given`/`backpack`) |
| `companion.shutdown` | `events.companion` | shim | (1.6) source = companheiro; data: `cause` — desligou em vez de morrer |
| `companion.rebooted` | `events.companion` | shim | (1.6) source = companheiro; data: `health` — religou |

Leitura dos dados: `e.GetString("cause")`, `e.GetDouble("amount")`, `e.GetBool("sneaking")`,
`e.GetVec3("position")`, `e.GetStringList("gained_seen")`. Os nomes também existem como
constantes em `EventTypes` (`EventTypes.EntityDied`, `EventTypes.CompanionItemReceived`...).

```csharp
// Eventos/companion.item_received/Agradecer.cs
[OnEvent("companion.item_received")]
public sealed class Agradecer : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        var item = e.GetString("item") ?? "isso";
        var onde = e.GetBool("equipped") == true ? $" (já equipei: {e.GetString("slot")})" : "";
        await ctx.Session.Companions.SayAsync(e.TargetId, $"Valeu pelo {item}!{onde}", ct: ctx.CancellationToken);
    }
}

// Eventos/host.work_finished/FimDaMineracao.cs — o fim de um "gather" do VoxelJobs (protocolo 1.8)
if (e.GetString("action") == "gather" && e.GetBool("success") == false && e.GetString("reason") == "missing_tool")
    ctx.Log.Warn($"o parceiro não minerou: {e.GetString("message")}");
```

## 8. Boas práticas

- **Nunca bloqueie.** Nada de `.Result`, `.Wait()`, `GetAwaiter().GetResult()` ou `Thread.Sleep`:
  eles seguram o tick de todo o script. Use `await`, `ctx.Time.Every(...)`, `Task.Delay(..., ct)`
  ou os comportamentos (`Commands.Wait`, `WaitUntil`). Em ações síncronas, dispare com
  `ctx.Fire(...)`.
- **Trabalho longo vai para uma ação assíncrona** ou para `ctx.Commands`, não para dentro de um
  único `OnTick`/handler.
- **Cancelamento:** passe `ctx.CancellationToken` (ou o `ct` da ação) para toda chamada ao SDK e
  todo `Task.Delay`. Assim a recarga e o Ctrl+C param tudo na hora.
- **Handlers idempotentes:** eventos podem se perder (o bridge descarta os mais antigos de um
  assinante lento, e o host descarta o excesso de pendentes) e o código pode recarregar no meio de
  uma sequência. Escreva
  handlers que possam rodar de novo sem estragar nada: confira o estado do jogo antes de agir
  (o companheiro já existe? o NPC já está andando?) e guarde marcos em `ctx.State`.
- **Confira capacidades** antes de usar algo opcional; o mesmo projeto deve rodar no `mock` e em
  outros jogos.
- **Não vaze nada entre versões:** nada de `_ = Task.Run(...)` solto, timers ou eventos estáticos
  vivos depois do `OnStop`. Eles seguram o assembly antigo na memória e impedem a descarga.
- **Estado pequeno e serializável:** `ctx.State` vira JSON a cada recarga; guarde IDs e números,
  não objetos do SDK.
- **IDs são do jogo:** guarde o `Id` das entidades que você cria e trate `NOT_FOUND` (a entidade
  pode ter morrido ou sumido).
- **Sem nomes de um jogo só no caminho principal:** tipos como `minecraft:villager` só dentro de
  um `if (ctx.Session.Game == "minecraft")`, ou em parâmetros. Projetos feitos para um jogo só ficam
  numa pasta do jogo (`host/examples/minecraft/`) e dizem no `LEIAME.md` se servem a outros jogos
  (`Compatível com outros jogos: sim/não (motivo)`); mesmo assim, só usam o SDK e tratam o "não" do
  jogo (`CapabilityMissingException`, `ModBridgeUnavailableException`) com um aviso, sem erro.
- **Logue com moderação no `OnTick`:** use `ctx.Time.Every` para não inundar o console.

## 9. IA local (`ctx.Ai()`)

O host fala com o **motor-llm** (`MotorLLM.exe`), que roda os modelos nesta máquina — por padrão nada sai do
computador (modelos online `provedor:modelo` são opcionais e só com o aceite: [IA.md §4.2](IA.md#42-modelos-online-opcional)).
O motor é **opcional**: sem ele o projeto roda igual, e as variantes `...OrDefault...` devolvem a resposta reserva.
Guia completo: [IA.md](IA.md).

```csharp
var ct = ctx.CancellationToken;

// print + prompt + system + contexto do jogo, numa linha (perfil padrão do projeto):
var visto = await ctx.Ai().Prompt("O que está acontecendo agora?").WithSystem("Responda em uma frase.")
    .WithScreen().WithContext().AskOrDefaultAsync("não consegui olhar agora", ct);

// decisão tipada: o modelo só pode responder JSON no esquema do record
// (Reacao é um record seu, ex.: public sealed record Reacao(Escolha Escolha, string Fala); enum Escolha { Fugir, Lutar, Ignorar })
var r = await ctx.Ai("rapido").DecideAsync<Reacao>("Um zumbi me atacou. O que faço?", ct: ct);

// conversa com histórico no motor (por nome; continua depois de um hot reload)
var fala = await ctx.Ai().Conversation($"npc-{npcId}", system: "Você é um guarda.").AskAsync(mensagem, ct);
```

| Para… | Use |
| --- | --- |
| saber se o motor está no ar | `await ctx.Ai().IsAvailableAsync(ct)` |
| pergunta simples | `ctx.Ai().AskAsync(prompt, system?)` ou `AskOrDefaultAsync(prompt, reserva)` |
| decisão tipada | `ctx.Ai().DecideAsync<T>(prompt)` ou `...Prompt(p).DecideOrDefaultAsync(reserva, ct)` |
| olhar a tela | `ctx.Ai().LookAsync(prompt)` (= `Prompt(p).WithScreen()`) |
| montar o pedido | `Prompt` · `WithSystem`/`AppendSystem` · `WithContext(GameContext...)` · `WithFacts` · `WithScreen` · `WithImage` · `InConversation` · `WithGameTools` · `MaxTokens` · `Temperature` · `Profile` · `Tag` |
| várias IAs | `VoteAsync<T>(["visao", "rapido"])` (maioria) e `RouteAsync(classificador, rotas)`; reserva automática pelo `fallback` do perfil |
| fato para o contexto | `ctx.AiMemory().Note("O jogador pediu madeira.")` |
| cliente cru | `ctx.Llm()` (`MotorLlmClient`: `AskAsync`, `Session(nome)`, `AskJsonAsync<T>`, `DescribeImageAsync`, `StreamAsync`) |

Erros: `AiUnavailableException` (motor fechado), `AiTimeoutException`, `AiRateLimitedException`,
`AiNotSupportedException` (nenhum perfil serve: modelo ausente, sem imagem/JSON/ferramentas) — todas derivam de
`AiException`. `OperationCanceledException` passa direto (parada ou recarga). Scripts **não** assinam eventos
estáticos da IA (`AiTrace.Recorded`, `ModelChanged`): isso seguraria o assembly antigo no hot reload.

## 10. Memória de personagem (`ctx.Memory`)

`ctx.Memory("Lia")` devolve a memória persistente da Lia: **fatos** (`SetFact`/`GetFact`), **lembranças**
(`Remember`, `Recall`, `Recent`), **relações** (`Met`, `Adjust`, `About`) e um **resumo** das lembranças antigas. Ela
vive no host (sobrevive ao hot reload, a mesma instância antes e depois), é gravada sozinha alguns segundos depois de
cada mudança, ao recarregar e ao parar, e volta na próxima execução. Por padrão vale para o **mundo atual** (o save do
singleplayer ou o servidor, pelo `save_id` do jogo; sem ele, `<jogo>-padrao`); `ctx.Memory("Lia", global: true)` vale
para todos os mundos.

```csharp
var lia = ctx.Memory("Lia");
var encontro = lia.Met(quem);                                  // encontros + 1
if (encontro.Meetings == 1) lia.Remember($"Conheci {quem}.", about: [quem], importance: 0.8);
lia.SetFact("conversas", lia.GetFact("conversas", 0) + 1);
lia.Adjust(quem, +0.05, "veio conversar");                     // afinidade de -1 a 1
var lembrancas = lia.Recall("bolo", about: quem);              // sem acento/maiúsculas, mais recentes e importantes
```

Arquivos em `<projeto>/.state/memoria/<mundo>/<nome>.json` (padrão) ou `<projeto>/.state/memoria.db` com
`"memory": { "storage": "sqlite" }` no manifesto. Com a IA, `WithMemory(lia, about)` põe a memória no contexto do
pedido e `GameToolset....WithMemory(lia)` deixa a IA anotar sozinha. Guia completo, formatos, compactação e Studio:
[MEMORIA.md](MEMORIA.md).

## 11. Opções sem código (`ctx.Options`) e nativos

Um projeto pode declarar **opções** que o usuário ajusta no Studio (painel **Opções**, um formulário) sem tocar no código.
A declaração fica na lista `"options"` do `modbridge.project.json` — do **nativo**, num projeto que usa um nativo, ou do
próprio projeto — e os valores escolhidos em `"optionValues"` do manifesto do projeto:

```json
"options": [
  { "key": "nome",    "label": "Nome do parceiro", "type": "string", "default": "Bia", "help": "Como ele se apresenta." },
  { "key": "raio",    "label": "Raio de busca",    "type": "int",    "default": 16, "min": 4, "max": 64 },
  { "key": "volume",  "type": "double", "default": 0.8 },
  { "key": "falante", "type": "bool",   "default": true },
  { "key": "humor",   "type": "choice", "default": "alegre", "choices": ["alegre", "sério", { "value": "bravo", "label": "Bravo" }] }
],
"optionValues": { "nome": "Lia", "raio": 24 }
```

- Tipos: `string`, `int`, `double`, `bool`, `choice` (`choices`: textos ou `{value, label}`); `min`/`max` opcionais nos
  números; `help` aparece no formulário; sem `label` vale a `key`. Itens sem `key` são ignorados.
- Leitura nos scripts (chaves sem diferença de maiúsculas):

```csharp
var nome = ctx.Options.Get<string>("nome");     // o valor salvo, senão o "default" do manifesto
var raio = ctx.Options.Get("raio", 16);         // com reserva: nunca lança
if (ctx.Options.Has("humor")) ctx.Log.Info($"humor: {ctx.Options.Get<string>("humor")}");
if (ctx.Options.TryGet<bool>("falante", out var falante) && falante) { /* ... */ }
```

  `Get<T>(chave)` lança `KeyNotFoundException` se a opção não tem valor (nem salvo nem padrão) e `InvalidCastException`
  se não converte (aceita `string`, `bool`, `int`, `long`, `double`, `float`, `decimal`, enums pelo nome, `JsonElement` ou
  o que o `JsonSerializer` ler). `IsSet(chave)` diz se o projeto tem um valor salvo; `Definitions` traz as declarações.
- Mudou no painel com o projeto rodando: o manifesto é gravado e o `ProjectHost` **recarrega** (hot reload; as opções
  entram no hash da versão), então o `OnStart` da versão nova já vê os valores novos e o `ctx.State` continua.
- Sem o Studio: `ScriptProject.SetOptionValues(...)` confere e grava (`null` volta ao padrão).

**Nativos** são projetos prontos que vêm com o ModBridge (`host/nativos/<id>`, ex.: o parceiro com e sem IA). Um projeto
vazio pode **usar** um nativo (`"nativeRef": "<id>"` no manifesto): o host compila os `.cs` do nativo (da pasta do app,
que atualiza junto com o ModBridge), herda dele `tickMs` e as seções `ai`/`memory` que o projeto não tiver, e o estado
(`ctx.State`, `ctx.Memory`) fica em `<dados do ModBridge>/nativos/<id>/.state`. "Tornar este projeto seu" copia os
arquivos e o estado para o projeto e troca `nativeRef` por `"nativeOrigin": {"id", "version"}`. Contrato completo:
[STUDIO-CONTRACTS §9](STUDIO-CONTRACTS.md#9-nativos-e-opções-sem-código); guia: [STUDIO.md §10](STUDIO.md#10-nativos-e-opções).

## 12. Multi-jogo: um projeto, vários jogos

O mesmo projeto pode rodar em jogos diferentes. A regra é a de sempre — **confira as capacidades** (§4) —, mas quando
o comportamento muda de verdade de um jogo para outro (blocos × portas e feitiços), separe o **núcleo comum** dos
**módulos por jogo**. É assim que os nativos Parceiro com/sem IA viram a "Companheira com/sem IA" no Skyrim
([LEIAME](../host/nativos/parceiro/LEIAME.md)):

- **Escolha do perfil num lugar só** (`Compartilhado/PartnerGame.cs`): primeiro uma opção do manifesto (`jogo` =
  `auto`/`minecraft`/`skyrim`), depois o jogo da sessão (`ctx.Session.Game`) e, num jogo desconhecido, as capacidades
  (`world.blocks` = jogo de blocos; `companion.abilities`/`events.quest` sem blocos = RPG). Faça a escolha uma vez no
  `OnStart`/na conexão e guarde.
- **Módulos por jogo em subpastas** (`Compartilhado/Jogos/<Jogo>/`): todos os `.cs` compilam juntos (a pasta é só
  organização); uma `partial class` deixa o módulo estender o núcleo sem `if` espalhado.
- **Receitas de plano por pasta** (`Planos/<jogo>/*.json`): o host carrega todas (§6.9); o projeto filtra pela pasta
  (`RecipeInfo.Path`). Receita direto em `Planos/` vale em todos os jogos.
- **Habilidades por jogo** (`ctx.Plans.RegisterSkill`): registre só as do jogo atual; uma habilidade sem primitiva no
  contrato fica **travada** por capacidade ou parâmetro (ex.: `params.kinds` do `companion.interact`) — nunca invente
  uma ação nova do protocolo.
- **Eventos que só um jogo manda** (`quest.updated`, `dialogue.line`, `location.changed`, `companion.control_*`):
  o handler pode existir sempre; no jogo que não manda, ele simplesmente não roda.
- **Regra de controle** (CONTRACTS §22.4): no Skyrim o jogo segura a companheira em cena, diálogo e queda — qualquer
  ordem dá `ModBridgeUnavailableException`. Não insista: pare de mandar, espere `companion.control_restored` (ou
  `extra["control"] = "host"` no estado) e então dê a ordem de novo (a anterior não volta sozinha).
- **Título por jogo** de um nativo: `native.titles` no manifesto (`{"minecraft": "...", "skyrim": "..."}`).

Exemplos: `host/examples/skyrim/` (todos rodam contra o mock, que simula o protocolo 1.9) e os `geral/` (sem nada
específico de jogo).

## 13. Lua, TypeScript e JavaScript

Um projeto escolhe a linguagem ao ser criado (campo `"language"` do manifesto: `csharp`, `lua` ou `typescript`) e usa uma só;
TypeScript e JavaScript podem se misturar. A API, as pastas, os eventos, a recarga ao salvar e o Studio são os mesmos.

| | C# | Lua 5.4 | TypeScript / JavaScript |
| --- | --- | --- | --- |
| Acesso | todo o .NET, com as permissões do usuário | só a API do ModBridge | só a API do ModBridge |
| Bibliotecas | NuGet não; o .NET inteiro sim | nenhuma (sem `io`, `os`, LuaRocks) | nenhuma (sem npm, Node, DOM, `fetch`) |
| Esperar o jogo | `await` | a chamada espera sozinha | `await` |
| Projetos nativos | sim | não | não |

Exemplos lado a lado: [`host/examples/linguagens`](../host/examples/linguagens).

### 13.1 Um arquivo, um componente

O arquivo devolve (Lua) ou exporta (TypeScript) um objeto; os campos dizem o que ele é.

```lua
-- Eventos/companion.interact/oi.lua
return event("companion.interact", function(ctx, e)
  ctx.session.player.chat("oi, " .. e.sourceId)
end)
```

```ts
// Principal/main.ts
export default component({
  async onStart(ctx) {
    const jogadores = await ctx.session.player.getPlayers();
    ctx.log.info(`${jogadores.length} jogador(es)`);
  },
});
```

| Componente | Campos |
| --- | --- |
| Principal | `onStart`, `onTick`, `onEvent`, `onStop` |
| Evento | `event` (um tipo ou lista), `handle`, `entityId`; atalho `event(tipo, função)` |
| Ação | `action`, `run`, `sync`, `concurrency`, `description`; atalho `action(nome, função, opções)` |
| Conexão | `onConnected`, `onDisconnected` |
| Cérebro | `brain`, `perceive`, `act`, `system`, `decision`, `everyMs`, `wakeOn`, `profile`, `shouldThink`, `shouldWake`, `fallback`, `tools`, `reflection`... |
| Reflexo | `reflex`, `configure`, `tickMs`, `task` |

Código comum fica em `Compartilhado/` e entra com `require("Compartilhado.nome")` ou `import { x } from "../Compartilhado/nome"`.

### 13.2 Como a API muda de cara

- Nomes em camelCase, sem `Async`: `ctx.Session.Player.GetPlayersAsync()` → `ctx.session.player.getPlayers()`.
- Toda função recebe `ctx` primeiro, inclusive as passadas para a API (`when`, `run`, ferramentas da IA...).
- Argumentos na ordem do C#, ou um objeto com os nomes: `setMovement({ forward: 1, sprint: true })`.
- Duração em milissegundos; data em milissegundos desde 1970; enum como texto (`"replace"`); inteiro acima de 2^53 como texto.
- Cancelar é automático. `ctx.sleep(ms)` espera; `ctx.fire(função)` deixa algo rodando por conta própria.
- Atalhos só dos scripts: `ctx.session.hasCapability("npc.query", "npc.say")`, `ctx.session.capabilityParam("world.query", "up_axis")`,
  `distance(a, b)` entre entidades ou posições, e `id`, `isPlayer`, `isNpc`, `isCompanion`, `isHostile` nas entidades.
- Nome reservado no Lua leva `_` no fim: `impact.while_(...)`.
- O Studio completa os nomes. Para outros editores, o projeto traz `.modbridge/types/` (gerado do SDK a cada abertura).

### 13.3 Decisão da IA

`decision` descreve o formato; sem ele a IA responde em texto. O mesmo formato vale em `ai().request()....decide(formato)` e nas
ferramentas (`tools`).

```ts
decision: {
  acao: ["atacar", "fugir"],          // uma das opções
  alvo: "string?: id do alvo",        // opcional, com explicação para a IA
  passos: { list: "string" },         // lista
  posicao: { x: "number", y: "number" },
}
```

### 13.4 Limites

- O motor confere tempo e memória: três execuções seguidas estouradas desligam o arquivo até você salvar.
- Erro ao salvar mantém a versão anterior rodando, com arquivo e linha no painel Problemas.
- Uma função que precisa responder na hora (`sync`, `perceive`, `shouldThink`, condições) não pode esperar o jogo; o erro diz isso.
- `input` (teclado e mouse) só age com a janela do jogo na frente, sem a tecla Windows nem atalhos do sistema.
- Caminhos de arquivo só os que o ModBridge entregou (um print, um clipe): o script não escolhe arquivos do disco.
- O motor não confere os tipos do TypeScript: quem mostra esses erros é o editor.

## 14. Mensagens do mod entre amigos (`ctx.Coop`)

Nas três linguagens. Só entre quem já está na mesma sala de co-op e roda o mesmo projeto (o nome do manifesto separa os mods).

```csharp
if (ctx.Coop.IsConnected) await ctx.Coop.SendAsync("placar", new { pontos = 3 });
```

Do outro lado chega o evento `coop.message` (`name`, `value`, `peer`, `player`). O mod não abre sala, não aceita ninguém e não vê
endereços. Limites: 16 KiB por mensagem e 20 por segundo. O conteúdo vem do computador de outra pessoa: trate como dado e confira.

## 15. Realidade virtual (`session.Vr`)

Nas três linguagens, em jogos que declaram as capacidades `vr.*` (contrato: [CONTRACTS §27](CONTRACTS.md#27-realidade-virtual-protocolo-113)).

```csharp
// A cada tique: lê da memória, sem esperar o jogo. Nulo = sem VR.
if (ctx.Session.Vr.Read() is { } vr && vr.Right.Input.Trigger > 0.5)
    await ctx.Session.Vr.HapticsAsync(VrHand.Right, 0.4, TimeSpan.FromMilliseconds(60), ct);
```

```lua
local vr = ctx.session.vr.read()
if vr and vr.right.input.trigger > 0.5 then ctx.session.vr.haptics("right", 0.4, 60) end
```

```ts
const vr = await ctx.session.vr.read();
if (vr && vr.right.input.trigger > 0.5) await ctx.session.vr.haptics("right", 0.4, 60);
```

- **Gestos**: evento `vr.gesture`, com `gesture` (`point`, `wave`, `beckon`, `stop`, `offer`, `grab`), `hand` (`left`, `right`) e, se o
  jogo souber, o alvo em target.
- **Gestos do projeto**: `SetRulesAsync`, logo abaixo.
- **Por que não ligou**: `GetStatusAsync` diz em `Failure`. As outras funções falham com `ModBridgeUnavailableException` e o mesmo motivo.
- **Vibração**: força de 0 a 1 (0 = parar) e até 5 segundos.
- **Sem headset**: no jogo simulado, mande no chat `/mb vr beckon`, `/mb vr press trigger left`, `/mb vr off`.

### Criar e mudar gestos

Mande a lista uma vez, em `OnStart`; o jogo reconhece sozinho. Quando o projeto para ou recarrega, voltam os gestos do jogo.

```csharp
await ctx.Session.Vr.SetRulesAsync(
[
    new VrRule { Name = "chamar", Place = VrPlaces.Back },  // mão nas costas + lateral: evento vr.rule
    new VrRule { Gesture = "draw", Action = "none" },       // desliga um gesto do jogo
    new VrRule { Name = "pular", Place = VrPlaces.Chest, Button = VrButton.Trigger, Action = "jump" }, // o jogo faz na hora
]);
```

```lua
ctx.session.vr.setRules({
  { name = "chamar", place = "back" },
  { gesture = "draw", action = "none" },
  { name = "pular", place = "chest", button = "trigger", action = "jump" },
})
```

```ts
await ctx.session.vr.setRules([
  { name: "chamar", place: "back" },
  { gesture: "draw", action: "none" },
  { name: "pular", place: "chest", button: "trigger", action: "jump" },
]);
```

- Sem `Action`, o projeto recebe o evento `vr.rule`, com `rule` (o nome) e `hand`. Os outros projetos não recebem.
- As ações, os gestos e os lugares mudam de jogo para jogo: `GetRulesAsync` mostra os deste. Os exemplos acima são do jogo simulado; os do
  Cyberpunk estão em `host/examples/cyberpunk/02-MeusGestosNoVr`.
- Gestos que duram, como manter a mira com as duas mãos, só podem ser desligados (`none`).
- A lista nova troca a anterior inteira. Lista vazia ou `ClearRulesAsync` tira tudo.
- `When` escolhe apertar, segurar, soltar ou levar a mão. Para um lugar seu, use `At` no lugar de `Place`. Campos e limites:
  [CONTRACTS §27.6](CONTRACTS.md#276-regras-de-gestos-protocolo-114).
- `Button`: lateral (padrão), gatilho ou o analógico apertado. A, B, X, Y e menu são sempre do jogador, e em menus e veículos as
  regras não valem.
- Dois projetos no mesmo gesto: ganha a `Priority` maior; no empate, o que começou primeiro. `BlockedBy` diz quem ganhou.
- Sem headset: `/mb vr at back`, `/mb vr at chest left hold`.
