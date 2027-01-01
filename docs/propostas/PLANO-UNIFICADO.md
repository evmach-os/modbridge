# Plano: o que falta

> Revisto em 31/12/2026, a pedido do usuário: **o que já foi feito saiu daqui** e está no histórico do git. O jeito de trabalhar é a [regra 8 do AGENTS.md](../../AGENTS.md).
> Os detalhes de cada parte estão no [plano geral](PLANO-MODBRIDGE.md), no do [RE4 remake](PLANO-RE4-REMAKE.md) e no do [RE4 de 2005](PLANO-RE4-2005.md).

## Já entregue

O programa 0.10.2; os 7 conectores no repositório deles, com catálogo e versão por jogo; o RE4 em co-op; o Dark Souls III com amigos (S1 a S6); Reprojeção, XeSS e NVIDIA no monitor; o
download dos arquivos pelo fabricante; o menu no F8. **Os conectores 1.1.0 não foram vistos no jogo antes de sair:** o que aparecer jogando volta para cá como defeito.

## O que falta, na ordem

A ordem é **proposta**: falta o ok do usuário.

| # | O que | Sai como |
| --- | --- | --- |
| **1** | **Registro detalhado** para todos os jogos: já está na `main` dos dois repositórios. Falta publicar as versões e ver no jogo se a conversa sai legível | ModBridge 0.10.3 e um conector novo de cada jogo |
| **2** | **Jogar com o amigo** em dois computadores, no RE4 e no Dark Souls III, e consertar o que aparecer | RE4 e Dark Souls III 1.1.x |
| **3** | **RE4 em co-op, o que não tem código:** o que acontece com a sala num fim de jogo pedido direto pelo jogo (trilho errado, engolido pelo Del Lago, tempo esgotado); o inimigo escolher o alvo por importância (`Aims`, que já existe no Kit) | RE4 1.2.0 |
| **4** | **RE4 em VR**, a campanha inteira no headset (abaixo) | RE4 2.0.0 |
| **5** | **Medidor e avisos da Steam** com quadros gerados em DirectX 11 (Dark Souls III) e 9 (RE4 de 2005). O do DirectX 12 está feito | quando der |
| **6** | **O resto do plano geral:** progresso no Cyberpunk, no Skyrim e nos próximos; conector criado com IA; mod pronto para mandar | a decidir |

### Conhecido no co-op do RE4, para olhar se incomodar

- As mortes feitas pelo amigo podem não entrar na contagem do jogo (luta do sino, desafios de baixas). Pelo menos 2 de 3 medidas contaram; o conserto só entra se não contar em dobro.
- Quem está caído longe e assiste vê a casa mais clara e fria. Sem prioridade (decisão do usuário, 30/12).
- A mão do amigo fica de 15 a 30 cm fora em alguns momentos da facada.
- A Reprojeção ainda deixa algum rastro em volta de quem corre: ela inventa o fundo que o corpo descobre. Quem quiser menos rastro usa XeSS ou NVIDIA, que atrasam um pouco.

## RE4 em VR

"Em desenvolvimento", desligado na tela Jogar. **Todo trecho em que a pessoa controla o personagem é jogável no headset**, sem ir ao monitor. A lista está em [LISTAS-RE4.md](LISTAS-RE4.md).

1. Conferir primeiro se trocar o tamanho do DLSS com o jogo aberto ainda para a placa. O conserto está no código, e não foi visto.
2. Del Lago: visto errado uma vez.
3. Ler no código os 36 itens em que não se sabe se há algo feito.
4. O que pode impedir de avançar (botões sem gesto, lasers, guindaste, canhão, enigmas, arpão), depois o que tira a vista dos olhos (veículos, peças que prendem, armas fixas).
5. Telas, tutoriais e mãos.
6. Mods e IA; Caminhos Distintos e Mercenários, em entrega separada.

**Só o usuário testa:** 20 minutos com o headset de verdade, e os quadros gerados da NVIDIA em VR.

## Metas de desempenho

- **VR:** um olho a 2064 x 2208. No computador principal, 0,1% low abaixo de 16 ms, sem upscaler nem quadros gerados. No de testes, mais fraco, 99,9% dos quadros abaixo de 20 ms.
- **Programa e bridge:** até 2% do processador e menos de 256 MB ([como se mede](PLANO-MODBRIDGE.md)). Falta medir a versão final.

## Decisões que continuam valendo

- **O co-op funciona com VR e com monitor**, em qualquer combinação. Um jogo só decide cada coisa, e o outro repete.
- **Inimigos mais resistentes:** o jogo com equilíbrio próprio para mais de um jogador usa o dele (Dark Souls III); os outros ganham 15% de vida, que o host pode mudar. Nunca os dois juntos.
- **A dificuldade é a do host**, só enquanto a sala está aberta; o save do convidado não muda.
- **Cada conector tem a própria versão**, e o ModBridge não leva nenhum dentro. O do VRChat é a única exceção no bridge, porque o jogo não aceita mods.
- **FSR: fora.** O quadro gerado sem IA não compensa, e o com IA só roda em placas AMD. Reabrir se alguém com Radeon for usar.
- **Versão modificada da NVIDIA para RTX 20 e 30: fora**, nem por link. A licença proíbe.
- **"Duas imagens" do ModBridge: fora.** Errava de 11% a 24% dos pontos em volta de quem se mexe, contra 3% a 12% do XeSS, com o mesmo atraso.

## A decidir, sem pressa

Três peças não citam nenhum jogo, mas hoje só um usa cada uma: a ligação com o bridge em Java (Minecraft), o cálculo de tecido (`ClothSolver.h`, Skyrim) e o leitor de OSC (VRChat). Vão para o
Kit se um segundo jogo precisar.
