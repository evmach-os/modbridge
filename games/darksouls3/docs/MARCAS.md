# Dark Souls III: marcas de evento

O jogo guarda o que já aconteceu na partida em **marcas**: um número por coisa, ligado ou desligado. É o que o co-op com
progresso compartilhado precisa ler e escrever.

Tudo aqui é da versão **1.15.2** (arquivo 1.15.2.0), visto num jogo sem internet, com uma partida criada só para testes.
Os endereços são contados do começo do `DarkSoulsIII.exe` na memória. Código: `bridge/adapters/darksouls3/dll/src/flags.rs`
(ler, escrever, chefes) e `params.rs` (fogueiras), com testes numa memória de mentira.

## Onde estão

| O quê | Endereço | Como achar em outra versão |
| --- | --- | --- |
| Variável com o objeto das marcas | `0x4752F68` | Não tem nome de classe. Trecho único do código: `48 C7 05 ? ? ? ? 00 00 00 00 48 8B 7C 24 38 C7 46 54 FF FF FF FF 48 83 C4 20 5E C3` (deslocamento em +3, a instrução acaba em +11) |
| Variável com as áreas (`FieldArea`) | `0x475ABD0` | Pelo nome da classe, com cuidado: enquanto carrega, o jogo guarda o mesmo endereço também em variáveis passageiras |
| Função do jogo que lê (objeto, número) | `0x4C5350` | — |
| Função do jogo que escreve (objeto, número, valor, registro) | `0x4C5E20` | — |

As duas funções foram lidas, e não chamadas: a DLL faz a mesma conta.

## A conta

Para a marca `id`:

```text
grupo  = id / 10.000.000 % 10
área   = id / 100.000    % 100
parte  = id / 10.000     % 10
milhar = id / 1.000      % 10
n      = id % 1.000

lugar  = 0, se área ≥ 90 ou área e parte são 0; senão, 1 + o número que o jogo deu ao mapa (área, parte)
grupos = [objeto + 0x218]
dados  = [[grupos + grupo × 0x18] + lugar × 0xA8 + milhar × 16]
bit    = 31 − n % 32 da palavra dados + n / 32 × 4
```

O número do mapa vem de `[FieldArea + 0x10]`: quantidade de áreas em `+8`, lista em `+0x10` (0x38 bytes cada; número da área
em `+0xB`, quantidade de mapas no byte `+0x20`, lista de mapas em `+0x28`). Cada mapa tem 0x70 bytes: o código em `+8`
(área no byte mais alto, parte no seguinte) e o número dele em `+0x20`.

O byte `objeto + 0x228` diz se as marcas estão prontas. Zero = menu ou carregando.

Grupos que existem: 0, 1, 2, 5, 6 e 7.

## O que foi provado

| Prova | Resultado |
| --- | --- |
| Ler | 136 marcas ligadas na partida de teste, sem nenhuma fora de lugar |
| Acender a fogueira "Cemitério das Cinzas" | Ligou `14000001`, o número que a tabela do jogo dá a ela |
| Derrotar o Iudex Gundyr | Ligou `14000800` (e, junto, 274, 6104, 6319, 9319, 14000816, 14005800, 24005000, 50002180) |
| **Escrever** `14000800` com o chefe vivo | O jogo reagiu na hora: entregou a Espada Serpentina, e a porta do fundo da arena passou a oferecer "Abrir" |
| Fechar e abrir o jogo depois de escrever | `14000800` continuou ligada: foi para o save |
| Escrever a marca de um mapa não carregado (`13000800`) | Ligou e o ModBridge avisou "Vordt do Vale Boreal". Desligada 1,5 s depois, **voltou ligada** numa abertura seguinte: o jogo já tinha salvo. Desligada de novo, ficou desligada |
| Abrir essa porta | Ligou `64000260`, o número que o mapa dá a ela |

### O que ainda não foi provado

- Marcas de porta de outros mapas: só `64000260` foi testada. Ela vai para o save: ligada e salva pelo menu do jogo, continuou
  ligada na abertura seguinte. Fechado à força antes de salvar, o jogo a perde.
