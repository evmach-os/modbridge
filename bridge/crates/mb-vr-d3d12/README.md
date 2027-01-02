# mb-vr-d3d12 — o jogo no headset

Mostra a imagem de um jogo em Direct3D 12 no headset (OpenXR), de dentro do processo do jogo: numa tela parada, ou nos dois
olhos quando a câmera do jogo segue a cabeça.
**Não conhece nenhum jogo:** a DLL de cada jogo chama `start` com o caminho
do `vr.toml` e um lugar para o log.

- **Desligado por padrão.** Desligado, não há gancho no jogo nem runtime OpenXR carregado: é o modo monitor.
- **Falhou, o jogo segue na tela normal,** com o motivo no log.
- **Liga e desliga com o jogo aberto,** pelo controle do headset ou pelo teclado. Desligar tira os ganchos e solta tudo.
- **Fechar o jogo com o VR ligado:** a sessão encerra quando a janela some, antes de o processo acabar. Se o jogo só trocou de
  janela, o VR volta sozinho.

## Pelo controle

- **Segurar o botão de menu por 1 segundo, até vibrar, e soltar** abre ou fecha o menu do ModBridge. Segurado por mais de 2 segundos, o aperto é do Virtual Desktop. Antes disso o botão é do jogo: um toque
  é a pausa (Start), e soltar entre 0,5 e 1 segundo é o Back (o mapa, em muitos jogos). Se ele já serviu para outra coisa (menu e direção, menu e
  um analógico apertado), segurar não abre nada. Uma dica diz isso ao entrar no VR, uma vez por abertura do jogo.

A mão que não segura a arma (a esquerda, para destros) também pode segurar **Menu** e apertar o **analógico**:

- **Um toque** abre ou fecha o [menu](../mb-menu), o mesmo do F8: Centralizar a vista (já escolhida), Configuração do mod,
  Sala co-op, Configuração de vídeo, Conforto em VR, Jogar em tela grande e Voltar ao monitor. Escolha com o analógico e A, ou aponte e aperte o gatilho; B volta. O que mudar fica no `vr.toml`.
- **Por 2 segundos** sai do VR. O controle vibra enquanto conta, e soltar antes cancela.

Com o menu aberto, o jogo não recebe os botões. O aperto que serviu ao ModBridge chega ao jogo marcado (`HandInput::menu_taken`): quem lê os
controles deve olhar essa marca antes de tratar o menu solto como um toque. A DLL do jogo também pode mostrar uma pergunta com contagem (`Vr::offer`).

## Atalhos

Com o jogo em foco, no monitor ou em VR, com ou sem headset:

| Teclas | O que faz |
| --- | --- |
| **F8**, um toque (até 0,6 s) | abre ou fecha o menu do ModBridge |
| **F8** segurado por 3 s | troca entre o monitor e o VR, com contagem na tela. Soltar antes cancela |
| **F8 + T** | liga ou desliga a **tela** virtual |
| **F8 + V** | liga ou desliga o **VR**: a câmera segue a cabeça |
| **F8 + D** | com o VR ligado, troca o 3D entre **qualidade** (`full`) e **desempenho** (`depth`) |
| **F8 + G** | passa para a próxima escolha dos quadros gerados: desligados, reprojeção 1:1, 2:3, 1:2, 1:3 e automática, e NVIDIA |
| **F8 + O** | no modo desempenho, começa o teste do olho principal e alterna entre as duas opções |
| **F8 + P** | fica com a opção que está aparecendo |

- **No menu:** setas, Enter e Esc; mouse; ou o controle. O jogo não recebe essa entrada enquanto ele está aberto, e **não pausa**: o
  rodapé avisa. Tudo volta ao fechar, ao perder o foco ou se a nossa thread parar.
- **Uma letra com o F8** cancela o toque e a contagem, e o jogo não recebe a letra.
- **A troca vale só agora:** `enabled` continua dizendo como o jogo abre. Sem headset em 5 s, ou sem runtime, um aviso diz o motivo e o jogo
  segue no monitor.
