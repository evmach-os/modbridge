# ModBridge v0.2 — Registro da verificação

Data: 2026-12-19. Mesma máquina da v0.1 (Windows 11 Pro via RDP, Rust 1.99, .NET SDK 10.0.402,
JDK 25, Minecraft 26.4.1 + Fabric Loader 0.20.1, ViGEmBus 1.21.442.0, WebView2 159).

Escopo da v0.2, implementado inteiro antes de qualquer compilação ou teste e depois verificado:
**ModBridge Studio** (IDE), **runtime em segundo plano e `ModBridge.exe` único**, **Minecraft
multiplayer** (protocolo 1.1), **VRChat via OSC** com parâmetros de entidade (protocolo 1.2),
**ferramentas de mídia** (prints, clipes de áudio e vídeo, replay) e **exemplos por jogo**.

## 1. Compilação e testes automáticos

| Suíte | Resultado |
| --- | --- |
| Rust (`cargo test --workspace`) | **235 passaram**, 0 falharam (9 manuais ignorados) — inclui VRChat com simulador, lógica de mídia, protocolo 1.1/1.2 |
| C# integração (`ModBridge.IntegrationTests`) | **133 passaram**, 0 falharam, 1 ignorado por design — inclui modo projeto, exemplos (`geral/`, `minecraft/`, `vrchat/`, `midia/`), parâmetros de entidade, capacidades dinâmicas e **mídia real** (print PNG/JPEG, clipes MP4, replay, áudio) |
| C# Studio (`ModBridge.Studio.Tests`) | **26 passaram** — cores por classificação do Roslyn, regras MB0001–MB0006, formatação, autocomplete desligado sem criar o serviço |
| C# runtime (`ModBridge.Runtime.Tests`) | **81 passaram** — instaladores (Minecraft, VRChat), status, supervisor e agente contra o bridge real |
| Mod Fabric (`gradlew build`) | BUILD SUCCESSFUL (relé multiplayer compilou de primeira) |

Os três stacks compilaram de primeira, exceto 2 erros triviais no C# (`SyntaxKind.DynamicKeyword` inexistente e
`--` dentro de um comentário XAML).

## 2. Studio (verificado na interface real, via DevTools Protocol do WebView2)

| Item | Resultado |
| --- | --- |
| Janela, explorador por tipo (Principal, Eventos/<tipo>, ações síncronas/assíncronas, Conexão, Compartilhado), abas, console, status | ok (print conferido) |
| Bridge iniciado como **processo filho** e morto junto com o app (Job Object) | ok |
| Cores só onde é palavra-chave: `int var = 1;` → `var` com cor de variável; `var y = var + 1;` → primeiro `var` com cor de palavra-chave, o segundo de variável | ok |
| Validação ao digitar: marcador na linha/coluna + painel Problemas (`CS1525 (27, 24)`) | ok |
| Autocomplete (`ctx.` → membros do `ScriptContext`), hover com documentação, formatação | ok |
| Autocomplete **desligado** nas configurações → **0 sugestões** (provedor removido; nada roda) | ok |
| Galeria de exemplos agrupada: Geral (8), Minecraft (5), VRChat (5), Mídia (3) | ok |
| "Jogos e mods": Minecraft/VRChat "Jogo não encontrado" nesta máquina, BG3/W3/CP "Em breve", controle virtual pronto | ok |
| Fechar → bandeja (processo e bridge vivos); 2ª instância repassa e sai; a janela volta | ok |
| **`ModBridge.exe` único** (`tools/publish.ps1`, sem compressão): 244,8 MB, gerado em 2 min 30 s (128 s do 1º build release do Rust; o Studio em 13 s) | ok |
| `.exe` empacotado: extrai, sobe o bridge do pacote, Monaco carrega, **Roslyn valida e completa**, mod embutido encontrado | ok |

## 3. Minecraft multiplayer (servidor dedicado + 3 clientes)

| Verificação | Resultado |
| --- | --- |
| Handshake do relé; Alice (op) com todos os grupos, Bob (comum) com `self, companion, npc.own` | ok |
| `CapabilitiesUpdate` (protocolo 1.1): a sessão do cliente passa de 6 para 29 capacidades ao entrar | ok |
| Bob: companheiro e NPC próprios sim; hora/clima não; Alice (op): globais sim | ok |
| Companheiro do Bob aparece para a Alice; cada um controla o seu | ok |
| Bob tentando controlar o companheiro da Alice ou um NPC sem dono → "sem permissão" | ok |
| Leitura justa: o Bob vê 119 entidades, todas a ≤ 129 m (rastreadas por ele); o servidor vê 160 | ok |
| Limite de 2 companheiros por jogador; teleportar a si mesmo exige `world` | ok |
| Andar (o próprio personagem) nunca é bloqueado | ok |
| Cliente sem o mod (handshake desligado): **não vê os companheiros** (print comparando Alice × Carol) | ok |
| Comandos de op pela própria sessão (`/whitelist off`, `/difficulty`, `/gamerule`) | ok |

