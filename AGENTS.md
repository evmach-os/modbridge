# ModBridge: instruções para a IA que trabalha neste repositório

Valem para qualquer IA e qualquer jogo. Leia antes de planejar, de escrever código e de passar uma tarefa a outro agente (copie para ele o
que se aplica: ele não vê a conversa).

Jogo novo: siga o guia [docs/CRIAR-CONECTOR.md](docs/CRIAR-CONECTOR.md). Antes do código, e em toda falha de um jogo que já existe:
[docs/DESCOBRIR-O-JOGO.md](docs/DESCOBRIR-O-JOGO.md).

## 0. O que mora onde

| Repositório | O que mora nele |
| --- | --- |
| `modbridge` (este) | O programa, o bridge, o Studio e **tudo o que serve a mais de um jogo** (`bridge/crates`, `proto`, `docs`) |
| `modbridge-conectores` | Um conector por jogo: endereços, ganchos, nomes, botões, manifesto e o que ele aprendeu do jogo |
| `motor-llm` | A IA local: modelos, voz, transcrição, imagem e 3D |

Os três ficam lado a lado, na mesma pasta.

- **Se a mudança é do vizinho, faça lá**, e não um remendo aqui.
- Procure só um nível acima, e só por esses nomes. Mais longe, só se a pessoa pedir. Confira pelo endereço do git que é o repositório certo, e siga o `AGENTS.md` dele.
- Ler, alterar e testar no vizinho já é permitido: avise a pessoa. Commit, push e publicação continuam só a pedido, em cada um.
- Não desfaça nem misture o que estiver lá sem commit. Se o vizinho não estiver baixado, diga qual falta e como baixar ao lado; não baixe sem a pessoa pedir.
- **Nenhum mod de jogo entra no pacote do ModBridge**, e o nome de um jogo não entra no código dele.

## 1. No compartilhado primeiro

- Lógica nova nasce em `bridge/crates/`, com teste e sem citar nenhum jogo. No conector do jogo (`../modbridge-conectores/conectores/<id>`; o que ainda não mudou de casa está em `bridge/adapters/<jogo>`) fica só o que lê ou muda
  aquele jogo: endereços, ganchos, nomes e botões.
- Antes de criar, procure em [docs/COMPARTILHADO.md](docs/COMPARTILHADO.md) se já existe. Existe quase pronto? Amplie, não copie.
- No host vale o mesmo: um jogo que entra por DLL usa o `DllGameInstaller` e a tela comum.
- Criou ou mudou algo comum: atualize o COMPARTILHADO.md na mesma entrega.

### A lista inteira antes do código

- Itens, chefes, mapas, chaves, animações, comandos: ache onde o jogo guarda **todos** e leia a lista completa. Não espere a pessoa achar cada
  caso jogando.
- Conserte com uma regra que valha para todos os parecidos. Lista de casos só quando o caso for mesmo único, e dizendo isso.
- Prefira chamar a função que o próprio jogo usa a imitar o resultado dela.
- O que a regra não reconhecer vai para o log, uma vez, com o número.
- **Vale para tudo, e não só para o co-op:** antes de chamar o VR, ou qualquer parte, de pronto, tenha a lista de tudo o que existe nela (câmeras,
  veículos, armas fixas, chefes, cenas, quebra-cabeças, ações), com cada item marcado: provado, errado, falta fazer ou sem prova.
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
- O resto da lista "Se o jogo tiver VR" do [COMPARTILHADO.md](docs/COMPARTILHADO.md). Uma etapa de VR só fecha com essa lista conferida item por item.

## 4. Antes de dizer que está pronto

- Olhe a imagem do jogo, e não só o log. Em VR, a dos dois olhos, conferindo o **tamanho** dela.
- Compare com estas regras o que outro agente entregou, antes de repassar como certo.
- Diga o que foi provado no jogo, o que é só teste e o que falta.
- Não misture "falta fazer" com "falta conferir", nem diga que já dá para jogar o que nunca foi visto funcionando.

## 5. Cuidados

- Teste de jogo (com a regra 8): só depois de um conjunto de mudanças pronto, num roteiro completo de até 5 minutos, na área isolada (`tools/janela-isolada.ps1`, que também tira o som), sem tomar foco, mouse ou teclado. Dark Souls III, só offline.
- Commit, push e tag só quando a pessoa pedir. Nenhum arquivo dos jogos ou da NVIDIA vai para o repositório ou o pacote.
- Código de terceiros só com licença que permita, e com crédito em `AVISOS-DE-TERCEIROS.md`.
- Textos e comentários em português simples.

## 6. Que modelo usar

Definido por quem mantém o projeto, para qualquer computador. É uma preferência: se o modelo não estiver disponível, siga com o que houver e avise.

