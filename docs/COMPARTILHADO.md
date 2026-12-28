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
| Reprojeção: quadros gerados pelo ModBridge, na fila de cálculo da placa, sem parar o desenho do jogo | `mb-vr-d3d12` (`ahead`, `pace`) |
| Geração de quadros da NVIDIA (o modelo dela, chamado pelo ModBridge), um gerador por olho, sem a do jogo | `mb-dlss` (`middle`), `mb-vr-d3d12` (`halfway`) |
| DLSS do ModBridge, com Ray Reconstruction, um histórico por olho e nitidez ajustável, em DirectX 11 e 12 | `mb-dlss` |
| Baixa latência do ModBridge, em DirectX 11 e 12: pelo driver (Reflex) na NVIDIA, com a nossa espera nas outras placas | `mb-latency` |
| Pôr a nossa no lugar do Reflex do jogo, e devolver o dele ao sair | `mb-framegen::reflex` |
| Controlar a geração de quadros do jogo (DLSS, FSR, XeSS) e histórico do DLSS por olho | `mb-framegen` |
| Escolher quadros gerados, DLSS e baixa latência em Jogar e no painel do headset, sem o menu do jogo | `mb-vr-d3d12` (`config`, `panel`) |
| Cada modo do DLSS com o tamanho certo, mesmo com um ajuste por jogo no driver da NVIDIA | `mb-framegen::scale` |
| Câmera do jogo com a cabeça, sem o balanço da respiração, e com que cabeça cada imagem foi feita | `mb-vr` (`camera`, `history`) |
| Contas das lentes, painel do HUD e marcadores, e de que quadro é cada HUD | `mb-vr` (`lens`, `hud`, `pairs`) |
| Trocar entre qualidade e desempenho sem misturar imagens | `mb-vr-d3d12` (`two_eyes`, `one_eye`) |
| Recusar uma imagem com partes de quadros diferentes | `mb-vr-d3d12` (`whole`) |
| Luneta que amplia só no vidro | `mb-vr-d3d12` (`scope`) |
| Da abertura do jogo ao mundo sem teclado | `mb-vr-d3d12` (`begin`) |
| HUD na mão, em holograma ou como relógio, com layout que muda e itens que se tocam com o dedo | `mb-vr-d3d12` (`wrist`) |
| Gestos, coldres (sacar segurando, guardar ao soltar ou ao levar de volta), dedos, andar pela cabeça ou pela mão | `mb-vr-hands` |
| Braço, tronco fora do rosto, seguir a arma, canhoto, mira pela mão, arma pronta, ameaçar | `mb-vr-hands` |
| O corpo da pessoa (tronco, cotovelos e pernas), pelo headset ou por rastreadores, completado pelas nossas contas | `mb-vr` (`body`), `mb-vr-hands` (`person`) |
| Tocar telas com o dedo | `mb-vr-hands` (`touch`) |
| Escolher o que a mão quer e responder diálogos apontando | `mb-vr-hands` (`reach`) |
| O VR na API `vr.*` dos mods | `mb-vr-api` |
| Regras de gestos feitas em C# | `mb-vr-rules` |
| Headset simulado para os testes | `mb-vr-sim` |
| Num jogo em DirectX 11, no monitor: entregar a imagem ao DLSS e à geração, com o HUD separado e nítido, a janela sem bordas e avisos na tela | `mb-d3d11` |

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
