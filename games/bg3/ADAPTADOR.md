# mb-adapter-bg3 — Baldur's Gate 3

Estado: **stub** (fase 0). O adaptador existe, é registrado no bridge com o id `bg3` e declara
**zero capacidades**: qualquer comando para uma sessão `bg3` responde `UNIMPLEMENTED`.

## Abordagem técnica

Regra do projeto: **só código próprio**. Nada de Script Extender (BG3SE) ou qualquer outro
extender/biblioteca de modding de terceiros. Ferramentas oficiais da Larian podem ser usadas.

- **DLL própria em Rust**, carregada pelo jogo por uma **proxy DLL própria** (por exemplo
  `version.dll`, `dxgi.dll` ou `winmm.dll` ao lado do executável, repassando as exportações
  para a DLL do sistema). O carregador é compartilhado com Witcher 3 e Cyberpunk no crate
  [`mb-loader`](../../bridge/crates/mb-loader/README.md).
- **Osiris**: a DLL localiza o motor de scripts de história (Osiris) por assinatura de
  bytes (pattern scan, sem offsets fixos), registra-se para receber eventos (personagem
  entrou em combate, morreu, status aplicado, diálogo...) e chama funções do Osiris para
  agir (mover personagem, aplicar status, iniciar diálogo).
- **Estruturas de entidade**: leitura direta das entidades (posição, vida, status, facção)
  a partir dos ponteiros encontrados por assinatura — o trabalho que hoje o Script Extender
  faz, reconstruído do zero.
- **Conteúdo nativo**: templates de personagem para o companheiro e scripts de história
  são criados com o **Larian Toolkit** (oficial) e empacotados como mod comum (`.pak`).
- **Shim + adaptador num só binário**: diferente do Minecraft (mod Java + bridge
  separado), nos três jogos da Larian/CD Projekt a DLL dentro do jogo é ao mesmo tempo o
  shim e o adaptador. Este crate será compilado dentro dela; ela fala Game Link com o
  bridge (ou embute o bridge) com o mesmo protocolo.

## TODOs

- `TODO(fase-8, comum)`: `mb-loader` — proxy DLL, pattern scan e hooks compartilhados.
- `TODO(fase-9, bg3)`: mapear personagens, status e eventos do Osiris para `Npc` e `Events`.
- `TODO(fase-9, bg3)`: NPC novo a partir de templates do Larian Toolkit para `Companion`.
- `TODO(fase-9, bg3)`: preencher a tabela de capacidades do adaptador (`CAPABILITIES`) e um
  teste de fumaça que conecta, faz `Hello` e lista o player.

## Riscos

- Reconstruir sozinho o acesso a entidades que o Script Extender oferece pronto.
- Atualizações do jogo mudam layouts: por isso assinaturas de bytes, nunca offsets fixos,
  e começar só por leitura de estado.
