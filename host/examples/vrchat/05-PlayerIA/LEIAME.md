# VRChat 05 — Player IA (anfitrião social)

A versão **completa** do [Assistente de avatar](../05-AssistenteDeAvatar/LEIAME.md): uma IA local que **é o jogador**
no VRChat. Ninguém dá ordens a ele. Ele começa sozinho com um **objetivo** (*conhecer pessoas e manter boas
conversas*) e com **pesos** que você ajusta. Percebe quem está por perto, escolhe o que fazer, age por **planos**,
conversa no chatbox lembrando das pessoas e reflete sobre o que está fazendo. Só para pelo botão **Parar** do Studio.

```text
(sozinho)   vira para onde parece interessante, anda 3 passos olhando antes; parede → vira 120° e segue
(visão)     2 pessoas à frente, uma perto
(chatbox)   Oi! Tudo bem por aí?                           ← cumprimentar alguém: vira, acena, uma frase só
(Studio)    conversar {"de": "Ana", "mensagem": "oi! sou do Rio, e você?"}
(chatbox)   Oi, Ana! Que legal, o Rio! Eu ando por aqui conhecendo gente. Você vem sempre?
... 1 min de silêncio ...
(chatbox)   Ana, qual o seu mundo favorito no VRChat?      ← puxar_assunto (a memória diz que ela é do Rio)
... 35 s sem resposta → nível 4: "está me ignorando — dar espaço" → vira e se afasta, sem dizer nada
... 25 min ativo → "Vou descansar um pouquinho, já volto." → fica parado e quieto por 1 min e meio
... no dia seguinte, Ana volta: "Oi de novo, Ana! Bom te ver."
```

É um exemplo complexo, que usa todas as pastas, inclusive `Cerebros/` e `Planos/`. **Só abre na galeria com a IA
ativa** (`"requiresAi": true`): abra o motor-llm antes (Studio → **IA e modelos**). Ele ainda não é um nativo: é
um exemplo completo para copiar e mudar.

| Arquivo | Papel |
| --- | --- |
| `Principal/HostLoop.cs` | O relógio. A cada tick, envia o chatbox. A cada 1 s, percebe o avatar e os jogadores. A cada 2 s, o `Director` decide. De vez em quando, quando vale a pena, dá um olhar pela visão. |
| `Cerebros/Anfitriao.cs` | `[Brain("anfitriao", EveryMs = 0)]`. O **nível 3** responde a quem fala com ele, com a memória da pessoa, desempata e compõe planos (ferramentas `gesto`, `seguir_receita`, `compor_plano` e as de memória). O **nível 4** liga o `Reflection`, com `DescribeForReflection` e `OnReflectionSaidAsync`. |
| `Planos/*.json` | As receitas `cumprimentar`, `puxar_assunto`, `explorar`, `descansar` e `dar_espaco`. São editáveis no Studio (aba **Planos** → Receitas). |
| `Compartilhado/Skills.cs` | As habilidades (`ctx.Plans.RegisterSkill`): `andar`, `virar`, `pular`, `falar`, `gesto`, `esperar` e `descansar`. Também as condições das receitas (`RegisterCondition`). |
| `Compartilhado/Utility.cs` | O sistema de utilidade: urgência × peso de cada necessidade (social, exploração, descanso, respeito). |
| `Compartilhado/Director.cs` | Começa os planos e troca de plano com histerese. Leva os empates ao cérebro e acompanha como cada plano terminou. Monta o estado para o nível 4. |
| `Compartilhado/Social.cs` | Quem está por perto **nesta sessão**: fontes, cumprimentos, tentativas sem resposta, espaço e quem saiu. |
| `Compartilhado/People.cs` | A **memória das pessoas** (persistente, como no 06): encontros, conversas, afinidade, quem não respondeu e quem saiu. |
| `Compartilhado/Vision.cs` | Os olhos: print da janela + modelo de imagem (`WithScreen().DecideAsync<Sight>()`), com intervalo. |
| `Compartilhado/Body.cs` | O corpo pelo OSC: passos curtos, giro relativo, pulo, emotes e parâmetros do avatar. |
| `Compartilhado/Avatar.cs` | Os sentidos do avatar: AFK, sentado, velocidade (o "tato" de quem anda às cegas), parâmetros graváveis e os outros jogadores, se o jogo listar. |
| `Compartilhado/Chatbox.cs` | A fala: os limites do VRChat mais o cuidado contra spam. |
| `Compartilhado/Lines.cs` | As falas que ele cria (cumprimento, assunto, despedida) pela IA, e as frases prontas para quando não há IA. |
| `Compartilhado/Inbox.cs` | A porta da conversa (`Receive`), as mensagens e os empates que esperam o cérebro. |
| `Compartilhado/Settings.cs`, `Arg.cs` | O objetivo e os pesos (opções); a leitura tolerante dos argumentos das habilidades. |
| `Eventos/entity.parameters_changed/AvatarSense.cs` | AFK, `Seated` e `VelocityMagnitude` assim que mudam. |
| `Eventos/player.chat/HeardInChat.cs` | Nos jogos que mandam o chat para fora (não é o caso do VRChat), quem escreve fala com ele. |
| `Conexoes/SessionLink.cs` | Ao conectar, ele começa sozinho, sem anunciar nada. Ao cair ou parar, cancela o plano e grava a memória. |
| `Acoes/Sincronas/Talk.cs` | `[Action("conversar")]`: alguém fala com ele (`de`, `mensagem`). |
| `Acoes/Sincronas/PersonNearby.cs` | `[Action("pessoa-por-perto")]`: quem chegou (`nome`) ou saiu (`perto`: false). |
| `Acoes/Assincronas/LookNow.cs` | `[Action("olhar")]`: um olhar agora pela visão, com o resultado no log. |

