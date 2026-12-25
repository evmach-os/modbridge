# Áudio: a IA ouve você e o jogo

A companheira pode ouvir **a sua voz** no microfone e **as falas do som do jogo**. Vale para Skyrim, Minecraft e qualquer
outro jogo conectado. As duas fontes começam **desligadas**.

Ela também pode **falar em voz alta**: veja [A companheira fala](#a-companheira-fala).

## Ligar

1. Abra o motor-llm (é ele que transforma fala em texto).
2. No Studio, clique em **Áudio** na barra de cima.
3. Marque **A IA ouve o que eu falo**. Se faltar o modelo de fala, a tela mostra o tamanho e o botão **Baixar**.
4. Clique em **Testar: fale algo** e veja o medidor e a transcrição. No teste, nada vai para a IA.
5. Rode o parceiro com um jogo conectado e fale: "Nova, vem comigo".

A escolha fica salva. Nas próximas vezes a captação volta sozinha quando houver um jogo conectado e um projeto que use a
voz rodando; fora disso o dispositivo fica fechado. Desmarcar ou silenciar fecha o dispositivo na hora.

## Regular

| Ajuste | O que faz |
| --- | --- |
| Volume de captação | Aumenta ou diminui o som captado. Um limitador segura os picos; se o medidor disser "alto demais", baixe. |
| Disparo | A linha no medidor. Som abaixo dela é ignorado sem gastar nada. Deixe logo acima do ruído do ambiente. |
| Sensibilidade da fala | Quão fácil um som é aceito como fala. Alta pega voz fraca e palavras curtas; baixa exige fala clara. |
| Silêncio que encerra a fala | Quanto tempo sem voz termina o trecho. Menor responde antes; maior não corta quem fala devagar. |
| Nomes e palavras do jogo | Ajuda a transcrição a escrever certo "Whiterun", "poção", o nome dela. |
| Apertar para falar | Só capta com a tecla apertada, em vez de sozinho. Apertou, é com o seu parceiro: não precisa dizer o nome. Se você chamar o parceiro de outro jogador ("Kael, vem cá"), a frase vai para o chat e quem responde é ele. A tecla continua valendo para o jogo. |

O medidor diz o que está acontecendo: **silêncio**, **ruído ignorado** ou **fala**. A lista **Ouvido e descartado** mostra as
últimas 60 capturas, com o motivo de cada descarte. Ela existe só na memória.

O que o microfone entendeu aparece também no **Console** do Studio, na categoria `microfone`: `entendi: "me traz madeira"
(certeza 91%)`. Lá também sai o que foi ignorado e por quê, e quando o parceiro ouviu mas não respondeu porque você não disse o
nome dele.

## Como ela responde à sua voz

- Ordens curtas saem na hora, sem esperar a IA: "vem", "vem comigo", "fica aí", "para", "abre o baú", "me dá pão"; no Skyrim,
  "me cura", "troca para Kael". São as mesmas do chat (`Compartilhado/PartnerSpoken.cs` dos nativos).
- O resto é conversa (parceiro **com IA**). Por padrão ela responde quando você diz o nome, dá uma ordem que ela conhece ou
  continua uma conversa de até um minuto. A opção `voz` = `sempre` do projeto faz ela responder a tudo.
- O som do jogo entra só como contexto. **Nenhuma ordem sai dele.**

Nos seus scripts:

```csharp
[OnEvent("player.voice")]
public sealed class OuvirVoz : IEventHandler
{
    public Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        ctx.Log.Info($"você disse: {e.GetString("text")} (certeza {e.GetDouble("confidence"):0.00})");
        return Task.CompletedTask;
    }
}
```

## A companheira fala

O que ela diz no jogo também sai em voz alta, de onde ela está. O texto continua aparecendo igual: a voz vem depois dele e
nunca atrasa uma ação. Começa **desligada**.

1. No motor-llm, crie uma voz e escolha o modelo da função **voz** (é lá que se troca de voz).
2. No Studio, em **Áudio**, seção **A companheira fala**, clique em **Testar a voz**.
3. Marque **Ouvir a companheira em voz alta**.

| Ajuste | O que faz |
| --- | --- |
| Volume da voz | Vale na hora, até no meio de uma fala. |
| A voz vem de onde ela está | Ligado por padrão. À direita soa à direita; longe, mais baixo. Desligado, sai do centro. |
| Volume mínimo de longe | A voz que sai por este computador não fica mais baixa que isto. No Minecraft quem manda é o jogo. |
| Quem joga comigo também ouve | Ligado por padrão. No Minecraft, quem está perto dela e tem o mod ouve pelo jogo. |
| Saída de som | Vale quando a voz não sai pelo jogo. A padrão do Windows, ou uma escolhida. Se a escolhida for desconectada, ela não fala e a tela diz por quê. |
| Ela se cala quando eu começo a falar | Precisa do microfone ligado. |
| "Aham", tosse e risada não a interrompem | Ligado por padrão. Ela baixa a voz e só para se você continuar falando. |
| Descontar o que sai pela caixa de som | Na parte do microfone. Usa o cancelamento de eco do Windows 11, onde ele existir. |

O botão **Silenciar a companheira** fica na barra de status e no menu da bandeja enquanto a voz estiver ligada.

- **Uma fala por vez.** No máximo duas esperam; a que esperou mais de 6 segundos é descartada, porque a cena já passou. Um
  aviso urgente ("Estou ferido!") corta a fala atual.
- **Emoção contida.** Com IA, ela escolhe a emoção junto com o texto, e quase sempre não marca nenhuma. Sem IA, a situação
  decide: brigando, ferido, presente recebido, desligando. A intensidade padrão é 0,4; a forma forte (0,7) só sai quando a IA
  pede. Os textos com comandos ("Escreva !ajuda...") aparecem no jogo, mas não são lidos.
- **Fala de gente jogando junto.** Frases curtas e informais, sem "Ah!", sem chamar você de amigo ou pelo nome e com no máximo
  um "!". As frases prontas são escritas assim, a IA recebe a mesma instrução, e um filtro pequeno tira o enfeite que sobrar
  (`Compartilhado/PartnerSpeech.cs` dos nativos). Vale também para o texto no jogo.
- **Números e siglas** são lidos por extenso ("12 m" = "doze metros"), se a voz for de português. No jogo continuam em número.
- **Ela não ouve a si mesma.** O que o microfone ou o som do jogo captarem durante a fala dela, com o mesmo texto, é
  descartado e aparece no histórico como "era a própria companheira falando".
- **Prefira fones.** Com caixa de som, a voz dela entra no microfone: a primeira fala pode ser cortada por engano. Quando o
  Studio percebe isso, passa a cortar só depois de transcrever a sua voz, o que demora mais.
- **Voz online**: se o modelo escolhido no motor-llm for de um provedor, o texto de cada fala sai do computador. A tela avisa,
  e o motor só envia depois do seu aceite.

Nos seus scripts, com `ctx.Voice`:

```csharp
[OnEvent("companion.item_received")]
public sealed class AgradecerEmVozAlta : IEventHandler
{
    public async Task HandleAsync(ScriptContext ctx, GameEvent e)
    {
        const string line = "Valeu, era o que faltava!";
        await ctx.Session.Companions.SayAsync(e.TargetId, line, ct: ctx.CancellationToken); // o texto no jogo
        ctx.Voice.Speak(line, VoiceEmotion.Happy);                                           // a voz: volta na hora
    }
}
```

`Speak` devolve falso e não faz nada quando a voz está desligada, sem voz pronta ou fora do Studio. Um script não tem como
ligá-la. `urgent: true` corta a fala atual; `ctx.Voice.Stop()` cala.

### O que é dito e o que fica só no chat

Em voz alta sai a fala dele: a resposta, o que vai fazer e o resultado. O andamento automático ("procurando madeira até 16
blocos...") e os pensamentos no meio da tarefa ficam só no chat. O que está entre parênteses ou colchetes também não é lido.
Num script seu, quem decide é você: só vai para a voz o que passar por `ctx.Voice.Speak`.

### Escolher a voz

Sem dizer nada, vale a voz padrão do motor-llm (**Configurações › Modelos padrão › personagem que fala**). Para outra:

- **Nos nativos Parceiro e Parceiro com IA** (Minecraft e Skyrim): botão **Opções** do projeto, campo **Voz do parceiro**, junto de nome, cor
  e modelo. A lista traz a padrão, **Masculino**, **Feminino**, **Outros** e as vozes salvas no motor.
- **No código:** `ctx.Voice.Speak(line, voice: "Lucy")` ou `voice: "masculino"`, `"feminino"`, `"outros"`, `"feminino jovem"`.
- **Num projeto seu:** declare a opção no `modbridge.project.json`, `{ "key": "vozPersonagem", "label": "Voz", "type": "ai-voice" }`, e use
  `ctx.Voice.Speak(line, voice: ctx.Options.Get("vozPersonagem", ""))`.

O gênero e a idade são os que você marcou na voz, no motor-llm (**Voz › Mudar**). Se nenhuma servir, fala a padrão e a tela Áudio
diz por quê.

Para a voz vir de onde ela está (e o amigo ouvir), diga quem fala: `ctx.Voice.Speak(line, companionId: e.TargetId)`.

### De onde a voz sai

- **Minecraft**: pelo próprio jogo, na posição dela. Quem joga no mesmo mundo ou servidor também ouve, se tiver o **mod do
  ModBridge desta versão** (não precisa do Studio nem do motor-llm), enxergar a companheira e estar a até 24 blocos. O
  servidor também precisa do mod desta versão. Cada um ajusta ou silencia em **Opções → Música e sons → Voz/Fala**.
- **Skyrim**, com o plugin desta versão: pelo próprio jogo, de onde ela está. Parede abafa e lugar fechado faz eco.
- **Os outros jogos**, ou um mod anterior: pelo Studio, já posicionada para você. Só você ouve.
- Se ela estiver longe demais, o jogo estiver sem som ou algo falhar, a voz sai pelo Studio. Nunca pelos dois.
- **Dono de servidor**: para calar a voz de todos, `"companionVoice": false` em `config/modbridge-server.json`; para um jogador,
  `"deny": { "Fulano": ["companion.voice"] }`.

**Paredes e eco** no Minecraft se desligam com `"voiceEffects": false` em `config/modbridge-client.json`; no Skyrim, na seção `[voice]` do
`ModBridge.toml`.

**A boca mexe com a fala** quando a voz sai pelo jogo: na companheira do Minecraft e, no Skyrim, na Lucy, no Kael e em quem usa o rosto do
próprio jogo. Um avatar feito no Studio antes da 0.7.0 precisa ser enviado de novo.

## Privacidade

- Com **Quem joga comigo também ouve** ligado, a voz **gerada** da companheira passa pelo servidor do Minecraft até quem está
  perto. O seu microfone nunca é enviado: o canal só carrega a voz dela. Desligue a opção para só você ouvir.
- O que é ouvido fica neste computador. O áudio fica na memória até virar texto (ou ser descartado) e é apagado. Nada é gravado em
  disco nem enviado pela internet. O texto segue o caminho do chat: se o seu modelo de conversa for **online**, o que você
  disse vai para o provedor junto com a conversa, sob o aceite dos modelos online.
- Só a tela Áudio liga o microfone. Scripts, a IA, o MCP e outros programas não têm como pedir: o bridge exige uma chave que
  só o Studio tem. Se o arquivo de ajustes (`audio.json`) for editado por fora, volta tudo desligado.
- **Limite dessa proteção**: um projeto é um programa C# rodando com as suas permissões. Um script malicioso poderia abrir o
  microfone por conta própria, sem passar pelo ModBridge, como qualquer programa. Rode só projetos em que você confia.
- Com o microfone aberto, a barra de status do Studio e o ícone da bandeja mostram, e o Windows também. O mudo está nos dois.
- O som do jogo pode trazer a **voz de outras pessoas** (chat de voz, servidor). Avise-as ou deixe essa fonte desligada.

## O que não faz

- Não identifica quem fala, nem no microfone nem no jogo: outra pessoa na sala conta como você.
- Não reconhece efeitos sonoros (passos, tiros); eles são descartados.
- Música **cantada** pode passar por fala.
- Com caixa de som, a fala do jogo entra no microfone. Se as duas fontes estiverem ligadas, a mesma frase no mesmo momento é
  reconhecida como eco e descartada; com o som do jogo desligado, não. Use fones.
- O microfone é a voz do dono do projeto. Sem Studio aberto (CLI `modbridge run`), não há escuta.

## Como funciona

```text
microfone / jogo ─ WASAPI ─▶ mono 16 kHz ▶ volume + limitador ▶ disparo ▶ Silero VAD ▶ trecho em memória   (bridge)
                                                                                          │ só para o Studio
evento player.voice / hearing.speech ◀─ filtro de invenção ◀─ Whisper na CPU (motor-llm) ◀┘
```

- **Detector de fala**: [Silero VAD](https://github.com/snakers4/silero-vad) 6.3 (MIT, 1,2 MB, embutido no bridge), em Rust
  puro: ~0,3 ms por janela de 32 ms, e só roda quando o volume passa do disparo.
- **Fala para texto**: Whisper pelo [whisper.cpp](https://github.com/ggml-org/whisper.cpp) 1.9.6 (MIT), dentro do motor-llm,
  só na CPU. Escolha do modelo e alternativas: `docs/FALA.md` do motor-llm.

## Medições

22/12/2026, CPU com 28 threads e outros programas em uso. Falas humanas: 61 frases do FLEURS pt_br (Google, CC-BY 4.0).
Curtas e frases de jogo: vozes sintéticas do Windows. **Ruídos e música gerados por código**: servem para comparar, não
substituem o seu quarto nem a trilha de um jogo. Repetir: `medir_deteccao` em `bridge/crates/mb-media/src/listen/tests.rs`.

**Detecção** (sensibilidade média): falas que viraram trecho, e quanto da gravação entrou nele (as gravações já têm um
pouco de silêncio nas pontas, por isso nem a limpa chega a 100%).

| Conjunto | Microfone | Som do jogo |
| --- | --- | --- |
| Fala limpa, humana | 61/61 (89%) | 61/61 (89%) |
| Fala baixa (-48 dBFS) | 61/61 (88%) | 61/61 (88%) |
| Fala curta ("vem", "para") | 20/20 | 19/20 |
| Fala + teclado, ventilador ou tiros 5 dB mais baixos | 61/61 (85%) | 61/61 (84%) |
| Fala + música no mesmo volume | 61/61 (84%) | 61/61 (84%) |
| Fala + música 5 dB mais alta | 61/61 (82%) | 61/61 (80%) |
| Fala curta + música no mesmo volume | 20/20 | 18/20 |
| Só teclado, ventilador, música, tiros ou respiração | 0 falsos em 2 min de cada | 0 falsos em 2 min de cada |

Na sensibilidade baixa do som do jogo, metade das falas curtas se perde (10/20).

**Transcrição** em português, 8 threads:

| | `whisper-small` (padrão) | `whisper-base` |
| --- | --- | --- |
| Palavras erradas, fala humana (61 frases) | 6,6% | 13,3% |
| Frases de jogo certas, com vocabulário | 16/16 | 11/16 |
| Palavras curtas certas, com vocabulário | 18/20 | 14/20 |
| Tempo para um trecho de ~2 s | ~1,2 s | ~0,35 s |
| RAM em uso | ~0,9 GB | ~0,7 GB |
| Ruído puro descartado (12 trechos) | 12/12 | 12/12 |

Do fim da fala até o evento: 0,7 s de silêncio + a transcrição, ou seja, cerca de **2 s** com o `small` e **1 s** com o
`base`. Na primeira fala, some ~0,5 s para carregar o modelo.

## Não verificado

Captura com um microfone de verdade, som de um jogo de verdade, troca e desconexão do dispositivo físico, e o parceiro
respondendo à voz dentro do jogo. Os testes automáticos usam um WAV no lugar das duas fontes.
Roteiro para conferir:

1. **Teste**: Áudio → Testar: fale algo. Fale normal, baixo e "vem"; digite e assopre sem falar. A fala aparece entre aspas;
   o resto, como "Descartado: ruído". Se algo falhar, ajuste volume e disparo.
2. **Indicador**: com o teste aberto, a barra de status e a bandeja mostram o microfone; ao terminar, somem.
3. **Dispositivo**: em teste, desconecte e reconecte o microfone. A tela avisa e volta sozinha.
4. **Minecraft e depois Skyrim**, de fone: ligue o microfone, rode o parceiro com IA e diga "Nova, vem comigo", "fica aí",
   "para", "Nova, tudo bem?".
5. **Som do jogo**: ligue a fonte e fique perto de um NPC falando (Skyrim). A frase aparece em "Ouvido"; ela não obedece.
6. **Desligar**: desmarque. O indicador some e o ícone de microfone do Windows também.
