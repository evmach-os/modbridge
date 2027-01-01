# Plano: o que falta

> Revisto em 01/01/2027, a pedido do usuário. **Pendência é o que ainda não está feito, ou o que espera uma decisão ou permissão dele.** Jogar, testar com amigos e no computador dele não entra:
> o que tem código e saiu está entregue, e defeito que aparecer volta para cá. O que já foi feito está no histórico do git; como funciona, em [desenho](../desenho).
> O jeito de trabalhar é a [regra 8 do AGENTS.md](../../AGENTS.md).

Nesta pasta: este plano, as [listas do RE4 em VR](LISTAS-RE4.md) e os detalhes do [que não começou](PLANO-MODBRIDGE.md).

## O que falta, na ordem

Ordem aprovada pelo usuário em 01/01/2027.

| # | O que falta fazer |
| --- | --- |
| **1** | **Menu F8 novo nos 4 conectores.** O Kit já esconde o que a placa não aceita; falta cada conector sair com ele |
| **2** | **RE4 em co-op, defeitos:** a escada da torre que não dá para subir (causa desconhecida); inimigos que demoraram uns 3 minutos para aparecer numa área (não investigado) |
| **3** | **RE4 em co-op, sem código:** o que a sala faz num fim de jogo pedido pelo próprio jogo (trilho errado, engolido pelo Del Lago, tempo esgotado); o inimigo escolher o alvo por pontuação (`Aims`, pronto no Kit) |
| **4** | **RE4 em VR:** a campanha inteira no headset (abaixo) |
| **5** | **RE4 de 2005, controles modernos:** tratar chefes, câmeras fixas, trechos especiais (lago, vagonete, jet ski, Ashley sozinha) e os outros personagens (Ada, Ashley, Krauser, Hunk e Wesker), que têm esqueletos próprios. Hoje esses trechos ficam com o controle do jogo |
| **6** | **Consumo do programa:** medir a versão final e otimizar se passar de 2% do processador ou 256 MB |
| **7** | **RE4 com mods e IA**, pela API que já existe: ler o que falta (inimigos por perto, maleta, capítulo), agir (dar itens, criar inimigos, mudar vida) e comandar a Ashley, a primeira meta, que também conversa com a IA |
| **8** | **Medidor e avisos da Steam** com quadros gerados em DirectX 11 (Dark Souls III) e 9 (RE4 de 2005). Adiado pelo usuário |

## Não começou: o usuário decide se e quando

| O que | Detalhes |
| --- | --- |
| Progresso compartilhado no Cyberpunk, depois no Skyrim | [Parte 2](PLANO-MODBRIDGE.md) |
| Conector criado com IA | [Parte 3](PLANO-MODBRIDGE.md) |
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
