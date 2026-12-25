# Minecraft 05 — Player IA

O **próprio jogador** jogando sozinho. Ele **não espera ordens**: começa com um **objetivo** (padrão: **chegar ao
diamante**) e **pesos** que você ajusta no Studio, e a cada poucos segundos decide **o que fazer agora** — cortar
árvores, fazer a picareta, minerar ferro, fundir, descer em escada até a camada do diamante, comer, se abrigar à noite,
lutar ou fugir. Ele narra no chat o que decidiu e por quê, lembra do progresso entre sessões e aprende com o que dá
errado.

É a versão **completa** do cartão 05: a versão simples é o [05-AcaoReacao](../05-AcaoReacao/LEIAME.md) (os reflexos de
combate com regras fixas). Aqui aqueles reflexos viraram o **nível 1** de um jogador com os **quatro níveis** do
ModBridge — o mesmo "cérebro" do nativo *Parceiro com IA*, só que quem age é você.

> **Precisa de:** o **ModBridge novo nos dois lados** (protocolo 1.8; cliente **e** servidor/singleplayer — o piloto
> automático tem uma parte em cada lado, e o caminho e a procura são do host, sobre a leitura de blocos `world.blocks`) e a **IA local** (motor-llm; abra o EvMachMotorLLM antes). Sem a IA ele joga do mesmo
> jeito, só sem desempatar, sem entender o objetivo livre e sem refletir.

## Objetivo e pesos (painel "Opções" do Studio)

| Opção | O que faz |
| --- | --- |
| **objetivo** | `diamante` (padrão) — madeira → pedra → ferro → picareta de ferro → escada até y −54 → 3 diamantes · `recursos` — um estoque de madeira, pedra, carvão e ferro · `abrigo` — sobreviver: abrigo toda noite e blocos de reserva · `explorar` — achar cavernas, ravinas e paredões novos e lembrar onde ficam · `livre` — o texto abaixo |
| **objetivoTexto** | Texto livre ("fazer uma armadura de ferro", "16 tochas e 64 de pedra"). Com `livre`, a IA escolhe uma receita ou **compõe um plano** com as habilidades; sem a IA, palavras-chave escolhem a receita mais parecida |
| **pesoSeguranca** (9) · **pesoFome** (7) · **pesoFerramentas** (6) · **pesoRecursos** (5) · **pesoAbrigo** (6) · **pesoExploracao** (3) | De 0 a 10: quanto cada necessidade pesa na escolha. 0 = nunca escolhe por ela |
| **expedicaoMax** (1000) | Até quantos metros uma **expedição** anda atrás de um recurso que não existe por perto (veja "Expedição"); **0 = sem teto** |
| **narrar** | Conta no chat o que decidiu e por quê (no máximo uma fala a cada 10 s). Desligado: só no log |
| **reflexao** | Liga o nível 4 (refletir) |
| **reflexos** / **treinoReflexos** | Liga o nível 1 (reflexo de combate) / o modo treino dele |
| **modelo** | O modelo de IA dos níveis 2, 3 e 4: qualquer modelo do motor-llm (Gemma, Nemotron...); vazio = o modelo de IA padrão do ModBridge (IA e modelos) |

Mudou uma opção com o projeto rodando: o projeto recarrega, o plano em andamento é cancelado e ele escolhe de novo, já
com os valores novos. **O controle humano é só o Studio**: as opções e o botão **Parar** (que cancela o plano, manda o
jogo largar tudo e solta as teclas). Ele não obedece ao chat.

## O que fazer agora: o sistema de utilidade

A cada 3 s — e na hora em que um plano termina — ele calcula a **urgência** (0 a 1) de cada **necessidade** e multiplica
pelo **peso**: os **pontos**. Quem tem mais pontos vira um **plano**.

| Necessidade | A urgência sobe quando... | Plano |
| --- | --- | --- |
| segurança | vida abaixo de 75% com monstros, de 50%, de 30%; 3+ monstros perto | `abrigo_noturno` (noite ou sem comida) ou `comer` |
| fome | fome ≤ 17, ≤ 14, ≤ 10, ≤ 6 (de 20) | `comer` (caça se não tiver comida) |
| ferramentas | falta a picareta do próximo degrau que o objetivo pede | `picareta_pedra` / `picareta_ferro` |
| recursos | o próprio objetivo | `chegar_ao_diamante`, `estoque`, `obter_pedra`, o plano da IA... |
| abrigo | entardecer ou noite sem abrigo (no subsolo pesa a metade) | `abrigo_noturno` |
| exploração | objetivo `explorar`; acabou de "não achar" algo por perto; ou está **parado à toa** (o tédio: 0,2 → 0,6) | `explorar` |

