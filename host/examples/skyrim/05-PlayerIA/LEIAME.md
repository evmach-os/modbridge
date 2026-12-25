# Skyrim 05 — Player IA

O **próprio jogador** explorando sozinho (proposta PLAYER-IA), só com o que o contrato oferece no Skyrim: `player.*`
e o **`activate`** do protocolo 1.9. Ele percorre os **pontos de interesse**, **abre** as portas e os baús de cada um,
**bebe poção** com a vida baixa e **revida**. A IA local escolhe o próximo ponto (prefere os menos visitados) e
atende pedidos no chat ("ia, vai ao bau"); sem o motor, a regra simples segue a volta. Versão sem IA: `05-AcaoReacao`.

| Arquivo | Papel |
| --- | --- |
| `Principal/Explorer.cs` | A utilidade, a cada 1 s: poção, próximo ponto (`PathAsync`), acorda a IA a cada 30 s. |
| `Cerebros/PlayerMind.cs` | `[Brain("jogador")]`: `ir_ao_ponto` + as ferramentas do jogador (`GameToolset.ForPlayer`, inclusive `ativar`). |
| `Eventos/player.task_finished/OnTaskFinished.cs` | Chegou ao ponto → `ActivateAsync`; fim do activate → libera a volta. |
| `Eventos/entity.damaged/OnHurt.cs` | Apanhou → revida. |
| `Acoes/Sincronas/ShowStatus.cs` | `[Action("status")]`: o ponto atual e as visitas. |
| `Compartilhado/Hero.cs` | Os pontos de interesse (editáveis), a escolha da IA e a memória das visitas (`ctx.Memory("Jogador")`). |

O que mostra:

- o Player IA com **só** `player.*` + `activate`: a IA decide, a utilidade age (ele pensa enquanto anda);
- `GameToolset.ForPlayer` já traz a ferramenta `ativar` (capacidade `player.autopilot`);
- memória por personagem: no Skyrim, o "mundo" da memória é o personagem (o GUID do co-save).

Lacuna do contrato (fase 8): não há como **listar** portas, baús e veios por perto — os pontos de interesse ficam
numa lista editável (`Hero.Points`). Também não há "minerar um veio", "forjar", "destrancar" nem "acender tocha" para
o jogador.

Capacidades: `player.query` e `player.autopilot`; `player.attack` e `events.entity` (revide) são opcionais.

## Como rodar

- Abra o `EvMachMotorLLM.exe` (ver [docs/IA.md](../../../../docs/IA.md)); sem ele, roda do mesmo jeito.
- **Skyrim:** troque `Hero.Points` pelas posições e referências do seu save.
- **Mock:** os pontos de fábrica são a porta (`mock:door`), o baú (`mock:chest`) e uma praça.

Compatível com outros jogos: sim (só `player.*` + `activate`; os pontos de interesse são do mock — troque pelos do
jogo).
