# ModBridge — IA local (motor-llm)

Os scripts do ModBridge podem pedir ajuda a uma **IA que roda nesta máquina**: descrever a tela do jogo, fazer um
NPC conversar, decidir uma reação ou controlar um companheiro com um **cérebro**. Quem roda os modelos é o
**motor-llm** (o app `EvMachMotorLLM.exe`). **Por padrão, nada sai do computador**: modelos locais, em **perfis**
com nome. **Modelos online** (Claude, GPT, Grok, Gemini, DeepSeek… pelo próprio motor, com o nome `provedor:modelo`)
são **opcionais** e só funcionam **depois do aceite explícito** de que os dados saem do computador — o aceite mora no
motor ([§4.2](#42-modelos-online-opcional)). O motor é **opcional** — sem ele, tudo continua rodando. Contrato:
[IA-CONTRACTS.md](IA-CONTRACTS.md).

## Sumário

1. [O que é](#1-o-que-é)
2. [Requisitos](#2-requisitos)
3. [Começo rápido](#3-começo-rápido)
4. [Perfis (`ai` no manifesto)](#4-perfis-ai-no-manifesto)
   - [4.1 Modelo padrão do ModBridge e opção `ai-model`](#41-modelo-padrão-do-modbridge-e-opção-ai-model)
   - [4.2 Modelos online (opcional)](#42-modelos-online-opcional)
5. [Contexto do jogo](#5-contexto-do-jogo)
6. [Ferramentas de jogo](#6-ferramentas-de-jogo)
   - [6.1 Memória do personagem](#61-memória-do-personagem)
7. [Várias IAs: reserva, votação e roteador](#7-várias-ias-reserva-votação-e-roteador)
8. [Cérebros](#8-cérebros)
   - [8.1 Três níveis: reflexo, escolher e deliberação](#81-três-níveis-reflexo-escolher-e-deliberação)
   - [8.2 Nível 2 (Escolher) — cliente](#82-nível-2-escolher--cliente)
   - [8.3 Nível 4: Refletir](#83-nível-4-refletir)
   - [8.4 Sugestões de pesos (depois de cada luta)](#84-sugestões-de-pesos-depois-de-cada-luta)
9. [No Studio](#9-no-studio)
10. [Erros](#10-erros)
11. [Desempenho](#11-desempenho)
12. [Privacidade](#12-privacidade)
13. [Exemplos](#13-exemplos)
14. [Solução de problemas](#14-solução-de-problemas)
15. [Multi-jogo: as ferramentas e o prompt de cada jogo](#15-multi-jogo-as-ferramentas-e-o-prompt-de-cada-jogo)

## 1. O que é

```
script ──ctx.Ai()──► ModBridge.Ai ──► ModBridge.Llm ──pipe "motor-llm"──► EvMachMotorLLM.exe ──► modelo na gpu:0 / gpu:1
         (o que mandar)  (perfis, contexto do jogo,     (cliente gRPC,          (app na bandeja)
                          print, ferramentas, rastro)    reconexão)
```

O script só diz **o que** mandar — o pedido (prompt), o papel da IA (system), o print, o contexto — e recebe
**texto** ou uma **decisão tipada** (um `record` C#). A conexão, a escolha do modelo, a reserva entre modelos, o
contexto do jogo e as ferramentas de jogo já vêm prontos.

| Para... | Use |
| --- | --- |
| uma pergunta rápida | `await ctx.Ai().AskAsync("...", ct: ct)` |
| print + prompt + system + contexto | `ctx.Ai().Prompt("...").WithScreen().WithSystem("...").WithContext().AskAsync(ct)` |
| uma decisão tipada (enum, números, texto) | `ctx.Ai().Prompt("...").WithContext().DecideAsync<MinhaDecisao>(ct)` |
| uma conversa que continua (NPC, companheiro) | `ctx.Ai().Conversation("npc-7", "Você é...").AskAsync("...", ct)` |
| nunca lançar por causa da IA | `AskOrDefaultAsync(reserva)`, `DecideOrDefaultAsync(reserva)` |
| a IA agir no jogo | ferramentas de jogo: `WithGameTools(GameToolset.ForCompanion(...))` |
| um personagem que lembra (entre conversas e sessões) | `ctx.Memory("Lia")` + `WithMemory(lia, about: quem)` + `GameToolset....WithMemory(lia)` ([§6.1](#61-memória-do-personagem)) |
| várias IAs decidindo | `VoteAsync<T>(["visao", "rapido"])`, `RouteAsync(...)`, reserva no perfil |
| um personagem que pensa sozinho | um **cérebro**: classe `[Brain]` na pasta `Cerebros/` |
| o cliente cru do motor | `ctx.Llm()` (`MotorLlmClient`: sessões, JSON, imagens, gestão de modelos) |

As peças: `ModBridge.Llm` (cliente do motor), `ModBridge.Ai` (perfis, pedido, contexto, ferramentas, votação,
rastro), `ModBridge.Scripting` (`ctx.Ai()`, `ctx.Llm()`, `ctx.AiMemory()`, `ctx.Brains`, cérebros) e o Studio
(painel IA, diálogo "IA e modelos"). Os namespaces `ModBridge.Llm` e `ModBridge.Ai` já vêm nos `using` padrão dos
scripts.

**Opcional de verdade.** Sem o motor aberto: `IsAvailableAsync` devolve `false`; as chamadas lançam
`AiUnavailableException` com uma frase clara em português; as variantes `...OrDefault...` devolvem a reserva (com um
aviso no log, no máximo um por minuto); os cérebros usam o `Fallback`. Os exemplos rodam do mesmo jeito.

## 2. Requisitos

| Item | Detalhe |
| --- | --- |
| **motor-llm** | O app `EvMachMotorLLM.exe` aberto (fica na bandeja). Sem ele, a IA fica desligada e o resto funciona. O Studio abre o motor pela bandeja ("Abrir motor-llm") quando conhece o caminho. |
| **Modelos** | `gemma-4-E2B-it` — o padrão: visão (print), ferramentas, JSON. `Qwen3.5-0.8B` — só texto, pequeno e rápido. Os modelos ficam no motor; o ModBridge só diz qual usar. |
| **Placas de vídeo** | `gpu:0` e `gpu:1` (ou `cpu`). Com duas placas, o padrão dos exemplos é Gemma na `gpu:0` e Qwen na `gpu:1`. Com uma só, ponha os dois perfis na `gpu:0` (ou o pequeno na `cpu`). |
| **Endereço** | Pipe `\\.\pipe\motor-llm` (padrão) ou TCP `127.0.0.1:47950`. Outro endereço: variável `MOTORLLM_ENDERECO` (`pipe://nome` ou `tcp://host:porta`) ou `ai.address` no manifesto. |

Ordem de procura do motor: endereço explícito (`ai.address`) → `MOTORLLM_ENDERECO` → pipe `motor-llm` → TCP
`127.0.0.1:47950`. A conexão é uma por processo, sobrevive ao hot reload e se refaz sozinha se o motor for
reaberto (as conversas reabrem pelo nome).

## 3. Começo rápido

```csharp
// 1. Pergunta avulsa (perfil padrão do projeto).
var nome = await ctx.Ai().AskAsync("Invente um nome curto para um cavalo.", ct: ct);

// 2. print + prompt + system + contexto, numa linha.
var visto = await ctx.Ai().Prompt("O que está acontecendo na tela?").WithScreen()
    .WithSystem("Você é um narrador. Uma frase, em português.").WithContext().AskAsync(ct);

// 3. Decisão tipada: o motor só deixa o modelo escrever JSON no esquema do record.
public enum Escolha { Fugir, Lutar, Ignorar }
public sealed record Reacao(Escolha Escolha, string Motivo);
var reacao = await ctx.Ai().Prompt("Levei dano. Fugir, lutar ou ignorar?").WithContext().DecideAsync<Reacao>(ct);

// 4. Sem lançar: a reserva quando a IA não responde (motor fechado, tempo esgotado...).
var fala = await ctx.Ai("rapido").AskOrDefaultAsync("O jogador disse oi.", "Olá, viajante!", ct: ct);

// 5. Conversa: o motor guarda o histórico pelo nome (cada fala nova paga só o que é novo).
var npc = ctx.Ai("rapido").Conversation($"npc-{npcId}", "Você é Bob, um ferreiro mal-humorado.");
var resposta = await npc.AskAsync("O jogador perguntou o preço da espada.", ct);

// 6. Texto chegando aos pedaços.
await foreach (var d in ctx.Ai().Prompt("Conte uma lenda curta.").StreamAsync(ct)) { /* d.Text, d.Final */ }
```

**`ctx.Ai(perfil)`** devolve um `AiClient` para o perfil (nulo = o padrão do manifesto). Atalhos de uma linha:
`AskAsync`, `DecideAsync<T>`, `LookAsync` (= com o print), `AskOrDefaultAsync`; e `IsAvailableAsync`.

**O pedido fluente** (`ctx.Ai().Prompt(...)` ou `ctx.Ai().Request()`), de uso único:

| Método | O que faz |
| --- | --- |
| `Prompt(texto)` | o pedido (várias chamadas juntam com quebra de linha) |
| `WithSystem(texto)` / `AppendSystem(texto)` | troca / soma ao system do perfil |
| `WithContext(partes, configurar)` | o contexto do jogo em texto ([§5](#5-contexto-do-jogo)) |
| `WithContext(rótulo, texto)` / `WithFacts(objeto)` | contexto livre ("Missão", "Regras") / um objeto em JSON compacto |
| `WithMemory(memória, about)` | o que o personagem lembra: bloco `[Memória de <nome>]` ([§6.1](#61-memória-do-personagem)) |
| `WithScreen(tokens, saveFile)` | o print da janela do jogo da sessão (JPEG até 1280 px de largura) |
| `WithImage(...)` / `WithImageFile(caminho)` | uma imagem sua (`LlmImage`, bytes ou arquivo) |
| `InConversation(nome)` | o histórico no motor (sessão `mb:<sessão>:<nome>`) |
| `WithGameTools(...)` / `WithTools(...)` | ferramentas de jogo ([§6](#6-ferramentas-de-jogo)) / ferramentas suas (`LlmToolbox`) |
| `MaxTokens`, `Temperature`, `Think`, `Priority`, `Timeout`, `Params` | sobrepõem o perfil só neste pedido |
| `Profile(nome)`, `Tag(texto)` | troca o perfil; marca o pedido no rastro |
| `ReplacePrevious()` | (com conversa) cancela a geração anterior ainda em curso dessa conversa |
| terminais | `AskAsync`, `DecideAsync<T>`, `SendAsync` (→ `AiResult` completo), `StreamAsync`, `AskOrDefaultAsync`, `DecideOrDefaultAsync`, `VoteAsync<T>`, `RouteAsync`, `PreviewAsync` |

O texto que vai ao modelo tem sempre a mesma forma — o contexto primeiro, o pedido por último:

```
[Contexto do jogo]
Jogador: Alice em (12.3, 64.0, -5.1), vida 18/20, de pé
...

[Memória de Lia]
(resumo, fatos, a relação com Alice e as lembranças ligadas ao pedido)

[Missão]
Levar a carga até o porto.

[Pedido]
O que fazer agora?
```

O system final é o do perfil + o de `AppendSystem` (ou só o de `WithSystem`). `PreviewAsync()` devolve o system e o
texto que iriam ao modelo, sem o print e sem enviar — bom para ajustar o prompt.

**Outros acessos:** `ctx.Llm()` é o cliente cru (`MotorLlmClient`: `AskAsync`, `Session`, `AskJsonAsync<T>`,
`DescribeImageAsync`, `LoadModelAsync`...); `frame.ToLlmImage(tokens)` converte um quadro da captura do bridge.
`ctx.AiMemory()` é a memória de eventos da sessão (`Note("...")` acrescenta um fato às "Notas" do contexto) — curta e
só desta sessão; a memória **persistente** de um personagem é `ctx.Memory("Lia")` ([§6.1](#61-memória-do-personagem)).

## 4. Perfis (`ai` no manifesto)

Um **perfil** é um modelo com nome e as configurações dele. Ficam na seção opcional `ai` do
`modbridge.project.json` (edite à mão ou no diálogo **IA e modelos** do Studio):

```json
"ai": {
  "defaultProfile": "visao",
  "profiles": {
    "visao":  { "model": "gemma-4-E2B-it", "device": "gpu:0", "preload": true, "maxTokens": 120, "imageTokens": 140 },
    "rapido": { "model": "Qwen3.5-0.8B", "device": "gpu:1", "maxTokens": 40, "temperature": 0, "fallback": ["visao"] }
  }
}
```

| Campo | Padrão | O que faz |
| --- | --- | --- |
| `defaultProfile` | `padrao` | o perfil de `ctx.Ai()` sem nome e dos cérebros sem `Profile` |
| `address` | nulo | endereço fixo do motor (`pipe://nome`, `tcp://host:porta`); nulo = a procura padrão ([§2](#2-requisitos)) |
| `trace` | `true` | registrar as chamadas no rastro (painel IA → Chamadas) |
| `profiles.<nome>.model` | `""` | o modelo; vazio = o modelo padrão do ModBridge ([§4.1](#41-modelo-padrão-do-modbridge-e-opção-ai-model)), senão o do motor. `provedor:modelo` = **online**, só com o aceite ([§4.2](#42-modelos-online-opcional)) |
| `device` | nulo | a placa em que o perfil espera o modelo (`gpu:0`, `gpu:1`, `cpu`). **O motor-llm gera sempre na placa configurada nele para o modelo** (tela Modelos → dispositivo; o pedido não escolhe a placa): o ModBridge pré-carrega na placa do motor e avisa no log se o perfil pedir outra. Para usar a `gpu:1`, configure lá |
| `preload` | `false` | carregar o modelo ao iniciar o projeto (sem bloquear) |
| `system` | `""` | o system do perfil (somado ao de cada pedido) |
| `maxTokens`, `temperature`, `think`, `priority` | — | parâmetros da geração (prioridade maior sai antes na fila do motor) |
| `imageTokens` | `140` | orçamento do print/imagem: 70, 140, 280, 560 ou 1120 tokens |
| `contextTokens` | `600` | teto aproximado do contexto do jogo (≈ 4 caracteres por token) |
| `conversationTokens` | `8192` | teto de uma conversa (`InConversation`, cérebros com `Conversation()`): passou, a conversa é **compactada** (as trocas viram um resumo curto feito pelo motor — pedidos pendentes, combinados, nomes, lugares — que entra no system da sessão nova; com `WithMemory`, o resumo também vira lembrança `resumo-conversa`) e recomeça do system com esse resumo. Cada turno guarda o print e o contexto do jogo; sem teto, os ciclos ficam lentos (medido no jogo: 28 mil tokens de histórico = 5–10 s por ciclo). `0` = sem teto |
| `fallback` | `[]` | perfis tentados em ordem quando este não serve ou falha ([§7](#7-várias-ias-reserva-votação-e-roteador)); vale entre local e online (num perfil online, ponha um local aqui) |
| `timeoutMs` | `20000` | tempo máximo do pedido; estourou → `AiTimeoutException` (a geração é cancelada no motor) |
| `maxCallsPerMinute` | `0` | limite de chamadas por minuto (0 = sem limite); passou → `AiRateLimitedException` |

- O perfil **`padrao`** sempre existe (o modelo padrão do ModBridge, senão o do motor). Sem a seção `ai`, é o único.
- Perfil desconhecido (`ctx.Ai("x")`) → `AiException` com a lista de perfis; o Studio já avisa no editor (`MB0008`).
- Mudou o manifesto com o projeto rodando? O hot reload aplica os perfis novos.
- Os exemplos usam **`visao`** (Gemma na `gpu:0`, com `preload`) e **`rapido`** (Qwen na `gpu:1`, reserva `visao`).

### 4.1 Modelo padrão do ModBridge e opção `ai-model`

**O modelo de IA padrão do ModBridge** é escolhido no Studio, em **IA e modelos → Motor e modelos → Modelo de IA padrão
do ModBridge** (a lista dos modelos do motor, ou "Outro…" para digitar um nome). Fica no `studio.json`
(`aiDefaultModel`; vazio = o padrão do motor-llm, que se escolhe lá em Configurações › Modelos padrão) e vale para o **processo inteiro** (`AiMotors.DefaultModel`): os
projetos do Studio (F5), o projeto ativo em segundo plano e o **Testar perfil**. Trocar vale no próximo pedido, também
nos projetos que já estão rodando (sem recarregar).

Quem usa esse modelo: **todo perfil sem `model`** — o `padrao` e qualquer outro perfil com `model` vazio
(`AiSettings.Resolve` preenche o modelo; a pré-carga também) — e a opção `ai-model` deixada em "Padrão do ModBridge".
Perfil com `model` fixo continua com o dele. Sem modelo padrão do ModBridge, o pedido vai sem modelo e o motor usa o
padrão dele (o que ele marca como padrão na lista de modelos). Se o modelo escolhido não existir no motor, os pedidos
desses perfis falham com "o modelo … não existe no motor-llm" (o diálogo avisa) — a reserva (`fallback`) do perfil vale
como sempre.

**Opção `ai-model`.** Para o usuário escolher o modelo sem mexer no código, declare uma opção sem código do tipo
`ai-model` ([STUDIO-CONTRACTS §9.4](STUDIO-CONTRACTS.md)):

```json
"options": [
  { "key": "modelo", "label": "Modelo de IA", "type": "ai-model", "help": "Padrão do ModBridge = o do diálogo IA e modelos." }
]
```

O valor é um texto: `""` (o padrão, quando não há `"default"`) = o modelo padrão do ModBridge; qualquer outro = o nome
de um modelo do motor. No painel **Opções**, a lista traz **Padrão do ModBridge (`<modelo atual>`)**, todos os modelos
que o motor informa (marcando o carregado e os padrões) e **Outro…** para digitar (com o motor fechado, o valor salvo
e "Outro…"; a lista se completa quando o motor abre).

**`ctx.Ai().ProfileForModel(modelo)`** transforma o valor num perfil de IA (`AiClient.ProfileForModel(string? model)`
→ `string`, o nome do perfil; o mesmo que `AiSettings.ProfileForModel`). Nunca lança. Na ordem:

| Valor | Perfil devolvido |
| --- | --- |
| `null` / `""` | o perfil padrão do projeto, se ele não fixa `model` (com a seção `ai` padrão, `padrao`); senão `modelo:padrao` — os limites do perfil padrão com o modelo padrão do ModBridge |
| o nome de um perfil do manifesto, `padrao` ou um `modelo:…` | esse perfil (compatibilidade: opções antigas guardavam o nome do perfil) |
| o `model` do perfil padrão | o perfil padrão |
| o `model` de outro perfil | o primeiro perfil do manifesto com esse modelo (sem diferença de maiúsculas) |
| outro modelo | `modelo:<nome>` — criado na hora: **os mesmos limites do perfil padrão** (system, tokens, temperatura, prazo, reserva, limite por minuto...) com esse modelo, sem `device` e sem `preload` |

Os nomes `modelo:<nome>` não vão para o manifesto: `ctx.Ai("modelo:gemma-4-E4B-it")`, `.Profile(...)`, a reserva e os
cérebros os aceitam como qualquer perfil (o editor não acusa `MB0008` neles).

```csharp
// A opção "modelo" (ai-model) → o perfil → os pedidos.
var perfil = ctx.Ai().ProfileForModel(ctx.Options.Get("modelo", ""));
var fala = await ctx.Ai(perfil).AskOrDefaultAsync("Cumprimente o jogador.", "Olá!", ct: ct);

// Num cérebro, o mesmo nome vai na percepção: p.Profile(perfil).
```

**Compatibilidade.** Uma opção antiga de modelo do tipo `choice` continua funcionando como antes (só os valores da
lista). Trocar a declaração dela para `ai-model` mantém os valores salvos: eram nomes de perfil iguais aos nomes dos
modelos (ex.: `gemma-4-E4B-it`), e `ProfileForModel` acha o perfil pelo nome.

### 4.2 Modelos online (opcional)

O motor-llm (protocolo v3) também atende com **APIs externas**: Anthropic (Claude), OpenAI (GPT), xAI (Grok), NVIDIA
(Nemotron), Google (Gemini), DeepSeek, MiniMax, Z.ai (GLM) e OpenRouter. Para o ModBridge, um modelo online é só um
**nome** `provedor:modelo` (ex.: `anthropic:claude-haiku-5-5`, `openrouter:dono/modelo`) — vale no `model` de um perfil,
no modelo padrão do ModBridge, numa opção `ai-model` e em `ProfileForModel`. O resto (sessões, imagem, JSON, ferramentas,
pensamento, rastro) é igual. Desenho do motor: `motor-llm/docs/ONLINE.md`.

**O aceite.** Antes de qualquer coisa sair do computador, o usuário aceita **uma vez** que os dados do pedido
(mensagens, system, prints e contexto do jogo, ferramentas — e a conversa inteira a cada turno) vão para o provedor,
que tem a política dele, e que o custo é dele. A **fonte da verdade é o motor**: o ModBridge não guarda o aceite.

- No Studio, **IA e modelos → Motor e modelos → Modelos online**: "Ler e aceitar…" abre o diálogo com o **texto que o
  motor manda** (o mesmo da tela dele) e registra o aceite no motor (origem `modbridge-studio`). Escolher um modelo
  online (num perfil, no modelo padrão) sem o aceite abre o mesmo diálogo; recusou, nada muda.
- **Revogar** (mesmo lugar, ou na tela do motor) corta na hora: os pedidos online param, o motor volta o padrão dele
  para a reserva local e o Studio volta o modelo padrão do ModBridge online para o padrão do motor.
- Aceito, um modelo online pode ser o **padrão** ("Usar como padrão" na lista de modelos, ou um recomendado do provedor).
- As **chaves** dos provedores ficam só no motor (tela dele: Modelos › Online › Provedores); o ModBridge só sabe se
  há uma.

**Sem o aceite (ou com o provedor fora).** O motor recusa (`consentimento_online`) e a **reserva do perfil** responde —
o mesmo vale para falha do provedor (sem chave, chave inválida, cota, limite de taxa, fora do ar). Por isso, um perfil
online deve ter um **perfil local na reserva**:

```json
"profiles": {
  "visao": { "model": "gemma-4-E2B-it", "preload": true },
  "nuvem": { "model": "anthropic:claude-haiku-5-5", "timeoutMs": 40000, "fallback": ["visao"] }
}
```

Sem reserva que sirva, o pedido falha com `AiOnlineConsentRequiredException` e a frase diz o que fazer ("aceite em IA e
modelos › Modelos online, ou ponha um perfil com modelo local na reserva"). No **Testar perfil**, o resultado traz o
botão do aceite. O motor só **lista** os online com o aceite; um perfil online fora da lista não é pulado: o pedido vai e
o motor decide.

**Rastro.** As chamadas a um modelo online mostram o **selo do provedor** e o **custo estimado** (US$, o que o provedor
ou a tabela de preço do motor informou; "desconhecido" quando não há) no painel IA → Chamadas (`AiCallRecord.Provider`,
`CostUsd`).

Limites (do motor): o nível 2 **Escolher** e a sessão **ao vivo** (quadros) só com modelo local; o contexto máximo de
um modelo online não é conhecido (a conversa longa termina em erro do provedor — o `conversationTokens` do perfil
continua cortando antes).

## 5. Contexto do jogo

`WithContext(partes)` monta um texto curto, em português, com o estado do jogo. Cada parte só entra se a sessão tem
a capacidade; falha numa parte = parte omitida.

| `GameContext` | Fonte | Exemplo |
| --- | --- | --- |
| `Session` | jogo e versão | `Jogo: minecraft 26.4.1` |
| `Player` | `Player.GetLocalAsync` | `Jogador: Alice em (12.3, 64.0, -5.1), vida 18/20, de pé` |
| `World` | `World.GetAsync` | `Mundo: 14:30, chuva` |
| `Nearby` | `Npcs.ListAsync` + jogadores, por distância | `Por perto (24 m): zombie a 6 m; villager "Bob" a 10 m` |
| `Companions` | `Companions.ListAsync` | os companheiros e onde estão |
| `Perception` | `Perception.GetAsync(observador)` | o que o observador vê e ouve |
| `RecentEvents` | a memória de eventos da sessão | `Últimos 30 s: [há 4 s] Alice no chat: "vamos minerar"` |
| `Notes` | `ctx.AiMemory().Note(...)` | `Notas: O jogador pediu madeira.` |

`GameContext.Default` = `Session | Player | World | Nearby | RecentEvents | Notes`; `GameContext.All` = tudo.
Ajustes no segundo argumento:

```csharp
.WithContext(GameContext.Default | GameContext.Perception, o =>
{
    o.ObserverId = npcId;          // o contexto "visto" pelo NPC (nulo = o jogador local)
    o.NearbyRadius = 16;           // metros (padrão 24)
    o.RecentWindow = TimeSpan.FromSeconds(10);
    o.EventTypes = ["entity.*", "player.chat"];   // filtra os eventos recentes (aceita curinga)
})
```

Outros: `MaxEntities` (12), `MaxEvents` (12), `MaxTokens` (0 = `contextTokens` do perfil), `Json` (o contexto em JSON
em vez de texto). Passou do teto: as partes encurtam e saem na ordem inversa (as Notas são as últimas a sair).

A memória de eventos guarda os últimos 200 eventos da sessão (menos `entity.updated`) em frases curtas. Fatos do
script: `ctx.AiMemory().Note("O jogador aceitou a missão do ferreiro.")` (aparecem em "Notas", as 10 últimas).

## 6. Ferramentas de jogo

Com ferramentas, a IA **age**: o modelo pede uma ação (`andar_ate`, `falar`...), o ModBridge executa pelo SDK e
devolve o resultado ao modelo, que continua até responder o texto final.

```csharp
var tools = GameToolset.ForCompanion(ctx.Session, liaId).Except("atacar");
var result = await ctx.Ai().Prompt("O jogador pediu: \"me espera aqui\".").WithGameTools(tools).SendAsync(ct);
foreach (var call in result.ToolCalls) ctx.Log.Info($"{call.Name}({call.ArgumentsJson}) → {call.Result}");
```

| Conjunto | Ferramentas |
| --- | --- |
| `ForCompanion(sessão, id)` | `andar_ate` · `seguir` · `parar` · `falar` · `olhar_para` · `atacar` · `pegar_item`/`entregar_item` · `inventario_parceiro` (só leitura) · `equipar` · `mudar_nome` · `fabricar` · `colocar` · `expressao` · `mudar_cor` · `minerar` · `obter` · `procurar` · `cavar_escada` · `cavar_tunel` · `quebrar_bloco` · `vir_ate` · `esperar` · `interagir` · `usar_habilidade` · `mudar_aparencia` · `animacao` · `ver_arredores` |
| `ForNpc(sessão, id)` | `andar_ate` · `seguir` · `parar_de_seguir` · `atacar` · `limpar_alvo` · `olhar_para` · `animacao` · `falar` · `ver_arredores` |
| `ForPlayer(sessão, id?)` | `andar` (frente/lado −1..1, até 5 s) · `parar` · `pular` · `olhar_para` · `virar` · `atacar` · `usar_item` · `falar_no_chat` · `inventario` (só leitura) · `selecionar_slot` · `ativar` · `ver_arredores` |
| `Empty(sessão)` | nenhuma — some as suas com `Add<TArgs>(nome, descrição, executar)` |

- Só entram as ferramentas que a sessão tem (capacidades); `Names` diz quais.
- `Only(...)` / `Except(...)` filtram; `Add<TArgs>` acrescenta uma sua (argumentos num `record`, JSON em camelCase).
- Erro do jogo vira resultado `"erro: <mensagem>"` para o modelo — nunca exceção no script.
- `DryRun = true`: não executa; responde `"simulado: ..."` e registra (bom para testar o comportamento).
- `ver_arredores` devolve o contexto do jogo (`Player | Nearby | World`).
- O modelo precisa ter ferramentas (o `gemma-4-E2B-it` tem); sem, o pedido passa à reserva do perfil.
- `WithMemory(memória)` soma as ferramentas da memória do personagem ([§6.1](#61-memória-do-personagem)).

**Itens do companheiro** (protocolo 1.4; cada uma só entra com a sua capacidade — `minerar` mudou no protocolo 1.8 e
está [abaixo](#mundo-de-blocos-feito-pelo-host-protocolo-18)):

| Ferramenta | Capacidade | O que faz |
| --- | --- | --- |
| `inventario_parceiro()` | `companion.inventory` | Mostra mãos, armadura e mochila com o id de cada item (e a durabilidade). Só leitura: roda também em `DryRun` |
| `equipar(item?, slot?)` | `companion.inventory` | Equipa um item que ele carrega: `item` = id (`minecraft:iron_sword`), nome ou palavra (`espada`, `escudo`, `picareta`); vazio = escolhe sozinho a melhor arma/armadura/escudo. `slot`: `main`, `off`, `head`, `chest`, `legs`, `feet` (ou `mão principal`, `cabeça`...); vazio = o certo. Item que ele não tem → `erro: você não carrega ... (carrega: ...)` |

`entregar_item` sem `item` entrega o último item que ele pegou (não a espada da mão). Quando alguém dá um item a ele,
o evento `companion.item_received` entra na memória de eventos ("Alice deu minecraft:bread ×3 para Lia (guardou na
mochila)").

```csharp
// "minera 5 de ferro", "me dá 1 pão", "usa a espada" — a IA escolhe entre minerar, entregar_item e equipar.
var tools = GameToolset.ForCompanion(ctx.Session, liaId).Only("minerar", "equipar", "inventario_parceiro", "entregar_item", "falar");
var r = await ctx.Ai().Prompt($"O dono disse: \"{fala}\"").WithContext().WithGameTools(tools).SendAsync(ct);
```

**Nome do companheiro** (protocolo 1.5): `mudar_nome(nome)` (`companion.control`) — "Troca o nome do parceiro (o dono
pediu para chamá-lo de outro jeito)". Chama `Companions.RenameAsync(id, nome)`: o nome em cima dele muda na hora e o
`ListCompanions` passa a mostrar o novo. Nome vazio ou com mais de 32 caracteres volta erro sem chamar o jogo (a
ferramenta não tira o nome; para isso, `RenameAsync(id, "")` no script). Em `DryRun`, `simulado: mudar_nome {...}`.
Guardar o nome na memória do personagem e reaplicá-lo ao chamar o parceiro de novo é trabalho do script (veja os
exemplos `06-MemoriaDoParceiro*`).

**Parceiro autônomo** (protocolo 1.6; cada uma só entra com a sua capacidade — num servidor sem a permissão de
minerar, as de `companion.craft` somem sozinhas). Com elas e as de mundo ([abaixo](#mundo-de-blocos-feito-pelo-host-protocolo-18))
o jogador só fala ("procura ferro", "pega madeira", "faz uma picareta") e a IA escolhe: **pedido grande → `obter`**
(a ação completa); **pedido específico → um passo** (`procurar`, `fabricar`, `colocar`, `minerar`, `cavar_tunel`...).
As descrições das ferramentas já ensinam isso ao modelo.

| Ferramenta | Capacidade | O que faz |
| --- | --- | --- |
| `fabricar(item, quantidade?)` | `companion.craft` | **Passo**: fabrica com o que carrega (coloca, usa e recolhe a mesa se a receita pedir). `item`: `mesa de trabalho`, `tábuas` (da madeira do tronco que ele carrega), `gravetos`, `picareta de madeira`/`pedra`/`ferro` (e machado, espada, pá, enxada), `tocha`, `fornalha`, `baú`... ou um id. "picareta" sem material → erro pedindo o material. Faltou material → o fim diz o que falta |
| `colocar(bloco, x?, y?, z?, face?)` | `companion.craft` | **Passo**: coloca um bloco que carrega (`mesa de trabalho`, `tocha`, `pedregulho`...) — à frente dele, ou em `x, y, z` (1.8) encostado na `face` do vizinho (`up` = em cima do bloco de baixo, `down`, `north`, `south`, `east`, `west`; opcional). Com `companion.inventory`, confere antes: bloco que ele não tem → `erro: você não carrega ...`; face inválida → erro sem chamar o jogo |
| `expressao(face)` | `companion.control` | Muda a expressão da viseira por 10 s: `feliz`, `bravo`, `pensando`, `focado`, `surpreso`, `triste`, `amor`, `descansando`, `machucado`, `falando`, `neutro` (ou os nomes do protocolo, `happy`...); `auto` volta ao automático. Face desconhecida → erro sem chamar o jogo |
| `mudar_cor(cor)` | `companion.control` | Muda a cor do corpo (a viseira e a antena não mudam; fica salva no mundo): `azul`, `vermelho`, `verde`, `amarelo`, `roxo`, `laranja`, `rosa`, `grafite` (também `preto`/`cinza`, `lilás`, `red`...; `CompanionSkins.FromText`) ou `padrão` (volta ao azul). Cor desconhecida → erro sem chamar o jogo |

Todas são efeitos (em `DryRun`, `simulado: ...`); as longas respondem "começou" e o fim chega como evento. Na memória
de eventos entram frases curtas: o andamento e o fim ("Lia não conseguiu fabricar
(missing_materials: falta minecraft:stick x2)"; os trabalhos do host, abaixo, como "Lia (obter): fazendo a picareta
(40%)" e "Lia terminou obter: tenho 3 de ferro"), a cura ("Lia comeu
minecraft:iron_ingot da mochila e recuperou 6 de vida (agora 14)") e o desligar/religar ("Lia desligou (sem vida:
zombie)", "Lia religou (vida 10)").

```csharp
// "procura ferro" → obter; "faz uma picareta de pedra" → fabricar (e obter, se faltar pedra);
// "acha uma caverna" → procurar. A antena pisca enquanto a IA pensa.
await ctx.Session.Companions.ExpressAsync(liaId, CompanionFaces.Thinking, antenna: CompanionAntenna.Blink, ct: ct);
var tools = GameToolset.ForCompanion(ctx.Session, liaId);
var r = await ctx.Ai().Prompt($"O dono disse: \"{fala}\"").WithContext().WithGameTools(tools).SendAsync(ct);
await ctx.Session.Companions.ExpressAsync(liaId, CompanionFaces.Auto, antenna: CompanionAntenna.On, ct: ct);
```

#### Mundo de blocos: feito pelo host (protocolo 1.8)

O mod do jogo é só uma API (ler blocos, quebrar **um** bloco, pôr um bloco, andar por pontos); as ferramentas de mundo
do parceiro são **feitas pelo host** com `ModBridge.Voxels` ([SCRIPTS.md §4](SCRIPTS.md#mundo-de-blocos-o-host-decide-protocolo-18),
[CONTRACTS §21](CONTRACTS.md#21-primitivas-de-mundo-e-decisões-no-host-protocolo-18)). Por isso a IA agora escolhe
blocos e formatos: **"pedra" = pedra e pedregulho** (não diorito/andesito/granito), "pega 20 pedras" cava um túnel 3x3
se não houver pedra à vista, "vem aqui" vem de verdade. As palavras vêm do vocabulário do host
(`VoxelGame.Vocabulary`) e aparecem na descrição de `minerar`/`obter`. Cada uma começa um **trabalho em segundo
plano** (`VoxelJobs`; um por parceiro, o novo cancela o anterior; `parar` também para) e responde `ok: ...`; o fim
chega na memória de eventos como `host.work_finished` ("Lia terminou minerar: peguei 20 de pedra", "Lia não terminou
obter: ... (missing_tool)") e o andamento como `host.work_progress`.

| Ferramenta | Capacidade | O que faz |
| --- | --- | --- |
| `minerar(alvo, quantidade?, raio?, formato?, largura?, altura?, direcao?)` | `companion.dig` | Junta como um jogador: o que está à vista primeiro (o mais perto, seguindo o veio); sem nada, cava procurando — `formato` `auto` (padrão), `visivel`, `tunel` ou `escada`; túnel 3x3 para pedra/terra e 1x2 para minério (ou `largura`/`altura`, até 5); `direcao` `norte`/`sul`/`leste`/`oeste`. `quantidade` 1 a 64. Faz a ferramenta se faltar |
| `obter(alvo, quantidade?)` | `companion.dig` | **Ação completa** ("procura ferro", "me traz 20 pedras"): fica com **pelo menos** a quantidade (o que já carrega conta), faz a ferramenta, procura, vai a caverna/ravina/paredão, senão cava escada até a camada certa, e volta ao dono. Forma (`caverna`...) → erro ("use procurar") |
| `procurar(alvo, distancia?)` | `world.blocks` | **Só acha e vai**: um material (o bloco à vista mais perto, senão o lugar com mais dele à vista) ou `caverna`, `ravina`, `paredão`/`montanha`, sem minerar. `distancia` padrão 48, máximo 64 |
| `cavar_escada(profundidade, largura?, direcao?)` | `companion.dig` | Escada para baixo (1 a 64 degraus; largura 1 a 3) |
| `cavar_tunel(comprimento, largura?, altura?, direcao?)` | `companion.dig` | Túnel reto (1 a 64 blocos; padrão 1x2, ex.: 3x3); para na água/lava |
| `quebrar_bloco(x, y, z)` | `companion.dig` | Quebra **um** bloco exato: vai até alcançar (cavando/construindo se preciso) e quebra, recolhendo o que cair |
| `vir_ate(alvo?)` | `world.blocks` | "Vem aqui", "vem até mim": vai pelo caminho do host (cava e faz ponte se precisar) até ficar perto do dono (ou da entidade `alvo`). Para ir junto o tempo todo, `seguir` |

Alvo desconhecido, formato ou direção inválidos e números faltando voltam `erro: ...` sem começar nada. Num servidor
sem a permissão de minerar (`companion.dig` não declarada), as de `companion.dig` somem sozinhas.

#### Companheira humana e RPGs (protocolo 1.9)

Ferramentas genéricas ([CONTRACTS §22](CONTRACTS.md#22-companheira-humana-rpgs-e-skyrim-protocolo-19)): valem em
qualquer jogo que declare a capacidade (Minecraft, Skyrim, mock). As listas de `usar_habilidade` e `mudar_aparencia`
vêm do próprio jogo (`params` da capacidade) e vão ao modelo como `enum` no esquema — o modelo só vê nomes que existem.

| Ferramenta | Capacidade | O que faz |
| --- | --- | --- |
| `esperar(passear?, raio?, x?, y?, z?)` | `companion.control` | "Me espera aqui": fica parada (ou vai até x, y, z e para lá); `passear = true` passeia à toa no raio (vazio = o padrão do jogo). Vale até outra ordem (`seguir`, `andar_ate`, `parar`) |
| `interagir(entityId?, x?, y?, z?)` | `companion.interact` | Usa um objeto como o jogador: abre/fecha porta, puxa alavanca, abre baú, revista corpo. Tudo vazio = o mais perto à frente. O fim chega como evento (`companion.action_finished`) |
| `usar_habilidade(habilidade, targetId?, x?, y?, z?)` | `companion.abilities` | Feitiço, grito ou poção do conjunto dela (`habilidade` = um de `params.list`, sem ligar para maiúscula). Alvo vazio = ela mesma ou o alvo do combate. Nome fora da lista → erro sem chamar o jogo |
| `mudar_aparencia(aparencia)` | `companion.appearance` | Troca a aparência (roupa/avatar) para um de `params.avatars`. Nome fora da lista → erro sem chamar o jogo |
| `ativar(entityId?, x?, y?, z?)` (jogador) | `player.autopilot` | Player IA: ativa um objeto perto (porta, alavanca, baú, corpo; como apertar o botão de usar). Não anda: chegue perto antes. Fim em `player.task_finished` |

Enquanto o jogo segura a companheira (diálogo, cena, queda — a **regra de controle**), toda ferramenta dela volta
`erro: o jogo está controlando a companheira (<causa>)`. A memória de eventos resume os eventos novos ("o jogo tomou
Lia (diálogo)...", "Aldeão disse: ...", "missão concluída: ...", "Alice entrou em Whiterun (pela primeira vez)").

### 6.1 Memória do personagem

Um personagem pode **lembrar** entre conversas, recargas e sessões de jogo: `ctx.Memory("Lia")` devolve a memória
persistente dele — fatos, episódios, relações com cada pessoa e um resumo —, gravada no projeto (por mundo; detalhes
no [guia de scripts](SCRIPTS.md)). Com a IA, a memória entra de três jeitos:

| Para... | Use |
| --- | --- |
| a IA **saber** o que o personagem lembra | `.WithMemory(lia, about: quem)` no pedido |
| a IA **anotar, buscar e mudar de opinião** sozinha | `GameToolset....WithMemory(lia)` + `.WithGameTools(...)` |
| episódios antigos virarem um **resumo** | automático com a IA no projeto (`AiMemory.CreateSummarizer`) |

**NPC que lembra de quem fala com ele** (sem ferramentas: o script anota):

```csharp
var lia = ctx.Memory("Lia");                    // a mesma memória a cada chamada (e depois da recarga)
lia.Met(quem);                                  // quem = o nome de quem falou (do evento player.chat)
var resposta = await ctx.Ai("rapido").Conversation("lia", "Você é a Lia, uma aldeã simpática.")
    .Prompt($"{quem} disse: \"{fala}\"")
    .WithMemory(lia, about: quem)               // resumo, fatos, a relação com quem e as lembranças ligadas à fala
    .AskOrDefaultAsync("Hm? Pode repetir?", ct);
lia.Remember($"{quem} disse \"{fala}\"; Lia respondeu \"{resposta}\"", about: [quem]);
```

**Companheiro que anota sozinho** (ferramentas da memória junto com as de jogo):

```csharp
var lia = ctx.Memory("Lia");
var tools = GameToolset.ForCompanion(ctx.Session, liaId).WithMemory(lia);
var r = await ctx.Ai().Prompt($"{quem} disse: \"{fala}\"")
    .WithContext().WithMemory(lia, about: quem).WithGameTools(tools).SendAsync(ct);
foreach (var c in r.ToolCalls.Where(c => c.Name is "anotar" or "guardar_fato" or "opiniao"))
    ctx.Log.Info($"Lia: {c.Name} → {c.Result}");
```

Num cérebro, o mesmo vale em `Tools(ctx)`: `GameToolset.ForCompanion(ctx.Session, liaId).WithMemory(ctx.Memory("Lia"))`.

**O bloco `[Memória de <nome>]`** (`WithMemory`) entra logo depois do `[Contexto do jogo]`, montado no envio com
`memória.Describe(about, query: <o texto do pedido>)`: o resumo, os fatos, a relação com `about` (afinidade,
encontros, notas) e as lembranças ligadas ao pedido, mais as recentes. Ele cabe no `contextTokens` do perfil (contado
à parte do contexto do jogo): passou, vai com menos lembranças e, no fim, cortado. Memória nova também entra
("Nenhuma lembrança ainda."; "Relação com Alice: nenhuma ainda") — a IA sabe que é o primeiro encontro. Vale com
`InConversation`/`Conversation`, `WithContext`, ferramentas, votação e `PreviewAsync`, e aparece no rastro (painel
IA → Chamadas → contexto) como os outros blocos. `about` é o nome (ou id) de quem fala, igual ao usado nas relações.

**As ferramentas da memória** (`GameToolset.WithMemory(memória)`, em qualquer conjunto — `Empty(ctx.Session)` para só
elas):

| Ferramenta | Argumentos | O que faz | Em `DryRun` |
| --- | --- | --- | --- |
| `lembrar` | `consulta`, `sobre?` | busca lembranças (palavras da consulta + recência + importância; `sobre` filtra) e mostra a relação com `sobre` | executa (só leitura) |
| `anotar` | `texto`, `importancia?` (0 a 1, padrão 0.5), `sobre?` | guarda um episódio com origem `ia` | `simulado: ...` (não muda a memória) |
| `guardar_fato` | `chave`, `valor` (texto, número ou verdadeiro/falso) | guarda (ou troca) um fato | `simulado: ...` |
| `opiniao` | `quem`, `mudanca` (−0.3 a 0.3), `motivo` | muda a afinidade (limitada a ±0.3 por vez); o motivo vira nota da relação | `simulado: ...` |

- Não dependem de capacidade da sessão; `Only`/`Except` valem como para as outras; cada uso vai a
  `AiResult.ToolCalls` e ao rastro.
- Com elas, o system do pedido ganha uma dica curta: *"Você tem memória entre as conversas: use anotar para guardar o
  que for importante (nomes, combinados, promessas, gostos); ..."* (só cita as ferramentas que ficaram no conjunto).
- O modelo costuma copiar `Alice #p1` do contexto: em `quem`/`sobre` fica só o nome (`Alice`).
- Por que no `GameToolset` (e não um conjunto separado): um pedido aceita `WithGameTools` **ou** `WithTools`, não os
  dois; no mesmo conjunto, as ferramentas da memória ganham de graça o `DryRun`, o rastro e `Only`/`Except`.

**O resumo.** Passou de `maxEpisodes` (padrão 300), a memória compacta em segundo plano: os episódios antigos viram
um resumo curto feito pelo motor-llm — em português, na terceira pessoa, até ~1200 caracteres, mantendo nomes, lugares
e combinados —, e só os mais novos ficam inteiros. Com a IA no projeto, o host liga isso sozinho
(`AiMemory.CreateSummarizer(ambiente)`, perfil padrão do projeto). Cada resumo aparece no rastro com a origem
`memória` e a marca `resumo de <nome>`. **Sem o motor** (ou com erro, prazo ou limite), os episódios mais velhos e
menos importantes são cortados — nada trava.

## 7. Várias IAs: reserva, votação e roteador

**Reserva (automática).** Antes de enviar, o ModBridge confere o modelo do perfil: ausente ou com erro, sem visão
quando há imagem, sem ferramentas quando há ferramentas, sem JSON numa decisão → passa ao próximo perfil de
`fallback`. Os erros `ModeloInexistente`, `ModeloIndisponivel`, `SemMemoria` e `SemSuporteAMidia` do motor também
passam à reserva. O rastro marca `fallback` (e `AiResult.FallbackFrom` diz de qual perfil veio). Motor fechado não
tem reserva (é o mesmo motor): vira `AiUnavailableException`.

**Votação.** O mesmo pedido — print e contexto montados **uma vez** — vai a vários perfis **em paralelo**:

```csharp
var vote = await ctx.Ai().Prompt("Qual a próxima ação?").WithContext().VoteAsync<Plano>(["visao", "rapido"], ct);
ctx.Log.Info($"{vote.Winner.Acao} (acordo {vote.Agreement:P0})");
foreach (var b in vote.Ballots) ctx.Log.Info($"{b.Profile}: {(b.Ok ? b.Value?.ToString() : b.Error)} em {b.Elapsed.TotalMilliseconds:0} ms");
```

Vence a maioria (comparando o JSON de cada valor); empate = a ordem da lista; perfil que falha conta como voto com
erro; todos falharam → lança. Num cérebro: `p.Vote("visao", "rapido")`. Vote em tipos **de opções** (enums,
`bool`, inteiros pequenos): um campo de texto livre quase nunca sai igual de dois modelos, e todo voto viraria
empate.

**Roteador.** Um perfil rápido lê só o prompt e escolhe um rótulo; o pedido inteiro vai ao perfil daquela rota:

```csharp
var result = await ctx.Ai().Prompt(pergunta).WithScreen()
    .RouteAsync("rapido", new Dictionary<string, string> { ["conversa"] = "rapido", ["tela"] = "visao" }, ct);
ctx.Log.Info($"rota {result.RouteLabel}: {result.Text}");
```

## 8. Cérebros

Um **cérebro** é um tipo de componente do projeto (como ações e eventos): uma classe na pasta **`Cerebros/`** com
o atributo **`[Brain]`** que, a cada ciclo, **percebe** o jogo, pede uma **decisão** à IA local e **age**. O ModBridge
roda o ciclo sozinho; o Studio mostra e controla cada cérebro.

```csharp
[Brain("guarda", EveryMs = 3000, WakeOn = ["player.chat", "entity.damaged"])]
public sealed class Guarda : Brain<Guarda.Decisao>
{
    private const string GuardaId = "npc-guarda";   // o NPC (num projeto de verdade, vem do Compartilhado/)

    public enum Acao { Vigiar, Alertar, Perseguir }
    public sealed record Decisao(Acao Acao, string? Fala);

    protected override string SystemPrompt => "Você é o guarda do portão. Decida a próxima ação.";

    protected override void Perceive(Perception p, BrainCycle cycle) =>
        p.Screen().Context(GameContext.Default, o => o.ObserverId = GuardaId).Prompt("O que fazer agora?");

    protected override async Task ActAsync(Decisao d, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        if (d.Fala is { Length: > 0 } fala) await ctx.Session.Npcs.SayAsync(GuardaId, fala, ct: ct);
    }

    protected override Decisao? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) =>
        new(Acao.Vigiar, null);   // sem IA: continua vigiando (nulo = não age)
}
```

**O atributo** `[Brain("nome", ...)]`:

| Propriedade | Padrão | O que faz |
| --- | --- | --- |
| `Profile` | nulo | o perfil de IA (nulo = o padrão do projeto) |
| `EveryMs` | `3000` | o ritmo; `0` = só por evento ou à mão |
| `WakeOn` | `[]` | eventos que disparam um ciclo na hora (aceita curinga: `"entity.*"`) |
| `MaxCallsPerMinute` | `30` | passou → o ciclo é `rateLimited` (sem chamar a IA) |
| `StartEnabled` | `true` | começa ligado |
| `DryRun` | `false` | "só registrar": decide e registra, sem agir |
| `Description` | nulo | aparece no Studio |

**A classe**: `Brain<TDecisao>` (decisão tipada, por JSON) ou `Brain` (= `Brain<string>`, texto livre ou só
ferramentas). Você escreve:

| Membro | Quando |
| --- | --- |
| `Perceive(p, cycle)` (obrigatório) | monta o pedido do ciclo: `p.Prompt`, `Screen`, `Context`, `Note`, `Facts`, `Image`, `Conversation`, `Profile`, `Vote`, `Skip` |
| `ActAsync(decisão, ctx, cycle, ct)` (obrigatório) | age com a decisão (não roda em `DryRun`) |
| `SystemPrompt` | o system do cérebro (somado ao do perfil). O nome não é `System` de propósito: esconderia o namespace `System` |
| `Tools(ctx)` | ferramentas de jogo — só em `Brain` (texto); com decisão tipada são ignoradas (`MB0010`) |
| `ShouldThink(ctx, cycle)` | `false` pula o ciclo (ex.: o personagem ainda não existe) |
| `ShouldWake(ctx, e)` | filtra os eventos de `WakeOn`: `false` ignora o evento (não interrompe a IA nem vira ciclo). Ex.: `entity.damaged` só do jogador (`e.TargetId == idDoJogador`), e não de qualquer bicho por perto |
| `Fallback(ctx, cycle, erro)` | a decisão quando a IA falha (motor fechado, tempo, erro); nulo = não age |
| `OnStartAsync` / `OnStopAsync` | preparar e desmontar (ex.: soltar as teclas ao parar) |

O `p.Prompt` padrão é "Decida o que fazer agora."; `p.Conversation()` mantém o histórico entre ciclos (sem ele, cada
ciclo é independente); `p.Skip()` não chama a IA neste ciclo; `cycle.Trigger` diz o gatilho (`start`, `timer`,
`event` com `Event`, `manual` com `Reason`).

**O ciclo:**

1. `ShouldThink` → `Perceive` → o pedido (perfil, system do perfil + `SystemPrompt`, tag `cérebro:<nome>`) → a
   decisão (`VoteAsync`, ferramentas, `AskAsync` para texto, `DecideAsync<T>` para o resto) → `ActAsync`.
2. Gatilhos: ao começar (`start`), a cada `EveryMs` (`timer`), em cada evento de `WakeOn` (`event`) e por
   `ctx.Brains.Wake` (`manual`).
3. **Sem fila:** gatilho que chega durante um ciclo vira **pendente** — um só: evento > manual > timer; entre iguais, o mais recente
   — e roda logo depois. Evento de `WakeOn` que chega **enquanto a IA pensa** cancela essa chamada e começa o ciclo
   novo. `ActAsync` nunca é cancelado por estímulo (só pela parada do projeto).
4. IA falhou → `Fallback`; não nulo → `ActAsync` com ele (resultado `fallback`). Aviso no log no máximo 1 por minuto.
5. Erro em `Perceive`/`ActAsync` → erro de script, como nos outros componentes; 5 erros seguidos dobram o intervalo
   (até 30 s), que volta ao normal no primeiro ciclo bom.
6. Começa depois do `OnStart`/`OnConnected` dos outros componentes; para (cancela, espera, chama `OnStopAsync`) ao
   parar ou recarregar o projeto. O `ctx.State` sobrevive ao hot reload; as conversas no motor também (pelo nome).

Resultado de cada ciclo (Studio, vista Cérebros): `acted`, `dryRun`, `skipped`, `fallback`, `noAction`, `error`,
`cancelled`, `rateLimited`.

**Controle pelo script** (`ctx.Brains`): `List()`, `Start(nome)`, `Stop(nome)`, `Wake(nome, motivo)`,
`SetDryRun(nome, ligado)`, `IsRunning(nome)`. Ex.: uma ação "assumir-controle" que chama
`ctx.Brains.SetDryRun("piloto", false)`.

Regras do editor: `MB0007` (cérebro fora de `Cerebros/`), `MB0008` (perfil desconhecido), `MB0009` (`WakeOn` com
evento desconhecido), `MB0010` (ferramentas com decisão tipada); `MB0005` também acusa dois `[Brain]` com o mesmo
nome e `MB0006` a classe sem `[Brain]`, abstrata ou não pública. "Novo arquivo" → **Cérebro** cria o modelo.

### 8.1 Três níveis: reflexo, escolher e deliberação

O personagem pode ter **três níveis** de decisão (proposta aprovada:
[propostas/APRENDIZADO-3-NIVEIS.md](propostas/APRENDIZADO-3-NIVEIS.md); a §9 de lá é o contrato):

| Nível | Onde | Quando | O que faz | Aprende |
| --- | --- | --- | --- | --- |
| **1. Reflexo** (`[Reflex]`, `Reflexos/`) | modbridge | todo tique (padrão 150 ms), com ou sem IA | age na hora (recuar, atacar, fugir, bloquear...) | **pesos por característica × ação**, com crédito causal; também **observando** o nível 2 |
| **2. Escolher** | motor-llm | só quando a situação muda de verdade (prazo ~150 ms) | escolhe a **tática** dos próximos segundos numa lista já filtrada | camada do motor, com as recompensas que o modbridge manda |
| **3. Deliberação** (`[Brain]`, `Cerebros/`) | motor-llm | chat, planos | conversa, planeja, usa ferramentas | não muda pesos; lê da memória as frases do que os níveis 1 e 2 aprenderam |

**Planos:** o nível 3 monta um plano (`ctx.Plans`: habilidades, condições, receitas em código ou em `Planos/*.json`;
[SCRIPTS.md §6.9](SCRIPTS.md#69-planos)), o runner o executa passo a passo e o **nível 4** confere e corrige
([§8.3](#83-nível-4-refletir)).

**Declarar** (tudo no `Configure`; o motor do aprendizado faz o resto):

```csharp
[Reflex("parceiro-combate", TickMs = 150)]            // Task = tarefa no motor (padrão "<jogo>/<projeto>/<nome>")
public sealed class CombatReflex : ReflexBrain<MeuSentido>
{
    protected override void Configure(ReflexBuilder<MeuSentido> r, ScriptContext ctx)
    {
        r.Perception(Perception<MeuSentido>.Create((c, ct) => LerAsync(c, ct)));   // nulo = nada a perceber
        r.Subject(s => s.MeuId).Owner(s => s.DonoId);
        r.Category("ameaca_tipo", s => s.Ameaca, "ameaça");
        r.Buckets("ameaca_distancia", s => s.Distancia, [0, 2, 4, 8, 16], "distância", "blocos");
        r.Cross("ameaca_tipo", "ameaca_distancia");
        r.Critical(s => s.MinhaVida < 0.3);                                         // sem exploração

        r.Action("recuar", "afasta-se 3 blocos").Target(s => s.AmeacaId).Run((c, s, ct) => RecuarAsync(c, s, ct));
        r.Impact("levei_dano", "eu levo dano").On(EventTypes.EntityDamaged).Victim(Who.Self).PerAmount(-0.5);
        r.Prior("ameaca_tipo=creeper", "recuar", 2);
        r.Forbid("atacar").When(s => s.AmeacaEhODono);
        r.Force("fugir").When(s => s.MinhaVida < 0.15);
        r.Choose(c => c.Motor().OnChange("ameaca_tipo", "ameaca_distancia").Deadline(TimeSpan.FromMilliseconds(150)));
    }
}
```

No Minecraft há o pacote pronto (`MinecraftCompanionReflex`, `MinecraftLearning`: percepção de combate, ações do
companheiro e a tabela de impactos).

**Percepção.** Características categóricas (`ameaca_tipo=creeper`), sim/não (`na_agua=sim`/`nao`), números em
faixas (`Buckets(... [0, 2, 4, 8, 16])` → `2-4`, `16+`, `<0`) e combinações (`a×b=va×vb`); valor nulo = ausente.
`Key(...)` = a chave da situação (padrão: todas, sem as combinações); `Entities(...)` = ids envolvidos; `Subject`,
`Owner`, `Allies` = quem é quem nos impactos; `Categorize(tipo → categoria)` = para `TargetCategory`. A **frase
canônica** (vai ao nível 2) é `rótulo: valor[ unidade]` na ordem declarada, separada por "; " (faixas com travessão:
`distância: 2–4 blocos`), seguida dos trechos de `Describe`.

**Ações.** `Action(nome, descrição)` com `When` (máscara), `Cooldown`, `Duration` (quanto ocupa o corpo; padrão
600 ms), `Interruptible`, `Target` (crédito causal) e `Run` (dispara o comando e volta). "nada" existe sempre.

**Impactos** (recompensa: + bom, − ruim). Por evento: `On(tipo)` + `Victim(who)` (testa a Source do evento) e
`Attacker(who)` (a Target); `Who`: `Self` = `Subject`, `Owner`, `Ally`, `Player` (jogador que não é o dono), `Other`,
`Any`. `TargetCategory`/`TargetType` olham a **outra** entidade: com só `Attacker`, a Source (tipo em `data["type"]`);
senão a Target (tipo em `data["attacker_type"]`, `["killer_type"]` ou `["target_type"]`); sem o tipo nos dados, o
último visto no estado da entidade. Valor: `Value(v)` ou `PerAmount(v, chave)` (= v × `data[chave]`), teto `Max`,
`Window` (padrão 10 s), `HalfLife` (padrão 3 s), `Causal`. Contínuos: `While(cond).PerSecond(v)` (valor × tempo).
Manuais: `ctx.Reflexes.Reward(nome, valor, motivo, entidade?)`.

**O motor do aprendizado (nível 1).** `nota(ação) = viés(ação) + Σ peso(ação, característica=valor)` das presentes.
Peso não aprendido = o bom senso (`Prior`; `Bias`) ou 0; travado no Studio = o valor da trava (≤ −1e6 = **proibido**
naquela característica). Decide: máscara (condição, intervalo, `Forbid`, travas) → nota → gulosa com **exploração
segura**: `ε = max(0,02; 0,2/√(1+n))` por chave da situação, **zero em perigo crítico**, só entre as plausíveis (nota ≥
melhor − 3); **modo treino**: `ε × 3`, mínimo 0,1. Cada decisão fica **aberta** pela maior janela dos impactos (padrão
10 s); uma recompensa é dividida entre as abertas por `2^(−idade/meia-vida) × (1 se o alvo da decisão é a Source ou a
Target do evento, senão 0,25)`, normalizado. Ao fechar, `G` (limitado a ±20) atualiza `w ← w + α·(G − nota)·x` (x
normalizado: 1/k por termo presente), `α = 0,2/(1 + n/50)`, mínimo 0,02, pesos em ±10. Decisões do nível 2 também
atualizam (aprende observando).

**Árbitro**, a cada tique: (1) `Force` casou → executa (emergência) e cancela a tática do nível 2; (2) tática do
nível 2 em vigor (no prazo, mesma chave) → mantém; (3) senão o nível 1 decide (com o corpo livre) e executa; (4) a
chave do nível 2 mudou, o motor está disponível e dentro de `MaxPerSecond` → pede Escolher (sem esperar); resposta no
prazo vira a tática por `Tactic` (padrão 2 s); atrasada é ignorada e vai `Resultado(executada=false)`. Com uma ação ≠
"nada" (e ~3 s de calma depois), `ctx.Reflexes.IsActive` é verdadeiro e os cérebros **esperam** antes de pensar e de
agir (até 30 s). Erros no código do reflexo vão para o log; 3 seguidos = **modo seguro** (só o bom senso), 5 = o
intervalo dobra (até 5 s).

**Nível 2.** Vem do mesmo caminho dos cérebros: o ambiente de IA do projeto → `ReflexChoosers` (quem implementa o
`MotorReflexChooser` registra a fábrica; sem IA = nulo = só o nível 1). O modbridge manda a frase, as ações válidas e
a exploração (`Off` em perigo crítico, `Training` no modo treino, senão `Auto`); ao fechar cada decisão manda o
`Resultado` final com as partes (`matou_hostil +3; dono_ferido −2`).

**Memória** (global por reflexo): `.state/aprendizado/<nome>/` (no nativo vinculado, na pasta de dados do nativo) —
JSON (`modelo.json`, `historico.jsonl`, `estatisticas.json`, `definicao.json`, `pontos/`) ou SQLite
(`aprendizado.db`), conforme a seção `"memory"` do projeto; grava com a gravação automática da memória, na recarga e
ao parar. Guarda o modelo, as últimas 5.000 decisões **com os eventos brutos de recompensa** e a curva. **Pontos de
restauração** (com o arquivo da tarefa do motor quando o nível 2 está ativo), **exportar/importar**
(`.aprendizado`), **reprocessar** (recalcula `G` do histórico com a tabela de impactos atual, reaprende do bom senso e
manda as recompensas novas ao motor) e **zerar**. Os ajustes do Studio (impactos, bom senso, travas, modo treino)
ficam na seção `"learning"` do manifesto e valem na hora. A cada gravação, até 5 frases dos aprendizados mais fortes
(n ≥ 8) vão para a memória **global** do personagem (tipo `aprendizado`; nome = `r.Character(...)`, padrão o nome do
reflexo): "Aprendi: com ameaça = enderman, "atacar" costuma dar ruim (14 vezes)."

**Pelo script** (`ctx.Reflexes`, `IReflexes`): `Reward`, `IsActive(nome?)`, `Start`/`Stop`, `Training`,
`Reset(nome, includeMotor)`, `SnapshotAsync(nome, rótulo)` (e `WaitIdleAsync`).

Regras do editor (mesmos códigos dos cérebros): `MB0007` (reflexo fora de `Reflexos/`), `MB0005` (dois `[Reflex]`
com o mesmo nome, sem diferenciar maiúsculas) e `MB0006` (`[Reflex]` sem `ReflexBrain<T>`, ou o contrário, abstrato
ou não público). "Novo arquivo" → **Reflexo** cria o modelo.

### 8.3 Nível 4: Refletir

Proposta aprovada: [propostas/NIVEL-4-E-PLANOS.md](propostas/NIVEL-4-E-PLANOS.md) (§9.2 é o contrato). O **nível 4**
confere se o **plano** de um agente (`ctx.Plans`, montado no nível 3) está dando certo e decide: **seguir**,
**reforçar**, **ajustar**, **replanejar**, **desistir** ou **perguntar**; e pode gravar uma **lição**. Mudar o
*caminho* pode, avisando no chat; mudar o *objetivo* pedido, só perguntando. Liga-se no cérebro:

```csharp
[Brain("parceiro", EveryMs = 0, WakeOn = ["player.chat"])]
public sealed class Parceiro : Brain
{
    // null (o padrão) = sem nível 4. Character: de quem é a memória das lições (nulo = o agente do plano).
    protected override ReflectionOptions? Reflection => new() { LongTaskEvery = TimeSpan.FromSeconds(90), Character = "Parceiro" };

    // O estado em texto (mochila, mão, vida, dono, dia/noite, arredores). Roda na thread da reflexão.
    protected override string DescribeForReflection(ScriptContext ctx) => "mochila: 3 pedregulho, 1 picareta de madeira; vida 80%; dono a 6 blocos; dia";

    // A fala da reflexão chega aqui; o projeto fala no jogo do jeito dele (o nível 4 nunca fala direto).
    protected override Task OnReflectionSaidAsync(ReflectionSpeech fala, ScriptContext ctx, CancellationToken ct) =>
        ctx.Session.Npcs.SayAsync(MeuNpc, fala.Text, ct: ct);
    // ... Perceive, ActAsync ...
}
```

| `ReflectionOptions` | Padrão | O que faz |
| --- | --- | --- |
| `AfterOrder` | 5 s | depois de um plano iniciado com `Order` (o pedido do dono): "começou de verdade?" |
| `StallAfter` | 15 s | passo sem andamento (`Report`) nem fim há tanto tempo ("parado") |
| `LongTaskEvery` | 60 s | a cada tanto com o plano rodando (zero = nunca) |
| `AfterFight` | `true` | depois de cada luta (um reflexo agiu e há 10 s sem nenhum agindo): revisão dos reflexos ([§8.4](#84-sugestões-de-pesos-depois-de-cada-luta)) e uma reflexão do plano que estiver rodando |
| `Profile` | nulo | perfil de IA (nulo = o do cérebro) |
| `MinInterval` | 5 s | intervalo mínimo entre duas reflexões do mesmo agente |
| `Character` | nulo | dono da memória das lições (nulo = o agente do plano) — extensão além da §9.2 |
| `ThinkWhileActing` | `true` | **pensar enquanto age**: nenhuma reflexão deixa o personagem parado esperando a IA (veja abaixo); `false` = o modo antigo |
| `YieldToConversation` | `true` | **a conversa vem antes**: quando o cérebro acorda por um evento de `WakeOn` (o chat), a reflexão em curso larga o motor-llm e é refeita depois do ciclo; `false` = as duas disputam o motor |

Além desses, um **passo que falhou** (e as alternativas dele) chama o nível 4 **antes de o runner desistir**.
**Nunca** há duas reflexões ao mesmo tempo por agente (a da falha espera a vez, até 30 s) e `MinInterval` vale para
todas. **Sem IA** (motor fechado, perfil sem modelo, modelo **carregando**) não reflete: o plano segue sozinho. Planos
com `PlanStartOptions.Reflect = false` ficam de fora.

**Pensar enquanto age** (`ThinkWhileActing`, o padrão). O modelo pode levar vários segundos; nesse tempo o personagem
continua agindo:

- **Gatilhos por tempo, parado e luta:** o passo continua. Quando a decisão chega e muda algo, o motor aplica — o passo
  rodando é interrompido do jeito de sempre e o novo começa — e a fala avisa a troca.
- **Passo que falhou:** o runner chama o nível 4 em segundo plano e **tenta o passo de novo na hora** (a ação
  provisória). Quando a decisão chega, só mexe se mudar algo: `seguir`/`reforcar` (ou sem decisão) não mexem — ele já
  está tentando; `ajustar`/`replanejar` interrompem a tentativa e seguem pelo novo; `desistir` interrompe e o plano
  falha; `perguntar` deixa a tentativa seguir e o próximo passo espera a resposta. Se a tentativa provisória também
  falhar antes da decisão (ou depois de um `seguir`), o plano falha — o mesmo que sem IA. O pedido avisa a IA de que ele
  já está tentando de novo.
- **Decisão velha é descartada:** o motor guarda onde o plano estava quando a IA começou a pensar (o plano e o passo
  atual); se mudou — revisão, ajuste, o passo andou, o plano terminou —, a decisão não é aplicada nem dita (no registro,
  `applied: false` e o motivo em `error`); a lição fica. Nos gatilhos por tempo, `ajustar` um passo que ainda falta vale
  se o plano não foi revisado. `ajustar` com os mesmos argumentos não interrompe o passo.
- `ThinkWhileActing = false` volta ao modo antigo: o runner espera a decisão da falha (até 90 s) sem rodar nada.

**A conversa vem antes** (`YieldToConversation`, o padrão). O mesmo motor-llm atende a conversa do cérebro e a
reflexão — sem isto, a resposta ao chat podia ficar na fila atrás de uma reflexão. Quando um evento de `WakeOn` acorda
o cérebro, o `BrainRunner` avisa o motor de reflexão: a reflexão em curso é **cancelada** — o pedido no motor também
(o cliente do motor-llm manda `Cancelar` para o pedido, que interrompe a geração) — e refeita quando o ciclo termina;
nenhuma reflexão nova começa enquanto isso (a de um passo que falhou e a dos gatilhos por tempo esperam; o gatilho não
se perde). Uma conversa sem fim avisado vence sozinha em 2 min. O nível 2 (Escolher, no reflexo) não muda: em combate,
continua na frente.

**O pedido** vai numa conversa própria (`refletir:<agente>`; não suja a do cérebro), com o system do perfil + o
`SystemPrompt` do cérebro (a personalidade, para a fala) + as instruções do nível 4, e os blocos `[Pedido]` (o pedido
original, de quem e o que foi respondido), `[Plano]` (objetivo e passos com situação — feito, pulado, falhou, agora,
falta —, argumentos e motivo), `[Histórico]`, `[Revisões anteriores]`, `[Andamento recente]` (os eventos do plano),
`[Estado atual]` (`DescribeForReflection`), `[Habilidades]` (nome: descrição), `[Lições]` e `[Gatilho]`. A resposta é
**JSON preso a um esquema** (as habilidades registradas viram `enum`; rastro: origem `refletir:<agente>`, tag `refletir`). Todo pedido em JSON
sem `MaxTokens` próprio tem teto de pelo menos 1500 tokens: o `maxTokens` do perfil é o da fala e o cortaria no meio:

```json
{ "veredito": "seguir|reforcar|ajustar|replanejar|desistir|perguntar",
  "motivo": "texto curto",
  "fala": "frase para o jogador (obrigatória em ajustar/replanejar/desistir/perguntar)",
  "ajuste": { "passo": "id", "args": { } },
  "plano": { "objetivo": "...", "passos": [ { "id", "habilidade", "args", "descricao", "pular_se", "pronto_quando" } ] },
  "licao": "opcional: o que aprender para a próxima vez" }
```

**Validação:** veredito desconhecido ou JSON inválido → `seguir` (no registro, `valid: false` e a nota); `ajustar` só
num passo aberto (o atual ou um que falta) e com `args` objeto; `replanejar` só com habilidades registradas, e com
**outro objetivo** (comparado sem acento, maiúsculas, plural e palavras vazias; os números têm de ser os mesmos) vira
**perguntar**, com o plano proposto; sem `fala` num veredito que muda algo, uma frase padrão com o motivo (em
`seguir`/`reforcar` a fala é ignorada: nada de falar à toa).

**Aplicar:**

| Veredito | Gatilhos por tempo e luta | Passo que falhou (o runner aplica; pensando enquanto age, por cima da nova tentativa) |
| --- | --- | --- |
| `seguir` | nada muda | a nova tentativa segue; se falhar, o plano falha (modo antigo: o plano falha já) |
| `reforcar` | nada muda | tenta o passo de novo (pensando enquanto age: já está tentando — nada muda) |
| `ajustar` | `run.Adjust(passo, args, motivo, fala)` | ajusta (args juntados aos do passo) e tenta de novo |
| `replanejar` | `run.Revise(plano, motivo, fala)` (origem `reflexao`) | troca os passos a partir do que falhou |
| `desistir` | `run.Cancel(motivo)` | o plano falha com o motivo |
| `perguntar` | o plano vai para `WaitingAnswer` (com o plano proposto, se veio) | idem (a nova tentativa segue até a resposta) |

Na **pergunta**, a fala é a pergunta (`run.Ask`): o plano fica em `WaitingAnswer` e a próxima mensagem do dono
("sim"/"não") decide — o projeto chama `run.Answer(true|false)` (sim = aplica o plano proposto, se veio).

**A fala** do nível 4 nunca vai direto ao jogo; chega ao projeto por dois caminhos, sem repetir:

- `ajustar`, `replanejar`, `desistir` → **`OnReflectionSaidAsync(ReflectionSpeech, ctx, ct)`** do cérebro (`Agent`,
  `Text`, `Verdict`, `Reason`, `RunId`, `Goal`, `Trigger`), em segundo plano e com teto de 15 s. Sem sobrescrever, a
  frase só vai para o log;
- `perguntar` → o evento **`PlanEventKind.WaitingAnswer`** de `ctx.Plans.Changed` (`Detail` = a pergunta), o mesmo de
  qualquer pergunta de plano (também a que o runner aplica depois de uma falha).

A frase também fica nas revisões do plano (`PlanRevision.Said`) e no registro.

**Lições:** a `licao` vira lembrança na memória **global** do personagem (`Character`, senão o agente): tipo `licao`,
importância 0,7, origem `refletir`, até 30 (as mais velhas saem; a mesma lição de novo só fica mais nova). As 10 mais
novas entram no pedido do nível 4; no nível 3, junte com
`p.Note("Lições", ReflectionLessons.Describe(ctx.Memory("Parceiro", global: true)))` ("Lições: a; b; c").

**Registro:** `.state/planos/reflexoes.jsonl`, uma linha por reflexão: `{ at, agent, runId, goal, trigger, verdict,
reason, said, lesson, applied, valid, note, error, ms, tokens, promptTokens, completionTokens, profile, model, traceId,
original }` (`trigger` = `ordem` | `parado` | `falha` | `periodico` | `luta`; `original` = o veredito da IA quando a
validação trocou). Passou de 512 KB, fica com as últimas 500. `ReflectionLog.Read(pastaDeEstado, limite)` lê (mais
novas primeiro); o Studio mostra na aba **Planos → Reflexões**.

### 8.4 Sugestões de pesos (depois de cada luta)

Com `AfterFight` (o padrão), quando a luta acaba o nível 4 manda à IA as **decisões da luta** de cada reflexo
(situação, ação, recompensas com as partes; as 25 mais recentes, sem as de "nada"), os **impactos** e o **bom senso**
atuais, e pede **no máximo 3 sugestões** por luta:

- `impacto` — mudar o valor (recompensa) de um impacto (`id`);
- `bom_senso` — mudar o peso inicial de uma ação numa característica=valor (de −10 a 10).

**Nada é aplicado sozinho.** As válidas ficam **pendentes** em `.state/aprendizado/<reflexo>/sugestoes.json` (até 30
por reflexo; a mesma mudança sugerida de novo troca a anterior) e aparecem na aba **Sugestões** do painel Aprendizado,
com o porquê. **Aceitar** aplica pelo mesmo caminho de `learning/impacts/set` / `learning/priors/set` (vai para a seção
`"learning"` do manifesto e vale na hora); **recusar** só tira da lista. Validação: só reflexos da luta, impactos que
existem, característica=valor já vista (sem combinações) e ação do reflexo, número finito e diferente do atual (o
`atual` mostrado é sempre o de agora). Sem IA, não revisa. RPCs `learning/suggestions`, `/accept` e `/reject`:
[STUDIO-CONTRACTS](STUDIO-CONTRACTS.md) §10.1.

## 9. No Studio

- **Barra de status:** item **IA** — ponto colorido e o modelo (ou "fechado"); o clique abre o painel IA.
- **Painel IA** (ao lado de Console, Problemas e Eventos):
  - **Chamadas** — cada pedido: hora, origem (script ou `cérebro:<nome>`), perfil → modelo, resultado, tempo e
    tokens; ao expandir, o system, o contexto, o prompt, a miniatura do print, a resposta e as ferramentas chamadas.
    É o jeito de ver **exatamente** o que foi ao modelo. Chamada a modelo online: selo do provedor e custo estimado.
  - **Cérebros** — cada cérebro com iniciar, parar, acordar e "só registrar", e a última decisão.
  - **Memória** — as memórias dos personagens do projeto, por mundo: resumo, fatos, relações e episódios (o que a IA
    anotou tem origem `ia`); apagar um item ou limpar a memória inteira.
- **Painel Aprendizado** (reflexos, [§8.1](#81-três-níveis-reflexo-escolher-e-deliberação); RPCs `learning/*` em
  [STUDIO-CONTRACTS](STUDIO-CONTRACTS.md)): a lista dos reflexos (tarefa, decisões, recompensa média recente,
  exploração, modo treino, estado do nível 2), **Agora** (características ao vivo, nota de cada ação, quem decidiu),
  **Decisões** (linha do tempo com alternativas, recompensas que chegaram depois e o "por quê"), **Pesos** (editar e
  travar), **Impactos** e **Bom senso** (editáveis, valem na hora), **Curva**, **Sugestões** (as do nível 4 depois de
  cada luta, com aceitar/recusar e o porquê: [§8.4](#84-sugestões-de-pesos-depois-de-cada-luta)), pontos de
  restauração, exportar/importar, reprocessar, zerar e modo treino. Com o projeto parado, mostra o que está gravado.
- **IA e modelos** (menu e bandeja): status do motor, o **modelo de IA padrão do ModBridge**
  ([§4.1](#41-modelo-padrão-do-modbridge-e-opção-ai-model)), **Modelos online** (aceite com o texto do motor, revogar,
  provedores com/sem chave e os recomendados — [§4.2](#42-modelos-online-opcional)), placas de vídeo (VRAM livre),
  modelos com Carregar (na `gpu:0`, `gpu:1` ou `cpu`) e Descarregar (selos "padrão do motor" e "padrão do ModBridge";
  os online com o selo do provedor, "dados saem do computador" e "Usar como padrão"), o editor de perfis (salva a
  seção `ai` do manifesto; modelo online com selo e o aceite antes) e **Testar perfil**.
- **Opções** (painel do projeto): a opção `ai-model` vira a lista dos modelos do motor
  ([§4.1](#41-modelo-padrão-do-modbridge-e-opção-ai-model)).
- **Explorador:** o grupo **Cérebros**; "Novo arquivo" oferece **Cérebro**.
- **Galeria:** o grupo **IA local** com os [exemplos](#13-exemplos).
- **Bandeja:** a linha da IA na dica ("IA: pronta — gemma-4-E2B-it na VRAM (gpu:0)", "IA: motor-llm fechado") e
  "Abrir motor-llm" quando o motor está fechado.
- **Configurações** (`studio.json`): `aiEnabled` (desligado = o Studio não consulta o motor), `motorLlmPath`
  (preenchido sozinho quando o `EvMachMotorLLM` é visto rodando), `startMotorWithStudio`, `aiDefaultModel` (o modelo de
  IA padrão do ModBridge; vazio = o padrão do motor-llm).

O rastro guarda as últimas 200 chamadas na memória (a imagem só nas 20 últimas); `"trace": false` no manifesto
desliga o registro do projeto.

## 10. Erros

| Exceção | Quando | O que fazer |
| --- | --- | --- |
| `AiUnavailableException` | o motor-llm está fechado (ou em outro endereço) | abrir o motor; no script, `...OrDefault...` ou `try/catch` |
| `AiTimeoutException` | passou do `timeoutMs` do perfil (ou de `Timeout(...)`) | pedir menos (`maxTokens`, `imageTokens`), modelo menor, ou aumentar o limite |
| `AiRateLimitedException` | passou de `maxCallsPerMinute` do perfil | chamar menos (ou aumentar o limite) |
| `AiNotSupportedException` | nenhum perfil da cadeia de reserva serve (sem visão, ferramentas, JSON ou áudio) | um perfil com o modelo certo na reserva |
| `AiOnlineConsentRequiredException` | modelo online (`provedor:modelo`) sem o aceite no motor (ou revogado) e sem reserva local que sirva | aceitar em IA e modelos › Modelos online, ou um perfil local na reserva ([§4.2](#42-modelos-online-opcional)) |
| `AiException` | a base de todas: perfil desconhecido, seção `ai` inválida... (`Outcome`, `Profile`) | ler a mensagem: ela diz o que falta |
| `OperationCanceledException` | o `ct` foi cancelado (parada, recarga) | nada: a geração já foi cancelada no motor |
| `LlmException` (e derivadas) | só no cliente cru, `ctx.Llm()`; tem o `Code` do motor e, nos online, o `Reason` (`sem_chave`, `cota`…); `LlmOnlineConsentRequiredException` = sem o aceite | ver o guia do motor-llm |

Comportamentos automáticos:

- `...OrDefault...` transformam **qualquer** `AiException` no valor reserva + um aviso no log (no máximo 1 por
  minuto por origem). Só `OperationCanceledException` passa.
- Conversa que passou do contexto do modelo (`ContextoExcedido`) → a conversa recomeça sozinha e o pedido é refeito
  só com a mensagem atual (aviso no log).
- `WithScreen` sem print possível (sessão sem `media.screen`, janela não achada) → o pedido segue **sem imagem**, com
  `[Tela] indisponível: <motivo>` no texto, e um aviso no log (no máximo 1 por minuto).
- Áudio (`WithAudio`): a API está pronta, mas o motor ainda não aceita → `AiNotSupportedException`.
- Memória (`WithMemory`) com erro ao montar o bloco → o pedido segue sem ele (aviso no log, no máximo 1 por minuto).
  Ferramenta da memória com argumento ruim → resultado `"erro: ..."` para o modelo. Resumo da memória sem motor (ou
  com erro) → os episódios mais antigos são cortados, com um aviso no log.

## 11. Desempenho

Medido pelo cliente C# do motor-llm, Gemma 4 E2B (Q8) numa RTX 3080 Ti:

| Medida | Valor |
| --- | --- |
| 1º pedaço de texto | ~100 ms (pergunta avulsa); ~50 ms no 2º turno de uma conversa (reaproveita o contexto) |
| Velocidade da resposta | 113–127 tokens/s |
| Quadro de 70 tokens ao vivo (320×240) | 110–230 ms da chegada ao contexto pronto |
| Imagem de 280 tokens | ~0,6 s (a mesma imagem de novo: ~0,3 s) |
| Motor fechado | o pipe ausente falha em ~14 ms (o projeto não trava esperando) |

Medido no jogo (Minecraft 26.4.1, verificação da v0.3 — RTX 3080 Ti + GTX 1660 Super, motor-llm 0.1.0):

| Pedido | Gemma 4 E2B (`gpu:0`) | Qwen3.5-0.8B |
| --- | --- | --- |
| Print + prompt + system + contexto (`ia/01`) | ~2 s no total, 1º token em ~0,7 s | — (não vê imagem) |
| Decisão tipada com contexto (~500 tokens) | ~1–1,5 s | ~9 s (processa o prompt a ~100 tokens/s) |
| Pergunta curta (~35 tokens), fala de NPC (`ia/02`) | ~0,3 s até o 1º token | ~0,35–0,4 s até o 1º token |
| Ciclo de cérebro com conversa (`ia/04`) | 1,3–3,3 s (com o teto de 8192 tokens) | — |
| Ciclo de cérebro sem teto de conversa | 5–10 s (28 mil tokens de histórico) | — |

**Leitura:** neste motor, o Gemma 4 E2B é o perfil certo para quase tudo — visão, contexto, ferramentas e decisões.
O Qwen3.5-0.8B só compensa para pedidos **curtos** e sem contexto (ou como segundo voto). Ferramentas: o Gemma 4 E2B
chama bem quando o pedido é direto ("chame a ferramenta certa"); às vezes escreve a chamada como texto, e o ModBridge
a recupera (`LlmToolbox.TryParseTextCall`).

Dicas:

- **Conversa** (`Conversation`, `InConversation`) para quem fala sempre: cada turno paga só o que é novo.
- **Print menor**: `imageTokens` 70 ou 140 para prints frequentes (cérebros); 280+ só quando o detalhe importa.
- **Resposta curta**: `maxTokens` baixo para falas e decisões; `temperature: 0` para decisões estáveis.
- **Duas placas**: o modelo de texto na `gpu:1` e o de visão na `gpu:0` não disputam a mesma GPU — a placa de cada
  modelo é configurada **no motor-llm** (tela Modelos → dispositivo); o `device` do perfil só confere e avisa.
- **Teto de conversa** (`conversationTokens`, padrão 8192): mantém os cérebros com conversa rápidos; ao passar, a conversa é compactada num resumo (rastro: fonte `compactação`) em vez de esquecer os assuntos.
- **`preload`** no perfil principal: o 1º pedido não espera o modelo carregar.
- **Cérebros**: `EveryMs` de 3 s ou mais, `WakeOn` para o que é urgente e `MaxCallsPerMinute` como teto.
- **Memória**: o bloco `[Memória de <nome>]` custa até `contextTokens` a cada pedido (numa conversa, a cada turno).
  Para quem fala muito, `about` e um pedido com as palavras do assunto trazem as lembranças certas sem precisar de
  mais espaço. O resumo da memória roda em segundo plano, com prazo próprio (pelo menos 2 min).

## 12. Privacidade

- **Por padrão, só modelos locais.** O ModBridge fala só com o motor-llm desta máquina (pipe local ou TCP em
  `127.0.0.1`). Se você apontar `MOTORLLM_ENDERECO`/`ai.address` para outra máquina, os pedidos vão para lá — é
  escolha sua.
- **Online só com aceite explícito.** Um modelo `provedor:modelo` manda o pedido inteiro (mensagens, system, prints,
  contexto do jogo, ferramentas e o histórico da conversa) para o provedor — e só depois do aceite registrado **no
  motor**, que confere em todo pedido. Sem o aceite, nada sai; revogar corta na hora ([§4.2](#42-modelos-online-opcional)).
  O rastro marca cada chamada online com o provedor. As chaves ficam só no motor.
- **Prints** vão em memória para o motor; o ModBridge não guarda arquivo, a não ser com `WithScreen(saveFile: true)`
  (aí o print fica também como arquivo, como os prints do bridge — ver [MIDIA.md](MIDIA.md#8-privacidade)). Um print pega a janela inteira do jogo:
  chats e dados pessoais visíveis vão junto para o modelo (num modelo online, para o provedor).
- **Rastro** (painel IA → Chamadas): fica na memória do processo (as últimas 200 chamadas; a imagem só nas 20
  últimas). `"trace": false` no manifesto desliga.
- O contexto do jogo inclui nomes de jogadores e o chat recente (`RecentEvents`): tire a parte que não quiser
  (`WithContext(GameContext.Player | GameContext.World)`, `EventTypes`).
- A **memória dos personagens** fica em arquivos do projeto (`.state/memoria/` em JSON, ou `.state/memoria.db`), com o
  que o script e a IA anotaram sobre os jogadores. Apague pelo Studio (painel IA → Memória) ou apagando os arquivos.

## 13. Exemplos

Em `host/examples/ia/` (galeria do Studio → **IA local**). Todos têm a seção `ai` com os perfis `visao` e `rapido` e
rodam contra o `mock` **com e sem** o motor-llm.

| Exemplo | Nível | Mostra |
| --- | --- | --- |
| [01-OQueEstouVendo](../host/examples/ia/01-OQueEstouVendo/LEIAME.md) | simples (visão) | ação `descrever-tela`: print + prompt + system + contexto em uma linha; resposta no log e no chat |
| [02-NpcQueConversa](../host/examples/ia/02-NpcQueConversa/LEIAME.md) | simples (NPC) | `player.chat` perto de um NPC → o NPC responde (conversa por NPC, perfil `rapido` com reserva) e lembra de quem falou com ele (`ctx.Memory` + `WithMemory`) |
| [03-ReacaoAoPerigo](../host/examples/ia/03-ReacaoAoPerigo/LEIAME.md) | simples (reação) | `entity.damaged` no jogador → `DecideOrDefaultAsync<Reacao>` (Fugir/Lutar/Ignorar) e reage |
| [04-CompanheiroComCerebro](../host/examples/ia/04-CompanheiroComCerebro/LEIAME.md) | complexo (companheiro) | cérebro `Lia` com ferramentas de companheiro, print a cada ciclo, `WakeOn` chat/interação, conversa, `Fallback` e a memória da Lia (ferramentas `anotar`/`lembrar`/`opiniao`) |
| [05-ConselhoDeIAs](../host/examples/ia/05-ConselhoDeIAs/LEIAME.md) | complexo (jogador) | `Brain<Plano>` com `Vote("visao", "rapido")`, "só registrar" até a ação `assumir-controle` |

Memória com IA também nos exemplos de jogo: em `host/examples/minecraft` e `host/examples/vrchat`, o exemplo **06**
tem duas versões — "sem IA" (o script anota e a memória corta os episódios antigos) e "com IA" (bloco da memória,
ferramentas e resumo pelo motor). Na galeria, exemplo que usa IA (pasta `ia/` ou `"requiresAi": true` no manifesto)
só abre com a IA local ativa.

```powershell
dotnet run --project host/src/ModBridge.Host -- --project host/examples/ia/01-OQueEstouVendo
```

Os testes (`host/tests/ModBridge.IntegrationTests/Ai/ExamplesAiTests.cs`) compilam cada exemplo, conferem o manifesto
e rodam contra o mock sem motor (endereço inexistente) e com o `FakeMotor` (um motor de mentira dos testes).

## 14. Solução de problemas

| Sintoma | Causa provável | O que fazer |
| --- | --- | --- |
| "IA: motor-llm fechado" / `AiUnavailableException` | o `EvMachMotorLLM.exe` não está aberto, ou escuta em outro endereço | abrir o motor (bandeja do Studio → "Abrir motor-llm"); conferir `MOTORLLM_ENDERECO` e `ai.address` |
| Só respostas reserva nos exemplos | o mesmo acima (os exemplos degradam de propósito) | o painel IA → Chamadas mostra `unavailable` |
| `fallback` no rastro o tempo todo | o modelo do perfil não está no motor, ou não tem o que o pedido usa (visão, ferramentas, JSON) | carregar o modelo em **IA e modelos**; trocar o `model` do perfil |
| A IA "não vê" a tela | sessão sem `media.screen`, ou a janela do jogo não foi achada | o texto traz `[Tela] indisponível: <motivo>`; ver [MIDIA.md](MIDIA.md#12-solução-de-problemas) |
| `AiTimeoutException` | resposta longa, print grande ou modelo ainda carregando | `maxTokens`/`imageTokens` menores, `preload: true`, `timeoutMs` maior |
| `AiRateLimitedException` / ciclos `rateLimited` | passou do limite por minuto | aumentar `maxCallsPerMinute` (perfil) ou `MaxCallsPerMinute` (cérebro); `EveryMs` maior |
| Cérebro não age | em "só registrar" (`DryRun`), parado, sem `[Brain]` (`MB0006`), ou caindo no `Fallback` | painel IA → Cérebros (estado e última decisão) e → Chamadas (o erro) |
| Cérebro ignora as ferramentas | decisão tipada (`Brain<T>`, `MB0010`) | use `Brain` (texto) para ferramentas, ou aja em `ActAsync` |
| `Perfil de IA desconhecido` (`MB0008`) | o nome não está em `ai.profiles` | criar o perfil (diálogo **IA e modelos**) ou corrigir o nome |
| Sem memória na placa (`SemMemoria`) | os dois modelos na mesma placa pequena, ou outro programa usando a VRAM | mudar a placa do modelo no motor-llm (tela Modelos → dispositivo: `gpu:1` ou `cpu`); descarregar o que não usa |
| Conversa "esquece" tudo de repente | passou do contexto do modelo; a conversa recomeçou sozinha (aviso no log) | falas mais curtas; `ResetAsync` de vez em quando |
| O personagem não lembra de nada | o pedido não tem `WithMemory`, a memória é de outro mundo (`global: true` vale para todos) ou ainda está vazia | painel IA → Chamadas (procure o bloco `[Memória de …]` no contexto) e → Memória |
| A IA nunca anota | o pedido não tem as ferramentas da memória, ou o modelo não tem ferramentas | `GameToolset....WithMemory(memória)` + `WithGameTools`; o rastro mostra as ferramentas chamadas |

Referência completa (API, regras do envio, rastro, RPC do Studio, testes): [IA-CONTRACTS.md](IA-CONTRACTS.md).

## 15. Multi-jogo: as ferramentas e o prompt de cada jogo

As ferramentas de jogo (§6) já se adaptam sozinhas: `GameToolset.ForCompanion`/`ForPlayer` só trazem o que a sessão
declara — no protocolo 1.9 (Skyrim), `esperar`, `interagir`, `usar_habilidade` e `mudar_aparencia` para a companheira e
`ativar` para o jogador aparecem com as capacidades `companion.wait`/`interact`/`abilities`/`appearance` e
`player.autopilot`; as de blocos (`minerar`, `cavar`...) somem sem `world.blocks`. O que **muda por jogo** fica com o
projeto:

- **O prompt** (`SystemPrompt`): o que o personagem é, o que sabe fazer e as palavras do jogo (blocos × portas, baús,
  feitiços). No Parceiro com IA, `PartnerMind.SystemPrompt` escolhe entre o do Minecraft e o de
  `Compartilhado/Jogos/Skyrim/SkyrimMind.cs`.
- **As ferramentas próprias** (`Tools`): `.Except(...)` tira as que não fazem sentido no jogo; `.Add(...)` põe as do
  jogo (no Skyrim: `saquear_corpo`, `curar_jogador`, que viram `interact` no corpo e `use_ability heal` no jogador).
- **Os planos** (§8.3): o planejador só oferece à IA as habilidades e receitas do jogo atual (`Planos/<jogo>/`).
- **Não pensar quando o jogo segura o corpo** (regra de controle, CONTRACTS §22.4): em cena, diálogo ou queda
  (`companion.control_released`, ou `extra["control"] = "game"`) qualquer ferramenta da companheira daria
  `UNAVAILABLE`. Use `ShouldWake`/`ShouldThink` para não acordar nesse intervalo e espere o `control_restored`.
- **Combate antes de comentário:** fala por conta própria (missão nova, lugar novo) espera a luta acabar.
- **Memória do personagem:** no Skyrim o "mundo" da memória (`ctx.Memory(nome)`) é o personagem (o GUID do co-save):
  `location.changed`, `quest.updated` e `dialogue.line` são boas fontes de lembranças e de contexto para o pedido.

Exemplos com IA: `host/examples/skyrim/05-PlayerIA` (o jogador com `player.*` + `activate`) e
`06-MemoriaDaCompanheiraIA` (conversa com a memória do personagem); os nativos em `host/nativos/`.
