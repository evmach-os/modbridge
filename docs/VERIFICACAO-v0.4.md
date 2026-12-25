# Verificação da v0.4.0

Skyrim Special Edition como novo jogo, avatares, Studio com IA de programação e Blender, e motor-llm com provedores
online, aprendizado e 3D. Feita em 21 e 22/12/2026, no Windows 11, com o Skyrim 1.7.104 e o SKSE 2.3.1.

**Verificado** aqui quer dizer visto no jogo ou no programa de verdade, com print ou registro conferido. O que passou só
contra simulação está dito assim.

## Resumo

| Área | Situação |
|---|---|
| Skyrim: companheira, movimento, objetos, avatares | Verificado no jogo |
| Studio com o Skyrim: instalar, abrir, exemplos, parceiro, enviar personagem | Verificado; 2 dos 6 exemplos só em parte |
| Companheira com IA local no Skyrim | **Em parte:** cumpriu 3 de 5 pedidos |
| Studio: Programar e Blender | Verificado com IA simulada; falta com um modelo real |
| 3D local (TripoSR) até o Blender | Verificado na RTX 3080 Ti |
| Provedores online e 3D por API | **Não verificado:** só contra servidores falsos |
| Minecraft com o mod 0.4.0 | **Não verificado no jogo:** compila e passa nas suítes |

## Suítes automáticas

Rodadas em 22/12/2026 sobre o código da versão (o motor-llm, em 21/12/2026):

| Suíte | Passaram | Falharam | Pulados |
|---|---|---|---|
| Bridge (Rust) | 348 | 0 | 9 |
| Host, Studio e ESP (.NET) | 1.402 | 0 | 5 |
| Avatares (Python) | 32 | 0 | 0 |
| motor-llm, com modelos reais e CUDA | 140 | 0 | 6 |

O mod do Minecraft não tem testes próprios; ele compila no build do pacote.

A primeira rodada das suítes, com o que foi corrigido, está em [verificacao-v0.4/SUITES.md](verificacao-v0.4/SUITES.md).

## Skyrim no jogo

| O quê | Resultado |
|---|---|
| Ir a 10, 30 e 60 m | Chega a 1,2, 0,9 e 0,1 m do ponto |
| Contornar casas em Whiterun, 25 a 56 m | Chegou nos 4 destinos |
| Subida de 14 m | Chegou (a prova é a medição) |
| Sair de uma casa com o jogador | Reaparece ao lado dele, como os seguidores do jogo; não atravessa a porta andando |
| Baú a 50 m, veio de minério, forja | Foi até lá e fez; a forja está sem foto |
| Lugar impossível | Avisa que não conseguiu |
| Lucy↔Kael | Inventário igual em todas as trocas; continua o mesmo parceiro, com nome e memória |
| Salvar e carregar, trocar de célula, lutar, cair | O avatar continua |
| Pedir para abrir um baú no meio de uma luta | Espera a luta acabar e abre |

Chegada depois de 60 m
Ordem dada no meio da luta

### Avatares

| Lucy | Lucy correndo |
|---|---|
| Lucy | Lucy correndo |

| Kael | Kael correndo |
|---|---|
| Kael | Kael correndo |

| Traje da Lucy | Seed-san | Twist |
|---|---|---|
| Traje | ![Seed-san](verificacao-v0.4/prints/seed_san-parada-frente.jpg) | ![Twist](verificacao-v0.4/prints/twist-parada-frente.jpg) |

O tecido da saia e do casaco tem física própria, sem tremor, a 11–24 µs por quadro. A Lucy e o Kael são modelos
originais; os créditos dos demais vão no pacote, em `CREDITOS-AVATARES.md`.

## Studio

- **Área de trabalho remota:** o Skyrim recusa abrir numa sessão remota. O cartão do jogo ganhou a opção para permitir, com
  aviso.
- **Enviar para o Skyrim:** personagem criado no Blender aparece no jogo, na lista de aparências.
- **Desinstalar:** a pasta do jogo volta a ser igual à de antes.
- **Exemplos do Skyrim:** 01, 02, 04 e 06 funcionam. O 03 não cura, porque o jogo não oferece magia de cura à companheira.
  No 05, o jogador só ativa objetos e fabrica. O revide do 03 e do 05 foi corrigido depois dessa rodada e **não foi
  testado de novo no jogo**.

| Opção de área remota | Personagem no Blender | O mesmo no jogo |
|---|---|---|
| Aviso | Blender | ![No jogo](verificacao-v0.4/prints/s10-vento-no-jogo.jpg) |

Programar: mudanças para revisar (IA simulada)
Objeto 3D gerado e aberto no Blender

## Defeitos conhecidos

1. **Companheira com IA local (gemma-4-E2B-it):** "vem comigo" só foi repetido, e ela disse ter aberto um barril que não
   achou. Respondeu em 8 a 19 s, numa GTX 1660 SUPER.
2. **O jogo congelou uma vez**, logo depois de um pulo pedido por comando enquanto ela corria. Não se repetiu em duas
   tentativas e a causa não está provada. O plugin agora recusa pulos e outras animações arriscadas.
3. **Lucy sentada:** a frente da saia sobe até a barriga. O short cobre.

   Lucy sentada
4. **Cancelar uma ordem:** às vezes ela ainda anda uns 3 m antes de parar.
5. **Parceiro:** o prazo das ordens continua correndo com o jogo pausado num menu.
6. **Audição da companheira no Skyrim** pelo próprio jogo não foi feita, por falta de um jeito seguro nesta versão.
7. **Clippy do bridge:** cerca de 195 avisos antigos; o CI não roda essa checagem.

## Onde está o detalhe

- Skyrim: [relatório da rodada](../games/skyrim/plugin/comprovacao/v05/RELATORIO.md) e
  [verificação completa](../games/skyrim/plugin/comprovacao/VERIFICACAO.md)
- Studio e Blender: verificacao-v0.5/ (capturas)
