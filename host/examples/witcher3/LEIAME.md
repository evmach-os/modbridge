# Exemplos — The Witcher 3

**Situação: planejado – fase 10.** Ainda não há shim: o adaptador `witcher3` do bridge é um stub sem capacidades,
então o jogo não abre sessão e os comandos de jogo não existem para ele. Hoje só funcionam o input virtual e a
captura do bridge (`input.*`, `media.*`). Detalhes: [docs/jogos/witcher3/README.md](../../../docs/jogos/witcher3/README.md).

## Exemplos de `geral/` que devem funcionar com o shim

Previsto para o Witcher 3: `world.time` e `world.weather` viáveis, `world.block` de fora e eixo vertical **Z**
(`up_axis = "z"` — os exemplos que andam no plano do chão leem esse valor).

| Exemplo | Expectativa |
| --- | --- |
| `01-OlaMundo` | Sim (sem chat de jogador, a saudação fica só no log). |
| `02-DiaENoite` | Sim (hora e clima). |
| `03-OuvirSons` | Sim, se o shim declarar `perception.hearing`. |
| `04-CompanheiroAmigo` | Sim (companheiro com template do REDkit). |
| `05-ContadorDeQuedas` | Sim (`entity.died`). |
| `06-GuardaPatrulha` | Sim (ronda no plano X/Y, pelo `up_axis`). |
| `07-AssistenteDeColeta` | Provável — depende de `pick_up`/`give` do companheiro. |
| `08-ArenaDeOndas` | Sim, com um tipo de inimigo do Witcher 3 (ex.: afogadores). |

Dos exemplos do Minecraft, `01-Movimentacao`, `03-PensarEReagir` e `05-AcaoReacao` usam o `up_axis` e só a API
genérica: são candidatos diretos, com os números (alcance, recarga, noite) ajustados.

## Ideias de exemplos específicos (quando o shim existir)

- **Sentidos de bruxo** — destacar (no log) sons e rastros próximos usando `perception.hearing`.
- **Roach** — o cavalo como companheiro: vir quando chamado, seguir na estrada.
- **Monstros da noite** — ondas de monstros só à noite, com o ciclo de `world.time`.
- **Contrato** — um NPC que pede ajuda, espera o jogador voltar com o monstro derrotado e paga.