- **Centralizar** é a primeira linha do menu em VR.
- **Shift+Tab** é da Steam: com a sobreposição dela aberta, o menu fecha e não abre.

O Windows toca um som ao aceitar um atalho e outro se o VR falhar.

## O `vr.toml`

Opcional: os atalhos funcionam sem ele. Vale o último que mudou, o arquivo ou o atalho.

Este é o único lugar onde as chaves ficam documentadas. O Studio grava o mesmo arquivo. No Cyberpunk:
`%LOCALAPPDATA%\ModBridge\cyberpunk\vr.toml`. Sem arquivo, vale tudo o que está abaixo.

```toml
# Já começa ligado. Mudar com o jogo aberto funciona.
enabled = false
# O que `enabled` liga: "vr" ou "screen" (tela).
mode = "vr"

[start]
# Abre o último save sozinho, com 5 segundos para escolher outro. Só se o jogo souber (hoje, o Cyberpunk).
continue_last = true
# O menu do jogo: "headset" (numa tela grande) ou "monitor" (o headset só liga dentro da partida).
menu = "headset"
# Mudar este número (para qualquer outro) liga o VR de novo, para quem saiu dele com o jogo aberto.
enter = 0

[keys]
# A do menu e da troca, e a que se segura para apertar uma das outras. "" = sem o atalho.
hold = "F8"
screen = "T"
vr = "V"
stereo = "D"
eye = "O"
pick = "P"
frames = "G"

[screen]
# Largura e distância, em metros. A altura sai da proporção da imagem do jogo.
width = 3.2
distance = 2.4
# Centro da tela acima (+) ou abaixo (-) da altura dos olhos, em metros.
height = 0.0
# 0 = plana, 1 = em volta de quem olha. Só se o runtime aceitar; senão fica plana.
curvature = 0.0
# Mudar este número (para qualquer outro) põe a tela na frente de quem olha.
recenter = 0

[stereo]
# 3D no modo VR: "mono" (a mesma imagem nos dois olhos), "full" (o jogo desenha os dois) ou "depth" (o jogo desenha
# um, e o outro é reconstruído). Se o jogo não tiver o modo pedido, vale "mono", com aviso no log.
# Sem esta chave vale o padrão do jogo (no Cyberpunk, "full").
# mode = "full"
# No modo "depth", o olho que recebe a imagem original: "left" ou "right".
main_eye = "right"
# Maior imagem por olho em "full" e "depth", em relação ao tamanho que o headset sugere. Menor = mais leve, menos nítido.
scale = 1.0
resolution = "headset"

[frames]
# Quadros gerados para cada tantos do jogo. Reprojeção: "1:1", "2:3", "1:2", "1:3" ou "auto". "nvidia": a geração da
# NVIDIA, 1 para cada 1, com uma RTX 40 ou mais nova. "off" desliga. Se o jogo
# deixar escolher, "game" (os dele).
# Num headset de 120 Hz o jogo faz 60, 72, 80 ou 90 por segundo; "auto" usa a maior taxa que ele aguenta.
ratio = "off"

[dlss]
# De quem é o DLSS: "mod" (o do ModBridge) ou "game" (o do jogo).
from = "mod"
# "game" (o do menu do jogo), "dlaa", "quality", "balanced", "performance" ou "ultra".
mode = "game"
# A nitidez posta depois do DLSS do ModBridge, de 0 a 1. Soma-se à do menu do jogo, se ele a fizer.
sharpness = 0.0

[latency]
# O jogo lê os comandos mais tarde, e eles aparecem mais cedo: "on" (a do ModBridge), "boost" (ela, com a placa sempre na
# frequência máxima), "off" ou "game" (a do jogo, como o Reflex da NVIDIA).
mode = "on"

[comfort]
# Graus que cada toque para o lado gira: 30 ou 45, por exemplo. 0 = giro suave.
turn_step = 0
# A mão da arma: "right" ou "left". Em "left", os botões e analógicos trocam de lado também.
weapon_hand = "right"
# Para onde é "em frente" no analógico de andar: "head" (para onde você olha) ou "hand" (para onde aponta a mão do analógico).
walk = "head"
# A pistola: "manual" (tirar o carregador, pôr outro e, se ela estava vazia, puxar o ferrolho) ou "simple" (levar a mão do
# quadril à arma). Só nos jogos que têm a recarga manual.
reload = "manual"
# Vida, minimapa, missão, munição e atalhos: "wrist" (na mão sem arma), "screen" (sempre na tela) ou, para escolher a
# aparência na mão, "hologram" (vire a palma para você e olhe para ela) ou "watch" (relógio, nas costas da mão vazia, parada e olhada por um instante). "wrist" usa a que combina com o jogo.
hud = "wrist"
# Como abre o holograma na palma: "button" (vire a palma, olhe para ela e segure o botão de cima da mesma mão, Y ou B; ao
# soltar, ele fecha) ou "look" (só olhar, com a mão parada e perto do rosto). Sem esta linha, vale o que combina com o jogo.
# palm = "button"
# "Segurar a arma": "grip" (enquanto aperta o lateral; ao soltar, ela volta para o lugar dela no corpo) ou "keep" (fica na mão até
# ser levada ao lugar dela). Nos dois, nada cai no chão, e a mão de apoio solta à vontade.
hold_weapon = "grip"
# "standing" (em pé) ou "seated" (sentado): sobe os coldres do quadril.
posture = "standing"
# Medidas do corpo em relação às comuns. Mude se a mão não achar os coldres.
body_height = 1.0
body_width = 1.0
# Ajuste fino do toque nas telas, em metros: maior = aperta antes de o dedo chegar, menor = depois.
finger_ahead = 0.0
# Escurece as bordas quando o jogo gira ou anda, contra enjoo. 0 = desligada, 1 = forte.
vignette = 0.0
# Largar a arma no chão: mão abaixo do quadril e à frente, lateral apertado e o botão de cima (B ou Y) segurado por 1 s.
drop_weapon = false
# Tronco, cotovelos e pernas da pessoa no personagem, quando o headset (Virtual Desktop) ou rastreadores (SteamVR) os veem.
# O que ninguém vê sai das contas do ModBridge. false = sempre as contas.
body_tracking = true
# Um ponto vermelho onde a arma aponta, nos jogos que sabem mostrar. false = a mira é a da própria arma, alça e massa.
laser = false
# Mostrar equipamentos no corpo: armas, faca, granadas e munição, nos jogos que sabem. false = nada aparece, e a mão pega nos mesmos
# lugares, guiada pela vibração. Sem a chave, o padrão do jogo: ligado no Resident Evil 4, desligado no Cyberpunk 2077.
# body_items = true

[image]
# Largura máxima da imagem enviada ao headset, em pixels. Acima disso ela é reduzida.
max_width = 3840
# Cor do jogo: "auto", "sdr", "hdr10" ou "scrgb". Só mude se a imagem ficar lavada ou escura.
hdr = "auto"
# Jogo em HDR: brilho, em nits, que vira o branco do headset. Menor = imagem mais clara.
white_nits = 200.0

[monitor]
# As mesmas escolhas para o jogo no monitor, com o VR desligado. Sem estas chaves nada muda no jogo.
# Um quadro gerado para cada um do jogo: "game" (como no menu dele), "nvidia" (a geração da NVIDIA, com uma RTX 40 ou mais
# nova), "reprojection" (a do ModBridge, sem atraso) ou "xess" (a da Intel, em qualquer placa com Shader Model 6.4: atrasa meio
# intervalo e troca a baixa latência pela dela). Só em janela ou sem bordas.
frames = "game"
# O DLSS: como em `dlss.mode`.
# dlss = "quality"
# De quem ele é: "game" (o do jogo) ou "mod" (o do ModBridge).
dlss_from = "game"
# Como em `latency.mode`.
latency = "game"
# Como em `dlss.sharpness`. Sem a chave: 0.3 nos jogos sem nitidez própria (Dark Souls III), 0 nos outros.
# sharpness = 0.3
# Só nos jogos em DirectX 11: "fill" deixa a janela sem bordas, do tamanho do monitor, e fecha a tela cheia exclusiva. No Dark Souls III,
# o jogo também abre na resolução do monitor ou, com o DLSS ampliando, na que o modo pede.
window = "game"
```

