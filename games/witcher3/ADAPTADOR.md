# mb-adapter-witcher3 — The Witcher 3

Estado: **stub** (fase 0). O adaptador existe, é registrado no bridge com o id `witcher3` e
declara **zero capacidades**: qualquer comando para uma sessão `witcher3` responde
`UNIMPLEMENTED`.

## Abordagem técnica

Regra do projeto: **só código próprio**. Nada de extenders, script mergers ou bibliotecas
de modding de terceiros. Ferramentas oficiais da CD Projekt RED podem ser usadas.

- **WitcherScript próprio (`.ws`)**: a parte que roda dentro do motor (ler NPCs, mandar
  ordens de IA, tocar animações, ouvir eventos do jogo) é escrita em WitcherScript, na
  pasta de mods do jogo, e compilada pelo próprio jogo.
- **DLL própria em Rust** para rede e hooks, carregada por uma **proxy DLL própria**
  (`version.dll`/`dxgi.dll`/`winmm.dll` ao lado do executável). Ela registra **funções
  nativas** que o WitcherScript chama (por exemplo, "pegar o próximo comando da fila",
  "publicar snapshot"), localizadas por assinatura de bytes, não por offsets fixos. O
  carregador é compartilhado com BG3 e Cyberpunk no crate
  [`mb-loader`](../../bridge/crates/mb-loader/README.md).
- **Conteúdo nativo**: entidades/templates para o companheiro criados com o **REDkit**
  (oficial).
- **Shim + adaptador num só binário**: a DLL dentro do jogo é ao mesmo tempo o shim e o
  adaptador; este crate será compilado dentro dela e fala o mesmo protocolo Game Link.

## TODOs

- `TODO(fase-8, comum)`: `mb-loader` — proxy DLL, pattern scan e hooks compartilhados.
- `TODO(fase-10, witcher3)`: funções nativas expostas ao WitcherScript pela DLL.
- `TODO(fase-10, witcher3)`: mapear NPCs, IA e animações.
- `TODO(fase-10, witcher3)`: preencher a tabela de capacidades do adaptador (`CAPABILITIES`)
  e um teste de fumaça que conecta, faz `Hello` e lista o player.

## Riscos

- A API de funções nativas do WitcherScript é pouco documentada.
- Atualizações do jogo mudam assinaturas: testar a cada atualização.
