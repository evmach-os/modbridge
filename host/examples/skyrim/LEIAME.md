# Exemplos — Skyrim (SE/AE)

**Situação: fase 8 (em andamento).** O shim do Skyrim (SKSE + Papyrus, [PLANO-SKYRIM](../../../docs/propostas/PLANO-SKYRIM.md))
fala o protocolo 1.9 (CONTRACTS §22): a companheira humana — `wait` (esperar/acampar), `interact` (porta, alavanca,
baú, corpo), `use_ability` (feitiço, grito, poção), `appearance` — a **regra de controle** (cena, diálogo e queda
seguram a companheira: `companion.control_released`/`control_restored`) e os eventos `dialogue.line`,
`quest.updated` e `location.changed`. Para o jogador, `player.*` e o `activate`.

**Todos os exemplos rodam contra o `mock`**, que simula a §22.7: a porta `mock:door` e o baú `mock:chest`, as
habilidades `heal` e `flames` (com magia), as aparências `default`/`red`/`blue` e os comandos de teste no chat
`/mb dialogue <texto>`, `/mb quest <id> <etapa>`, `/mb location <id> <tipo>`, `/mb downed` e `/mb scene <ms>`.

| Exemplo | Nível | Mostra |
| --- | --- | --- |
| `01-EsperarEAcampar` | simples | `wait` parada e com sandbox (acampar), `follow`, e reaplicar o modo quando o jogo solta |
| `02-PortasEBaus` | simples | `interact` (porta, baú, corpo) e o fim em `companion.action_finished` (`kind`, `state`, `reason`) |
| `03-MagiaDeCura` | simples | `use_ability` com o jogador como alvo (curar), fogo em quem te atacou, a magia em `parameters` |
| `04-CompanheiraDeAventura` | complexo | tudo junto + regra de controle pelas duas vias, retomar o `interrupted`, combate antes de comentário |
| `05-AcaoReacao` (+ `05-PlayerIA`) | em duas versões | reflexos do jogador sem IA (`activate`, poção, revide) / o "Player IA" que explora sozinho |
| `06-MemoriaDaCompanheira` (+ `...IA`) | em duas versões | memória por **personagem**: lugares, missões e escolhas; sem IA / conversando com a IA |
| `07-CompanheiraAutonoma` | pronto para usar | o nativo com a Iniciativa em `autônomo`: age sozinha e larga tudo quando você chama |

## O nativo "Companheira com IA / sem IA"

Os nativos **Parceiro com IA** e **Parceiro sem IA** (`host/nativos/`) são multi-jogo: no Skyrim (ou com a opção
"jogo" = skyrim) eles viram a **companheira** — mesmas memória, planos, níveis 1–4 e aprendizado; habilidades,
receitas (`Planos/skyrim/`), comandos e ferramentas do Skyrim (ver o LEIAME dos nativos).

## Lacunas do contrato (fase 8)

O que o protocolo 1.9 ainda não cobre — sem ação nova inventada; nos nativos, só aparece se o shim declarar:

- **listar objetos por perto** (portas, baús, veios; o `npc.query` só traz atores) — os exemplos recebem o id;
- **minerar um veio** (o `interact` não tem `kind` "ore_vein" nem diz o que rendeu);
- **forjar** numa estação (o `craft` não escolhe a estação);
- **abrir fechadura** e **acender tocha** (viram habilidades `unlock`/`torch` em `companion.abilities`, se o shim declarar).