## Objetivo e pesos

As opções ficam no painel **Opções** do Studio, sem código. Mudar uma opção com o projeto rodando recarrega o projeto
(hot reload), e ele segue com os valores novos.

| Opção | Padrão | O que faz |
| --- | --- | --- |
| `objetivoTexto` | "Conhecer pessoas e manter boas conversas" | Texto livre. Entra em todas as falas e decisões da IA. Se não for o padrão, a IA lê o texto ao começar e **ajusta os pesos** (de -3 a +3 cada; o log mostra). |
| `pesoSocial` | 7 | Vontade de cumprimentar quem chega e de puxar assunto quando a conversa para. Com 0, nunca puxa conversa, mas responde a quem fala com ele. |
| `pesoExploracao` | 4 | Vontade de andar pelo mundo procurando gente quando está sozinho. |
| `pesoDescanso` | 3 | Vontade de parar um pouco depois de muito tempo ativo. Maior = descansa mais cedo e por mais tempo (de 45 s a 3 min). |
| `pesoRespeito` | 8 | Quanto ele dá espaço. Com 7 ou mais, desiste depois de **1** tentativa sem resposta; de 3 a 6, depois de 2; abaixo de 3, depois de 3. Deixa a pessoa em paz por 2 a 10 min. |
| `usarVisao` | sim | Print + modelo de imagem. Desligada, ele anda **às cegas**. |
| `intervaloVisao` | 8 s | Menor tempo entre dois prints. Dentro do intervalo, ele reaproveita o último olhar. |

## Como ele decide (utilidade)

A cada 2 s, cada necessidade ganha uma **nota = urgência (0 a 1) × peso (0 a 10)**, e a maior vira um plano:

| Necessidade | Urgência | Receita |
| --- | --- | --- |
| social | Alguém por perto que ainda não conversou com ele: **0,9**. A conversa com quem já respondeu parou há mais de 1 min: **0,6**. Quem nunca respondeu: no máximo uma pergunta leve depois de 3 min (**0,25**). A afinidade da memória soma até ±0,1. | `cumprimentar` / `puxar_assunto` |
| exploração | Sozinho: **0,7**. Só há gente a quem ele dá espaço: **0,35**. Há gente: **0,15**. | `explorar` |
| descanso | Cresce com o tempo **ativo**: 0 até 5 min, 1 aos 25 min. No meio de uma conversa, vale × 0,4. | `descansar` |
| respeito | A pessoa não respondeu (**0,5**), se afastou (**0,9**) ou o nível 4 desistiu com ela ainda ali (**0,95**). | `dar_espaco` |

