# Skyrim 06 — Memória da companheira (sem IA)

A companheira **Brisa** lembra da aventura **deste personagem**: os **lugares** por onde vocês passaram
(`location.changed`), as **missões** (`quest.updated`) e as **escolhas** nos diálogos (`dialogue.line`). No Skyrim, a
memória "do mundo" é a do **personagem** (o id da sessão é o GUID gravado no co-save): outro personagem começa do
zero, mas a memória **global** continua (quantos personagens ela já acompanhou). Ela comenta o que muda — **depois da
luta** — e conta o que lembra. A versão com IA é a `06-MemoriaDaCompanheiraIA`.

| Arquivo | Papel |
| --- | --- |
| `Compartilhado/Chronicle.cs` | A memória: fatos "locais" e "missoes", lembranças do lugar novo, da missão e da escolha. |
| `Compartilhado/Companion.cs` | A fala e o comentário que espera a luta acabar (combate antes de comentário). |
| `Conexoes/MemoryLink.cs` | Chama a Brisa e conta personagens na memória global. |
| `Principal/Storyteller.cs` | Solta os comentários guardados e volta a seguir quando o jogo solta a Brisa. |
| `Eventos/location.changed/`, `quest.updated/`, `dialogue.line/` | Os eventos do protocolo 1.9 → memória. |
| `Eventos/player.chat/OnCommand.cs` | `!missoes`, `!locais`, `!lembra [palavra]`, `!luta`. |
| `Acoes/Sincronas/Recall.cs`, `Acoes/Assincronas/Summary.cs` | `lembrar` e `resumo`. |

Capacidades: `events.location`, `events.quest`, `events.dialogue` (a memória); `companion.spawn` +
`companion.control` (a Brisa falar e seguir).

## Como rodar

- **Skyrim:** com o shim da fase 8, carregue um save; troque de personagem e veja a memória do mundo começar vazia.
- **Mock:** `/mb location mock:inn interior`, `/mb quest mock:q 0` (começou), `/mb quest mock:q 100` (terminou),
  `/mb dialogue Eu te ajudo`. Diga `!luta` antes de um `/mb quest ...` e o comentário espera 8 s.

Compatível com outros jogos: sim (qualquer jogo que mande `location.changed`/`quest.updated`/`dialogue.line`; o
Minecraft ainda não manda — a memória fica vazia e ela só segue).
