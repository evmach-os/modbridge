# Descobrir como um jogo funciona

Como achar **todos** os itens, chefes, mapas, chaves, animações e comandos de um jogo de uma vez, no próprio jogo, em vez de esperar que a
pessoa encontre cada falha jogando. Serve a pessoas e a IA, para qualquer jogo. O passo a passo do conector está em
[CRIAR-CONECTOR.md](CRIAR-CONECTOR.md).

## 1. Como achar a lista completa, quando ela for precisa

Num jogo novo, é o primeiro passo. Num conector que já existe, vale para o que trava o jogo ou quando a regra precisa de todos os casos; para o resto, comece pelo código
([regra 8](../AGENTS.md)). **Olhe antes se a resposta já está em `dados/`**, no conector ([formato](https://github.com/evmach-os/modbridge-conectores/blob/main/docs/DADOS.md)).

1. **Ache onde o jogo guarda a lista inteira.** Todo jogo tem uma tabela de itens, uma de chefes, uma de comandos. Ela tem começo e fim.
2. **Leia a lista toda**, e só então decida o que fazer com cada grupo.
3. **Escreva uma regra, e não uma lista de casos.** "Todo roteiro que só acorda inimigos", e não "os roteiros 200 a 240".
4. **Diga o que ficou de fora e por quê.** O que não encaixa na regra vai para o log, uma vez cada, com o número dele.

| Sinal de que o caminho está errado | Faça |
| --- | --- |
| Você está somando mais um número a uma lista depois de um relato | Pare e procure o que esses números têm em comum |
| Você precisa que a pessoa faça algo no jogo para saber que aquilo existe | Procure a tabela no arquivo ou na memória |
| A correção vale para um chefe, uma porta, um golpe | Pergunte: qual é a função do jogo por onde **todos** passam? |
| Você provou o começo do jogo e quer dizer que o resto funciona | Passe pela lista inteira, com saltos entre capítulos e foto de cada situação |
| Você ia sugerir que a pessoa contorne um trecho (trocar para o monitor, pular a parte) | É defeito: ponha na lista e conserte pela regra da família |
| Você está imitando um resultado (tocar a animação, mover o corpo) | Procure a função que o próprio jogo chama para aquilo |

Uma lista só se justifica quando o caso é mesmo único, como uma cena da história. Nesse caso, diga isso à pessoa.

## 2. Onde procurar, nesta ordem

Do mais barato ao mais caro. As três primeiras não precisam do jogo aberto nem da pessoa.

1. **Dados que o jogo já descreve:** arquivos de texto, tabelas, e o registro de tipos do motor, quando ele tem um. Com ele, classes e campos
   saem pelo nome, e não por endereço (Cyberpunk: [rtti-notes.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/cyberpunk2077/docs/rtti-notes.md); RE Engine: `mb-re-types`).
   **Já há leitor** dos arquivos da RE Engine, da FromSoftware e do Creation Engine em `tools/leitores`: textos, tabelas e cada peça posta no mapa, sem abrir o jogo.
2. **O executável no disco:** nomes de classe, textos de depuração e o código das funções. Veja o passo 4.
3. **Os roteiros do jogo:** quem abre porta, acorda inimigo, começa luta e liga marcas.
4. **A memória, só lendo, com o jogo aberto:** para confirmar o que já se leu, e não para descobrir do zero.
5. **A pessoa jogando:** para provar no fim. Peça um roteiro só, com tudo que falta ver.

### Antes de tudo, os mods que já existem

Procure quem já resolveu parte do problema naquele jogo ou no mesmo motor: o que liga scripts ao jogo (Cyber Engine Tweaks no Cyberpunk, REFramework
na RE Engine), os de co-op, os de VR e as listas da comunidade. Procure de novo quando um item travar sem causa.

- **É guia, e nunca dependência.** O conector funciona sem ele, a pessoa não precisa instalá-lo, e ele não entra no pacote.
- **Aprenda como ele resolveu:** que função do jogo chama, em que etapa do quadro, que condição confere. Depois escreva o nosso.
- **Confira tudo na versão instalada:** número e endereço mudam de uma versão para outra, e o mod também pode estar errado.
- **Licença antes de ler o código para aproveitar.** Copiar, só se ela permitir. Serviu de guia ou deu código: crédito em `AVISOS-DE-TERCEIROS.md`.
- **Anote** no documento do jogo o que se procurou, o que se achou e o que serviu, também quando não houver nada.

## 3. O que levantar de cada coisa

Preencha isto antes de escrever a funcionalidade. Vai em `games/<jogo>/docs/MARCAS.md`, ou no nome que o jogo já usa.

| O quê | Pergunte | Onde costuma estar | Cuidado |
| --- | --- | --- | --- |
| **Itens** | Que tipos existem, e como o tipo aparece no número? Qual a tabela de cada um? | Tabelas de números, uma por tipo; os nomes ficam nos textos | A melhoria pode estar dentro do número; a mão vazia também pode ser uma arma |
| **Itens-chave** | O que os separa dos comuns? Que marca liga ao pegar? | Uma parte própria do inventário, ou um campo na tabela | Entregar duas vezes, ou travar a história de quem não recebeu |
| **Itens que saem uma vez só** | Que marca diz que já saiu? | A tabela do que cada inimigo ou baú entrega | A mesma marca pode servir a vários itens |
| **Chefes** | Que marca liga na derrota? Que roteiro começa a luta, e qual o esconde depois? | Os roteiros; a barra de vida é uma boa pista | Um chefe pode ser vários corpos, ou mudar de tipo no meio |
| **Mapas** | Como o número do mapa entra no das marcas, portas e inimigos? | Os nomes dos arquivos, e um padrão nos algarismos | Uma expansão que a pessoa não tem: a marca não existe |
| **Portas, alavancas, elevadores** | A marca diz "aberta" ou "alguém mexeu"? O que muda na tela quando ela liga? | Os roteiros comuns a todos os mapas | Marca que o jogo liga sozinho na primeira visita |
| **Lugares de descanso** | Que marca acende, e onde a pessoa surge? | Uma tabela própria | O principal costuma ser um caso especial |
| **Principais: quem joga, o companheiro e os da história** | Como saber quem é quem, quem morreu, em que ponto está? | A tabela de personagens e as marcas da história | Só um ponto da história de cada um vale por vez |
| **Inimigos** | O tipo, o time, a inteligência; o que o faz acordar? | A tabela de personagens; os roteiros | Corpo do cenário também pode ser personagem |
| **Animações** | Em que faixas ficam golpe, cena, cair, gesto, porta? Quem toca cada uma? | Os nomes que o motor guarda; a tabela de ações | Um mesmo movimento pode ter camadas: um só lugar da memória não mostra tudo |
| **Comandos do corpo** | Quantos são? Quais agem no mundo e quais só movem o corpo? | A função que lê o controle: o laço dela diz quantos | Mandar "usar" para o corpo de um amigo pega o item no mundo errado |
| **Golpes que prendem dois** | Quem decide, e qual função prende os dois? | A tabela de agarrões | Cada mundo decide sozinho, e o mesmo inimigo é preso duas vezes |
| **Marcas (o que já aconteceu)** | Como se acha uma marca pelo número? Quais são da história e quais só do momento? | O gerente de marcas do jogo | Ligar a marca não muda o que já está na tela |

## 4. Achar uma função pelo nome

`tools/ler-jogo.py` lê o executável no disco, sem abrir o jogo. Serve a executáveis de 64 bits do Windows.

```bash
python tools/ler-jogo.py JOGO.exe classes Throw    # classes e a tabela de funções de cada uma
python tools/ler-jogo.py JOGO.exe textos  Throw    # textos de depuração, que dizem o que cada campo é
python tools/ler-jogo.py JOGO.exe usam    289fc10  # quem usa uma tabela ou um texto
python tools/ler-jogo.py JOGO.exe funcao  5fb0c0   # o código dela (precisa do capstone)
python tools/ler-jogo.py JOGO.exe chamam  5fb0c0   # quem a chama
```

1. Pense no nome que o programador daria, em inglês: `Throw`, `Grab`, `Door`, `Boss`, `Flag`, `Ladder`.
2. Das classes, siga até as funções; das funções, até quem as chama.
3. Os números comparados no código dizem o que cada campo guarda. Um laço que vai até 25 diz que são 25.
4. Suba até a função **mais alta que recebe tudo já decidido**. É ela que se chama. A que decide sozinha vai decidir diferente em cada mundo.
5. Se nada aparece, o executável pode estar cifrado no disco, ou ser de outro motor. Diga isso, e passe para a próxima fonte do passo 2.

### Um exemplo inteiro: o golpe pelas costas no Dark Souls III

- **Relato:** dois jogadores davam o golpe pelas costas no mesmo inimigo, cada um no seu mundo.
- **Caminho errado:** anotar a animação de cada arma e tocá-la no outro jogo. São dezenas, e os corpos não ficariam presos.
- **Caminho certo:** `classes Throw` mostrou o módulo de agarrões de cada personagem. O código dele leva a uma tabela com todos os agarrões, e a
  uma função que recebe quem agarra, quem é agarrado e o número da linha, e prende os dois.
- **A regra que saiu:** o jogo de quem está envolvido decide, e o outro prende os mesmos dois. Vale para o golpe pelas costas, o contra-ataque e o
  inimigo que agarra, com qualquer arma, sem nenhuma lista.
- **No código:** a parte comum em `mb-coop` (`Grab`), e os endereços em `modbridge-conectores/conectores/darksouls3/rust/dll/src/grab.rs`.
- **O que falta:** ver no jogo, com duas pessoas. Até lá, é código lido e teste de unidade.

## 5. Ligar isso ao ModBridge

- **Confira antes de chamar:** os primeiros bytes da função, e se o objeto é mesmo de quem se pensa (um campo que aponta de volta para o dono
  serve). Se não bate, aquela parte não liga, o motivo vai para o log e o jogo segue.
- **Escreva e chame só num quadro do jogo**, na linha de execução dele, e ache os personagens de novo nesse quadro.
- **O que veio de outro computador** só passa se for conhecido: número dentro da faixa, tipo que existe, distância possível.
- **Quem decide é um só.** Diga qual jogo decide cada coisa: o de quem hospeda, ou o da pessoa envolvida.
- **Deixe o jogo contar o que falta:** o que a regra não reconheceu vai para o log uma vez, com o número. Assim uma partida comum já traz a lista.
- **Teste a regra contra a lista inteira**, e não só contra os casos relatados. Conte quantos ela pega, e leia os que ela não deveria pegar: chefe,
  névoa, porta, conversa.

## 6. Como anotar

As listas vão em `dados/`, no conector ([formato](https://github.com/evmach-os/modbridge-conectores/blob/main/docs/DADOS.md)). O que cada coisa faz vai nas notas, uma tabela por assunto, com o número, o que é e **como se sabe**:

| Marca | Quer dizer |
| --- | --- |
| **lido** | Está no código ou nos arquivos do jogo; ainda não foi visto acontecer |
| **visto no jogo** | Alguém viu acontecer, com a data e a versão |
| **suposto** | Dedução que falta confirmar. Não vira código sem essa ressalva |

Anote também a versão do jogo e o que **não** foi encontrado: poupa a próxima pessoa de procurar no mesmo lugar.

## 7. Limites

- Jogo com partida online ou proteção contra trapaça: só fora dos servidores dele, ou não fazer.
- Ler o executável não autoriza copiá-lo: nenhum arquivo ou trecho de código do jogo vai para o repositório. Vão endereços, números e o que cada um faz.
- Os saves e as opções da pessoa não são tocados na pesquisa. Teste numa cópia.

## Quando a lista for mesmo precisa, confira

- [ ] Cada linha da tabela do passo 3 que importa ao jogo tem a lista completa, ou a frase "não encontrei, e procurei aqui".
- [ ] Cada grupo tem uma regra, e cada exceção tem um motivo.
- [ ] A regra rodou contra a lista inteira, e a contagem está anotada.
- [ ] O que não encaixa aparece no log.
- [ ] Está escrito quem decide cada coisa quando há mais de um jogador.
