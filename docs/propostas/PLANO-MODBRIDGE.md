# Plano do ModBridge

> 29/12/2026. **Este é o único plano geral.** Junta e substitui os planos antigos, com o que ainda valia deles. Os dois Resident Evil 4 têm plano próprio:
> [2005](PLANO-RE4-2005.md) e [remake](PLANO-RE4-REMAKE.md). A [assinatura](PLANO-ASSINATURA.md) também, porque ficou para depois.
>
> **Em implementação desde 29/12**, junto com o Resident Evil 4. Já em uso: o [padrão de conhecer o jogo](#padrão-conhecer-o-jogo-inteiro-antes-do-código).
> **(hipótese)** = ainda precisa ser medido ou provado. **(proposta)** = número ou escolha a confirmar.

> **O que fazer agora, e em que ordem:** [plano unificado de execução](PLANO-UNIFICADO.md).

## Resumo

| Parte | O que entrega |
| --- | --- |
| **1. Jogos separados** | Cada jogo vira um pacote com manifesto, inclusive Cyberpunk, Minecraft, Skyrim e VRChat. O ModBridge deixa de conhecer jogos pelo nome e baixa só o que a pessoa vai jogar |
| **2. ModBridge leve** | Até 2% do processador e menos de 256 MB no modo ModBridge. Resposta ideal abaixo de 5 ms, com teto de 8 ms. Medir com um clique |
| **3. Progresso compartilhado** | Um formato só para dividir chefes, missões, escolhas e aliados em qualquer jogo |
| **4. Conector criado com IA** | Uma pessoa sem conhecimento de programação liga um jogo novo ao ModBridge |
| **5. Mod pronto para mandar** | Um arquivo que o amigo abre com dois cliques |
| **6. Ideias guardadas** | O que foi pedido e ainda não tem data |

- **Primeiro o programa deixa de citar os jogos (J1 e J2); depois, J3 a J6 saem juntas** (decidido em 29/12). O catálogo, os pacotes e a CI já nascem no segundo
  repositório, para não haver referência ao antigo a desfazer. O custo: de 41 commits que mexeram num jogo em 60 dias, 34 mexeram também no Kit, e cada um
  desses vira uma mudança nos dois repositórios.
- **O ganho de separar é atualizar um jogo sozinho, e não o tamanho.** As DLLs de Cyberpunk, Dark Souls III e dos dois RE4 somam uns 22 MB sem compactar, e o
  download da 0.9.0 tem 134 MB.
- **O maior risco do progresso é travar a história no save.** Na dúvida, um item fica só no mundo do host.

## Ordem das etapas

| Etapa | O que entrega | Só passa se |
| --- | --- | --- |
| **J0. Medir** | `modbridge medir`, a tela **Desempenho** (ao vivo, gravar e histórico), a primeira medida dos dois modos e de cada jogo: ModBridge, conector e jogo, em processador, placa de vídeo e memória | Duas medidas seguidas iguais dão resultado parecido (até 10%) |
| **J1. Contrato** | Manifesto, leitura e conferência; junto, a P0 do progresso (Parte 3) | Manifesto errado ou malicioso é recusado com motivo. Conector antigo funciona sem mudar nada |
| **J2. Dois jogos fora do código** | Dark Souls III e RE4 (remake) só por manifesto | O programa e o bridge não citam nenhum dos dois, e tudo funciona como antes |
| **J3. Baixar por jogo** | Catálogo, download, atualização e volta. Não depende da [assinatura](PLANO-ASSINATURA.md) | Num Windows limpo: baixar, jogar, ficar sem internet, atualizar, voltar |
| **J4. Leve** | Correções do que a J0 mostrar, até caber nos limites da Parte 2 | Limites cumpridos num computador de 8 núcleos lógicos, com sala de 8, e a [meta em VR](#meta-do-jogo-em-vr) em cada jogo com VR |
| **J5. Os outros no padrão** | RE4 de 2005, VRChat, Cyberpunk, Minecraft e Skyrim, um por vez, nesta ordem ([como](#padronizar-cyberpunk-minecraft-skyrim-e-vrchat)) | Cada um passa na lista de "pronto" dele. No fim, nenhum nome de jogo no programa nem no bridge, conferido por teste |
| **J6. Segundo repositório** | `modbridge-conectores`, com CI própria | Um conector é baixado, instalado e atualizado a partir dele, e nada no ModBridge aponta para o lugar antigo. Depois, acompanhar: em 30 dias, no máximo 1 em cada 4 mudanças de jogo mexe no Kit **(proposta)** |

- **J3 a J6 são uma entrega só** (decidido em 29/12): nada é publicado pelo repositório atual no caminho. Os números continuam só para dizer o que cada parte confere.
- **A J0 vem primeiro** porque é pequena, ajuda desde já e mostra se a separação piorou algo. A J4 pode andar junto com a J2 e a J3.
- As etapas P1 a P7 do progresso começam depois da J1 e andam em paralelo.
- As Partes 4 e 5 começam depois da J3: usam o mesmo manifesto, a mesma instalação e a mesma tela.
- Até essa entrega, o pacote completo de hoje continua saindo, para ninguém ficar sem jogo no meio do caminho.
- Um jogo novo que comece depois da J2 já nasce como pacote.

## Padrão: conhecer o jogo inteiro antes do código

**Decidido em 29/12.** Vale para todas as partes e para todo jogo, novo ou já ligado. Antes de escrever, levantar de uma vez os números de tudo: itens, itens-chave, chefes,
mapas, portas, personagens principais, animações e comandos. A pessoa não descobre caso por caso jogando; ela só confirma no fim.

| Regra | Em vez de |
| --- | --- |
| Achar onde o jogo guarda a lista completa, e ler toda | Somar um número a cada relato |
| Uma regra que valha para todos os parecidos | Uma correção por chefe, porta ou golpe |
| Chamar a função que o próprio jogo usa | Imitar o resultado dela |
| Um jogo só decide cada coisa, e os outros repetem | Cada mundo decidir por si |
| O que a regra não reconhece vai para o log, com o número | Esperar alguém perceber |

| Ferramenta ou guia | Para quê | Situação |
| --- | --- | --- |
| [DESCOBRIR-O-JOGO.md](../DESCOBRIR-O-JOGO.md) | O método, o que perguntar de cada coisa e como anotar o que é lido, visto ou suposto | pronto |
| `tools/ler-jogo.py` | Ler o executável no disco: classes, textos, funções e quem chama cada uma. Só 64 bits do Windows, e não abre o jogo | pronto; provado no Dark Souls III |
| `AGENTS.md`, "A lista inteira antes do código" | Fazer toda IA seguir o padrão | pronto |
| `mb-coop` (`Grab`) | Primeira peça comum feita assim: golpes que prendem dois corpos, sem lista de golpes | testes passam; falta ver no jogo, a dois |
| Executáveis de 32 bits (RE4 de 2005) | A mesma leitura para jogos antigos | não existe |
| Tabelas e roteiros nos arquivos do jogo | Tirar as listas sem abrir o jogo. Cada motor tem o seu formato | não existe; hoje são lidos da memória, com o jogo aberto |

**Cada jogo tem um levantamento** em `games/<jogo>/docs/`, com a lista completa de cada assunto ou a frase "não encontrei, e procurei aqui".

| Jogo | Levantamento |
| --- | --- |
| Dark Souls III | [MARCAS.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/darksouls3/docs/MARCAS.md), o mais completo. Falta conferir os roteiros próprios dos mapas além da Muralha Alta |
| Cyberpunk 2077 | [rtti-notes.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/cyberpunk2077/docs/rtti-notes.md): os tipos do jogo. Falta a lista de missões e escolhas (P4) |
| Os outros | Falta organizar no formato do guia, na etapa de cada um (J5 ou P6 e P7) |

## Parte 1. Jogos separados

**Dois tipos de conector, com o mesmo manifesto, a mesma instalação e a mesma tela:**

| | Oficial | Criado com IA (Parte 4) |
| --- | --- | --- |
| Feito em | Rust, com os crates do Kit | Rust, pela interface em C, mais limitada |
| Pode ter | Tudo: VR, DLSS, co-op, progresso | Estado, eventos e ações |
| De onde vem | Catálogo oficial do ModBridge | Do computador da própria pessoa |

### O que prende hoje

| Onde | O que cita jogos | Vira |
| --- | --- | --- |
| `GameInstallers.All` | Lista fixa de instaladores | Lista lida dos manifestos |
| `ResidentEvil4RemakeInstaller` e parecidos | Uma classe por jogo, quase só com dados | Manifesto |
| `bridge-app` | Compilado com todos os adaptadores | `GenericAdapter` para jogo que chega por conector |
| `CyberpunkInstaller`, `SkyrimInstaller`, `MinecraftInstaller`, `VRChatInstaller` | Passos próprios de instalação | Manifesto e jeitos de instalar comuns (J5) |
| `GameAbilities`, `GameGuide`, `game-art.js`, filtros do Studio | Textos, imagens e listas | Manifesto e arquivos do pacote |
| `Learning/Minecraft`, `VoxelGame`, `SkyrimLiveService` | Regras de um jogo dentro do host | Pacote do jogo ou peça comum, na etapa do jogo (J5) |

**Já ajuda:** cada DLL leva dentro dela o Kit que usa. Um conector não depende dos arquivos de outro.

### Como fica

```text
ModBridge (nenhum nome de jogo)              Conector de um jogo (pacote)
  programa, bridge, instalador comum   ◄──►    manifest.json
  co-op, progresso, saves, medição             DLL do jogo, proxy, textos, imagens, guia
        ▲
        └── catálogo oficial: quais jogos existem e a versão de cada conector
```

#### Manifesto

```json
{
  "format": 1,
  "id": "residentevil4remake",
  "game": "re4",
  "name": "Resident Evil 4 (remake)",
  "connector": "1.4.0",
  "needs": { "modbridge": "0.10.0", "protocol": 15 },
  "find": { "steam": "2050650", "folder": "RESIDENT EVIL 4  BIOHAZARD RE4", "exe": "re4.exe" },
  "versions": [{ "stamp": "69A8F652-E405000", "label": "22377325" }],
  "install": { "kind": "dll", "to": "", "proxy": "dinput8.dll", "files": ["dinput8.dll", "modbridge_re4.dll"] },
  "saves": { "pattern": "*.bin" },
  "supports": { "vr": true, "coop": true, "progress": 1 },
  "choices": [{ "key": "scenes", "name": "Cenas do jogo em VR", "values": ["3d", "screen"] }],
  "notice": "Os saves de jogar com o mod ficam numa pasta do ModBridge."
}
```

- **Só dados.** O manifesto não roda código no ModBridge nem aponta para fora da pasta do jogo. O instalador confere cada caminho.
- Campo desconhecido é ignorado. `format` ou `needs` maior que o suportado: "Atualize o ModBridge para jogar com este mod".
- Jogo com versão desconhecida: mostra o motivo e não instala, como hoje.

#### Nomes e catálogo

**Decidido em 29/12.** Todo jogo segue o mesmo padrão, a partir do `id` do manifesto (não muda depois de publicado):

| O quê | Padrão | Exemplo |
| --- | --- | --- |
| Pasta do código | `conectores/<id>/` | `conectores/residentevil4remake/` |
| Versão no GitHub | `<id>-v<versão>` | `residentevil4remake-v1.4.0` |
| Pacote | `modbridge-<id>-<versão>.zip` | `modbridge-residentevil4remake-1.4.0.zip` |
| Dentro do pacote | `manifest.json` na raiz, e os arquivos do jogo | |

**O `id` é o nome completo do jogo**, como na loja: tudo junto, em minúsculas, sem acento nem pontuação, e com número comum no lugar do romano. Se dois jogos têm o
mesmo nome, o mais novo leva o que o diferencia (`remake`).

| Jogo | `id` | `game` (o de hoje) |
| --- | --- | --- |
| Cyberpunk 2077 | `cyberpunk2077` | `cyberpunk` |
| Dark Souls III | `darksouls3` | `darksouls3` |
| Minecraft: Java Edition | `minecraftjavaedition` | `minecraft` |
| Resident Evil 4 (2005) | `residentevil4` | `re4-2005` |
| Resident Evil 4 (remake) | `residentevil4remake` | `re4` |
| The Elder Scrolls V: Skyrim Special Edition | `theelderscrolls5skyrimspecialedition` | `skyrim` |
| VRChat | `vrchat` | `vrchat` |

- **`game` é o nome curto que já está em uso** nos mods criados, nas sessões e nas pastas de saves. Ele continua igual, para nada disso parar de funcionar. Num jogo novo,
  `game` não é preenchido: vale o `id`.
- **O nome é para organizar; quem manda é o catálogo.** O ModBridge nunca monta um endereço a partir do nome: lê no `catalogo.json` o arquivo, o tamanho e a soma. Assim
  dá para mudar de repositório sem quebrar quem já instalou.
- **A CI monta o catálogo sozinha** a partir dos manifestos, e recusa `id` ou `game` repetido, nome fora do padrão ou versão que já existe. Ninguém edita à mão.
- O catálogo traz, por jogo, como achar (`find`), o que precisa (`needs`) e as últimas versões. Um ModBridge antigo pega a mais nova que serve para ele.
- **Jogo novo aparece sem atualizar o ModBridge**, desde que use um `install.kind` que ele já conhece.
- As DLLs não ficam no código do repositório: a CI compila e publica o pacote.

#### Para a pessoa

1. O ModBridge baixa o **catálogo**, um arquivo pequeno com todos os jogos, e procura quais estão instalados. A procura é feita no computador:
   nenhuma lista de jogos sai dele.
2. Em **Jogar**, aparecem os jogos achados. **Preparar** baixa o conector daquele jogo, com tamanho e progresso.
3. Depois disso, funciona **sem internet**. Atualização do conector é oferecida como a do ModBridge, e nunca com o jogo aberto.
4. A versão anterior fica guardada, para voltar se a nova der problema.

#### Segurança

- O conector é uma DLL que entra no jogo. A **soma de cada arquivo** é conferida antes de abrir. Se não bater, nada é instalado.
- Baixar só do repositório oficial, por conexão segura, e só o que o catálogo oficial lista. Conector de outra pessoa fica fora deste plano.
- **A assinatura não é condição para baixar os conectores** (decidido em 29/12). Ela tem plano próprio: [assinatura](PLANO-ASSINATURA.md). Até lá, quem tomar a conta
  do GitHub consegue trocar um arquivo e a soma dele.
- Para ela entrar depois sem refazer nada, seguir [o que a J3 deve deixar pronto](PLANO-ASSINATURA.md#o-que-a-j3-deve-deixar-pronto).

#### Progresso compartilhado

As seis formas, as regras de conflito, o registro da campanha e a tela ficam no ModBridge. O conector faz só as quatro coisas da Parte 3: publica a
lista, avisa o que mudou, grava o que a sala pedir e responde o que ficou. O campo `supports.progress` é o nível de suporte (1 a 4).

### Padronizar Cyberpunk, Minecraft, Skyrim e VRChat

Os quatro nasceram antes do padrão. Dark Souls III e os dois RE4 usam o `DllGameInstaller` e têm de 77 a 100 linhas cada um; estes têm de 518 a 1.697 linhas
próprias, além de cartões e botões só deles no Studio.

**Padronizar é ter o mesmo caminho, e não os mesmos recursos.** Todo jogo passa a ter manifesto, instalação, cartão em Jogar, diagnóstico, medição e guia iguais.
O que um jogo não tem fica escrito no manifesto, com o motivo, e a tela mostra.

#### Um instalador, quatro jeitos de entrar

O manifesto ganha `install.kind`. O jeito é comum e não sabe de que jogo se trata:

| `kind` | O que faz | Quem usa |
| --- | --- | --- |
| `dll` | Põe a proxy e a DLL ao lado do executável | Cyberpunk, Dark Souls III, os dois RE4 |
| `fabric` | Acha as instalações com Fabric e põe o jar na pasta `mods` | Minecraft |
| `skse` | Instala o SKSE, com o sim da pessoa, e copia plugin, scripts e conteúdo | Skyrim |
| `none` | Não instala nada: só acha o jogo e explica como ligar | VRChat |

#### O que muda em cada um

| Jogo | Hoje foge do padrão em | Passa a |
| --- | --- | --- |
| **VRChat** | Instalador próprio, só para achar o jogo e explicar o OSC. O leitor das bibliotecas da Steam, que os outros usam, mora dentro dele | `kind: none`. O leitor da Steam vira peça comum. Sem DLL, DLSS nem co-op: o jogo tem anti-cheat, e o caminho continua sendo só o OSC |
| **Cyberpunk** | Já entra por DLL e usa o `DllPackage`, mas com instalador, opções de VR e cartão próprios. O co-op usa só as poses do Kit (`mb-coop-pose`), e não o `mb-coop` | `kind: dll`. Opções de VR e de imagem no `choices`. Corpo do amigo, inimigos e vida pelo `mb-coop`, onde o jogo permitir **(hipótese)** |
| **Minecraft** | Instalador próprio, `VoxelGame` e aprendizado dentro do host | `kind: fabric`. As regras de blocos vão para o pacote ou viram peça comum |
| **Skyrim** | O maior de todos: SKSE, avatares, arquivos de configuração, área de trabalho remota e serviço próprio no Studio. O plugin é em C++ | `kind: skse`. Avatares e ajustes viram passos e escolhas do manifesto. O plugin continua em C++ |

#### O que cada um precisa ter

| | Cyberpunk | Skyrim | Minecraft | VRChat |
| --- | --- | --- | --- | --- |
| Manifesto, cartão, diagnóstico e guia iguais | sim | sim | sim | sim |
| [Levantamento do jogo](#padrão-conhecer-o-jogo-inteiro-antes-do-código) | tem os tipos; faltam as listas | falta | falta | só o que ele publica |
| Medir (Parte 2) | sim | sim | sim | só o programa e o bridge |
| Upscaler, quadros gerados e baixa latência | já tem; conferir com a lista do AGENTS | estudar: não tem as peças do ModBridge | estudar: não tem as peças do ModBridge | não se aplica |
| Saves: onde ficam e cópia conferida | falta no instalador | falta no instalador | falta no instalador | não se aplica |
| Saves separados, com a opção marcada | falta | falta | falta | não se aplica |
| Progresso compartilhado (Parte 3) | sim | sim | o jogo já tem mundo em grupo | não se aplica |

"Estudar" quer dizer: medir se é possível e se ajuda, e levar a resposta ao usuário. Nada fica de fora em silêncio.

#### Regras da mudança

- **Primeiro igual, depois melhor.** A mudança para o padrão não altera o que o jogo faz. Recurso novo vem depois, em outra entrega.
- **Quem já instalou não perde nada:** o ModBridge reconhece a instalação antiga e mantém as escolhas.
- **Os saves normais nunca são alterados nem movidos** ao separar. A regra completa está em [Saves separados](#saves-separados).
- **Nenhum mod criado para eles para de funcionar:** nomes de ações, eventos e capacidades continuam os mesmos.
- **Um jogo por vez.** O instalador antigo só é apagado depois que o novo passar.

**Pronto, para cada jogo:** instalar, atualizar, remover e voltar funcionam, também por cima da versão antiga; os exemplos dele rodam; o roteiro no jogo passa; o levantamento dele está escrito; o consumo não
piorou; e não sobra o nome dele no programa nem no bridge.

### Saves separados

**Decidido em 29/12:** todo jogo com save tem a opção **Usar saves separados**, e ela **vem sempre marcada**, também para quem já joga.

- **Marcada:** o jogo com o mod grava numa pasta do ModBridge. Os saves normais não são alterados.
- **Desmarcada:** o jogo usa os saves normais. A tela avisa que o mod passa a gravar neles e faz uma cópia conferida antes.
- **Para ninguém achar que perdeu o progresso:** a pasta separada começa com uma cópia dos saves da pessoa, como já é em Dark Souls III e no RE4 de 2005. Ela
  continua de onde parou.
- **Dark Souls III desmarcado pode banir a conta:** um save mudado pelo mod, levado depois para o online, é motivo de banimento. A tela diz isso e pede uma
  confirmação própria antes de desmarcar.
- Nos três jogos que já separam (Dark Souls III e os dois RE4), falta só a opção de desmarcar.
- Quando a opção existir, acertar a regra dos saves no [AGENTS.md](../../AGENTS.md), que hoje diz que os da pessoa nunca são alterados.
- Trocar a opção não apaga nem junta nada, e só vale com o jogo fechado. A tela mostra qual pasta está em uso.
- O jeito de separar é de cada jogo, e precisa ser provado em Cyberpunk, Skyrim e Minecraft **(hipótese)**. Se num deles não der, dizer ao usuário antes de seguir.
- Cuidar da nuvem da loja: ela não pode trocar um save pelo outro.

## Parte 2. ModBridge leve

### Limites de consumo

#### Programa e bridge

| Situação | Processador | Memória |
| --- | --- | --- |
| **Modo ModBridge**, com ou sem jogo aberto | até **2%** | menos de **256 MB** |
| **Studio** | sem limite fixo; parado, até 2% **(proposta)** | sem limite fixo, mas medida a cada versão |

- **2% é do processador inteiro**, como no Gerenciador de Tarefas. O mesmo trabalho pesa mais num processador menor: 2% de 24 núcleos lógicos é meio núcleo, e
  de 8 é um sexto. Por isso a medida mostra também o gasto em núcleos, e o limite tem de valer num computador de **8 núcleos lógicos** (decidido em 29/12): na prática, até 0,16 de um núcleo.
- **A conta soma todos os processos do ModBridge**: programa, bridge e as páginas da tela (WebView2). Memória é a que só eles usam (bytes privados).
- **Fora da conta, mostrados à parte:** a DLL dentro do jogo (abaixo) e o motor da IA, que só roda se a pessoa ligar.

**O que já se sabe:**

| Medida | Valor |
| --- | --- |
| **Só o bridge**, parado e sem jogo, versão de testes, 24 núcleos lógicos (29/12, 10 s) | 0,06% e 5 a 6 MB privados |
| Sala de 8 pessoas, processador do host (26/12, atualizado em 29/12) | 10,6% **de um núcleo**: 1,3% num processador de 8 |
| Programa com a janela aberta | **ainda não medido**. O WebView2 é o maior risco para os 256 MB **(hipótese)** |
| DLL dentro do jogo (Cyberpunk em VR, por exemplo) | **memória e processador ainda não medidos**: contam no processo do jogo, e não no bridge |

No modo ModBridge, a janela já some e solta o WebView2 quando o jogo conecta. Com uma sala aberta ela fica, e é o caso a medir primeiro.

#### Resposta

**Ideal: abaixo de 5 ms. Teto: 8 ms.** Vale para o caminho do ModBridge, do pedido até o jogo receber e responder.

| Medida de 19/12, com o Minecraft | p50 | p95 | p99 | Pior |
| --- | --- | --- | --- | --- |
| ModBridge → bridge → jogo → volta | 0,46 ms | 0,78 ms | 1,14 ms | **13,4 ms** |

- O normal já está bem abaixo do ideal. **O problema são os picos raros**, e é neles que o trabalho se concentra.
- O Windows pode parar qualquer programa por alguns milissegundos, então "nunca" não dá para garantir. O critério: **99,9% abaixo de 5 ms**, e todo pedido acima de 8 ms
  contado, com hora e etapa **(proposta)**.
- **Não entram**, porque não dependem do ModBridge: o passo do jogo (até 50 ms no Minecraft), a internet entre jogadores e a IA. Aparecem em linhas separadas.

#### Dentro do jogo

8 ms por quadro aqui seria demais: a 120 quadros por segundo, o quadro inteiro tem 8,3 ms. Por isso o conector tem um limite próprio, muito menor.

| O que | Limite **(proposta)** |
| --- | --- |
| Processador, por quadro, sem VR e sem recursos ligados | até 0,5 ms em média, 2 ms no pior |
| Placa de vídeo, com tudo desligado | até 0,1 ms por quadro |
| Memória e memória de vídeo a mais no jogo | medidas por conector, comparadas com a versão anterior |
| VR, DLSS, quadros gerados | sem limite único: cada recurso mostra o próprio custo e o que devolve |
| Mod instalado com tudo desligado | sem diferença de quadros por segundo além da variação normal |

#### Meta do jogo em VR

**Requisito do usuário (29/12): sempre abaixo de 16 ms por quadro, no total**, somando jogo, conector e ModBridge.

| Condição da medida | Valor |
| --- | --- |
| Imagem | **uma tela do headset (um olho)**, na resolução que ele pede; sem essa informação, 2064 x 2208 |
| Upscaler | desligado: resolução nativa |
| Quadros gerados | desligados |
| Tempo | do começo de um quadro ao começo do próximo, sem limite de quadros nem espera do headset |

- **Passa se** o **0,1% low** ficar abaixo de 16 ms (acima de 62,5 quadros por segundo), numa gravação de pelo menos 5 minutos com combate. O pior quadro e quantos passaram
  de 16 ms aparecem sempre, mesmo quando passa.
- **0,1% low** é a média dos quadros mais lentos, 1 em cada 1.000. O 1% low é o mesmo com 1 em cada 100. Os dois aparecem em ms e em quadros por segundo, e com o
  número de quadros usados: com menos de 10.000, o resultado avisa que é pouco.
- O tempo depende do jogo, da placa e da qualidade escolhida. A medida anota os três, e só se comparam gravações iguais neles.
- Não passou? O resultado mostra quanto é do jogo sozinho e quanto é nosso. Se o jogo sozinho já passa, levar ao usuário a qualidade em que cabe.
- **Os dois olhos são medidos à parte**, porque é o que a pessoa joga: o tempo do par e o limite do headset (11,1 ms a 90 Hz).

### Medir com facilidade

Uma ferramenta só, para a pessoa, para a IA e para a CI:

| Entrada | Para quem |
| --- | --- |
| **Medir desempenho**, em Diagnóstico, nos dois modos | Qualquer pessoa: 60 s, com o resultado em frases |
| `modbridge medir --segundos 60 --json` | IA, scripts e CI |
| `mb-loader::cost`, em volta de cada gancho | Quem escreve um conector |

**O que o resultado traz:**

- processador e memória de cada processo, média e pior;
- resposta: p50, p95, p99, p99,9, pior e quantas passaram de 5 e de 8 ms, **por etapa** (programa, bridge, fila, jogo);
- o conector: custo de cada gancho por quadro, média e pior, e o tempo de placa de vídeo de cada recurso;
- o jogo: tempo por quadro, engasgos, processador, placa de vídeo e memória das duas;
- o que está ligado, as versões e o processador, para comparar medidas iguais.

**As três partes, sempre separadas:**

| | Processador | Placa de vídeo | Memória |
| --- | --- | --- | --- |
| **ModBridge** (programa, bridge, tela) | % e núcleos | % e memória de vídeo: a tela também usa | bytes privados |
| **Conector** (dentro do jogo) | ms por quadro, por gancho | ms por quadro, por recurso: olhos, DLSS, quadros gerados, HUD | texturas e memória criadas por ele |
| **Jogo** | % e ms por quadro | % e ms por quadro | memória e memória de vídeo do processo |

- **Quem está segurando o jogo:** o resultado diz se é o processador, a placa de vídeo ou um limite de quadros. Sem isso, dá para otimizar o lado errado.
- **Antes e depois:** três medidas no mesmo ponto do jogo: sem o conector, com ele e tudo desligado, e com os recursos ligados. A diferença é o que o ModBridge custa
  de verdade, também no que nenhum gancho vê.
- **Tempo por quadro, e não só quadros por segundo:** média, p99, **1% low, 0,1% low**, o pior e quantos engasgos. Quadros gerados contam à parte dos desenhados pelo jogo.
- **Em VR:** o tempo que o headset dá por quadro (11,1 ms a 90 Hz), quantos passaram dele e quantos o headset precisou repetir, com os dois olhos na resolução dele.
- A placa de vídeo é medida por marcas de tempo nela mesma, lidas alguns quadros depois, para medir não atrasar o jogo. Se o jogo ou a placa não permitir, o
  resultado diz "não medido", e nunca zero.

**Exemplo:** "O ModBridge usou 0,4% do processador e 118 MB. Resposta normal: 0,8 ms. Passou de 8 ms 1 vez em 60.000, esperando o bridge."

- **Desligada, não pesa:** uma leitura de memória por gancho, como o `cost` já faz.
- Fica só no computador, na pasta de dados. Nada é enviado, e não há nome, conta nem caminho pessoal.
- **Já existe e será juntado:** `mb-loader::cost` (ganchos), as marcas de tempo da placa de vídeo em `mb-vr-d3d12` e `mb-d3d11`, `ModBridge.Bench` (resposta), `mb-re-types::cost` (etapas da RE Engine).
- **Falta:** processador e memória por processo, tempo por etapa, placa de vídeo no DirectX 9, no OpenGL e nos recursos sem marca, o antes e depois, e a tela.

#### Registro dos quadros lentos

**Pedido do usuário (29/12):** todo quadro acima de 16 ms vai para um registro, com estes limites:

| Limite | Valor |
| --- | --- |
| Arquivos | **1 por dia**, para todos os jogos: `desempenho/quadros-lentos-AAAA-MM-DD.csv`, na pasta de dados |
| Quadros por minuto | no máximo **10** |
| Quadros por dia | no máximo **1.000** |

- **Entram os 10 piores do minuto (proposta)**, e não os 10 primeiros: um engasgo grande no fim do minuto não se perde.
- **O que ficou de fora é contado:** o arquivo tem também uma linha por minuto com quantos passaram de 16 ms. Ela não conta nos 1.000 e continua depois deles.
- **Cada quadro traz:** hora, jogo, tempo total, processador e placa de vídeo, a parte do conector e o gancho mais caro, resolução, e o que estava ligado (VR, DLSS, quadros
  gerados). O que não foi medido fica vazio.
- **Carregamento, menu e jogo em segundo plano** ficam marcados, quando o jogo permite saber, para não parecerem engasgo. Quadros gerados não contam: só os do jogo.
- **Ligado sozinho em todo jogo com conector (proposta)**, com um botão para desligar. O conector lê o relógio uma vez por quadro e só guarda em memória; quem grava no disco é o
  bridge, uma vez por minuto. Gravar nunca pode causar um engasgo.
- **Para que serve:** o usuário joga normalmente e depois passa o arquivo para quem vai otimizar. Por isso o arquivo se explica sozinho: no começo de cada sessão, uma linha
  traz as versões do jogo, do conector e do ModBridge, o processador, a placa, o driver e a qualidade escolhida, quando o jogo permite ler.
- **Passar é um clique:** **Copiar o registro de hoje** ou **Abrir a pasta**. No computador dele, a IA lê o arquivo direto da pasta de dados.
- **Condição do usuário: não pode afetar o desempenho.** Limite de 0,02 ms por quadro no jogo **(proposta)**, provado comparando o mesmo trecho com o registro ligado e
  desligado. O que não couber sai do registro automático e fica só no **Gravar**; as marcas de tempo da placa de vídeo são as primeiras a sair.
- Os arquivos com mais de 30 dias são apagados **(proposta)**. A tela **Desempenho** abre o do dia. Nada é enviado, e não há dado pessoal.

#### Onde a pessoa vê

A tela **Desempenho**, em Diagnóstico, nos dois modos:

| Jeito | O que mostra |
| --- | --- |
| **Ao vivo** | ModBridge, conector e jogo, atualizados 1 vez por segundo, com gráfico do último minuto. O que passar do limite fica destacado, com o motivo |
| **Gravar** | Um botão para começar e parar, sem precisar deixar a janela aberta. No fim, o resultado em frases e o detalhe por parte |
| **Histórico** | As gravações guardadas, para comparar duas: antes e depois de uma mudança ou de uma versão |
| **Dentro do jogo** (depois) | Uma linha pequena no canto, desligada por padrão, onde o conector já desenha na tela. Em VR, no painel do ModBridge |

- **Ligar e desligar é na própria tela**, sem reiniciar o jogo. Fechar a janela desliga o ao vivo, mas não uma gravação em andamento.
- **A janela aberta também gasta.** O custo dela aparece em linha separada, e a gravação com a janela fechada é a que vale para conferir os limites.
- Quem quiser mandar a medida para alguém usa **Copiar resultado**, que segue a mesma regra de não levar dados pessoais.

#### Para não piorar com o tempo

- **CI:** com o jogo simulado, confere memória e tempo de processador gasto do bridge, com folga. Resposta em milissegundos **não** reprova um PR: a máquina do GitHub
  oscila e daria falso positivo. Ela é medida num computador de verdade antes de cada versão.
- Cada versão registra as medidas em `docs/benchmarks/`. Piorou mais de 10% **(proposta)**, a causa é explicada antes de lançar.
- O guia [CRIAR-CONECTOR](../CRIAR-CONECTOR.md) passa a pedir a medida do conector.

#### Onde procurar primeiro

A confirmar com a medição, e não antes:

1. WebView2 aberto durante a sala de co-op.
2. Verificações periódicas: situação dos jogos a cada 3 s, e as da sala. Trocar por avisos quando houver.
3. Peças do Studio (editor, compilador, IA) carregadas no modo ModBridge sem uso.
4. Picos de resposta: coleta de memória do .NET, fila do bridge e gravação de log.

#### Otimizar cada jogo

O manifesto poderá trazer **ajustes recomendados** de DLSS, quadros gerados e baixa latência para aquele jogo. Aparecem como sugestão, com o ganho medido; nada é ligado sozinho, e
desligado o jogo fica igual ao original.

## Parte 3. Progresso compartilhado

- **O conteúdo é de cada jogo; o formato é um só.** Cada jogo passa as suas coisas (chefes, missões, karma), sempre no formato padrão do Kit.
- **Quem entende, compara, guarda e envia é o Kit.** Uma forma nova de avanço entra nele, e não no jogo.
- **Três das seis formas já existem** e servem ao Dark Souls III: marca, etapa e entrega única. Faltam escolha, valor e grupo.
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
| Escolhas, valores que descem, aliados | **não existe**: hoje um estado só cresce |

| Jogo | Divide hoje |
| --- | --- |
| Dark Souls III | Chefes, fogueiras, portas, atalhos, alavancas, elevadores, itens de chefe. Missões e mortes de personagens: feitas, falta ver no jogo |
| RE4 remake | História e capítulos, em teste |
| Cyberpunk 2077 | Corpo, combate e saque. Nenhum progresso |
| Skyrim | Declara o co-op, mas o plugin não divide progresso |

### As seis formas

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
- A lista sai do próprio jogo sempre que der, inteira, pelo [padrão](#padrão-conhecer-o-jogo-inteiro-antes-do-código). Uma tabela escrita à mão só entra para dizer o que é **seguro**, com a origem de cada linha.
- Mods podem acrescentar linhas próprias em C#, com o nome do projeto na chave. Sem o mesmo mod nos dois lados, a linha não é dividida.

**O adaptador do jogo faz só quatro coisas, todas no formato padrão:** publicar a lista, avisar quando algo mudou, gravar o que a sala pedir e responder o que ficou gravado. Regras,
conflitos, avisos, cópia do save e tela ficam no Kit.

#### Onde fica guardado

O Kit mantém um **registro da campanha**, igual para todos os jogos, na pasta de dados escolhida pela pessoa: `coop/campanhas/<jogo>/<save>`.

- Guarda o estado de cada chave, quem fez, quando, e se já foi gravado no save do jogo.
- **Continua valendo depois de fechar a sala.** Hoje o registro acaba com ela. Com ele guardado, o grupo volta no outro dia de onde parou, e quem caiu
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

### Etapas

| Etapa | O que entrega | Só passa se |
| --- | --- | --- |
| **P0. Contrato** | As seis formas e a lista no protocolo, com os campos de hoje ainda valendo. Jogo simulado com uma campanha inteira de mentira | Um conector antigo funciona sem mudar nada |
| **P1. Regras comuns** | Escolha, valor e grupo no `ProgressBook`; registro da campanha em disco, quarentena, comparação de campanhas, os dois modos | Teste de 2 a 8 jogadores com queda, repetição, ordem trocada, escolhas opostas, e a sala reaberta outro dia |
| **P2. Tela** | Escolha do modo, assuntos, comparação ao entrar, avisos e registro da campanha | Fotos de cada caso, inclusive com nomes compridos |
| **P3. Dark Souls III** | Passa para o formato novo | O mesmo resultado de antes, no jogo |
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

## Parte 4. Conector criado com IA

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
  idênticos; e cabe no limite por quadro da Parte 2.

### Etapas

| Etapa | Entrega | Pronto quando |
| --- | --- | --- |
| **C0** | Kit em conta comum, com o antivírus ligado | Passa sem bloqueio, ou sabemos o que falta |
| **C1** | Interface em C, DLL que carrega o conector, SDK e jogo de laboratório | O teste automático repete a prova |
| **C2** | Um conector feito à mão, só com a busca guiada, nos dois jogos | Vida e dinheiro certos, também depois de reabrir |
| **Decisão** | Seguir, ou antes criar a extração automática de classes e métodos (Unity, IL2CPP, Unreal). A leitura de classes em C++ já existe (`tools/ler-jogo.py`), mas pede Python e quem entenda o código: falta ligá-la ao Studio | O usuário decide com o resultado da C2 |
| **C3** | Kit e compilação pelo Studio; descoberta com IA; tela e aprovação | Uma pessoa leiga cria um conector sozinha |

**O ponto mais incerto é descobrir qual instrução do jogo muda um valor.** Se falhar na C2, a primeira versão não atende um leigo.

## Parte 5. Mod pronto para mandar

Hoje, mandar um mod a um amigo exige que ele tenha o projeto. A ideia são dois passos:

1. **Arquivo `.mbmod`:** botão **Gerar mod** no Studio. Leva o projeto já compilado, as opções que o jogador pode mudar, avatares com os créditos e uma ficha (autor, jogo, versão mínima, se
   usa IA). O amigo, com o ModBridge instalado, abre com dois cliques.
2. **Mod completo:** o executor vai junto, e o amigo só põe na pasta do jogo. Primeiro o Minecraft, uns 61 MB; depois o Skyrim.

- **O modo ModBridge passa a rodar o mod já compilado**, sem carregar o compilador. Isso ajuda também nos limites da Parte 2.
- **Nunca entram no arquivo:** memória e conversas da companheira, chaves, caminhos do computador e nome de usuário. A conferência mostra a lista do que vai.
- **A IA não vai junto.** Sem ela, o mod roda no modo sem IA e avisa.
- **Antes do passo 2,** testar com o antivírus do Windows ligado. Se barrar, ficamos no `.mbmod`.
- O mod roda com as permissões do amigo: a tela mostra autor e o que ele usa, e diz que isso não é uma proteção.
- Publicar em sites de mods fica para depois: alguns recusam executáveis. Confirmar as regras antes.

## Parte 6. Ideias guardadas

Pedidas ou sugeridas antes, sem data. Nenhuma começa sem o usuário confirmar. Todo jogo desta lista começa pelo
[levantamento](#padrão-conhecer-o-jogo-inteiro-antes-do-código).

| Assunto | Ideia |
| --- | --- |
| **Próximos jogos em VR** | Ready or Not, Elden Ring (só offline), The Witcher 3 Remastered, Borderlands 2 (já tem versão oficial em VR) e Dragon's Dogma 2 |
| **Próximos jogos sem VR** | Baldur's Gate 3, The Witcher 3, Palworld, GTA 5 Enhanced e Luanti |
| **Câmera lenta no co-op do Cyberpunk** | Com Sandevistan ou Berserk: inimigos a 40%, amigos e mundo a 80%, quem ativou mais rápido. A cabeça de quem está em VR nunca atrasa |
| **Veículos no co-op do Cyberpunk** | Passageiro e motorista no mesmo carro, com tiro pela janela |
| **Sala grande misturada** | 8 pessoas: 3 em VR e 5 no monitor, por 30 minutos com combate |
| **Companheira** | "Onde a gente parou?", diário da aventura, relação que evolui, conversar com os dois jogadores no co-op e ver a tela quando você pergunta |
| **Aprendizado** | Personalidade por parceiro, imagem na escolha da tática e outros jogos |

## Riscos

| Risco | Resposta |
| --- | --- |
| ModBridge novo com conector antigo, ou o contrário | `needs` no manifesto, e teste com a versão anterior do conector |
| Dois amigos com conectores diferentes | A sala compara as versões antes de entrar e diz quem precisa atualizar |
| Correção no Kit não chega aos jogos | A CI refaz e publica todos os conectores que usam a peça mudada |
| Padronizar quebra um jogo que já funciona | Um por vez, comparado com o antigo; o instalador antigo só sai no fim |
| Quem usa a versão atual perde os jogos ao atualizar | O ModBridge novo reconhece o que está instalado e baixa o conector na primeira abertura |
| O WebView2 sozinho passa de 256 MB | A J0 mede. Se passar: tela mais simples no modo ModBridge, ou uma janela sem WebView2 para a sala |
| Uma regra geral pega algo que não devia, como começar uma luta de chefe | Rodar a regra contra a lista inteira do jogo, contar o que ela pega e ler as exceções antes de entregar |
| O jogo cifra o executável, ou o motor não guarda nomes | Passar para a próxima fonte do guia, e dizer à pessoa o que não deu para levantar |
| Medir deixa o jogo mais lento | Desligada por padrão; o próprio custo de medir aparece no resultado |

## Decisões que faltam

| Pergunta | Recomendação |
| --- | --- |
| Em que placa de vídeo e qualidade vale a meta de 16 ms em VR? | A placa do usuário e a qualidade em que ele joga, fixas por jogo |
| Os 256 MB valem com a janela aberta? | Sim, em todo o modo ModBridge. Se a J0 mostrar que não cabe, volto com os números |
| O computador de referência tem 8 núcleos lógicos? | **Decidido:** sim, com o limite de 2% dentro deles |
| O limite de 0,5 ms por quadro dentro do jogo serve? | Sim para começar; ajustar com a primeira medida de cada jogo |
| Saves separados em todos os jogos? | **Decidido:** sim, com uma opção que vem sempre marcada |
| O conector tem versão própria? | Sim: é o que permite atualizar um jogo sozinho |
| O segundo repositório é público, com a mesma licença? | Sim: AGPL-3.0, com a mesma permissão para jogos e carregadores |