| Tarefa | Claude | Outra IA |
| --- | --- | --- |
| Difícil: achar a causa de um defeito, sincronizar o co-op, animação, VR, imagem, ler o jogo por dentro, decidir o desenho e conferir uma entrega | Opus 5.6 | O mais capaz para código |
| Bem definida: textos, documentação, notas da versão, rodar testes, juntar fotos e resultados, mudança repetida já decidida | Sonnet 5.6 | O rápido e mais barato |

- Ao passar uma tarefa a outro agente, escolha por esta tabela. No Claude Code já existem dois: `tarefa-dificil` (Opus) e `tarefa-definida` (Sonnet).
- Na dúvida, ou se a causa ainda não é conhecida, é difícil. Se a tarefa definida travar ou a causa for outra, ela volta para o modelo mais capaz.
- Não troque o modelo de uma tarefa no meio: quem já conhece o problema termina. Quem confere a entrega é o modelo mais capaz.
- Saiu uma versão mais nova da mesma linha? Use a mais nova.

## 7. Quantas frentes em paralelo

Não há número fixo. Quem coordena decide pelo que ganha com mais uma frente, pelo que ela custa e, por último, pela folga da máquina.

- **Cada frente gasta o dinheiro de quem usa.** O normal é um só fazendo direto. Abra outra só para trabalho grande, que não espere por ninguém, e feche-a assim que acabar.
  Máquina com folga não é motivo para abrir frente.
- **Relatório curto e uma vez só**, no fim: o que mudou de estado, a prova e o que falta. Ninguém relata que está esperando, nem relê o que outro já leu.
- **Meça antes de abrir outra frente**, por uns 10 segundos e com o trabalho normal rodando: processador, memória livre, placa de vídeo e disco. No Windows: `Get-CimInstance Win32_Processor` (`LoadPercentage`), `Get-CimInstance Win32_OperatingSystem` (`FreePhysicalMemory`) e `nvidia-smi`.
- **Há folga** com o processador abaixo de 60%, pelo menos 8 GB de memória livre e disco para mais uma compilação. Sem folga, não abra, mesmo que haja trabalho; se a máquina ficar lenta para a pessoa, reduza.
- **Mais uma só ajuda se tiver o que fazer sem esperar.** Se todas esperam a mesma coisa, diminua a fila em vez de abrir outra.
- Cada frente tem os seus arquivos. Duas não mexem no mesmo trecho ao mesmo tempo; o arquivo disputado passa por quem coordena.
- **Uma compilação pesada por vez e um jogo aberto por vez**, com fila entre as frentes. Medida de desempenho roda sozinha.
- Um limite que a pessoa der vale mais que esta conta. Diga a ela quantas frentes há e o que segura cada uma.

### Junte os testes que esperam

- Antes de abrir o jogo, veja o que as outras frentes têm para provar e **leve tudo o que couber na mesma abertura**, dentro do limite de tempo da regra 5.
- Use uma versão só, com tudo o que já entrou no código principal. O que ainda está numa cópia não entra.
- Cada teste diz do que precisa, quanto demora, e deixa tudo como achou. Primeiro os que pedem o estado intocado; por último os que podem derrubar o programa.
- Um que falha não impede os outros. Se o programa cair, o suspeito roda sozinho depois.
- Ficam separados: comparação com outra versão, medida de desempenho e gravação de imagem para mostrar.
- O resultado sai numa lista só: provado, falhou ou não deu para ver, com a prova.

## 8. Cada abertura do jogo precisa valer

Vale para todo jogo e todo agente. O que mais atrasa é o jogo aberto, um por vez, e não escrever código. A ferramenta que cobra isto é
`tools/abertura.py` (o começo dela diz como usar): sem o bilhete dela, não se abre o jogo.

1. **Prove no código tudo o que der, antes do jogo.** Cada abertura grava uma fita com o que o jogo disse à sala do co-op (`mb-coop`, `tape`). Defeito visto no
   jogo vira primeiro um teste com essa fita; o jogo entra para a prova final. O que a fita não mostra (imagem, animação, física) continua se provando no jogo.
2. **Abra só com a lista fechada:** itens ainda sem prova, roteiro ensaiado do começo ao fim sem o jogo, e jogo, sala e simulador da mesma versão.
   **O que já foi provado não se repete**, a não ser que o código daquela parte mude depois da prova.
3. **Uma versão por rodada, para todas as frentes.** Ela sai do código principal, de uma vez. Cada frente testa a sua cópia com os testes do código, e não compila outra
   versão para o jogo. Ficou pronto depois? Vai na próxima rodada.
4. **Duas tentativas por item.** Falhou, ou não deu para ver, duas vezes: pare de repetir. Ache a causa no código e anote o arquivo e a linha; só então o item volta à lista.
   Erro do roteiro também conta.

"Escrito", "testado" e "provado no jogo" são três estados. À pessoa, conte só o que mudou de estado, e não chame de corrigido o que ainda não foi visto no jogo.
