# Skyrim 02 — Portas e baús

A companheira **Brisa** usa objetos como o jogador: **abre e fecha portas**, **puxa alavancas**, **abre baús** e
**revista corpos** — o `interact` do protocolo 1.9. A resposta do jogo só diz que começou; o fim chega em
`companion.action_finished` com o tipo do objeto, o estado e o motivo de uma falha, e ela fala o resultado.

| Arquivo | Papel |
| --- | --- |
| `Principal/Doorkeeper.cs` | Chama a Brisa e a deixa seguindo você. |
| `Acoes/Assincronas/UseObject.cs` | `[Action("usar-objeto")]`: `InteractAsync(id, alvo)` (vazio = o mais perto à frente dela). |
| `Acoes/Sincronas/OpenDoor.cs` | `[Action("abrir-porta")]`, sem argumentos: a porta do exemplo. |
| `Eventos/player.chat/OnCommand.cs` | `!abrir [id]`, `!bau [id]`, `!revistar <id>`, `!usar`. |
| `Eventos/companion.action_finished/OnObjectUsed.cs` | O fim do `interact`: fala o resultado e conta portas e baús. |
| `Compartilhado/Objects.cs` | Os ids do mock e as frases por `kind`/`state`/`reason`. |

O que mostra:

- `Companions.InteractAsync(id, entityId, position)` e o fim em `companion.action_finished` (`action = "interact"`);
- **saquear = interact no corpo** (`kind = "corpse"`): não existe uma ação de "saque" — o host decide o que é;
- falhas como fala, não como erro (`not_found`, `too_far`, `locked`...), e a regra de controle (`UNAVAILABLE`).

Capacidades: `companion.spawn`, `companion.control` e `companion.interact`.

## Como rodar

- **Skyrim:** passe a referência do objeto (`!abrir 0001A6F4`) ou deixe vazio (`!usar`): ela usa o que estiver à
  frente dela.
- **Mock:** `!abrir` (a porta `mock:door`, em -4 64 3) e `!bau` (o baú `mock:chest`, em 2 64 -3). A ação síncrona
  "abrir-porta" do Studio faz o mesmo sem argumentos. Longe demais, ela responde "Está longe demais."

Lacuna do contrato (fase 8): não há como **listar** portas, baús e veios por perto (o `npc.query` só traz atores) —
por isso o id vem do pedido.

Compatível com outros jogos: sim (o `interact` existe no Minecraft — porta, alçapão, alavanca, baú; só os ids mudam).
