# ModBridge: instruções para a IA que trabalha neste repositório

Valem para qualquer IA e qualquer jogo. Leia antes de planejar, de escrever código e de passar uma tarefa a outro agente (copie para ele o
que se aplica: ele não vê a conversa).

Jogo novo: siga o guia [docs/CRIAR-CONECTOR.md](docs/CRIAR-CONECTOR.md). Antes do código, e em toda falha de um jogo que já existe:
[docs/DESCOBRIR-O-JOGO.md](docs/DESCOBRIR-O-JOGO.md).

## 0. O que mora onde

| Repositório | O que mora nele |
| --- | --- |
| `modbridge` (este) | O programa, o bridge, o Studio e o **Kit**, que é tudo o que serve a mais de um jogo (`bridge/crates`, `proto`, `docs`) |
| `modbridge-conectores` | Um conector por jogo: endereços, ganchos, nomes, botões, manifesto e o que ele aprendeu do jogo |
| `motor-llm` | A IA local: modelos, voz, transcrição, imagem e 3D |

**Os três nomes:** **ModBridge** é o programa que a pessoa abre. **Kit** são as peças que servem a mais de um jogo (`bridge/crates`), e cada conector leva dentro dele as que usa.
**Conector** é o que é só de um jogo. O Kit mora neste repositório.

Os três ficam lado a lado, na mesma pasta.

- **Se a mudança é do vizinho, faça lá**, e não um remendo aqui.
- Procure só um nível acima, e só por esses nomes. Mais longe, só se a pessoa pedir. Confira pelo endereço do git que é o repositório certo, e siga o `AGENTS.md` dele.
- Ler, alterar e testar no vizinho já é permitido: avise a pessoa. Commit, push e publicação continuam só a pedido, em cada um.
- Não desfaça nem misture o que estiver lá sem commit. Se o vizinho não estiver baixado, diga qual falta e como baixar ao lado; não baixe sem a pessoa pedir.
- **Nenhum mod de jogo entra no pacote do ModBridge**, e o nome de um jogo não entra no código dele.

## 1. Kit primeiro

- Lógica nova nasce em `bridge/crates/`, com teste e sem citar nenhum jogo. No conector do jogo (`../modbridge-conectores/conectores/<id>`) fica só o que lê ou muda
  aquele jogo: endereços, ganchos, nomes e botões.
- Antes de criar, procure em [docs/KIT.md](docs/KIT.md) se já existe. Existe quase pronto? Amplie, não copie.
- No host vale o mesmo: um jogo que entra por DLL usa o `DllGameInstaller` e a tela comum.
- Criou ou mudou algo do Kit: atualize o KIT.md na mesma entrega.
- **Achou algo do lado errado?** Código de um jogo que serviria a outro vai para o Kit; o que é de um jogo só sai do Kit e do programa. Muda **na mesma entrega**, com teste, e
  o que já estava provado no jogo é reconferido. Não deixe para a próxima versão.

### A lista inteira antes do código

- Itens, chefes, mapas, chaves, animações, comandos: ache onde o jogo guarda **todos** e leia a lista completa. Não espere a pessoa achar cada
  caso jogando.
- Conserte com uma regra que valha para todos os parecidos. Lista de casos só quando o caso for mesmo único, e dizendo isso.
- Prefira chamar a função que o próprio jogo usa a imitar o resultado dela.
- Procure um mod que já resolveu aquilo e use-o como **guia, nunca como dependência** ([como](docs/DESCOBRIR-O-JOGO.md)).
- O que a regra não reconhecer vai para o log, uma vez, com o número.
- **Vale para tudo, e não só para o co-op:** antes de chamar o VR, ou qualquer parte, de pronto, tenha a lista de tudo o que existe nela (câmeras,
  veículos, armas fixas, chefes, cenas, quebra-cabeças, ações), com cada item numa das situações da regra 8.
