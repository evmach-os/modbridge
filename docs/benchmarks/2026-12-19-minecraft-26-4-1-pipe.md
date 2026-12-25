# Benchmark de latência — minecraft-26.4.1-pipe

Data: 2026-12-19 04:57:27 -03:00

## Ambiente

| Item | Valor |
| --- | --- |
| SO | Microsoft Windows 10.0.26200 (X64) |
| .NET | .NET 10.0.13 (X64) |
| CPUs lógicas | 28 |
| Transporte | pipe (`pipe://modbridge-control`) |
| Sessão | `minecraft-2` — minecraft 26.4.1 |
| Amostras | 5000 por série (aquecimento: 300) |
| Payload | 0 bytes |

## Resultados (ms)

| Série | p50 | p95 | p99 | max | média | min |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| host → bridge | 0.424 | 0.700 | 0.855 | 3.766 | 0.466 | 0.295 |
| host → bridge → jogo | 0.459 | 0.777 | 1.142 | 13.367 | 0.517 | 0.356 |
| bridge ↔ jogo (LinkPing, medido no bridge) | 0.122 | 0.239 | 0.361 | 7.990 | 0.144 | 0.093 |

Meta (plano, v0.1): ida e volta host → bridge → jogo com p95 < 5 ms, sem contar a espera pelo tick. Resultado: **OK** (0.777 ms).

O Ping com sessão é respondido pelo shim na thread de rede do jogo (LinkPing/LinkPong), então mede o caminho
host → bridge → jogo → bridge → host sem esperar o tick. A linha "bridge ↔ jogo" é o RTT do link medido pelo bridge.
