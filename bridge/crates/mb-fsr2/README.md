# mb-fsr2

Lê o que um jogo em Direct3D 12 entrega ao FSR 2 dele e deixa outro ampliador, como o DLSS do ModBridge, fazer o trabalho. Não conhece
nenhum jogo. Serve aos que têm o FSR 2 dentro do próprio motor, sem a biblioteca da AMD.

| Módulo | O que faz |
| --- | --- |
| `hooks` | Os ganchos na tabela de funções do Direct3D: só anotam, e repassam tudo |
| `views`, `layout`, `uploads`, `programs` | O que há em cada descritor, em cada posição de uma assinatura, nas memórias de constantes, e qual é cada programa |
| `passes` | Reconhece cada passo do FSR 2 pelos nomes que o programa traz, e confere as constantes |
| `feed` | Junta cor, profundidade, movimento e tremor num `Frame`, chama quem está em `hand_to`, e entrega a imagem na textura do jogo |
| `dlss` | O DLSS do ModBridge pronto para `hand_to`, com um histórico por olho |
| `between` | O movimento certo de cada olho, num jogo que desenha um olho e depois o outro |

- `watch` vem antes de o jogo criar a placa: o que já existia não é visto.
- `hand_to` recebe quem amplia. Se ele devolve `false`, vale o FSR 2 do jogo naquele quadro.
- `name_scene` diz o nome de um campo das constantes em que o motor guarda a câmera; elas chegam em `Frame::scene`.
- Reconhece os nomes do FSR 2.0. Um motor com outros nomes fica como estava.
- Para as provas, na compilação de testes: `MODBRIDGE_FSR2=<pasta>` guarda os programas; um arquivo `pede` nela pede a lista do que cada
  um recebe, e `foto`, as texturas de quatro quadros.