| Chave | Aceita |
| --- | --- |
| `enabled` | `true` ou `false`. Qualquer outra coisa = desligado |
| `screen.width`, `screen.distance` | 0,5 a 20 |
| `screen.height` | -5 a 5 |
| `screen.curvature` | 0 a 1 |
| `screen.recenter` | número inteiro |
| `mode` | `vr` ou `screen` |
| `start.continue_last` | `true` ou `false` |
| `start.menu` | `headset` ou `monitor` |
| `start.enter` | número inteiro |
| as de `[keys]` | `A` a `Z`, `F1` a `F24`, `Home`, `End`, `Insert`, `Delete`, `PageUp`, `PageDown` ou `""` |
| `stereo.mode` | `mono`, `full` ou `depth` |
| `stereo.main_eye` | `left` ou `right` |
| `stereo.scale` | 0,3 a 2. Só reduz: a imagem nunca fica maior que a do jogo |
| `stereo.resolution` | `"headset"`: no modo `full`, o jogo desenha 2064 x 2208 por olho; `"monitor"`: metade do monitor para cada olho, mais leve. Vale ao abrir o jogo, no modo sem bordas |
| `dlss.mode` | `game`, `dlaa`, `quality`, `balanced`, `performance` ou `ultra` |
| `latency.mode` | `on`, `boost`, `off` ou `game` |
| `frames.ratio` | `off`, `1:1`, `2:3`, `1:2`, `1:3`, `auto` ou `nvidia` |
| `comfort.turn_step` | 0 a 90 |
| `comfort.weapon_hand` | `left` ou `right` |
| `comfort.walk` | `head` ou `hand` |
| `comfort.reload` | `manual` ou `simple` |
| `comfort.hud` | `wrist`, `hologram`, `watch` ou `screen` |
| `hud.size` | 0,6 a 1,6: o tamanho do HUD na mão |
| `hud.places` | muda o layout do HUD na mão. Uma linha por pedaço: `mapa = [x, y, largura]`, de 0 a 1 no quadro, ou `= false` para ele ficar na tela. Os nomes são do jogo |
| `comfort.posture` | `standing` ou `seated` |
| `comfort.body_height`, `comfort.body_width` | 0,5 a 1,5 |
| `comfort.finger_ahead` | -0,1 a 0,1 |
| `comfort.vignette` | 0 a 1 |
| `comfort.drop_weapon` | `true` ou `false` |
| `comfort.body_tracking` | `true` ou `false`. Vale na hora; não muda nada se o headset não vê o corpo |
| `comfort.laser` | `true` ou `false` |
| `comfort.palm` | `button` ou `look` |
| `comfort.hold_weapon` | `grip` ou `keep`. Vale na hora |
| `comfort.body_items` | `true` ou `false`. Vale na hora. Sem a chave, o padrão do jogo |
| `image.max_width` | 640 a 7680 (o runtime também tem um limite) |
| `image.hdr` | `auto`, `sdr`, `hdr10`, `scrgb` |
| `image.white_nits` | 80 a 1000 |

