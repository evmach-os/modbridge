# Skyrim 04 — Companheira de aventura

A companheira **Brisa** completa — só com as primitivas do protocolo 1.9 (`wait`, `interact`, `use_ability`,
`appearance` e a regra de controle): segue, **espera** e **acampa**, **abre portas e baús**, **revista os corpos**
depois da luta, **cura** você e **troca de aparência**. E respeita o jogo: numa cena, num diálogo ou caída, ela não
recebe ordens — o script espera o `companion.control_restored`, reaplica o modo e **retoma** o objeto que ela ia usar.

| Arquivo | Papel |
| --- | --- |
| `Conexoes/AdventureLink.cs` | Chama/reencontra a Brisa ao conectar (lendo `extra["control"]`) e a dispensa no fim. |
| `Principal/AdventureLoop.cs` | A cada 0,5 s: confere o estado do controle (se um evento se perdeu) e solta os comentários guardados. |
| `Compartilhado/Aventura.cs` | Modo, "o jogo segura", tarefa a retomar, luta e a fila de comentários (combate antes de comentário). |
| `Eventos/companion.control_released/` | O jogo pegou a Brisa: anota a causa e espera. |
| `Eventos/companion.control_restored/` | O jogo soltou: reaplica o modo e retoma a tarefa interrompida. |
| `Eventos/companion.downed/` | Ela caiu: conta as quedas (o jogo a levanta sozinho). |
| `Eventos/entity.died/` | Um inimigo caiu: revista o corpo (saquear = `interact` no corpo) e comenta depois da luta. |
| `Eventos/companion.action_finished/` | O fim do `interact`/`use_ability`; `interrupted` guarda o alvo para retomar. |
| `Eventos/player.chat/OnCommand.cs` | `!segue`, `!espera`, `!acampa`, `!abrir`, `!bau`, `!revistar`, `!curar`, `!aparencia`, `!saque`. |
| `Acoes/Assincronas/UseObject.cs` | `[Action("usar-objeto")]`: o `interact` (com o jogo segurando, guarda para depois). |
| `Acoes/Sincronas/NextLook.cs` | `[Action("proxima-aparencia")]`: a próxima de `params["avatars"]`. |

O que mostra:

- a **regra de controle** pelas duas vias (eventos + `extra["control"]`), idempotente, sem brigar com o jogo;
- **retomar** depois de um `interrupted` (a ordem anterior não volta sozinha: quem decide é o host);
- **combate antes de comentário**: o que ela diria no meio da luta fica guardado e sai na calma.

Capacidades: `companion.spawn`, `companion.control`, `companion.interact`, `companion.abilities`,
`companion.appearance`, `events.companion` e `events.entity`.

## Como rodar

- **Skyrim:** com o shim da fase 8. Troque `DismissOnStop` para `false` (em `AdventureLink.cs`) se quiser que ela
  fique com você ao parar o projeto.
- **Mock:** `!bau`, e logo depois `/mb scene 2000`: o `interact` termina `interrupted`, a Brisa espera a cena e abre o
  baú quando o jogo solta. `/mb downed` derruba ela por 2 s. `!aparencia` passa por `default`, `red` e `blue`.

Compatível com outros jogos: sim (só usa as primitivas genéricas do protocolo 1.9; no Minecraft a queda vem junto com
o "desligado" e não há habilidades — o `!curar` só avisa).
