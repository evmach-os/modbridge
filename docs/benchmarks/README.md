# Benchmarks de latência

Meta da v0.1: **ida e volta host → bridge → jogo com p95 abaixo de 5 ms**, sem contar a espera
pelo tick do jogo. O benchmark é feito na fase 1 e repetido na fase 7; cada rodada fica registrada
nesta pasta.

## O que é medido

A ferramenta é `host/tools/ModBridge.Bench`. Ela chama `Session.Ping` muitas vezes e calcula
p50, p95 e p99.

| Medida | Caminho | O que inclui |
| --- | --- | --- |
| **Ping sem sessão** | host → bridge → host | SDK/gRPC no host, transporte (named pipe ou TCP), servidor gRPC do bridge |
| **Ping com sessão** | host → bridge → shim → bridge → host | Tudo acima + `LinkPing`/`LinkPong` no Game Link até a **thread de rede** do jogo |
| `link_rtt_us` (vem na resposta do ping com sessão) | bridge → shim → bridge | Só o trecho do Game Link, medido pelo próprio bridge |

```
 host ──gRPC──► bridge ──LinkPing──► shim (thread de rede) ──LinkPong──► bridge ──gRPC──► host
 └──────────────── ping sem sessão ─────────┘
 └──────────────────────────────────────── ping com sessão ─────────────────────────────────┘
                   └──────────────── link_rtt_us ──────────────────┘
```

O que **não** entra: a espera pelo próximo tick do jogo (até 50 ms no Minecraft) e o tempo de
aplicar o comando. O `LinkPong` é respondido na thread de rede justamente para isolar a latência
do transporte; o custo do tick é uma propriedade do jogo, não do ModBridge.

Com o adaptador `mock` (`mock-1`), o "jogo" roda dentro do bridge: o ping com sessão mede o
caminho do core sem rede até um jogo real. O número que vale para a meta é o ping com a sessão
`minecraft-1`.

## Como rodar

Use builds de **release** em tudo; números de debug não valem.

1. Bridge em release:

   ```powershell
   cd bridge
   cargo build --release -p modbridge-bridge-app
   .\target\release\modbridge-bridge.exe --no-prompt
   ```

   Para medir só host ↔ bridge, sem jogo, acrescente `--mock`.

2. (Para o ping com sessão) Minecraft conectado: `cd modbridge-conectores/conectores/minecraftjavaedition/fabric; .\gradlew.bat runClient`,
   entre no mundo de teste ([TESTING.md §4](../TESTING.md#4-mundo-de-teste-fixo-minecraft)) e
   confira com `modbridge status` que a sessão `minecraft-1` está com os dois lados. Desligue a
   pausa ao perder o foco (F3 + P) para o jogo seguir rodando enquanto o terminal tem o foco.

3. Benchmark:

   ```powershell
   dotnet run --project host/tools/ModBridge.Bench -c Release -- --help
   dotnet run --project host/tools/ModBridge.Bench -c Release
   ```

   O `--help` lista as opções (número de amostras, aquecimento, sessão, transporte). Rode as duas
   medidas (sem e com sessão) e, se possível, nos dois transportes (named pipe e TCP).

Condições da máquina: plano de energia de alto desempenho, carregador ligado em notebook,
nenhum build ou download pesado rodando, log do bridge em `info` (não `debug`/`trace`).

## Onde registrar

Um arquivo por rodada: **`docs/benchmarks/<data>-<rótulo>.md`**, por exemplo
`2026-12-19-fase1-minecraft.md` ou `2027-01-10-fase7-pipe.md`. Arquivos `*.tmp` nesta pasta
(amostras brutas, saídas intermediárias) são ignorados pelo Git.

Modelo:

```markdown
# Benchmark 2026-12-19 · fase1-minecraft

- Commit: <hash curto>
- Máquina: <CPU>, <RAM>, Windows <versão/build>
- Builds: bridge release, host Release, Minecraft 26.4.1 (runClient)
- Transporte: named pipe | TCP
- Amostras: <N> (aquecimento: <M>)

| Medida | p50 | p95 | p99 | máx |
| --- | --- | --- | --- | --- |
| Ping sem sessão (host ↔ bridge) | | | | |
| Ping com sessão `minecraft-1` (host ↔ bridge ↔ jogo) | | | | |
| `link_rtt_us` (bridge ↔ jogo) | | | | |

Meta p95 < 5 ms (ping com sessão): ok | falhou

Observações: <o que estava diferente, anomalias, picos>
```

Depois de registrar, atualize a coluna "Verificação" da fase no [ROADMAP.md](../ROADMAP.md).

## Se o p95 passar de 5 ms

Confira, nesta ordem:

1. Build de debug em algum lado (bridge, host ou bench).
2. Log do bridge ou do mod em `debug`/`trace`.
3. Transporte: compare named pipe e TCP; no TCP, o Nagle precisa estar desligado (`TCP_NODELAY`)
   nos dois lados do Game Link e do Control API.
4. Antivírus inspecionando conexões de loopback.
5. Economia de energia da CPU (núcleos estacionados) e jogo sem foco com a pausa automática ligada.
6. Coletor de lixo do jogo: picos isolados no p99 com p50 baixo costumam ser GC da JVM.