- O arquivo é lido de novo quando muda (até meio segundo). Todas as chaves valem na hora.
- Fora do limite vira o limite; valor inválido vira o padrão; chave desconhecida é ignorada. Tudo com aviso no log.
- **Quem grava:** escreva num arquivo ao lado e troque o nome por cima. Um arquivo pela metade é ignorado, mas pode faltar
  um `enabled`. Para recentralizar, some 1 a `recenter`.
- Depois de uma falha definitiva (sem runtime, placa errada, saída pelo headset), o VR não volta sozinho: use o atalho de
  novo, ou grave `enabled = false` e depois `true`.

## Como funciona

```
 jogo ─► Streamline / FSR / XeSS ─► dxgi.dll do Windows
                                       │ gancho no Present: copia a imagem na fila do jogo e segue
                                       ▼
                               5 a 8 texturas nossas ──última pronta──► thread de VR ─► converte a cor ─► headset
```

**Os dois olhos.** Enquanto a câmera do jogo gira com a cabeça (`mb_vr::head::FOLLOWING`), a imagem vai numa camada de projeção:
cada olho com a pose e o campo de visão com que a imagem dele foi feita, e preto em volta. Sem isso (cena, modo foto,
F8 + T), é a tela parada. As duas usam a mesma superfície, então trocar não pisca.

