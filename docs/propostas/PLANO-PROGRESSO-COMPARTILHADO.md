# Plano: progresso compartilhado em qualquer jogo

> Pedido em 2026-12-29. **Proposta, ainda não implementada.** Começa depois da versão que leva Dark Souls III e Resident Evil 4.
> **(hipótese)** = ainda precisa ser provado no jogo. O que já existe está em [CONTRACTS §26.8](../CONTRACTS.md).

## Resumo

- **O conteúdo é de cada jogo; o formato é um só.** Cada jogo passa as suas coisas (chefes, missões, karma), sempre no formato padrão do
  compartilhado. Nenhum jogo inventa um formato próprio.
- **Quem entende, compara, guarda e envia é o compartilhado.** Para isso ele precisa saber lidar com seis formas de avanço. Se um jogo tiver algo que
  não cabe nelas, a forma nova entra no compartilhado, e não no jogo.
- **Três das seis formas já existem** e servem ao Dark Souls III: marca, etapa e entrega única. Faltam escolha, valor e grupo.
- **Compatível com "todos" quer dizer:** todo jogo pode publicar a lista, do tamanho que conseguir. Um jogo que só sabe ler portas publica só portas.
  Não quer dizer que toda missão de todo jogo poderá ser dividida.
- **O maior risco é travar a história no save.** Por isso cada item da lista diz se é seguro gravar. Na dúvida, ele fica só no mundo do host.

## 1. O que existe hoje

| Parte | Situação |
| --- | --- |
| Avisar, aplicar, não repetir, pedir de novo o que falhou | pronto (`CoopPlay.Progress`, `ProgressBook`) |
| Quem entra recebe o que o host já fez, sem perder o próprio (`host_base`) | pronto |
| Cópia conferida do save antes da primeira gravação, e tela de restaurar | pronto (`SaveBackups`) |
| Item de entrega única, um para cada jogador | pronto (`loot`) |
| Todos no mesmo capítulo | pronto no comum (`mb-coop`, `chapter.rs`); em teste no RE4 |
| Escolhas, valores que descem, aliados | **não existe**: hoje um estado só cresce |

| Jogo | Divide hoje |
| --- | --- |
| Dark Souls III | Chefes, fogueiras, portas, atalhos, alavancas, elevadores, itens de chefe. Missões e mortes de personagens: feitas, falta ver no jogo |
| RE4 remake | História e capítulos, em teste |
| Cyberpunk 2077 | Corpo, combate e saque. Nenhum progresso |
| Skyrim | Declara o co-op, mas o plugin não divide progresso |

## 2. As seis formas

| Forma | Para quê | Quem vence num conflito | Situação |
| --- | --- | --- | --- |
| **Marca** | Chefe derrotado, porta aberta, lugar descoberto | Feito vence não feito | existe |
| **Etapa** | Missão em linha reta, capítulo | A maior | existe |
| **Entrega** | Item de chefe, chave, item de missão | Cada um recebe um, uma vez | existe |
| **Escolha** | Poupar ou matar, tomar um lado, final de missão | A do host. Depois de feita, não troca | nova |
| **Valor** | Karma, reputação, relação, dinheiro do grupo | Soma o que cada um fez; o host guarda o total | nova |
| **Grupo** | Aliados, companheiros, quem está vivo | O do host | nova |

**Escolha.** Guarda o caminho, e não um número: "poupou" não é maior que "matou". Antes de gravar uma escolha que fecha outro caminho, a sala avisa.
Se dois escolherem ao mesmo tempo, vale a que chegou primeiro ao host, e o outro é avisado.

**Valor.** Vai como diferença ("mais 5", "menos 10"), com um número único. Assim, repetir uma mensagem não soma de novo, e dois amigos podem mexer no
mesmo valor. De tempos em tempos o host confirma o total. O jogo diz o mínimo e o máximo.

**Grupo.** Quem está, quem saiu e quem morreu. Um aliado tem um dono por vez. O corpo dele na tela continua sendo do co-op que já existe.

## 3. O que cada jogo publica

Uma **lista do progresso**, com uma linha por coisa que ele sabe ler:

