# mb-loader — carregador próprio (BG3, Witcher 3, Cyberpunk)

Nos jogos sem mod loader oficial para código nativo, o ModBridge entra no processo com **código 100 % próprio**. Não
usamos Script Extender, RED4ext, red4ext-rs, redscript, Cyber Engine Tweaks nem qualquer outro extender ou biblioteca de
modding de terceiros. Este crate reúne o que os jogos têm em comum e não conhece nenhum deles.

```
jogo.exe ──carrega──▶ hid.dll (nossa proxy, mb-proxy) ──repassa──▶ System32\hid.dll
                              │
                              └─ thread própria ──▶ modbridge_<jogo>.dll
                                                        ├─ busca por assinaturas
                                                        ├─ ganchos próprios
                                                        └─ Game Link ──▶ bridge
```

| Módulo | O que faz | Estado |
| --- | --- | --- |
| `pattern_scan` | Acha funções por sequência de bytes com curingas | pronto |
| `hooks` | Gancho inline x86-64 e gancho de tabela virtual (D3D12/DXGI) | pronto, testado fora do jogo |
| `reloc` | Copia o começo de uma função para outro endereço (decodificador `iced-x86`, MIT) | pronto |
| `pe` | Exports, imports e versão de um executável ou DLL | pronto |
| `proxy` | Dados da proxy ([mb-proxy](../mb-proxy/README.md)) e aviso de proxies de outros mods | pronto |
| `saves` | Com o mod, os saves ficam numa pasta nossa e a original só é lida: primeira cópia e desvio dos arquivos (`ntdll`) | pronto, provado no Dark Souls III |
| `home` | Lê, ao lado das DLLs, onde fica a pasta de dados que a pessoa escolheu | pronto |
| `filelog` | `modbridge.log` ao lado do jogo | pronto |

## Ganchos

```rust
static ORIGINAL: AtomicUsize = AtomicUsize::new(0);

let mut hook = unsafe { InlineHook::new(alvo, desvio as *const () as usize)? }; // analisa, não altera nada
ORIGINAL.store(hook.trampoline(), SeqCst);                                       // antes de instalar
unsafe { hook.install()? };                                                      // `drop` ou `uninstall` remove
```

- **Recusa em vez de arriscar.** Função curta demais, salto para o meio do trecho trocado, instrução inválida ou dado
  fora do alcance: erro na análise, sem escrever nada.
- **`HookError::Busy` é passageiro:** alguma thread voltaria para o meio do trecho. Tentar de novo em alguns ms.
- **Outro mod na mesma função:** instalar por cima funciona; remover fora de ordem é recusado (`HookError::Changed`).
- **A DLL dos desvios nunca pode ser descarregada.** A página do trampolim (4 KB por gancho) também fica para sempre.
- **Limites conhecidos:** exceções que atravessem uma chamada copiada do começo da função não são tratadas; saltos vindos
  de *outra* função para o meio do trecho não são detectados.

## Escolher a proxy de um jogo

Só lê a pasta; não altera nada:

```powershell
cargo run -p mb-loader --example inspecionar -- "<pasta do jogo>\Jogo.exe"
```

Mostra a versão, as proxies de outros mods e quais DLLs importadas estão livres.

## Testes

`cargo test -p mb-loader -- --nocapture`. Inclui instalar e remover 1.000 vezes com 8 threads chamando a função.

## TODOs

- `TODO(fase-8, comum)`: leitura da seção `.text` do módulo carregado para alimentar a busca em memória.
