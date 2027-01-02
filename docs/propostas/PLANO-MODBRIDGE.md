# Plano do ModBridge

> Plano geral, revisto em 31/12/2026: **o que já foi feito saiu daqui** (jogos separados, catálogo, `modbridge medir`, tela Desempenho, base do progresso) e está no histórico do git.
> **(hipótese)** = ainda precisa ser medido. **(proposta)** = número ou escolha a confirmar. **A ordem está no [plano do que falta](PLANO-UNIFICADO.md).**

| Parte | O que falta |
| --- | --- |
| **2. Progresso compartilhado** | Cyberpunk, Skyrim e os próximos |
| **3. Conector criado com IA** | Tudo; não começou |
| **4. Ideias guardadas** | O que foi pedido e ainda não tem data |

## Parte 2. Progresso compartilhado

- **O conteúdo é de cada jogo; o formato é um só.** Cada jogo passa as suas coisas (chefes, missões, karma), sempre no formato padrão do Kit.
- **Quem entende, compara, guarda e envia é o Kit.** Uma forma nova de avanço entra nele, e não no jogo.
- **As seis formas já existem** no Kit, com o registro da campanha e a tela. Falta cada jogo publicar a lista dele.
- **Compatível com "todos" quer dizer:** todo jogo pode publicar a lista, do tamanho que conseguir. Um jogo que só sabe ler portas publica só portas.

O que já existe está em [CONTRACTS §26.8](../CONTRACTS.md).

### O que existe hoje

| Parte | Situação |
| --- | --- |
| Avisar, aplicar, não repetir, pedir de novo o que falhou | pronto (`CoopPlay.Progress`, `ProgressBook`) |
| Quem entra recebe o que o host já fez, sem perder o próprio (`host_base`) | pronto |
| Cópia conferida do save antes da primeira gravação, e tela de restaurar | pronto (`SaveBackups`) |
| Item de entrega única, um para cada jogador | pronto (`loot`) |
| Todos no mesmo capítulo | pronto no comum (`mb-coop`, `chapter.rs`); em teste no RE4 |
| Escolhas, valores que descem, aliados | pronto no Kit, provado no jogo simulado; nenhum jogo publica escolhas nem valores ainda |
| Registro da campanha, comparação ao entrar e a tela | pronto |

| Jogo | Divide hoje |
| --- | --- |
| Dark Souls III | Chefes, fogueiras, portas, atalhos, alavancas, elevadores, itens de chefe. Missões e mortes de personagens: feitas, falta ver no jogo |
| RE4 remake | História e capítulos, em teste |
| Cyberpunk 2077 | Sem co-op: o que havia saiu, e será feito de novo com o Kit de hoje |
| Skyrim | Sem co-op, pelo mesmo motivo |

### As seis formas

| Forma | Para quê | Quem vence num conflito | Situação |
| --- | --- | --- | --- |
| **Marca** | Chefe derrotado, porta aberta, lugar descoberto | Feito vence não feito | existe |
| **Etapa** | Missão em linha reta, capítulo | A maior | existe |
| **Entrega** | Item de chefe, chave, item de missão | Cada um recebe um, uma vez | existe |
| **Escolha** | Poupar ou matar, tomar um lado, final de missão | A do host. Depois de feita, não troca | existe |
| **Valor** | Karma, reputação, relação, dinheiro do grupo | Soma o que cada um fez; o host guarda o total | existe |
| **Grupo** | Aliados, companheiros, quem está vivo | O do host | existe |

**Escolha.** Guarda o caminho, e não um número: "poupou" não é maior que "matou". Antes de gravar uma escolha que fecha outro caminho, a sala avisa.
Se dois escolherem ao mesmo tempo, vale a que chegou primeiro ao host, e o outro é avisado.

**Valor.** Vai como diferença ("mais 5", "menos 10"), com um número único. Assim, repetir uma mensagem não soma de novo, e dois amigos podem mexer no
mesmo valor. De tempos em tempos o host confirma o total. O jogo diz o mínimo e o máximo.

**Grupo.** Quem está, quem saiu e quem morreu. Um aliado tem um dono por vez. O corpo dele na tela continua sendo do co-op que já existe.

### O que cada jogo publica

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
- A lista sai do próprio jogo sempre que der, inteira, pelo [padrão](../DESCOBRIR-O-JOGO.md). Uma tabela escrita à mão só entra para dizer o que é **seguro**, com a origem de cada linha.
- Mods podem acrescentar linhas próprias em C#, com o nome do projeto na chave. Sem o mesmo mod nos dois lados, a linha não é dividida.

**O adaptador do jogo faz só quatro coisas, todas no formato padrão:** publicar a lista, avisar quando algo mudou, gravar o que a sala pedir e responder o que ficou gravado. Regras,
conflitos, avisos, cópia do save e tela ficam no Kit.

