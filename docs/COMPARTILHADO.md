# Funcionalidades compartilhadas entre jogos

**Requisito:** toda funcionalidade fica no compartilhado (`bridge/crates/`), pronta para qualquer jogo usar. No adaptador do jogo
(`bridge/adapters/<jogo>*`) só entra o que lê ou muda aquele jogo: endereços, ganchos, nomes e botões.

- Para ligar um jogo novo a tudo isto, siga [CRIAR-CONECTOR.md](CRIAR-CONECTOR.md).
- Para achar os itens, chefes, mapas, animações e funções de um jogo, siga [DESCOBRIR-O-JOGO.md](DESCOBRIR-O-JOGO.md).
- Cada jogo usa só o que quiser. Ter VR, por exemplo, não é obrigatório.
- Uma conta ou regra que serviria a outro jogo nasce no compartilhado, com teste, sem citar nenhum jogo.
- Uma funcionalidade só está pronta quando a parte comum dela saiu do jogo em que nasceu.

## O que já é compartilhado

| Parte | Onde |
| --- | --- |
| Headset, controles, vibração, distância entre os olhos | `mb-vr` |
| Câmera sobre o ombro, andar para onde se aponta, desvio, passos de quem mira andando, atirar e recarregar com um botão | `mb-third-person` |
| Imagem de um jogo DirectX 9 de 32 bits num programa de 64, com DLSS e quadros gerados; o ritmo do jogo sem esperar o monitor; e a janela que volta a cobrir o monitor | `mb-d3d9` (`own_pace`), `mb-image-host` |
| Escolhas que só um jogo tem, na tela Jogar, inclusive teclas que a pessoa troca (`GameChoice.ForKey`), e a que mora numa seção do `vr.toml`, a mesma do painel (`GameChoice.Section`): ele declara em `Choices` e a DLL lê | `DllGameInstaller` (host), `mb-loader` (`choices`) |
| Velocidade do olhar, eixo invertido e mirar com um toque | `mb-third-person` (`look::Taste`, `quick::Toggle`) |
| Inimigos no ritmo de quem anda mirando e desvia | `mb-third-person` (`foes`) |
| Aparar um golpe apertando na hora certa, com descanso depois | `mb-third-person` (`parry`) |
| Movimento e botão direito do mouse num jogo que usa DirectInput | `mb-dinput` |
| Mouse num menu sem ponteiro: o movimento anda de item em item | `mb-third-person` (`menu::Steps`) |
| Instalar, atualizar e remover um jogo que entra por DLL, com a tela dele em Jogar | `DllGameInstaller` (host) |
| Escolher entre VR e monitor, e como se joga em VR, com as mesmas linhas em todos os jogos | `DllGameInstaller` (`HasVr`), `vrRows` em `games.js` |
| Amigo com o corpo, a roupa ou a skin que ele criou: o adaptador só diz como ler (`body`) e vestir (`dress`), e se falhar vem o corpo de sempre | `mb-coop` (`body`), `CoopPlay` (host, `UseSkin`) |
| Inimigos como estão no mundo de quem hospeda: tranquilos lá, tranquilos aqui; quem viu um amigo no jogo dele o vê lá também; quem já estava morto lá cai aqui, sem pagar, também depois de um descanso que só trouxe de volta os daqui | `mb-coop` (`Someone::alert`, `provoke`), `CoopPlay` (host) |
| Inimigos e chefes iguais nos dois jogos: a cópia anda por onde o de lá anda, dá os mesmos golpes na mesma hora das poses é mantida no lugar dele durante a investida e, quando cambaleia com um golpe daqui, é trazida de volta aos poucos. Vale em volta de quem hospeda e, se o jogo os mantém acordados ali, do corpo do amigo (`Rules::around`) | `mb-coop` (`Rules::mirrored`, `Engine::blow`) |
| O corpo do amigo faz o que o jogo faz com a pessoa sem ser luta (gestos, sentar, portas, pegar item): só o movimento, sem mudar o mundo daqui | `mb-coop` (`Someone::scene`, `Engine::perform`) |
| Dois corpos presos num golpe só (pelas costas, contra-ataque, inimigo que agarra): o jogo da pessoa envolvida decide, e o outro prende os mesmos dois. O adaptador só lê e manda prender | `mb-coop` (`Grab`) |
| O que o corpo do amigo faz por nome (beber, subir uma escada, um item): o jogo que dá nome aos movimentos só diz o que ouviu e o repete, sem lista de animações; vale também para o susto de um inimigo aparado | `mb-coop` (`Deed`, `Deeds`, `nearest`) |
| Quem morreu e assiste um amigo longe: a sala mede as distâncias a partir de quem é assistido, e o jogo só precisa mostrar o mapa em volta dele | `mb-coop` (`Room::watched`), sozinho |
| O corpo do amigo volta de um mapa que demora a carregar já com a aparência dele | `mb-coop`, sozinho |
| O amigo e o inimigo postos no lugar certo quadro a quadro, num jogo que deixa mover o corpo direto; sem isso, eles andam pelo jogo | `mb-coop` (`Rules::guided`, `Engine::guide`) |
| O corpo de um amigo que anda pelo jogo atrás dele: corre e dispara junto (`Way::sprint`), é trazido aos poucos quando sobra diferença (`nudge`) e só salta em teleporte, queda, elevador ou preso | `mb-coop` (`chase`), sozinho |
| A hora de mandar as poses, a cada 20 ms, sem o passo do laço virar 16 ou 32; quanto o laço pode dormir | `mb-coop-pose` (`Beat`), `Coop::rest` |
| Como a partida foi, no `bridge.log`: ping, oscilação, perda, distância do amigo e saltos com o motivo, só quando muda, sem nome nem endereço | `mb-coop` (`quality`), `mb-server` (`quality`) |
| Quanto tempo cada gancho nosso gasta por quadro, ligado só nos testes | `mb-loader` (`cost`) |
| Só para teste: prende o jogo numa cópia dos saves e das opções; toda gravação fora dela é recusada e anotada. O jogo só segue se a DLL provar o desvio | `mb-loader` (`confine`) |
| Vigia: se o jogo ficar 10 s sem fazer quadros, o registro diz onde cada thread parou; o jogo só informa a contagem de quadros (64 bits) | `mb-loader` (`hang::watch`) |
| Gravar na memória do jogo sem custo por região (0,2 µs; o `WriteProcessMemory` levava até 4 ms num jogo com regiões grandes) | `mb-loader` (`memory`) |
| Posições dos amigos: o relógio de cada um, o deslize entre duas poses e o que fazer quando uma falta | `mb-coop-pose` |
| A sala de co-op dentro da sessão de um jogo que entra por DLL: guarda tudo entre os quadros e entrega respostas, avisos e poses na hora certa | `mb-coop` (`club::Club`) |
| Onde pôr alguém que chega: ao lado de quem hospeda, sem parede, carro, beirada, inimigo ou outro jogador. O jogo só diz onde uma linha reta bate (`Ground`) | `mb-coop` (`spot`) |
| Quem se afasta de quem hospeda: ninguém é puxado por ir longe. A 70 m, por 5 s, a sala avisa uma vez e oferece a volta por um botão segurado; quem leva é o mesmo "Ir até o host" da tela. Só vai sozinho quem entrou, morreu, trocou de capítulo ou ficou preso no cenário. O jogo diz o botão (`Engine::calling` e `call_button`) | `mb-coop` (`call`, `Room::gather`) |
| Ir a um lugar que o jogo ainda não carregou: a sala pede o lugar (`Engine::fetch`) com a pessoa parada onde está, e ela só vai quando houver chão lá. Se em 6 s não carregar, ela fica onde estava e recebe um aviso. Se um salto a deixar caindo sem chão embaixo, ela volta na hora para onde estava, com o mesmo aviso. Onde o amigo está de verdade, mesmo com o corpo daqui parado à espera: `Club::whereabouts` | `mb-coop` (`Room::gather`, `loaded`) |
| Aparências prontas que o jogo oferece (os policiais do Resident Evil 4, por exemplo): o host distribui sem repetir enquanto houver uma livre, e cada um pode trocar | `LookRules`, `CoopPlay.Looks` (host) |
| Um corpo que o jogo termina de criar depois do prazo não vai para o pedido seguinte: serve a quem o pediu de novo, ou sai do jogo | `mb-coop`, sozinho |
| Item que o jogo só entrega uma vez: um para cada jogador da sala, sem repetir. O adaptador lê quais já foram recebidos e entrega os que `Coop::items` devolve | `mb-coop` (`progress`) |
| Quem entra recebe o progresso que o host já tinha, sem perder o próprio: o jogo declara `host_base`. As portas de uma área que o jogo do host só carrega depois também chegam | `CoopPlay.Progress` (host) |
| Dano de quem entrou na sala: aparece na hora no jogo dele, vale de perto e de longe, e só volta se quem hospeda não o contar. Quem cai no jogo dele cai no de quem hospeda, sem sobrar um resto de vida pelo arredondamento | `mb-coop` (`hits`, `impose`), `HitRules` (host) |
| O que vale derrotar um inimigo, uma vez para cada um que lutou: o adaptador segura o que o jogo daria (`earned`) e entrega `Out::rewards` | `mb-coop` (`bounty`) |
| O mesmo, num jogo que não diz por quem pagou: a sala acha quem acabou de cair e valia aquilo | `mb-coop` (`earned_by_the_fallen`) |
| Quem morre espera e assiste um amigo por uma câmera atrás dele; volta quando um vivo descansa, ou quando todos morrem, onde o host nascer. O adaptador só segura a volta, move a câmera, diz onde a pessoa descansou e a faz nascer num lugar (`hold`, `watch`, `resting`, `release`), e declara `respawn` | `mb-coop` (`fallen`), `CoopPlay.Respawn` e `RespawnRules` (host) |
| O tiro de um amigo: cada bala vira um tiro só, contado pela munição da arma dele, e nenhum se perde no caminho | `mb-coop` (`Gun`) |
| O inimigo sente o golpe de um amigo, sem ficar preso apanhando | `mb-coop` (`Hurt`) |
| Inimigo que vai atrás de quem está mais perto, e não só de quem joga aqui; e quem está distraído nota o amigo ao lado | `mb-coop` (`prey`, `notices`) |
| O corpo daqui de um inimigo dividido: segue o de quem hospeda, e volta a ser do jogo quando a sala o solta | `mb-coop` (`Twin`) |
| Marcas que o jogo só sabe dizer quando estão ligadas, como as da história: são milhares, e só as que ligam com a sala aberta viram novidade | `mb-coop` (`Told`) |
| O aviso do que um amigo fez diz a ação e como ela ficou no mundo da pessoa ("Ana abriu uma porta. Está aberta no seu mundo também."): o jogo só responde `Engine::act` com o tipo e o nome | `mb-coop` (`Act`), `DeedWords` (host) |
| O que vai e volta no mundo, como elevador e ponte que gira: o último que mexe vale para todos, sem eco. O adaptador só diz de que lado está cada um (`Engine::switches`) e muda (`switch`) | `mb-coop` (`switches`), `CoopPlay` (host, `DoorNote`) |
| Visuais guardados: a pessoa guarda como o personagem dela está e aparece assim para os amigos com qualquer outro do mesmo jogo. Serve a todo jogo que conta o corpo (`coop.body`) | `SkinShelf` (host), tela Jogar com amigos |
| Feito que acontece tanto que não se avisa, como uma caixa quebrada: a marca vai sem nome | `mb-coop` (`Mark::name` vazio), `CoopPlay` (host) |
| A sala inteira no mesmo capítulo: quem entra vai para o de quem hospeda, mesmo que esteja adiante, e quando um avança os outros vão junto; quem já ia chegar sozinho não é empurrado. O adaptador diz o capítulo e pede a troca ao jogo | `mb-coop` (`Chapter`) |
| A lista dos amigos na tela, com nome e vida, no monitor e em VR; some quando a sala acaba. No monitor não há caixa: nome, barra fina e uma sombra leve, que se apagam com a vida cheia e nada de novo por 5 segundos. Os avisos têm um fundo translúcido. Numa cena ou no carregamento, o adaptador chama `notice::hold`: nada nosso aparece, e os avisos novos esperam. Dos que estavam na tela, volta só o que não deu tempo de ler. A mistura é na placa, em DirectX 11 e 12, sem mudar o que o jogo deixou ligado. O que demora é preparado fora da thread do jogo (`notice::Order`); se falhar, a imagem segue sem os avisos e o motivo vai uma vez para o log (`notice::cannot`). A vida também pode ir em cima da cabeça de cada amigo (`notice::place`, `notice::bodies`), por escolha da pessoa: em DirectX 11, com a câmera e os corpos de `feed::Options`; em DirectX 12 e em VR ainda não | `mb-coop` (`Club::mates`, `mates_bodies`), `mb-vr-d3d12` (`notice::mates`, `notice::say`, `notice::hold`, `aviso.hlsl`, `sheet`), `mb-d3d11` (`notice`) |
| Internet simulada entre dois jogadores, para os testes: atraso, oscilação, perda e engasgos. O amigo de mentira (`bridge-app/examples/amigo.rs`) já usa 75 ms de ping. Entre um host de verdade e um convidado: `examples/fio.rs CONVITE PING`, que devolve o convite a usar | `mb-peer` (`Rough`, `examples/fio.rs`) |
| Criar um corpo não para a sala: enquanto o jogo leva segundos para fazer um, golpes e vidas continuam passando nos dois sentidos | `CoopPlay.Births` (host) |
| Convidar um amigo pela Steam, e entrar sozinho na sala ao aceitar, com o jogo aberto ou fechado: a DLL chama `mb_steam::start` antes de ligar o Game Link, e nada mais. Só em jogo de 64 bits da Steam | `mb-steam`, `mb-shim` (`invite`), `InviteDesk` (host) |
| Só para teste: o jogo não consegue gravar conquista nem estatística na conta da Steam. A DLL de teste é compilada com `--features trava-conquistas` e chama `no_prizes::start` ao entrar; a linha "trava de conquistas ligada" no registro confirma, e sem ela o teste não segue. A versão entregue nunca leva a opção | `mb-steam` (`no_prizes`) |
| Só para teste: o jogo que cai não abre o relator de erros dele (que junta dados do computador da pessoa), e um despejo mínimo fica em `quedas`, na pasta do ModBridge; o jogo informa o nome do programa e onde vem o endereço da exceção. A versão entregue nunca chama | `mb-loader` (`crash::instead_of`) |
| Sala que existe com o jogo fechado, e cada um entra na partida sozinho quando carrega o mundo; fechar o jogo não a derruba, e o pedido para entrar aparece também dentro do jogo. O instalador do jogo só diz `HasCoop` | `CoopLobby` (host) |
| Convidar por link quem está em outra casa, sem conta: ligação direta (IPv4 e IPv6), servidor de passagem de reserva e troca de caminho com a sala aberta; a perda dos últimos pacotes, o motivo quando não há caminho e um diagnóstico sem dado pessoal | `mb-peer` (`reach`, `relay`), `ModBridge.Coop.Meeting` (host) |
| Ver se há versão nova, baixar, conferir e trocar o ModBridge, com volta; e atualizar num clique os mods de todos os jogos. Um jogo com instalador já entra, sem código novo | `ModBridge.Runtime.Updates`, `UpdateStudioService`, `RuntimeService.Updates` (host) |
| Abrir o ModBridge por um endereço `modbridge://`, só para o usuário atual | `LinkProtocol` (host) |
| A DLL que o jogo carrega sozinho no lugar de uma do Windows, e que abre a do conector | `mb-proxy` |
| Reconhecer a versão de um executável que diz sempre a mesma | `ExecutableStamp` (host) |
| Imagem no headset, tela grande, painel, conforto, atalhos, centralizar ao entrar no mundo | `mb-vr-d3d12` |
| Segundo olho a partir da profundidade (modo desempenho) | `mb-vr-d3d12` (`rebuild`) |
| Reprojeção: quadros gerados pelo ModBridge, na fila de cálculo da placa, sem parar o desenho do jogo | `mb-vr-d3d12` (`ahead`, `pace`) |
| Geração de quadros da NVIDIA (o modelo dela, chamado pelo ModBridge), um gerador por olho, sem a do jogo | `mb-dlss` (`middle`), `mb-vr-d3d12` (`halfway`) |
| DLSS do ModBridge num jogo de DirectX 12 que só traz o FSR 2: lê cor, profundidade e movimento, entra no lugar dele e corrige o movimento de cada olho | `mb-fsr2` |
| DLSS do ModBridge, com Ray Reconstruction, um histórico por olho e nitidez ajustável, em DirectX 11 e 12 | `mb-dlss` |
| Baixa latência do ModBridge, em DirectX 11 e 12: pelo driver (Reflex) na NVIDIA, com a nossa espera nas outras placas | `mb-latency` |
| Pôr a nossa no lugar do Reflex do jogo, e devolver o dele ao sair | `mb-framegen::reflex` |
| Controlar a geração de quadros do jogo (DLSS, FSR, XeSS) e histórico do DLSS por olho | `mb-framegen` |
| Escolher quadros gerados, DLSS e baixa latência em Jogar e no painel do headset, sem o menu do jogo | `mb-vr-d3d12` (`config`, `panel`) |
| Cada modo do DLSS com o tamanho certo, mesmo com um ajuste por jogo no driver da NVIDIA | `mb-framegen::scale` |
| Câmera do jogo com a cabeça, sem o balanço da respiração, e com que cabeça cada imagem foi feita | `mb-vr` (`camera`, `history`) |
| Contas das lentes, um aviso do jogo na distância do objeto (`lens::mark`), painel do HUD e marcadores, e de que quadro é cada HUD | `mb-vr` (`lens`, `hud`, `pairs`) |
| Trocar entre qualidade e desempenho sem misturar imagens | `mb-vr-d3d12` (`two_eyes`, `one_eye`) |
| Recusar uma imagem com partes de quadros diferentes | `mb-vr-d3d12` (`whole`) |
| Luneta que amplia só no vidro | `mb-vr-d3d12` (`scope`) |
| No VR, o jogo não espera o monitor (num de 60 Hz, a sincronização vertical daria só 30 imagens por olho); a opção do jogo não muda | `mb-vr-d3d12` (`hooks::OwnPace`), sozinho |
| Ponto vermelho onde o tiro cai, em cada olho e na distância certa, para o jogo sem cruz no meio da tela; nasce desligado, com a escolha no painel (`comfort.laser`) | `mb-vr-d3d12` (`scope::Spots`, `Options::image_spot`, `Options::laser`) |
| Mirar pela alça e pela massa: a bala cai onde a mira do modelo aponta, a qualquer distância. O jogo dá a boca do cano e a altura da mira | `mb-vr-hands` (`aim::Sights`, `aim::onto`) |
| Quantas imagens novas por segundo cada olho recebe, com a média e o pior 1%, no registro, a cada minuto e a cada troca de modo | `mb-vr-d3d12`, sozinho |
| Num jogo da RE Engine: quanto tempo cada etapa do quadro leva, no jogo e no segundo olho; só para medir | `mb-re-types` (`cost`), com a variável `MODBRIDGE_ETAPAS=arquivo` |
| Da abertura do jogo ao mundo sem teclado | `mb-vr-d3d12` (`begin`) |
| HUD na mão, em holograma ou como relógio, com layout que muda e itens que se tocam com o dedo. O holograma só fica enquanto o botão de cima da mesma mão está seguro com a palma para o rosto (ou "só olhar"); esse aperto não chega ao jogo, e a mão ocupada não o abre nem o toca: o jogo marca `mb_vr::hands::FULL` | `mb-vr-d3d12` (`wrist`) |
| Uma fileira de armas no holograma, desenhada por nós, num jogo que já entrega o resto do HUD | `mb-vr-d3d12` (`wrist::Layout::strip`, `Slate::write_cells`) |
| HUD desenhado pelo ModBridge (vida, colete, arma, munição, faca, oito armas para trocar com o dedo e dois botões), para o jogo que não entrega o dele separado | `mb-vr-d3d12` (`wrist::Status`, `wrist::Slate`) |
| A sessão de um jogo que entra por DLL: conexão, consultas, eventos de entidade e respostas, na thread do jogo. O adaptador implementa `Game` | `mb-shim` (`session`) |
| Num jogo da RE Engine: chamar função do motor pelo nome, ler texto, lista, campo e classe, guardar mais um dono e listar os valores de um enum | `mb-re-types` (`object`; `Slot` lê e muda um campo, `keep` guarda mais um dono, `Db::records` diz o que é um objeto, `Db::constants` lista um enum); textos novos e a classe de um nome em `words` |
| Num jogo da RE Engine: subir o limite de quadros enquanto o mundo está em 3D, e devolver o da pessoa depois | `mb-re-types` (`rate`), uma vez por quadro |
| Num jogo da RE Engine: os movimentos de um corpo, por camada: ler, contar num texto curto, notar o golpe repetido e tocar o mesmo em outro corpo, mesmo com menos camadas ou sem os bancos da arma | `mb-re-types` (`layers`) |
| Provar qualquer jogo aberto por ordens num arquivo de texto (quem, npcs, mochila, muda, leva, cria, some) | exemplo `manda` (`bridge-app`) |
| Gestos, coldres (sacar segurando, guardar ao soltar ou ao levar de volta), dedos, andar pela cabeça ou pela mão | `mb-vr-hands` |
| Braço, tronco fora do rosto, seguir a arma, canhoto, mira pela mão, arma pronta, ameaçar | `mb-vr-hands` |
| O cotovelo de quem segura algo à frente: para baixo e para fora, e não onde a animação o deixou; o jogo informa os dois ombros e a vertical | `mb-vr-hands` (`limb::reach_toward`, `limb::hanging`) |
| Quem é agarrado continua nos próprios olhos: a vista acompanha devagar o corpo empurrado, e gira uma vez para quem agarrou fora da vista; o jogo informa onde os olhos ficam no tronco, o rumo do corpo e se está agarrado | `mb-vr-hands` (`seized`) |
| Quem é agarrado se solta com a faca: a mão a pega no corpo da pessoa, ou já a tinha, e a crava para a frente; o jogo informa se ela está na mão | `mb-vr-hands` (`seized::Free`) |
| Um aparelho de mão com lugar no corpo, como uma lanterna: qualquer mão vazia o pega, o gatilho dela liga e desliga sem chegar ao jogo, e guardado ele continua como estava; o jogo informa o lugar, as mãos, se cada uma está vazia e se ele o ligaria ali | `mb-vr-hands` (`gadget`) |
| O personagem acompanha quem anda pela sala: passou de 25 cm, ele anda até a pessoa, e para se uma parede o segura; a vista segue a cabeça e não vai com ele, nem quando ele desliza ou troca o pé; o jogo informa onde estão a cabeça e o corpo, e anda com o que recebe | `mb-vr-hands` (`stroll`) |
| No jogo que só atira mirando, quem ergue a arma é o braço: pela altura da mão e a inclinação do cano, e nunca ao correr | `mb-vr-hands` (`ready::Lift`) |
| O corpo da pessoa (tronco, cotovelos e pernas), pelo headset ou por rastreadores, completado pelas nossas contas | `mb-vr` (`body`), `mb-vr-hands` (`person`) |
| Recarregar com as mãos em cada tipo de arma: carregador e ferrolho, espingarda de telha, semiautomática ou que quebra, ferrolho aberto, revólver, um tiro só. As outras se montam em três escolhas (`Mechanism`): por onde a bala entra, que peça a põe na câmara e quando ela é precisa. O jogo diz onde ficam as peças; a resposta traz quantas balas pôr, o quanto mostrar cada peça aberta e quando vibrar | `mb-vr-hands` (`reload`, `moves::Out`) |
| Aparar um golpe com o movimento da faca (perfeito ou defesa comum), com folga de tempo, dizer se o movimento defende ou golpeia quem já começou a atacar, e reconhecer a cravada para a frente ou para baixo | `mb-vr-hands` (`deflect`), que usa o descanso do `mb-third-person` (`parry`) |
| Golpe de lâmina num jogo que só liga o acerto no meio da animação, quando a mão já passou: na conta do jogo a lâmina refaz o caminho da mão, e a que se vê continua na mão | `mb-vr-hands` (`slash`) |
| Em que lugar do corpo fica cada arma, sem dois na mesma: faca no peito, uma mão no quadril, duas mãos nas costas e a sobra na lombar; a mão só pega onde há algo, com uma vibração por lugar | `mb-vr-hands` (`holster::Piece`, `holster::stow`, `moves::Moves::seen`) |
| O que a pessoa escolheu levar em cada lugar do corpo, tocando no painel: troca, tira e põe sem mexer na mão, e lembra num arquivo nosso, por save | `mb-vr-hands` (`rack`) |
| Vibração ao entrar num lugar do corpo, mais fraca se estiver vazio: guia a mão com o equipamento escondido | `mb-vr-hands` (`feel`, `moves::Moves::stock`) |
| Arma, faca e granada encostadas na roupa, a partir do osso e da forma do corpo | `mb-vr-hands` (`mount::Shell`) |
| Canhoto num jogo que só tem animações de destro | `mb-vr-hands` (`mirror`) |
| Movimentos simples que o jogo entende por botões: empurrar, sacudir para se soltar, abaixar de verdade, chamar e afastar quem acompanha, fechar a mão para pegar | `mb-vr-hands` (`signs`) |
| O corpo do personagem recua para o pescoço não tampar a vista, e abaixar não desce a vista duas vezes | `mb-vr-hands` (`torso::Room`, `torso::Height`) |
| A vista não balança com o passo nem com o entulho em que o corpo pisa: a altura do chão muda aos poucos, e de uma vez só em queda ou teleporte | `mb-vr-hands` (`torso::Level`) |
| Se ainda assim a arma está subindo, o tiro espera até 450 ms; passou disso é descartado, e o jogo pode registrar o motivo | `mb-vr-hands` (`pad::Raise`) |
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

