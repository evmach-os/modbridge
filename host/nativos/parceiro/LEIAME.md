# Parceiro sem IA

Um "player 2" para o Minecraft que obedece a **comandos no chat**, **faz as tarefas do começo ao fim** e **lembra de
tudo** entre sessões e mundos. Não precisa de IA (a versão que conversa em português é o nativo **Parceiro com IA**).

## O que ele faz

- **Segue você** a uns 4–7 blocos, sem ficar colado; **coleta** o que cai no chão e entrega; defende você dos monstros
  quando tem arma.
- **Busca recursos do começo ao fim** (`!obter ferro 3`): faz a picareta que faltar (madeira, mesa, gravetos, pedra),
  procura onde tem (ravina, caverna, paredão — ou cava uma escada), minera, pega o que achar no caminho e **volta com
  tudo**. Ele conta o andamento no chat, sem encher, e lembra **onde achou** cada coisa.
- **Nunca vai longe:** no máximo 64 blocos de você (se você se afasta, ele pausa e volta), volta com vida baixa ou
  mochila cheia e evita lava e quedas grandes.
- **Tem nome próprio** (ex.: *Nova*) e **memória**: o seu nome, os lugares marcados, os presentes, as brigas, o que
  minerou e onde. Num mundo com mais gente, o nome em cima dele mostra o dono: *Nova (Pedro)*.