- **O começo do jogo não prova o resto.** Passe pela lista inteira com saltos entre capítulos e fotos, sem depender da pessoa jogar a campanha.

## 2. Todo jogo novo já nasce com

Entram no plano e na primeira versão, e não depois:

- **Upscaler:** DLSS e DLAA do ModBridge, com nitidez. O do próprio jogo continua disponível.
- **Quadros gerados:** as duas opções, NVIDIA e Reprojeção.
- **Baixa latência:** a do ModBridge, com a da NVIDIA quando a placa tiver.
- **Escolhas na tela Jogar**, com o jogo igual ao original quando estão desligadas.
- **Saves e opções separados** dos da pessoa, que nunca são alterados.

Se uma delas não for possível ou não ajudar num jogo, diga isso à pessoa com a medida, antes de seguir. Não deixe de fora em silêncio.

## 3. Se o jogo tiver VR (nem todo jogo precisa ter)

Desde a primeira imagem nos dois olhos:

- **Cada olho desenhado na resolução que o headset pede** (sem essa informação, a do Quest 3: 2064 x 2208), na proporção e no campo de visão
  dele. Nunca na do monitor, nem esticada ou cortada a partir dela.
- Dois olhos do mesmo instante, com a distância entre eles vinda do headset.
- Desempenho medido só nessa resolução, na versão final.
- **Do começo ao fim no headset:** todo trecho em que a pessoa controla o personagem é jogável em VR, com a vista nos olhos dele, inclusive em
  veículo, chefe e arma fixa. Mandar a pessoa passar um trecho no monitor não é solução: é defeito.
- O resto da lista "Se o jogo tiver VR" do [KIT.md](docs/KIT.md). Uma etapa de VR só fecha com essa lista conferida item por item.

## 4. Antes de dizer que está pronto

- Olhe a imagem do jogo, e não só o log. Em VR, a dos dois olhos, conferindo o **tamanho** dela.
- Compare com estas regras o que outro agente entregou, antes de repassar como certo.
- Diga o que foi provado no jogo, o que é só teste e o que falta.
- Não misture "falta fazer" com "falta conferir", nem diga que já dá para jogar o que nunca foi visto funcionando.

## 5. Cuidados

- Commit, push e tag só quando a pessoa pedir. Nenhum arquivo dos jogos ou da NVIDIA vai para o repositório ou o pacote.
- Código de terceiros só com licença que permita, e com crédito em `AVISOS-DE-TERCEIROS.md`.
- Textos e comentários em português simples.

## 6. Que modelo usar

Definido por quem mantém o projeto, para qualquer computador. É uma preferência: se o modelo não estiver disponível, siga com o que houver e avise.

| Tarefa | Claude | Outra IA |
| --- | --- | --- |
| Difícil: achar a causa de um defeito, sincronizar o co-op, animação, VR, imagem, ler o jogo por dentro, decidir o desenho e conferir uma entrega | Opus 5.6 | O mais capaz para código |
| Bem definida: textos, documentação, notas da versão, rodar testes, juntar fotos e resultados, mudança repetida já decidida | Sonnet 5.6 | O rápido e mais barato |

- Esta tabela diz o modelo de quem **já foi escolhido** pela regra 7. Ela não manda abrir agente. No Claude Code: `tarefa-dificil` (Opus) e `tarefa-definida` (Sonnet).
- Na dúvida, ou se a causa ainda não é conhecida, é difícil. Se a tarefa definida travar ou a causa for outra, ela volta para o modelo mais capaz.
- Não troque o modelo de uma tarefa no meio: quem já conhece o problema termina. Quem confere a entrega é o modelo mais capaz.
- Saiu uma versão mais nova da mesma linha? Use a mais nova.

## 7. Quem faz: a principal ou um agente

A principal é a IA que fala com a pessoa. **O normal é ela fazer direto:** cada agente gasta o dinheiro de quem usa e não vê a conversa.

