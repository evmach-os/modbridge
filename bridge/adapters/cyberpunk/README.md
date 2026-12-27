# mb-adapter-cyberpunk — Cyberpunk 2077

O lado do bridge. As capacidades são as que a DLL dentro do jogo anuncia ao conectar.

**Regra:** só código próprio. Nada de RED4ext, redscript, Cyber Engine Tweaks, ArchiveXL, TweakXL ou outro extender.

## As partes dentro do jogo

| Crate | O que faz |
| --- | --- |
| [`dll/`](dll) | `modbridge_cyberpunk.dll`: confere a versão, liga as outras partes e entrega o VR à API `vr.*` |
| [`cyberpunk-rtti`](../cyberpunk-rtti) | Lê jogador e NPCs pelo sistema de tipos do jogo e publica no bridge. Não escreve no jogo |
| [`cyberpunk-camera`](../cyberpunk-camera) | A câmera segue a cabeça |
| [`cyberpunk-stereo`](../cyberpunk-stereo) | O jogo desenha os dois olhos; profundidade; efeitos de tela desligados no VR |
| [`cyberpunk-hud`](../cyberpunk-hud) | O HUD no mesmo lugar para os dois olhos; entregue à parte, em resolução cheia, para ir por cima da imagem de cada um |
| [`cyberpunk-call`](../cyberpunk-call) | Chama funções do jogo na thread dele |
| [`cyberpunk-act`](../cyberpunk-act) | As ações dos scripts: criar e comandar personagens, agir com o jogador |
| [`cyberpunk-coop`](../cyberpunk-coop) | Jogar com amigos: o corpo de cada um, combate e saque. Vem desligado |
| [`cyberpunk-hands`](../cyberpunk-hands) | Os controles do headset no jogo |
| [`cyberpunk-reach`](../cyberpunk-reach) | A mão pega e usa as coisas, dirige, atende o telefone e responde diálogos |
| [`cyberpunk-touch`](../cyberpunk-touch) | O dedo aperta os botões das telas do mundo |

Quem carrega a DLL é a proxy [`mb-proxy`](../../crates/mb-proxy/README.md). Numa versão do jogo que não esteja na tabela,
nada liga.

- O que cada capacidade faz: [games/cyberpunk/README.md](../../../games/cyberpunk/README.md#capacidades).
- Teste de fumaça com o jogo aberto: `bridge-app/tests/cyberpunk_ao_vivo.rs`.

Notas de engenharia reversa: [`rtti-notes.md`](../../../games/cyberpunk/docs/rtti-notes.md).