- **Histerese:** com um plano rodando, só troca quando outra necessidade passa a pesar **bem mais** (pontos > atual × 1,25
  + 1) e o plano atual já teve 15 s. Segurança com 7+ pontos troca na hora. A escolha da IA num empate também troca na
  hora (veja "Pensar enquanto age").
- **Falhas:** uma receita que falhou pesa menos por uns minutos (×0,35; ×0,15 depois de 3 falhas em 10 min) — e "não
  achei" aumenta a vontade de explorar. É o replanejar mais simples; o nível 4 faz o resto.
- **Tédio:** sem plano há 8 s, parado, a exploração sobe (de 0,2 até 0,6 em 2 min) até ganhar — "não fazer nada" nunca
  vira a melhor escolha, nem com as falhas derrubando os outros pontos (com `pesoExploracao` 0, isso fica desligado).
- A ação **`status`** (Studio → "Executar ação") mostra no log o estado, o objetivo, o progresso, o plano e os pontos.

## Os quatro níveis

| Nível | Onde | Quando | O que faz aqui |
| --- | --- | --- | --- |
| **1 Reflexo** | `Reflexos/HeroReflex.cs` | a cada 250 ms, com ou sem IA | os reflexos do 05 simples viraram **ações que aprendem**: atacar (espada, passo curto, escudo entre os golpes), recuar, bloquear, comer, fugir e arco. **Tem prioridade:** enquanto ele age (e por mais 3 s), o piloto automático para e o passo do plano espera — depois retoma. Também paga pelo ócio: parado à toa custa um pouco (veja "Parado à toa") |
| **2 Escolher** | o motor-llm, pelo reflexo | quando a situação muda (ameaça nova, vida caiu de faixa, creeper chiando) | escolhe a tática dos próximos segundos; o reflexo aprende observando |
| **3 Deliberar** | `Cerebros/PlayerMind.cs` | empate, objetivo livre | **desempata** necessidades quase iguais; transforma o **objetivo livre** em receita ou **plano composto** com as habilidades. **Sem parar:** no empate ele já começa a opção com mais pontos (no objetivo livre, a receita das palavras-chave) e troca na hora se a IA escolher outra — sem esperar a histerese; se ela escolher a mesma, segue sem recomeçar |
| **4 Refletir** | o mesmo cérebro (`Reflection`) | 5 s depois de um plano do objetivo começar, passo parado ou que falhou, a cada 90 s em plano longo, depois de cada luta | confere se o plano está dando certo: segue, reforça, ajusta, replaneja, desiste — e grava **lições**. **Sem parar:** o passo continua enquanto a IA pensa (o que falhou é tentado de novo na hora); se a decisão mudar algo, ele troca sozinho e narra; se ela chegar velha (o plano já andou), é descartada. Depois de uma luta, revê o reflexo e **sugere** pesos para aprovar no Studio |

**Pensar enquanto age.** Nenhum nível de IA deixa ele parado esperando a resposta: o motor-llm pode levar vários
segundos para pensar, e nesse tempo ele continua jogando. No **nível 3**, o empate começa pela opção com mais pontos (a
provisória) e a escolha da IA, quando chega, troca o plano na hora. No **nível 4**, um passo que falhou é **tentado de
novo na hora** enquanto a IA reflete: se ela mandar insistir (ou seguir), ele já está fazendo isso e nada muda; se
mandar ajustar, replanejar ou desistir, o passo em andamento é interrompido e ele segue pelo caminho novo, narrando a
troca. Se a nova tentativa também falhar antes de a IA responder, o plano falha como faria sem IA, e a utilidade escolhe
outro. Uma decisão que chega depois de o plano andar (o passo já deu certo, outro plano começou) é **descartada** — só a
lição fica. O **nível 1** continua com prioridade sobre tudo. É o padrão do ModBridge (`ReflectionOptions.ThinkWhileActing`);
o modo antigo, em que o passo espera a reflexão parado, é `ThinkWhileActing = false` no `Reflection` do cérebro.