O que o jogo liga:

| Peça | Para quê |
| --- | --- |
| `mb_vr::head::EYES` | ler as poses e campos de visão dos dois olhos do mesmo instante, e o olho principal |
| `Options::image_shot` | dizer de que olho é a imagem do `Present`, com que câmera foi feita e de que par |
| `Options::image_depth` | entregar a profundidade do mesmo quadro (opcional) |
| `Options::image_overlay` | entregar o HUD do mesmo quadro numa textura à parte, com alfa (opcional) |
| `Options::image_whole` | dizer se tudo isso é do quadro que está no `Present`. Se não, a imagem é recusada por até meio segundo e a anterior continua, só virando com a cabeça. O HUD é uma camada à parte e não conta: sem o dele, a imagem entra do mesmo jeito (opcional) |
| `Options::more_frames` | ligar os quadros entre os do jogo. Pedem `image_depth`, com os vetores de movimento se o jogo os tiver |
| `Options::ground` | dizer onde a pessoa está parada no jogo, sem a cabeça: a vinheta segue o que isso anda e gira |
| `Options::on_comfort` | receber `[comfort]`: giro, mão da arma e medidas do corpo |
| `Options::notice` | mostrar na tela do jogo o que um atalho mudou, sem esperar (opcional) |
| `Options::on_stereo` | receber o modo de 3D pedido, e recusar o que não tem |
| `Options::image_head` | sem `image_shot`: o olhar com que a imagem única foi feita |
| `Options::image_read` | dizer quando o jogo leu esse olhar; sem isto, vale a hora do `Present` (opcional) |
| `Options::image_scope` | dizer por que luneta a pessoa mira, e com que zoom (opcional) |

- Junte as partes por um número que não se repete. Um endereço que o jogo reaproveita dá imagem dupla depois de uma travada. O log conta
  os recusados a cada minuto.
- As duas imagens de um par vêm seguidas. Faltou uma, o par anterior continua.
- `EYES` traz os olhos como o headset informa. A correção do olhar de `SLOT` não entra.
- Quem transforma a captura no que cada olho recebe é uma `Stage` (`src/stereo.rs`), escolhida pelo modo.
- `Options::default_stereo` é o modo de quem não escreveu `stereo.mode`.
- `Options::depth_mode = false` num jogo sem o modo `depth`: o painel e o atalho não o oferecem, e quem o pediu no arquivo recebe
  `default_stereo`.

**O modo `depth`** (`src/rebuild.rs`, `shaders/olho.hlsl`). O jogo desenha uma imagem, da posição do olho principal e com
uma lente que cobre os dois. O outro olho sai dela:

1. cada ponto da profundidade vai para o lugar dele no outro olho; onde caem dois, vale o mais perto;
2. entre pontos da mesma superfície não ficam vãos;
3. onde o olho principal não vê (ao lado do que está perto), aparece o fundo. Nunca a cor do que está na frente.

**A lente** (`lens_for`) cobre os dois olhos e se abre mais uns 6° para o lado do outro: um braço ou o teto de um carro no canto
da vista dele só está na imagem do principal com uma lente mais aberta. Cobre o que está a 10 cm à frente ou mais; o que está
mais perto some aos poucos na borda. Trocou o olho principal, a lente troca de lado.

**O fundo sem a mão.** Braços e arma perto do rosto escondem muito. Por isso guardamos, à parte, o que está além de 90 cm:

