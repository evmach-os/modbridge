# Kit: as peças que servem a todos os jogos

**Requisito:** toda funcionalidade fica no Kit (`bridge/crates/`), pronta para qualquer jogo usar. No conector do jogo
([modbridge-conectores](https://github.com/evmach-os/modbridge-conectores)) só entra o que lê ou muda aquele jogo: endereços, ganchos, nomes e botões.

- Para ligar um jogo novo a tudo isto, siga [CRIAR-CONECTOR.md](CRIAR-CONECTOR.md).
- Para achar os itens, chefes, mapas, animações e funções de um jogo, siga [DESCOBRIR-O-JOGO.md](DESCOBRIR-O-JOGO.md).
- Cada jogo usa só o que quiser. Ter VR, por exemplo, não é obrigatório.
- Uma conta ou regra que serviria a outro jogo nasce no Kit, com teste, sem citar nenhum jogo.
- Uma funcionalidade só está pronta quando a parte comum dela saiu do jogo em que nasceu.

## O que já está no Kit

| Parte | Onde |
| --- | --- |
| Headset, controles, vibração, distância entre os olhos | `mb-vr` |
| Câmera sobre o ombro, andar para onde se aponta, desvio, passos de quem mira andando, atirar e recarregar com um botão | `mb-third-person` |
| VR num jogo que não é em DirectX 12: a sessão do headset aceita as imagens de quem já as entrega em texturas que o 12 enxerga, sem pôr gancho nenhum do 12 no jogo. Em DirectX 11, `service::start_with_vr` liga o monitor e o headset, que se revezam nas imagens; com a vista nos olhos, o HUD vai inteiro para um painel diante da pessoa. Visto no Dark Souls III com o headset simulado, ainda em desenvolvimento | `mb-vr-d3d12` (`Options::feed`, `source`), com `mb-d3d11` (`feed`, `headset`, `service`) |
| Imagem de um jogo DirectX 9 de 32 bits num programa de 64, com DLSS e quadros gerados; o ritmo do jogo sem esperar o monitor; e a janela que volta a cobrir o monitor | `mb-d3d9` (`own_pace`), `mb-image-host` |
| Escolhas que só um jogo tem, na tela Jogar, inclusive teclas que a pessoa troca (`GameChoice.ForKey`), e a que mora numa seção do `vr.toml`, a mesma do painel (`GameChoice.Section`): ele declara em `choices`, no manifesto, e a DLL lê | `DllGameInstaller` (host), `mb-loader` (`choices`) |
| Velocidade do olhar, eixo invertido e mirar com um toque | `mb-third-person` (`look::Taste`, `quick::Toggle`) |
| Inimigos no ritmo de quem anda mirando e desvia | `mb-third-person` (`foes`) |
| Aparar um golpe apertando na hora certa, com descanso depois | `mb-third-person` (`parry`) |
| Movimento e botão direito do mouse num jogo que usa DirectInput | `mb-dinput` |
| Mouse num menu sem ponteiro: o movimento anda de item em item | `mb-third-person` (`menu::Steps`) |
| Instalar, atualizar e remover um jogo que entra por DLL, com a tela dele em Jogar. **O jogo é só um arquivo de dados**, o `manifest.json` ([CONTRACTS](CONTRACTS.md) §28): nome, versões, textos, escolhas, desenho e o que ele sabe fazer | `ConnectorReader`, `ConnectorInstaller` e `DllGameInstaller` (host); os outros jeitos de entrar (`fabric`, `skse`, `none`) seguem `IConnectorGame` |
| Baixar, atualizar e voltar o mod de um jogo, com a soma de cada arquivo conferida e troca que sobrevive a uma queda de luz ([CONTRACTS](CONTRACTS.md) §28.1). O jogo não faz nada para ter isto | `ConnectorCatalog` (host, instaladores), `ConnectorSource`, `ConnectorStore` e `ConnectorUpdater` (`ModBridge.Runtime`); na tela, `js/connectors.js` e `js/connector-rules.js` |
| Baixar arquivos do GitHub com progresso, limite de tamanho e servidor de prova; abrir um zip sem confiar nele; a lista de somas de um pacote | `GitHubFiles`, `SafeZip`, `PackageList` (`ModBridge.Runtime/Updates`), os mesmos da atualização do programa |
| Achar um jogo instalado, só neste computador: Steam, pasta escolhida e executável | `GameFind` (host) |
| O que o programa precisa saber das criaturas e dos blocos de um jogo: só dados, no `conhecimento.json` do conector (`knowledge`), com um mundo de mentira para os testes | `GameKnowledge` (SDK), `ConnectorKnowledge` |
| Reflexos de um companheiro que aprende (o que percebe, o que pode fazer, o que dói), em qualquer jogo com criaturas | `CompanionLearning`, `CompanionReflex` |
| De que lado cada pedido é, num jogo que abre dois links (o do jogador e o do mundo) | `mb-core` (`sides`) |
| Avatares e objetos do Blender num jogo com plugin ESL: a descrição base mora no conector (`install.avatars`) | `AvatarStore`, `SkseInstaller` |
| A tela Personagem: o projeto diz, na seção `character` do manifesto dele, o jogo, as opções e os retratos | `ProjectCharacter`, `character-page.js` |
| Conferir um conector com o código do próprio programa: manifesto, pacote ou catálogo | `host/tools/ModBridge.Conector`, usado pela CI dos conectores |
| Nos testes, um GitHub de mentira neste computador | `LocalServer` (`ModBridge.Runtime.Tests`) |
| Escolher entre VR e monitor, e como se joga em VR, com as mesmas linhas em todos os jogos | `supports.vr` no manifesto, `vrRows` em `games.js`. VR que ainda não está pronto: `supports.vrInProgress` |
| Amigo com o corpo, a roupa ou a skin que ele criou: o adaptador só diz como ler (`body`) e vestir (`dress`), e se falhar vem o corpo de sempre | `mb-coop` (`body`), `CoopPlay` (host, `UseSkin`) |
| Inimigos como estão no mundo de quem hospeda: tranquilos lá, tranquilos aqui; quem viu um amigo no jogo dele o vê lá também; quem já estava morto lá cai aqui, sem pagar, também depois de um descanso que só trouxe de volta os daqui | `mb-coop` (`Someone::alert`, `provoke`), `CoopPlay` (host) |
| Inimigos e chefes iguais nos dois jogos: a cópia anda por onde o de lá anda, dá os mesmos golpes na mesma hora das poses é mantida no lugar dele durante a investida e, quando cambaleia com um golpe daqui, é trazida de volta aos poucos. Vale em volta de quem hospeda e, se o jogo os mantém acordados ali, do corpo do amigo (`Rules::around`) | `mb-coop` (`Rules::mirrored`, `Engine::blow`) |
| O corpo do amigo faz o que o jogo faz com a pessoa sem ser luta (gestos, sentar, portas, pegar item): só o movimento, sem mudar o mundo daqui | `mb-coop` (`Someone::scene`, `Engine::perform`) |
| O corpo do amigo que joga em VR: fica embaixo dos olhos dele, **abaixa com ele** dobrando os joelhos e com os pés no lugar, divide o giro entre pescoço e cabeça, e os braços vão até as mãos, também as duas na arma e o canhoto. O jogo diz onde está cada osso e aplica o giro (`Skeleton`) | `mb-vr-hands` (`puppet`) |
| O corpo do amigo não atravessa parede quando um pacote se perde, e também não fica para trás: escada de mão, muro, janela, queda e corda valem na hora ou em 150 ms; caminho fechado, em 1 s. Não nasce dentro de algo sólido, mas, se a pessoa está 2 s seguidos onde aqui parece sólido (móvel em outra posição, elevador, vão estreito), o corpo vai para lá. O jogo só responde o que é sólido (`Ground`) | `mb-coop` (`spot::Shown`), sozinho |
| Quem está lutando, no jogo que não diz: quem perdeu vida há pouco, e a pessoa, se for perto dela | `mb-coop` (`Fights`) |
| Os controles e a câmera de quem assiste um amigo: o analógico sem salto ao sair do meio, e os eixos da câmera | `mb-coop` (`Gaze::read`, `View::axes`) |
| Ordens a um personagem (ir a um lugar, seguir, atacar, encarar): para onde ele vai, quando golpeia, e desistir se travar. O jogo move o corpo e golpeia | `mb-shim` (`errand`) |
| O que só pode rodar dentro de um quadro do jogo: a fila, com prazo, e um erro nosso que não o derruba. O gancho é do jogo | `mb-loader` (`frame`) |
| Uma tecla, só com o jogo na frente | `mb-loader` (`keys`) |
| Só para testes: medir quadros e ganchos por uns segundos, saber quem chamou uma função ou grava num endereço, e uma memória de mentira | `mb-loader` (`cost::measure`, `who`, `fake`) |
| Só para testes: em que trecho do quadro foi o tempo, nos quadros que passaram de um limite e na média; diz também se a thread trabalhou ou ficou parada | `mb-loader` (`laps`), com a variável `MODBRIDGE_PROVA_TRECHOS=3000` (em microssegundos) |
| Gravar um arquivo inteiro sem parar o quadro: outra thread troca o arquivo de uma vez, na ordem dos pedidos, e de vários para o mesmo só o último conta. O que espera quando o jogo fecha ainda é gravado | `mb-loader` (`later`) |
| O registro `modbridge.log`, sem parar o quadro: numa DLL dentro do jogo, `FileLog::open(...).in_background()`. Outra thread grava, na ordem; a linha já está gravada quando a chamada volta, salvo com o disco parado. `last_line` na queda; `append_later` para outro arquivo | `mb-loader` (`filelog`) |
| O registro detalhado, ligado pela pessoa em Jogar › Registro ou Ajustes › Diagnóstico, para todos os jogos e até com um aberto. Quem usa `in_background()` e o `mb-shim` já o segue sem mais nada: entram os pedidos, as respostas e os avisos da conversa com o programa, a conta das poses, e onde o jogo falhou, com quem chamava quem; da imagem, a cada 20 s, os quadros do jogo e os gerados, e o que o FSR 2 do jogo entrega. O que é do jogo se conta com `log.detail(\|\| ...)`, que desligado não custa nada. Nomes, endereços e convites não entram (`plain`) | `mb-detail`, `mb-loader` (`filelog`, `fault`), `mb-shim` (`log`, `link`), `LogDetail` (host) |
| Dois corpos presos num golpe só (pelas costas, contra-ataque, inimigo que agarra): o jogo da pessoa envolvida decide, e o outro prende os mesmos dois. O adaptador só lê e manda prender, e diz quem é o outro no número que ele tem nos dois jogos (`who`) | `mb-coop` (`Grab`) |
| Portas que se fecham sozinhas atrás de quem passa: **um jogo só decide cada uma**, aquele em que ela se abriu; os outros a abrem para o mesmo lado e a fecham quando ele diz. O corpo de um amigo perto dela não abre nada. O jogo só lê e move a porta. A trancada aqui nunca se abre por causa de um amigo nem é dita como aberta (`Seen::locked`), a que o jogo fecha sempre deixa de ser pedida depois de três vezes, e a que um inimigo ou uma cena abriu não conta como aberta por uma pessoa | `mb-coop` (`doors`) |
| Portões que se abrem uma vez para uma área nova: aberto por uma pessoa, fica aberto para a sala inteira, também para quem chega depois de o do amigo se fechar. Só se fecha se a história o trancar. Diz também para que lado o amigo o abriu, para o daqui fazer o mesmo movimento. O jogo só lê, move e segura o portão | `mb-coop` (`doors::Stays`) |
| Destrancar uma passagem para todos: a sala lê as regras de cada tranca e divide toda marca que só destranca, seja de que peça for. A que também tranca fica de fora. A marca que chega antes de a porta existir espera por ela, e a chave de cada um continua com ele | `mb-coop` (`locks`) |
| O que uma pessoa só diz quando muda (movimento pedido, cena pequena, arma na mão): ela repete a cada segundo, e quem recebe guarda e dá ao corpo que nasce, renasce ou volta à sala, sem recomeçar nada. O jogo não faz nada | `mb-coop` (`state`) |
| O agarrão de um amigo do começo ao fim (quando pedir ao jogo, até quando insistir, quando soltar) e a volta sem salto do corpo e do inimigo ao que a sala diz | `mb-coop` (`Holding`, `Back`, `Twin::taken`, `Twin::staggers`) |
| Um veículo com dois ou mais dentro (barco, vagonete, moto de água, gôndola): quem entrou primeiro dirige, e o próximo assume sozinho se ele sair ou cair; o veículo dos outros segue o dele sem salto, e o lugar de cada um vai em relação a ele. O jogo só lê o veículo, o move e diz onde fica cada banco. Num trilho, onde ele anda sozinho, o de trás alcança o outro aos poucos, sem saltar trecho nenhum (`ride::catch_up`). Quem joga aqui e está num veículo diz isso (`Someone::rides`): a sala não o tira do lugar | `mb-coop` (`ride`) |
| A peça que só uma pessoa usa de cada vez (canhão, metralhadora fixa): enquanto um amigo está nela, o botão dela não vale nos outros jogos, e volta a valer se ele sai, cai ou perde a conexão. A que um inimigo de quem hospeda usa também fica presa nos outros. O jogo só diz quem usa cada uma, prende e solta | `mb-coop` (`busy`) |
| Inimigos em volta de um amigo longe, num jogo que move tudo o que está carregado: `Rules::around = f32::INFINITY`, e quem hospeda mantém carregadas as áreas dos amigos (`is_host`). O inimigo segue o de lá de qualquer distância, e nasce aqui mesmo longe da pessoa, como um chefe num lago | `mb-coop`, `CoopPlay.Notes` (host) |
| O movimento que só uma peça do cenário tem (subir uma escada, saltar uma janela), no corpo de um amigo, mesmo com quem joga aqui longe dela: o jogo diz os recursos das peças perto dele. O que alguém empresta só durante um golpe (chutar um inimigo) usa sempre o mesmo número, então o amigo diz também de que arquivo ele é | `mb-re-types` (`layers`, `Banks::scene`, `beat::file`) |
| O que o corpo do amigo faz por nome (beber, subir uma escada, um item): o jogo que dá nome aos movimentos só diz o que ouviu e o repete, sem lista de animações; vale também para o susto de um inimigo aparado | `mb-coop` (`Deed`, `Deeds`, `nearest`) |
| Quem morreu e assiste um amigo longe: a sala mede as distâncias a partir de quem é assistido, e o jogo só precisa mostrar o mapa em volta dele | `mb-coop` (`Room::watched`), sozinho |
| O mundo que quem morreu vê ao lado do amigo, igual ao de quem joga ali: os móveis de dentro das casas, a luz e o som do lugar. Muitos jogos escolhem isso pela câmera deles, e não pela imagem mostrada; então, enquanto se assiste, a câmera do jogo fica com o amigo, sem acionar história, inimigos nem itens, e volta sozinha. O adaptador só a segura e a solta | `mb-coop` (`Stand`), `mb-re4-dll` (`coop/stand.rs`) |
| As áreas em volta de quem se assiste, carregadas como se a pessoa estivesse lá: a mesma lista que o jogo usaria para ela, sem repetir o que já está ligado, e devolvidas ao jogo no fim | `mb-coop` (`Club::beside`, `around`, `around_changes`, `Pieces`) |
| O corpo do amigo volta de um mapa que demora a carregar já com a aparência dele | `mb-coop`, sozinho |
| O amigo e o inimigo postos no lugar certo quadro a quadro, num jogo que deixa mover o corpo direto; sem isso, eles andam pelo jogo | `mb-coop` (`Rules::guided`, `Engine::guide`) |
| O corpo de um amigo que anda pelo jogo atrás dele: corre e dispara junto (`Way::sprint`), é trazido aos poucos quando sobra diferença (`nudge`) e só salta em teleporte, queda, elevador ou preso | `mb-coop` (`chase`), sozinho |
| A hora de mandar as poses, a cada 20 ms, sem o passo do laço virar 16 ou 32; quanto o laço pode dormir | `mb-coop-pose` (`Beat`), `Coop::rest` |
| Como a partida foi, no `bridge.log`: ping, oscilação, perda, distância do amigo e saltos com o motivo, só quando muda, sem nome nem endereço | `mb-coop` (`quality`), `mb-server` (`quality`) |
| Quanto tempo cada gancho nosso gasta: nos testes, um por um; no jogo de quem joga, a soma do quadro e o mais caro, para o registro dos quadros lentos | `mb-loader` (`cost::measure`, `cost::keep`, `cost::spent`) |
| Registro dos quadros lentos, de 16 ms ou mais: os 10 piores de cada minuto e a conta de todos, num CSV por dia, sem gravar nada dentro do jogo. A DLL chama `RING.frame` no começo do quadro e `Session::report_frames` ao ligar | `mb-measure` (`ring`, `batch`, `slow`), `mb-shim` (`frames`), bridge (`measure::log`) |
| 1% low, 0,1% low, p99,9, pior e as duas metas (0,1% low abaixo de 16 ms; 99,9% abaixo de 20 ms) de uma lista de quadros | `mb-measure` (`tail::Tail`) |
| Quanto o ModBridge, o conector e o jogo gastam (processador, memória, placa, resposta), de fora, em qualquer jogo: `modbridge medir` e a tela Desempenho | bridge (`measure`), host (`PerformanceMeter`) |
| Só para teste: prende o jogo numa cópia dos saves e das opções; toda gravação fora dela é recusada e anotada. O jogo só segue se a DLL provar o desvio | `mb-loader` (`confine`) |
| Vigia: se o jogo ficar 10 s sem fazer quadros, o registro diz onde cada thread parou; o jogo só informa a contagem de quadros (64 bits) | `mb-loader` (`hang::watch`) |
| Gravar na memória do jogo sem custo por região (0,2 µs; o `WriteProcessMemory` levava até 4 ms num jogo com regiões grandes) | `mb-loader` (`memory`) |
| Posições dos amigos: o relógio de cada um, o deslize entre duas poses e o que fazer quando uma falta | `mb-coop-pose` |
| Amigo em VR: a cabeça e as mãos dele entram e saem aos poucos por cima da animação; a mão que o headset perdeu volta de onde estava. O jogo preenche `Someone::body` e recebe o mesmo, já deslizado, em `Engine::guide`; `None` = joga no monitor | `mb-coop-pose` (`Ease`), `mb-coop` (`Someone::body`) |
| A sala de co-op dentro da sessão de um jogo que entra por DLL: guarda tudo entre os quadros e entrega respostas, avisos e poses na hora certa | `mb-coop` (`club::Club`) |
| Onde pôr alguém que chega: ao lado de quem hospeda, sem parede, carro, beirada, inimigo ou outro jogador. O jogo só diz onde uma linha reta bate (`Ground`); quem pergunta a cada quadro usa `Slowly`, que reparte as linhas | `mb-coop` (`spot`) |
| Quem se afasta de quem hospeda: ninguém é puxado por ir longe. A 70 m, por 5 s, a sala avisa uma vez e oferece a volta por um botão segurado; quem leva é o mesmo "Ir até o host" da tela. Só vai sozinho quem entrou na sala, morreu, trocou de capítulo, ou foi parar dentro do cenário ou fora do mapa. Mudar de área, voltar de um carregamento ou andar até um lugar apertado não leva ninguém. Cada vez que a sala leva alguém, o motivo vai para o registro. O jogo diz o botão (`Engine::calling` e `call_button`) | `mb-coop` (`call`, `Room::gather`) |
| Ir a um lugar que o jogo ainda não carregou: a sala pede o lugar (`Engine::fetch`) com a pessoa parada onde está, e ela só vai quando houver chão lá. Se em 6 s não carregar, ela fica onde estava e recebe um aviso. Se um salto a deixar caindo sem chão embaixo, ela volta na hora para onde estava, com o mesmo aviso. Onde o amigo está de verdade, mesmo com o corpo daqui parado à espera: `Club::whereabouts` | `mb-coop` (`Room::gather`, `loaded`) |
| Aparências prontas que o jogo oferece (os policiais do Resident Evil 4, por exemplo): o host distribui sem repetir enquanto houver uma livre, e cada um pode trocar | `LookRules`, `CoopPlay.Looks` (host) |
| Um corpo que o jogo termina de criar depois do prazo não vai para o pedido seguinte: serve a quem o pediu de novo, ou sai do jogo | `mb-coop`, sozinho |
| Item que o jogo só entrega uma vez: um para cada jogador da sala, sem repetir. O adaptador lê quais já foram recebidos e entrega os que `Coop::items` devolve | `mb-coop` (`progress`) |
| Quem entra recebe o progresso que o host já tinha, sem perder o próprio: o jogo declara `host_base`. As portas de uma área que o jogo do host só carrega depois também chegam | `CoopPlay.Progress` (host) |
| Dano de quem entrou na sala: aparece na hora no jogo dele, vale de perto e de longe, e só volta se quem hospeda não o contar. Quem cai no jogo dele cai no de quem hospeda, sem sobrar um resto de vida pelo arredondamento | `mb-coop` (`hits`, `impose`), `HitRules` (host) |
| Inimigos mais resistentes com mais gente na sala, pela categoria de cada um, de fraco a chefe (`Rank`; o host muda): uma vez cada um, também os que nascem depois, com a volta ao original no fim. O jogo que tem a própria conta para mais gente a oferece como mecânica nativa (`native`). O adaptador marca `Someone::foe` e `Someone::boss`, e escreve a vida em `toughen` (sem mandar para o save), ou responde a `balance`. Num jogo que refaz a vida cheia sozinho, ele diz `grows` e põe na conta do jogo o que `Coop::health` dá | `mb-coop` (`Terms`), `CoopPlay.Terms` (host) |
| Todos jogam na dificuldade de quem hospeda, e o save de cada um guarda a sua. O adaptador diz a dele (`Engine::difficulty`) e joga na outra (`play_at`) | `mb-coop` (`Terms`), `CoopPlay.Terms` (host) |
| Um valor do jogo que vale outro enquanto a sala está aberta sem ir para o save: em volta de cada função que grava, carrega ou anota, volta o da pessoa | `mb-coop` (`Swap`) |
| O que vale derrotar um inimigo, uma vez para cada um que lutou: o adaptador segura o que o jogo daria (`earned`) e entrega `Out::rewards` | `mb-coop` (`bounty`) |
| A baixa de um inimigo, uma vez em cada jogo, mate quem matar: a morte que vem da sala conta pela função do próprio jogo, dentro de `set_health` e `add_health`; a sala diz quando ela não é nova (`Engine::uncounted`): mensagem repetida, área recarregada, morto antes de os dois se encontrarem | `mb-coop` (`defeats`) |
| O mesmo, num jogo que não diz por quem pagou: a sala acha quem acabou de cair e valia aquilo | `mb-coop` (`earned_by_the_fallen`) |
| Quem morre espera e assiste um amigo por uma câmera atrás dele; volta quando um vivo descansa, ou quando todos morrem, onde o host nascer. O adaptador só segura a volta, move a câmera, diz onde a pessoa descansou e a faz nascer num lugar (`hold`, `watch`, `resting`, `release`), e declara `respawn` | `mb-coop` (`fallen`), `CoopPlay.Respawn` e `RespawnRules` (host) |
| O tiro de um amigo: cada bala vira um tiro só, contado pela munição da arma dele, e nenhum se perde no caminho | `mb-coop` (`Gun`) |
| O inimigo sente o golpe de um amigo, sem ficar preso apanhando | `mb-coop` (`Hurt`) |
| **A luta dos inimigos no co-op, inteira:** quem cada um ataca, a vez de cada golpe, o que notou, o estado e aonde ir, na mecânica e na dificuldade da sala. O conector conta os inimigos (`Foe`) e as pessoas (`Prey`) e aplica a `Order` que volta. `step` para o jogo que só conhece um jogador; `lead` para o que já nota todos por igual. As quatro linhas seguintes são as partes dela, e não se usam soltas | `mb-coop` (`hunt::Hunt`) |
| De quem cada inimigo vai atrás, por importância: perto, dano recente, quem está na frente, quem se cura, e a vez de quem espera na luta, sem ficar trocando. Só o jogo de quem hospeda decide, e cada tipo tem os seus pesos. Só é alvo quem ele viu ou quem o feriu, e contam quem foi visto primeiro, a armadura, estar ferido e estar sozinho | `mb-coop` (`Aims`) |
| O que cada inimigo sabe de cada pessoa: não notou, desconfia ou viu. Conta distância, campo de visão, parede (o jogo responde) e estar agachado; barulho e aviso de outro inimigo só fazem desconfiar; quem some é procurado onde estava (`searches`) e depois esquecido | `mb-coop` (`Senses`, `Nature`) |
| O tipo de cada inimigo (comum, bruto, caçador, atirador, guarda, perseguidor, cego, bicho), a categoria (de fraco a chefe) e o que cada um faz. O conector só tem a lista, `dados/tipos.csv`; na coluna `sabe` fica quem, começada a luta, sabe de todos (chefes e cercos) | `mb-coop` (`Breed`, `Breeds`) |
| A vez de atacar: quantos atacam a mesma pessoa ao mesmo tempo, pela categoria, e quanto cada um demora a decidir. Golpe começado não é interrompido | `mb-coop` (`Strikes`) |
| O dano a mais que cada categoria dá, com mais gente na sala (`Coop::harm`) | `mb-coop` (`ByRank`) |
| O que cada inimigo está fazendo (normal, alerta, atacando, procurando, fugindo) e aonde ir: quem perde a pessoa vai ao último lugar em que a viu, anda em volta e se cansa; o perseguidor (`Nature::CHASER`) não se cansa. Só foge quem tem `flees_below` | `mb-coop` (`Moods`) |
| As escolhas da sala para a luta: a mecânica dos inimigos (ModBridge, simples ou a nativa do jogo) e normal ou difícil. O adaptador chama `Hunt::obey(coop.fight())`, e o descanso do susto vem de `Hunt::rest` | `mb-coop` (`FightRules`, `Hurt::may_for`), `CoopOptions` (host) |
| De que lado cada grupo está: amigo, neutro ou inimigo de cada pessoa, pelos pontos dela; grupos que brigam entre si ou cada um por si. Ainda sem jogo que use | `mb-coop` (`Sides`) |
| Movimento preso a um ponto do mundo (escada, alavanca, baú, fogueira): o corpo do amigo vai ao mesmo lugar e à mesma direção antes de o repetir, e de novo enquanto o jogo dele ainda o leva ao ponto. O adaptador só marca `Someone::fixed` e cumpre `Engine::place` | `mb-coop` (`anchor`) |
| Mapas vizinhos que o jogo mantém carregados juntos valem como um só: passar o portão não tira os amigos nem solta os inimigos. O adaptador diz quais são em `Engine::worlds` e em `extra["worlds"]` da pessoa, e o mapa de cada inimigo no `world` dele | `mb-coop` (`room`), `RegionRules.Sees` (host) |
| Depois de uma queda da rede, quem volta recebe a lista dos inimigos que existem, solta os que saíram e liga cada um uma vez só | `OnlyNote` (host), `mb-coop` (`bound_to`) |
| O convidado só vê os inimigos que existem no jogo de quem hospeda: quando some, quando volta, quem nunca some, a queda da rede, o que um gatilho do convidado faz nascer e quem hospeda morto enquanto o amigo avança. O adaptador diz os lugares carregados (`Engine::places`, `place_of`), quem poupar (`spares`, `sees`), esconde e devolve (`veil`) e faz nascer pelo mapa (`summon`), diz de onde cada um nasceu (`birth`, `stands`, no tipo `Nest`: lugar, giro e um texto só do jogo; quem recebe confere mapa e chão), e declara `confirmed` | `mb-coop` (`veil`), `CoopPlay.Confirmed` (host) |
| O inimigo que espera num armário, atrás de uma porta ou num monte sai nos dois jogos quando qualquer um chega perto, e a morte dele ali vale nos dois. O adaptador diz quem uma peça segura (`Someone::waits`, `extra["waiting"]`) e o solta pelo caminho do jogo (`Engine::rouse`) | `mb-coop` (`wake`, `veil`), `CoopPlay.Confirmed` (host) |
| O inimigo que sobra no jogo do convidado, longe dele, sai do mundo pelo caminho do próprio jogo, sem morrer, e volta com a mesma vida quando quem hospeda o anuncia. Todos voltam no fim da sala, na queda da rede e antes de um save. O adaptador diz se dá para tirar aquele (`Engine::retire`); quando não dá, ele só fica escondido | `mb-coop` (`veil`) |
| O corpo daqui de um inimigo dividido: segue o de quem hospeda, e volta a ser do jogo quando a sala o solta. Longe do lugar de lá, `Twin::strays` diz quando o adaptador deve levá-lo de uma vez | `mb-coop` (`Twin`) |
| A luta de um inimigo com um convidado, num jogo só: quem hospeda empresta o inimigo ao jogo desse convidado e o segue. Só um o tem de cada vez, e sem notícia por 500 ms ele volta. O adaptador responde `Engine::fights` e obedece a `Engine::lead`. Com os dois batendo nele, a troca espera 2 s e o fim do golpe, que o adaptador diz em `Someone::attacking` e em `Twin::strikes`; queda, morte e agarrão continuam na hora | `mb-coop` (`loan`, `Led`, `Twin::fights`) |
| O golpe copiado acerta na mesma hora: a pose leva em que ponto o movimento está e quanto ele anda, e a cópia acelera, freia ou pula (`Tempo::fix`). No jogo que não aceita a velocidade que se põe, quem anda é o quadro, aos poucos, e de uma vez quando o movimento muda de tamanho (`Tempo::nudge`) | `mb-coop` (`tempo`, `Someone::phase`, `Engine::tempo`) |
| Progresso em seis formas (marca, etapa, entrega, escolha, valor, grupo) para qualquer jogo: o adaptador publica a lista inteira em `Engine::lines` e grava em `Engine::write`. Descobrir o que mudou, conferir o que veio de fora, a ordem, os conflitos, a releitura e a quarentena são daqui. Um jogo que só tem `Engine::marks` continua igual | `mb-coop` (`campaign`: `Line`, `Now`, `Write`), `ProgressBook`, `ValueBook` (host); contrato em CONTRACTS §26.8 |
| Uma cena da história começa quando todos chegam a ela, ou depois de um minuto. O adaptador a segura e põe `Line::together` em `Some(true)`; solta no `To::Begin` e no fim da sala. Se a pessoa veste a roupa de outro personagem (`Scenes::wears`), a cena também espera até 2 s para ela vestir a dela (`undresses`), e nela aparece quem é da história. Exemplo: `coop/scenes.rs` do Resident Evil 4 | `mb-coop` (`campaign`), `Gathering`, `CoopPlay.Progress.Together` (host) |
| A sala continua no outro dia de onde parou, compara as campanhas ao entrar e deixa escolher entre avançar juntos e só ajudar o host (menos onde o jogo declara `host_base`). A tela da sala mostra a comparação, as cenas em espera, os valores, o grupo e o que falta no save | `CampaignFile`, `CoopPlay.Progress.Campaign`, `CoopOptions.Advance` (host); `coop-rules.js` e `coop.js` (tela) |
| O aliado que o jogo dá a quem joga (quem se protege, ou quem luta ao lado): um só na sala, o de quem hospeda, com o estado dele, e todos dão ordens. Caído, fica no chão em todos, e quem o socorrer o levanta em todos. O adaptador responde `Engine::allies`, cumpre `order` e `lay`, marca o personagem com `ally` e declara `allies` em `coop.puppet`. Sentado num veículo (`Ally::aboard`), o dos outros jogos se senta também (`Engine::board`) | `mb-coop` (`ally`), `CoopPlay.Ally` (host) |
| Marcas que o jogo só sabe dizer quando estão ligadas, como as da história: são milhares, e só as que ligam com a sala aberta viram novidade; `lose` esquece as que deixaram de valer | `mb-coop` (`Told`) |
| Avisos do co-op em dois níveis, para qualquer jogo: os importantes (queda, morte, chefe, pedido, recusa) aparecem sempre; os informativos (item, porta, descanso) a pessoa pode desligar no jogo, e ficam na tela da sala | `CoopPlay` (host, `SayAsync` e `InformAsync`) |
| O aviso do que um amigo fez diz a ação e como ela ficou no mundo da pessoa ("Ana abriu uma porta. Está aberta no seu mundo também."): o jogo só responde `Engine::act` com o tipo e o nome | `mb-coop` (`Act`), `DeedWords` (host) |
| O que vai e volta no mundo, como elevador e ponte que gira: o último que mexe vale para todos, sem eco. O adaptador só diz de que lado está cada um (`Engine::switches`) e muda (`switch`) | `mb-coop` (`switches`), `CoopPlay` (host, `DoorNote`) |
| Quem o jogo chama só para um da sala, como um invasor: aparece no de todos, também para quem chega depois, e some de todos quando vai embora. O adaptador diz quem está aqui (`Engine::comers`) e o traz ou o manda embora (`switch`) | `mb-coop` (`comers`), `CoopPlay` (host, `DoorNote`) |
| Visuais guardados: a pessoa guarda como o personagem dela está e aparece assim para os amigos com qualquer outro do mesmo jogo. Serve a todo jogo que conta o corpo (`coop.body`) | `SkinShelf` (host), tela Jogar com amigos |
| Perguntar ao jogo por milhares de coisas carregadas (portas, caixas, barcos) sem atrasar um quadro: cada quadro lê por um tempo certo, quem chegou é lido primeiro e quem saiu some na hora. Quem usa um endereço confere antes, no mesmo quadro, que ele ainda é de quem era | `mb-coop` (`turns::Roster`, `turns::spent`) |
| Feito que acontece tanto que não se avisa, como uma caixa quebrada: a marca vai sem nome | `mb-coop` (`Mark::name` vazio), `CoopPlay` (host) |
| A sala inteira no mesmo capítulo: quem entra vai para o de quem hospeda, mesmo que esteja adiante, e quando um avança os outros vão junto; quem já ia chegar sozinho não é empurrado. O adaptador diz o capítulo e pede a troca ao jogo | `mb-coop` (`Chapter`) |
| Quem hospeda leva a sala de volta a um capítulo, pela tela. O adaptador lista os capítulos com `Act::Back` (ligado = dá para voltar agora) e recebe o pedido como o de uma marca; a volta começa uma vez nova da história, e o que é da anterior não vale mais. Isso não é progresso: nunca vai aos amigos | `mb-coop` (`Chapter::go_back`, `chapter_at`), `CoopPlay.Returns` (host) |
| A lista dos amigos na tela, com nome e vida, no monitor e em VR; some quando a sala acaba. No monitor não há caixa: nome, barra fina e uma sombra leve, que se apagam com a vida cheia e nada de novo por 5 segundos. Os avisos têm um fundo translúcido. O mesmo aviso dito de novo não empilha: ganha o tempo inteiro. Numa cena ou no carregamento, o adaptador chama `notice::hold`: nada nosso aparece, e os avisos novos esperam. Dos que estavam na tela, volta só o que não deu tempo de ler, e `notice::unsay` tira um que já não vale. A mistura é na placa, em DirectX 11 e 12, sem mudar o que o jogo deixou ligado. O que demora é preparado fora da thread do jogo (`notice::Order`); se falhar, a imagem segue sem os avisos e o motivo vai uma vez para o log (`notice::cannot`). A vida também pode ir em cima da cabeça de cada amigo (`notice::place`, `notice::bodies`), por escolha da pessoa: em DirectX 11, com a câmera e os corpos de `feed::Options`; em DirectX 12 e em VR ainda não | `mb-coop` (`Club::mates`, `mates_bodies`), `mb-vr-d3d12` (`notice::mates`, `notice::say`, `notice::hold`, `aviso.hlsl`, `sheet`), `mb-d3d11` (`notice`) |
| Internet simulada entre dois jogadores, para os testes: atraso, oscilação, perda e engasgos. O amigo de mentira (`bridge-app/examples/amigo.rs`) já usa 75 ms de ping. Entre um host de verdade e um convidado: `examples/fio.rs CONVITE PING`, que devolve o convite a usar | `mb-peer` (`Rough`, `examples/fio.rs`) |
| Repetir uma partida sem o jogo: a fita guarda tudo o que o jogo disse à sala, e o código de agora a repete e diz o que faria diferente. Não reage ao que muda, e não leva imagem, física nem o chão. Hoje só a DLL do Resident Evil 4 remake a grava | `mb-coop` (`tape`, `Coop::record`, `examples/fita.rs`) |
| Opcional, para trabalho muito grande: a lista única de cada item, com peso, situação (falta fazer, feito, recusado, corrigido, provado) e quantas vezes já foi recusado, e o caminho dele até o jogo: teste passando, roteiro que confere a situação, versão só; a causa de um erro só vale com um teste que falha antes e passa depois (regra 8 do `AGENTS.md`) | `tools/abertura.py` |
| Criar um corpo não para a sala: enquanto o jogo leva segundos para fazer um, golpes e vidas continuam passando nos dois sentidos | `CoopPlay.Births` (host) |
| Convidar um amigo pela Steam, e entrar sozinho na sala ao aceitar, com o jogo aberto ou fechado: a DLL chama `mb_steam::start` antes de ligar o Game Link, e nada mais. Só em jogo de 64 bits da Steam | `mb-steam`, `mb-shim` (`invite`), `InviteDesk` (host) |
| A sala no menu dentro do jogo: quem está e o ping, convidar, copiar o convite, responder a quem pede, sair. A DLL chama `mb_menu::link::serve` antes de ligar o Game Link, e nada mais. O convite nunca vai ao jogo | `mb-menu` (`link`), `mb-shim` (`menu`), `MenuDesk` (host) |
| Só para teste: apertar as teclas do menu num jogo aberto, sem tocar no teclado do computador: `MODBRIDGE_TECLAS` diz um arquivo com `espera_ms tecla segura_ms` por linha. Só na DLL de depuração | `mb-menu` (`keys`) |
| Só para teste: o jogo não consegue gravar conquista nem estatística na conta da Steam. A DLL de teste é compilada com `--features trava-conquistas` e chama `no_prizes::start` ao entrar; a linha "trava de conquistas ligada" no registro confirma, e sem ela o teste não segue. A versão entregue nunca leva a opção | `mb-steam` (`no_prizes`) |
| Só para teste: o jogo que cai não abre o relator de erros dele (que junta dados do computador da pessoa), e um despejo mínimo fica em `quedas`, na pasta do ModBridge; o jogo informa o nome do programa e onde vem o endereço da exceção. A versão entregue nunca chama | `mb-loader` (`crash::instead_of`) |
| Sala que existe com o jogo fechado, e cada um entra na partida sozinho quando carrega o mundo; fechar o jogo não a derruba, e o pedido para entrar aparece também dentro do jogo. O manifesto do jogo só diz `supports.coop` | `CoopLobby` (host) |
| Convidar por link quem está em outra casa, sem conta: ligação direta (IPv4 e IPv6), servidor de passagem de reserva e troca de caminho com a sala aberta; a perda dos últimos pacotes, o motivo quando não há caminho e um diagnóstico sem dado pessoal | `mb-peer` (`reach`, `relay`), `ModBridge.Coop.Meeting` (host) |
| Ver se há versão nova, baixar, conferir e trocar o ModBridge, com volta; e atualizar num clique os mods de todos os jogos. Um jogo com instalador já entra, sem código novo | `ModBridge.Runtime.Updates`, `UpdateStudioService`, `RuntimeService.Updates` (host) |
| Abrir o ModBridge por um endereço `modbridge://`, só para o usuário atual | `LinkProtocol` (host) |
| A DLL que o jogo carrega sozinho no lugar de uma do Windows, e que abre a do conector | `mb-proxy` |
| Reconhecer a versão de um executável que diz sempre a mesma | `ExecutableStamp` (host) |
| Imagem no headset, tela grande, painel, conforto, atalhos, centralizar ao entrar no mundo | `mb-vr-d3d12` |
| Segundo olho a partir da profundidade (modo desempenho). O que está perto é corpo ou cenário conforme a marca de personagem do jogo (`TakenDepth::marked`; em DirectX 11 ela vem de `feed::Marks`); sem marca, vale a distância. A fita de testes (`tape`) grava o que entra na conta, e `MB_VR_FITA` a refaz sem o jogo | `mb-vr-d3d12` (`rebuild`, `tape`) |
| Reprojeção: quadros gerados pelo ModBridge, na fila de cálculo da placa, sem parar o desenho do jogo | `mb-vr-d3d12` (`ahead`, `pace`) |
| XeSS-FG e XeLL, da Intel: quadros gerados em qualquer placa com Shader Model 6.4, no monitor | `mb-xess`; encaixe em `mb-vr-d3d12` (`intel`) |
| Geração de quadros da NVIDIA (o modelo dela, chamado pelo ModBridge), um gerador por olho, sem a do jogo | `mb-dlss` (`middle`), `mb-vr-d3d12` (`halfway`) |
| DLSS do ModBridge num jogo de DirectX 12 que só traz o FSR 2: lê cor, profundidade e movimento, entra no lugar dele e corrige o movimento de cada olho. Acha os programas do FSR 2 também quando o jogo os tira do cache dele, da segunda vez que abre em diante | `mb-fsr2` |
| DLSS do ModBridge, com Ray Reconstruction, um histórico por olho e nitidez ajustável, em DirectX 11 e 12 | `mb-dlss` |
| Soltar só depois de a placa terminar o que foi gravado numa lista do jogo, sem conhecer a fila e sem esperar: vale a hora em que o jogo limpa a memória daquela lista e, sem isso à vista, um número que a própria placa escreve. Para texturas, descritores, programas e o DLSS, em DirectX 12 | `mb-dlss` (`later`), usado por `mb-fsr2` e `mb-vr-d3d12` (`keep`) |
| Uma vaga por vista quando o jogo desenha a cena e, por exemplo, um modelo de menu no mesmo quadro: histórico, texturas e câmera de cada uma, sem recriar nada a cada troca | `mb-dlss` (`seats`), usado por `mb-fsr2` |
| O menu do ModBridge dentro do jogo e a tecla dele, no monitor e em VR: toque abre, 3 s trocam entre os dois, letra com ela faz o atalho. Configuração do mod, Sala co-op, Configuração de vídeo e Conforto em VR, com as mesmas linhas no painel do headset, que abre segurando o botão de menu por 1 s e soltando; o que o jogo não tem, a placa não aceita ou falta baixar não aparece (`card`, `settings::limit`). Na primeira página, à direita, só um estado ou um atalho; a explicação de cada linha é uma frase curta embaixo, e um teste falha se ela não couber em algum jogo. A opção tem o mesmo nome na tela Jogar. As escolhas do jogo saem do `manifest.json` (`settings::of_manifest`) e vão para o `vr.toml` | `mb-menu`; quem desenha: `mb-vr-d3d12` (DirectX 12 e headset), `mb-d3d11`, `mb-d3d9` (`menu::draw`) |
| Calar o teclado, o mouse e o controle para o jogo enquanto algo nosso está aberto, com prazo: se a nossa thread parar, tudo volta sozinho em meio segundo. Shift+Tab passa sempre | `mb-loader` (`quiet`), `mb-dinput` |
| Conviver com a sobreposição da Steam (e outras): os ganchos do `Present` ficam dentro das funções, uma vez só, e nunca na tabela da swapchain. Aberta, a nossa saída com os quadros gerados sai da frente dela, sem ser desmontada, e volta quando ela fecha. Fechada, o que ela e outros programas desenham na imagem do jogo (contador de quadros, aviso de convite) vai por cima de todas as nossas, também das geradas; por enquanto só em DirectX 12 | `mb-vr-d3d12` (`hooks`, `flat`, `guest`), `mb-menu` (`store`), `mb-loader` (`InlineHook::install`); teste com uma de mentira em `tests/tela/steam.rs` |
| No menu, com os quadros gerados ligados: quadros do jogo / total com os gerados, e o tempo de resposta; e o aviso quando nenhum é gerado. Quem põe a imagem na tela conta (`shown`, `answered`) | `mb-menu` (`pace`) |
| Painel de desempenho por cima do jogo, no monitor e em VR (F8 + S, `[panel] level`): poucas, média ou muitas informações. O que não dá para medir não aparece. Quem apresenta conta as imagens (`frame`) e liga com `Image.panel` | `mb-menu` (`perf`, `draw::panel`) |
| Baixa latência do ModBridge, em DirectX 11 e 12: pelo driver (Reflex) na NVIDIA, com a nossa espera nas outras placas | `mb-latency` |
| Pôr a nossa no lugar do Reflex do jogo, e devolver o dele ao sair | `mb-framegen::reflex` |
| Controlar a geração de quadros do jogo (DLSS, FSR, XeSS) e histórico do DLSS por olho | `mb-framegen` |
| Escolher quadros gerados, DLSS e baixa latência em Jogar e no painel do headset, sem o menu do jogo | `mb-vr-d3d12` (`config`, `panel`) |
| Cada modo do DLSS com o tamanho certo, mesmo com um ajuste por jogo no driver da NVIDIA | `mb-framegen::scale` |
| Câmera do jogo com a cabeça, sem o balanço da respiração, e com que cabeça cada imagem foi feita | `mb-vr` (`camera`, `history`) |
| Contas das lentes, um aviso do jogo na distância do objeto (`lens::mark`), painel do HUD e marcadores, e de que quadro é cada HUD | `mb-vr` (`lens`, `hud`, `pairs`) |
| Trocar entre qualidade e desempenho sem misturar imagens. No jogo que só desenha na proporção da tela, `OneEye::on_screen` | `mb-vr-d3d12` (`two_eyes`, `one_eye`) |
| Recusar uma imagem com partes de quadros diferentes | `mb-vr-d3d12` (`whole`) |
| Luneta que amplia só no vidro | `mb-vr-d3d12` (`scope`) |
| No VR, o jogo não espera o monitor (num de 60 Hz, a sincronização vertical daria só 30 imagens por olho); a opção do jogo não muda | `mb-vr-d3d12` (`hooks::OwnPace`), sozinho |
| Ponto vermelho onde o tiro cai, em cada olho e na distância certa, para o jogo sem cruz no meio da tela; nasce desligado, com a escolha no painel (`comfort.laser`) | `mb-vr-d3d12` (`scope::Spots`, `Options::image_spot`, `Options::laser`) |
| Mirar pela alça e pela massa: a bala cai onde a mira do modelo aponta, a qualquer distância. O jogo dá a boca do cano e a altura da mira | `mb-vr-hands` (`aim::Sights`, `aim::onto`) |
| Quantas imagens novas por segundo cada olho recebe, com a média e o pior 1%, no registro, a cada minuto e a cada troca de modo | `mb-vr-d3d12`, sozinho |
| A meta de fluidez, na mesma hora: 99,9% dos quadros novos do jogo até quantos milissegundos, quantos ficaram abaixo de 20, o pior, o modo e o tamanho da imagem. Os quadros gerados não contam, e poucos quadros são avisados | `mb-vr-d3d12` (`cadence`), sozinho |
| Num jogo da RE Engine: quanto tempo cada etapa do quadro leva, no jogo e no segundo olho; só para medir | `mb-re-types` (`cost`), com a variável `MODBRIDGE_ETAPAS=arquivo` |
| Da abertura do jogo ao mundo sem teclado | `mb-vr-d3d12` (`begin`) |
| HUD na mão, em holograma ou como relógio, com layout que muda e itens que se tocam com o dedo. O holograma só fica enquanto o botão de cima da mesma mão está seguro com a palma para o rosto (ou "só olhar"); esse aperto não chega ao jogo, e a mão ocupada não o abre nem o toca: o jogo marca `mb_vr::hands::FULL` | `mb-vr-d3d12` (`wrist`) |
| Uma fileira de armas no holograma, desenhada por nós, num jogo que já entrega o resto do HUD | `mb-vr-d3d12` (`wrist::Layout::strip`, `Slate::write_cells`) |
| HUD desenhado pelo ModBridge (vida, colete, arma, munição, faca, oito armas para trocar com o dedo e dois botões), para o jogo que não entrega o dele separado; um nome comprido vai em duas linhas | `mb-vr-d3d12` (`wrist::Status`, `wrist::Slate`) |
| Outro HUD desenhado pelo ModBridge, para jogo sem munição: barras com nome, quatro lugares que se tocam e um número (almas, moedas). O que ele substitui sai do HUD do jogo, e o resto continua no painel | `mb-vr-d3d12` (`wrist::Board`, `wrist::BOARD`, `wrist::replaced`); em DirectX 11, `mb-d3d11` (`headset::on_wrist`) |
| A aparência desses HUDs: há um padrão, e o jogo pode ter a dele, com cores, letra, fundo e moldura (`worn` = metal gasto). Nenhuma imagem do jogo entra | `mb-vr-d3d12` (`style::Style`, `wrist::Slate::styled`) |
| Barras embaixo da vista, que aparecem quando o valor muda e somem depois; a de um chefe fica enquanto ele luta | `mb-vr-d3d12` (`bars::Heed`, `Slate::write_under`, `Options::under`) |
| A sessão de um jogo que entra por DLL: conexão, consultas, eventos de entidade e respostas, na thread do jogo. O adaptador implementa `Game` | `mb-shim` (`session`) |
| Num jogo da RE Engine: chamar função do motor pelo nome, ler texto, lista, campo e classe, guardar mais um dono, copiar só os valores de um objeto que fica dentro de outro (`copy_values`) e listar os valores de um enum; conferir pelo arquivo do jogo tudo o que se chama, sem que uma função ainda sem endereço esconda o resto (`Db::assuming_code`); ler dicionários de até 65.536 itens, como o do mapa inteiro; o lugar de uma função na tabela da classe (`Db::slot`); de qual de várias famílias um objeto é, procurando cada classe uma vez só | `mb-re-types` (`object`; `Slot` lê e muda um campo, `keep` guarda mais um dono e `let_go` o solta, `Kinds` acha a família, `Db::records` diz o que é um objeto, `Db::constants` lista um enum); textos novos e a classe de um nome em `words`; quem um aviso do motor (`System.Delegate`) chama, em `list::targets` |
| Num jogo da RE Engine, com dois olhos: o rosto (a malha que se deforma) certo também no segundo olho, que lê o que o primeiro calculou. Vale para todas de uma vez, sem lista de personagens | `mb-re-types` (`morphs`; `Places::morphs`, achado por assinatura), uma vez por quadro, antes do segundo desenho. `None` = avise no registro |
| Num jogo da RE Engine: subir o limite de quadros enquanto o mundo está em 3D, e devolver o da pessoa depois | `mb-re-types` (`rate`), uma vez por quadro |
| Num jogo da RE Engine: os movimentos de um corpo, por camada: ler, contar num texto curto, notar o golpe repetido e tocar o mesmo em outro corpo, mesmo com menos camadas. Para o corpo de um amigo (`Teller` conta, `Heard` ouve, `Calls::mirror` toca): também o quadro, o tamanho do movimento (uma mistura muda de tamanho, e o ponto dela é a fração, não o quadro), a velocidade, o peso e a variação dos bancos, com os bancos fixos e dinâmicos de quem joga e os da arma dele; cada corpo ganha bancos próprios, com o mesmo arquivo, porque o motor derruba o jogo se dois corpos dividirem o mesmo; o texto só muda quando o outro lado não acertaria sozinho. Vai também como o jogo dele passou a cada movimento (quadros, modo e curva) e como cada camada se calou (`Leave`): o motor daqui faz a mesma passagem, e o braço não salta. A camada que se cala guarda o lugar até outra precisar dele. Tudo isso é opcional: de quem não manda, vale uma passagem fixa de 8 quadros, que é também a dos inimigos copiados | `mb-re-types` (`layers`, `beat`) |
| Num jogo da RE Engine: a direção, a força e a pressa que escolhem a mistura de um andar. Sem elas o corpo do amigo toca a mistura crua, com o quadril virado e fora do passo. O jogo só diz os nomes das variáveis; elas viajam no texto dos movimentos. Também vão as que escolhem a versão de um golpe: sem elas a facada do amigo era outra. E cada camada do corpo do amigo guarda tantas misturas ao mesmo tempo quanto a de quem joga: sem isso, um movimento que corta outro no meio o deixava parado na pose de antes, e o quadril ia para longe. O jogo tem de dar todas as que escolhem movimento nele; uma que falte sai no registro, uma vez, com o nome. Se faltar alguma, as outras valem. Quando o corpo passa a outro movimento, as direções valem na hora, e não aos poucos: são elas que escolhem por que lado uma meia-volta começa. O lado do começo vai de novo enquanto o movimento durar, para quem perdeu o primeiro texto | `mb-re-types` (`blend`), por `layers::Calls::find` e `Teller::of` |
| O mesmo para um inimigo ou aliado, em qualquer jogo: até 24 valores numa ordem que é do jogo (o sentido da virada, a direção do passo, do golpe e do dano). De uma pessoa, com o corpo posto quadro a quadro (`Rules::guided`), o mesmo campo leva o que o jogo dela põe por cima da animação, numa ordem própria. Vão na pose dele quando mudam e, parados, numa pose a cada dez; chegam na mesma hora do resto da pose. Vale o último: para desfazer, manda-se o neutro. Quem tem versão antiga os ignora | `mb-coop` (`blend`, `Someone::blend`, `Engine::blend`); na RE Engine, `mb-re-types` (`blend::Numbers`), que leva toda variável de número do corpo, na ordem do jogo e sem lista de nomes, e diz quais ficaram de fora |
| Ler os arquivos de um jogo sem abri-lo, para as listas do conector (personagens, itens, mapas, cada porta com marca e lugar): pacotes, textos, tabelas e mapas da RE Engine, da FromSoftware e do Creation Engine. A FromSoftware pede o jogo aberto uma vez, para achar as chaves | `tools/leitores` (`re_engine.py`, `from_software.py`, `bethesda.py`) |
| Provar qualquer jogo aberto por ordens num arquivo de texto (quem, npcs, mochila, muda, leva, cria, some) | exemplo `manda` (`bridge-app`) |
| Gestos, coldres (sacar segurando, guardar ao soltar ou ao levar de volta), dedos, andar pela cabeça ou pela mão | `mb-vr-hands` |
| Braço, tronco fora do rosto, seguir a arma, canhoto, mira pela mão, arma pronta, ameaçar | `mb-vr-hands` |
| O cotovelo de quem segura algo à frente: para baixo e para fora, e não onde a animação o deixou; o jogo informa os dois ombros e a vertical | `mb-vr-hands` (`limb::reach_toward`, `limb::hanging`) |
| O corpo de um amigo do co-op: a mão de um esqueleto posta noutro, o braço que vai aos poucos da animação até ela, e o tronco que se vira e se inclina só o que falta para o cano da arma dele apontar para onde o do outro jogo aponta, e a mão que vai à coisa que segura | `mb-vr-hands` (`friend`, `limb::Limb::follow`, `puppet::aim`, `puppet::lean`, `puppet::hold`) |
| Quem é agarrado continua nos próprios olhos: a vista acompanha devagar o corpo empurrado, e gira uma vez para quem agarrou fora da vista; o jogo informa onde os olhos ficam no tronco, o rumo do corpo e se está agarrado | `mb-vr-hands` (`seized`) |
| Quem é levado por um veículo (barco, vagonete, moto) continua nos olhos do personagem: a vista anda e vira com ele no mesmo quadro, sem o balanço da animação, e a cabeça é da pessoa; com uma arma erguida a bordo, a vista não roda atrás do corpo; e para onde virar a câmera do jogo, que está longe dos olhos, para a mira dela cair no que a pessoa aponta; o jogo informa o lugar e o rumo do corpo, onde estão os olhos e se ele é levado | `mb-vr-hands` (`seat`) |
| O jogo leva a câmera para uma peça que a pessoa opera (tranca, alavanca, fresta): a vista continua nos olhos do personagem se ele está diante do que a câmera mostra, ou se ela mostra a ele, e só sai deles, sem piscar, quando ela mostra outro lugar; o jogo informa a câmera, os olhos e o rumo do corpo | `mb-vr-hands` (`shown`) |
| O corpo de um amigo ou acompanhante em cima dos olhos de quem joga some nos dois olhos (a menos de 38 cm) e só volta depois de sair (48 cm), sem piscar; o jogo informa os olhos, os pés e a cabeça dele, e esconde e devolve as malhas | `mb-vr-hands` (`inside`) |
| Quem é agarrado se solta com a faca: a mão a pega no corpo da pessoa, ou já a tinha, e a crava para a frente; o jogo informa se ela está na mão | `mb-vr-hands` (`seized::Free`) |
| Pegada invertida: com a faca na mão, o gatilho dessa mão vira a lâmina e outro aperto a desvira; o jogo não recebe esse gatilho | `mb-vr-hands` (`flip`) |
| Um aparelho de mão com lugar no corpo, como uma lanterna: qualquer mão vazia o pega, o gatilho dela liga e desliga sem chegar ao jogo, e guardado ele continua como estava; o jogo informa o lugar, as mãos, se cada uma está vazia e se ele o ligaria ali | `mb-vr-hands` (`gadget`) |
| O personagem acompanha quem anda pela sala: passou de 25 cm, ele anda até a pessoa, e para se uma parede o segura; a vista segue a cabeça e não vai com ele, nem quando ele desliza ou troca o pé; o jogo informa onde estão a cabeça e o corpo, e anda com o que recebe | `mb-vr-hands` (`stroll`) |
| No jogo que só atira mirando, quem ergue a arma é o braço: pela altura da mão e a inclinação do cano, e nunca ao correr | `mb-vr-hands` (`ready::Lift`) |
| O corpo da pessoa (tronco, cotovelos e pernas), pelo headset ou por rastreadores, completado pelas nossas contas | `mb-vr` (`body`), `mb-vr-hands` (`person`) |
| Recarregar com as mãos em cada tipo de arma: carregador e ferrolho, espingarda de telha, semiautomática ou que quebra, ferrolho aberto, revólver, um tiro só. As outras se montam em três escolhas (`Mechanism`): por onde a bala entra, que peça a põe na câmara e quando ela é precisa. O jogo diz onde ficam as peças; a resposta traz quantas balas pôr, o quanto mostrar cada peça aberta e quando vibrar | `mb-vr-hands` (`reload`, `moves::Out`) |
| Aparar um golpe com o movimento da faca (perfeito ou defesa comum), com folga de tempo; quem se move um pouco antes da hora ganha a perfeita, porque a defesa comum espera por ela (`waits`); dizer se o movimento defende ou golpeia quem já começou a atacar, e reconhecer a cravada para a frente ou para baixo | `mb-vr-hands` (`deflect`), que usa o descanso do `mb-third-person` (`parry`) |
| Golpe de lâmina num jogo que só liga o acerto no meio da animação, quando a mão já passou: na conta do jogo a lâmina refaz o caminho da mão, e a que se vê continua na mão | `mb-vr-hands` (`slash`) |
| Golpes de arma branca pelo movimento do braço, com um conjunto por tipo de arma (adaga, reta, curva, ponta, pancada, enorme, punho): leve, pesado (a pessoa arma o golpe e solta) e estocada, com o lado; e o escudo, erguido para defender num tapa para o lado para aparar e empurrado para a frente para bater. O jogo diz que conjunto cada arma usa, aperta o golpe dele e cuida do ritmo | `mb-vr-hands` (`melee`) |
| O arco com as duas mãos: a mão da corda a pega perto do arco, puxa e solta; a flecha vai da mão da corda para a do arco, e a direção de quando a mão abriu fica guardada até o jogo soltar a flecha. A mão da corda segura a flecha como na animação do jogo, virada para onde ela vai (`nocked`). O jogo aperta o botão dele e dá a direção ao projétil | `mb-vr-hands` (`bow`) |
| Num jogo com armas para as duas mãos: onde cada uma fica no corpo, pegar fechando a mão ali, guardar do mesmo jeito (abrir a mão não guarda), e o frasco do cinto levado à boca | `mb-vr-hands` (`belt`) |
| Em que lugar do corpo fica cada arma, sem dois na mesma: faca no peito, uma mão no quadril, duas mãos nas costas e a sobra na lombar; a mão só pega onde há algo, com uma vibração por lugar | `mb-vr-hands` (`holster::Piece`, `holster::stow`, `moves::Moves::seen`) |
| O que a pessoa escolheu levar em cada lugar do corpo, tocando no painel: troca, tira e põe sem mexer na mão, e lembra num arquivo nosso, por save. O adaptador grava o que `Racks::kept` devolve com o `later` do `mb-loader`, fora do quadro | `mb-vr-hands` (`rack`) |
| Vibração ao entrar num lugar do corpo, mais fraca se estiver vazio: guia a mão com o equipamento escondido | `mb-vr-hands` (`feel`, `moves::Moves::stock`) |
| Arma, faca e granada encostadas na roupa, a partir do osso e da forma do corpo | `mb-vr-hands` (`mount::Shell`) |
| Canhoto num jogo que só tem animações de destro | `mb-vr-hands` (`mirror`) |
| Movimentos simples que o jogo entende por botões: empurrar, sacudir para se soltar, abaixar de verdade, chamar e afastar quem acompanha, fechar a mão para pegar | `mb-vr-hands` (`signs`) |
| O corpo do personagem recua para o pescoço não tampar a vista, e abaixar não desce a vista duas vezes | `mb-vr-hands` (`torso::Room`, `torso::Height`) |
| A vista não balança com o passo nem com o entulho em que o corpo pisa: a altura do chão muda aos poucos, e de uma vez só em queda ou teleporte | `mb-vr-hands` (`torso::Level`) |
| Se ainda assim a arma está subindo, o tiro espera até 450 ms; passou disso é descartado, e o jogo pode registrar o motivo | `mb-vr-hands` (`pad::Raise`) |
| O botão de menu do headset: toque é Start, solto depois de meio segundo é Back, entre 1 e 2 s é do menu do ModBridge, e mais que isso é do Virtual Desktop. Nunca dois deles no mesmo aperto (`HandInput::menu_taken`) | `mb-vr-d3d12` (`panel`), `mb-vr-hands` (`pad::Mapper`) |
| Sacudir as mãos vira muitos toques de um botão, sem se emendarem num só | `mb-vr-hands` (`pad::Mash`) |
| Os dedos na arma: a mão que a apoia a abraça, e o indicador fora do gatilho fica ao longo dela | `mb-vr-hands` (`hand::Hand::hug` e `trigger_along`) |
| Lançar com o movimento da mão, com a força dela, ou soltar de leve para guardar | `mb-vr-hands` (`throw`, `throw::launch`) |
| Tocar telas com o dedo | `mb-vr-hands` (`touch`) |
| Escolher o que a mão quer e responder diálogos apontando | `mb-vr-hands` (`reach`) |
| Laser nos menus: sai do controle até a tela grande, move o ponteiro do jogo, e o gatilho escolhe. O analógico continua valendo, e quem usa por último manda. O jogo precisa aceitar mouse nos menus; o mouse da pessoa não se mexe | `mb-vr-d3d12` (`beam`), `mb-vr-hands` (`pointer`), `mb-loader` (`mouse`) |
| O VR na API `vr.*` dos mods | `mb-vr-api` |
| Regras de gestos feitas em C# | `mb-vr-rules` |
| Headset simulado para os testes | `mb-vr-sim` |
| Num jogo em DirectX 11, no monitor: entregar a imagem ao DLSS e à geração, com o HUD separado e nítido, a janela sem bordas e avisos na tela. Na tela cheia exclusiva ele para, e o registro diz por que algo não aparece | `mb-d3d11` |
| Cena do jogo em co-op: espera os outros até um prazo, diz quem falta e, se alguém não vem, segue sem ele. Quem está na mesma área do amigo que a acionou, a qualquer distância, ou noutra a até 60 metros (`in_reach`), é levado ao lugar exato, uma vez, e a mesma cena é acionada por ele, sem botão. Se vem de longe (`Pull::far`), a tela escurece e clareia em menos de 100 ms (`stands`, `text`, `scene_calls`, `joins`, `landed`, `stays`, `fires`) | `mb-coop` (`Scenes`) |
| O fracasso da missão (tempo esgotado, veículo perdido, quem se protegia levado) num jogo recomeça a sala inteira, cada um no seu último ponto, uma vez só. O jogo diz que acabou e sabe pedir o fim | `mb-coop` (`ends`) |
| Os bichos do cenário que fogem de quem chega perto (corvos, galinhas, peixes): o que foge num jogo foge nos outros, sem eco. O jogo só diz quais fogem agora e assusta os que a regra mandar | `mb-coop` (`herd`) |
| Ler milhares de coisas do jogo aos poucos, sem atrasar um quadro: em fatias de tempo, ou área por área conforme carregam | `mb-coop` (`turns::Slices`, `turns::Sweep`) |
| Saque de corpos e baús dividido: quem abre primeiro leva, o corpo fecha assim que cai, o item de missão fica no save de quem é, com botão ou com a mão do VR. O jogo diz o que há em cada corpo (`loot`), dá e tira (`trade`) e abre ou fecha (`offer`) | `mb-coop` (`Engine::shares_loot`, `Item`) |
| Quem deu o golpe, quando o jogo sabe dizer (fogo amigo incluído), e o jogo que segura a morte até quem hospeda confirmar | `mb-coop` (`Engine::striker`, `Engine::guard`) |
| Personagem que não pode ser ligado ao de quem hospeda, como o de uma missão: fica o daqui, e o de lá ganha uma cópia | `mb-coop` (`Engine::may_bind`), `CoopPlay` (host) |
| O que um inimigo arremessa num jogo (dinamite, machado) é visto nos outros: de onde saiu, com que velocidade, onde acabou e se explodiu. Sem eco, sem repetir, e o que ficou velho ou longe não aparece. O jogo conta o que nasceu nele (`throws`) e cria a cópia, que só fere quem joga ali (`toss`). O que uma pessoa arremessa não vai por aqui. O tiro que estoura a arma na mão de um inimigo chega ao jogo que o move (`Throw::Burst`), e explode uma vez em cada um | `mb-coop` (`Throw`, `Toss`, `Engine::throws`, `Engine::toss`) |
| O que cada inimigo tem nas mãos, e se está aceso (dinamite, garrafa, tocha): vai quando muda e, a cada 3 s, todos de novo, para quem chega depois. Só conta quem o move | `mb-coop` (`Held`, `Engine::held`, `Engine::arm`) |
| Jogo com carros: andar depressa não é teleporte | `mb-coop` (`Rules::fastest`) |
| O que vai pela rede do corpo de quem joga em VR (cabeça, mãos, cano da arma, segunda mão) e volta como corpo do amigo | `mb-vr-hands` (`sent`) |
| Entrar na leitura do controle do jogo (XInput), somar os botões do headset e a vibração, com um gancho só | `mb-loader` (`pad`, `pad::hook`) |
| Controle apertado por um arquivo, para as provas sem ninguém jogando: um formato só, em `MODBRIDGE_CONTROLE` | `mb-loader` (`pad::script`) |

O VR do `mb-vr-d3d12` só atende jogos em **DirectX 12**. No monitor, os dois são atendidos.

## DLSS, quadros gerados e baixa latência

**Requisito:** todos são chamados pelo nosso lado e ficam no Kit, em DirectX 11 e 12, para servir também a um jogo que não traz nenhum.
Quando o jogo tem o dele e ele funciona, a pessoa escolhe entre o do ModBridge e o do jogo. Nunca os dois juntos.

| | DirectX 12 | DirectX 11 | Jogo sem ele |
| --- | --- | --- | --- |
| DLSS e DLAA | pronto | pronto, provado no Dark Souls III | pronto em DirectX 11: o adaptador dá a câmera; o movimento, o tremor e o HUD saem do `mb-d3d11`. Os arquivos da NVIDIA vêm de outro jogo da pessoa |
| Reprojeção (quadros gerados, sem o modelo da NVIDIA) | pronto | pronto | pronto com profundidade e câmera; melhor com vetores de movimento |
| Geração da NVIDIA (DLSS Frame Generation) | pronto; placa RTX 40 ou mais nova | pronto: a NVIDIA só a oferece em DirectX 12, então o `mb-d3d11` leva a imagem para lá | pronto, com `nvngx_dlssg.dll` |
| Baixa latência (o que o Reflex faz) | pronto | pronto | pronto; o adaptador diz onde o quadro começa, ou a espera fica depois do `Present` |

DLSS **escolhido** não é DLSS **na tela**: a placa pode não o ter, e a tela cheia exclusiva o para. Em DirectX 11, o adaptador pergunta a `mb-d3d11`: `feed::enlarges`
(a imagem sai dele agora?), antes de tirar a suavização do jogo; e `service::expected` (dá para contar com ele?), antes de escolher a resolução ao abrir. Em VR a escolha
é outra (`[dlss]` no `vr.toml`): `service::expected_in_vr` diz com que modo contar, e `full::for_headset` diz até que tamanho ampliar.

## O corpo da pessoa no VR

Usa o que o runtime oferecer e completa o resto. Sem nenhuma fonte, tudo fica com as nossas contas, a partir da cabeça e das mãos.

| Fonte | Extensão do OpenXR | O que dá |
| --- | --- | --- |
| Virtual Desktop (Quest) | `XR_FB_body_tracking` | tronco, ombros e cotovelos |
| o mesmo, com corpo inteiro | `XR_META_body_tracking_full_body`, `_fidelity` e `_calibration` | também as pernas, que o Quest estima |
| SteamVR | `XR_HTCX_vive_tracker_interaction` | cada parte com um rastreador: cintura, peito, cotovelos, joelhos e pés |

- Com as duas fontes, o rastreador vale na parte dele e o headset no resto.
- O tronco e os cotovelos seguem a pessoa. As pernas dela só valem com o jogo parado no analógico e em pé: andando, os passos são os nossos.
- Cada parte tem um peso que sobe e desce em 0,3 s. Perda, salto e valor inválido contam como "não visto" e nunca chegam ao jogo.
- Um rastreador aprende como está preso quando a pessoa fica meio segundo de frente, em pé, ao começar e a cada **Centralizar**.

Para ligar num jogo: `HeadTracker::with_body(&BODY)` já vem do `mb-vr-d3d12`. O adaptador lê `BODY`, passa `Body::yaw` aos gestos e às regras, e
monta um `Person` para o quadril (`hip`, `settle_as`), os pés (`step_as`) e os cotovelos e joelhos (`swivel`).

## O que cada jogo entrega para usar

Só o que as funcionalidades escolhidas pedirem.

- [ ] A câmera do jogo com a pose da cabeça, e a pose usada em cada imagem.
- [ ] Os dois olhos desenhados pelo jogo (qualidade), ou uma imagem que cubra os dois (desempenho).
- [ ] Profundidade, vetores de movimento e câmera do mesmo quadro da imagem.
- [ ] O HUD separado da imagem, com transparência, e onde fica cada parte dele.
- [ ] Os ossos dos braços e das mãos, e a arma na mão.
- [ ] O que cada gesto faz: um botão ou um pedido ao jogo.
- [ ] Se há um menu ou carregamento na frente, para mostrar a tela grande.

## Todo jogo novo nasce com

Com ou sem VR, desde a primeira versão (as regras para quem desenvolve estão em [AGENTS.md](../AGENTS.md)):

- [ ] DLSS e DLAA do ModBridge, com nitidez.
- [ ] Quadros gerados: NVIDIA e Reprojeção.
- [ ] Baixa latência.
- [ ] Essas escolhas na tela **Jogar**; desligadas, o jogo fica como o original.
- [ ] Saves e opções separados dos da pessoa.
- [ ] O registro dos quadros lentos (`RING.frame` e `Session::report_frames`).

Se um item não servir a um jogo, o guia dele diz por quê, com a medida.

## Se o jogo tiver VR, a pessoa encontra

- [ ] Em **Jogar**: abrir em VR sem teclado, escolher qualidade ou desempenho e para onde andar.
- [ ] Cada olho desenhado na resolução que o headset pede, e não na do monitor, sem mudar a opção gravada do jogo.
- [ ] A distância entre os olhos vinda do headset.
- [ ] Vista centralizada ao entrar no mundo; menus em tela grande, mundo em 3D.
- [ ] Mãos que seguem o controle, cotovelo sempre um pouco dobrado, sem salto ao sacar ou guardar a arma.
- [ ] A opção **Mostrar equipamentos no corpo**, no painel e em **Jogar** (`Options::body_items`). Ligada: arma, faca, granada e munição à vista, presas onde a mão pega. Desligada: nenhum objeto é criado, a mão pega nos mesmos lugares, e a vibração avisa.
- [ ] A opção **Segurar a arma**, no painel e em **Jogar** (`comfort.hold_weapon`). "Enquanto aperto", o padrão de todo jogo: soltar o lateral guarda a arma no lugar dela, de qualquer ponto. "Até eu guardar": ela fica na mão até ser levada ao lugar. A regra é de `mb-vr-hands` (`hold`): nada cai no chão, um escorregão ou o controle fora de vista não guardam, e a arma que veio de outro jeito espera o primeiro aperto.
- [ ] Painel da palma e relógio que não abrem sem querer (correr, recarregar, pegar algo), e tocar numa arma nele só muda o lugar dela no corpo. Só a mão vazia toca: com algo nela, ele mostra tudo, apagado, e não responde.
- [ ] Painel e saída do VR pelo controle.

## Antes de dizer que está pronto

- [ ] Os testes no jogo conferem a **imagem** (em VR, a dos dois olhos), e não só o log e os quadros por segundo.
- [ ] As opções e os saves da pessoa ficam idênticos depois do teste.
- [ ] Numa versão desconhecida do jogo, nada liga e o motivo aparece no log.

## O que fica em cada jogo

No Cyberpunk já não há conta ou regra que serviria a outro jogo. Ficam lá:

- os ganchos, os endereços e a conferência da versão;
- os nomes (ossos, peças da arma, telas) e as medidas tiradas do jogo (vidro da luneta, partes do HUD);
- que botão ou pedido cada gesto vira, e as respostas às perguntas das partes comuns;
- esconder os efeitos de tela, e ler o save, o menu e as opções dele.
