# mb-re-types

O sistema de tipos da RE Engine, versão 71 do banco (a do Resident Evil 4 remake): achar tipos, funções e campos pelo nome, chamar as
funções, ler e mover a câmera e entrar nas etapas do quadro sem mudar o código do jogo. Não conhece nenhum jogo.

Consultar um jogo sem abri-lo:

```
cargo run --release -p mb-re-types --example banco -- jogo.exe via.Camera      # campos e funções
cargo run --release -p mb-re-types --example banco -- jogo.exe ":via.Camera"   # quem tem um
cargo run --release -p mb-re-types --example banco -- jogo.exe "?camera"       # tipos com isso no nome
```

As funções do próprio motor (`via.*`) só têm endereço com o jogo aberto: no arquivo elas vêm vazias.
