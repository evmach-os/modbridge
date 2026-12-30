# ModBridge: instruções para a IA que trabalha neste repositório

Valem para qualquer IA e qualquer jogo. Leia antes de planejar, de escrever código e de passar uma tarefa a outro agente (copie para ele o
que se aplica: ele não vê a conversa).

Jogo novo: siga o guia [docs/CRIAR-CONECTOR.md](docs/CRIAR-CONECTOR.md). Antes do código, e em toda falha de um jogo que já existe:
[docs/DESCOBRIR-O-JOGO.md](docs/DESCOBRIR-O-JOGO.md).

## 1. No compartilhado primeiro

- Lógica nova nasce em `bridge/crates/`, com teste e sem citar nenhum jogo. No adaptador (`bridge/adapters/<jogo>`) fica só o que lê ou muda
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
- O resto da lista "Se o jogo tiver VR" do [COMPARTILHADO.md](docs/COMPARTILHADO.md). Uma etapa de VR só fecha com essa lista conferida item por item.

## 4. Antes de dizer que está pronto

- Olhe a imagem do jogo, e não só o log. Em VR, a dos dois olhos, conferindo o **tamanho** dela.
- Compare com estas regras o que outro agente entregou, antes de repassar como certo.
- Diga o que foi provado no jogo, o que é só teste e o que falta.

## 5. Cuidados

- Teste de jogo: só depois de um conjunto de mudanças pronto, num roteiro completo de até 5 minutos, na área isolada (`tools/janela-isolada.ps1`, que também tira o som), sem tomar foco, mouse ou teclado. Dark Souls III, só offline.
- Commit, push e tag só quando a pessoa pedir. Nenhum arquivo dos jogos ou da NVIDIA vai para o repositório ou o pacote.
- Código de terceiros só com licença que permita, e com crédito em `AVISOS-DE-TERCEIROS.md`.
- Textos e comentários em português simples.
