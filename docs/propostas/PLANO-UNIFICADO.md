# Plano unificado de execução

> 29/12/2026, pedido do usuário: fazer tudo por completo, junto com o VR. Este arquivo diz **o que fazer, em que ordem e o que prova que acabou**. O porquê e os
> formatos continuam no [plano do ModBridge](PLANO-MODBRIDGE.md), no do [RE4 remake](PLANO-RE4-REMAKE.md) e no do [RE4 de 2005](PLANO-RE4-2005.md).
>
> Situação: **pronto** = provado no jogo, com imagem. **testado** = só teste automático. **em andamento**. **falta**.

## Valem em todas as fases

- **VR e monitor sempre.** Cada parte do co-op é provada nas quatro combinações: quem hospeda e quem entra, em VR ou no monitor.
- **Kit primeiro.** No jogo fica só o que lê ou muda aquele jogo.
- **A lista inteira antes do código** ([DESCOBRIR-O-JOGO](../DESCOBRIR-O-JOGO.md)).
- **Um jogo só decide cada coisa**, e o outro repete.
- **Rede dos testes:** 75 ms de ping e 0,5% de perda (era 0,1% até 30/12).
- **Desempenho em VR:** um olho a 2064 x 2208. No computador principal, 0,1% low abaixo de 16 ms, sem upscaler nem quadros gerados. No de testes, mais fraco, ao menos 99,9% dos
  quadros abaixo de 20 ms. Os dois olhos ligados, ali, só conferem o 3D.
- Saves e pasta do jogo idênticos depois de cada teste. Commit, envio e publicação só quando o usuário pedir.

## Versões (decidido pelo usuário em 30/12)

| Versão | O que entrega | Pronta quando |
| --- | --- | --- |
| **v0.10.0** | **RE4 em co-op completo**, e os conectores no repositório deles. O VR vai como "em desenvolvimento", desligado | Co-op: nenhum item que trava ou aparece fora de provado, no monitor e com alguém em VR; e a partida em dois computadores. **Conectores (também obrigatório):** os 7 no repositório deles, publicados com o catálogo, baixados e instalados de verdade, e o ModBridge sem nenhum dentro. **Mudou em 31/12, a pedido do usuário:** provado o Del Lago, a versão segue para a publicação; o que ficou como "falta testar" é dito nas notas. **Desenho novo do programa (aceito em 31/12, como está no protótipo):** entra nesta versão, depois da mudança dos conectores, nos dois modos |
| **v0.10.1** | **RE4 em VR**: a campanha inteira no headset, sem ir ao monitor em nenhum trecho | VR: nenhum item que trava ou aparece fora de provado; e o headset de verdade |
| **v0.10.2** | O que era da v0.10.1: Dark Souls III, geração de quadros, medidor da Steam em DirectX 11 e 9, arquivos do DLSS pela NVIDIA | Depois da revisão do plano com o usuário |

O trabalho do VR para até a v0.10.0 sair. A situação de cada item está em [ESTADO-RE4.md](ESTADO-RE4.md).

## Ordem

| Fase | O que entrega | Depende de |
| --- | --- | --- |
| **1. Base** | Lista completa do RE4, formato comum do progresso, inimigos iguais, troca segura do DLSS | nada |
| **2. Código comum** | Sai dos jogos o que serve a todos | nada; anda junto com a 1 |
| **3. RE4 em co-op** (v0.10.0) | Tudo da lista sincronizado, nas quatro combinações | 1 e 2 |
| **4. RE4 em VR** (v0.10.1) | A campanha inteira jogável em VR | 3 e 7: vem depois da v0.10.0 |
| **5. Medir** | Registro de quadros lentos, tela Desempenho e as metas conferidas | 3 e 4 para o resultado final |
| **6. Jogos fora do programa** | Manifesto; RE4 e Dark Souls III sem o nome no programa (J1 e J2) | 2 |
| **7. Repositório dos conectores** | Baixar por jogo, os outros jogos no padrão e o segundo repositório, numa entrega só (J3 a J6) | 6 |
| **8. O resto do plano geral** | Progresso nos outros jogos, conector criado com IA e mod pronto para mandar | 7 |

## Fase 1. Base

| # | Tarefa | Pronto quando | Situação |
| --- | --- | --- | --- |
| 1.1 | Levantamento do RE4: agarrões, ações, inimigos, chefes, portas, itens, chaves, capítulos, conquistas | `games/re4/docs/MARCAS.md` completo, com a tabela de pontos a sincronizar conferida com o jogo rodando | em andamento |
| 1.2 | Progresso comum (P0 e P1): seis formas, registro da campanha, quarentena, volta de capítulo | 2 a 8 jogadores com queda, repetição, ordem trocada e sala reaberta outro dia; conector antigo sem mudança | em andamento |
| 1.3 | Movimento dos inimigos igual nos dois jogos, em todos os tipos | Diferença das juntas medida no jogo, na rede de 75 ms | em andamento |
| 1.4 | Troca segura do DLSS | Causa da trava achada e 50 execuções seguidas sem travar | em andamento |

## Fase 2. Código comum

