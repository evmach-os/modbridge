# ModBridge: instruções para a IA que trabalha neste repositório

Valem para qualquer IA e qualquer jogo. Leia antes de planejar, de escrever código e de passar uma tarefa a outro agente (copie para ele o
que se aplica: ele não vê a conversa).

Jogo novo: siga o guia [docs/CRIAR-CONECTOR.md](docs/CRIAR-CONECTOR.md). Para descobrir como um jogo funciona por dentro:
[docs/DESCOBRIR-O-JOGO.md](docs/DESCOBRIR-O-JOGO.md).

**O tamanho do processo.** Isto é um programa de mods para jogar com amigos. Queremos o mod o melhor possível, com o processo mais leve que dê conta. Na dúvida
entre mais uma conferência e deixar a pessoa jogar, deixe jogar. Estas regras valem por cima de preferências gerais que peçam listas completas, provas
ou testes para tudo, só no ModBridge e nos conectores.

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

- Lógica nova nasce em `bridge/crates/`, sem citar nenhum jogo, e com teste quando for das partes da regra 8. No conector do jogo (`../modbridge-conectores/conectores/<id>`) fica só o que lê ou muda
  aquele jogo: endereços, ganchos, nomes e botões.
- Antes de criar, procure em [docs/KIT.md](docs/KIT.md) se já existe. Existe quase pronto? Amplie, não copie.
- No host vale o mesmo: um jogo que entra por DLL usa o `DllGameInstaller` e a tela comum.
- Criou ou mudou algo do Kit: atualize o KIT.md na mesma entrega.
- **Achou algo do lado errado?** Código de um jogo que serviria a outro vai para o Kit; o que é de um jogo só sai do Kit e do programa. Muda **na mesma entrega**.
  Não deixe para a próxima versão.

### Uma regra, e não um conserto por caso

