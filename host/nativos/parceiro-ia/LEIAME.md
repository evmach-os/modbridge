# Parceiro com IA

Um "player 2" para o Minecraft que **conversa**, **entende pedidos** em português, **faz as tarefas sozinho** e
**lembra de tudo** entre sessões e mundos. Ele usa a IA local (motor-llm, Gemma 4 E4B): abra o MotorLLM antes.

## O que ele faz

- **Segue você** a uns 4–7 blocos, sem ficar colado; defende você dos monstros quando tem arma.
- **Faz o pedido do começo ao fim.** "Procura ferro" → ele faz a picareta que faltar (madeira, mesa, gravetos, pedra),
  procura onde tem (ravina, caverna, paredão — ou cava uma escada), minera, pega o que achar no caminho e **volta com
  tudo**. Ele conta o andamento no chat, sem encher, e lembra **onde achou** cada coisa.
- **Quando você não pede nada** por uns minutos, escolhe uma tarefa útil perto de você — recolher itens do chão, juntar
  madeira, fazer tochas, vigiar à noite — e **avisa antes**. Qualquer ordem sua cancela na hora.
- **Nunca vai longe:** no máximo 64 blocos de você (se você se afasta, ele pausa e volta), volta com vida baixa ou
  mochila cheia e evita lava e quedas grandes.
- **Tem nome próprio** (ex.: *Nova*) e **memória**: o seu nome, os lugares marcados, os presentes, as brigas, o que
  minerou e onde. Num mundo com mais gente, o nome em cima dele mostra o dono: *Nova (Pedro)*.