| # | Sai de | Vira | Situação |
| --- | --- | --- | --- |
| 2.1 | RE4, `limbs.rs` | Montar o corpo do amigo em VR em volta da cabeça: olhos, pescoço, duas mãos na arma, canhoto. **E agachar de verdade** | testado; falta ver no jogo |
| 2.2 | Dark Souls III, `orders.rs` | Ordens a um personagem: andar, seguir, atacar, encarar, desistir se travar | testado; falta ver no jogo |
| 2.3 | Dark Souls III e RE4, `fallen.rs` | Câmera e controles de quem assiste um amigo | testado; falta ver no jogo |
| 2.4 | Dark Souls III, `friends.rs` | Quem está lutando, por quem perdeu vida | testado; falta ver no jogo |
| 2.5 | Dark Souls III, `frame.rs` | Fila de tarefas para rodar dentro de um quadro do jogo | testado; falta ver no jogo |
| 2.6 | Dark Souls III, `console.rs`, `who_writes.rs`, `fake.rs` | Ferramentas de teste: medir quadros, quem grava num endereço, memória de mentira | testado; falta ver no jogo |
| 2.7 | RE4 e Cyberpunk | Procurado em todos os arquivos. RE4: o que resta é ligação com o jogo. Cyberpunk: o co-op tem sala própria (`cyberpunk-coop`, `room.rs` e `lib.rs`), que passa para o `mb-coop` na fase 7 | procurado; o do Cyberpunk falta |

**Pronto quando:** cada peça tem teste e está no [KIT](../KIT.md), o jogo usa a peça comum, e o Dark Souls III (offline) e o RE4 fazem o mesmo que antes.

## Fase 3. RE4 em co-op

| # | Tarefa | Observação |
| --- | --- | --- |
| 3.1 | Corpo do amigo no monitor: começo do passo, virada, terreno | O andar já está certo; falta provar a versão final com a rede |
| 3.2 | Corpo do amigo em VR: cabeça, mãos, dedos, arma, agachar, e a passagem para a animação quando o jogo assume o corpo | Escada, salto, agarrão, queda e cena |
| 3.3 | Agarrões e golpes que prendem dois (`Grab`), nas duas direções | O jogo da pessoa envolvida decide |
| 3.4 | Ações por nome (`Deeds`): portas, escadas, pegar item, chute, faca | |
| 3.5 | Inimigos: mesmo lugar, vida, alvo e golpe; quem manda longe do host (`around` e luta emprestada numa regra só) | |
| 3.6 | Dano dado e recebido, uma vez só, igual nos dois jogos; chefes | |
| 3.7 | Ashley: lugar, vida, ordens, ser levada, levantar também pelo convidado | Primeiro caso da forma Grupo |
| 3.8 | História, capítulos e volta, portas, caixas, alavancas, itens-chave, tesouros, pedidos do mercador, dinheiro e saque | Forma de cada um vinda da 1.1 |
| 3.9 | Conquistas: cada um ganha as suas; nada é enviado ao outro | Nos testes, travadas |
| 3.10 | Salvar, fechar e reabrir sem perder nem ganhar duas vezes; cópia do save antes da primeira gravação | |
| 3.11 | Cair, assistir, voltar, ir até o amigo, avisos na tela | |
| 3.12 | Tela da sala (P2): modo, assuntos, comparação ao entrar | |

### Defeitos vistos na versão 0.9.2, com dois computadores de verdade (30/12)

Um item só fecha com dois jogos de verdade. A amiga simulada repete os números do próprio jogo daqui, e não mostraria o segundo.