| Situação | Quem faz |
| --- | --- |
| Achar a causa, decidir o desenho, mexer em código que várias partes usam | Principal |
| Tarefa curta, mesmo que simples: explicar custa mais que fazer | Principal |
| O próximo passo depende da resposta | Principal |
| Juntar o código, fazer a versão, abrir o jogo, conferir a entrega | Sempre a principal |
| Uma família inteira (regra 8), sem arquivo em comum com outra frente | Agente do modelo mais capaz, na cópia dele |
| Trabalho longo, repetido e já decidido | Agente do modelo mais barato |
| Ler muitos arquivos para tirar uma conclusão só | Agente que só lê |
| Revisão depois de 4 falhas (regra 8) | Agente do modelo mais capaz que **não** participou das tentativas |

- **No máximo 2 agentes ao mesmo tempo**, a não ser que a pessoa peça mais, e só com folga: processador abaixo de 60% e 8 GB de memória livre. Acabou, feche.
- **Uma sessão só por pasta.** Antes de escrever, veja se há outra mexendo nela (`git status`, lista de sessões). Se houver, a segunda só lê ou trabalha em outra cópia.
- **Uma compilação pesada por vez e um jogo aberto por vez**, com fila. Medida de desempenho roda sozinha.
- **O agente recebe por escrito:** o objetivo; os arquivos dele e os que não pode tocar; o que já foi provado e o que já foi descartado (`abertura.py ficha`); o que prova que
  acabou; e que não abre o jogo nem faz commit.
- **O agente devolve uma vez só, no fim:** o que mudou por arquivo, o resultado real dos testes, o que é suposição e o que falta. A principal confere no código antes de repassar.

## 8. Do pedido ao pronto

Vale para todo jogo e todo agente. A ferramenta `tools/abertura.py` cobra isto (o começo dela diz como usar): sem o bilhete dela, não se abre o jogo.

### O ciclo

1. **Lista.** Leia do jogo tudo o que existe na família (chefes, portas, veículos...) e ponha cada item na ferramenta, com o peso dele: **trava** (impede de avançar), **visivel** (defeito que se
   nota) ou **acabamento**. É uma lista só: os documentos saem dela (`documento`).
2. **Código da família inteira**, com uma regra só. Primeiro as que travam.
3. **Teste sem o jogo**, com a fita de uma abertura quando houver (`mb-coop`, `tape`). Passou: `pronto`.
4. **Uma abertura para várias famílias prontas**, com uma versão só, feita do código principal. Até 10 minutos, na área isolada (`tools/janela-isolada.ps1`, que também tira o som), sem tomar
   foco, mouse ou teclado. Jogo com servidor online ou proteção contra trapaça: só offline.
5. **Falhou?** Só aquele item volta ao passo 3, pelo caminho do erro. As outras famílias continuam: um defeito não para o resto.

A versão está pronta quando, na frente dela, nenhum item **trava** ou **visivel** está fora de **provado** (`lista --parte P`). O de **acabamento** só segura se a pessoa quiser; conte a ela quais ficaram.

### Uma frente por vez

Frente é uma parte grande do jogo, como o co-op ou o VR. Duas ao mesmo tempo disputam o jogo aberto, mexem no mesmo código e escondem qual mudança causou um defeito.

- **Uma frente principal por vez, e a versão sai quando ela fica completa**, sem esperar a outra. A que falta aparece na tela Jogar como "em desenvolvimento", desligada, e isso é dito nas notas da versão.
- **A frente parada não pode quebrar.** No fim de cada grupo, uma conferência curta dela. O co-op é sempre conferido também com alguém em VR, se o jogo tiver os dois.
- **O que as duas dividem se decide no começo**, para não refazer: o amigo pode estar em VR, com cabeça e mãos próprias.
- **A ordem depende do jogo**, e quem decide é a pessoa. Recomende assim:

| Situação | Primeiro |
| --- | --- |
| Uma está bem mais perto do fim | Essa |
| Jogo novo, com as duas | Uma prova curta de cada, para achar o impossível; depois o co-op, que obriga a descobrir como o jogo guarda tudo |
| O jogo já tem co-op próprio que funciona bem, ou o VR é o motivo do conector | VR |

