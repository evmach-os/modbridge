# mb-loader — carregador próprio (BG3, Witcher 3, Cyberpunk)

Estado: **esqueleto** (fase 0). `TODO(fase-8, comum)`.

Nos três jogos sem mod loader oficial para código nativo, o ModBridge entra no processo com
**código 100 % próprio**. Não usamos Script Extender, RED4ext, red4ext-rs, redscript, Cyber
Engine Tweaks nem qualquer outro extender ou biblioteca de modding de terceiros. Este crate
reúne o que os três jogos têm em comum.

## Como funciona

```
jogo.exe ──carrega──▶ version.dll (nossa proxy) ──repassa──▶ C:\Windows\System32\version.dll
                              │
                              └─ thread própria ──▶ modbridge_<jogo>.dll (shim + adaptador)
                                                        ├─ pattern scan (assinaturas)
                                                        ├─ hooks próprios (tick, eventos)
                                                        └─ Game Link ──▶ bridge
```

1. **Proxy DLL própria** (`proxy`): uma DLL com o nome de uma DLL do sistema que o jogo
   carrega da própria pasta — `version.dll`, `dxgi.dll` ou `winmm.dll`. Ela carrega a DLL
   verdadeira de `System32`, repassa todas as exportações (exportações encaminhadas no
   `.def`, geradas por `ProxyTarget::forwarding_def`) e, fora do loader lock, inicia uma
   thread que carrega a DLL do ModBridge.
2. **Assinaturas em vez de offsets fixos** (`pattern_scan`): funções e estruturas do jogo
   são localizadas por sequências de bytes com curingas (`"48 8B 05 ?? ?? ?? ?? 48 85 C0"`)
   na seção de código, com resolução de endereços relativos a RIP. Atualizações pequenas
   do jogo mudam endereços, mas raramente mudam essas sequências. **Já implementado e
   testado.**
3. **Hooks próprios** (`hooks`): desvio inline x86-64 escrito por nós (bytes originais
   salvos, `jmp` para o nosso código, trampolim com as instruções copiadas) para entrar no
   laço de atualização do jogo (aplicar comandos no tick, coletar snapshots) e em funções
   de evento. A resolução do endereço por assinatura já funciona; a instalação é
   `TODO(fase-8, comum)`.

## Uso por jogo

| Jogo | O que a DLL faz depois de carregada |
| --- | --- |
| Baldur's Gate 3 | conecta ao Osiris e às estruturas de entidade (`TODO(fase-9, bg3)`) |
| The Witcher 3 | expõe funções nativas ao nosso WitcherScript (`TODO(fase-10, witcher3)`) |
| Cyberpunk 2077 | localiza o registro de tipos do RTTI da REDengine 4 (`TODO(fase-11, cyberpunk)`) |

Os adaptadores Rust desses jogos (`bridge/adapters/bg3`, `witcher3`, `cyberpunk`) serão
compilados **dentro** dessa DLL: lá ela é ao mesmo tempo o shim e o adaptador.

## TODOs

- `TODO(fase-8, comum)`: crate `cdylib` da proxy (exportações repassadas + thread de
  inicialização + verificação da DLL do ModBridge).
- `TODO(fase-8, comum)`: hook inline x86-64 (decodificador de tamanho de instrução,
  trampolim, `VirtualProtect`, `FlushInstructionCache`, threads suspensas durante a escrita).
- `TODO(fase-8, comum)`: leitura da seção `.text` do módulo carregado (cabeçalhos PE) para
  alimentar o pattern scan em memória.
