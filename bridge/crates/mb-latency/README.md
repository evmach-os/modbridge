# mb-latency

A baixa latência do ModBridge, em Direct3D 11 e 12, com ou sem VR. Não conhece nenhum jogo. Segura o começo de cada quadro até pouco antes de
a placa precisar dele: o jogo lê os comandos mais tarde, e eles aparecem mais cedo.

| Placa | Quem espera |
| --- | --- |
| NVIDIA | o driver (NVIDIA Reflex), pela `nvapi64.dll` do Windows (`driver`) |
| outras, ou driver sem Reflex | a conta daqui (`queue`), com o tempo de verdade de cada quadro na placa (`own`) |

Com muito trabalho além do jogo na placa, como um segundo olho, a do driver segura demais: `service::prefer_own(true)` põe a daqui
no lugar. O `mb-vr-d3d12` já faz isso no modo desempenho. Nela, o Boost vale como ligado.

## Num jogo novo

1. `service::gpu(...)` com o device do jogo; no Direct3D 12, também a fila que apresenta. `None` ao perdê-lo.
2. `service::before_present()` e `service::after_present()` em volta do `Present` do jogo, na thread dele.
3. `service::begin()` no começo de cada quadro, **antes** de o jogo ler os comandos, com `Place::Game`. Sem um lugar conhecido,
   `Place::AfterPresent` espera na volta do `Present`.
4. `service::choose(...)` com o modo. `None` devolve o driver.

Em VR, `mb-vr-d3d12` já faz o 1 e o 2. Se o jogo tem Reflex pelo Streamline, `mb_framegen::reflex::replace` põe este no lugar e
devolve o do jogo ao sair: o driver é um só, e os dois nunca valem juntos.

`service::mark` só serve aos relatórios de latência, e só em jogo que não marca os quadros dele.

## Testes

A conta roda em qualquer computador. Na placa: `cargo test --release -p mb-latency -- --ignored --test-threads=1`, um jogo de mentira
sem janela nas duas APIs.
