# Idade do estado: jogo simulado

2026-12-26 04:20, mock mock-1.0, até 7 entidades, 15 s por caminho, 24 CPUs lógicas.

| Medida (ms) | p50 | p95 | p99 | máx. | amostras |
| --- | ---: | ---: | ---: | ---: | ---: |
| pedir ao jogo (`Player.GetLocalAsync`) | 0.055 | 0.117 | 0.149 | 9.683 | 234489 |
| ler da memória (`Live.Read`) | 0.004 | 0.008 | 0.011 | 4.380 | 2947546 |
| idade do estado lido da memória | 25.303 | 49.296 | 60.012 | 65.033 | 2947546 |
| do começo da captura até o script ver | 0.068 | 0.099 | 0.262 | 0.491 | 299 |
| tempo tomado da thread do jogo por estado | 0.009 | 0.013 | 0.016 | 0.021 | 299 |
| intervalo entre estados que mudaram | 47.148 | 63.069 | 63.603 | 64.984 | 299 |
