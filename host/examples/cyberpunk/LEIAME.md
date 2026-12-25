# Exemplos — Cyberpunk 2077

**Situação: planejado – fase 11.** Ainda não há shim: o adaptador `cyberpunk` do bridge é um stub sem
capacidades, então o jogo não abre sessão e os comandos de jogo não existem para ele. Hoje só funcionam o input
virtual e a captura do bridge (`input.*`, `media.*`). Detalhes: [docs/jogos/cyberpunk/README.md](../../../docs/jogos/cyberpunk/README.md).

## Exemplos de `geral/` que devem funcionar com o shim

Previsto para o Cyberpunk: `world.time` e `world.weather` viáveis, `world.block` de fora, eixo vertical **Z**
(`up_axis = "z"`); companheiro a partir de um registro de personagem existente (TweakDB).

| Exemplo | Expectativa |
| --- | --- |
| `01-OlaMundo` | Sim (sem chat de jogador, a saudação fica só no log). |
| `02-DiaENoite` | Sim (hora e clima). |
| `03-OuvirSons` | Sim, se o shim declarar `perception.hearing`. |
| `04-CompanheiroAmigo` | Sim (NPC de um registro existente como companheiro). |
| `05-ContadorDeQuedas` | Sim (`entity.died`). |
| `06-GuardaPatrulha` | Sim (ronda no plano X/Y, pelo `up_axis`). |
| `07-AssistenteDeColeta` | Provável — depende de `pick_up`/`give` do companheiro. |
| `08-ArenaDeOndas` | Sim, com um tipo de inimigo do Cyberpunk (ex.: membros de gangue). |

Dos exemplos do Minecraft, `01-Movimentacao`, `03-PensarEReagir` e `05-AcaoReacao` usam o `up_axis` e só a API
genérica: são candidatos diretos, com os números ajustados (alcance de tiro em vez de golpe corpo a corpo).

## Ideias de exemplos específicos (quando o shim existir)

- **Netrunner parceiro** — companheiro que segue, se protege e reage a tiroteios (`sound.played`).
- **Reação a tiroteio** — o protagonista procura cobertura ao ouvir tiros perto e encara a origem.
- **Patrulha da NCPD** — NPCs que patrulham uma quadra e notam o jogador armado (`perception.vision`).
- **Noite em Night City** — clima e hora mudando por horário, com eventos diferentes de dia e de noite.