O VR do `mb-vr-d3d12` só atende jogos em **DirectX 12**. No monitor, os dois são atendidos.

## DLSS, quadros gerados e baixa latência

**Requisito:** todos são chamados pelo nosso lado e ficam no compartilhado, em DirectX 11 e 12, para servir também a um jogo que não traz nenhum.
Quando o jogo tem o dele e ele funciona, a pessoa escolhe entre o do ModBridge e o do jogo. Nunca os dois juntos.

| | DirectX 12 | DirectX 11 | Jogo sem ele |
| --- | --- | --- | --- |
| DLSS e DLAA | pronto | pronto, provado no Dark Souls III | pronto em DirectX 11: o adaptador dá a câmera; o movimento, o tremor e o HUD saem do `mb-d3d11`. Os arquivos da NVIDIA vêm de outro jogo da pessoa |
| Reprojeção (quadros gerados, sem o modelo da NVIDIA) | pronto | pronto | pronto com profundidade e câmera; melhor com vetores de movimento |
| Geração da NVIDIA (DLSS Frame Generation) | pronto; placa RTX 40 ou mais nova | pronto: a NVIDIA só a oferece em DirectX 12, então o `mb-d3d11` leva a imagem para lá | pronto, com `nvngx_dlssg.dll` |
| Baixa latência (o que o Reflex faz) | pronto | pronto | pronto; o adaptador diz onde o quadro começa, ou a espera fica depois do `Present` |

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
