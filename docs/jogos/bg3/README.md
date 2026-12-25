# Baldur's Gate 3 — como rodar

**Situação: planejado – fase 9.** Ainda não há shim: o adaptador `bg3` do bridge é um stub com
zero capacidades, então o jogo **não abre sessão** e os comandos de jogo (`player.*`, `npc.*`,
`world.*`, companheiro, percepção, eventos) não existem para ele. O que já funciona é o input
virtual e a captura do bridge, que atuam no Windows e não precisam de shim.

Guias gerais (valem aqui):

- [COMO-RODAR.md](../../COMO-RODAR.md): requisitos, bridge, host, Studio, logs e solução de
  problemas; em especial o **[§15 Jogos sem shim](../../COMO-RODAR.md#15-jogos-sem-shim-input-e-captura)**,
  com as três formas de mandar input e capturar.
- [SCRIPTS.md](../../SCRIPTS.md) e [STUDIO.md](../../STUDIO.md): escrever e rodar scripts.
- Plano técnico do shim e TODOs: [games/bg3/README.md](../../../games/bg3/README.md).

## Valores deste jogo

| Item | Valor |
| --- | --- |
| Título da janela (`focus_window` / `window_title`) | `Baldur's Gate 3` (confira com `Get-Process \| Where-Object MainWindowTitle`) |
| Processo | `bg3` (Vulkan) ou `bg3_dx11` (DirectX 11) |
| Executáveis | `<jogo>\bin\bg3.exe` e `<jogo>\bin\bg3_dx11.exe` |
| Aceita controle? | Sim: o jogo tem modo controle (a interface muda ao receber input do controle) |
| Sessão | Nenhuma hoje; `bg3-1` quando o shim existir |

## O que já funciona hoje (sem shim)

| Capacidade | No BG3 |
| --- | --- |
| `media.screen` | Captura da janela pelo título. Use janela ou tela cheia sem bordas |
| `media.audio` | Áudio do sistema, ou só do jogo com `process_id` do `bg3`/`bg3_dx11` + `process_only` |
| `input.keyboard` | Atalhos do jogo com `focus_window: "Baldur's Gate 3"` (ex.: `I` abre o inventário no mapeamento padrão) |
| `input.mouse` | Mover, clicar (o BG3 é "clicar para mover") e rolar a câmera |
| `input.gamepad` | Controle Xbox 360 virtual (com o ViGEmBus): analógico esquerdo move o personagem, `A` interage |

## Como rodar hoje

1. Abra o bridge **sem** `--mock` e o jogo, com um save carregado.
2. `modbridge status`: "sessões: nenhuma" e as capacidades `input.*`/`media.*` do bridge.
3. Teste a captura sem escrever código:

   ```powershell
   dotnet run --project host/tools/ModBridge.E2E -- capturetitle "Baldur's Gate 3"
   ```

4. Para automatizar, use a opção B (programa com o SDK) ou C (host/Studio com o bridge em
   `--mock` como âncora) do [COMO-RODAR.md §15](../../COMO-RODAR.md#15-jogos-sem-shim-input-e-captura),
   com `Janela = "Baldur's Gate 3"`. Trecho específico, para capturar só o áudio do jogo:

   ```csharp
   var processo = System.Diagnostics.Process.GetProcessesByName("bg3_dx11")
       .Concat(System.Diagnostics.Process.GetProcessesByName("bg3"))
       .First();
   await client.Media.StartAudioCaptureAsync(
       new StartAudioCaptureRequest { ProcessId = (uint)processo.Id, ProcessOnly = true });
   ```

Dicas: o BG3 alterna a interface entre teclado/mouse e controle conforme o último input; misturar
os dois no mesmo roteiro faz a interface trocar. O input só chega com o jogo em primeiro plano
(`focus_window` cuida disso).

## Abordagem planejada do shim (fase 9)

- **Proxy DLL própria** em `<jogo>\bin\` (nome escolhido pela tabela de imports; candidatas
  `version.dll`, `winmm.dll`, `dxgi.dll`), carregando o shim em Rust numa thread própria, com o
  `mb-loader` comum (pattern scan, hooks) que também servirá ao Witcher 3 e ao Cyberpunk.
- **Osiris** (motor de história do jogo) para eventos e comandos, e leitura direta do mundo de
  entidades (ECS) para o estado. Um goal próprio do Osiris e o template do companheiro feitos no
  **Larian Toolkit** (oficial), empacotados em `ModBridge.pak`.
- **Sem Script Extender** nem qualquer mod de terceiros: não instale nada disso para o ModBridge.
- Mesma API: com o shim, os scripts que rodam no `mock` passam a rodar no BG3 conforme as
  capacidades declaradas. Previsto: `world.time`, `world.weather` e `world.block` ficam de fora;
  `player.movement` provavelmente também (o script usa o controle virtual ou `Npc.MoveTo` no
  próprio personagem).

Detalhes, mapeamento genérico → BG3 e tabela de capacidades a preencher:
[games/bg3/README.md](../../../games/bg3/README.md). Fase e critérios: [ROADMAP.md](../../ROADMAP.md#fase-8--comum-mb-loader--baldurs-gate-3).

## O que testar primeiro

1. **`mb-media` no BG3** (já dá para fazer):
   - [ ] captura de tela pelo título, com leitura de quadros pelo SDK;
   - [ ] captura de áudio só do processo do jogo;
   - [ ] teclado com `focus_window` (abrir/fechar o inventário);
   - [ ] mouse: mover, clicar para andar, rolar a câmera;
   - [ ] controle virtual: analógico move o personagem, `A` interage.
2. **Teste de fumaça do shim** (quando a fase 9 começar): conecta, faz `Hello`, a sessão `bg3-1`
   aparece em `ListSessions` (até 60 s), `GetCapabilities` contém `player.query` e `GetPlayers`
   devolve um jogador com posição diferente de (0, 0, 0) e vida > 0.
3. Depois: leitura de NPCs; só então comandos.

## Exemplos

Ainda não há exemplos próprios (sem shim até a fase 9). Em
[`host/examples/bg3/LEIAME.md`](../../../host/examples/bg3/LEIAME.md): quais exemplos de
[`host/examples/geral/`](../../../host/examples/geral) devem funcionar quando o shim existir e ideias de exemplos
específicos deste jogo.

## Problemas comuns

| Sintoma | O que fazer |
| --- | --- |
| Captura preta | Troque para janela ou tela cheia sem bordas |
| Teclas/cliques não chegam | Confira o título; não rode o jogo como administrador (ou rode o bridge também elevado); pare de digitar em outra janela durante o envio |
| Controle ignorado | `modbridge status` (motivo do `input.gamepad`); `modbridge setup gamepad` e reinicie o bridge; mantenha o jogo em primeiro plano |
| Host/Studio esperando sessão | Normal sem shim: use o bridge com `--mock` como âncora (opção C) ou um programa com o SDK (opção B) |

Mais em [COMO-RODAR.md §16](../../COMO-RODAR.md#16-solução-de-problemas).
