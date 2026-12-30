# Cyberpunk 2077 em VR

**Situação: em desenvolvimento, só na versão 2.51.** Vem desligado: a imagem e os controles só mudam quando você liga.
A maior parte foi testada com um headset simulado; distâncias e forças ainda vão ser ajustadas com pessoas no headset.

## Começar

1. Instale o ModBridge no jogo pelo [Studio](../../STUDIO.md#cyberpunk-2077-tela-jogar).
2. Ligue o headset ao PC. No Virtual Desktop Streamer, escolha **VDXR** como runtime OpenXR.
3. No ModBridge, em **Jogar**, escolha **VR** e aperte **Jogar em VR**. Ponha o headset.

O teclado não entra mais nisso: os vídeos de abertura passam sozinhos, o último save abre depois de 5 segundos (**A** entra na
hora, **B** escolhe outro) e a vista se centraliza quando você chega ao mundo. Os menus aparecem numa tela grande; o mundo, em 3D.

| No controle | O que faz |
| --- | --- |
| Segurar o botão de **Menu** por **1 segundo** | abre ou fecha o painel: Centralizar a vista (já escolhida), Configuração do mod, Sala co-op, Configuração de vídeo, Conforto em VR, Jogar em tela grande e Voltar ao monitor |
| Segurar **Menu** e apertar o **analógico esquerdo** | o mesmo |
| Os mesmos dois, por **2 segundos** | sai do VR. O controle vibra; soltar antes cancela |

Saiu e quer voltar? Em **Jogar**, aperte **Ligar o VR de novo**. Lá também dá para desligar o "Continuar do último save" e para
deixar o menu do jogo só no monitor. O último save só abre sozinho se for o mesmo que o CONTINUAR do jogo abriria.

O jogo abre sem a janela da CD Projekt RED. Se você usa mods do próprio jogo (pasta `mods`), ela aparece, porque é ela que os liga.

### Pelo teclado, como reserva

| Teclas | O que faz |
| --- | --- |
| **F8 + V** | liga ou desliga o VR |
| **F8 + T** | liga ou desliga só uma tela grande à sua frente |
| **F8 + D** | troca o 3D: qualidade ou desempenho |
| **F8 + G** | troca os quadros gerados: desligados, reprojeção 1:1, 2:3, 1:2, 1:3 ou automática, e NVIDIA |
| **F8** | abre o painel, com **Centralizar a vista** já escolhida: Enter centraliza |

Desligou, o jogo volta ao normal. Dá para trocar tudo com o jogo aberto.

## Qualidade ou desempenho

- **Qualidade:** o jogo desenha os dois olhos. É o mais fiel e o mais pesado.
- **Desempenho:** o jogo desenha um olho e o ModBridge monta o outro pela distância de cada ponto. É mais leve. Pode aparecer
  um contorno em volta de vidro, fumaça e objetos muito perto.

Escolha em **Jogar**, na linha **Imagem**, ou no painel do headset.

No modo qualidade o jogo desenha 2064 x 2208 por olho, a resolução da tela do Quest 3, em vez de dividir a do monitor. Vale ao
abrir o jogo já em VR, com a janela **sem bordas**; a janela passa das bordas do monitor, e a opção de resolução do jogo não muda.
Pesou? `resolution = "monitor"` em `[stereo]` volta à metade do monitor por olho.

No modo desempenho, escolha o olho que recebe a imagem original: **F8 + O** alterna entre as duas opções, sem dizer qual é
qual, e **F8 + P** fica com a que você viu melhor.

**Baixa latência:** o jogo lê os comandos mais tarde, e eles aparecem mais cedo. Escolha em **Jogar** ou no painel do headset, em Configuração de vídeo: a do
ModBridge (padrão), ela com Boost, desligada ou a do jogo (o Reflex da NVIDIA). A baixa latência forçada no painel da NVIDIA vale por cima da escolha.

**Quadros gerados:** imagens a mais entre as do jogo. Escolha em **Jogar** ou no painel do headset, em Configuração de vídeo:

- **Reprojeção:** é do ModBridge. Leva a última imagem para a posição atual da cabeça. Serve a qualquer placa e não segura nenhuma imagem.
- **NVIDIA:** é a geração oficial (DLSS Frame Generation), chamada pelo ModBridge para cada olho. Mostra o instante entre duas imagens
  prontas: o que se mexe fica mais limpo, e o jogo responde cerca de um quadro do headset mais tarde. Pede uma RTX 40 ou mais nova; sem ela, vale a
  Reprojeção.

A do menu do jogo fica desligada em VR: as imagens dela não chegam ao headset e deixam o jogo mais lento. Vale na hora. **F8 + G** também troca. Se o jogo não
alcançar o ritmo da proporção, use a reprojeção 1 para cada 1 ou a automática.

**DLSS:** nos mesmos lugares. Pode ser o do ModBridge (o padrão, que cuida de cada olho separado) ou o do jogo; a imagem e a velocidade
são equivalentes. Vale na hora e só em VR; o menu do jogo continua com o que você deixou, e é isso que volta ao sair do
VR. "Escala de resolução" precisa estar em DLSS no jogo. Um ajuste do DLSS no NVIDIA App só vale com a escolha em "o do jogo".

**Nitidez:** nos mesmos lugares, com o DLSS do ModBridge, no headset e no monitor. O jogo tem a dele no menu de vídeo; se a imagem ficar
marcada demais, deixe só uma das duas.

## As mãos

"Lateral" é o botão do dedo médio. A tabela vale para destros; no modo canhoto tudo troca de lado.

| Para | Faça |
| --- | --- |
| Sacar a arma | lateral no [lugar dela no corpo](#onde-fica-cada-coisa-no-corpo), com a mão da arma, e continue segurando |
| Guardar a arma | solte o lateral, ou leve a arma de volta ao lugar dela e pare ali |
| Recarregar | a outra mão na barriga, lateral, e leve à arma. Veja [Recarga das armas](#recarga-das-armas) |
| Firmar a arma | lateral da outra mão à frente da arma |
| Bater | um golpe rápido; com a katana, de verdade |
| Bloquear | arma branca atravessada à frente, parada |
| Granada | lateral no peito, do lado da arma, e abra a mão num arremesso. Abrir parado guarda |
| Curar | com a outra mão, lateral por fora do braço da arma, e leve ao pescoço ou à boca |
| Scanner | mão ao lado da cabeça |
| Atender o telefone | mão no ouvido enquanto toca |
| Abrir porta, pegar item | mão perto e lateral. O item precisa estar à vista |
| Usar telas, máquinas e elevadores | toque com o indicador esticado: lateral fechado e dedo fora do gatilho |
| Responder diálogos | aponte para a resposta e confirme com o **gatilho** |
| Dirigir | lateral no volante ou guidão; gatilhos aceleram e freiam |
| Implante de braço | mãos vazias: feche as **duas** mãos (lateral e gatilho) e junte os punhos à frente do peito. Repita para recolher |
| Lança-projéteis | feche as duas mãos e segure o botão de baixo da mão sem arma por 0,5 s |

De mãos vazias, os dedos seguem o controle: gatilho fecha o indicador, lateral fecha os outros três, e o polegar em cima de um
botão fecha o polegar. Fechar a mão no ar não faz nada no jogo.

## Andar

Para a frente é para onde você olha. Em **Jogar**, na linha **Direção ao andar**, ou no painel, em Conforto em VR, dá para trocar para
onde a mão sem arma aponta.

## Vida, munição e mapa

Ficam num holograma que sai do pulso da mão sem arma: vire a palma da mão para você, olhe para ela e segure o botão de cima da mesma mão
(Y na esquerda, B na direita). Ao soltar, ele fecha. Com a mão ocupada, ele não abre. Prefere sem botão? Em **Jogar**, na linha **Abrir o painel da
palma**, escolha **Só olhar**: a mão fica parada perto do rosto por um instante. Em **Jogar**, na linha
**Vida, munição e mapa**, dá para trocar por um relógio, que aparece quando a mão vazia para com as costas para o rosto e você olha para ela por um instante, ou deixá-los sempre à vista.

Com o indicador da outra mão, toque num item do holograma. Só a mão vazia toca: com algo nela, o painel mostra tudo, apagado, e não responde.

| Item | Faz |
| --- | --- |
| Mapa | abre o mapa |
| Uma das três armas de baixo | muda o lugar dela no corpo; depois do último lugar, sai do corpo, e o toque seguinte a põe de volta |
| Telefone | abre os contatos; com alguém ligando, atende |
| Veículo, rádio | o mesmo que o botão de cada um |
| Cura | usa |

As três armas são as que você equipou no inventário: o painel não muda quais são, nem o que está na sua mão. Se já houver outra no lugar, as duas
trocam. A escolha fica num arquivo do ModBridge, e não no save.

A granada não responde ao toque, para não ser lançada sem querer.

Quando alguém liga, chega uma mensagem ou aparece um serviço novo, a mão do holograma vibra duas vezes e o aviso fica nela enquanto durar. Toque nele
para atender ou recusar, ler ou rastrear o serviço. Com o HUD sempre à vista, os avisos ficam na tela.

Para mudar o layout, no `vr.toml`: canto e largura de cada pedaço, de 0 a 1 no quadro. `false` deixa o pedaço na tela.

```toml
[hud]
size = 1.1

[hud.places]
map = [0.0, 0.2, 0.6]
life = false
```

Os pedaços são `life`, `map`, `weapon`, `items`, `mission`, `call` (chamada) e `job` (serviço novo e mensagem).

## O corpo

O personagem acompanha o seu corpo com o que o headset consegue ver. O resto o ModBridge calcula.

| Com | V acompanha |
| --- | --- |
| só a cabeça e os controles | cabeça e mãos; o corpo e os passos são calculados |
| Virtual Desktop com o rastreio do corpo ligado nele | também o tronco e os cotovelos; com o corpo inteiro, agachar e os passos na sala |
| SteamVR com rastreadores | cada parte em que há um: cintura, peito, cotovelos, joelhos e pés |

- Andando pelo analógico, os passos são sempre os do ModBridge.
- Com rastreadores, no SteamVR, dê a cada um o papel dele (cintura, pé esquerdo...). Depois fique em pé, de frente, e escolha **Centralizar**: em
  meio segundo eles se ajustam.
- Se o rastreio falhar, o corpo volta aos poucos para o calculado.
- Agachar de verdade desce o corpo de V, mas não aperta o botão de agachar do jogo.
- Para desligar: **Acompanhar o meu corpo**, na tela Jogar ou em Conforto em VR no painel do headset.

Para saber o que está valendo, veja no `modbridge.log` as linhas `sessão aberta: … corpo da pessoa: …` (o que o headset oferece) e
`corpo da pessoa: …` (o que ele está vendo).

## Onde fica cada coisa no corpo

Vale para destros; no modo canhoto tudo troca de lado. A mão vibra diferente em cada lugar.

| Coisa | Lugar |
| --- | --- |
| Pistola, revólver e arma de fogo de uma mão | quadril direito; a segunda, no esquerdo se estiver livre |
| Faca e lâmina curta | peito esquerdo |
| Katana, machete e taco de uma mão | quadril esquerdo, puxada pela mão direita |
| Arma de duas mãos | costas, uma por ombro; a que sobrar, na lombar |
| Granada | peito direito |
| Munição | barriga |
| Injetor ou inalador | por fora do braço direito: a outra mão pega, sem largar a arma |

A mão vibra curto quando entra num lugar que tem algo, e mais fraco quando ele está vazio.

**Segurar a arma**, nos mesmos lugares, tem duas escolhas. **Enquanto aperto** (a de fábrica): ao soltar o botão lateral, a arma volta para o
lugar dela, de onde a mão estiver. **Até eu guardar**: um aperto pega, e ela fica na mão até você levar ao lugar e apertar, ou parar ali.
Nos dois, ela nunca cai no chão, e a mão de apoio solta à vontade. A arma sacada pela roda ou por um botão só segue a regra depois do
primeiro aperto.

**Mostrar equipamentos no corpo**, na tela Jogar ou em Conforto em VR no painel do headset, desenha tudo isso no corpo de V. Vale na hora.
Desligada, nada aparece até você pegar, e tudo funciona igual. No Cyberpunk ela nasce **desligada**: ainda falta provar que as armas à
vista nunca entram no save.

## Recarga das armas

Cada arma se recarrega como o modelo dela pede. A outra mão faz tudo, e a munição sai da barriga.

| Tipo | Armas | Passos |
| --- | --- | --- |
| Carregador e ferrolho | pistolas, rifles, submetralhadoras, metralhadoras, Crusher e Pozhar | tire o carregador (lateral nele e puxe), ponha outro; se estava vazia, puxe o ferrolho |
| Só carregador | Zhuo, Senkoh, Achilles, Rasetsu, Hercules, Chao | tire e ponha outro |
| Tambor inteiro | Nova, Quasar | o mesmo, pelo lado esquerdo da arma |
| Revólver que abre | Overture, Burya | abra o tambor, ponha as balas de uma vez e feche |
| Telha | Carnage, Tactician | cartucho a cartucho; puxe a telha a cada tiro |
| Quebra o cano | Igla, Palica, Testera, Satara | abra, ponha os cartuchos e feche |
| Ferrolho a cada tiro | Grad (com carregador), Ashura (um tiro só) | puxe o ferrolho depois de cada tiro |
| Gesto simples | Slaughtomatic (descartável), metralhadora de suporte (não recarrega), Authority e armas de outros mods de tipo desconhecido (sem animação de recarga a imitar) | munição na barriga e leve à arma |

- Cada passo vibra diferente. Sem carregador ou sem o último passo, o gatilho só dá um toque seco.
- Vazia, a arma não se recarrega sozinha. O **X** ainda recarrega do jeito do jogo.
- Guardada sem carregador, ela volta sem carregador. Nenhuma bala se perde.
- Para usar o gesto simples em todas: a escolha da recarga, na tela Jogar ou em Conforto em VR no painel do headset.

## Conforto

O painel do headset muda o giro, as bordas escuras e jogar sentado. Todas as opções ficam em `%LOCALAPPDATA%\ModBridge\cyberpunk\vr.toml` e valem na hora. A lista completa está no
[README do mb-vr-d3d12](../../../bridge/crates/mb-vr-d3d12/README.md#o-vrtoml).

```toml
[comfort]
turn_step = 30         # gira em passos de 30 graus; 0 = suave
vignette = 0.4         # escurece as bordas ao andar e girar; 0 = desligada
walk = "hand"          # andar para onde a mão aponta; "head" = para onde você olha
reload = "simple"      # gesto simples em todas; "manual" = os passos de cada arma
weapon_hand = "left"   # canhoto
hud = "screen"         # vida, munição e mapa sempre à vista; "wrist" = no pulso
posture = "seated"     # jogar sentado
body_height = 0.95     # se a mão não achar os coldres
hold_weapon = "keep"   # a arma fica na mão até ser guardada; "grip" = só enquanto aperta o lateral
body_items = true      # equipamentos à vista no corpo
palm = "look"          # o painel da palma abre só com o olhar; "button" = segurando o botão de cima
body_tracking = false  # não usar o corpo visto pelo headset ou por rastreadores
```

Se enjoar, pare: segure Menu e o analógico esquerdo por 2 segundos. Comece por sessões curtas, parado e num lugar aberto.

## Problemas comuns

| Sintoma | O que fazer |
| --- | --- |
| Som de erro ao ligar | O motivo está em `<jogo>\bin\x64\modbridge.log`, nas linhas com `VR:` (se a pasta do jogo não aceitar escrita, em `%LOCALAPPDATA%\ModBridge\modbridge.log`) |
| "sem headset" ou nada aparece | Conecte o headset antes de ligar e confira o runtime OpenXR |
| Imagem torta ou fora do centro | Olhe para a frente e escolha **Centralizar a vista**, a primeira linha do painel (ou **F8** e Enter) |
| Imagem lavada ou escura | Troque `hdr` e `white_nits` em `[image]` |
| Pouco fps | Ligue os quadros gerados, escolha um DLSS mais leve, use o modo desempenho ou `resolution = "monitor"` em `[stereo]` |
| A mão não acha os coldres | Ajuste `body_height`, `body_width` e `posture` |
| O corpo de V fica torto | Fique em pé, de frente, e escolha **Centralizar**. Se continuar, desligue **Acompanhar o meu corpo** |
| O jogo atualizou | O VR não liga numa versão desconhecida. Espere uma versão nova do ModBridge |

## O que ainda não faz

- A pé, só primeira pessoa. Em cenas, o jogo controla a câmera e só a posição segue a cabeça.
- Armas que lançam projétil não seguem a mão.
- A luneta só amplia no modo qualidade, e por enquanto só a do rifle Grad.
- Abaixar o corpo desce a vista, mas V não agacha: use o botão.
- Guardar a arma presa ao veículo é pelo botão (B duas vezes).
