# mb-framegen — geração de quadros desligada enquanto o VR está ligado

Desliga DLSS Frame Generation, FSR e XeSS de dentro do processo do jogo, na hora, e depois devolve a escolha do jogo.
Não abre menus nem altera arquivos de configuração. **Não conhece nenhum jogo.**

```rust
let framegen = mb_framegen::Follower::start(move |linha| log.line(linha))?; // só cria a thread
framegen.set(true);  // volta na hora; vale no próximo quadro
framegen.set(false); // a escolha atual do jogo volta
```

`game_wants()` diz se o jogo pede quadros gerados, mesmo com a geração suspensa: serve para outra geração, como a do VR,
obedecer ao menu do jogo. Só atômicos.

`presenting_camera()` traz, da imagem que o jogo está mostrando, a câmera, a lente e a escala dos vetores de movimento.

`presenting_frame()` e `number_of(quadro)` dão o número do quadro, que não se repete. Junte por ele tudo o que o jogo entrega durante o
quadro: os endereços que ele passa ao Streamline são reaproveitados.

Quem já tem uma thread própria usa `suspend()`, `restore()` e `status()`. Repetir qualquer uma é inofensivo.

## Como funciona

O jogo informa à biblioteca, numa chamada, se quer quadros gerados. Um gancho nessa chamada entrega uma cópia do pedido
com a geração desligada. O pedido do jogo não é alterado: ao sair, a chamada seguinte passa como veio.

| Biblioteca | Função | Quando agimos |
| --- | --- | --- |
| DLSS (Streamline 2) | `slDLSSGSetOptions`, `mode = eOff` | na próxima chamada do jogo |
| FSR (FidelityFX API) | `ffxConfigure`, `frameGenerationEnabled = false` | na próxima chamada do jogo |
| XeSS | `xefgSwapChainSetEnabled(0)` | no próximo `xefgSwapChainSetPresentId`, chamado antes de cada `Present` |

- **Modo monitor:** nada é enganchado antes do primeiro `suspend()`. Depois os ganchos ficam, só repassando.
- **Nunca chamamos o Streamline para mudar a opção:** `slDLSSGSetOptions` não é segura entre threads.
- **Não mexe** se a biblioteca não estiver carregada, não tiver a função ou usar uma estrutura desconhecida. O motivo
  sai no `Report`.
- **O Reflex e o XeLL ficam como o jogo os deixou** ao desligar a geração.
- **A DLL que contém este crate não pode ser descarregada** depois do primeiro `suspend()`.

## Reflex

`reflex::watch()` engancha a espera do Reflex, que o jogo chama no começo de cada quadro, mesmo com ele desligado.
`reflex::also_wait(f)` faz mais alguém esperar ali, logo antes de o jogo ler os comandos: nada já feito fica na fila. A escolha
de quem joga (desligado, ligado, Boost) não muda.

## O tamanho de cada modo do DLSS

O jogo escolhe o modo e pergunta ao Streamline em que tamanho desenhar. Um ajuste por jogo no driver da NVIDIA (NVIDIA App) pode
responder sempre o mesmo tamanho. Com `scale::honor(true)`, a resposta é a do modo pedido, também no Ray Reconstruction; o ajuste do
driver não muda. Trocar o modo é com quem conhece o jogo.

## Um DLSS por olho

`per_eye` divide a avaliação do DLSS quando o jogo desenha os dois olhos lado a lado, cada um com o seu histórico. **Desligado
por padrão:** no Cyberpunk 2.51 a imagem ficou cerca de 10% menos nítida. Só roda depois de `per_eye::turn_on()`.

## Limites

- Jogo que só chama `slDLSSGSetOptions` ou `ffxConfigure` quando a opção muda: nada acontece até a próxima chamada, e o
  estado fica em `Waiting`. O Cyberpunk 2.51 chama a cada quadro.
- A swapchain continua sendo a da biblioteca. Desligada, ela ainda custa uma cópia por quadro.
- O menu do jogo continua mostrando a geração de quadros ligada.
- Geração de quadros feita pelo driver (Smooth Motion, AFMF) não passa por aqui.

## Conferir depois de uma atualização do jogo

Só analisa as DLLs, fora do jogo; não altera nada:

```powershell
cargo run -p mb-framegen --example conferir -- "<pasta das DLLs>"
```

## Testes

`cargo test -p mb-framegen`. Os testes compilam DLLs falsas com os nomes e as assinaturas das de verdade.

## Créditos

Estruturas descritas a partir de cabeçalhos públicos sob a licença MIT:
[Streamline](https://github.com/NVIDIA-RTX/Streamline), (c) 2022-2023 NVIDIA CORPORATION, e
[FidelityFX SDK](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK), (c) 2026 Advanced Micro Devices, Inc. Do
[XeSS](https://github.com/intel/xess), da Intel, só os nomes e as assinaturas das funções.