### A situação de cada item

Quem a decide é a ferramenta, pelo que foi anotado. Não invente outra, nem use "sem prova" ou "pendente" no lugar dela.

| Situação | O que quer dizer |
| --- | --- |
| **falta fazer** | Não tem código. Só se diz depois de procurar, com o que se procurou anotado (`codigo ID nao --procurei`) |
| **feito, falta testar** | Tem código, e o jogo ainda não o julgou |
| **recusado** | Testado no jogo e errado, sem conserto novo |
| **corrigido, falta testar** | Já foi recusado; o conserto está no código, e o jogo ainda não o julgou |
| **provado** | Visto no jogo, e o código dele não mudou depois |
| **não se sabe** | Ninguém conferiu se tem código. Resolva antes de planejar (`codigo ID sim --onde ARQ:LINHA`) |

- **Meio feito não existe:** divida em dois itens.
- **Anote na hora**, e não no fim do dia: `codigo`, `pronto`, `causa`, `conserto`, `resultado`. Falha contada só na conversa se perde.
- **As contas nunca voltam a zero:** quantas vezes foi recusado, quantos consertos não resolveram, quantas aberturas se perderam por erro do roteiro e quantas foram só para medir (`resultado ID mediu`).
- **Uma abertura perdida não apaga um recusado.** Só o conserto, ou a prova, muda a situação dele.

### O roteiro também erra

- **Antes de julgar, ele confere que a situação existe**, e escreve `PREMISSA ID` com o que leu do jogo: "o segundo jogador está no alto, a 4 m do chão". Sem isso, o resultado não diz nada.
- A situação não existiu: é **não deu**, e o erro é do roteiro. Não mexa no código do jogo por causa dele.
- Ensaie o roteiro do começo ao fim sem o jogo. Primeiro os itens que pedem o estado intocado; por último os que podem derrubar o programa. Um que falha não impede os outros.
- **O que já foi provado não se repete**, a não ser que o código daquela parte mude.
- Ficam separados: comparação com outra versão, medida de desempenho e gravação para mostrar.

### O caminho de um erro

1. **Olhe a prova inteira antes de pensar no conserto:** a situação existiu? A versão era a certa? O código novo rodou? Só depois disso o defeito é do código.
2. **Causa é o que um teste mostra.** Ele falha com o defeito, pelo motivo certo, e passa com o conserto (`causa`, depois `conserto`). O que teste nenhum mostra (imagem, física, placa de vídeo)
   pede uma medida do jogo que aponte a causa.
3. **O resto é suspeita**, e se diz assim. Ela dá direito a uma abertura só para **medir**, com a resposta que a derrubaria escrita antes. Meça de uma vez tudo o que separa as causas possíveis.
4. **Uma mudança por causa.** O conserto que não resolveu sai do código antes do próximo: consertos empilhados escondem a causa.
5. **Procure os parecidos.** Achou a causa, veja onde mais o mesmo erro existe e conserte pela regra da família.
6. **Duas tentativas** e o item para até ter causa. Erro do roteiro também conta. Depois do conserto, vale uma abertura.
7. **Quatro falhas ao todo:** pare. Quem não participou lê a `ficha` e escreve a revisão: cada coisa que se deu por certa, como se sabe, o que foi descartado e a causa que sobra. Conte à pessoa.

### O que dizer à pessoa

- Use as situações acima, com o mesmo nome, **uma tabela para cada uma** e as partes separadas (co-op, VR). `lista --parte P --tudo` e `documento` já saem assim.
- No recusado e no corrigido, diga sempre **quantas vezes foi recusado e quantos consertos não resolveram**.
- Conte só o que mudou de situação, com a prova. "Corrigido" sozinho não se diz: é "corrigido, falta testar" até ser visto no jogo.