- entra o que se vê agora; no resto fica o que já se viu ali, levado para a posição de agora;
- sai o que o olho principal vê que mudou: se ele enxerga além do que está guardado, aquilo não está mais lá;
- rente à mão, o que se vê é duvidoso (uma parte translúcida da arma parece fundo) e nunca substitui o que já se viu limpo;
- o guardado aparece com o brilho de agora, medido rente à mão, e é esquecido depois de 30 s sem ser visto;
- no meio segundo depois de trocar de modo nada é guardado: a imagem do jogo ainda está mudando;
- onde nunca se viu nada, vale a cor em volta, borrada;
- ao lado de uma superfície grande e perto, como o teto de um carro, continua a superfície. Ao lado de um braço, o fundo.

O jogo também anda sem a cabeça: diga onde a câmera está no mundo (`Depth::camera`), ou o guardado se perde a cada passo.

- **Mudou um shader?** Rode antes `MB_VR_WARP=1 cargo test -p mb-vr-d3d12`: usa a placa por software do Windows, e um erro não
  trava a de verdade. Todo laço tem um limite escrito no próprio shader.
- As mãos e a arma, que alguns jogos desenham com outra projeção, têm a conta delas (`stereo::Hands`).
- Vidro, fumaça e reflexos vão com a distância do que está gravado na profundidade: é o defeito que sobra. No
  Cyberpunk aparece no cabo translúcido de uma pistola.
- Um HUD já desenhado na imagem não tem profundidade própria: no olho reconstruído ele se deforma com a cena que está
  atrás, e letras pequenas podem sair picadas. Se o jogo puder, entregue-o em `Options::image_overlay`.
- Sem a profundidade do quadro, a mesma imagem vai aos dois olhos. O log diz quantas vezes, e quanto a GPU gastou.

**A camada** (`Options::image_overlay`, em qualquer modo) é posta sobre os dois olhos no último desenho, sem passar pela
reconstrução nem pelos quadros intermediários. Dois lugares (`stereo::Place`):

- `Panel`: num painel parado diante da cabeça, com a distância e a largura que o jogo disser. A imagem de cada olho vai ao
  headset no tamanho que ele pede, para a letra não perder pontos. Na tela parada, cobre a imagem toda;
- `Image`: ponto a ponto sobre a imagem, quando o jogo já desenhou a camada no lugar certo para cada olho.

**Quadros entre os do jogo** (`Options::more_frames`; `src/ahead.rs`, `shaders/adiante.hlsl`). O jogo faz 70 imagens por
segundo e o headset mostra 120. Nos quadros sem imagem nova, a última é refeita para onde a cabeça está agora:

1. a profundidade diz quanto cada ponto anda quando o olho anda. A posição da cabeça é a verdadeira, medida pelo headset: nada
   é adivinhado, nem quando ela para ou volta;
2. do vetor de movimento do jogo sai o que é da cabeça. O que sobra (gente, carros, andar pelo controle) segue no mesmo ritmo
   por até três imagens. O que está ao alcance do braço segue menos, e abaixo de 22 imagens por segundo nada segue: um
   braço que dobra rápido se rasgaria;
3. onde aparece o que estava escondido, continua o fundo.

**XeSS** (`xess`, `src/intel.rs`, só no monitor). A swapchain da Intel gera o quadro do meio, dá o ritmo e mostra. Ela precisa de uma
janela sem outra saída: é uma nossa, filha da do jogo e desativada, com uma thread só dela. Recebe a imagem com e sem o HUD, a
profundidade, os vetores e a câmera. O XeLL é obrigatório e não aceita outra baixa latência junto: enquanto ele vale,
`mb_latency::service::outside` para a nossa e a da NVIDIA. Cada imagem leva o número do quadro em que o jogo a entregou. Sem os arquivos
(`libxell.dll` e `libxess_fg.dll`), ou se ela falha, vale a Reprojeção, e o log diz isso uma vez.