| # | O que aconteceu | Situação |
| --- | --- | --- |
| D1 | O amigo não anima, nem ao andar | Refeito depois da 0.9.2 e visto com a amiga simulada **No monitor: o corpo do amigo tem os mesmos 1.099 movimentos do Leon, com sete armas conferidas, e 27 de 28 tocados um a um aparecem com a pose certa (o tiro só mexe os braços por cima de outro, e falta ver assim). Visto também de dentro do VR, nos dois olhos, em 11 movimentos. Falta a troca entre movimentos na partida.** |
| D2 | Cada um tem os seus inimigos (dois viram quatro), sem dano dividido | **Causa ainda em aberto.** Os registros dos dois PCs mostram um só corpo criado em cada jogo (o do amigo): nenhuma cópia de inimigo nasceu, e cada um via os seus. Nenhum golpe de quem entrou foi contado de 22h02 a 22h25 (no relógio dele); depois disso, em três inimigos, foram contados, com resposta em 250 a 291 ms. Falta saber por que os outros não se ligaram. Corrigido com teste um defeito parecido, que não explica esse caso: a cópia criada antes de a área carregar ficava junto com o original. O número é igual entre aberturas (visto em quatro, na vila). Foto da praça da vila com dois PCs na 0.9.2: 5 aldeões perto da fogueira numa tela e 3 na outra (faltam a mulher de vestido e o homem à direita); explicar por que faltam. Falta provar com dois jogos **Achada e testada: o inimigo visto enquanto a área carregava ia sem o mapa dele, e nunca mais se ligava. Falta a partida de verdade.** |
| D3 | Porta aberta e cena disparada por um não valem para o outro | Portas: refeitas em parte. Cenas: falta a peça "todos prontos" **Porta: um jogo só decide, vista abrindo e ficando. Cenas: os dois se esperam (até 60 s e 60 m), visto numa cena. Falta com dois jogos.** |
| D4 | A porta fica abrindo e fechando | Causa em aberto **Visto no jogo: nenhuma ida e volta (antes, uma a cada 5 s). Falta com dois jogos.** |
| D5 | Ninguém vê a lanterna do outro | Não existe no código. Caminho: `chainsaw.NpcFlashlightHolder` **Visto no jogo: acende, apaga e o braço sobe. A luz gira com ele e ilumina à frente dele, em monitor e VR.** |
| D6 | Um é o Leon e o outro o policial, iguais nas duas telas; a escolha do ModBridge tem de valer | Não existe: "Leon" vira policial em `coop/body.rs` **Visto no jogo, no monitor, nos dois sentidos. Em VR também, nos dois olhos: o quepe dos policiais tapava a vista e deixou de tapar.** |
| D9 | Na torre, quem sobe pega o item e o piso quebra; o amigo não consegue mais pegar o dele | A regra tem de valer para todo item que uma mudança do mundo deixa fora de alcance, e não só para a torre. Causa em estudo |
| D10 | A porta da igreja abriu sozinha, sem ninguém ter usado a chave | Causa em estudo: que marca a abriu, e de qual dos jogos ela veio **Visto no jogo: o corpo do amigo encostado não abre. O que abriu na partida continua suposição.** **Relato novo (30/12): é a porta trancada da vila, a que pede uma chave de outro lugar; ela ficava abrindo e fechando depois da luta do sino. Causa provável no código: o pedido de abrir não olhava a tranca e se repetia a cada 1,5 s. Em conserto. O pedestal, visto antes, é outra peça.** |
| D11 | O DLSS do mod é recriado a cada imagem quando o jogo mostra duas vistas (provável: maleta e exame de item) | Visto no registro de uma partida na 0.9.2: uma recriação a cada 37 ms, até 676 seguidas. Falta um histórico por vista **Visto no jogo, em VR: na maleta e no exame de um item o DLSS não é mais recriado; 30 trocas de modo seguidas e fechar logo após uma troca, sem travar. Na mesma prova, o item sumia no exame em VR, porque a tela dele era tratada como o mundo em 3D: corrigido e visto.** |
| D12 | O amigo desativa uma mina e ela continua armada no outro jogo | Nenhuma armadilha é dividida hoje. A regra tem de cobrir todas (mina, fio, armadilha de urso, laser) **Armadilha de urso vista no jogo, com foto. Mina só pelo estado lido no jogo. Falta desarmar pelo botão e alguém preso de verdade.** |
| D13 | O amigo não consegue se afastar: volta direto para perto de quem hospeda | Causa provável, ainda sem prova na partida: a sala levava o convidado ao voltar de qualquer carregamento, ou depois de 5 s num lugar apertado. Passa a levar só ao entrar, ao voltar da morte, ou preso de verdade **Conserto feito e testado; eram três regras, com a da mudança de área.** **Relato novo (30/12): acontecia andando em lugar aberto, entre plataformas de madeira e água. Bate com a regra antiga, que chamava de preso quem ficava 5 s em lugar apertado; a nova só vale para quem foi levado até lá.** |
| D14 | A animação do amigo ao subir e descer escada está errada | Cobrir todas: escada de mão, a que se derruba, e os degraus comuns **Subida vista no jogo, mãos e pés nos degraus. Faltam a descida numa escada de verdade, a que se derruba e os degraus comuns.** |
| D15 | Inimigos mais resistentes no co-op | Regra para todos os jogos: se o jogo já tem o seu equilíbrio para mais de um jogador (Dark Souls III), usa o dele; só os outros (RE4) ganham 15% a mais de vida, que o host pode mudar. Nunca os dois juntos. Só o jogo do host decide; os outros seguem a vida dele. Fora do co-op, a vida é a do jogo **Conserto feito e visto no RE4 (720 → 828 → 720). O host decide o valor, e cada jogo aumenta os próprios inimigos. Dark Souls III: o equilíbrio dele ainda não foi confirmado nem ligado.** |
| D16 | A dificuldade é sempre a que o host escolheu | O jogo do convidado usa a dele hoje. Falta ver onde o jogo a guarda no save, para o convidado ter a sua de volta ao sair. No Dark Souls III, o que muda a dificuldade é a jornada (NG+) **Conserto feito e visto no RE4: vale só com a sala aberta, e o save fica com a da pessoa. Dark Souls III: falta.** |
| D17 | Na luta do lago (Del Lago), o amigo buga quando um pega o barco | Pedido: os dois no mesmo barco, um dirige e o outro atira os arpões. Sem causa vista ainda. Vale para todo veículo (barco, vagonete, moto de água): o corpo do amigo preso no lugar dele **Escrito e testado: quem entra primeiro dirige, o outro atira os arpões, e uma tecla troca. Vale o barco de quem dirige. Falta ver no jogo.** |
| D18 | Shift+Tab da Steam não abre | **Relato (30/12): o painel da Steam (Shift+Tab) não abre no jogo aberto pelo ModBridge.** Causa provável, não provada: no DirectX 12 os ganchos da imagem ficam na tabela que a Steam olha ao nascer a swapchain; no 11 e no 9 já ficam na função. Em conserto com o menu do F8. **Provado no jogo com Reprojeção**, em cena e fora dela: painel inteiro em todas as fotos. |
| D19 | O convidado só pode ver os inimigos que existem no host (pedido de 30/12) | O que sobra no convidado fica escondido e parado até o host confirmar; o que falta nasce como cópia. Só em área que o host tem carregada, porque o RE4 cria inimigos por área. **Entra na v0.10.0; falta fazer.** |
| D20 | O corpo do amigo fica parado onde nasceu, e a área dele não carrega (visto em 3 aberturas de teste em 30/12) | Hipótese: o que o amigo diz enquanto o corpo nasce se perde, e quem está parado não repete. **Causa achada no código, conserto feito e testado (30/12, `state.rs` e `arrive.rs`): provado no jogo em 5 de 5 entradas, com o amigo parado (rodada 1).** Fechado. |
| D21 | Portas simples de madeira (não as duplas) ficam abertas tremendo (relato de 30/12) | Medido de perto na 0.9.2, em duas portas que a pessoa confirmou serem as do relato (`537659617` e `537658099`): 27 e 35 mudanças de sentido em 20 s; também treme com os dois longe. Falta medir a versão de hoje nas mesmas duas. **Segura a v0.10.0.** Aceite: 20 s aberta sem mudar de sentido. O mesmo relato esclarece o D10: a porta que abria e fechava é a da casa ao lado da torre do sino, por onde os ganados entram, e que leva ao cemitério e à igreja; abre com a Chave com Insígnia (confirmado pela pessoa); o portão do galpão, já provado, não é ela. **Provado no jogo**, na versão de hoje: 0 mudanças em 20 s nas duas portas, com foto. Uma delas não fechou 3 s depois de solta: em estudo. |
| D22 | O host morre no começo da vila e assiste o amigo: parte do cenário não aparece e o mundo não se atualiza, principalmente quando o amigo dispara a cena da casa da shotgun (relato de 30/12) | Causa em estudo. O jogo do host carrega a área do amigo, mas não se achou nada que leve o desenho do cenário para perto da câmera. **Segura a v0.10.0.** Prova no jogo em até 2 minutos. **30/12: móveis, quadro, mesas e cama certos, conferidos pelo usuário em foto. Falta a foto do amigo no telhado.** **Luz e chuva de quem está caído longe e só assiste: conhecidas, anotadas e sem prioridade (decisão do usuário, 30/12: o normal é os dois estarem vivos). Não seguram a v0.10.0.** A casa sai mais clara e fria (vermelho/azul 1,23 contra 1,71). Já descartadas no jogo: sombra do céu e lâmpadas pelo lugar da câmera. Roteiro de comparação pronto: `modbridge-testes/assistir/a6.py`. |
| D23 | As mortes feitas pelo amigo podem não entrar na contagem do jogo (luta do sino, desafios de baixas) | Suspeita, vista no teste: 13 mortes por `HitPoint.addDamage`, e a contagem subiu 1. O golpe do amigo usa a mesma função e mais uma. Ninguém notou jogando. Entra na v0.10.0: comparar a morte pelo amigo com a do tiro do Leon e, se não contar, registrar pela função do próprio jogo, uma vez por morte, nos dois jogos. Lido no jogo: a baixa conta em `CharacterHeadUpdater.onDead`, que o nosso caminho não chama, nos dois sentidos. Conserto: chamar o `onDead` do jogo, uma vez por morte. Falta medir. **Correção:** pelo menos 2 de 3 mortes medidas uma a uma contaram, com 1 a 3 s de atraso; a causa ainda não está provada, e o conserto só entra se não contar em dobro. |
| Q1 | Com a Reprojeção, o personagem deixa rastro nas bordas ao correr trocando de lado (RE4 e Dark Souls III; no Cyberpunk ia bem) | Hipótese: ela leva só a última imagem para a frente, e o que estava atrás do personagem é inventado; em primeira pessoa isso quase não aparece. Também: 48 quadros gerados para 126 do jogo. Em estudo, regra comum. |
| D8 | A arma que só o amigo tem (liberada depois de zerar) aparece como a pistola inicial ou a faca | Causa achada: a 0.9.2 só mostrava armas que quem joga aqui também tem. O modelo agora vem do catálogo do jogo; falta ver todas **Visto no jogo: as 32 armas criadas sem queda. A causa era pedir a arma ao objeto errado do catálogo.** |
| D7 | O amigo segura a faca como uma arma de fogo | Movimentos por arma refeitos depois da 0.9.2; a faca não foi conferida **Visto no jogo com a amiga simulada: segura como faca, parada, andando e golpeando. O erro da 0.9.2 não se repetiu, e a causa dele é suposição.** |

