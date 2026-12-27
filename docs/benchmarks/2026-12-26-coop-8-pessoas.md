# Sala de co-op com 8 pessoas

2026-12-26, i7-13700KF, 64 GB, Windows 11 Pro (26300), build de release. O computador estava em uso por outras tarefas.

**Resultado: 8 fica estável.** Ninguém caiu em 60 s. O host precisa de uns **6 Mbit/s de envio** livres.

## O que foi medido

O host é um processo e cada convidado é outro, ligados em `127.0.0.1` pela sala de verdade (QUIC criptografado). Cada pessoa manda
corpo, cabeça, mãos e dedos a cada 30 ms. O host manda também 40 inimigos, metade a cada 90 ms, e as mensagens de regra. Todos
mandam mãos, o pior caso.

| Pessoas | Rede | Host envia | Host recebe | CPU do host (de um núcleo) | Quedas |
| ---: | --- | ---: | ---: | ---: | ---: |
| 2 | direta | 59 KB/s (0,5 Mbit/s) | 7 KB/s | 2,1 % | 0 |
| 4 | direta | 217 KB/s (1,7 Mbit/s) | 23 KB/s | 4,4 % | 0 |
| 8 | direta | 682 KB/s (5,5 Mbit/s) | 67 KB/s | 12,7 % | 0 |
| 8 | internet simulada | 689 KB/s (5,5 Mbit/s) | 63 KB/s | 7,4 % | 0 |

O envio já soma os cabeçalhos de IP e UDP. A internet simulada põe em cada sentido 40 ms, com variação de 10 ms, e 1 % de perda.

| Pessoas e rede | Caminho | p50 (ms) | p95 (ms) | p99 (ms) | Perda |
| --- | --- | ---: | ---: | ---: | ---: |
| 2, direta | convidado → host | 0,27 | 1,71 | 5,50 | 0 % |
| 2, direta | host → convidado | 0,30 | 2,13 | 8,25 | 0 % |
| 4, direta | convidado → host → convidado | 0,28 | 1,47 | 2,58 | 0 % |
| 8, direta | convidado → host | 0,16 | 1,50 | 11,18 | 0 % |
| 8, direta | host → convidado | 0,24 | 2,28 | 13,75 | 0 % |
| 8, direta | convidado → host → convidado | 0,27 | 2,23 | 14,56 | 0 % |
| 8, internet | convidado → host | 45,41 | 55,21 | 63,41 | 1,00 % |
| 8, internet | host → convidado | 43,71 | 49,46 | 50,23 | 1,04 % |
| 8, internet | convidado → host → convidado | 88,86 | 100,59 | 108,15 | 1,96 % |

Na internet simulada a perda é a que foi posta: 1 % por sentido. Nunca faltaram mais de 2 quadros seguidos.

## O que a medição corrigiu

Com 1 % de perda, o controle de envio padrão do QUIC freava as poses do host: numa rodada de 25 s, o p95 de host → convidado era
de 147 ms. Com o mínimo de 24 KiB a caminho e uma fila menor (`mb-peer/src/pace.rs`), caiu para 50 ms.

## O que não entra

- A voz das companheiras, que soma ao envio do host.
- O jogo: desenhar os bonecos e simular os inimigos.
- Uma rede de verdade, com Wi-Fi e VPN, por 30 minutos.

## Como repetir

Sem jogo e sem Studio; tudo fica em `127.0.0.1`, em portas livres.

```powershell
cd bridge
cargo build --release -p mb-peer --example sala_cheia
.\target\release\examples\sala_cheia.exe 8 60            # pessoas, segundos
.\target\release\examples\sala_cheia.exe 8 60 40 10 1    # mais: atraso (ms), variação (ms) e perda (%) por sentido
```
