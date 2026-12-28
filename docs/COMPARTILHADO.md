# Funcionalidades compartilhadas entre jogos

**Requisito:** toda funcionalidade fica no compartilhado (`bridge/crates/`), pronta para qualquer jogo usar. No adaptador do jogo
(`bridge/adapters/<jogo>*`) só entra o que lê ou muda aquele jogo: endereços, ganchos, nomes e botões.

- Cada jogo usa só o que quiser. Ter VR, por exemplo, não é obrigatório.
- Uma conta ou regra que serviria a outro jogo nasce no compartilhado, com teste, sem citar nenhum jogo.
- Uma funcionalidade só está pronta quando a parte comum dela saiu do jogo em que nasceu.

## O que já é compartilhado

| Parte | Onde |
| --- | --- |
| Headset, controles, vibração, distância entre os olhos | `mb-vr` |
| Imagem no headset, tela grande, painel, conforto, atalhos, centralizar ao entrar no mundo | `mb-vr-d3d12` |
| Segundo olho a partir da profundidade (modo desempenho) | `mb-vr-d3d12` (`rebuild`) |
| Quadros gerados pelo ModBridge | `mb-vr-d3d12` (`ahead`, `pace`) |
| Controlar a geração de quadros do jogo (DLSS, FSR, XeSS) e histórico do DLSS por olho | `mb-framegen` |
| Gestos, coldres, dedos, andar pela cabeça ou pela mão, braço e postura | `mb-vr-hands` |
| Regras de gestos feitas em C# | `mb-vr-rules` |
| Headset simulado para os testes | `mb-vr-sim` |

O `mb-vr-d3d12` só atende jogos em **DirectX 12**. Em outra API é preciso primeiro uma captura equivalente.

## O que cada jogo entrega para usar

Só o que as funcionalidades escolhidas pedirem.

- [ ] A câmera do jogo com a pose da cabeça, e a pose usada em cada imagem.
- [ ] Os dois olhos desenhados pelo jogo (qualidade), ou uma imagem que cubra os dois (desempenho).
- [ ] Profundidade, vetores de movimento e câmera do mesmo quadro da imagem.
- [ ] O HUD separado da imagem, com transparência, e onde fica cada parte dele.
- [ ] Os ossos dos braços e das mãos, e a arma na mão.
- [ ] O que cada gesto faz: um botão ou um pedido ao jogo.
- [ ] Se há um menu ou carregamento na frente, para mostrar a tela grande.

## Se o jogo tiver VR, a pessoa encontra

- [ ] Em **Jogar**: abrir em VR sem teclado, escolher qualidade ou desempenho e para onde andar.
- [ ] Resolução do headset por olho, sem mudar a opção gravada do jogo.
- [ ] A distância entre os olhos vinda do headset.
- [ ] Vista centralizada ao entrar no mundo; menus em tela grande, mundo em 3D.
- [ ] Mãos que seguem o controle, cotovelo sempre um pouco dobrado, sem salto ao sacar ou guardar a arma.
- [ ] Painel e saída do VR pelo controle.

## Antes de dizer que está pronto

- [ ] Os testes no jogo conferem a **imagem** (em VR, a dos dois olhos), e não só o log e os quadros por segundo.
- [ ] As opções e os saves da pessoa ficam idênticos depois do teste.
- [ ] Numa versão desconhecida do jogo, nada liga e o motivo aparece no log.

## Ainda preso ao Cyberpunk

Vai para o compartilhado antes do segundo jogo:

- `TODO(fase-11, comum)`: tronco fora do rosto, dedos desenhados e seguir a arma (`cyberpunk-hands`).
- `TODO(fase-11, comum)`: toque com o dedo e escolha do objeto perto da mão (`cyberpunk-touch`, `cyberpunk-reach`).
- `TODO(fase-11, comum)`: juntar o HUD ao quadro certo e trocar entre qualidade e desempenho (`cyberpunk-hud`, `cyberpunk/dll`).
- `TODO(fase-11, comum)`: HUD no pulso, como um relógio: aparece com as costas da mão viradas para a pessoa e o olhar nela.
