# Skyrim 03 — Magia de cura

A companheira **Brisa** usa as habilidades dela (`use_ability`, protocolo 1.9): **cura você** quando a sua vida cai
abaixo de 60 %, usa **fogo** em quem te atacou e conta a **magia** que sobra. Quem decide quando e em quem é o host;
o jogo só conjura.

| Arquivo | Papel |
| --- | --- |
| `Principal/Healer.cs` | Segue você; a cada 1 s lê a sua vida e, abaixo de 60 % e com magia, usa a cura em você. |
| `Eventos/entity.damaged/OnOwnerHurt.cs` | Alguém te machucou: fogo nele (no máximo a cada 3 s). |
| `Eventos/companion.action_finished/OnSpellCast.cs` | O fim da habilidade: conta as curas e avisa `no_magicka`, `no_target`... |
| `Eventos/player.chat/OnCommand.cs` | `!curar`, `!fogo <id>`, `!magia`. |
| `Compartilhado/Spells.cs` | Os nomes declarados (`companion.abilities`, `params["list"]`), apelidos e a magia (`parameters["magicka"]`). |

O que mostra:

- `Companions.UseAbilityAsync(id, ability, targetId)` com o **jogador** como alvo (`curar_jogador` = `use_ability heal`
  no jogador);
- a lista de habilidades vem da **capacidade** (`GetParam(CompanionAbilities, "list")`), não do código;
- a magia em `EntityState.Parameters["magicka"]` e o fim em `companion.action_finished` (`action = "use_ability"`).

Capacidades: `companion.spawn`, `companion.control`, `companion.abilities`; `player.query` (a sua vida) e
`events.entity` (quem te machucou).

## Como rodar

- **Skyrim:** o shim declara as magias que ela conhece; `!magia` lista.
- **Mock:** `heal` custa 15 e cura 5; `flames` custa 10 e fere 4; a magia vai até 50 e volta 5 por segundo. Diga
  `!curar` três ou quatro vezes seguidas para ver o `no_magicka`.

Compatível com outros jogos: sim (qualquer jogo que declare `companion.abilities`; o Minecraft não declara — o exemplo
avisa e só segue).