| Campo | Exemplo |
| --- | --- |
| `key` | A chave da coisa no save, igual em todos os computadores com a mesma versão do jogo |
| `shape` | `mark`, `stage`, `grant`, `choice`, `value`, `group` |
| `topic` | Assunto, para a pessoa ligar e desligar: `world`, `boss`, `main`, `side`, `karma`, `reputation`, `allies`, `items` |
| `name` | O nome que o jogo mostra, no idioma do jogo |
| `apply` | `now` (vale na hora), `reload` (no próximo carregamento), `there` (quando a pessoa chegar lá), **`never`** (só no mundo do host) |
| `needs` | Chaves que precisam estar feitas antes |
| `closes` | Chaves que esta escolha fecha: é o que gera o aviso |
| `seen` | A cena que não pode aparecer antes do tempo: evita contar a história a quem ainda não chegou |

- Um jogo grande publica a lista **por partes**: primeiro o que está em andamento, e o resto quando for preciso.
- A lista sai do próprio jogo sempre que der. Uma tabela escrita à mão só entra para dizer o que é **seguro**, com a origem de cada linha.
- Mods podem acrescentar linhas próprias em C#, com o nome do projeto na chave. Sem o mesmo mod nos dois lados, a linha não é dividida.

**O adaptador do jogo faz só quatro coisas, todas no formato padrão:** publicar a lista, avisar quando algo mudou, gravar o que a sala pedir e responder o que ficou gravado. Regras,
conflitos, avisos, cópia do save e tela ficam no compartilhado.

### Onde fica guardado

O compartilhado mantém um **registro da campanha**, igual para todos os jogos, na pasta de dados escolhida pela pessoa: `coop/campanhas/<jogo>/<save>`.

- Guarda o estado de cada chave, quem fez, quando, e se já foi gravado no save do jogo.
- **Continua valendo depois de fechar a sala.** Hoje o registro acaba com ela. Com ele guardado, o grupo volta no outro dia de onde parou, e quem caiu
  recebe só o que falta, sem ganhar um item duas vezes.
- **Quem manda é o save do jogo.** Ao carregar, o registro é comparado com ele. Se a pessoa voltou a um save antigo, a sala mostra o que falta e
  pergunta antes de gravar de novo.
- Não guarda o save, nome de conta nem endereço de ninguém. Apagar o registro não mexe no jogo.

## 4. Como a pessoa joga

Quem abre a sala escolhe, e a tela mostra a escolha a quem vai entrar antes de aceitar. As opções são do compartilhado, iguais em todo jogo:

| Modo | O que acontece |
| --- | --- |
| **Avançar juntos** (padrão) | O que se faz na sala vale no save de todos |
| **Ajudar o host** | Só o save do host avança. O convidado leva experiência e itens, se o jogo permitir |

| Opção à parte | Padrão | Ligada |
| --- | --- | --- |
| **Compartilhar karma** | desligada | O que um faz muda o karma de todos |
| **Compartilhar reputação** | desligada | O mesmo, com facções e relação com personagens |

- As duas só aparecem no jogo que tem karma ou reputação, e só valem em "Avançar juntos".
- Dentro de "Avançar juntos", cada outro assunto pode ser desligado: mundo, chefes, missões principais, secundárias, aliados e itens.
- **Ao entrar**, a tela compara as duas campanhas em poucas linhas: "Vocês estão no mesmo ponto", "O host está adiante em 3 missões" ou "Vocês
  fizeram escolhas diferentes em 2". Com escolhas diferentes, o padrão daquelas missões é "Ajudar o host".
- **Ninguém perde o que já tinha.** A sala não desfaz missão, não troca escolha antiga e não tira item.
- Avisos em frases completas: "Ana terminou *A Informação*. Vale no seu save também."

## 5. Proteção do save

1. Cópia conferida antes da primeira gravação, como hoje. **Sem cópia, nada é gravado.**
2. Gravar só em momento seguro: fora de cena, conversa, combate e carregamento. O jogo diz quando.
3. **Gravar e ler de novo.** Se o jogo não ficou como pedido, a chave entra em quarentena até o fim da sala, e a tela avisa.
4. Uma missão só avança **uma etapa por vez**, com `needs` conferido. Salto grande só onde o jogo tiver um caminho próprio para isso.
5. O registro da campanha anota o valor de antes e o de depois de cada mudança. Serve para restaurar e para achar erro.
6. Versões ou mods diferentes: a sala diz quais partes não serão divididas, em vez de tentar.

## 6. Cada jogo na lista