- As recompensas de chefe foram **lidas** nos scripts do jogo; na prática, só as do Iudex e do Vordt foram vistas.
- Os scripts dos outros mapas só ficam na memória com eles carregados: podem reagir às marcas de outro jeito, além do que está abaixo.

## O que cada marca entrega (co-op)

A marca só chega a quem **não** derrotou o chefe. Quem lutou junto já a tem, pelo próprio jogo, e nada é escrito de novo: é o que
evita a recompensa em dobro.

**Os itens vêm com a marca.** O evento comum `970` espera a marca do chefe ligar e entrega o lote dele, uma vez. Se ela já estava ligada
ao abrir a partida, ele não faz nada. **As almas não vêm**: são de outra instrução (`2003[12]`), que o evento da luta usa.

| Chefe | Vem com a marca | Só na vitória (almas) |
| --- | --- | --- |
| `14000800` Iudex Gundyr | Espada Serpentina | 3.000 |
| `13000800` Vordt do Vale Boreal | Alma de Vordt do Vale Boreal | 3.000 |
| `13100800` Grande Madeira Apodrecida | Alma da Grande Madeira Apodrecida, Fornalha de Transposição | 7.000 |
| `13300850` Sábio de Cristal | Alma de Sábio de Cristal | 8.000 |
| `13300800` Vigilantes do Abismo | Cinzas de um Lorde, Alma de Sangue de Lobo | 18.000* |
| `13500800` Diáconos das Profundezas | Boneco Pequeno, Alma dos Diáconos das Profundezas | 13.000 |
| `13800800` Alto Lorde Wolnir | Alma do Alto Lorde Wolnir | 22.000 |
| `13800830` Antigo Rei Demônio | Alma do Antigo Rei Demônio | 25.000 |
| `13700850` Pontífice Sulyvahn | Alma do Pontífice Sulyvahn | 28.000 |
| `13900800` Yhorm, o Gigante | Cinzas de um Lorde, Alma de Yhorm, o Gigante | 36.000 |
| `13700800` Aldrich, o Devorador de Deuses | Cinzas de um Lorde, Alma de Aldrich | 50.000 |
| `13000890` Dançarina do Vale Boreal | Alma do Dançarino | 60.000* |
| `13010800` Armadura do Matador de Dragões | Alma da Armadura do Matador de Dragões | 64.000 |
| `13000830` Oceiros, o Rei Decaído | Alma de Oceiros, o Decaído | 58.000 |
| `14000830` Campeão Gundyr | Alma do Campeão Gundyr | 60.000 |
| `13410830` Lothric, Príncipe Mais Jovem | Cinzas de um Lorde, Alma dos Príncipes Gêmeos | 85.000 |
| `13200800` Wyvern Ancião | Pedra da cabeça de dragão | 70.000 |
| `13200850` Rei Sem Nome | Alma do Rei Sem Nome | 80.000* |
| `14100800` Alma das Cinzas | Alma dos Lordes | 100.000 |
| `14500800` Irmã Friede | Alma da Irmã Friede | 72.000 |
| `14500860` Grande lobo guardião de túmulo | Ossos do campeão, Coração valente (escudo) | 60.000 |
| `15000800` Príncipe Demônio | Alma do Príncipe Demônio | 100.000* |
| `15100800` Meialuz, lança da igreja | Placa de titanita, Ornamento da lança de Filianore | 80.000 |
| `15100850` Midir, o Devorador da Escuridão | Alma de Midir, anel Lanças da Igreja | 150.000 |
| `15110800` Gael, o Cavaleiro Escravo | Alma de Gael, Sangue da Alma Sombria | 120.000 |

Itens: `ITEMLOT_PARAM_ST`. Almas: `GAME_AREA_PARAM_ST`, linha = marca menos 10.000.000. Com `*`, a linha é a de um número logo acima (1 a
9). Nomes no idioma do jogo de teste.

**Conquista.** O evento comum `250` também espera as marcas dos 18 chefes do jogo principal (todos menos a Alma das Cinzas e os das
expansões) e chama a instrução que dá a conquista. Não foi vista uma conquista sair assim: o jogo de teste está sempre offline.

**Porta** (`64000260`): não entrega nada. Escrita a marca com a porta na tela, ela **continuou fechada**, também depois de descansar.
Ao sair para o menu e continuar, estava aberta.