- **Tem uma cor** — azul, vermelho, verde, amarelo, roxo, laranja, rosa ou grafite (só o corpo; a viseira e a antena
  não mudam). Cada parceiro ganha a sua sozinho, diferente da dos outros; a que você pedir (`!cor vermelho`) fica
  lembrada em todos os mundos, como o nome (veja [Cor](#cor)).
- **Reflexos de combate** que aprendem (veja [Aprendizado](#aprendizado)).
- **Minérios curam:** dê carvão, cobre, ferro, ouro, diamante... (agachado + clique com o item na mão, ou jogue perto).
- **Não morre: desliga.** Com a vida em 0 ele senta, apaga e fica protegido, com a mochila. Avisa uma vez, religa
  sozinho em ~3 min ou na hora com minérios, e **volta ao que fazia**.
- A viseira mostra o humor dele sozinha (feliz seguindo, concentrado minerando, bravo lutando, zZ parado...).

## No Cyberpunk 2077

Uma pessoa da cidade que segue você, espera, vai a lugares marcados e luta com quem já está lutando com você. Some nas cenas da
história e volta depois. As opções `cyberpunk*` ficam na tela **Personagem**. O resto deste guia é do Minecraft.

## Comandos

| Comando | O que faz |
| --- | --- |
| `!seguir`, `!ficar`, `!coletar` | troca o modo (ou clique nele) |
| `!vem` | vem até você pelo caminho do ModBridge (cava e faz ponte se precisar) e depois segue |
| `!obter <alvo> [n]` | a tarefa completa: `!obter ferro 3`, `!obter 6 madeiras`, `!obter seis troncos`, `!obter carvão 5` (ferro, madeira, pedra e carvão seguem a receita: veja [Planos](#planos)) |
| `!plano <receita> [n]` | segue uma receita de `Planos/`: `!plano obter_ferro 3`, `!plano tochas 16`, `!plano abrigo`; `!plano` sozinho lista as receitas |
| `!procurar <alvo>` | acha o lugar e vai até lá: `!procurar caverna`, `!procurar ravina`, `!procurar ferro` |
| `!fabricar <item> [n]` | `!fabricar tocha 8`, `!fabricar picareta de pedra`, `!fabricar mesa` |
| `!colocar <bloco>` | `!colocar tocha` (à frente dele) |
| `!escada [profundidade]` | desce em degraus (padrão 16, até 48) |
| `!minerar <alvo> [n]` | junta N blocos: o que está à vista primeiro, senão cava procurando (túnel 3x3 ou escada) |
| `!parar` | larga a tarefa |
| `!me-da [item] [n]`, `!entregar <jogador>`, `!pegar [item]`, `!equipar [item]`, `!inventario` | itens |
| `!marcar <lugar>`, `!ir <lugar>`, `!lugares`, `!esquecer <lugar>`, `!lembra [palavra]` | lugares e memória |
| `!nome [novo]`, `!ajuda` | o nome dele e a lista de comandos |
| `!cor [cor]` | a cor dele: `!cor vermelho`, `!cor preto` (grafite), `!cor padrão` (a original), `!cor auto` (ele volta a escolher); sem cor, ele diz qual é |

Uma tarefa de cada vez: pedir outra no meio responde "Tô ocupado... Diz !parar". Trocar de modo (`!seguir`,
`!ficar` ou o clique) larga a tarefa. Agachado + clique com a mão vazia, você abre a
mochila dele (36 espaços + o que ele usa) e pega ou põe itens.

**Recursos:** o nome vale no singular ou no plural (madeira/madeiras, tronco/troncos, pedra/pedras, ferro/ferros,
carvão/carvões...) e a quantidade em número ou por extenso (`!obter seis madeiras`, `!obter vinte e cinco pedras`,
`!obter meia dúzia de ferro`). Para pedir um recurso comum (madeira, pedra, carvão, ferro, cobre...), use `!obter`: ele
junta primeiro o que está à vista (perto primeiro, até 64 blocos), vai a uma caverna, ravina ou paredão com o recurso à vista e, se não
houver, **cava procurando** — túnel 3x3 para a frente, ou escada para baixo se na frente só tem terra (ou o minério é de
subsolo) — e volta até você. "Pedra" é pedra e pedregulho (nunca diorito, andesito ou granito). O `!minerar` junta N
blocos do mesmo jeito (à vista primeiro, senão cava), sem a volta e sem fazer a ferramenta antes.

**Por que ele cava e não só anda:** desde o protocolo 1.8 o mod do jogo é uma API fina (ler blocos, quebrar um bloco,
pôr um bloco, andar por pontos) e **toda decisão é do ModBridge** (a biblioteca `ModBridge.Voxels`): o caminho, onde
cavar e o que juntar. O `!seguir` usa a navegação comum do jogo; se ele travar ou ficar longe demais, ele vem pelo
caminho do ModBridge, cavando e fazendo ponte. `!vem` faz isso na hora.

## Ordens sem comando, e o que ele diz

- **Ordens comuns saem na hora**, faladas ou escritas, sem `!`: "vem comigo", "fica aí", "volta aqui", "para", "abre o
  baú", "fecha a porta", "pega isso", "usa a espada" e, no Skyrim, "me cura", "destranca o cofre", "troca para Kael". A frase
  inteira tem de ser a ordem: "não vem", "ele vem comigo", "vem comigo?" e "ela disse \"abre a porta\"" não são.
- **"O barril aqui perto"** quem acha é o ModBridge, na lista de objetos do jogo (nome, tipo e distância, até 32 m). Se não
  houver, a resposta diz o que há: "Não achei nenhum barril por aqui. Por perto tem baú (4 m) e porta (5 m)." Já aberto, ele
  não mexe (usar de novo fecharia).
- **O que ele diz que fez, ele fez.** A fala sai depois do fim, com o que o jogo respondeu ("Não consegui abrir o cofre: está
  trancado."). Se demora mais de 2,5 s, antes diz só "Vou tentar...".
- **Menu aberto não gasta o prazo.** O jogo não avisa que está pausado, mas o relógio do mundo para (`game_time_ms`): esse
  tempo não conta (até 10 min no total). Os trabalhos de cavar e buscar do Minecraft usam o prazo próprio deles.

## Planos

Uma tarefa com várias etapas vira um **plano**: uma lista de passos simples (obter, minerar, fabricar, colocar,
procurar, cavar escada, ir até, seguir, entregar, equipar, esperar, falar) que o ModBridge segue em ordem. Ele **pula o
que você já tem** (com uma picareta de pedra na mochila, `!obter ferro 3` vai direto procurar), confere se cada passo deu
certo e, se um falhar, tenta a **reserva** — o "obter" do mod, que faz tudo sozinho. Ele fala ao **começar** ("Vou
fazer: conseguir 3 de ferro — juntar um pouco de madeira, ...") e no **fim** (o que conseguiu, ou por que desistiu);
`!parar` larga o plano. No Studio, a aba **Planos** mostra o plano em andamento, passo a passo.

**Ele planeja de trás para frente.** Pediu ferro e ele não tem nem picareta? Ele pensa: ferro pede picareta de pedra; tenho?
Não, então preciso de pedra e gravetos; tenho? Não, então picareta de madeira, e antes madeira. Cada resposta vira um passo, a
partir do que ele carrega (com a picareta na mochila, vai direto ao ferro), e ele refaz a conta a cada passo com a mochila de
verdade. Vale para minérios, ferramentas, tochas, balde, baú, fornalha... e ele usa a fornalha sozinho.

- **Plano comprido, ele pergunta:** com 5 etapas de trabalho ou mais, ele explica em uma frase ("Pra conseguir 3 de ferro,
  preciso: juntar 3 de madeira, ... Posso ir?"). Responda "sim" ou "não"; sem resposta em 40 segundos, ele vai.
- **Vai até 64 blocos** de você atrás do material, olhando perto primeiro. Sem árvore nesse raio, ele avisa em vez de cavar.
- **Chamou, ele volta:** `!vem` larga o plano e traz ele até você.

- **Receitas prontas** (pasta `Planos/`): `obter_ferro`, `obter_madeira`, `obter_pedra`, `obter_carvao` (rodam pelo nome;
  o `!obter` usa o plano pensado), `fazer_tochas` e `abrigo_noturno` (um buraco curto perto de você, com tocha e a
  entrada fechada com terra). Use com `!plano <receita> [quantidade]`.
- **Receitas editáveis:** cada receita é um arquivo JSON em `Planos/` (passos, `pular_se`, `pronto_quando`, `prazo_s`,
  `alternativas`), aberto no editor do Studio. No nativo vinculado as receitas são só leitura: use **"tornar seu"** para
  editar (apague as linhas `RECEITA-DE-FABRICA` para a sua valer sempre) ou criar as suas (ex.: `Planos/minha_casa.json` vira `!plano minha_casa`). Condições: `tem:ferro>=3`,
  `picareta:pedra` (de pedra ou melhor), `perto_do_dono`, `noite`, `dia`, `vida>=50`, `algum:a;b` (a OU b) e `!a` (não a).

Sem IA, o plano segue sozinho. No **Parceiro com IA**, a IA também monta planos sem receita e confere os planos no
caminho (o nível 4, "refletir"), aprendendo lições.

## Cor

Só o corpo muda de cor: a viseira, as caras e a antena continuam iguais. A cor fica salva no mundo e todo mundo vê a
mesma. Qual cor ele usa, nesta ordem:

1. a opção **Cor do parceiro** (`cor`) no Studio, se não for `auto` — ela manda: o `!cor` responde que a cor se troca
   lá (como o `!nome` com a opção `nome`);
2. a cor que você pediu com `!cor` (só o dono): fica na memória global (o fato `cor`) e vale em **todos os mundos**,
   como o nome. `!cor padrão` volta à cor original (azul) e também fica lembrada; `!cor auto` esquece a pedida;
3. senão, **automática**: cada parceiro tem a sua cor, sempre a mesma (pelo nome dele e pelo dono), e pula as cores que
   outros companheiros do mundo já usam — com dois ou mais parceiros, cada um fica de uma cor.

Ele só troca a cor quando ela muda (ao chegar, a cada recarga do projeto e quando você pede), até desligado. Com um
ModBridge mais antigo no jogo, que não tem as cores, ele avisa uma vez no log e fica com a cor de antes.

## Memória: lugares mudam

Ele lembra **onde achou** cada coisa (o ferro numa caverna, o carvão num paredão; `!lembra` conta). Mas o mundo muda:
alguém minera tudo, as árvores são cortadas. Por isso:

- quando ele volta a um lugar lembrado (ou passa perto, buscando o mesmo recurso) e **não acha mais**, a lembrança é
  **rebaixada**; na segunda vez, ele **esquece** o lugar e anota "Lugares mudam: ... Esqueci esse lugar.";
- achou de novo lá: a lembrança fica fresca outra vez;
- lugares lembrados há mais de **5 dias de jogo** (opção `diasLugares`) perdem peso: ele fala deles por último, com
  "pode ter mudado", e uma falta já basta para esquecê-los.

O jogo conta por onde ele passou no fim de cada busca (o campo `visited`); com um ModBridge mais antigo no jogo, que não
manda isso, ele usa o que der (a busca que não achou nada, a mineração que não viu nada) — nada quebra. No Studio, a
memória fica em **Dados do personagem → Memória** (o fato `achados`).

## Multi-jogo: no Skyrim, a "Companheira sem IA"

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

**Regra de controle:** em cena, diálogo ou queda o jogo segura a companheira (`companion.control_released`, ou
`extra.control = "game"` no estado). Ela **não briga com o jogo**: cancela o que fazia, não manda ordens nem fala
sozinha, ignora os comandos (só registra) e espera o `companion.control_restored` — aí volta a seguir (a ordem
anterior não volta sozinha). Caída (`companion.downed`), ela anota na memória e comenta quando levantar.
**Combate antes de comentário:** os comentários (missão, lugar novo) esperam a luta acabar.

**Memória do personagem:** no Skyrim o "mundo" da memória é o personagem (o GUID do co-save). `location.changed` →
fato `locais` (visitas; lembrança na primeira vez); `quest.updated` → fato `missoes` (lembrança no começo e no fim);
`dialogue.line` → as últimas falas e as escolhas do jogador como lembrança. Ao fechar o host, ela **fica** no mundo
(no Skyrim ela é uma NPC do save; no Minecraft continua sendo dispensado).

Sem equivalente ainda (`TODO(fase-8, skyrim)`): a autonomia de tarefas e o "vem aqui" por blocos são só do Minecraft;
a noite (`IsNight`) depende de o shim mandar a hora (`TODO(fase-8, comum)`).

## Opções

No Studio, painel **Opções** (não precisa mexer no código):

| Opção | Padrão | O que muda |
| --- | --- | --- |
| Nome do parceiro (`nome`) | vazio | vazio = um nome da lista, lembrado entre mundos; preenchido, este nome manda |
| Cor do parceiro (`cor`) | `auto` | `auto` = a cor pedida no chat (lembrada entre mundos) ou, sem ela, uma cor por parceiro, diferente da dos outros; uma cor escolhida aqui manda (o `!cor` não troca) |
| Distância ao seguir (`distanciaSeguir`) | 4,5 | de 2 a 12 blocos |
| Reflexos de combate (`reflexos`) | ligados | o cérebro reativo que reage ao perigo |
| Modo treino dos reflexos (`treinoReflexos`) | desligado | experimenta mais para aprender mais rápido (ainda evita arriscar em perigo crítico) |
| Lugares lembrados envelhecem em (`diasLugares`) | 5 | depois de quantos dias de jogo a lembrança de onde achou um recurso perde peso (de 1 a 365) |
| Jogo (`jogo`) | `auto` | o perfil do jogo: `auto` (pelo jogo da sessão e pelas capacidades), `minecraft` ou `skyrim` (veja [Multi-jogo](#multi-jogo-no-skyrim-a-companheira-sem-ia)) |

## Aprendizado

Os reflexos de combate **aprendem com o que acontece**: levar dano, derrubar um monstro, você se ferir, ele desligar.
Com o tempo ele descobre, por exemplo, que fugir do creeper que está chiando dá mais certo que atacar. No Studio, o
painel **Aprendizado** mostra o que ele aprendeu, as últimas decisões e deixa ajustar (ou zerar). Tudo sem IA; o
aprendizado fica guardado e vale em todos os mundos.

## Precisa de

- **No Skyrim:** o shim da fase 8 (protocolo 1.9: `companion.wait`, `companion.interact`, `companion.abilities`,
  `companion.appearance`, `events.quest`/`dialogue`/`location`). Contra o mock dá para testar tudo (`/mb quest`,
  `/mb dialogue`, `/mb location`, `/mb downed`, `/mb scene`).

- **ModBridge novo no jogo** (protocolo 1.8: `world.blocks` e `companion.dig`) para minerar, obter, procurar, cavar e
  `!vem`; fabricar, colocar, a viseira e o "desligar" vêm do protocolo 1.6.
- Num servidor: a permissão de cavar do companheiro (`companion.dig`, ligada por padrão para o dono).

## Falar com ele pelo microfone

Ligue o microfone na tela **Áudio** do Studio (começa desligado). Com o jogo conectado e o projeto rodando:

- ordens curtas saem na hora, com ou sem o nome, as mesmas do chat (veja
  [Ordens sem comando](#ordens-sem-comando-e-o-que-ele-diz));
- chamado pelo nome, ele responde; conversar exige o parceiro **com IA**;
- as falas do som do jogo (também ligadas na tela Áudio) entram só como contexto. Nenhuma ordem sai delas.

Como funciona e o que não funciona: `docs/AUDIO.md`.

## Ouvir a voz dele

Na tela **Áudio** do Studio, ligue **A companheira fala** (começa desligada; precisa de uma voz criada no motor-llm). O que
ele diz no jogo sai também em voz alta. A emoção sai da situação (brigando, ferido, presente recebido), sempre contida. O código fica em `Compartilhado/PartnerMood.cs`; o guia, em `docs/AUDIO.md`.