#### Onde fica guardado

O Kit mantém um **registro da campanha**, igual para todos os jogos, na pasta de dados escolhida pela pessoa: `coop/campanhas/<jogo>/<save>`.

- Guarda o estado de cada chave, quem fez, quando, e se já foi gravado no save do jogo.
- **Continua valendo depois de fechar a sala.** Com ele guardado, o grupo volta no outro dia de onde parou, e quem caiu
  recebe só o que falta, sem ganhar um item duas vezes.
- **Quem manda é o save do jogo.** Ao carregar, o registro é comparado com ele. Se a pessoa voltou a um save antigo, a sala mostra o que falta e
  pergunta antes de gravar de novo.
- Não guarda o save, nome de conta nem endereço de ninguém. Apagar o registro não mexe no jogo.

### Como a pessoa joga

Quem abre a sala escolhe, e a tela mostra a escolha a quem vai entrar antes de aceitar. As opções são do Kit, iguais em todo jogo:

| Modo | O que acontece |
| --- | --- |
| **Avançar juntos** (padrão) | O que se faz na sala vale no save de todos |
| **Ajudar o host** | Só o save do host avança. O convidado leva experiência e itens, se o jogo permitir |

| Opção à parte | Padrão | Ligada |
| --- | --- | --- |
| **Compartilhar karma** | desligada | O que um faz muda o karma de todos |
| **Compartilhar reputação** | desligada | O mesmo, com facções e relação com personagens |

- "Ajudar o host" não existe no jogo em que todos precisam do mundo igual ao do host (Dark Souls III e RE4).
- As duas só aparecem no jogo que tem karma ou reputação, e só valem em "Avançar juntos".
- Dentro de "Avançar juntos", cada outro assunto pode ser desligado: mundo, chefes, missões principais, secundárias, aliados e itens.
- **Ao entrar**, a tela compara as duas campanhas em poucas linhas: "Vocês estão no mesmo ponto", "O host está adiante em 3 missões" ou "Vocês
  fizeram escolhas diferentes em 2". Com escolhas diferentes, o padrão daquelas missões é "Ajudar o host".
- **Ninguém perde o que já tinha.** A sala não desfaz missão, não troca escolha antiga e não tira item.
- Avisos em frases completas: "Ana terminou *A Informação*. Vale no seu save também."

### Proteção do save

1. Cópia conferida antes da primeira gravação, como hoje. **Sem cópia, nada é gravado.**
2. Gravar só em momento seguro: fora de cena, conversa, combate e carregamento. O jogo diz quando.
3. **Gravar e ler de novo.** Se o jogo não ficou como pedido, a chave entra em quarentena até o fim da sala, e a tela avisa.
4. Uma missão só avança **uma etapa por vez**, com `needs` conferido. Salto grande só onde o jogo tiver um caminho próprio para isso.
5. O registro da campanha anota o valor de antes e o de depois de cada mudança. Serve para restaurar e para achar erro.
6. Versões ou mods diferentes: a sala diz quais partes não serão divididas, em vez de tentar.

### Cada jogo na lista

| Jogo | Entra na lista | Cuidado |
| --- | --- | --- |
| **Dark Souls III** | O que já divide, passando para o formato novo sem mudar o comportamento | É a prova de que nada quebrou |
| **RE4 remake** | Capítulos, portas, tesouros, pedidos do mercador | O capítulo carrega tudo junto |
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

### Etapas

| Etapa | O que entrega | Só passa se |
| --- | --- | --- |
| **P4. Cyberpunk, só leitura** | Publica missões, escolhas e relação, sem gravar. Já serve ao modo "Ajudar o host" | Dois saves comparados corretamente |
| **P5. Cyberpunk, gravando** | Uma secundária em linha reta; depois uma com escolha; depois as principais | A missão termina normalmente no save que recebeu, depois de salvar, fechar e reabrir |
| **P6. Skyrim** | O mesmo caminho: ler, uma missão simples, facções, seguidores | Igual à P5 |
| **P7. Outros** | RE4 completo, The Witcher 3 e os próximos. O progresso entra nos guias que já existem para conector novo | Um conector novo chega ao nível 1 só com a lista e as quatro funções |

- **Cada jogo começa pelo levantamento** de missões, escolhas, chefes, itens-chave e personagens, antes da primeira linha publicada.
- **P4 antes de P5 é de propósito.** Ler não estraga save, e mostra o que existe antes de qualquer gravação.
- Toda prova de gravação usa uma cópia de save, com conquistas travadas e sem a nuvem da loja, e só vale depois de **salvar, fechar e reabrir**.
- `KIT.md` e `CRIAR-CONECTOR.md` são atualizados na etapa em que cada parte ficar pronta.

