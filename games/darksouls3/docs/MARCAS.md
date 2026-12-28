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
- Com `14000800` ligada, o Iudex ainda aparece na lista de personagens ao abrir a partida. Não foi olhado se ele está na arena.
- Escrever num chefe entrega a recompensa a quem recebe a marca. No co-op, é preciso decidir se isso é o que se quer.
- A escrita é um bit por vez, sem perder as marcas vizinhas, mas foi feita fora da thread do jogo.

## Chefes

O número é o da tabela `GAME_AREA_PARAM` do jogo mais 10.000.000. Só o do Iudex foi visto ligar. Os outros existem nessa
tabela, mas a ligação de cada número a um nome vem de conhecimento anterior e **falta conferir no jogo**.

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
