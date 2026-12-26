# VRChat — como rodar

**Situação:** verificado no **VRChat real** em 2026-12-19 (v0.3.2; [registro](../../VERIFICACAO-v0.2.md#5-vrchat)) e com
o simulador. **Sem mod**: o ModBridge conversa com o VRChat pelo **OSC**, a interface oficial do jogo para apps
externos. Nada é instalado no VRChat. **Para só usar**, vá direto para [Passo a passo](#passo-a-passo-pelo-modbridgeexe).

Esta página cobre só o que é específico do VRChat. Para o resto, veja os guias gerais:

- [COMO-RODAR.md](../../COMO-RODAR.md): requisitos, compilar e rodar o bridge, host, Studio, variáveis de
  ambiente, portas, logs e solução de problemas gerais.
- [SCRIPTS.md](../../SCRIPTS.md): como escrever scripts e projetos.
- [STUDIO.md](../../STUDIO.md): a IDE.
- Contrato técnico (protocolo 1.2, adaptador do VRChat): [CONTRACTS.md §14](../../CONTRACTS.md).

## Como funciona

- O adaptador `vrchat` roda **dentro do bridge** (como o mock) e fala OSC por UDP: manda comandos para o VRChat em
  `127.0.0.1:9000` e recebe o que o VRChat publica (parâmetros do avatar, velocidade, AFK...).
- **OSCQuery**: o bridge se anuncia na rede local (mDNS `_osc._udp` e `_oscjson._tcp`) com um servidor HTTP
  mínimo, e o VRChat o encontra sozinho (no log do VRChat: "Found new OSC Service: ModBridge-…"). O bridge também
  consulta o OSCQuery do VRChat para saber os parâmetros do avatar atual e seus tipos.
- **Os dados do avatar chegam pela porta padrão `127.0.0.1:9001`**, que o bridge mantém aberta (só no loopback):
  medido no VRChat real, é por ela que chegam velocidade, `Grounded` etc. Se outro app OSC já ocupar a 9001, o
  avatar continua obedecendo aos comandos, mas os dados dele não chegam ao ModBridge (veja
  [Convivência com outros apps OSC](#convivência-com-outros-apps-osc)).
- **Sessão `vrchat-1`**: abre quando o processo `VRChat.exe` é detectado **ou** quando chegam pacotes OSC do
  VRChat; fecha quando o processo some e não há tráfego por 10 s. `SessionInfo.extra`: `osc_active`,
  `avatar_id`, `oscquery`.
- No Studio e na bandeja, o VRChat aparece como **"VRChat: sem mod (OSC)"** — não há o que instalar (estado
  `NotRequired`; a mensagem é "Sem mod. Ative o OSC no Menu de Ação → Opções → OSC").

## O que funciona

| Capacidade | No VRChat | Observações |
| --- | --- | --- |
| `player.query` | `Player.GetPlayersAsync` | Só o jogador local: `velocity` (de `VelocityX/Y/Z`), `pose` (de `Grounded`, `Seated`, `AFK`, `Upright`), `parameters` (graváveis) e `extra` (só leitura). **Sem posição** (o OSC não expõe). |
| `player.movement` | `/input/Vertical`, `/input/Horizontal`, `/input/Run` | `SetMovementAsync(forward, strafe, sprint, duration)`. |
| `player.look` | `/input/LookHorizontal` | **Só relativo**: `Player.TurnAsync(graus)` (gira segurando o analógico por um tempo calibrado). `params["convention"] = "relative-only"`. Rotação absoluta (`LookAsync`, `LookAtAsync`) → `INVALID_ARGUMENT`. |
| `player.jump` | `/input/Jump` (1 → 0) | |
| `player.chat` | `/chatbox/input` (envio imediato) | É o **chatbox** (balão acima do avatar), não um chat de comandos. Até 144 caracteres; o VRChat descarta mensagens rápidas demais — mande no máximo **uma a cada ~1,5 s**. |
| `player.use_item` | `/input/UseRight` / `/input/UseLeft` | Pelo `hand` (`main`/`off`). |
| `entity.parameters` | `/avatar/parameters/<nome>` | `World.SetEntityParametersAsync` / `SetEntityParameterAsync` e o evento `entity.parameters_changed` (agrupado a cada 50 ms). |
| `npc.animation` | `VRCEmote` | Só no próprio jogador: `Npcs.PlayAnimationAsync(idDoJogador, "emote:<n>")` vira `VRCEmote = n`. |
| `input.*`, `media.*` | bridge | Teclado/mouse/controle virtuais e captura de tela/áudio, iguais em qualquer jogo. |

**Não há**: NPCs, mundo (hora, clima, blocos, spawn), percepção, companheiro, teleporte, ataque nem posição do
jogador. Para "ver" o mundo, use a captura de tela (`media.screen`) — o exemplo
[05-AssistenteDeAvatar](../../../host/examples/vrchat/05-AssistenteDeAvatar/LEIAME.md) calcula o brilho médio da
tela para comentar "está escuro aqui".

**Memória persistente** (`ctx.Memory`): funciona igual, mas o OSC não diz **em que mundo** você está (não há
`world.query`). A memória "por mundo" (`ctx.Memory("Nome")`) cai sempre no mundo `vrchat-padrao` (o host avisa uma
vez no log); a global (`ctx.Memory("Nome", global: true)`) vale como em qualquer jogo. Também não há entrada de texto:
o que você digita no chatbox não sai do VRChat — para "falar" com um script, use ações do Studio ou parâmetros do
avatar. Veja o exemplo [06-MemoriaDoAvatar](../../../host/examples/vrchat/06-MemoriaDoAvatar/LEIAME.md).

Eventos: `entity.parameters_changed` (source = o jogador; `data["changed"]` = mapa nome → valor; `avatar_id`),
`entity.updated` (opt-in) e `session.*`.

## Requisitos

- Windows 10/11 com o **VRChat da Steam** (gratuito; app 438100). O instalador do ModBridge procura o
  `VRChat.exe` nas bibliotecas da Steam (`libraryfolders.vdf`).
- **Modo desktop serve** (não precisa de headset): na Steam, "Jogar" → **Launch in Desktop Mode**, ou
  Propriedades → Opções de inicialização: `--no-vr`.
- **OSC ligado** no VRChat: Menu de Ação (tecla **R** no desktop; botão de menu no controle em VR) → **Opções**
  → **OSC** → **Ativado**. A opção fica salva.
- O bridge do ModBridge rodando (o adaptador do VRChat vem ligado; `--no-vrchat` desliga).

## Passo a passo (pelo `ModBridge.exe`)

1. **ModBridge**: baixe o `.zip` da [release mais recente](https://github.com/evmach-os/modbridge/releases/latest),
   extraia e abra o `ModBridge.exe`. O bridge sobe sozinho, já com o adaptador do VRChat. Em **Jogos e mods**, o VRChat aparece como
   "Pronto (sem mod)" quando está instalado — não há nada para instalar nele.
2. **Steam + VRChat**: entre na Steam com a sua conta e instale o [VRChat](https://store.steampowered.com/app/438100/VRChat/)
   (gratuito). Abra em **modo desktop** (não precisa de headset): na Steam, "Jogar" → **Launch in Desktop Mode**.
3. **Login no VRChat** (só na primeira vez): **Continue with Steam** (ou conta VRChat) e aceite os termos. A primeira
   entrada abre o **tutorial** — ele já serve para testar (há avatar e chão); depois vá para a sua Home.
4. **Ligue o OSC — ele vem DESLIGADO**: tecla **R** (Menu de Ação) → **Opções** → **OSC** → **Ativado**. A opção fica
   salva. Para conferir: o VRChat mostra no alto "Enviando dados OSC para ModBridge-…", e o ModBridge passa a
   mostrar a sessão `vrchat-1` (barra de status do Studio, bandeja e `modbridge status`).
5. **Rode um exemplo**: no Studio, **Exemplos** → grupo **VRChat** → **Abrir cópia** → escolha a sessão `vrchat-1` →
   **Executar** (F5). O `01-Movimentacao` faz o avatar andar num quadrado e pular; o `02-Chatbox` mostra relógio e
   frases no chatbox; o `03-ReacoesDoAvatar` reage a AFK e aos toggles do avatar com emotes.

## Instalar e entrar para testar (detalhes)

1. **Steam**: `winget install Valve.Steam` (ou o instalador de [store.steampowered.com](https://store.steampowered.com/about/)).
   Entre na Steam com a **sua** conta.
2. **VRChat**: instale pela Steam ([página do VRChat](https://store.steampowered.com/app/438100/VRChat/), gratuito).
3. Abra o VRChat **uma vez** e faça login (conta VRChat ou Steam). Marque para lembrar o login: depois disso o
   jogo abre já logado, e os testes não precisam de senha nenhuma.
4. Ligue o OSC (acima) e vá para um lugar tranquilo para testar — sua **Home** ou uma instância **privada**
   (Invite/Friends+), longe de outras pessoas.

**Credenciais nunca vão para o repositório.** Login e senha da Steam/VRChat, códigos de 2FA e tokens não entram em
arquivos do projeto, scripts, `.env`, `appsettings`, testes, logs, issues ou commits. Guarde num **gerenciador de
senhas** ou no **Gerenciador de Credenciais do Windows** (Painel de Controle → Gerenciador de Credenciais →
Credenciais do Windows). O ModBridge não pede nem guarda credenciais: o OSC não exige login, e o próprio VRChat
mantém a sessão aberta.

## Rodar

```powershell
# 1) bridge (adaptador do VRChat ligado por padrão; use --no-vrchat para desligar)
bridge\target\release\modbridge-bridge.exe

# 2) com o VRChat aberto e o OSC ligado: conferir a sessão
modbridge status                   # vrchat-1 aparece quando o OSC do VRChat chega

# 3) rodar um exemplo
dotnet run --project host/src/ModBridge.Host -- --project host/examples/vrchat/01-Movimentacao
```

Ou abra o projeto no [Studio](../../STUDIO.md) e escolha a sessão `vrchat-1`. Se o mock também estiver rodando
(`--mock`), haverá duas sessões: escolha a certa no projeto (`"session": "vrchat-1"` no manifesto).

Opções do bridge:

| Opção | Para quê |
| --- | --- |
| `--no-vrchat` | Desliga o adaptador do VRChat. |
| `--vrchat-osc-send <host:porta>` | Para onde mandar o OSC (padrão `127.0.0.1:9000`). |
| `--vrchat-osc-listen <host:porta>` | Onde receber o OSC quando o OSCQuery está desligado (padrão `127.0.0.1:9001`). |
| `--vrchat-no-oscquery` | Não se anuncia por mDNS nem consulta o OSCQuery do VRChat (recebe na porta fixa). |

## Portas e OSCQuery

| Porta | Quem | Para quê |
| --- | --- | --- |
| UDP 9000 | VRChat escuta | Comandos (`/input/*`, `/chatbox/*`, `/avatar/parameters/*`). Vários apps podem mandar para ela. |
| UDP 9001 | VRChat manda | Saída padrão do VRChat. **O bridge escuta nela sempre** (só no loopback): mesmo com o OSCQuery, é por ela que os parâmetros do avatar chegam (visto no VRChat real: o VRChat manda para a 9001 e para o endereço de rede do anúncio mDNS, que o bridge não abre). Só **um** app consegue escutar nela. |
| UDP/TCP própria | bridge | OSCQuery: a porta UDP e o HTTP do bridge (escolhidas na hora e anunciadas por mDNS) — para o VRChat achar o bridge e o bridge ler os tipos dos parâmetros do avatar. |
| UDP 5353 | mDNS | Descoberta do OSCQuery. Na primeira vez, o Windows pode pedir permissão de firewall: permita em **redes privadas**. |

Tudo fica em `127.0.0.1` (nada sai do PC). As portas do VRChat podem ser trocadas com a opção de inicialização
`--osc=<portaDeEntrada>:<ip>:<portaDeSaída>` (ex.: `--osc=9000:127.0.0.1:9001`); nesse caso ajuste
`--vrchat-osc-send`/`--vrchat-osc-listen`.

## Convivência com outros apps OSC

- **Com OSCQuery (padrão)**, o VRChat manda os dados para cada app anunciado: o ModBridge convive com face
  tracking, apps de chatbox, controladores de parâmetros etc.
- **Sem OSCQuery**, só um app recebe na porta 9001. Se outro app já usa a 9001, deixe o OSCQuery ligado (ou use
  um roteador OSC e `--vrchat-osc-listen` numa porta livre).
- Mandar comandos é compartilhado: dois apps escrevendo no **chatbox** (ou mexendo no mesmo parâmetro/movimento)
  vão brigar. Deixe só um app cuidando do chatbox.

## Parâmetros e emotes do avatar

- **Velocidade**: o VRChat só manda o que muda e, para muitos avatares (o robô padrão, por exemplo), só
  `VelocityMagnitude` e `VelocityY` — sem `VelocityX`/`VelocityZ`. O `EntityState.velocity` traz o que chegar; para
  saber se o avatar está andando, use `extra["VelocityMagnitude"]` (e `Grounded`/`VelocityY` para pulo e queda).

- **Parâmetros do avatar** (os do Expression Parameters do seu avatar, ex.: toggles) aparecem em
  `EntityState.parameters` e mudam com `World.SetEntityParametersAsync(null, "Nome", valor)` (ou a versão
  tipada `SetEntityParameterAsync("Nome", true)`). Leitura: `player.GetParameter("Nome", padrão)`.
- **Parâmetros do VRChat** só de leitura (`AFK`, `Seated`, `Grounded`, `Upright`, `VelocityX/Y/Z`, `AngularY`,
  `GestureLeft/Right`, `Viseme`, `Voice`...) ficam em `extra`; mudanças chegam no evento
  `entity.parameters_changed`.
- **Emotes**: `VRCEmote` (int). Ponha o número, espere e volte a 0 — nos avatares padrão: 1 acenar, 2 aplaudir,
  3 apontar, 4 comemorar, 5 dançar (outros avatares podem ter outra lista).
- Mudou de avatar ou adicionou parâmetros e eles não aparecem? Menu de Ação → Opções → OSC → **Reset Config**
  (o VRChat regrava a configuração OSC do avatar).

## Termos de uso e boa convivência

- O **OSC é um recurso oficial** do VRChat. O ModBridge usa só o OSC (e, se você quiser, a captura de tela e o
  input virtual do bridge, que funcionam como qualquer app externo). **O ModBridge não modifica o cliente do
  VRChat**: não injeta código, não lê memória, não instala nada na pasta do jogo.
- **Mods de cliente são proibidos** pelos Termos de Serviço do VRChat (e bloqueados pelo anticheat). Não instale
  mod loaders nem DLLs no VRChat — o ModBridge não precisa e não terá "mod" para o VRChat.
- Automação em instâncias públicas (andar sozinho, chatbox automático) pode incomodar as pessoas e ferir as
  diretrizes da comunidade. Teste na sua Home ou em instâncias privadas e respeite o limite do chatbox.

## Exemplos

Projetos completos em [`host/examples/vrchat/`](../../../host/examples/vrchat/) — três **simples** (01 a 03, um tipo
de componente cada) e três **complexos** (04 a 06, várias pastas juntas):

| Exemplo | Mostra | Capacidades |
| --- | --- | --- |
| [01-Movimentacao](../../../host/examples/vrchat/01-Movimentacao/LEIAME.md) | Andar num quadrado com giro relativo (`TurnAsync`) e pulo | `player.movement` (+ `player.look`, `player.jump`) |
| [02-Chatbox](../../../host/examples/vrchat/02-Chatbox/LEIAME.md) | Relógio, tempo online e frases no chatbox, com o limite de 1,5 s | `player.chat` |
| [03-ReacoesDoAvatar](../../../host/examples/vrchat/03-ReacoesDoAvatar/LEIAME.md) | AFK → "volto já"; toggle do avatar → emote | `entity.parameters` (+ `player.chat`) |
| [04-GuiaVirtual](../../../host/examples/vrchat/04-GuiaVirtual/LEIAME.md) | Passeio guiado: movimento + emotes + narração, com pausa pelo avatar | `player.movement` (+ opcionais) |
| [05-AssistenteDeAvatar](../../../host/examples/vrchat/05-AssistenteDeAvatar/LEIAME.md) | Máquina de estados, AFK, emotes temporizados, brilho da tela | todas opcionais (+ `media.screen`) |
| [05-PlayerIA](../../../host/examples/vrchat/05-PlayerIA/LEIAME.md) | O 05 **com IA**: o "Player IA" anfitrião social — sem esperar ordens, passeia, cumprimenta, puxa assunto e dá espaço, escolhendo por pesos (social, exploração, descanso, respeito); planos, nível 4 (refletir), memória das pessoas e visão (print + modelo de imagem) | as mesmas + `media.screen` + a IA local (motor-llm) |
| [06-MemoriaDoAvatar](../../../host/examples/vrchat/06-MemoriaDoAvatar/LEIAME.md) | Memória persistente (global e por mundo, em JSON): nome, preferências, sessões, tempo jogado, emotes, humor, lugares e rotinas; boas-vindas com o que lembra | todas opcionais (`player.chat`, `entity.parameters`, `player.query`) |
| [06-MemoriaDoAvatarIA](../../../host/examples/vrchat/06-MemoriaDoAvatarIA/LEIAME.md) | O 06 **com IA**: um cérebro responde no chatbox com a memória no contexto e anota com as ferramentas de memória; memória em SQLite | as mesmas + a IA local (motor-llm) |

O 06 tem duas versões (o mesmo cartão na galeria do Studio, "sem IA" e "com IA"); a com IA só abre com a IA ativa.
Todos rodam também contra o mock (o que faltar, eles avisam e pulam).

## Testes automáticos

Os testes não abrem o VRChat nem precisam de login: o adaptador abre a sessão quando chegam pacotes OSC, então
um **VRChat simulado** (pacotes OSC enviados pelo teste) basta. No lado C#: `EntityParametersTests`
(`SetEntityParameters` e `entity.parameters_changed` contra o mock; os exemplos — inclusive as duas versões do 06,
a com IA sem o motor-llm — compilam e rodam) e
`VRChatInstallerTests` (detecção pela Steam com uma biblioteca falsa). Testar com o VRChat real é manual, com o
login feito por você (veja acima).

## Solução de problemas

| Sintoma | O que fazer |
| --- | --- |
| A sessão `vrchat-1` não aparece | Confira o OSC **Ativado** no Menu de Ação. Com `--vrchat-no-oscquery`, veja se outro app não ocupa a UDP 9001. Permita o bridge no firewall (mDNS, redes privadas). `modbridge status` mostra as sessões. |
| Studio diz "VRChat: jogo não encontrado" | O VRChat não está numa biblioteca da Steam conhecida. Instale pela Steam ou informe a pasta do VRChat. Não impede o uso: a sessão abre assim que o OSC chegar. |
| O avatar não anda/gira | Feche o Menu de Ação e o Quick Menu (com menus abertos o VRChat ignora o movimento). Confira se outro app OSC não está mandando `/input/*` ao mesmo tempo. |
| `LookAsync` dá `INVALID_ARGUMENT` | No VRChat o olhar é só relativo: use `Player.TurnAsync(graus)`. |
| O giro sai maior/menor que o pedido | O giro é por tempo (calibrado); varia com a sensibilidade e o FPS. Ajuste os graus no script. |
| Mensagens do chatbox somem | Respeite **1 mensagem a cada ~1,5 s** e 144 caracteres; confira se o chatbox está ligado nas opções do VRChat. |
| Parâmetros vazios ou desatualizados | Troque de avatar ou use OSC → **Reset Config**. Sem OSCQuery, o bridge só conhece um parâmetro depois que ele muda. |
| Emote não toca | O número depende do avatar; confira `VRCEmote` no log (lista de parâmetros ao conectar, exemplo 03). Volte a 0 depois. |
| "Volto já" não aparece ao ficar AFK | O `AFK` é decidido pelo VRChat (no VR, tirar o headset). Veja os eventos no painel do Studio. |
