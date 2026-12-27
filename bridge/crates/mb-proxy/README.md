# mb-proxy — a DLL que o jogo carrega

O jogo procura algumas DLLs do sistema primeiro na própria pasta. Esta DLL entra no lugar de uma delas, repassa todas as
funções para a verdadeira do `System32` e carrega a DLL do ModBridge que estiver ao lado.

- **Repasse sem código nosso.** Cada export é encaminhado na tabela da DLL
  (`HidD_GetHidGuid → \\.\GLOBALROOT\SystemRoot\System32\hid.dll.HidD_GetHidGuid`) e o Windows resolve sozinho.
- **`DllMain` só cria uma thread.** Ele roda com a trava do carregador do Windows; carregar outra DLL ali pode travar o
  jogo. A thread começa quando a trava é solta e então carrega a DLL do ModBridge e chama `modbridge_start`.
- **Falhou, o jogo abre normal.** DLL ausente, estragada, sem `modbridge_start` ou que se recusa a ligar: uma linha em
  `modbridge.log`, na pasta da proxy (ou em `%LOCALAPPDATA%\ModBridge`, se ela não aceitar escrita).
- **Avisa sobre proxies de outros mods** na mesma pasta.

## Compilar

```powershell
cargo build --release -p mb-proxy   # target\release\mb_proxy.dll → copiar como hid.dll
```

Para outro jogo, antes de compilar:

| Variável | Padrão | |
| --- | --- | --- |
| `MODBRIDGE_PROXY_DLL` | `hid.dll` | DLL imitada. Precisa de `exports/<nome>.txt` |
| `MODBRIDGE_PROXY_PAYLOAD` | `modbridge_cyberpunk.dll` | DLL carregada ao lado |

A lista de exports sai de `cargo run -p mb-loader --example inspecionar -- --exports <dll>`. Um nome que não exista no
Windows do usuário só falha se alguém o pedir, como na DLL original.

## DLL do ModBridge

Exporta `extern "system" fn modbridge_start() -> u32`: 0 = ligada, outro valor = desligada. É chamada uma vez, fora do
`DllMain`, mais ou menos junto com o `main` do jogo (sem ordem garantida).

## Testes

`cargo test -p mb-proxy` copia um programa que importa `hid.dll` e a proxy para uma pasta temporária e o abre.

- `TODO(fase-8, comum)`: conferir assinatura/hash da DLL do ModBridge antes de carregar.
