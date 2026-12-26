# Scripts em Lua e TypeScript: protótipo (L0)

25/12/2026, contra o jogo simulado (`--mock`), por named pipe, em Release. `ModBridge.Bench --scripts`, 2.000 chamadas por série.

| Série (ms) | p50 | p95 | p99 |
| --- | --- | --- | --- |
| C#: ler os jogadores | 0,131 | 0,217 | 0,270 |
| Lua: a mesma chamada | 0,202 | 0,277 | 0,357 |
| TypeScript: a mesma chamada | 0,188 | 0,300 | 0,339 |
| Lua: só pausar e continuar | 0,017 | 0,027 | 0,041 |
| TypeScript: só pausar e continuar | 0,028 | 0,041 | 0,053 |
| Lua: carregar um projeto de um arquivo | 0,097 | 0,213 | 0,247 |
| TypeScript: carregar um projeto de um arquivo | 0,349 | 0,570 | 0,657 |

- Memória do motor com um script: 56 KB (Lua) e 130 KB (TypeScript). O processo não cresceu em 100 cargas seguidas.
- `mb_script.dll`: 5,9 MB; 2,5 MB compactada.
- Não medido: projeto com muitos arquivos, jogo de verdade.

**Decisão:** seguir com o plano.

## Versão final (26/12/2026)

Mesma máquina e mesmo jogo simulado, agora num projeto completo, pela API gerada (`ctx.session.player.getPlayers()`, 2.000 chamadas):

| | ms por chamada |
| --- | --- |
| C# (p50) | 0,115 |
| Lua (média) | 0,277 |
| TypeScript (média) | 0,255 |

Carregar um arquivo no motor: 0,22 ms (Lua) e 0,58 ms (TypeScript), p50; subiu em relação ao protótipo. Memória com um script: 66 KB e
143 KB. O processo não cresceu em 100 cargas.