- **Histerese**: com um plano rodando, ele só troca se outra opção passar a atual por **2 pontos**, e depois de 8 s de
  plano. Uma conversa (e um plano que alguém pediu) só é interrompida pelo **respeito**.
- **Empate** (as duas melhores a menos de 0,6 uma da outra, ambas acima de 2): ele começa já a maior nota (provisória)
  e o **nível 3** escolhe pensando no objetivo. Se a IA escolher a outra, ele troca na hora (sem a histerese); se
  escolher a mesma, ou não escolher, segue. Ele nunca fica parado esperando a IA.
- Nada acima de 1: ele fica **parado, observando** (o log diz por quê).
- Quem acabou de falar com ele (20 s), ou com quem ele acabou de falar (25 s), não entra no social. A conversa está
  acontecendo, e quem responde é o cérebro.

## Percepção

O OSC do VRChat é quase cego: não diz a posição, nem o mundo, nem quem está na instância. Ele junta o que dá:

| Fonte | O que diz | Validade |
| --- | --- | --- |
| Jogo (`player.query`) | O próprio avatar: AFK, sentado, velocidade e parâmetros graváveis. **Outros jogadores, com distância, se o adaptador listar.** O VRChat só lista o local; outros jogos listam todos. | A cada 1 s. |
| Parâmetros do avatar (`entity.parameters_changed`) | `AFK`, `Seated` e `VelocityMagnitude` assim que mudam. A velocidade diz se um passo saiu do lugar. | Na hora. |
| **Visão** (print + IA) | "Tem gente na frente?" (quantas, se alguém está perto, de que lado), "parede/obstáculo à frente?", "onde parece interessante?", os nomes legíveis acima das cabeças e o lugar em poucas palavras. | ~30 s depois do último olhar. |
| Conversa (`conversar`, chat do jogo) | Quem falou com ele está por perto. | 3 min depois da última fala. |
| Studio (`pessoa-por-perto`) | Quem chegou ou saiu. | 15 min, ou até `perto`: false. |

**Quando ele olha** (sempre com o intervalo): antes de andar (a cada 2 passos), ao virar "para onde parece
interessante" ou "para a gente", procurando gente quando está sozinho e conferindo se a pessoa ainda está ali durante
uma conversa. Descansando, ele não olha. Quem a visão vê sem nome vira **"alguém"**. Um nome lido **duas vezes** em
2 min vira a pessoa com esse nome, e aí entra na memória.

## Habilidades e receitas (planos)

As ações dele são **planos**: passos de habilidades simples, com condições, prazo e alternativas. O Studio mostra
cada plano na aba **Planos** (passos, andamento, motivo de falha, revisões do nível 4, reflexões e lições).

| Habilidade | Argumentos | O que faz |
| --- | --- | --- |
| `andar` | `passos` (1 a 8), `checar`, `correr` | Passos curtos de 0,6 s pelo OSC. A cada 2 passos olha antes (parede → falha; gente bem na frente → para). Depois de cada passo, confere a velocidade: 2 passos sem sair do lugar → falha ("bateu em algo"). |
| `virar` | `graus` (+ direita) ou `para` (`interessante`, `gente`, `esquerda`, `direita`, `atras`) | Giro relativo (o único que o VRChat aceita). `interessante` e `gente` usam a visão. Sem visão: para `gente`, fica como está; para `interessante`, vira para um lado qualquer. |
| `pular` | `vezes` | Pula. |
| `falar` | `texto` ou `gerar` (`cumprimento`, `assunto`, `despedida`), `pessoa`, `assunto` | Chatbox. `gerar` cria a frase pela IA com a memória da pessoa. Falha se o anti-spam segurou a fala. |
| `gesto` | `nome` (`acenar`, `aplaudir`, `apontar`, `comemorar`, `dançar`) ou `numero`; ou `parametro` + `valor`; `segundos` | Emote (`VRCEmote`) ou um parâmetro gravável do avatar por alguns segundos, e volta. |
| `esperar` | `segundos`, `ate` (`resposta`, `gente`), `pessoa` | Com `ate: resposta`, falha se a pessoa não responder ("sem resposta: está ignorando?") ou se sair. É o gatilho do nível 4. |
| `descansar` | `segundos` | O AFK dele: parado e quieto. Acorda se alguém falar com ele. O AFK de verdade do VRChat não dá para ligar pelo OSC. |

