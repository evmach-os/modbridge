# Skyrim 01 — Esperar e acampar

A companheira **Brisa** segue você e obedece a três ordens: **esperar parada**, **acampar** (passear à toa por perto
e usar os móveis — o *sandbox* do Skyrim) e **voltar a seguir**. É o `wait` do protocolo 1.9: o jogo só executa, quem
decide quando esperar ou acampar é o host.

| Arquivo | Papel |
| --- | --- |
| `Principal/WaitAndCamp.cs` | Chama a Brisa, aplica o modo salvo e, quando o jogo solta o corpo dela, **reaplica** o modo. |
| `Eventos/player.chat/OnCommand.cs` | `!segue`, `!espera`, `!acampa [raio]`. |
| `Compartilhado/Brisa.cs` | Chamar/reencontrar a companheira, falar sem lançar, dispensar no fim. |

O que mostra:

- `Companions.WaitAsync(id, sandbox, radiusM)` (responde na hora com `data.mode` = `stay`/`sandbox`; vale até outra
  ordem) e `FollowAsync` para voltar;
- a **regra de controle** (CONTRACTS §22.5): numa cena, num diálogo ou caída, o jogo segura a companheira
  (`extra["control"] = "game"`) e responde `UNAVAILABLE` (`ModBridgeUnavailableException`) — o script não briga,
  espera e reaplica o modo quando o jogo solta (a ordem anterior **não** volta sozinha);
- o modo e o raio no `ctx.State` (sobrevivem ao hot reload).

Capacidades: `companion.spawn` e `companion.control`.

## Como rodar

- **Skyrim (SE/AE):** com o shim do Skyrim (fase 8), rode o projeto com a sessão `skyrim-1`. A Brisa é uma seguidora
  de verdade; `!acampa` numa estalagem faz ela sentar, comer e conversar.
- **Mock:** roda igual (`--mock`). `/mb dialogue Olá` no chat segura a Brisa por 1 s (veja o log: o modo volta
  sozinho); `/mb scene 3000` segura por 3 s.

Experimente: `!acampa 4`, depois `/mb scene 2000`, e veja a Brisa voltar a acampar quando a cena acaba.

Compatível com outros jogos: sim (só usa `wait`, `follow` e a regra de controle do protocolo 1.9; no Minecraft o
sandbox é um passeio em volta do ponto).