## 4. Mídia no jogo real

| Verificação | Resultado |
| --- | --- |
| Print de janela por título e por processo (PNG) | ok |
| Clipes de vídeo do Minecraft (H.264 + **áudio do jogo** em AAC), MP4 válido | ok (≈4 s cada; giram no keyframe após 3 s) |
| Replay dos últimos 6 s (3,2 MB) | ok |
| Áudio **só do processo do jogo** (process loopback) | ok |
| Clipes fixos de 3 s (RMS −41…−51 dB) e corte por silêncio de 300 ms com sons do jogo | ok |

## 5. VRChat

Verificado com o **VRChat simulado** (testes Rust de unidade, integração e ponta a ponta) e, depois, no **VRChat real**
(2026-12-19, Steam + VRChat em modo desktop, mundo do tutorial, OSC ligado no Menu de Ação), com o roteiro
`ModBridge.E2E vrchat` — **16 de 16**: sessão `vrchat-1` pela detecção do processo; chatbox; andar 2 s (o VRChat
devolveu `VelocityMagnitude` até 2,0 m/s) e parar; virar 90° (relativo) e o olhar absoluto recusado com a mensagem
certa; pular (`Grounded=False`, `VelocityY` +1,07/−1,01); emote "acenar" (`VRCEmote` 1 → 0, ecoado pelo VRChat); prints
de cada etapa. O VRChat achou o OSCQuery do bridge sozinho ("Found new OSC Service: ModBridge-…").

Problema achado no VRChat real e corrigido (v0.3.2): com o OSCQuery preguiçoso (ligado só quando o VRChat aparece), o
bridge **fechava a porta 9001** ao subir o OSCQuery — e o VRChat manda os parâmetros para a 9001 e para o endereço de
rede do anúncio mDNS, que o socket só no loopback não recebe. Resultado: o avatar se mexia, mas nenhum dado voltava.
Agora a 9001 continua aberta ao lado do socket do OSCQuery. O simulador não pegava isso porque nele o OSCQuery sobe
desde o início.

## 6. Regressão da v0.1

Singleplayer com o build final: roteiro completo **23/23**, caminhada e audição ok. Latência host → bridge → jogo
**p95 = 0,925 ms** ([benchmarks/2026-12-19-v0-2-minecraft-26-4-1-pipe.md](benchmarks/2026-12-19-v0-2-minecraft-26-4-1-pipe.md)).

## 7. Problemas encontrados na verificação e corrigidos

| # | Problema | Correção |
| --- | --- | --- |
| 1 | Formatar um trecho não reindentava a 1ª linha | O trecho vira linhas inteiras, incluindo a quebra anterior (como no Visual Studio) |
| 2 | Status de execução mostrava "Parado nullnull" | `append()` do DOM convertia `null` em texto; itens vazios filtrados |
| 3 | **Adaptador VRChat escutava em todas as interfaces** (OSC 0.0.0.0 e aviso do firewall para quem nem usa VRChat) | Socket OSC só em `127.0.0.1`; o OSCQuery (mDNS + HTTP) só sobe quando o VRChat é detectado |
| 4 | Galeria do Studio vazia com os exemplos em grupos | Listagem `<grupo>/<exemplo>`, ids com subpasta e cópia segura |
| 5 | "Jogos e mods" dizia "Mod não instalado" quando nem o jogo existe | "Jogo não encontrado"; VRChat aparece como "Pronto (sem mod)" quando instalado |
| 6 | Teleportar a si mesmo ficava no grupo `self` (trapaça em survival) | Exige `world` (ops por padrão) |
| 7 | Endereço do bridge não era limpo quando o bridge próprio caía; eventos do agente perdidos no início | `ControlAddress` zerado na queda; evento `ProjectAgent.HostChanged` |
| 8 | `dynamic` validado com `SyntaxKind` inexistente; `--` em comentário XAML | Corrigidos |

Ganchos de teste acrescentados: `MODBRIDGE_STUDIO_CDP_PORT` (DevTools Protocol do Studio, só localhost) e os modos
`shot`, `shotpid`, `click`, `keys`, `key`, `chatin`, `mp`, `who`, `comps`, `tpname`, `lookat`, `clips`, `los`, `weather`,
`respawn` no `ModBridge.E2E`.
