# 13 — Gestos próprios no VR (TypeScript)

Mão nas costas e botão lateral: o companheiro vem. Segurar o lateral no peito por meio segundo: ele para. São gestos deste
projeto; quando ele para, voltam os padrões do jogo.

Para mudar um gesto do jogo, use `{ gesture: "...", action: "none" }` (o nome vem em `estado.gestures`). `"none"` desliga; um nome de ação troca.

Capacidade: `vr.rules`. Opcionais: `companion.spawn` e `companion.control`.

A mesma ideia em C#: `host/examples/geral/10-RegrasNoVr`.

Sem headset: rode com o bridge em `--mock` e mande no chat do jogo simulado `/mb vr at back` ou `/mb vr at chest left hold`.