## Fase 4. RE4 em VR

| # | Tarefa |
| --- | --- |
| 4.1 | Repetir a última prova (`prova68`): tiro com a arma baixa em até 50 ms sem deixar o andar lento, espingarda a 7 e 16 m, altura da vista, corpo junto a paredes, cubo lilás |
| 4.2 | Armas: trocar tocando no painel, recarga por arma, munição da 4005, luneta, lanterna |
| 4.3 | Faca: defesa por movimento, pegada invertida, finalizar, soltar-se de quem agarra |
| 4.4 | Corpo a corpo: chute e suplex em primeira pessoa, granada, agarrão visto pelos olhos do Leon |
| 4.5 | Mundo: escadas, saltos, portas, correr, maleta, mapa, mercador |
| 4.6 | Ashley por gestos; barco, vagonete e jet ski; chefes |
| 4.7 | Cenas em 3D e na tela; folhagem, cabelo e água iguais nos dois olhos |
| 4.8 | A lista "Se o jogo tiver VR" do [KIT](../KIT.md), item por item, com foto dos dois olhos |
| 4.9 | Monitor: DLSS, quadros gerados, baixa latência e nitidez, com e sem, em três cenas |
| 4.10 | Mods e IA (R8), guia e instalação pelo Studio (R9) |
| 4.11 | Caminhos Distintos e Mercenários (R10), em entrega separada |

