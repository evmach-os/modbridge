# Exemplos — Baldur's Gate 3

**Situação: planejado – fase 9.** Ainda não há shim: o adaptador `bg3` do bridge é um stub sem capacidades, então
o jogo não abre sessão e os comandos de jogo não existem para ele. Hoje só funcionam o input virtual e a captura
do bridge (`input.*`, `media.*`). Detalhes: [docs/jogos/bg3/README.md](../../../docs/jogos/bg3/README.md).

## Exemplos de `geral/` que devem funcionar com o shim

Previsto para o BG3: sem `world.time`, `world.weather` e `world.block`; `player.movement` provavelmente também
de fora (o personagem anda por `Npc.MoveTo` ou pelo controle virtual); sem chat de jogador.

| Exemplo | Expectativa |
| --- | --- |
| `01-OlaMundo` | Sim (sem `player.chat`, a saudação fica só no log). |
| `02-DiaENoite` | Não faz nada visível (sem hora e clima): avisa e segue. |
| `03-OuvirSons` | Sim, se o shim declarar `perception.hearing`. |
| `04-CompanheiroAmigo` | Sim (companheiro com o template próprio do Larian Toolkit). |
| `05-ContadorDeQuedas` | Sim (`entity.died`). |
| `06-GuardaPatrulha` | Sim (`npc.move_to`, `perception.changed`). |
| `07-AssistenteDeColeta` | Provável — depende de o shim implementar `pick_up`/`give` do companheiro. |
| `08-ArenaDeOndas` | Parcial: precisa de um tipo de inimigo do BG3 e fica sem clima/hora. |

Dos exemplos do Minecraft, os marcados "Compatível com outros jogos: sim" (`03-PensarEReagir`, por exemplo) são
candidatos — com os números ajustados ao combate por turnos.

## Ideias de exemplos específicos (quando o shim existir)

- **Acampamento** — os NPCs do grupo se reúnem ao redor do jogador e comentam o dia (`npc.move_to`, `npc.say`).
- **Companheiro do grupo** — o "player 2" entra no grupo, segue a formação e reage aos diálogos.
- **Reação no combate por turnos** — decidir a ação do companheiro a cada turno, a partir dos eventos de combate.
- **Furtividade** — NPCs que notam o jogador agachado só com linha de visada (`perception.vision`).
