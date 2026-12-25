# Cyberpunk 2077 — como rodar

**Situação: planejado – fase 11.** Ainda não há shim: o adaptador `cyberpunk` do bridge é um stub
com zero capacidades, então o jogo **não abre sessão** e os comandos de jogo (`player.*`, `npc.*`,
`world.*`, companheiro, percepção, eventos) não existem para ele. O que já funciona é o input
virtual e a captura do bridge, que atuam no Windows e não precisam de shim.

Guias gerais (valem aqui):

- [COMO-RODAR.md](../../COMO-RODAR.md): requisitos, bridge, host, Studio, logs e solução de
  problemas; em especial o **[§15 Jogos sem shim](../../COMO-RODAR.md#15-jogos-sem-shim-input-e-captura)**,
  com as três formas de mandar input e capturar.
- [SCRIPTS.md](../../SCRIPTS.md) e [STUDIO.md](../../STUDIO.md): escrever e rodar scripts.
- Plano técnico do shim, notas de RTTI e TODOs: [games/cyberpunk/README.md](../../../games/cyberpunk/README.md).

## Valores deste jogo

| Item | Valor |
| --- | --- |
| Título da janela (`focus_window` / `window_title`) | Contém `Cyberpunk 2077` (confira com `Get-Process \| Where-Object MainWindowTitle`) |
| Processo | `Cyberpunk2077` |
| Executável | `<jogo>\bin\x64\Cyberpunk2077.exe` |
| Aceita controle? | Sim, suporte nativo a controle Xbox |
| Sessão | Nenhuma hoje; `cyberpunk-1` quando o shim existir |

## O que já funciona hoje (sem shim)

| Capacidade | No Cyberpunk |
| --- | --- |
| `media.screen` | Captura da janela pelo título. Use janela ou tela cheia sem bordas |
| `media.audio` | Áudio do sistema, ou só do jogo com o `process_id` do `Cyberpunk2077` + `process_only` |
| `input.keyboard` | Movimento (`W`/`A`/`S`/`D` com `hold_ms`) e atalhos (ex.: `I` abre o inventário no mapeamento padrão), com `focus_window: "Cyberpunk 2077"` |
| `input.mouse` | Mira/câmera (movimento relativo; o jogo usa o delta bruto) e cliques |
| `input.gamepad` | Controle Xbox 360 virtual (com o ViGEmBus): analógico esquerdo anda, direito mira |

## Como rodar hoje

1. Abra o bridge **sem** `--mock` e o jogo, com um save carregado.
2. `modbridge status`: "sessões: nenhuma" e as capacidades `input.*`/`media.*` do bridge.
3. Teste a captura sem escrever código:

   ```powershell
   dotnet run --project host/tools/ModBridge.E2E -- capturetitle "Cyberpunk 2077"
   ```

4. Para automatizar, use a opção B (programa com o SDK) ou C (host/Studio com o bridge em
   `--mock` como âncora) do [COMO-RODAR.md §15](../../COMO-RODAR.md#15-jogos-sem-shim-input-e-captura),
   com `Janela = "Cyberpunk 2077"`. Trecho específico, para girar a câmera e andar com o controle:

   ```csharp
   await client.Input.SendGamepadAsync(new GamepadState { RightX = 0.5f },
       hold: TimeSpan.FromSeconds(1), releaseAfter: true);
   await client.Input.SendGamepadAsync(new GamepadState { LeftY = 1 },
       hold: TimeSpan.FromSeconds(2), releaseAfter: true);
   ```

## Abordagem planejada do shim (fase 11)

- **Proxy DLL própria** em `bin\x64\` (candidatas `version.dll`, `winmm.dll`, `dxgi.dll`, ou
  encadeada com outros carregadores), com o `mb-loader` comum da fase 8.
- **Só a DLL, via RTTI da REDengine 4:** achando o registro de tipos, classes, propriedades e
  funções são resolvidas **por nome**. A lógica dos scripts oficiais do jogo é chamada pelo RTTI;
  nenhum script novo é compilado e não há arquivos de conteúdo.
- **Sem RED4ext, red4ext-rs, redscript, Cyber Engine Tweaks, ArchiveXL ou TweakXL:** não instale
  nada disso para o ModBridge.
- Companheiro: NPC de um registro de personagem existente (TweakDB), com aparência existente.
- Mesma API: com o shim, os scripts passam a rodar no Cyberpunk conforme as capacidades
  declaradas. Previsto: `world.time` e `world.weather` viáveis; `world.block` fica de fora; eixo
  vertical **Z** (`up_axis = "z"`).

Detalhes e tabela de capacidades a preencher: [games/cyberpunk/README.md](../../../games/cyberpunk/README.md)
e [games/cyberpunk/docs/rtti-notes.md](../../../games/cyberpunk/docs/rtti-notes.md). Fase e
critérios: [ROADMAP.md](../../ROADMAP.md#fase-10--cyberpunk-2077).

## O que testar primeiro

1. **`mb-media` no Cyberpunk** (já dá para fazer):
   - [ ] captura de tela pelo título, com leitura de quadros pelo SDK;
   - [ ] captura de áudio só do processo do jogo;
   - [ ] teclado com `focus_window` (andar com `W` segurado; abrir o inventário);
   - [ ] mouse: mirar com movimento relativo;
   - [ ] controle virtual: andar com o analógico, mirar com o direito.
2. **Teste de fumaça do shim** (quando a fase 11 começar): conecta, faz `Hello`, a sessão
   `cyberpunk-1` aparece em `ListSessions` (até 60 s), `GetCapabilities` contém `player.query` e
   `GetPlayers` devolve o jogador com posição diferente de (0, 0, 0) e vida > 0.
3. Depois: leitura de NPCs; só então comandos.

## Exemplos

Ainda não há exemplos próprios (sem shim até a fase 11). Em
[`host/examples/cyberpunk/LEIAME.md`](../../../host/examples/cyberpunk/LEIAME.md): quais exemplos de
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
