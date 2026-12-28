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
| Câmera do jogo com a cabeça, sem o balanço da respiração, e com que cabeça cada imagem foi feita | `mb-vr` (`camera`, `history`) |
| Contas das lentes, painel do HUD e marcadores, e de que quadro é cada HUD | `mb-vr` (`lens`, `hud`, `pairs`) |
| Trocar entre qualidade e desempenho sem misturar imagens | `mb-vr-d3d12` (`two_eyes`, `one_eye`) |
| Recusar uma imagem com partes de quadros diferentes | `mb-vr-d3d12` (`whole`) |
| Luneta que amplia só no vidro | `mb-vr-d3d12` (`scope`) |
| Da abertura do jogo ao mundo sem teclado | `mb-vr-d3d12` (`begin`) |
| HUD no pulso, como um relógio | `mb-vr-d3d12` (`wrist`) |
| Gestos, coldres (sacar segurando, guardar ao soltar ou ao levar de volta), dedos, andar pela cabeça ou pela mão | `mb-vr-hands` |
| Braço, tronco fora do rosto, seguir a arma, canhoto, mira pela mão, arma pronta, ameaçar | `mb-vr-hands` |
| Tocar telas com o dedo | `mb-vr-hands` (`touch`) |
| Escolher o que a mão quer e responder diálogos apontando | `mb-vr-hands` (`reach`) |
| O VR na API `vr.*` dos mods | `mb-vr-api` |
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

## O que fica em cada jogo

No Cyberpunk já não há conta ou regra que serviria a outro jogo. Ficam lá:

- os ganchos, os endereços e a conferência da versão;
- os nomes (ossos, peças da arma, telas) e as medidas tiradas do jogo (vidro da luneta, partes do HUD);
- que botão ou pedido cada gesto vira, e as respostas às perguntas das partes comuns;
- esconder os efeitos de tela, e ler o save, o menu e as opções dele.