**Pedido de 30/12: a campanha inteira em VR, sem ir ao monitor em nenhum trecho. É a v0.10.1, e já não segura a v0.10.0** (mudado pelo usuário no mesmo dia). Método: ler do jogo a lista completa (câmeras, ações, veículos, chefes,
quebra-cabeças, cenas), uma regra por família, e um passeio automático por saltos entre capítulos com foto dos dois olhos.

## Fase 5. Medir

1. Registro dos quadros lentos, com os limites do plano geral, sem custo que apareça na medida.
2. `modbridge medir` e a tela **Desempenho** (J0).
3. RE4 medido na versão final: um olho, 5 minutos com combate, sozinho e em co-op, com o computador livre. O custo de cada amigo aparece à parte.
4. O programa e o bridge dentro de 2% do processador e 256 MB (J4).

## Fase 6. Jogos fora do programa (J1 e J2)

1. Manifesto, leitura e conferência; manifesto errado ou malicioso é recusado com motivo.
2. RE4 e Dark Souls III só por manifesto: saem do instalador, do bridge e da tela.
3. Um teste impede que o nome de um dos dois volte ao programa.
4. Dark Souls III no formato novo do progresso (P3), com o mesmo resultado de antes.

### Menu do ModBridge dentro do jogo, no F8 (pedido do usuário em 30/12)

**Entregue: aceito pelo usuário em 30/12, com fotos de todas as páginas no monitor e em VR.** Sem prova no jogo: abrir o mapa ao soltar o botão de menu do VR entre 0,5 e 1 s (vai de carona noutra abertura; não segura a versão).

- **Toque no F8:** abre e fecha o menu, no monitor e em VR: opções do mod, da sala e de vídeo, e convidar amigo. Teclado, mouse e controle; o jogo não recebe o que vai para o menu.
- **Segurar 3 s:** alterna entre monitor e VR, com contagem na tela; soltar antes cancela. Sem headset ou sem VR no jogo, diz o motivo e fica como está. A sala do co-op não cai.
- Centralizar a vista, que era o toque, vira a primeira linha do menu em VR. F8 com uma letra continua igual.
- Fica no Kit: um menu só, com as linhas vindas do manifesto, e um desenho para cada DirectX. Todo jogo que entra por DLL ganha. Minecraft e Skyrim entram na fase 7, com o
  padrão deles; no VRChat não há como, porque nada nosso entra no jogo.

## Fase 7. Repositório dos conectores (J3 a J6, uma entrega)

**Mudou em 30/12, a pedido do usuário:** a próxima versão é a **v0.10.0**, oficial, e já sai sem conectores dentro. Esta fase vem antes dela; a fase 4 é a v0.10.1, e o que faltar da 5 fica para depois.
Terminadas as implementações, o usuário autorizou, só para este caso: PR, entrada na `main` e a versão v0.10.0, com os conectores. A ordem, para nada ficar pela metade:
**Mudou em 31/12, a pedido do usuário:** o co-op do RE4 não vai sozinho para a `main`. Ele sobe junto com o repositório dos conectores, numa entrega só: nenhum PR é aberto antes de os dois lados
estarem prontos e conferidos neste computador. Daí em diante, a ordem é:
PR com a CI verde → `main` → `modbridge-conectores` no GitHub, preso a esse ponto da `main` → versões dos conectores e catálogo no ar → baixar e instalar de verdade → tag `v0.10.0`.

1. Montar o `modbridge-conectores` **neste computador**: conectores, CI, manifestos e catálogo já com os endereços dele. O Kit continua no ModBridge, numa versão fixa.
2. Jeitos de instalar `dll`, `fabric`, `skse` e `none`; RE4 de 2005, VRChat, Cyberpunk, Minecraft e Skyrim no padrão, sem mudar o que fazem no jogo.
   No Cyberpunk, a sala própria do co-op dá lugar ao `mb-coop`, e os vigias do controle por toque (`cyberpunk-touch`) são conferidos.
3. Opção **Usar saves separados**, sempre marcada, provada em cada jogo.
4. Baixar, atualizar, jogar sem internet e voltar à versão anterior, num Windows limpo.
5. Antes de mover arquivos: tudo que estiver em outro computador precisa ter subido.
6. Criar o repositório no GitHub e publicar, na ordem acima (autorizado em 30/12 para a v0.10.0).
7. **Os três repositórios lado a lado** (`modbridge`, `modbridge-conectores` e `motor-llm` na mesma pasta), aprovado pelo usuário em 30/12. O `AGENTS.md` de cada um ganha a mesma regra:
   - um quadro curto do que mora onde. Se a mudança é do vizinho, a IA a faz lá, e não um remendo aqui;
   - procurar só um nível acima, e só por esses nomes. Mais longe, só se a pessoa pedir;
   - conferir pelo endereço do git que é o repositório certo, e seguir o `AGENTS.md` dele;
   - ler, alterar e testar no vizinho já é permitido, avisando a pessoa. Commit, push e publicação continuam só a pedido, em cada um;
   - não desfazer nem misturar o que estiver lá sem commit. Se ele não estiver baixado, dizer qual falta e como baixar ao lado, sem baixar sozinha.