| Receita (`Planos/`) | Passos |
| --- | --- |
| `cumprimentar` | Virar para a pessoa (pula se ela já está na frente) → acenar → dizer oi **uma vez** → esperar a resposta (30 s). |
| `puxar_assunto` | Virar para a pessoa → uma pergunta leve criada pela IA → esperar a resposta (35 s). Se a pessoa falou no último minuto, pula tudo: a conversa está viva. |
| `explorar` | Virar para onde parece interessante → andar 3 passos (alternativa: virar 120°) → procurar gente → mais 3 passos (alternativa: -120°) → observar 5 s. Os passos de andar pulam se já há gente por perto. |
| `descansar` | Avisar, só se houver gente (alternativa: seguir sem avisar) → descansar. |
| `dar_espaco` | Virar 150° → afastar-se 2 passos (alternativa: ficar) → esperar 20 s, sem dizer nada. |

Condições (`pular_se`, `pronto_quando`; `!` na frente nega): `gente_perto`, `sozinho`, `pessoa_na_frente`,
`parede_na_frente`, `falei_ha_pouco[:segundos]`, `perto:<pessoa>`, `respondeu:<pessoa>`, `cansado` e `visao`. Edite
as receitas no Studio. Uma receita JSON inválida aparece na aba Planos com o motivo, e ele avisa no log e segue com
as outras.

## Os níveis

| Nível | Quem | Quando | Faz |
| --- | --- | --- | --- |
| utilidade | `Utility` + `Director` (sem IA) | A cada 2 s | Escolhe o que fazer e começa a receita. Troca de plano com histerese. |
| **3 Deliberar** | cérebro `anfitriao` (IA) | Alguém falou com ele, ou a utilidade empatou | **Conversa**: responde pelo nome, guarda o que a pessoa contou (`guardar_fato "pessoa.Ana.cidade" = "Rio"`, `anotar`) e, se ela pediu algo no jogo ("dança!", "vem ver ali"), faz com `gesto`, `seguir_receita` ou **`compor_plano`** (um plano novo com as habilidades). No empate, escolhe a receita. |
| **4 Refletir** | o mesmo cérebro (`Reflection`) | 5 s depois de um plano pedido por alguém; quando um passo para ou falha; a cada 45 s num plano longo | Confere o plano e decide: seguir, reforçar, ajustar, replanejar, desistir ou perguntar. Ele vê o estado social (`DescribeForReflection`) com as regras do anfitrião: **"a pessoa saiu"** → desistir, sem falar; **"está me ignorando"** → desistir e **dar espaço**; parede → ajustar. Grava **lições** na memória, e elas voltam no prompt do nível 3. |

Detalhes do nível 4 neste exemplo:

- Quando o nível 4 **desiste** com a pessoa ainda ali, o `Director` dá espaço a ela.
- A **fala** do nível 4 vai para o log. Ela só sai no chatbox para avisar **quem pediu algo** que o caminho mudou.
  O silêncio também é educado.
- Uma **pergunta** do nível 4 é respondida **"não"** na hora, por ele mesmo: ninguém dá ordens ao anfitrião, e o
  objetivo do plano não muda.
- O nível 4 **não para o plano**: enquanto a IA pensa, o passo continua — o que falhou (ex.: "esperar a resposta") é
  tentado de novo na hora — e a decisão, quando chega, só troca o que ele está fazendo se mudar algo. Uma decisão que
  chega depois de o plano andar é descartada (`ReflectionOptions.ThinkWhileActing`, o padrão).

## A memória das pessoas

Como no [06 com IA](../06-MemoriaDoAvatarIA/LEIAME.md), mas sobre **as pessoas** que ele conhece, e não sobre o
dono. É uma memória **global**, `ctx.Memory("Anfitriao", global: true)`, gravada em
`.state/memoria/_global/Anfitriao.json`. Para ver e apagar, use o Studio → **IA → Memória**.

- **Relações**: uma por pessoa, pelo nome. Guardam os encontros (um por sessão) e a **afinidade**, que sobe um pouco
  a cada conversa que deu certo. Não responder **não** baixa a afinidade: as pessoas ficam ocupadas.
