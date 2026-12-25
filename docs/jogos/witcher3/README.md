# The Witcher 3 — como rodar

**Situação: planejado – fase 10.** Ainda não há shim: o adaptador `witcher3` do bridge é um stub
com zero capacidades, então o jogo **não abre sessão** e os comandos de jogo (`player.*`, `npc.*`,
`world.*`, companheiro, percepção, eventos) não existem para ele. O que já funciona é o input
virtual e a captura do bridge, que atuam no Windows e não precisam de shim.

Guias gerais (valem aqui):

- [COMO-RODAR.md](../../COMO-RODAR.md): requisitos, bridge, host, Studio, logs e solução de
  problemas; em especial o **[§15 Jogos sem shim](../../COMO-RODAR.md#15-jogos-sem-shim-input-e-captura)**,
  com as três formas de mandar input e capturar.
- [SCRIPTS.md](../../SCRIPTS.md) e [STUDIO.md](../../STUDIO.md): escrever e rodar scripts.
- Plano técnico do shim e TODOs: [games/witcher3/README.md](../../../games/witcher3/README.md).

## Valores deste jogo

| Item | Valor |
| --- | --- |
| Título da janela (`focus_window` / `window_title`) | Contém `Witcher 3` (confira com `Get-Process \| Where-Object MainWindowTitle`) |
| Processo | `witcher3` |
| Executáveis | `<jogo>\bin\x64\witcher3.exe` (DX11) ou `<jogo>\bin\x64_dx12\witcher3.exe` (DX12) |
| Aceita controle? | Sim, suporte nativo a controle Xbox |
| Sessão | Nenhuma hoje; `witcher3-1` quando o shim existir |

## O que já funciona hoje (sem shim)

| Capacidade | No Witcher 3 |
| --- | --- |
| `media.screen` | Captura da janela pelo título. Use janela ou tela cheia sem bordas |
| `media.audio` | Áudio do sistema, ou só do jogo com o `process_id` do `witcher3` + `process_only` |
| `input.keyboard` | Movimento (`W`/`A`/`S`/`D` com `hold_ms`) e atalhos (ex.: `I` abre o inventário no mapeamento padrão), com `focus_window: "Witcher 3"` |
| `input.mouse` | Câmera (movimento relativo) e cliques |
| `input.gamepad` | Controle Xbox 360 virtual (com o ViGEmBus): analógico esquerdo anda, direito gira a câmera |

## Como rodar hoje

1. Abra o bridge **sem** `--mock` e o jogo, com um save carregado.
2. `modbridge status`: "sessões: nenhuma" e as capacidades `input.*`/`media.*` do bridge.
3. Teste a captura sem escrever código:

   ```powershell
   dotnet run --project host/tools/ModBridge.E2E -- capturetitle "Witcher 3"
   ```

4. Para automatizar, use a opção B (programa com o SDK) ou C (host/Studio com o bridge em
   `--mock` como âncora) do [COMO-RODAR.md §15](../../COMO-RODAR.md#15-jogos-sem-shim-input-e-captura),
   com `Janela = "Witcher 3"`. Trecho específico, para andar para frente por 2 s com o teclado:

   ```csharp
   await client.Input.TapKeyAsync("W", hold: TimeSpan.FromSeconds(2), focusWindow: "Witcher 3");
   ```

## Abordagem planejada do shim (fase 10)

- **Proxy DLL própria** em `bin\x64\` (ou `bin\x64_dx12\`), com o `mb-loader` comum da fase 8,
  registrando funções nativas próprias no sistema de tipos do motor.
- **WitcherScript próprio** em `<jogo>\mods\modModBridge\content\scripts\local\modbridge.ws`,
  que chama essas funções no tick (gancho no jogador por anotações, sem editar scripts vanilla).
- **REDkit** (oficial) para o template do companheiro.
- **Sem extenders** nem loaders de terceiros: não instale nada disso para o ModBridge.
- Mesma API: com o shim, os scripts passam a rodar no Witcher 3 conforme as capacidades
  declaradas. Previsto: `world.time` e `world.weather` viáveis; `world.block` fica de fora; eixo
  vertical **Z** (`up_axis = "z"`).

Detalhes, layout de instalação e tabela de capacidades a preencher:
[games/witcher3/README.md](../../../games/witcher3/README.md). Fase e critérios:
[ROADMAP.md](../../ROADMAP.md#fase-9--the-witcher-3).

## O que testar primeiro

1. **`mb-media` no Witcher 3** (já dá para fazer):
   - [ ] captura de tela pelo título, com leitura de quadros pelo SDK;
   - [ ] captura de áudio só do processo do jogo;
   - [ ] teclado com `focus_window` (andar com `W` segurado; abrir o inventário);
   - [ ] mouse: girar a câmera com movimento relativo;
   - [ ] controle virtual: andar com o analógico, girar a câmera.
2. **Teste de fumaça do shim** (quando a fase 10 começar): conecta, faz `Hello`, a sessão
   `witcher3-1` aparece em `ListSessions` (até 60 s), `GetCapabilities` contém `player.query` e
   `GetPlayers` devolve o jogador com posição diferente de (0, 0, 0) e vida > 0.
3. Depois: leitura de NPCs; só então comandos.

## Exemplos

Ainda não há exemplos próprios (sem shim até a fase 10). Em
[`host/examples/witcher3/LEIAME.md`](../../../host/examples/witcher3/LEIAME.md): quais exemplos de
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
