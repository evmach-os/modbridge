# mb-adapter-cyberpunk — Cyberpunk 2077

Estado: **stub** (fase 0). O adaptador existe, é registrado no bridge com o id `cyberpunk` e
declara **zero capacidades**: qualquer comando para uma sessão `cyberpunk` responde
`UNIMPLEMENTED`.

## Abordagem técnica

Regra do projeto: **só código próprio**. Nada de RED4ext, red4ext-rs, redscript, Cyber
Engine Tweaks (CET), ArchiveXL/TweakXL ou qualquer outro extender/biblioteca de modding de
terceiros.

- **DLL própria em Rust**, carregada por uma **proxy DLL própria** (`version.dll`,
  `dxgi.dll` ou `winmm.dll` ao lado do executável, repassando as exportações para a DLL do
  sistema). Carregador compartilhado com BG3 e Witcher 3 no crate
  [`mb-loader`](../../crates/mb-loader/README.md).
- **RTTI da REDengine 4**: a DLL localiza o registro de tipos do RTTI por assinatura de
  bytes (pattern scan) e, a partir dele, resolve classes, propriedades e funções por nome
  (`PlayerPuppet`, `NPCPuppet`, sistemas de IA/animação...). Leitura de estado e chamadas
  de função passam todas pelo RTTI; não há script nativo utilizável sem redscript.
- **Hooks próprios** (trampolins escritos no `mb-loader`) no laço de atualização do jogo
  para aplicar comandos no tick e coletar snapshots.
- **Shim + adaptador num só binário**: a DLL dentro do jogo é ao mesmo tempo o shim e o
  adaptador; este crate será compilado dentro dela e fala o mesmo protocolo Game Link.

## TODOs

- `TODO(fase-8, comum)`: `mb-loader` — proxy DLL, pattern scan e hooks compartilhados.
- `TODO(fase-11, cyberpunk)`: localizar o registro de tipos do RTTI.
- `TODO(fase-11, cyberpunk)`: ler player e NPCs.
- `TODO(fase-11, cyberpunk)`: spawn de NPC e animações.
- `TODO(fase-11, cyberpunk)`: preencher a tabela de capacidades do adaptador
  (`CAPABILITIES`) e um teste de fumaça que conecta, faz `Hello` e lista o player.

## Riscos

- Maior esforço de engenharia reversa dos três jogos (sem RED4ext).
- Atualizações do jogo quebram endereços: assinaturas de bytes em vez de offsets fixos,
  teste a cada atualização.
