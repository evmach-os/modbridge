# Verificação da v0.5.0

A companheira ouve o microfone e o som do jogo, e a parceira com IA obedece melhor. Feita em 22/12/2026, no Windows 11.

**Ainda não verificado:** nada desta versão foi testado com um microfone de verdade nem dentro de um jogo. A captação foi
testada com gravações (WAV) no lugar das duas fontes.

## Resumo

| Área | Situação |
|---|---|
| Detectar fala e descartar ruído | Verificado com gravações |
| Fala para texto em português | Verificado com gravações |
| Microfone de verdade e som de um jogo | **Não verificado** |
| Parceira com IA: ordens conhecidas e fala só depois do resultado | Verificado contra o jogo simulado, com dois modelos locais; **não verificado no jogo** |
| Pacote `ModBridge.exe` 0.5.0 | Verificado: abre, inicia o bridge e não deixa processo aberto ao encerrar |

## Suítes automáticas

Rodadas em 22/12/2026 sobre o código da versão:

| Suíte | Passaram | Falharam | Pulados |
|---|---|---|---|
| Bridge (Rust) | 357 | 0 | 10 |
| Host, Studio e ESP (.NET) | 1.503 | 0 | 8 |

O mod do Minecraft não tem testes próprios; ele compila no build do pacote.

## Áudio

| O quê | Resultado |
|---|---|
| Falas humanas detectadas | 61 de 61 |
| Palavras curtas detectadas ("vem", "para") | 20 de 20 |
| Falsos disparos com teclado, ventilador, música, tiros ou respiração | 0 em 2 minutos de cada |
| Palavras erradas na transcrição | 6,6% |
| Do fim da fala até a companheira receber o texto | cerca de 2 s |

As duas fontes vêm desligadas. Método, privacidade e o roteiro de teste com a sua voz: [AUDIO.md](AUDIO.md).

## Parceira com IA

79 pedidos contra o jogo simulado, com modelos locais, antes e depois da mudança:

| | Gemma E2B | Gemma E4B |
|---|---|---|
| Fez o que foi pedido | 48% → 96% | 63% → 95% |
| Disse ter feito algo que não fez | 18% → 0% | 8% → 0% |
| Tempo até responder (mediana) | 2,55 → 1,08 s | 3,46 → 1,48 s |

Os ajustes foram feitos olhando esses mesmos pedidos, então o número é otimista. Em 29 pedidos novos, o E2B acertou cerca de
20 na primeira tentativa.

## Defeitos conhecidos

- O E2B pode agir a partir de um comentário ("essa porta parece velha"); o E4B às vezes não age.
- Música cantada pode ser tomada por fala.
- Com caixa de som, a voz do jogo entra no microfone. Use fones.
- A companheira às vezes anda cerca de 3 m depois de um "para".
- A frente da saia da Lucy sobe quando ela se senta.
- Os exemplos 03 e 05 do Skyrim funcionam só em parte; a correção do revide ainda não foi conferida no jogo.