8. Pastas vizinhas liberadas na configuração do Claude Code de cada repositório, e a instalação lado a lado recomendada nos três `README.md`.
9. Modo de desenvolvimento: com o ModBridge ao lado, os conectores usam o Kit dele em vez da versão fixa, sem que isso vá para o commit. A CI usa sempre a versão fixa.

10. **O repositório novo já nasce pronto para subir e lançar versão** (pedido do usuário em 30/12), com as mesmas regras dos outros: `AGENTS.md`, `CLAUDE.md`, licença, CLA, segurança,
    `AVISOS-DE-TERCEIROS.md`, testes no PR em até 5 minutos só do que mudou, e a `main` e as tags protegidas.
    - A tag é por jogo e versão, no formato já decidido: `residentevil4remake-v1.4.0`. Ela compila, testa e publica **só aquele jogo**. Tag de jogo que não existe, versão repetida ou
      commit fora da `main` é recusada.
    - A mesma CI refaz o `catalogo.json` a partir dos manifestos e das versões publicadas.
11. **O ModBridge vai sem nenhum conector dentro.** Ele lê o catálogo do repositório, acha os jogos instalados e oferece o conector de cada um. Jogo novo aparece sozinho, sem atualizar o
    ModBridge. Se o catálogo faltar ou estiver estragado, ele procura as versões publicadas pelo padrão da tag, e confere o manifesto e a soma do mesmo jeito.
    - Quem já usa uma versão com os conectores dentro não perde nada: o que está instalado continua, e o próximo vem do repositório.
    - Um teste impede que um conector volte para dentro do pacote.

   **Pronto quando:** uma mudança no Kit é testada num conector sem publicar nada, e, sem o vizinho, tudo compila como antes. O `motor-llm` foi baixado ao lado em 30/12.

### O que ainda está do lado errado (revisão de 31/12, lida do código)

**Decidido pelo usuário em 31/12: tudo desta lista muda de lugar agora, antes da v0.10.0.** O que tocar em código já provado no jogo volta a "feito, falta testar" até ser reconferido.

**Estava no conector e serviria a outros jogos: mudou tudo de lugar em 31/12**, com os testes dos quatro jogos passando. **Falta conferir no jogo.**

| Peça | Onde ficou |
| --- | --- |
| A cena que espera a sala | `mb-coop` (`scenes`) |
| O co-op do Cyberpunk: saiu a sala própria (889 linhas), e ele usa a de todos | `mb-coop`, que ganhou o saque dividido (`loot`), a tradução (`translate`) e a leitura atrasada (`echo`) |
| O que vai pela rede do corpo de um amigo em VR | `mb-vr-hands` (`sent`) |
| Ler milhares de coisas aos poucos | `mb-coop` (`turns`) |
| Entrar na leitura do controle: uma versão no lugar de três | `mb-loader` (`pad`) |
| Controle apertado por um arquivo: um formato no lugar de três | `mb-loader` (`pad::script`) |

**No Kit, e é de um jogo só.** O teste de `nomes-de-jogos.txt` já impede que cresça.

| Peça | Situação |
| --- | --- |
| `mb-cyberpunk-archive` | Vai para o conector nesta mudança |
| Os instaladores e as telas de Cyberpunk, Minecraft, Skyrim e VRChat, no host | Saíram em 31/12: quatro jeitos comuns de instalar (`dll`, `fabric`, `skse`, `none`), e o resto no manifesto de cada um |
| O que o programa sabia do Minecraft (criaturas, blocos, receitas, instintos) | Saiu em 31/12: `conhecimento.json`, no conector |
| A descrição do plugin do Skyrim | Saiu em 31/12: `esp/`, no conector |
| A tela Personagem, que era só do Cyberpunk | Saiu em 31/12: a seção `character` do projeto diz o que ela mostra |
| Os adaptadores de Minecraft, Skyrim, BG3, Witcher 3, Cyberpunk e RE4 de 2005, no bridge | Apagados em 31/12: todos usam o `GenericAdapter` |
| O adaptador do VRChat, no bridge (4,5 mil linhas) | **Fica, e é a única exceção:** o VRChat não aceita mods, então não há DLL onde pôr esse código. Um conector é só dados, e nada dele roda no programa |
| A ligação com o bridge em Java (`games/minecraft`, pasta `link`) | **A decidir:** não cita o jogo. O Kit é em Rust, e hoje nenhum outro jogo usa Java |
| O cálculo de tecido (`ClothSolver.h`, no plugin do Skyrim) | **A decidir:** não cita o jogo. É C++, e hoje só o Skyrim usa |
| O leitor de OSC (`osc.rs`, no adaptador do VRChat) | **A decidir:** é um protocolo comum. Já mora no bridge, e hoje só o VRChat usa |
| `mb-re-types`, `mb-fsr2`, `mb-d3d9`, `mb-dinput`, `mb-third-person` | Certos onde estão: são de um motor ou de uma técnica, mesmo com um jogo só usando hoje |