- **Lembranças**: `conversa` (o que a pessoa disse e o que ele respondeu), `encontro`, `respeito` (deu espaço) e
  `saida` (saiu no meio da conversa).
- **Fatos**: quem escreve é a IA, com `guardar_fato`, por exemplo `pessoa.Ana.musica` = "lo-fi".
- **Lições** do nível 4: tipo `licao`, na mesma memória (`ReflectionOptions.Character = "Anfitriao"`).

O cérebro vê a memória de quem falou (`Describe(sobre: nome, consulta: a mensagem)`). As falas que ele cria
(`falar` com `gerar`) também usam a memória (`.WithMemory(memoria, nome)`). Assim, "Oi de novo, Ana!" vem dela.

## Ações

| Ação | Argumentos | Exemplo |
| --- | --- | --- |
| `conversar` | `de`, `mensagem` | `{"de": "Ana", "mensagem": "oi! de onde você é?"}` |
| `pessoa-por-perto` | `nome`, `perto` (padrão `true`) | `{"nome": "Ana"}` (chegou); `{"nome": "Ana", "perto": false}` (saiu) |
| `olhar` | nenhum | Um olhar agora, com o resultado no log e o print no painel **IA → Chamadas**. |

Nenhuma ação dá ordens a ele. `conversar` é a fala de uma pessoa, e ele responde como responderia a qualquer um.
`pessoa-por-perto` é percepção. Não há ação de parar: **o botão Parar do Studio para tudo**. Cancelar o plano na aba
Planos só cancela o plano atual, e ele escolhe outro logo depois.

## Limites (leia antes de rodar)

- **Andar é às cegas.** O OSC não tem posição nem "ande até ali". Ele anda em passos curtos e sente o caminho por
  dois sentidos: a **visão** (um print antes de andar: parede? gente na frente?) e a **velocidade** do avatar (se
  apertou para a frente e não saiu do lugar, bateu em algo). Sem a visão, sobra só a velocidade: ele bate na parede,
  percebe e vira. Também pode cair de um degrau ou de uma borda. O giro é por tempo, então o ângulo real varia com o
  FPS. Ele não volta a um lugar e não sabe onde está.
- **A visão é um palpite.** O modelo pequeno erra: conta o próprio reflexo em espelhos, confunde avatares com
  decoração, lê nomes errados. Por isso, só um nome lido **duas vezes** vira uma pessoa. Cada olhar leva alguns
  segundos e ocupa a placa de vídeo, então ele só olha quando é útil e no máximo a cada `intervaloVisao`.
- **Ele não lê o chat do VRChat.** O OSC só deixa **escrever** no chatbox. O que as pessoas dizem chega pela ação
  `conversar` (alguém no PC repassa) e quem está por perto, pela visão ou por `pessoa-por-perto`.
- **Cuidado social: sem insistir e sem spam.**
  - Fala **uma vez** e espera.
  - Sem resposta, dá espaço: com o respeito padrão, depois da **primeira** tentativa. Não volta a cumprimentar nem a
    puxar assunto com a pessoa por alguns minutos.
  - O chatbox tem no máximo **5 mensagens por minuto**, com tempo de leitura entre elas, uma mensagem por fala
    (até 144 caracteres) e nenhuma frase repetida em 3 min.
  - Nada por iniciativa própria se ele falou nos últimos 20 s.
  - O nível 4 e o "dar espaço" ficam **em silêncio**.
  - Não anuncia nada ao entrar.