**Chefe já na arena** (Iudex vivo, marca escrita): ele continua no lugar até uma destas duas.

| O que a pessoa faz | O chefe | Almas e braseiro |
| --- | --- | --- |
| Descansa na fogueira | Some | **Vêm**: 3.000 almas e "Braseiro restaurado". Para o jogo, ele caiu agora |
| Sai para o menu e continua | Some | Não vêm |

## Dois jogos no mesmo computador

Não dá. O jogo cria `Global\DarkSoulsIIIMutex` ao abrir e, se ele já existe, fecha. Visto: a segunda cópia fechou sozinha em menos de 1
segundo. A trava não foi contornada.

## Personagens criados (co-op)

| O quê | Onde (1.15.2) |
| --- | --- |
| Criador de personagens do jogo (`CSDebugChrCreator`) | `[WorldChrMan + 0x3018]`; pedido em `+0x110`, passo em `+0x48` e `+0x4C`, criado em `+0x1C8` |
| Identificador do criado | `0x1007000N`; lista em `WorldChrMan + 0x68` |
| Remover | `0x8DBC30(WorldChrMan, personagem)`: some na hora, e o lugar serve para outro |
| Não morrer por golpe | bit `0x1` em `[módulos + 0x18] + 0x1C0`. Vida 0 escrita direto mata assim mesmo |

- O corpo do amigo é o `c1280`, no time 2. A 1 m de um vazio ativo, os golpes dele não tiraram vida.
- Ele só anda para onde olha, e leva até 1 s para dar meia-volta.
- **Vida 0 escrita num inimigo** é uma derrota normal: o jogo toca a queda e dá as almas a quem está jogando.
- Personagem com animação `-1` está **desligado**: aparece na lista, mas não no jogo, e golpe nenhum o acerta. Não serve para teste.
- Os golpes da pessoa são as animações `23030000`, `23030010` e `23030020` (os três da sequência com a espada).

## Chefes

O número é o da tabela `GAME_AREA_PARAM` do jogo mais 10.000.000. Só o do Iudex foi visto ligar numa vitória. Os outros 24 estão no
evento comum `970`, e o item que cada um entrega (quase sempre a alma com o nome do chefe) confere com o nome da nossa lista.

A lista está em `flags::BOSSES`, com o código do nome de cada um: a DLL mostra o nome no idioma do jogo.

## Fogueiras

A lista é do próprio jogo: tabela `BONFIRE_WARP_PARAM_ST`, em `SoloParamRepositoryImp` (variável em `0x4798108`, com nome
de classe) `+ 0xF10`, com 82 linhas. Em cada linha: a marca (`+0`), a entidade (`+4`) e o código do nome (`+8`; textos 200, e
232 e 272 nas expansões). A DLL lê a tabela ao abrir a partida.

A última fogueira usada está em `GameMan + 0xACC` (variável em `0x475AC00`): o número da entidade mais 1000. Sentado nela, a
pessoa está numa animação entre 68000 e 68999.

## Portas, atalhos e baús

Não há uma tabela só: cada mapa traz a sua lista, e o jogo a guarda enquanto o mapa está carregado.

- Mapa carregado: `[MsbRepositoryImp]` (variável em `0x47970B8`, com nome de classe), até um bloco que começa por `MSB `.
- Parte `EVENT_PARAM_ST`, linhas do tipo 7 (`+0xC`). Em `[linha + 0x20]`: entidade (`+0`), a peça do mapa (`+4`), a ação
  (`+8`) e a **marca** (`+0x10`; 0 = não fica guardada).

Do mapa inicial (`m40_00`):

| Marca | O quê | Peça |
| --- | --- | --- |
| 64000260 | Porta da arena do Iudex, pela frente (provada) | `o400005_1000` |
| 64000261 | A mesma porta, por trás | `o400005_1001` |
| 64000250, 64000251, 64000252 | Portas da torre do sino | `o400340_1000` a `1002` |

Os elevadores e baús desse mapa têm marca 0: o estado deles é guardado de outro jeito, ainda não procurado. As listas dos
outros mapas só aparecem com eles carregados.