**Perguntas do nível 4.** Quando o refletir quer mudar o objetivo, ele pergunta — mas aqui não há dono para responder.
A resposta é automática, no tique seguinte (o passo não fica esperando), e fica no log: **sim** quando a mudança mantém o objetivo das opções (o plano proposto ainda fala
dele, ou o plano era só de manutenção: comer, abrigo, segurança); **não** quando mudaria (o objetivo só muda pelo
Studio).

## Expedição: ele é o próprio jogador, não fica preso ao começo

O parceiro procura até 64 m porque não pode se afastar do dono; o jogador não tem dono. Quando um recurso **não existe
por perto** — madeira num deserto, pedra numa planície de areia, animais para caçar, um lugar novo para explorar — ele
sai em **expedição** (`obter`, a caça do `comer` e o `procurar`):

1. escolhe a **direção**: para onde já achou o recurso, se lembra (longe); senão, das 16 direções, a **menos explorada**
   — longe da trilha das expedições anteriores, dos lugares lembrados (a casa) e das regiões onde já procurou aquele
   recurso e não tinha;
2. anda em **trechos de ~56 m** (o host — `ModBridge.Voxels` — calcula o caminho em etapas de 48 m e procura até 64 m
   por pedido — a expedição encadeia trechos) e, a cada parada, faz o **scan de 64 m**: achou, minera (ou caça) e volta ao plano;
3. trecho travado (água, penhasco, sem caminho) = vira (60°, −60°, 120°...);
4. **lembra** na memória do mundo a trilha (`explorado`), as regiões sem o recurso (`vazio:<alvo>` — o mod não diz o
   bioma; a região "vazia" faz esse papel), os lugares novos que viu de passagem (caverna, ravina, paredão) e onde achou;
5. **para** no teto (`expedicaoMax`, padrão 1000 m andados; 0 = sem teto), perto do prazo do passo, **à noite**, com
   **fome** ou **ferido** — e a utilidade pode trocar de plano no meio, como sempre (segurança, fome, abrigo).

Ir longe também passa pelos outros níveis: o "não achei" que volta de uma expedição sobe a exploração na utilidade, o
nível 4 vê o andamento ("expedição atrás de madeira: 240 m andados") e pode ajustar ou desistir, e o nível 3 sabe que
`obter` sai em expedição. As receitas dão mais prazo aos passos que podem ir longe (madeira e pedra: 20 min; comida:
15 min) e o `explorar` ganhou uma última alternativa, `procurar(alvo: lugar)`, que sai em expedição.

## Parado à toa: os impactos

O reflexo aprende com **impactos** (painel **Aprendizado** do Studio, editáveis). Além dos de combate, dois de ócio, para
que nenhum nível aprenda que ficar parado é melhor que jogar (`Compartilhado/PlayerIdle.cs`):

| Impacto | Valor | Quando conta |
| --- | --- | --- |
| `parado` | −0,01/s | **De fato ocioso**: sem plano andando (nenhum passo começou nem deu andamento há 8 s; 20 s com um plano ativo), sem se mexer (menos de 0,75 m), sem o piloto automático agir, sem o reflexo agir e sem ameaça. Não conta enquanto ele executa um plano, minera, anda, luta ou espera um passo legítimo (fundir, "esperar" até o dia) |
| `abrigo_noite` | −0,002/s | Fechado no abrigo no escuro (do entardecer ao amanhecer). Nunca conta junto com `parado` |