**O ritmo** (`src/pace.rs`). O jogo é segurado para fazer sempre a mesma parte das imagens do headset (`[frames] ratio`), e cada
imagem, do jogo ou gerada, é levada ao horário em que vai aparecer. Nunca há de propósito mais de uma gerada por imagem do
jogo; se ele não alcança a taxa, os quadros que faltam são preenchidos, e uns segundos depois da escolha a tela diz quantos
faltam. O automático só troca de proporção quando ela dura: cair em menos de um minuto dobra a espera até tentar de novo. Quem segura é
`pace::PACE.wait()`, chamado pelo jogo logo antes de ler a cabeça.

Com uma imagem por olho, cada uma tem o seu gerador, e as duas do par contam como feitas no mesmo instante. Os vetores de movimento
precisam falar da imagem anterior **do mesmo olho**: `mb_fsr2::between` faz essa conta. Sem `nvngx_dlssg.dll`, ou se a da NVIDIA falha,
vale a Reprojeção, e o log diz isso uma vez.

Quem gera é um `ahead::Maker`. O nosso (`Ahead`) é uma conta, não uma IA; outro pode entrar no lugar. Ela roda na fila de cálculo
da placa, junto com o desenho do jogo: na de desenho, cada meio milissegundo nosso custava uns dois ao jogo, que ficava em 40 imagens
por segundo em vez de 53. Um formato de imagem em que o cálculo não escreve usa a fila de desenho.

O giro da cabeça já é corrigido pelo headset. O monitor não muda. Sem profundidade, a imagem fica parada como antes. O log diz
quantas imagens diferentes por segundo chegaram ao headset.

**A vinheta** (`src/comfort.rs`) só reage ao que o jogo anda e gira. Mexer a cabeça, girar por toque e viagens não contam.

**O olho principal** recebe a imagem original; o outro, a reconstruída. O teste (F8 + O) tem duas partes:

1. **mira**, se há um controle à vista: aparecem um anel distante e um ponto na ponta do controle. De olhos abertos, cubra o anel
   com o ponto e aperte F8 + O. A linha entre os dois passa pelo olho principal (`src/aim.rs`). É só uma sugestão: vale
   se nenhum olho foi escolhido antes. F8 + P pula;
2. **comparação**, que vale mais.

A comparação mostra a mesma cena das duas formas, em ordem
sorteada e sem dizer qual é qual: um som para a primeira, outro para a segunda. Quem usa fica com a que viu menos defeitos, e
a resposta é gravada em `stereo.main_eye`. Um minuto e meio sem tecla, ou sair do modo, termina sem mudar nada.

| Decisão | Por quê |
| --- | --- |
| Gancho **dentro das funções** da `dxgi.dll`, posto uma vez e nunca tirado | Fica embaixo do Streamline e da geração de quadros. Desligar troca só para onde ele vai. Na tabela virtual, a sobreposição da Steam guardava o nosso endereço como se fosse o do jogo: ou ela não aparecia, ou os dois se chamavam sem fim |
| Tabela achada por uma swapchain D3D11 por software, sem janela | É a mesma classe da swapchain do jogo. Nada toca no D3D12 nem na placa antes do jogo |
| **Thread própria** para o headset | `xrWaitFrame` bloqueia. Com o headset dormindo ou o runtime travado, o `Present` do jogo não espera nada |
| **Travada** não derruba o 3D | A última imagem fica no lugar dela no mundo, e a cabeça continua livre. Só depois de 2 s sem o jogo dizer nada vai para a tela parada. Menu, cena e câmera desligada avisam, e valem na hora ou em 60 ms. O log diz o motivo, a duração e quantos quadros |
| Só a última imagem **já pronta** na GPU | O quadro do headset nunca espera o do jogo. Jogo parado: a última imagem continua no lugar |
| Fila D3D12 própria, no device do jogo | O runtime de VR não disputa a fila do jogo |
| Sem referência à swapchain nem aos buffers | Uma só faria a troca de resolução do jogo falhar |
| Ganchos só depois de achar o headset | Sem headset, o jogo não é tocado |