## v0.10.2: Dark Souls III (pedido do usuário em 30/12)

> **ANTES DE COMEÇAR QUALQUER ITEM DA v0.10.2: lembrar o usuário de revisar com você o plano inteiro, principalmente a geração de quadros** (pedido dele em 30/12).
> Inclui tudo o que está marcado "v0.10.2" neste arquivo: Dark Souls III, a seção do quadro gerado com a imagem anterior e a nova, o rastro da Reprojeção,
> o medidor da Steam em DirectX 11 e 9 e os arquivos do DLSS pela NVIDIA. Nada começa antes dessa revisão.

Depois da v0.10.1 no ar. O jogo foi pedido à Steam neste PC; todo teste é offline, com saves de prova. A lógica fica no Kit.
As causas abaixo são o que falta descobrir, e não o que já se sabe.

| # | Relato | O que fazer | Pronto quando |
| --- | --- | --- | --- |
| S1 | Depois de a internet do amigo cair e voltar, os inimigos ficaram dessincronizados: num jogo o inimigo atacava o amigo; no jogo do amigo, ele só andava na direção dele, em passo normal | Lugar e golpe viajam separados: achar por que só o golpe para. Depois de qualquer queda, os dois jogos refazem a lista de inimigos, o relógio e quem move cada um. No Dark Souls III quem hospeda sempre move os inimigos (`guided: false`), sem empréstimo ao convidado; no RE4 há empréstimo. O relógio e a lista são comuns: conferir **também no RE4**, e, se falhar nele, entra já na v0.10.0 | Rede cortada por 1, 3, 10 e 30 s no meio da luta, ida e volta e com troca de caminho: em até 2 s o golpe é o mesmo nos dois jogos. **No caminho do RE4 (`guided: true`) passou em 24 casos simulados (30/12, `shared.rs`): queda de 1 a 30 s e perda de 40% e 90% por 15 s. Falta ver no RE4 e testar o caminho do Dark Souls III** |
| S2 | O portão embaixo da escada, depois do primeiro chefe, já conta como outra área, e a sala separa os dois | Tratar como um mundo só o mapa anterior, o atual e o seguinte já visitado. Primeiro medir o que o jogo mantém carregado: com um mapa fechado num dos jogos, ali não há inimigo nem chão para mostrar | Os dois atravessam o portão, um de cada lado e nas duas ordens, e continuam vendo um ao outro e os mesmos inimigos |
| S3 | O baú que o amigo abriu dá o item, mas continua fechado | Abrir pela função do próprio jogo, para todos os baús dos mapas, na hora e ao recarregar, sem dar o item duas vezes | Baú aberto nos dois jogos, com foto |
| S4 | Na escada, o corpo sobe de lado, de frente ou de costas | Último acerto de lugar e direção antes de toda ação presa a um ponto: escada, alavanca, porta, baú, fogueira, golpe pelas costas. Regra comum, que serve ao RE4 | Dez subidas chegando de ângulos diferentes, sempre de frente para a escada |
| S5 | Equilíbrio e dificuldade do co-op | O equilíbrio do próprio jogo para mais de uma pessoa, sem os 15%, e a jornada do host para todos, sem mudar o save do convidado | Vida do inimigo igual nos dois jogos e à que o jogo usa com aquele número de pessoas |
| S6 | Pedido (30/12): escolher o alvo dos inimigos por importância, e não só pela distância, com base em jogos de co-op | Peça comum em `mb-coop`, no lugar da conta de `foe::prey`: soma de distância, dano recente, quem está na frente dele, tempo no mesmo alvo e quem está caído ou curando. Só o host decide; pesos por jogo, com perfil próprio para chefe. Jogo que já escolhe bem entre várias pessoas usa o dele. Antes, levantar como os jogos fazem | Simulação com 2 a 4 pessoas: ninguém é ignorado nem perseguido o tempo todo, e o alvo não oscila; depois, visto no jogo |

## Fase 8. O resto do plano geral

1. Progresso no Cyberpunk, no Skyrim e nos próximos (P4 a P7). O Cyberpunk continua pausado até aqui.
2. Conector criado com IA (Parte 4). Depois da C2, o usuário decide se segue.
3. Mod pronto para mandar (Parte 5).

A Parte 6 do plano geral, de ideias guardadas, fica fora: cada uma só começa com a confirmação do usuário.

## Antes de chamar de pronto

- Todos os testes, formatação e avisos limpos; build do PR em até 5 minutos.
- Pacote de teste e tabela **provado no jogo / só testado / falta**.
- **Só o usuário testa:** headset de verdade, dois computadores em casas diferentes, campanha inteira. Vai com um roteiro curto.

**Só dá para provar com os PCs do usuário:**

- **v0.10.0:** quadros gerados da NVIDIA no RE4, no monitor, na RTX 5090 (o PC de testes tem RTX 30); convite e avisos da Steam com ela online; teclado de verdade no F8; os dois jogando pela internet.
- **v0.10.1:** 20 minutos de VR com o headset; quadros gerados da NVIDIA em VR.