### O que pode não dar

- **Missão com cena obrigatória.** Algumas só avançam se a pessoa assistir. Ficam com `apply = there` ou `never`.
- **Jogo que não deixa gravar etapa com segurança.** Fica no nível 1 ou 2, e as missões só no modo "Ajudar o host".
- **Campanhas muito diferentes.** A sala não junta duas histórias opostas. Ela mostra a diferença e joga no mundo do host.
- **Atualização do jogo** pode mudar chaves: a lista é conferida pela versão, e o que não bater não é gravado.

### Decisões, com a recomendação

| Pergunta | Recomendação |
| --- | --- |
| Qual modo vem ligado? | **Decidido:** "Avançar juntos". "Ajudar o host" é opção |
| Quem decide uma escolha? | O host, com aviso aos outros antes |
| O dinheiro é dividido? | Não: cada um tem o seu, como hoje. Só "dinheiro do grupo", se o jogo tiver |
| Karma e reputação são de um ou do grupo? | **Decidido:** de cada um. Uma opção para compartilhar o karma e outra para a reputação, desligadas de fábrica |
| Por onde começar? | Cyberpunk, depois Skyrim (confirmado em 2026-12-29) |

## Parte 3. Conector criado com IA

Uma pessoa **sem conhecimento de programação** escolhe um jogo que o ModBridge não conhece, pede o que quer ("quero ver minha vida e meu dinheiro") e a IA cria a
ligação. Ela nunca vê Rust, linker ou linha de comando.

### Decisões já tomadas

| Assunto | Decisão |
| --- | --- |
| Onde aparece | Só no Studio, em **Criar novo conector** |
| Disco | Até 2 GB no total, sem a pessoa limpar nada |
| IA | A que o Studio já usa, local ou online |
| Descoberta | Busca guiada de valores ("quanto é sua vida agora? tome dano, e agora?") e pesquisa na internet |
| Primeiros jogos | Palworld e GTA 5 **Enhanced**, só no modo de um jogador |
| Kit de compilação | Download à parte, publicado na release |
| Licença do conector | AGPL-3.0, dita na tela antes de criar. Os mods em C#, Lua e TypeScript continuam sendo da pessoa |
| Compilador | `rustc` `gnullvm` com o LLD, sem Cargo e sem rede |
| Quem aprova | O Studio, com testes, e a pessoa. A palavra da IA não vale como prova |

**Fora da primeira versão:** VR e DLSS nesses conectores, jogos de 32 bits, partidas online e troca de conectores entre pessoas.

### O que já foi provado

Em 28/12/2026, num Windows limpo, sem internet, Visual Studio nem Rust:

| Medida | Resultado |
| --- | --- |
| Kit (compilador e SDK) | 471 MB no disco, 135 MB comprimido |
| Primeira compilação / seguintes | 4,9 s / 0,3 s |
| Cadeia completa num jogo de teste | 20 de 20 aberturas |
| Pânico no conector, versão errada, DLL ausente | o jogo continuou |

**Falta provar:** um jogo de verdade, conta comum do Windows, antivírus e a IA fazendo o trabalho. O alvo `windows-gnu` já foi descartado: depende de um montador que não
vem junto.

### Regras

- **Interface só com tipos C**, com tamanho e versão. Os ganchos ficam numa DLL nossa, que carrega o conector e consegue remover todos ao desligar.
- **O conector não pode ter** `unsafe`, arquivos, rede, processos nem outra DLL. A DLL tem o acesso da pessoa ao computador, e o Studio diz isso antes.
- **Anti-cheat:** jogo só online é recusado. Com opção oficial de desligar, quem desliga é a pessoa, e só no modo de um jogador. O ModBridge nunca contorna.
- **A IA lê antes de perguntar:** primeiro o que o jogo já descreve (tipos, tabelas, textos), depois a busca guiada com a pessoa.
- **A IA nunca inventa** endereço, assinatura ou resultado. Pista da internet só vale depois de conferida no jogo.
- A pesquisa na internet roda numa conversa separada, sem ferramentas que mexem no jogo ou no código, porque uma página pode trazer ordens escondidas.
- **Desfazer tudo** em qualquer passo. Duas quedas seguidas desligam o conector.
- **Aprovado quando:** o jogo roda 5 minutos sem cair; cada valor bate com a tela em 3 mudanças; tudo continua certo depois de reabrir; desfazer devolve os arquivos
  idênticos; e cabe no limite por quadro de [CONSUMO](../desenho/CONSUMO.md).

### Etapas

