# Opções sem código

Declara opções que o usuário ajusta no Studio (painel **Opções**, um formulário) sem mexer no código, e lê os valores
nos scripts com `ctx.Options`. Exemplos: o nome do parceiro, um raio de busca, ligar/desligar um recurso.

## Quando usar

- Um valor que o usuário pode querer mudar sem programar (nome, distância, volume, humor, liga/desliga).
- Para mudar o comportamento de um projeto **vinculado a um nativo** sem "torná-lo seu": as opções do nativo valem no
  projeto e os valores ficam no manifesto do projeto.
- Não use para estado que o mod muda sozinho (isso é `ctx.State` ou memória, ver [memoria.md](memoria.md)).

## Passos

1. No `modbridge.project.json`, declare a lista `"options"`: cada item com `key` (obrigatória; itens sem ela, ou
   repetidos, são ignorados), `label` (sem ela, vale a `key`), `type`, `default`, `help` (texto do formulário) e, nos
   números, `min`/`max`. Num projeto vinculado a um nativo, as opções vêm do manifesto do nativo: não declare de novo.
2. Tipos: `string`, `int`, `double`, `bool`, `choice` (`choices`: textos ou objetos `{ "value": ..., "label": ... }`) e
   `ai-model` (um modelo de IA do motor-llm: `""` = o modelo padrão do ModBridge, escolhido em "IA e modelos"; qualquer
   outro texto = o nome de um modelo; sem `default`, o padrão é `""`; no Studio, a lista dos modelos do motor) e `ai-voice` (uma voz do motor-llm: `""` = a padrão; o nome de uma; ou `masculino`,
   `feminino`, `outros`).
   Tipo desconhecido vira `string`; `default` inválido = sem padrão.
3. Os valores escolhidos ficam em `"optionValues"` do manifesto do **projeto** (o painel grava aí; você também pode
   editar à mão). O Studio normaliza pelo tipo (`"3"` vira 3 num `int`, `"1,5"` vira 1.5 num `double`, `"sim"` vira
   `true`); `null` volta ao padrão.
4. Leia nos scripts (chaves sem diferença de maiúsculas):
   - `ctx.Options.Get("raio", 16)`: com reserva, **nunca lança** (sem valor ou não converte = a reserva). Prefira este.
   - `ctx.Options.Get<string>("nome")`: o valor salvo, senão o `default`; lança `KeyNotFoundException` sem nenhum dos
     dois e `InvalidCastException` se não converte.
   - `TryGet<T>(chave, out valor)`, `Has(chave)` (a opção existe?), `IsSet(chave)` (o projeto tem um valor salvo?),
     `Keys`, `Definitions`.
5. Mudou uma opção com o projeto rodando: o manifesto é gravado e o projeto **recarrega** (hot reload), então o
   `OnStart` (ou o `Configure` de um reflexo) da versão nova já lê o valor novo; o `ctx.State` continua.
6. Junte as leituras numa classe em `Compartilhado/` quando várias partes usam a mesma opção (um lugar só para a chave
   e o padrão).

## Arquivo-modelo

Trecho do `modbridge.project.json`:

```json
"options": [
  { "key": "nome", "label": "Nome do parceiro", "type": "string", "default": "Bia", "help": "Como ele se apresenta." },
  { "key": "raio", "label": "Raio de busca (blocos)", "type": "int", "default": 16, "min": 4, "max": 64 },
  { "key": "volume", "label": "Volume", "type": "double", "default": 0.8, "min": 0, "max": 1 },
  { "key": "falante", "label": "Fala no chat", "type": "bool", "default": true },
  { "key": "humor", "label": "Humor", "type": "choice", "default": "alegre",
    "choices": ["alegre", "sério", { "value": "bravo", "label": "Bravo" }] }
],
"optionValues": { "nome": "Lia", "raio": 24 }
```

`Principal/Saudacao.cs`

```csharp
// Saudacao — lê as opções sem código (painel "Opções" do Studio) e cumprimenta ao começar.
// Get(chave, reserva) nunca lança: sem a opção, ou com um valor que não converte, vale a reserva daqui.
// Mudou uma opção com o projeto rodando: o projeto recarrega e este OnStart roda de novo com os valores novos.

public sealed class Saudacao : ModScript
{
    public override async Task OnStart(ScriptContext ctx)
    {
        var nome = ctx.Options.Get("nome", "Bia");
        var raio = ctx.Options.Get("raio", 16);
        var humor = ctx.Options.Get("humor", "alegre");
        var falante = ctx.Options.Get("falante", true);
        var salvo = ctx.Options.IsSet("nome") ? "escolhido no painel" : "padrão";
        ctx.Log.Info($"opções: nome {nome} ({salvo}), raio {raio}, humor {humor}, falante {falante}.");

        if (!falante || !ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
        {
            return;
        }

        var fala = humor == "bravo" ? $"{nome} chegou. Sem gracinha." : $"{nome} chegou! Vamos nessa?";
        try
        {
            await ctx.Session.Player.ChatAsync($"[mod] {fala}", ct: ctx.CancellationToken);
        }
        catch (ModBridgeException ex)
        {
            ctx.Log.Warn($"não deu para falar no chat: {ex.Message}");
        }
    }
}
```

## Armadilhas

- A mesma chave com tipos diferentes no código e no manifesto: `Get("raio", 16)` lê como `int`; se a opção for um
  `double` com valor 4.5, pode não converter e você recebe a reserva sem perceber. Leia no tipo declarado.
- `Get<T>(chave)` sem reserva derruba o componente se a opção não tiver valor nem padrão: use a versão com reserva.
- Um `"optionValues"` inválido para o tipo não é gravado pelo Studio; editado à mão, confira com `verificar_projeto`.
- Projeto vinculado a nativo: mude só `"optionValues"`; as declarações (`"options"`) são do nativo e mudam com o app.
- Gravar o manifesto com o projeto rodando recarrega tudo (como salvar um `.cs`): não faça isso em laço.
- O valor do `choice` é o `value` (ex.: `"bravo"`), não o `label`.
- Para o usuário escolher a voz do personagem, use `ai-voice` e passe o valor em
  `ctx.Voice.Speak(texto, voice: ctx.Options.Get("vozPersonagem", ""))`.
- Para o usuário escolher o modelo de IA, use `ai-model` (não um `choice` com nomes fixos) e transforme o valor num
  perfil: `var perfil = ctx.Ai().ProfileForModel(ctx.Options.Get("modelo", ""));` → `ctx.Ai(perfil)`. `""` segue o
  modelo padrão do ModBridge; outro nome usa o perfil com esse modelo (ou um criado na hora, `modelo:<nome>`, com os
  limites do perfil padrão).

## Como conferir

1. `verificar_projeto`: sem erros. Um manifesto com JSON inválido impede o projeto de carregar: confira vírgulas e
   aspas no trecho que você mexeu.
2. `rodar_projeto` com `mock = true`: o log mostra `opções: nome Lia (escolhido no painel), raio 24, ...`.
3. Troque um valor em `"optionValues"` (ou peça ao usuário para mudar no painel **Opções**) com o projeto rodando no
   Studio: `ler_logs` mostra a recarga e a linha `opções: ...` com o valor novo.
4. No jogo, com `player.chat`, a saudação `[mod] ...` aparece no chat. Mais em [testar-projeto.md](testar-projeto.md).