- **Tem uma cor** — azul, vermelho, verde, amarelo, roxo, laranja, rosa ou grafite (só o corpo; a viseira e a antena
  não mudam). Cada parceiro ganha a sua sozinho, diferente da dos outros; a que você pedir ("fica vermelho") fica
  lembrada em todos os mundos, como o nome (veja [Cor](#cor)).
- **Reflexos de combate** que aprendem (veja [Aprendizado](#aprendizado)).
- **Minérios curam:** dê carvão, cobre, ferro, ouro, diamante... (agachado + clique com o item na mão, ou jogue perto).
- **Não morre: desliga.** Com a vida em 0 ele senta, apaga e fica protegido, com a mochila. Avisa uma vez, religa
  sozinho em ~3 min ou na hora com minérios, e **volta ao que fazia**.

A antena na cabeça mostra a IA: **acesa** = conectada, **piscando** = pensando, **apagada** = sem IA.

## No Cyberpunk 2077

Uma pessoa da cidade que segue você, espera, vai a lugares marcados, conversa por voz e luta com quem já está lutando com você. Some nas cenas da
história e volta depois. As opções `cyberpunk*` ficam na tela **Personagem**. O resto deste guia é do Minecraft.

## Como falar com ele

Escreva no chat (sozinho no mundo, tudo o que você diz é com ele; com mais gente, veja
[Com mais gente no mundo](#com-mais-gente-no-mundo-lan-servidor)):

| Você diz | Ele faz |
| --- | --- |
| "procura ferro", "pega 6 madeiras", "junta seis troncos", "me arruma 5 de carvão" | **obter**: a tarefa completa |
| "acha uma caverna", "procura uma ravina" | **procurar**: acha o lugar e vai até lá |
| "faz uma picareta", "faz 8 tochas", "monta uma mesa" | **fabricar** com o que ele carrega |
| "põe uma tocha aqui" | **colocar** um bloco |
| "cava uma escada" | desce em degraus |
| "minera esse ferro aí" | junta o que está à vista (senão cava procurando) |
| "para", "cancela", "esquece isso" | larga a tarefa |
| "faz um abrigo pra noite", "me prepara pra minerar" | **fazer um plano** passo a passo (veja [Planos](#planos-e-reflexão)) |
| "cancela o plano" | larga o plano |
| "vem aqui", "vem cá", "vem até mim" | vem até você pelo caminho do ModBridge (cava e faz ponte se precisar) e segue |
| "vem comigo", "fica aí", "vai pra casa", "marca aqui como mina" | segue, espera, vai a um lugar marcado |
| "me dá os itens", "me dá 1 pão", "usa a espada", "o que você tem?" | entrega, equipa, conta |
| "agora você se chama Aurora" | troca o nome (só o dono) |
| "muda tua cor pra vermelho", "fica verde", "pinta de roxo", "volta pra cor normal" | troca a cor e lembra dela (só o dono) |

Também valem os comandos com **!** (sem IA): `!ajuda` lista todos — `!obter ferro 3`, `!procurar caverna`,
`!fabricar tocha 8`, `!colocar tocha`, `!escada 20`, `!parar`, `!seguir`, `!ficar`, `!coletar`, `!me-da`, `!nome`,
`!cor vermelho`, `!plano obter_ferro 3` (`!plano` sozinho lista as receitas)...
Clique nele para trocar o modo; agachado + clique com a mão vazia, você abre a mochila dele
(36 espaços + o que ele usa) e pega ou põe itens.

### Com mais gente no mundo (LAN, servidor)

Cada jogador pode ter o seu parceiro — em LAN, cada um no próprio PC, com o próprio motor-llm. Para eles não se
atrapalharem:

- **Você (o dono)** fala com o seu **sem precisar do nome** quando dá uma **ordem** que ele entende ("procura ferro",
  "vem cá", "fica aí", "faz 8 tochas" — a tabela acima) ou quando **continua a conversa** (vocês se falaram há menos de
  um minuto). Fora disso, o que você escreve é com os outros jogadores e ele não se mete: chame **"Nova, ..."** ou
  **"parceiro, ..."**.
- **"Parceiro"** só vale na boca do **dono**: cada jogador chama o seu de "parceiro". Os outros jogadores falam com o
  seu pelo **nome próprio** ("Nova, quantos dias a gente tá aqui?").
- **Comandos com !** que os outros podem usar (`!lembra`, `!lugares`, `!inventario`, `!nome` e `!cor` sem argumento):
  sem o nome, quem responde é o parceiro de quem digitou; para falar com o de outro jogador, ponha o nome na frente
  (`Nova, !lugares`). Os seus comandos valem sempre para o seu.
- **Nomes sem repetir:** o nome fica lembrado em todos os mundos, então dois PCs podem chegar com dois "Nova". Quando
  ele vê outro parceiro (de outro dono) com o mesmo nome, **um dos dois** troca por um nome livre da lista — sempre o
  mesmo lado, pelo ID do dono, para os dois não trocarem juntos — avisa no chat ("Já tem outro Nova por aqui: agora eu
  sou Kai!") e lembra da troca. Com o nome fixado na opção `nome`, ele não troca: avisa (no log e uma vez no chat).
- A **resposta vem antes da reflexão**: o motor-llm de cada PC atende a conversa e o nível 4. Quando você fala com ele,
  a reflexão em andamento larga o motor (e é refeita depois), para ele responder primeiro.

**Recursos:** o nome vale no singular ou no plural (madeira/madeiras, tronco/troncos, pedra/pedras, ferro/ferros,
carvão/carvões...) e a quantidade em número ou por extenso ("seis", "vinte e cinco", "meia dúzia"). Pedir um recurso
comum (madeira, pedra, carvão, ferro, cobre...) com "pega", "junta", "coleta" ou "busca" é sempre **obter**: ele junta
primeiro o que está à vista, vai a uma caverna, ravina ou paredão com o recurso e, se não houver, **cava procurando** —
túnel 3x3 para a frente, ou escada para baixo se na frente só tem terra — e volta até você. "Pedra" é pedra e pedregulho
(nunca diorito, andesito ou granito). **Minerar** fica para "minera isso aqui" e para o que o obter não busca (terra,
areia, cascalho). Desde o protocolo 1.8, o mod do jogo só lê e mexe em blocos: **toda decisão é do ModBridge** (a
biblioteca `ModBridge.Voxels`). O "seguir" usa a navegação comum do jogo; travou ou ficou longe demais, ele vem pelo
caminho do ModBridge.

## Ordens sem comando, e o que ele diz

- **Ordens comuns saem na hora**, faladas ou escritas, sem `!` e sem esperar a IA: "vem comigo", "fica aí", "volta aqui", "para", "abre o
  baú", "fecha a porta", "pega isso", "usa a espada" e, no Skyrim, "me cura", "destranca o cofre", "troca para Kael". A frase
  inteira tem de ser a ordem: "não vem", "ele vem comigo", "vem comigo?" e "ela disse \"abre a porta\"" não são.
- **"O barril aqui perto"** quem acha é o ModBridge, na lista de objetos do jogo (nome, tipo e distância, até 32 m). Se não
  houver, a resposta diz o que há: "Não achei nenhum barril por aqui. Por perto tem baú (4 m) e porta (5 m)." Já aberto, ele
  não mexe (usar de novo fecharia).
- **O que ele diz que fez, ele fez.** A fala sai depois do fim, com o que o jogo respondeu ("Não consegui abrir o cofre: está
  trancado."). Se demora mais de 2,5 s, antes diz só "Vou tentar...".
- **Menu aberto não gasta o prazo.** O jogo não avisa que está pausado, mas o relógio do mundo para (`game_time_ms`): esse
  tempo não conta (até 10 min no total). Os trabalhos de cavar e buscar do Minecraft usam o prazo próprio deles.

**A trava da fala** (`Compartilhado/PartnerTruth.cs`): a IA só escolhe a ação; quem conta o resultado é o ModBridge. Se ela não
chamou nada e mesmo assim diz "Abri o barril" ou "Vou voar!", a frase não sai: ele responde que não fez. Numa pergunta ("você
abriu o barril?"), só passa o feito que está na memória.

## Planos e reflexão

Uma tarefa com várias etapas vira um **plano**: uma lista de passos simples (obter, minerar, fabricar, colocar,
procurar, cavar escada, ir até, seguir, entregar, equipar, esperar, falar) que o ModBridge segue em ordem. Ele **pula o
que você já tem** (com uma picareta de pedra na mochila, "procura ferro" vai direto procurar), confere se cada passo deu
certo e, se um falhar, tenta a **reserva** — o "obter" do mod, que faz tudo sozinho. No Studio, a aba **Planos** mostra
o plano em andamento, passo a passo, com o motivo de cada falha, e tem o botão "Cancelar plano".

**Ele planeja de trás para frente.** Pediu ferro e ele não tem nem picareta? Ele pensa: ferro pede picareta de pedra; tenho?
Não, então preciso de pedra e gravetos; tenho? Não, então picareta de madeira, e antes madeira. Cada resposta vira um passo, a
partir do que ele carrega (com a picareta na mochila, vai direto ao ferro), e ele refaz a conta a cada passo com a mochila de
verdade. Vale para minérios, ferramentas, tochas, balde, baú, fornalha... e ele usa a fornalha sozinho.

- **Plano comprido, ele pergunta:** com 5 etapas de trabalho ou mais, ele explica em uma frase ("Pra conseguir 3 de ferro,
  preciso: juntar 3 de madeira, ... Posso ir?"). Responda "sim" ou "não"; sem resposta em 40 segundos, ele vai.
- **Vai até 64 blocos** de você atrás do material, olhando perto primeiro. Sem árvore nesse raio, ele avisa em vez de cavar.
- **Chamou, ele volta:** `!vem` (ou "vem cá", por texto ou voz) larga o plano e traz ele até você.

- **Receitas prontas** (pasta `Planos/`): `obter_ferro`, `obter_madeira`, `obter_pedra`, `obter_carvao`,
  `fazer_tochas` e `abrigo_noturno`. "Faz um abrigo pra noite" usa a receita; as de recursos rodam pelo nome (`!plano
  obter_ferro 3`), e o pedido comum ("procura ferro", "faz 8 tochas") usa o plano pensado.
- **Sem receita**, a IA monta os passos ("me prepara pra minerar", "faz um abrigo com tochas e fica de vigia") só com as
  habilidades que ele tem — e confere antes de começar.
- Ele fala ao **começar** ("Vou fazer: conseguir 3 de ferro — juntar um pouco de madeira, fazer uma mesa de trabalho...")
  e no **fim** (o que conseguiu, ou por que desistiu); no meio, só as etapas que importam.
- **Receitas editáveis:** cada receita é um arquivo JSON em `Planos/` (passos, `pular_se`, `pronto_quando`, `prazo_s`,
  `alternativas`), aberto no editor do Studio. No nativo vinculado as receitas são só leitura: use **"tornar seu"** para
  editar (apague as linhas `RECEITA-DE-FABRICA` para a sua valer sempre) ou criar as suas (ex.: `Planos/minha_casa.json` vira `!plano minha_casa`). Condições: `tem:ferro>=3`,
  `picareta:pedra` (de pedra ou melhor), `perto_do_dono`, `noite`, `dia`, `vida>=50`, `algum:a;b` (a OU b) e `!a` (não a).

**Reflexão (nível 4).** Durante um plano, a IA confere de vez em quando se está dando certo: 5 s depois de aceitar o
pedido, quando um passo para (~15 s sem andamento) ou falha, a cada ~60 s em tarefa longa e depois de cada luta. Ela pode
**seguir**, **insistir**, **ajustar** um passo ou **trocar o caminho** sozinha — e avisa no chat numa frase — ou
**desistir** contando o porquê. Mudar o que você pediu, só **perguntando**: responda "sim" ou "não" no chat. O que ela
aprende vira **lição** ("ferro aqui só no fundo da caverna") guardada na memória de todos os mundos; as lições entram na
conversa e nas próximas reflexões. Enquanto a IA pensa, ele **não para**: o passo continua (se um falhou, ele já tenta
de novo) e, se a decisão mudar o caminho, ele troca na hora e avisa. Desligue com a opção `reflexao`; sem a IA, o plano
segue sozinho.

## Cor

Só o corpo muda de cor: a viseira, as caras e a antena continuam iguais. A cor fica salva no mundo e todo mundo vê a
mesma. Qual cor ele usa, nesta ordem:

1. a opção **Cor do parceiro** (`cor`) no Studio, se não for `auto` — ela manda: pedida no chat, ele responde que a
   cor se troca lá (como o nome com a opção `nome`);
2. a cor que você pediu (só o dono) — na conversa ("muda tua cor pra vermelho", "fica verde", "pinta de roxo", "quero
   você azul") ou com `!cor vermelho`: fica na memória global (o fato `cor`) e vale em **todos os mundos**, como o
   nome. "Volta pra cor normal" (ou `!cor padrão`) volta à cor original (azul) e também fica lembrada; `!cor auto`
   esquece a pedida. `!cor` sozinho conta a cor dele e de onde ela vem;
3. senão, **automática**: cada parceiro tem a sua cor, sempre a mesma (pelo nome dele e pelo dono), e pula as cores que
   outros companheiros do mundo já usam — com dois ou mais parceiros, cada um fica de uma cor.

Ele só troca a cor quando ela muda (ao chegar, a cada recarga do projeto e quando você pede), até desligado. Com um
ModBridge mais antigo no jogo, que não tem as cores, ele avisa uma vez no log e fica com a cor de antes.

## Memória: lugares mudam

Ele lembra **onde achou** cada coisa (o ferro numa caverna, o carvão num paredão) e conta isso quando você pergunta. Mas
o mundo muda: alguém minera tudo, as árvores são cortadas. Por isso:

- quando ele volta a um lugar lembrado (ou passa perto, buscando o mesmo recurso) e **não acha mais**, a lembrança é
  **rebaixada**; na segunda vez, ele **esquece** o lugar e anota "Lugares mudam: ... Esqueci esse lugar.";
- achou de novo lá: a lembrança fica fresca outra vez;
- lugares lembrados há mais de **5 dias de jogo** (opção `diasLugares`) perdem peso: ele fala deles por último, com
  "pode ter mudado", e uma falta já basta para esquecê-los.

O jogo conta por onde ele passou no fim de cada busca (o campo `visited`); com um ModBridge mais antigo no jogo, que não
manda isso, ele usa o que der (a busca que não achou nada, a mineração que não viu nada) — nada quebra. No Studio, a
memória fica em **Dados do personagem → Memória** (o fato `achados`).

## Multi-jogo: no Skyrim, a "Companheira com IA"

O **núcleo é o mesmo** em todos os jogos (seguir, defender, memória, planos, níveis 1–4, aprendizado, desligar); o que
muda por jogo são as **habilidades**, as **receitas** (`Planos/<jogo>/`), os **comandos** e as **ferramentas da IA**.
O perfil sai de `Compartilhado/PartnerGame.cs`: a opção `jogo` (`auto`, `minecraft`, `skyrim`); em `auto`, o jogo da
sessão ("skyrim") e, num jogo desconhecido, as capacidades (`companion.abilities`/`events.quest` sem `world.blocks` =
perfil RPG). O Minecraft continua exatamente como antes. No Studio o título por jogo fica em `native.titles` do
manifesto (o Studio ainda mostra o título único — `TODO(fase-8, comum)`).

| Pasta | O quê |
| --- | --- |
| `Compartilhado/Jogos/Skyrim/SkyrimActs.cs` | As primitivas do protocolo 1.9 (`wait`, `interact`, `use_ability`, `appearance`) e as travas do que falta. |
| `Compartilhado/Jogos/Skyrim/PartnerSkills.Skyrim.cs` | As habilidades e condições dos planos no Skyrim. |
| `Compartilhado/Jogos/Skyrim/SkyrimCommands.cs` | Os comandos `!...` do Skyrim. |
| `Compartilhado/Jogos/Skyrim/SkyrimMind.cs` | O prompt e as ferramentas da IA no Skyrim (esperar, interagir, usar habilidade, curar, aparência). |
| `Compartilhado/PartnerObjects.cs` | Qual objeto o dono quis dizer ("o barril", "a porta") e o que dizer quando não há. |
| `Compartilhado/PartnerClock.cs` | O prazo das ordens, que para com o jogo pausado. |
| `Compartilhado/PartnerControl.cs` | A **regra de controle** (CONTRACTS §22.4). |
| `Compartilhado/PartnerChronicle.cs` | A memória do personagem: lugares, missões, falas. |
| `Planos/minecraft/`, `Planos/skyrim/` | As receitas de cada jogo (uma receita direto em `Planos/` vale em todos). |

**Habilidades no Skyrim** (só primitivas do contrato): `seguir`, `esperar` (parada ou passeando — sandbox), `vaguear`,
`ir_ate`, `interagir` (porta, alavanca, baú), `saquear_corpo` (= interagir com o corpo), `usar_habilidade`,
`curar_jogador` (= `use_ability heal` no jogador), `mudar_aparencia`, `entregar`, `equipar`, `falar`. Ficam **travadas**
até o shim declarar (`TODO(fase-8, skyrim)`): `minerar_veio` (interact com `kind` "ore_vein"), `forjar` (`craft` com a
estação "forge"), `acender_tocha` e `abrir_fechadura` (habilidades `torch`/`unlock` em `companion.abilities`).

**Receitas** (`Planos/skyrim/`): `curar_dono`, `saquear_e_voltar`, `abrir_passagem`, `vigiar_acampamento`,
`vasculhar_bau`.

**Comandos no Skyrim:** `!esperar [passear] [raio]`, `!vaguear`, `!vem`, `!abrir [alvo]`, `!fechar [alvo]`, `!pegar [item]`, `!saquear [corpo]`,
`!curar`, `!habilidade <nome>`, `!aparencia [nome]`, `!missoes`, `!locais`, `!falas` (e os comuns: `!seguir`,
`!ficar`, `!parar`, `!lembra`, `!plano`...).
As ordens comuns saem sem a IA (veja [Ordens sem comando](#ordens-sem-comando-e-o-que-ele-diz)); a conversa fica com ela.

**Regra de controle:** em cena, diálogo ou queda o jogo segura a companheira (`companion.control_released`, ou
`extra.control = "game"` no estado). Ela **não briga com o jogo**: cancela o que fazia, não manda ordens nem fala
sozinha, ignora os comandos (só registra) e espera o `companion.control_restored` — aí volta a seguir (a ordem
anterior não volta sozinha). Caída (`companion.downed`), ela anota na memória e comenta quando levantar.
**Combate antes de comentário:** os comentários (missão, lugar novo) esperam a luta acabar.

**Memória do personagem:** no Skyrim o "mundo" da memória é o personagem (o GUID do co-save). `location.changed` →
fato `locais` (visitas; lembrança na primeira vez); `quest.updated` → fato `missoes` (lembrança no começo e no fim);
`dialogue.line` → as últimas falas e as escolhas do jogador como lembrança. Ao fechar o host, ela **fica** no mundo
(no Skyrim ela é uma NPC do save; no Minecraft continua sendo dispensado).

Sem equivalente ainda (`TODO(fase-8, skyrim)`): o "vem aqui" por blocos é só do Minecraft;
a noite (`IsNight`) depende de o shim mandar a hora (`TODO(fase-8, comum)`).

## Opções

No Studio, painel **Opções** (não precisa mexer no código):

| Opção | Padrão | O que muda |
| --- | --- | --- |
| Nome do parceiro (`nome`) | vazio | vazio = um nome da lista, lembrado entre mundos; preenchido, este nome manda |
| Cor do parceiro (`cor`) | `auto` | `auto` = a cor pedida no chat (lembrada entre mundos) ou, sem ela, uma cor por parceiro, diferente da dos outros; uma cor escolhida aqui manda (o pedido no chat não troca) |
| Modelo de IA (`modelo`) | vazio = o modelo de IA padrão do ModBridge (IA e modelos) | o modelo que conversa e planeja: a lista mostra todos os modelos do motor-llm (Gemma, Nemotron...) |
| Quando você fala no microfone (`voz`) | chamado | chamado (pelo nome, com uma ordem conhecida ou no meio da conversa) ou sempre |
| Distância ao seguir (`distanciaSeguir`) | 4,5 | de 2 a 12 blocos |
| Iniciativa (`iniciativa`) | ajuda de vez em quando | `só quando peço`, `ajuda de vez em quando` (uma tarefa útil quando você não pede nada) ou `autônomo` (sempre com um objetivo; ver "Modo autônomo") |
| Objetivo (`objetivo`) | vazio | o objetivo do modo autônomo, em poucas palavras |
| Alcance (`alcance`) | 64 | até quantos metros de você ele vai sozinho |
| Ficar depois (`ficarDepois`) | 60 | segundos ao seu lado depois de um pedido, antes de voltar ao que fazia |
| Autônomo com outros (`autonomoComOutros`) | não | age sozinho num mundo de Minecraft com mais gente |
| Refletir sobre os planos (`reflexao`) | ligada | o nível 4: a IA confere os planos, muda o caminho avisando e aprende lições (veja [Planos](#planos-e-reflexão)) |
| Reflexos de combate (`reflexos`) | ligados | o cérebro reativo que reage ao perigo |
| Modo treino dos reflexos (`treinoReflexos`) | desligado | experimenta mais para aprender mais rápido (ainda evita arriscar em perigo crítico) |
| Lugares lembrados envelhecem em (`diasLugares`) | 5 | depois de quantos dias de jogo a lembrança de onde achou um recurso perde peso (de 1 a 365) |
| Jogo (`jogo`) | `auto` | o perfil do jogo: `auto` (pelo jogo da sessão e pelas capacidades), `minecraft` ou `skyrim` (veja [Multi-jogo](#multi-jogo-no-skyrim-a-companheira-com-ia)) |

## Aprendizado

Os reflexos de combate **aprendem com o que acontece**: levar dano, derrubar um monstro, você se ferir, ele desligar.
Com o tempo ele descobre, por exemplo, que fugir do creeper que está chiando dá mais certo que atacar. No Studio, o
painel **Aprendizado** mostra o que ele aprendeu, as últimas decisões e deixa ajustar (ou zerar). No parceiro com IA, o
motor também aprende a escolher. O aprendizado fica guardado e vale em todos os mundos.

## Precisa de

- **No Skyrim:** o shim da fase 8 (protocolo 1.9: `companion.wait`, `companion.interact`, `companion.abilities`,
  `companion.appearance`, `events.quest`/`dialogue`/`location`). Contra o mock dá para testar tudo (`/mb quest`,
  `/mb dialogue`, `/mb location`, `/mb downed`, `/mb scene`).

- **ModBridge novo no jogo** (protocolo 1.8: `world.blocks` e `companion.dig`) para minerar, obter, procurar, cavar e
  "vem aqui"; fabricar, a viseira e o "desligar" vêm do protocolo 1.6.
- **IA local ativa** (motor-llm com o Gemma 4 E4B). Sem a IA, ele ainda segue, defende e atende os comandos `!...`.
- Num servidor: a permissão de cavar do companheiro (`companion.dig`, ligada por padrão para o dono).

## Falar com ele pelo microfone

Ligue o microfone na tela **Áudio** do Studio (começa desligado). Com o jogo conectado e o projeto rodando:

- ordens curtas saem na hora, com ou sem o nome, as mesmas do chat (veja
  [Ordens sem comando](#ordens-sem-comando-e-o-que-ele-diz));
- o resto é conversa, com as mesmas regras do chat. Na opção `voz` = `chamado` ele responde quando você diz o nome, dá uma
  ordem que ele conhece ou continua a conversa; em `sempre`, responde a tudo o que você falar;
- as falas do som do jogo (também ligadas na tela Áudio) entram só como contexto. Nenhuma ordem sai delas.

Como funciona e o que não funciona: `docs/AUDIO.md`.

## Ouvir a voz dele

Na tela **Áudio** do Studio, ligue **A companheira fala** (começa desligada; precisa de uma voz criada no motor-llm). O que
ele diz no jogo sai também em voz alta. A IA escolhe a emoção junto com o texto, quase sempre nenhuma. O código fica em `Compartilhado/PartnerMood.cs`; o guia, em `docs/AUDIO.md`.

## Modo autônomo

Os pontos são só o ponto de partida. O que ele já pode fabricar com o que carrega passa na frente (ganhou ferro e gravetos? faz
a picareta de ferro na hora: `Compartilhado/PartnerChances.cs`), e a IA analisa quando chega material novo e a cada 4 minutos:
ela pode escolher outra opção ou criar um objetivo fora da lista, e ele muda na hora.

`Compartilhado/PartnerAutonomy.cs`: a cada 3 s dá pontos ao que dá para fazer agora e segue o maior. Ordem: reflexo de combate, você,
proteger você, promessas, necessidades dele, objetivo do momento, curiosidade. Uma ordem sua cancela na hora; depois ele retoma, se
ainda fizer sentido. O que falhou pesa menos por uns minutos e ele só troca de objetivo por algo bem mais importante. Sem a IA funciona
igual; com ela, desempata e guarda objetivos novos. `Compartilhado/PartnerGuard.cs` diz o que ele não pode quebrar.

Comandos: `!comigo`, `!livre`, `!parar`, `!proteger [raio]`, `!desproteger` (e as frases: "fica comigo", "pode ir", "para", "não mexe
aqui", "pode mexer aqui"). Exemplos prontos: `examples/minecraft/07-ParceiroAutonomo` e `examples/skyrim/07-CompanheiraAutonoma`.