| Etapa | Entrega | Pronto quando |
| --- | --- | --- |
| **C0** | Kit em conta comum, com o antivírus ligado | Passa sem bloqueio, ou sabemos o que falta |
| **C1** | Interface em C, DLL que carrega o conector, SDK e jogo de laboratório | O teste automático repete a prova |
| **C2** | Um conector feito à mão, só com a busca guiada, nos dois jogos | Vida e dinheiro certos, também depois de reabrir |
| **Decisão** | Seguir, ou antes criar a extração automática de classes e métodos (Unity, IL2CPP, Unreal). A leitura de classes em C++ já existe (`tools/ler-jogo.py`), mas pede Python e quem entenda o código: falta ligá-la ao Studio | O usuário decide com o resultado da C2 |
| **C3** | Kit e compilação pelo Studio; descoberta com IA; tela e aprovação | Uma pessoa leiga cria um conector sozinha |

**O ponto mais incerto é descobrir qual instrução do jogo muda um valor.** Se falhar na C2, a primeira versão não atende um leigo.

## Parte 4. Ideias guardadas

Pedidas ou sugeridas antes, sem data. Nenhuma começa sem o usuário confirmar. Todo jogo desta lista começa pelo
[levantamento](../DESCOBRIR-O-JOGO.md).

| Assunto | Ideia |
| --- | --- |
| **Próximos jogos em VR** | Ready or Not, Elden Ring (só offline), The Witcher 3 Remastered, Borderlands 2 (já tem versão oficial em VR), Dragon's Dogma 2 e Dark Souls III (já tem conector, sem VR) |
| **Próximos jogos sem VR** | Baldur's Gate 3, The Witcher 3, Palworld, GTA 5 Enhanced e Luanti |
| **Câmera lenta no co-op do Cyberpunk** | Com Sandevistan ou Berserk: inimigos a 40%, amigos e mundo a 80%, quem ativou mais rápido. A cabeça de quem está em VR nunca atrasa |
| **Veículos no co-op do Cyberpunk** | Passageiro e motorista no mesmo carro, com tiro pela janela |
| **Sala grande misturada** | 8 pessoas: 3 em VR e 5 no monitor, por 30 minutos com combate |
| **Companheira** | "Onde a gente parou?", diário da aventura, relação que evolui, conversar com os dois jogadores no co-op e ver a tela quando você pergunta |
| **Aprendizado** | Personalidade por parceiro, imagem na escolha da tática e outros jogos |
| **Dois jogos no mesmo computador** | O segundo, do amigo, numa área que não se vê, ligado ao primeiro pelo co-op; ou lado a lado, como co-op de sofá. Controles, mouses e teclados separados por jogador. **Antes:** medir dois RE4 abertos (quadros e memória) e ver se a Steam aceita. O Dark Souls III fecha a segunda cópia |
| **Transmitir o jogo ao amigo** | Vídeo, som e comandos pela ligação direta da sala. Depende do item acima. A captura de hoje vai só até 720p a 15 quadros, e a sala só leva mensagens de até 64 KB |
| **Jogar sem ocupar o SSD** | O amigo, com o jogo na conta dele, recebe do host só os pedaços que o jogo pede, num espaço fixo. **Antes:** medir quanto o RE4 lê em 10 minutos e ver se a Steam abre o jogo sem burlar a proteção. Vale menos se a transmissão der certo |
| **Ajuste automático** | A pessoa diz "quero 90 quadros" ou "o mais bonito", e o ModBridge mede e escolhe upscaler, nitidez e quadros gerados |
| **Outras, de 01/01/2027** | Amigo fantasma (gravar o caminho e jogar ao lado depois); diretor de partida; espectador que vota; voz na sala, vinda de onde o amigo está; modos prontos (um contra o outro, corrida, sobrevivência); IA no lugar de quem caiu; treino de chefe; acessibilidade; câmera livre e modo foto; tradução ao vivo |

## Riscos

| Risco | Resposta |
| --- | --- |
| Dois amigos com conectores diferentes | A sala compara as versões antes de entrar e diz quem precisa atualizar |
| Correção no Kit não chega aos jogos | A CI refaz e publica todos os conectores que usam a peça mudada |
| Uma regra geral pega algo que não devia, como começar uma luta de chefe | Rodar a regra contra a lista inteira do jogo, contar o que ela pega e ler as exceções antes de entregar |
| O jogo cifra o executável, ou o motor não guarda nomes | Passar para a próxima fonte do guia, e dizer à pessoa o que não deu para levantar |
| Medir deixa o jogo mais lento | Desligada por padrão; o próprio custo de medir aparece no resultado |

## Decisões que faltam

| Pergunta | Recomendação |
| --- | --- |
| Em que placa de vídeo e qualidade vale a meta de 16 ms em VR? | A placa do usuário e a qualidade em que ele joga, fixas por jogo |
| O limite de 0,5 ms por quadro dentro do jogo serve? | Sim para começar; ajustar com a primeira medida de cada jogo |