**Entrar antes ou depois da swapchain:** antes, a fila de apresentação chega na criação. Depois, um gancho temporário anota
as filas em uso, e a certa é a que aparece dentro do objeto da swapchain.

**Cor:** 8 bits (sRGB), 10 bits (SDR ou HDR10) e ponto flutuante (scRGB) viram sRGB. Em HDR, tudo até 80% do branco é
exato, e o resto se acomoda sem estourar. Entrando depois de o jogo escolher a cor, 10 bits conta como HDR10 se o monitor
estiver em HDR; se errar, use `image.hdr`.

**Placa errada:** o OpenXR exige a mesma placa do jogo. Se não for, o VR não liga e o log diz as duas.

## Limites

- **Overlay da Steam** e contadores desenhados no `Present` não aparecem no headset: a cópia é anterior a eles.
- **No monitor, com quadros gerados,** a nossa saída cobre a do jogo, onde a Steam desenha. Com o painel dela aberto a nossa sai da
  frente (`mb_menu::store`). O que fica na tela com o painel fechado (o contador de quadros, o aviso de convite, a conversa presa, e o mesmo de
  outros programas) é achado comparando a imagem do jogo antes e depois do `Present`, na placa, e vai por cima de cada imagem nossa, também das
  geradas (`guest`). Limites: ele é do quadro anterior do jogo; um fundo translúcido traz com ele o pedaço do jogo que estava atrás; o contador
  conta os quadros do jogo, e não os gerados. Programa que entra no `Present` depois de nós já vem na nossa cópia: aparece,
  mas nas geradas anda alguns pontos com o jogo. **Só em DirectX 12:** em DirectX 11 e 9 esses avisos ainda ficam cobertos, e o convite se aceita
  na conversa, com Shift+Tab.
- **Geração de quadros do jogo:** funciona, mas aumenta o atraso, e a cabeça já andou quando ela aparece. Quem usa este crate
  pode desligá-la no `on_change` e usar `more_frames`.
- **Outro programa enganchou depois de nós:** os dois valem. Se ele devolver os bytes de antes ao sair, o nosso é posto de novo.
- **Runtime travado ao desligar:** os ganchos saem, mas a sessão antiga precisa terminar antes de ligar de novo.
- **Jogo parado dentro do `Present`:** a thread de VR não espera por ele; repete a última imagem até ele sair.
- **Placa parada por segundos:** o que ela ainda usa não é solto, porque isso derruba o driver. Essa memória fica reservada
  até o jogo fechar, e o VR desliga com aviso. Ele não volta sozinho; o atalho liga de novo.
- **Modo de 3D travado pelo jogo** (`Options::stereo_locked`): nem o arquivo nem o atalho o ligam. Vale o padrão, com aviso.
- Só a imagem: som, controles e foco da janela continuam os do PC.

## Testes

`cargo test -p mb-vr-d3d12` abre um jogo D3D12 de mentira (janela escondida, várias filas e threads) contra o runtime
OpenXR falso do `mb-vr` e confere todos os pixels. Não usa headset nem runtime de verdade.

- `MB_VR_PNG=<pasta>` grava o que o headset recebeu.
- `MB_VR_WARP=1` usa a placa por software do Windows. Shader novo roda primeiro assim.
- `MB_VR_DEPURAR=1` liga a camada de depuração do Direct3D 12 (recurso opcional "Ferramentas de Gráficos" do Windows), e um
  aviso dela reprova o teste. Com `=2` ela confere também o que os shaders leem, bem mais devagar.
  `a_camada_de_depuracao_ve_os_erros` prova que ela está ligada (rode sozinho: ele derruba o device). Num recurso solto com a placa usando, ela encerra o processo
  com o código `0x87D`.
- `tests/tela/parada.rs` trava o jogo dentro do `Present`: o headset segue no ritmo dele, com a última imagem.
- `tests/tela/queda.rs` repete, com o headset simulado (`mb-vr-sim`), a sequência que derrubou o driver em 26/12/2026.
- `-- --ignored --nocapture` mede o custo em 4K.
