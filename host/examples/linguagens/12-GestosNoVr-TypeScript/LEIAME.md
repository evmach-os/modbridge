# 12 — Gestos no VR (TypeScript)

O jogador chama com a mão e o companheiro vem; mostra a palma e ele para. O controle vibra a cada gesto reconhecido.

Capacidades: `vr.gesture` (sem ela o evento não chega). Opcionais: `vr.haptics`, `companion.spawn` e `companion.control`.

A mesma ideia em C#: `host/examples/geral/09-GestosNoVr`.

Sem headset: rode com o bridge em `--mock` e mande no chat do jogo simulado `/mb vr beckon`, `/mb vr stop left` ou
`/mb vr point`.