| Jogo | Entra na lista | Cuidado |
| --- | --- | --- |
| **Dark Souls III** | O que já divide, passando para o formato novo sem mudar o comportamento | É a prova de que nada quebrou |
| **RE4 remake** | Capítulos, portas, tesouros, pedidos do mercador | O capítulo carrega tudo junto |
| **RE4 2005** | Salas, portas, tesouros, capítulos | Depende do conector dele |
| **Cyberpunk 2077** | Missões principais e secundárias, trabalhos, escolhas, relação com personagens, reputação, pontos de viagem | As missões vivem em "fatos" do jogo; gravar um fato fora de ordem pode travar a missão **(hipótese)** |
| **Skyrim** | Missões por etapa, facções, relação, seguidores, lugares, chaves, recompensa por crime | Mudar a etapa roda o script dela: pode dar item ou criar gente de novo **(hipótese)** |
| **The Witcher 3** | Missões e escolhas, relação, contratos | Igual ao Cyberpunk: ler primeiro |
| **Baldur's Gate 3, Minecraft** | Nada disto: os jogos já têm partida em grupo no mesmo mundo | O ModBridge acrescenta mods, não refaz |
| **VRChat** | Não se aplica | Não há campanha |

**Níveis de suporte**, mostrados na tela do jogo para não prometer demais:

| Nível | Divide |
| --- | --- |
| 1 | Mundo e marcos |
| 2 | Mais itens de entrega única |
| 3 | Mais missões em linha reta |
| 4 | Mais escolhas, valores e aliados |

## 7. Etapas

| Etapa | O que entrega | Só passa se |
| --- | --- | --- |
| **P0. Contrato** | As seis formas e a lista no protocolo, com os campos de hoje ainda valendo. Jogo simulado com uma campanha inteira de mentira | Um conector antigo funciona sem mudar nada |
| **P1. Regras comuns** | Escolha, valor e grupo no `ProgressBook`; registro da campanha em disco, quarentena, comparação de campanhas, os dois modos | Teste de 2 a 8 jogadores com queda, repetição, ordem trocada, escolhas opostas, e a sala reaberta outro dia |
| **P2. Tela** | Escolha do modo, assuntos, comparação ao entrar, avisos e registro da campanha | Fotos de cada caso, inclusive com nomes compridos |
| **P3. Dark Souls III** | Passa para o formato novo | O mesmo resultado de antes, no jogo |
| **P4. Cyberpunk, só leitura** | Publica missões, escolhas e relação, sem gravar. Já serve ao modo "Ajudar o host" | Dois saves comparados corretamente |
| **P5. Cyberpunk, gravando** | Uma secundária em linha reta; depois uma com escolha; depois as principais | A missão termina normalmente no save que recebeu, depois de salvar, fechar e reabrir |
| **P6. Skyrim** | O mesmo caminho: ler, uma missão simples, facções, seguidores | Igual à P5 |
| **P7. Outros** | RE4 completo, The Witcher 3 e os próximos. Guia para conector novo | Um conector novo chega ao nível 1 só com a lista e as quatro funções |

- **P4 antes de P5 é de propósito.** Ler não estraga save, e mostra o que existe antes de qualquer gravação.
- Toda prova de gravação usa uma cópia de save, com conquistas travadas e sem a nuvem da loja, e só vale depois de **salvar, fechar e reabrir**.
- `COMPARTILHADO.md` e `CRIAR-CONECTOR.md` são atualizados na etapa em que cada parte ficar pronta.

## 8. O que pode não dar

- **Missão com cena obrigatória.** Algumas só avançam se a pessoa assistir. Ficam com `apply = there` ou `never`.
- **Jogo que não deixa gravar etapa com segurança.** Fica no nível 1 ou 2, e as missões só no modo "Ajudar o host".
- **Campanhas muito diferentes.** A sala não junta duas histórias opostas. Ela mostra a diferença e joga no mundo do host.
- **Atualização do jogo** pode mudar chaves: a lista é conferida pela versão, e o que não bater não é gravado.

## 9. Decisões, com a recomendação

| Pergunta | Recomendação |
| --- | --- |
| Qual modo vem ligado? | **Decidido:** "Avançar juntos". "Ajudar o host" é opção |
| Quem decide uma escolha? | O host, com aviso aos outros antes |
| O dinheiro é dividido? | Não: cada um tem o seu, como hoje. Só "dinheiro do grupo", se o jogo tiver |
| Karma e reputação são de um ou do grupo? | **Decidido:** de cada um. Uma opção para compartilhar o karma e outra para a reputação, desligadas de fábrica |
| Por onde começar? | Cyberpunk, depois Skyrim (confirmado em 2026-12-29) |