- **Use em lugares tranquilos.** Automação em instâncias públicas (andar sozinho, chatbox automático) pode incomodar
  e ferir as diretrizes da comunidade. Teste na sua **Home** ou numa instância **privada**, com amigos que sabem que é
  um bot, e fique de olho no Studio. Veja
  [Termos de uso e boa convivência](../../../../docs/jogos/vrchat/README.md#termos-de-uso-e-boa-convivência).
- **Outros apps OSC.** Dois apps mexendo no chatbox ou no movimento brigam. Deixe só o ModBridge cuidando disso.
  Com o Menu de Ação aberto, o VRChat ignora o movimento.
- **O AFK** de verdade é decidido pelo VRChat. O `descansar` dele é só ficar parado e quieto. Quando o VRChat marca
  AFK, isso conta como descanso, e ele não sai explorando.

## Capacidades

Só a IA local (motor-llm) é obrigatória: é ela que abre o exemplo na galeria. As capacidades do jogo são opcionais.
O que faltar, ele avisa ao começar e segue sem:

- `player.movement`: andar;
- `player.look`: virar;
- `player.jump`: pular;
- `player.chat`: as falas (sem ela, ficam só no log);
- `entity.parameters`: emotes, parâmetros do avatar e AFK/velocidade pelo evento;
- `player.query`: o avatar e a lista de jogadores, a cada 1 s;
- `media.screen`, do bridge: a visão.

Perfis de IA (seção `ai` do manifesto):

- **`anfitriao`** (padrão) = `gemma-4-E4B-it` na `gpu:0`, carregado ao iniciar, até 160 tokens, print de 140 tokens.
  Serve para a conversa, as falas, os planos, a visão e o nível 4. Se ele não responder, o reserva é `leve`.
- **`leve`** = `gemma-4-E2B-it`, mais rápido.

A visão vai com prioridade baixa no motor, para a conversa passar na frente.

## Sem o motor-llm

O exemplo não abre na galeria sem a IA. Se o motor fechar com o projeto rodando, ele **continua**:

- a utilidade e as receitas seguem sem IA;
- as falas viram frases prontas em rodízio ("Oi de novo, Ana!" para quem ele já conhece);
- os empates ficam com a maior nota;
- a visão para, e ele anda às cegas;
- o nível 4 não reflete, e os planos seguem sozinhos;
- a memória continua gravando.

## Como rodar no VRChat

1. Abra o **EvMachMotorLLM.exe** e confira em **IA e modelos** que a IA está ativa (com o `gemma-4-E4B-it`, ou o
   `gemma-4-E2B-it` como reserva).
2. **Ative o OSC** no VRChat: Menu de Ação (tecla **R** no desktop) → **Opções** → **OSC** → **Ativado**. Veja o
   [guia do VRChat](../../../../docs/jogos/vrchat/README.md).
3. Deixe o bridge **com captura de tela** (sem `--no-media`) para a visão. Ele captura a janela do VRChat.
4. Vá para a sua Home ou para uma instância privada. Rode o projeto no Studio (sessão `vrchat-1`) ou com
   `dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/05-PlayerIA`. Feche os menus do
   VRChat: ele começa sozinho em 3 s.
5. Acompanhe no Studio:
   - **Planos**: o plano atual, os passos e as reflexões;
   - **IA → Chamadas**: os prints, as falas, as escolhas e as ferramentas;
   - **IA → Memória**: as pessoas;
   - **IA → Cérebros**: o `anfitriao`.
6. Converse por ele: **Executar ação** → `conversar`, `{"de": "Ana", "mensagem": "oi! sou do Rio, e você?"}`. Fique
   1 min sem responder para ver o `puxar_assunto`. Não responda à pergunta para ver o nível 4 desistir e o
   `dar_espaco`.
7. Mude os pesos em **Opções** (ex.: `pesoSocial` 2 e `pesoExploracao` 9) e veja a escolha mudar, ou escreva outro
   `objetivoTexto` e veja no log como a IA o leu.

**Mock:** roda igual, sem a visão (o bridge de teste sobe com `--no-media`). O mock não tem outras pessoas, então use
`pessoa-por-perto` e `conversar` para simular. Sozinho, ele explora às cegas. Nos jogos com chat (o mock), quem
escreve no chat também fala com ele (`Eventos/player.chat`).

Compatível com outros jogos: sim, em boa parte. Ele usa só a API genérica, os planos, a memória e a visão. Num jogo
que lista os jogadores com posição, "se afastou" e "saiu" vêm do próprio jogo. Num jogo com chat de verdade, a
conversa chega pelo evento `player.chat`, sem o Studio. `AFK`, `Seated`, `VelocityMagnitude` e `VRCEmote` são nomes
do VRChat: em outro jogo, troque as constantes de `Avatar.cs`. Os passos por tempo e o giro relativo funcionam em
qualquer jogo com `player.movement` e `player.look`. Num jogo com posição e caminho (Minecraft), prefira o piloto
automático (`minecraft/05-PlayerIA`).