- Conserte com uma regra que valha para todos os parecidos. Lista de casos só quando o caso for mesmo único, e dizendo isso.
- **Jogo novo começa pelas listas:** antes do código, extraia o que der (personagens, itens, mapas, portas, animações, endereços) para `dados/`, no conector
  ([como](https://github.com/evmach-os/modbridge-conectores/blob/main/docs/DADOS.md)). Depois, **olhe primeiro na lista**; se não estiver lá ou parecer errado, extraia de novo,
  quantas vezes precisar, e corrija a lista. O que não der para extrair fica escrito como falta, e não trava o resto.
- Num conector que já existe, levantar tudo só vale quando a regra precisa disso, ou quando o defeito trava o jogo.
- Prefira chamar a função que o próprio jogo usa a imitar o resultado dela.
- Procure um mod que já resolveu aquilo e use-o como **guia, nunca como dependência** ([como](docs/DESCOBRIR-O-JOGO.md)).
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
- **Do começo ao fim no headset:** todo trecho em que a pessoa controla o personagem é jogável em VR, com a vista nos olhos dele, inclusive em
  veículo, chefe e arma fixa. Mandar a pessoa passar um trecho no monitor não é solução: é defeito.
- O resto da lista "Se o jogo tiver VR" do [KIT.md](docs/KIT.md). Use-a como lembrete do que costuma faltar.

## 4. Antes de dizer que está pronto

- Diga em poucas linhas o que foi visto no jogo, o que só passou em teste e o que falta. Não diga que funciona o que nunca foi visto funcionando.
- Mudou a imagem? Olhe a imagem, e não só o log. Em VR, a dos dois olhos e o **tamanho** dela.
- Confira o que outro agente entregou antes de repassar como certo.

## 5. Cuidados

- Commit, push e tag só quando a pessoa pedir. Nenhum arquivo dos jogos ou da NVIDIA vai para o repositório ou o pacote.
- Código de terceiros só com licença que permita, e com crédito em `AVISOS-DE-TERCEIROS.md`.
- **Os saves e as opções da pessoa nunca são tocados.** Teste com saves de prova, e jogo com servidor online ou proteção contra trapaça só offline.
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
| Uma parte grande, sem arquivo em comum com outra frente | Agente do modelo mais capaz, na cópia dele |
| Trabalho longo, repetido e já decidido | Agente do modelo mais barato |
| Ler muitos arquivos para tirar uma conclusão só | Agente que só lê |

- **No máximo 2 agentes ao mesmo tempo**, a não ser que a pessoa peça mais, e só com folga: processador abaixo de 60% e 8 GB de memória livre. Acabou, feche.
- **Uma sessão só por pasta.** Antes de escrever, veja se há outra mexendo nela (`git status`, lista de sessões). Se houver, a segunda só lê ou trabalha em outra cópia.
- **Uma compilação pesada por vez e um jogo aberto por vez**, com fila. Medida de desempenho roda sozinha.
- **O agente recebe por escrito:** o objetivo; os arquivos dele e os que não pode tocar; o que já se sabe e o que já foi descartado; quando acabou; e que não abre o jogo nem faz commit.
- **O agente devolve uma vez só, no fim:** o que mudou por arquivo, o resultado real dos testes, o que é suposição e o que falta. A principal confere no código antes de repassar.

## 8. Do pedido ao pronto

1. **Faça** a mudança.
2. **Teste o essencial.** Teste automático só para o que quebra fácil ou já quebrou: co-op, saves, instalação, atualização e contas que não dá para ver a olho. Mudança
   pequena, texto, tela simples e ajuste de imagem não pedem teste novo. Os que já existem rodam sozinhos no GitHub: aqui, rode só os do que mudou, uma vez.
3. **Abra o jogo uma vez**, veja se funciona e tire uma foto. Não precisa de roteiro, ensaio, bilhete nem lista. Um roteiro automático só quando sair mais barato do que
   abrir e olhar. Se não der para abrir, ou a pessoa preferir jogar ela mesma, siga e diga que não foi visto.
4. **Publique quando a pessoa pedir**, somando 1 ao último número da versão, sem `-beta`. As notas dizem o que não foi testado.
5. **Deu errado jogando?** A pessoa manda o log, e se conserta. Quem quiser volta à versão anterior do mod, na tela Jogar.

**O que não pode falhar**, e por isso merece cuidado mesmo que demore: não perder nem alterar saves, não derrubar o jogo, instalar e remover sem estragar a pasta, atualizar sem
quebrar, e não abrir brecha na máquina de ninguém. O resto pode sair com defeito pequeno conhecido, dito nas notas.

### Quando algo dá errado

- Primeiro veja se o teste criou mesmo a situação e se a versão era a certa. Depois ache a causa no código. Diga "suspeita" enquanto for suspeita.
- **Falhou duas vezes?** Pare e conte à pessoa: o que tentou, o que acha que é e o que recomenda. Ela decide se vale insistir.
- O conserto que não resolveu sai do código antes do próximo.
- Não repita o que já passou, a não ser que aquele código mude.

### Ao abrir o jogo

- Na área isolada (`tools/janela-isolada.ps1`, que também tira o som), sem tomar foco, mouse ou teclado de quem está usando o computador. Até 10 minutos.
- Avise antes. Com outra sessão na mesma máquina, combinem a vez: com um jogo aberto, ninguém compila nem testa na placa.

### Uma frente por vez

- Frente é uma parte grande, como o co-op ou o VR. Faça uma por vez, e publique quando ela servir para jogar. A que falta aparece na tela Jogar como "em desenvolvimento", desligada.
- Quem decide a ordem é a pessoa. O que as duas dividem se pensa no começo: o co-op funciona com VR e com monitor, em qualquer
  combinação.

### O que dizer à pessoa

- Curto: o que mudou para quem joga, o que não foi testado e o que ela precisa decidir.
- **Falta fazer**, **falta testar** e **visto no jogo** são coisas diferentes. Essas três bastam.

`tools/abertura.py`, a lista com situação e histórico de cada item, continua disponível para um trabalho muito grande. **É opcional**, e nada depende dela.
