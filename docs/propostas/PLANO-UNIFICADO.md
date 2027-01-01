# Plano: o que falta

> Revisto em 01/01/2027, a pedido do usuário. **Pendência é o que ainda não está feito, ou o que espera uma decisão ou permissão dele.** Jogar, testar com amigos e no computador dele não entra:
> o que tem código e saiu está entregue, e defeito que aparecer volta para cá. O que já foi feito está no histórico do git; como funciona, em [desenho](../desenho).
> O jeito de trabalhar é a [regra 8 do AGENTS.md](../../AGENTS.md).

Nesta pasta: este plano, as [listas do RE4 em VR](LISTAS-RE4.md) e os detalhes do [que não começou](PLANO-MODBRIDGE.md).

## A prioridade: todos os jogos no mesmo nível

Pedido do usuário em 01/01/2027: **todo jogo escolhido tem VR e co-op completo**, antes de qualquer ideia nova. O Resident Evil 4 de 2005 saiu do projeto, por enquanto.

**Co-op completo:** os corpos dos dois, inimigos e chefes, itens, portas e lugares, história, missões e escolhas, cenas, morte e fim de jogo, e a decisão do inimigo. Funciona com VR e com monitor.
**VR completo:** a [regra 3 do AGENTS.md](../../AGENTS.md), do começo ao fim no headset.

| Jogo | VR | Co-op |
| --- | --- | --- |
| **Resident Evil 4 (remake)** | quase tudo; falta o que está abaixo | o mais completo, com história; faltam 2 defeitos e 2 partes |
| **Cyberpunk 2077** | feito, com partes por terminar | corpos, combate e saque; sem missões nem escolhas |
| **Dark Souls III** | não tem (DirectX 11) | quase tudo; missões feitas, nunca vistas no jogo |
| **Skyrim SE** | não tem (DirectX 11) | escrito, nunca visto no jogo; sem missões |
| **Minecraft** | não tem (OpenGL ou Vulkan) | o do próprio jogo |
| **VRChat** | o do próprio jogo | o do próprio jogo |

### Peças que servem a mais de um jogo (Kit)

| # | Peça | Para quem |
| --- | --- | --- |
| **K1** | **Decisão do inimigo:** completar a pontuação (abaixo) | RE4, Cyberpunk, Skyrim |
| **K2** | **Progresso compartilhado:** as três formas que faltam, escolha, valor e grupo ([Parte 2](PLANO-MODBRIDGE.md)) | Cyberpunk, Skyrim |
| **K3** | **VR em DirectX 11:** hoje o Kit só entrega a imagem ao headset em DirectX 12. Mãos, menus e conforto já existem e se aproveitam | Dark Souls III, Skyrim |

### Os jogos, na ordem

| # | Jogo | O que falta fazer |
| --- | --- | --- |
| **1** | **RE4 remake** | Os defeitos do co-op: a escada da torre (há uma suspeita, sem prova) e os inimigos que demoraram uns 3 minutos (causa desconhecida). O fim de jogo pedido pelo próprio jogo (trilho errado, Del Lago, tempo esgotado). A campanha inteira no headset (abaixo) |
| **2** | **Cyberpunk 2077** | Missões e escolhas no co-op. No VR: as armas de projétil seguirem a mão, e levantar o que o RE4 já tem e ele não |
| **3** | **Dark Souls III** | VR, com a K3. Conferir se as missões andam juntas |
| **4** | **Skyrim SE** | Provar o co-op que já está escrito; até lá, o manifesto não deve anunciá-lo. Dividir as missões. VR, aproveitando o do Dark Souls III |
| **5** | **Minecraft** | VR. O Kit não tem nada para OpenGL nem Vulkan: primeiro decidir o caminho |

### A decisão do inimigo (K1)

É padrão de todo jogo com co-op, e cada um usa uma das duas:

- **A do jogo:** quem ele viu primeiro ou está mais perto. É a do Dark Souls III, que já nasceu para vários jogadores.
- **A do ModBridge** (`Aims`, no Kit), por pontuação. É a dos outros.

Já pontua: distância, dano recente, estar na frente, estar se curando, não ficar trocando de alvo e dar a vez a quem espera. Perfis: comum e chefe. O RE4 remake já a chama, sem ter sido visto no jogo.

Falta:

1. **Perceber antes de escolher.** Para cada pessoa, o inimigo não notou, desconfia ou viu. Só vira alvo quem ele viu; um pode ser descoberto e o outro continuar escondido. Conta distância, campo de visão, paredes e estar agachado. Perdeu de vista: procura no último lugar e depois esquece.
2. **Chamar a atenção:** tiro e barulho fazem desconfiar do lugar, e um inimigo avisa os que estão perto.
3. **Quem ele viu primeiro** e **armadura ou peso** entram na nota.
4. **Mais perfis:** bruto (quem bate mais nele), caçador (quem está ferido ou sozinho), atirador (quem está longe e à vista) e guarda (quem entrou na área). O conector só diz qual é o de cada inimigo.
5. **A escolha** entre a do jogo e a do ModBridge, com o padrão de cada jogo.

