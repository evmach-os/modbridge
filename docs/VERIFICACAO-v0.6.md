# Verificação da v0.6.0

A companheira fala, com emoção e sempre com a mesma voz, e no Minecraft a voz sai de onde ela está, inclusive para quem
joga com você. Feita em 22/12/2026, no Windows 11 com uma RTX 3080 Ti.

**Ainda não verificado:** ninguém ouviu a voz de ouvido dentro de um jogo. No Minecraft, o som que cada jogador receberia
foi gravado e medido. No Skyrim, nada foi testado no jogo real. Também falta testar com um microfone de verdade.

## Resumo

| Área | Situação |
|---|---|
| Voz local (VoxCPM2) pelo motor-llm, versões leve e média | Verificado na placa |
| Voz no Minecraft: posição, distância e segundo jogador | Verificado com um servidor e dois jogos reais, medindo o som gravado |
| Voz posicionada no Skyrim e nos outros jogos | Verificado só por cálculo; **não verificado no jogo** |
| Eco da caixa de som no microfone | Verificado com gravações |
| Pacote `ModBridge.exe` 0.6.0 | Verificado: abre, inicia o bridge e não deixa processo aberto ao encerrar |
| Mod antigo com servidor novo, e o contrário | **Não verificado** |
| Voz online com chave de verdade | **Não verificado** |
| Placas RTX 50 | **Não verificado** |

## Suítes automáticas

Rodadas em 22/12/2026 sobre o código da versão:

| Suíte | Passaram | Falharam | Pulados |
|---|---|---|---|
| Bridge (Rust) | 359 | 0 | 10 |
| Host e Studio (.NET) | 1.556 | 4 | 10 |

As 4 falhas são os testes que capturam a tela (`MediaToolsTests`): o computador estava com o acesso remoto desconectado, e
sem uma tela ativa o Windows não entrega imagem. Eles passaram na manhã do mesmo dia, antes da junção da voz direcional;
**falta repetir** com a tela ligada.

## Dois jogadores no Minecraft

Um servidor dedicado e dois jogos 26.4.1 (Alice, dona da companheira, e Bob), todos com o mod 0.6.0. A biblioteca de som de
cada jogo gravou num arquivo o que iria para a caixa. Os números são o volume médio de cada lado.

| Situação | Alice: esquerda / direita | Bob: esquerda / direita |
|---|---|---|
| Companheira entre os dois, a 6 m de cada um | 0,175 / 0,000 | 0,000 / 0,174 |
| Bob a 40 m | 0,173 / 0,000 | silêncio |
| Bob a 20 m, do outro lado | 0,174 / 0,000 | 0,039 / 0,000 |

Os jogos abriram e fecharam sem erro com o mod. O roteiro é o `vozmp` do `ModBridge.E2E` ([TESTING.md](TESTING.md)).

## Voz pelo motor-llm

| Modelo | Primeira fala, abrindo o modelo | Começa a falar, já aberto |
|---|---|---|
| `voxcpm2` (médio) | 10,5 s | 0,15 s |
| `voxcpm2-leve` (baixo) | 11,5 s | 0,13 s |

Medido com a máquina ocupada por outros testes.

## Corrigido durante a verificação

- **Eco:** se o microfone terminasse o trecho um instante antes do som do jogo, a fala do jogo saída da caixa passava como
  se fosse do jogador. Agora a fala do jogo do mesmo momento é sempre conferida antes.
- **Parceira:** "seguir" cancelava um pedido em andamento, como abrir um baú.

## O que cada um precisa ter

- **Quem tem a companheira:** `ModBridge.exe` 0.6.0 e, para a voz e o raciocínio locais, o motor-llm.
- **O amigo:** só o mod do Minecraft 0.6.0 (Minecraft 26.4.1 com Fabric Loader). Sem ele, joga normalmente, mas não ouve.
- **O servidor:** o mod 0.6.0. Num mundo aberto em LAN, vale o do jogo de quem abriu.