A conta: levar dano é −1 por coração, então **2 corações = −2**. Parado à toa por 1 min = −0,6; por 5 min = −3 (pior
que 2 corações). O escuro vai do entardecer (11 800 ticks) ao amanhecer (23 000): 11 200 ticks ÷ 20 ticks/s = **560 s ≈
9,3 min** reais; a noite **inteira** no abrigo = 560 × −0,002 ≈ **−1,1** — menos punida que 2 corações, mas ainda um
pouco negativa. O mesmo ócio sobe a exploração na utilidade (o tédio) e entra no pedido aos níveis 3 e 4 ("parado sem
fazer nada há 40 s").

## Habilidades e receitas

As **habilidades** têm os **mesmos nomes** das do *Parceiro com IA*, montadas sobre o **piloto automático** do mod
(`Compartilhado/Autopilot.cs`; o **host** decide o caminho e a procura — `VoxelPathfinder`/`VoxelScanner` sobre o
`VoxelMap`, e o trecho que precisa cavar ou fazer ponte vai pelo `VoxelWorker` com `VoxelBodies.Player` —, o servidor
fabrica e funde, o cliente dirige com teclas e mira — andar, minerar, colocar, comer, coletar):

| Habilidade | O que faz |
| --- | --- |
| `ir_ate` | vai até um lugar lembrado (mesa, fornalha, abrigo, caverna_1...) ou coordenada; recalcula o caminho a cada trecho |
| `minerar` | scan perto → caminho → quebra (o cliente escolhe a ferramenta da barra); `alvo: abrigo` abre o abrigo |
| `obter` | a **cadeia completa**: faz a picareta que faltar, vai aonde já achou, scan em **anéis de 16, 32, 48 e 64 m**, vai à caverna/ravina que viu; sem achar, **expedição** (recurso de superfície) ou, para minério de subsolo, **escada** até a camada e **túneis** curtos. Fica com **pelo menos** N |
| `fabricar` | 3x3 → **coloca a mesa de trabalho** do lado (fabrica uma se não tiver) e recolhe no fim; faz tábuas e gravetos que faltarem; material bruto que faltar, obtém |
| `fundir` | combustível (carvão ou madeira) + **fornalha** perto (fabrica e coloca) e funde |
| `colocar` | frente, acima, abaixo ou **cercar** (fecha um abrigo 1x1 em volta) |
| `comer` · `coletar` · `procurar` · `cavar_escada` · `esperar` | come (caça sem comida; sem animais perto, expedição) · recolhe itens · acha um lugar **novo** e lembra (até 64 m olhando em volta; além disso, expedição) · escada degrau a degrau · espera (ou até "dia", "!escuro") |

As **receitas** ficam em `Planos/*.json` — abra no Studio (aba **Planos**) e edite: `obter_madeira`, `obter_pedra`,
`obter_carvao`, `obter_ferro`, `picareta_pedra`, `picareta_ferro` (fundir ferro), `fazer_tochas`, `abrigo_noturno`,
`comer`, `explorar` e **`chegar_ao_diamante`**. Mais `estoque`, em código (`Compartilhado/PlayerPlans.cs`: muda com a
mochila). Cada passo pode ser **pulado** por uma condição (`"pular_se": ["tem:picareta_pedra"]`): o mesmo plano serve no
começo do mundo, depois de uma morte ou numa sessão nova — o que já foi feito é pulado. Condições: `tem:<item>[>=n]`
(apelidos em português: `madeira`, `pedra`, `ferro`, `picareta_pedra` = de pedra **ou melhor**...), `noite`, `dia`,
`escuro`, `vida>=50`, `fome>=18`, `altura<=-50`, `abrigado`.

## Memória (entre sessões)

Na memória **"Jogador"** (`.state/memoria/<mundo>/Jogador.json`): o **progresso** ("tenho picareta de pedra; faltam 3
ferros para a picareta de ferro; diamantes 0/3"), os **lugares** (mesa, fornalha, abrigo, cavernas visitadas), **onde
achou** cada coisa, os planos cumpridos e os que falharam (e por quê), as mortes. Ao começar, ele conta no chat de onde
parou. Na memória **global** (vale em todos os mundos): as **lições** do nível 4 e o que o reflexo aprendeu — os dois
entram no pedido à IA.

## Arquivos

| Arquivo | Papel |
| --- | --- |
| `Principal/PlayerPilot.cs` | O laço: estado (1 s), hora (5 s), o reflexo tem a vez, perguntas do nível 4, utilidade (3 s), progresso (30 s) |
| `Cerebros/PlayerMind.cs` | Níveis 3 e 4: desempate, objetivo livre, compor planos, refletir, falas |
| `Reflexos/HeroReflex.cs` | Nível 1 (e o 2 pelo motor): o reflexo de combate do jogador |
| `Compartilhado/PlayerGoals.cs` | O sistema de utilidade (necessidades, pontos, histerese, empate, tédio, perguntas) |
| `Compartilhado/PlayerIdle.cs` | Parado à toa e a noite no abrigo: quando contam e a conta dos impactos |
| `Compartilhado/PlayerSkills.cs` · `PlayerWork.cs` | As habilidades e as condições · o trabalho por trás delas (inclusive a expedição) |
| `Compartilhado/Autopilot.cs` | A única porta para o piloto automático do mod (chamar, esperar o fim, ler as respostas) |
| `Compartilhado/PlayerPlans.cs` | Receita em código, objetivo livre sem IA, planos compostos pela IA |
| `Compartilhado/HeroSensing.cs` · `HeroCombat.cs` | Percepção do reflexo · ações, impactos e bom senso (as rotinas do 05 simples) |
| `Compartilhado/Hero.cs` · `PlayerItems.cs` | Estado compartilhado do jogador · itens em português, picaretas, alvos |
| `Compartilhado/PlayerMemory.cs` · `PlayerVoice.cs` · `PlayerOptions.cs` | Memória · narração · opções |
| `Eventos/player.task_finished`, `player.task_progress` | Fim e andamento das ações do piloto |
| `Eventos/entity.damaged`, `entity.died` | Levei dano (o reflexo usa) · morri (cancela o plano, conta, lembra) |
| `Conexoes/PilotLink.cs` | O que fica de fora nesta sessão; ao Parar, o piloto larga tudo e solta as teclas |
| `Acoes/Sincronas/ShowStatus.cs` | A ação `status` |
| `Planos/*.json` | As receitas |

## Como rodar

- **Singleplayer:** bridge sem `--mock`, `gradlew runClient` com o **mod 0.3.7** (o singleplayer tem os dois lados), um
  mundo em **sobrevivência**, o EvMachMotorLLM aberto. Rode o projeto e solte o mouse: ele começa sozinho. Para ver cada
  parte: `/time set 12000` (entardecer → abrigo), `/effect give @p minecraft:hunger 30 50` (fome → comer/caçar),
  `/summon minecraft:zombie ~6 ~ ~` (reflexo), `/give @p minecraft:iron_pickaxe` (pula as etapas de ferramenta). Mude o
  objetivo e os pesos no painel **Opções** e veja a escolha mudar; acompanhe o plano na aba **Planos** e o reflexo no
  painel **Aprendizado**.
- **Servidor com o ModBridge:** o personagem obedece pelo cliente; o lado do mundo do piloto precisa do **ModBridge novo
  no servidor** e de o servidor conceder `world.blocks` (caminho e procura do host) e `player.tasks` (fabricar, fundir). A narração vai para o chat
  **público** (desligue `narrar` se incomodar).
- **Mock:** compila e roda (o teste de exemplos usa o mock), mas o mock não tem mundo para minerar: os planos falham com
  o motivo e o reflexo e a utilidade funcionam.

## Limites

- **Depende do piloto automático** (mod 0.3.7 nos dois lados). Sem ele, os planos falham com o motivo ("sem o piloto
  automático...") e ele só se defende e come da barra.
- **Morte:** a tela de "Renascer" é sua — clique para ele continuar. Ele perde a mochila e recomeça as receitas (o que
  ainda tiver é pulado).
- **Escada e túneis** são retos, na direção em que ele olha; param com vida baixa, lava, água ou bloco protegido (o mod
  recusa quebrar blocos de construção e zonas protegidas). Abaixo de y 0 (ardósia) cavar é lento: a descida até o
  diamante leva vários minutos.
- **Scan** acha o que o mod considera à vista/perto (até 64 m por pedido; o caminho, até 128 m): longe disso, só em
  expedição, trecho a trecho. Diamante raro pode exigir vários túneis (até 8 trechos por tentativa).
- **Expedição** anda em linha quase reta pela superfície (pode cavar e fazer ponte no caminho); oceano e penhascos fazem
  ele virar, e cinco viradas seguidas sem avançar encerram a expedição. Ela não volta para casa sozinha: o próximo plano
  começa de onde ele está.
- **Abrigo** é um 1x1 de emergência (4 lados e teto), não uma casa; a fome e a vida continuam correndo lá dentro.
- **IA:** sem o motor, o desempate é "a primeira da lista" e o objetivo livre vai por palavras-chave; o nível 4 não
  reflete (os planos seguem sozinhos). Ele não conversa: o chat é só narração.
- Os números do Minecraft (alcance 4 m, recarga da espada 0,65 s, fome de 0 a 20, camadas, noite de 13 000 a 23 000
  ticks) estão no topo de cada arquivo.

Compatível com outros jogos: não — o piloto automático (`player.autopilot`/`player.tasks`), as receitas, os itens, as
camadas e o combate são do Minecraft. A arquitetura (utilidade com pesos, planos com condições, níveis 1–4, memória)
serve de modelo para outro jogo com um piloto equivalente.
