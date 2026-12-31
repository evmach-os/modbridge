# Cyberpunk 2077 — como rodar

**Situação: em desenvolvimento, só na versão 2.51 do jogo.** Os scripts leem o jogador e os NPCs, criam e comandam
personagens (andar, seguir, olhar, falar, lutar), teleportam, leem o inventário e trocam de arma. A lista completa está na
[tabela de capacidades](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/cyberpunk2077/README.md#capacidades). Input virtual e captura funcionam em qualquer versão.

**Para jogar em VR: [VR.md](VR.md).**

Guias gerais (valem aqui):

- [COMO-RODAR.md](../../COMO-RODAR.md): requisitos, bridge, host, Studio, logs e solução de
  problemas; em especial o **[§15 Jogos sem shim](../../COMO-RODAR.md#15-jogos-sem-shim-input-e-captura)**,
  com as três formas de mandar input e capturar.
- [SCRIPTS.md](../../SCRIPTS.md) e [STUDIO.md](../../STUDIO.md): escrever e rodar scripts.
- Instalar, abrir e remover pelo Studio: [guia do Studio](../../STUDIO.md#cyberpunk-2077-tela-jogar).
- Plano técnico do shim, notas de RTTI e TODOs: [modbridge-conectores/conectores/cyberpunk2077/README.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/cyberpunk2077/README.md).

## Valores deste jogo

| Item | Valor |
| --- | --- |
| Título da janela (`focus_window` / `window_title`) | Contém `Cyberpunk 2077` (confira com `Get-Process \| Where-Object MainWindowTitle`) |
| Processo | `Cyberpunk2077` |
| Executável | `<jogo>\bin\x64\Cyberpunk2077.exe` |
| Aceita controle? | Sim, suporte nativo a controle Xbox |
| Sessão | `cyberpunk-1`, com a DLL instalada e um save carregado |

## O que funciona sem a DLL

| Capacidade | No Cyberpunk |
| --- | --- |
| `media.screen` | Captura da janela pelo título. Use janela ou tela cheia sem bordas |
| `media.audio` | Áudio do sistema, ou só do jogo com o `process_id` do `Cyberpunk2077` + `process_only` |
| `input.keyboard` | Movimento (`W`/`A`/`S`/`D` com `hold_ms`) e atalhos (ex.: `I` abre o inventário no mapeamento padrão), com `focus_window: "Cyberpunk 2077"` |
| `input.mouse` | Mira/câmera (movimento relativo; o jogo usa o delta bruto) e cliques |
| `input.gamepad` | Controle Xbox 360 virtual (com o ViGEmBus): analógico esquerdo anda, direito mira |

## Como rodar sem a DLL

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

## Como a DLL funciona

- **Proxy DLL própria** (`hid.dll`) em `bin\x64\`, que carrega a `modbridge_cyberpunk.dll`.
- **Só a DLL, via RTTI da REDengine 4:** achando o registro de tipos, classes, propriedades e
  funções são resolvidas **por nome**. A lógica dos scripts oficiais do jogo é chamada pelo RTTI;
  nenhum script novo é compilado e não há arquivos de conteúdo.
- **Sem RED4ext, red4ext-rs, redscript, Cyber Engine Tweaks, ArchiveXL ou TweakXL:** não instale
  nada disso para o ModBridge.
- Companheiro: NPC de um registro de personagem existente (TweakDB), com aparência existente.
- Mesma API dos outros jogos, conforme as capacidades declaradas. Eixo vertical **Z** (`up_axis = "z"`).

Detalhes e tabela de capacidades: [modbridge-conectores/conectores/cyberpunk2077/README.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/cyberpunk2077/README.md)
e [modbridge-conectores/conectores/cyberpunk2077/docs/rtti-notes.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/cyberpunk2077/docs/rtti-notes.md). Fase e
critérios: [ROADMAP.md](../../ROADMAP.md#fase-11--cyberpunk-2077).

## O que testar primeiro

1. **`mb-media` no Cyberpunk** (já dá para fazer):
   - [ ] captura de tela pelo título, com leitura de quadros pelo SDK;
   - [ ] captura de áudio só do processo do jogo;
   - [ ] teclado com `focus_window` (andar com `W` segurado; abrir o inventário);
   - [ ] mouse: mirar com movimento relativo;
   - [ ] controle virtual: andar com o analógico, mirar com o direito.
2. **Teste de fumaça da DLL** (`modbridge-conectores/provas/tests/cyberpunk_ao_vivo.rs`): conecta, faz `Hello`, a sessão
   `cyberpunk-1` aparece em `ListSessions` (até 60 s), `GetCapabilities` contém `player.query` e
   `GetPlayers` devolve o jogador com posição diferente de (0, 0, 0) e vida > 0.
3. Personagens: o mesmo teste com `MODBRIDGE_AO_VIVO=cyberpunk-npc`. Não salve o jogo depois dele.

## Parceiro

O **Parceiro com IA** e o **Parceiro sem IA** (Projetos prontos) também funcionam aqui: alguém que acompanha você, luta ao
seu lado e conversa. Pode ser Íris ou Kael, modelos do ModBridge montados na instalação do mod, ou uma pessoa da cidade. A aparência e o jeito ficam em **Mods › Personagem**.

- **Conversa:** por voz, com o microfone ligado na tela Áudio. A resposta sai na legenda do jogo e, com a voz ligada, em voz alta.
- **História:** some nas cenas e volta depois. A versão com IA não fala de gente nem de segredos da história antes de você.
- **Luta:** só ataca quem já luta com você, e não morre.
- **Ainda não faz:** coletar itens, dirigir, hackear, mudar a hora ou o clima.

## Exemplos

`01-ParceiraDeRua` chama a Judy para andar com você. `02-MeusGestosNoVr` desliga, troca e cria gestos das mãos no VR. Eles e os exemplos gerais que servem aqui estão em
[`host/examples/cyberpunk/LEIAME.md`](../../../host/examples/cyberpunk/LEIAME.md).

## Problemas comuns

| Sintoma | O que fazer |
| --- | --- |
| Captura preta | Troque para janela ou tela cheia sem bordas |
| Teclas/cliques não chegam | Confira o título; não rode o jogo como administrador (ou rode o bridge também elevado); pare de digitar em outra janela durante o envio |
| Controle ignorado | `modbridge status` (motivo do `input.gamepad`); `modbridge setup gamepad` e reinicie o bridge; mantenha o jogo em primeiro plano |
| Host/Studio esperando sessão | Falta a DLL, ou não há save carregado. Sem a DLL, use o bridge com `--mock` como âncora (opção C) ou um programa com o SDK (opção B) |

Mais em [COMO-RODAR.md §16](../../COMO-RODAR.md#16-solução-de-problemas).
