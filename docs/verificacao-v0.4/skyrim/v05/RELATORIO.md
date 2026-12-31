# ModBridge Skyrim — rodada final v0.5 (22/12/2026)

Plugin SKSE do ModBridge no Skyrim SE 1.7.104. Os testes rodaram no ambiente isolado (`modbridge-conectores/conectores/theelderscrolls5skyrimspecialedition/scripts/test-env.ps1`):
- o jogo ficou sem foco, atrás das outras janelas;
- a entrada no jogo foi só pelo plugin, nada de teclado ou mouse reais;
- os prints são da própria janela do jogo, e cada um foi aberto antes de contar como prova.

Os detalhes de cada roteiro estão em [../VERIFICACAO.md](../VERIFICACAO.md), na seção v0.5. Nada foi commitado.

## Tabela final

| Capacidade / item | Estado | Prova |
| --- | --- | --- |
| `move_to` (10/30/60 m, desnível, obstáculos, porta, cancelar, no ar) | verificado | mv.txt, mvh2.txt, mvdoor.txt, `mv/`, `obst/` |
| `interact` (baú a 50 m, porta, veio com e sem picareta) | verificado | chest50.txt, mine2.txt |
| `craft` da companheira | verificado por dados; o print falhou porque a ferreira Adrianne fica na frente | craft2.txt |
| Avatar: persistência (célula, salvar/carregar) e troca Lucy↔Kael com o inventário igual | verificado por dados, 20/20 | persist.txt |
| Kael com base e esqueleto masculinos | verificado: base 0x830, `skeleton.nif` e a comparação lado a lado | kael.txt, `final/kael-*` |
| Os 5 avatares r6c em todas as poses | verificado | `final/` |
| Corrida com a velocidade conferida no print | verificado (Lucy e Kael, de lado e de trás) | `final-lucy.txt`, `final-kael.txt` |
| Tecido | sem tremor; o balanço ficou bom e os valores não mudaram | cloth-ajuste-log.txt |
| `dialogue.line` (o texto é o do falante) | verificado por dados | dialogo-carlotta.txt |
| `get_objects` no exterior (grid de células) | verificado por dados | objs-whiterun.txt |
| Proteção de `npc.animation` | feita e testada: recusa pulo e locomoção | anim-guard.txt |
| Studio S1, S2, S4, S11 | verificados | studio.txt |
| Studio S3 | verificado na rodada complementar: 115 arquivos, com 15 `.nif`, 89 `.dds` e os 2 `.physics.json` | [abaixo](#rodada-complementar-área-de-trabalho-remota-exemplos-nativo-e-ia) |
| Opção "Permitir pela área de trabalho remota" | verificado: o Studio grava `[game] allow_remote_desktop`, a escolha volta ao reinstalar e o jogo abriu pelo Studio numa sessão remota | `studio/rdp-*.jpg`, `v06/rdp-jogo-aberto.jpg` |
| Studio S5 (6 exemplos no jogo) | 01, 02, 04 e 06 funcionam; 03 e 05 só em parte (o Skyrim não declara cura/fogo, nem `path`/`eat` do jogador; o revide do 05 lê o evento ao contrário) | `v06/ex*` |
| Parceiro nativo (S6–S7) | verificado: `!abrir` durante a luta sai depois dela; Lucy↔Kael continua a mesma parceira (nome, memória, corpo novo rastreado) | `v06/nat-*` |
| Enviar para o Skyrim (S8–S10) | verificado com o jogo aberto (fica guardado) e fechado (vai para o jogo); o avatar novo aparece vestido no jogo. A base feminina quebra no Blender (bug do `mb-blender`) | `v06/blender-vento.jpg`, `v06/s10-vento-no-jogo.jpg` |
| IA local (gemma-4-E2B-it na GTX 1660 SUPER) | parcial: a parceira com IA cumpriu 3 de 5 pedidos, em 8 a 19 s cada | `v06/ia-*.txt` |

## Avatares r6c

### Lucy

Ao sol: de frente, close do rosto e close do tecido.

![Lucy de frente](final/lucy-parada-frente.jpg)
![Lucy, rosto](final/lucy-close-cabelo.jpg)
![Lucy, tecido](final/lucy-close-tecido.jpg)

À sombra: close do rosto e close do tecido.

![Lucy à sombra, rosto](final/lucy-sombra-close-cabelo.jpg)
![Lucy à sombra, tecido](final/lucy-sombra-close-tecido.jpg)

Correndo de lado (6,5 m/s) e de trás (6,7 m/s), sentada com a câmera baixa e virando:

![Lucy correndo de lado](final/lucy-correndo-1.jpg)
![Lucy correndo de trás](final/lucy-correndo-costas-1.jpg)
![Lucy sentada](final/lucy-sentada.jpg)
![Lucy virando](final/lucy-girando-1.jpg)

### Kael

De frente, de costas e de costas com sol lateral:

![Kael de frente](final/kael-parada-frente.jpg)
![Kael de costas](final/kael-close-costas.jpg)
![Kael de costas, sol lateral](final/sol-lateral/kael-close-costas.jpg)

Correndo de lado e de trás:

![Kael correndo de lado](final/kael-correndo-1.jpg)
![Kael correndo de trás](final/kael-correndo-costas-1.jpg)

### lucy_traje, seed_san e twist

![lucy_traje](final/lucy_traje-parada-frente.jpg)
![seed_san](final/seed_san-parada-frente.jpg)
twist

## Movimento

move_to 60 m: chegou
Com obstáculos: portão
Pela porta: ela lá fora
Desnível: ela no alto
No veio da mina

## Studio

O Studio rodou isolado e foi comandado pelo JSON-RPC da página, sem foco:

Studio conectado ao jogo

## Consertos desta rodada

- **Pacote de corrida:** recebeu a flag de velocidade preferida.
- **Marcador:** passou a ser posto com `MoveTo`.
- **Porta:** quando a célula dela não está carregada, ela reaparece ao lado do jogador. Isso está documentado no CONTRACTS §22.8 e no README.
- **`npc.animation`:** só aceita `Idle*` seguros, com o ator vivo e com 3D.
- **"vestindo de novo":** agora só depois de 2 conferências seguidas e no máximo a cada 15 s.
- **Prova do esqueleto:** os ossos de seio não existem no SE, então a prova passou a ser a base, o sexo e o `skeleton.nif`.
- **`MB_PkgWait`:** perdeu a flag "Weapon Drawn", que veio do pacote vanilla copiado.
- **Estado da companheira:** ganhou `extra.avatar` e `extra.avatar_worn`.
- **Ambiente de teste:**
  - modo sobrevivência desligado;
  - câmera "auto vanity" desligada;
  - `//press` e `//close` no chat (`[dev] chat_input`).

## Falhas e pendências

- **Print da forja:** a Adrianne tapa a vista em todos os ângulos tentados. Os dados passam.
- **Studio S3, S6–S10 e IA local:** ficaram para a rodada complementar, no fim deste relatório.
- **Observação:** depois de cancelar, ela às vezes anda cerca de 3,4 m antes de parar.

Para refazer as fotos: `powershell -ExecutionPolicy Bypass -File modbridge-conectores\conectores\theelderscrolls5skyrimspecialedition\scripts\retomar-v05.ps1`

## Rodada complementar: área de trabalho remota, exemplos, nativo e IA

Rodou em 22/12/2026, depois do commit da rodada final. Mesmas regras de antes:
- jogo sem foco, atrás das outras janelas;
- entrada só pelo plugin;
- prints da janela do jogo, cada um aberto antes de contar como prova.

O Studio rodou isolado e foi comandado pelo JSON-RPC da página. Os detalhes estão em [../VERIFICACAO.md](../VERIFICACAO.md), na seção "v0.5 — rodada complementar".

### Área de trabalho remota

A opção saiu do `[dev]`. Agora é `[game] allow_remote_desktop`:
- o padrão é `false`;
- o nome antigo, em `[dev]`, ainda vale.

No cartão do Skyrim, o Studio ganhou a caixa "Permitir pela área de trabalho remota":
- quando a sessão é remota e a caixa está desmarcada, aparece um aviso;
- a escolha fica nas configurações do Studio e é regravada no `ModBridge.toml` ao instalar ou atualizar;
- o instalador também mantém o valor que já estava no arquivo ao atualizar.

Aviso na sessão remota

Desinstalei e instalei de novo, e a caixa voltou marcada:

Caixa marcada depois de reinstalar

Com isso, "Abrir com SKSE" abriu o jogo nesta sessão remota. O log mostra a linha `allow_remote_desktop: o jogo abre também numa sessão de Área de Trabalho Remota`.

Jogo aberto pelo Studio na sessão remota

### Os 6 exemplos no jogo (S5)

| Exemplo | O que aconteceu no jogo |
| --- | --- |
| 01 Esperar e acampar | Funciona. Com `!espera` ela ficou a 9,3 m enquanto o jogador se afastava. `!acampa 8` entrou no modo sandbox, mas ela quase não passeou em 20 s. `!segue` a trouxe de volta, a 3,6 m. |
| 02 Portas e baús | Funciona. O barril respondeu "Fechei o baú" e a porta "Abri a porta" (em 39 s). Uma porta no alto de um patamar respondeu "Não consigo chegar lá". O contador do exemplo diz "portas abertos". |
| 03 Magia de cura | Só em parte. O Skyrim declara apenas `unlock` e `light_torch`, então `!curar` responde "Não sei curar aqui" e não há fogo. |
| 04 Companheira de aventura | Funciona. Trocou a aparência para seed_san (vestida), abriu o baú e a porta, revistou o lobo e guardou o comentário até a luta acabar. |
| 05 Ação e reação | Só em parte. `!ativar` funciona perto do baú (de longe, responde `too_far`). `!ir` e a poção não andam, porque o Skyrim só aceita `activate`, `craft` e `stop` do jogador. O revide nunca dispara: o exemplo trata `source`/`target` do `entity.damaged` ao contrário do contrato. |
| 06 Memória da companheira | Funciona. Registrou o lugar (The Bannered Mare), as missões e as falas, e respondeu `!locais`, `!missoes` e `!lembra`. |

Exemplo 02: porta aberta
Exemplo 04: aparência seed_san

### Parceiro nativo sem IA (S6–S7)

- **`!abrir` durante a luta:** dei a ordem com dois lobos atacando. O nativo esperou a luta acabar e abriu o barril em 10 s.
- **O prazo agora pausa em combate.** Antes, nos exemplos, uma porta pedida no fim de uma luta estourava o prazo de 40 s porque a luta a levava para longe. Agora o prazo para enquanto ela luta, tanto no Papyrus (`GoTo`) quanto no plugin. O log mostra o contador parado em "1 s" durante a luta.
- **Lucy↔Kael é a mesma parceira.** O nome e a memória continuam, e o corpo novo é rastreado (`0xFF00083C → 0xFF000A9A → 0xFF000AB4`). As trocas ficaram na memória.

Ordem dada no meio da luta
Kael, vestido
De volta a Lucy

### Enviar para o Skyrim (S8–S10)

Usei o Blender 5.3.1 aberto pelo Studio, sem foco, e fechei só ele depois. O personagem "Vento" foi criado com base masculina, casaco de couro e cabelo.

| Situação | Resultado |
| --- | --- |
| Jogo aberto | O avatar foi gerado e guardado, e o Studio pediu para fechar o jogo e copiar. |
| Jogo fechado | "Copiar para o jogo" levou 26 arquivos e atualizou o ESP. Um segundo envio, com o cabelo loiro, atualizou o mesmo avatar. |

No jogo, `!aparencia vento` vestiu a parceira com ele.

A base **feminina** quebra no `criar_corpo` com `TypeError` (`tools/mb-blender/mb_blender/character.py:273`). Desde a r6, o spec da Lucy tem `shoes: None`, mas o `create` ainda pede o sapato. Isso está fora da minha área.

No Blender
No jogo

### IA local

Abri uma instância própria do motor-llm, com dados temporários e a pasta de modelos só para leitura. Só a GTX 1660 SUPER ficava visível, e o `nvidia-smi` confirmou o processo nela. O modelo foi o gemma-4-E2B-it. Fechei a instância no fim.

**Teste curto:** uma pergunta simples respondeu em 0,6 s.

**05-PlayerIA:** a IA escolhe o ponto a cada 5,1 a 5,6 s, mas o jogador não anda, porque o `path` não existe no Skyrim.

**06-MemoriaDaCompanheiraIA:**

| Pedido | Resultado |
| --- | --- |
| "onde estamos" | Respondeu em 11,4 s, com "WhiterunWorld". |
| "espera aqui" | Deu a ordem `wait` em 4,4 s. |
| "vem comigo" | Só repetiu a frase e não deu a ordem `follow`. |

**Parceira com IA**, 5 pedidos (ia-parceiro-pedidos.txt):

| Pedido | Tempo | Resultado |
| --- | --- | --- |
| "Lucy, espera aqui." | 19,2 s | ok: `wait` |
| "Lucy, vem comigo." | 8,0 s | falhou: só repetiu "vem comigo" |
| "Lucy, abre o barril aqui perto." | 9,5 s | falhou: o `interact` sem alvo deu `not_found`, mas ela disse "Abrei o barril" |
| "Lucy, muda sua aparência para kael." | 12,0 s | ok: `swap_base`; depois ela ficou ociosa |
| "Lucy, o que você lembra de hoje?" | 16,9 s | ok, mas a resposta foi vaga; a conversa passou de 8192 tokens e foi compactada |

O primeiro uso deu timeout de 30 s, porque os 2 exemplos de IA pedem o **gemma-4-E4B-it** em `gpu:0`. O E4B carregou na 1660 junto com o E2B e travou a placa. Trocar a cópia para E2B e reabrir o motor resolveu. Na máquina do usuário, `gpu:0` é a 3080 Ti, a mesma do jogo.

### Outros consertos desta rodada

- **Prazo das ordens:** não corre enquanto ela está em combate (`Papyrus.cpp` e `MB_ControlQuest.GoTo`).
- **Ambiente de teste:**
  - tutoriais desligados (`[Interface] bShowTutorials=0`), porque o "Health Low" pausava o jogo;
  - `allow_remote_desktop` gravado em `[game]`.

### Falhas e pendências desta rodada

- **Exemplos 03, 05 e 05-PlayerIA:** pedem cura, fogo, `path` e `eat`, que o Skyrim não declara.
- **Revide do 05 (e do 05-PlayerIA e do `OnOwnerHurt` do 03):** compara `TargetId` com o jogador, mas pelo contrato `source` é o atingido. Os exemplos ficam em `host/examples`, fora da minha área.
- **`mb-blender`, base feminina:** quebra; precisa pular o sapato quando ele é `None`.
- **IA:** "vem comigo" não vira `follow`, e um `interact` que falha é narrado como sucesso.
- **Prazo do lado do host:** o prazo de 45 s do nativo continua correndo com o jogo pausado num menu.