## Decisões do usuário que faltam

| Pergunta | Recomendação | Trava |
| --- | --- | --- |
| Nenhuma em aberto | O repositório dos conectores será público, com a mesma licença (decidido em 30/12) | – |

## Arquivos do DLSS pela NVIDIA e quadros gerados nas RTX 20 e 30 (pedido de 30/12, v0.10.2)

- **Baixar da NVIDIA, com o clique da pessoa.** O repositório oficial `NVIDIA/DLSS` traz `nvngx_dlss.dll` (56 MB) e `nvngx_dlssg.dll` (7 MB) em `lib/Windows_x86_64/rel`
  (310.9.16, de 16/10/2026). O ModBridge não guarda nem repassa os arquivos: baixa direto de lá, numa versão fixa já testada, mostra a licença antes, confere o SHA-256 e a assinatura da
  NVIDIA, e guarda fora da pasta do jogo. "Procurar nos meus jogos" continua. Antes de escrever: ler a licença inteira para este uso; testar essa versão nos três jogos.
- **Versão modificada para RTX 20 e 30: não entra**, nem por link. É o arquivo da NVIDIA alterado; a licença proíbe modificar e fazer engenharia reversa, e os projetos achados não têm
  licença própria nem arquivo assinado para conferir.
- **A oficial nas RTX 20 e 30:** o Reflex não é o que falta (elas já o têm). A NVIDIA só a libera da RTX 40 em diante, e os projetos que a fazem rodar trocam os programas de placa do arquivo.
- **FSR como terceira opção: fora** (30/12). O motivo está na seção do quadro gerado com a imagem anterior e a nova, abaixo.

## Medidor e avisos da Steam com quadros gerados (30/12)

- **DirectX 12:** feito e testado sem o jogo (`mb-vr-d3d12/src/guest.rs`). Falta ver no RE4 e medir o custo na placa.
- **DirectX 11 (Dark Souls III) e DirectX 9 (RE4 de 2005):** falta fazer. Fica para a v0.10.2, com a mesma regra.
- O medidor conta os quadros do jogo, e não os gerados.

## v0.10.2: quadro gerado com a imagem anterior e a nova (pedido do usuário em 30/12)

A Reprojeção de hoje usa só a última imagem e prevê meio passo adiante: não atrasa, mas inventa o fundo que o corpo descobre. A da NVIDIA
usa a anterior e a nova, e por isso atrasa a imagem em meio intervalo (8,3 ms a 60 por segundo).

- **Reprojeção (padrão, sem atraso):** ganha a memória do que as imagens anteriores já mostraram atrás de quem se mexe. Em andamento, na cópia da frente "reprojecao".
- **Opção nova, com as duas imagens:** o que falta numa costuma estar na outra. Primeira medida, na cena de teste a 30 por segundo: fundo errado em 4,9%, contra 8,1% da Reprojeção com o conserto e 13,2% sem ele. Serve a qualquer placa.
- **FSR: fora, por decisão do usuário (30/12).** Os PCs dele são NVIDIA. Conferido nas páginas da AMD: o FSR 4.1 e a geração de quadros 4.0.2 só rodam
  em placas AMD; nas outras, a biblioteca usa a 3.1.6, sem IA. Reabrir se alguém com Radeon for usar, ou se a AMD liberar para NVIDIA.
- **Quadros gerados da Intel (XeSS-FG): entra na v0.10.2, por pedido do usuário (30/12).** Conferido no repositório e no guia da Intel (SDK 3.0.2):
  - **Placas:** qualquer uma com Shader Model 6.4, sem exigir chip de IA. Fora da Intel gera um quadro por vez; 3x e 4x, só nas Arc.
  - **Licença:** não é de código aberto. Vem só a biblioteca pronta, que pode ser repassada sem mudanças, com o aviso de licença; proíbe engenharia reversa e alterar o funcionamento.
  - **Jogos:** ela só existe em DirectX 12, mas serve também aos outros: o `mb-d3d11` já leva a imagem do Dark Souls III para lá, para a geração da NVIDIA, e o RE4 de 2005 usa o `mb-image-host`.
    Entra pelo mesmo caminho, no Kit, e não em cada jogo (lembrado pelo usuário em 30/12).
  - **Baixa latência, sozinha:** ligar a da Intel liga a latência dela (XeLL, obrigatória em qualquer placa) e desliga a nossa ou o Reflex; desligar devolve. A pessoa não escolhe nada, como já é com a da NVIDIA.
  - **Limites:** troca a swapchain, onde já entramos. Usa a imagem anterior e a nova, e por isso atrasa. A Intel pede pelo menos 40 quadros por segundo e recomenda 60. Nada sobre VR no guia: começa pelo monitor.
  - **Primeiro passo:** comparar na RTX 3080 Ti com a Reprojeção e com a opção de duas imagens nossa: imagem, custo na placa e atraso. Se ganhar da nossa, ela pode ocupar esse lugar.
- A opção nova serve às placas sem a geração da NVIDIA (RTX 20 e 30). Nas RTX 40 e 50 a da NVIDIA já existe no ModBridge.
- Provar no RE4 e no Dark Souls III a 60: imagem lado a lado, custo na placa e atraso do comando. Em VR a opção sem atraso continua o padrão.