Sempre: só o jogo do host decide, ninguém troca de alvo no meio de um agarrão ou de uma cena, e sozinho o jogo fica igual ao original. **Ponto incerto:** como cada jogo calcula se viu o jogador dele; para o amigo, a conta é nossa.

## Fora dos jogos

| O que | Detalhes |
| --- | --- |
| **Menu F8 novo nos conectores** | O Kit já esconde o que a placa não aceita; falta cada conector sair com ele |
| **Consumo do programa** | Medir a versão final e otimizar se passar de 2% do processador ou 256 MB |

## Depois dos jogos: o usuário decide quando

| O que | Detalhes |
| --- | --- |
| **Diretor de partida** | A IA como o mundo: história, inimigos, acontecimentos e cenas. Falta à IA um conjunto de ferramentas do mundo: hoje há as do companheiro, as do NPC e as do jogador |
| **Tradução** | Tirar os textos do jogo, traduzir antes de mostrar e pôr no lugar; ou ao vivo, um pouco antes. Serve primeiro ao Skyrim SE, que não tem português |
| RE4 com mods e IA | Ler o que falta (inimigos por perto, maleta, capítulo), agir (dar itens, criar inimigos, mudar vida) e comandar a Ashley, que também conversa |
| Conector criado com IA | [Parte 3](PLANO-MODBRIDGE.md) |
| Medidor e avisos da Steam com quadros gerados em DirectX 11 (Dark Souls III) | Adiado pelo usuário |
| Caminhos Distintos (com o gancho da Ada) e Mercenários em VR | Só depois da campanha pronta |

### Conhecido no co-op do RE4, para olhar se incomodar

- As mortes feitas pelo amigo podem não entrar na contagem do jogo (luta do sino, desafios de baixas). Pelo menos 2 de 3 medidas contaram; o conserto só entra se não contar em dobro.
- Quem está caído longe e assiste vê a casa mais clara e fria. Sem prioridade (decisão do usuário, 30/12).
- A mão do amigo fica de 15 a 30 cm fora em alguns momentos da facada.
- A Reprojeção ainda deixa algum rastro em volta de quem corre: ela inventa o fundo que o corpo descobre. Quem quiser menos rastro usa XeSS ou NVIDIA, que atrasam um pouco.

## RE4 em VR

"Em desenvolvimento", desligado na tela Jogar. **Todo trecho em que a pessoa controla o personagem é jogável no headset**, sem ir ao monitor. A lista está em [LISTAS-RE4.md](LISTAS-RE4.md).

1. Del Lago: a vista está errada.
2. Ler no código os 36 itens em que não se sabe se há algo feito, e fazer o que faltar. Primeiro o que pode impedir de avançar: botões sem gesto, lasers, guindaste, enigmas, arpão.
3. Comparar o cabelo granulado de perto, e consertar se for defeito.

## Metas de desempenho

- **VR:** um olho a 2064 x 2208. No computador principal, 0,1% low abaixo de 16 ms, sem upscaler nem quadros gerados. No de testes, mais fraco, 99,9% dos quadros abaixo de 20 ms.
- **Programa e bridge:** até 2% do processador e menos de 256 MB ([como se mede](PLANO-MODBRIDGE.md)).

## Decisões que continuam valendo

- **O co-op funciona com VR e com monitor**, em qualquer combinação. Um jogo só decide cada coisa, e o outro repete.
- **Inimigos mais resistentes:** o jogo com equilíbrio próprio para mais de um jogador usa o dele (Dark Souls III); os outros ganham 15% de vida, que o host pode mudar. Nunca os dois juntos.
- **A dificuldade é a do host**, só enquanto a sala está aberta; o save do convidado não muda.
- **Cada conector tem a própria versão**, e o ModBridge não leva nenhum dentro. O do VRChat é a única exceção no bridge, porque o jogo não aceita mods.
- **Saves sempre separados** nos jogos que já separam. A opção de usar os normais saiu do plano (01/01/2027), e a de gerar um mod pronto para mandar a alguém também.
- **FSR: fora.** O quadro gerado sem IA não compensa, e o com IA só roda em placas AMD. Reabrir se alguém com Radeon for usar.
- **Versão modificada da NVIDIA para RTX 20 e 30: fora**, nem por link. A licença proíbe.
- **"Duas imagens" do ModBridge: fora.** Errava de 11% a 24% dos pontos em volta de quem se mexe, contra 3% a 12% do XeSS, com o mesmo atraso.

## A decidir, sem pressa

Três peças não citam nenhum jogo, mas hoje só um usa cada uma: a ligação com o bridge em Java (Minecraft), o cálculo de tecido (`ClothSolver.h`, Skyrim) e o leitor de OSC (VRChat). Vão para o
Kit se um segundo jogo precisar.
