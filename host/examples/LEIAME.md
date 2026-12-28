# Exemplos de projetos do ModBridge

Cada pasta de exemplo é um **projeto completo** (tem `modbridge.project.json` e as pastas padrão:
`Principal/`, `Eventos/<tipo>/`, `Acoes/Sincronas/`, `Acoes/Assincronas/`, `Cerebros/`, `Conexoes/`,
`Compartilhado/`) com um `LEIAME.md` próprio. Abra no [Studio](../../docs/STUDIO.md) pela galeria de exemplos (ele abre uma **cópia**; o
original nunca é alterado) ou rode direto:

```powershell
dotnet run --project host/src/ModBridge.Host -- --project host/examples/geral/01-OlaMundo
```

## Organização

```
host/examples/
├── geral/          API genérica: rodam em QUALQUER jogo com as capacidades usadas, e no mock
│   ├── 01-OlaMundo ... 05-ContadorDeQuedas      simples (uma pasta/um conceito cada)
│   ├── 06-GuardaPatrulha ... 08-ArenaDeOndas    complexos (várias pastas juntas)
│   └── 09-GestosNoVr, 10-RegrasNoVr             simples (gestos com a mão no VR; o mock simula o jogador)
├── linguagens/     os mesmos conceitos em Lua e em TypeScript (cada número tem as duas versões)
├── midia/          ferramentas de mídia do bridge (prints, clipes de áudio, replay) — ver docs/MIDIA.md
├── ia/             IA local (motor-llm): visão, conversa, decisões tipadas, cérebros — ver docs/IA.md
│   ├── 01-OQueEstouVendo ... 03-ReacaoAoPerigo  simples
│   └── 04-CompanheiroComCerebro, 05-ConselhoDeIAs   complexos (cérebros)
├── minecraft/      específicos do Minecraft (tipos de entidade, animações, números e regras do jogo)
│   ├── 01-Movimentacao ... 03-PensarEReagir     simples
│   ├── 04-SegundoPlayer                         complexo
│   ├── 05-AcaoReacao (+ 05-PlayerIA)            em duas versões: reflexos do jogador sem IA / o "Player IA" que joga sozinho
│   └── 06-MemoriaDoParceiro (+ ...IA)           complexo em duas versões: memória sem IA / com IA
├── skyrim/         específicos do Skyrim (protocolo 1.9: esperar, portas e baús, magias, regra de controle, missões)
│   ├── 01-EsperarEAcampar ... 03-MagiaDeCura    simples
│   ├── 04-CompanheiraDeAventura                 complexo
│   ├── 05-AcaoReacao (+ 05-PlayerIA)            em duas versões: reflexos do jogador sem IA / o "Player IA" que explora
│   └── 06-MemoriaDaCompanheira (+ ...IA)        em duas versões: memória por personagem sem IA / com IA
├── vrchat/         específicos do VRChat (OSC: movimento, chatbox, parâmetros do avatar) — ver docs/jogos/vrchat
│   ├── 01-Movimentacao ... 04-GuiaVirtual       simples
│   ├── 05-AssistenteDeAvatar (+ 05-PlayerIA)    em duas versões: estados sem IA / o "Player IA" anfitrião social
│   └── 06-MemoriaDoAvatar (+ ...IA)             em duas versões: memória sem IA / com IA
├── bg3/            só o LEIAME por enquanto (shim na fase 9)
├── witcher3/       só o LEIAME por enquanto (shim na fase 10)
├── cyberpunk/      específicos do Cyberpunk 2077
│   ├── 01-ParceiraDeRua                         simples (uma personagem do jogo que segue o jogador)
│   └── 02-MeusGestosNoVr                        simples (desliga, troca e cria gestos das mãos)
└── darksouls3/     pensados para o Dark Souls III
    └── 01-PlacarDeBatalha ... 03-PontoDeRetorno simples (eventos com estado, reação à vida baixa, teleporte)
```

- **`geral/`** — usam só o SDK genérico, conferem as capacidades e degradam com aviso. Rodam contra o `mock`
  sem nenhuma mudança e passam a rodar num jogo assim que o shim dele declarar as capacidades. Comece por aqui.
- **`midia/`** — usam as ferramentas de mídia do bridge (valem em qualquer jogo, mesmo sem shim); detalhes em
  [docs/MIDIA.md](../../docs/MIDIA.md).
- **`ia/`** — usam a **IA local** do motor-llm (`ctx.Ai()`, cérebros em `Cerebros/`); cada um tem a seção `ai` no
  manifesto (perfis `visao` e `rapido`). O motor é **opcional**: sem ele, os exemplos degradam (frase pronta, regra
  simples, `Fallback` do cérebro) e rodam igual. Detalhes em [docs/IA.md](../../docs/IA.md).
- **`<jogo>/`** (`minecraft/`, `skyrim/`, `vrchat/`...) — exemplos pensados para um jogo: usam IDs do jogo
  (`minecraft:villager`), nomes de animação, extras de `world.spawn`, números (alcance de golpe, duração do dia) e
  regras (lados cliente/servidor, permissões no multiplayer). Continuam usando **só a API do SDK** — nada fala direto com o jogo — e também
  rodam contra o `mock` sem lançar erros (o que for do jogo só não tem efeito).

## Em quais jogos aparece

A galeria filtra por jogo. Um exemplo de `<jogo>/` aparece no jogo dele. Um de `geral/`, `linguagens/`, `midia/` ou `ia/`
aparece em todos, a menos que o manifesto diga em quais funciona: `"games": ["minecraft", "skyrim"]`. Quando um jogo ganhar
uma capacidade que o exemplo exige, acrescente o jogo ali.

## O marcador "compatível"

Todo exemplo de uma pasta de jogo termina o `LEIAME.md` com uma linha:

```
Compatível com outros jogos: sim (motivo)
Compatível com outros jogos: não (motivo)
```

- **sim** — só depende da API genérica (às vezes com números do jogo fáceis de ajustar); deve funcionar em outro
  jogo que tenha as capacidades usadas, talvez com "ressalvas" descritas no motivo.
- **não** — depende de algo que só existe naquele jogo (um tipo de entidade, um extra, uma regra); o motivo diz
  o que trocar para portar.

Os exemplos de `geral/` são compatíveis por definição e não levam o marcador (nem os de `midia/`, que não são de um jogo).
Os de `ia/` levam: dizem se o pedido e as ações servem a outros jogos.

## IA local (`ia/`)

| Exemplo | Nível | Mostra |
| --- | --- | --- |
| `01-OQueEstouVendo` | simples (visão) | ação `descrever-tela`: print + prompt + system + contexto em uma linha; resultado no log e no chat |
| `02-NpcQueConversa` | simples (NPC) | `player.chat` perto de um NPC → o NPC responde (conversa nomeada por NPC, perfil `rapido` com reserva) e lembra de quem falou: memória por NPC (`ctx.Memory`), `WithMemory`, opinião pela ferramenta `opiniao` |
| `03-ReacaoAoPerigo` | simples (reação) | `entity.damaged` no jogador → `DecideOrDefaultAsync<Reacao>` (Fugir/Lutar/Ignorar) e reage |
| `04-CompanheiroComCerebro` | complexo (companheiro) | `Cerebros/Lia.cs`: `Brain` com `GameToolset.ForCompanion` + ferramentas de memória, a memória da Lia no `Perceive` (combinados, lugares), print a cada ciclo, `WakeOn` chat/interação, conversa, `Fallback` |
| `05-ConselhoDeIAs` | complexo (ação-reação do jogador) | `Brain<Plano>` com `Vote("visao", "rapido")`, em `DryRun` até a ação `assumir-controle` |

Para rodar com IA, abra o `MotorLLM.exe` antes (ver [docs/IA.md](../../docs/IA.md)); sem ele, rodam do mesmo jeito.

## Testes

`host/tests/ModBridge.IntegrationTests` descobre os projetos de `geral/` e das pastas de jogo sem suíte própria
(hoje `minecraft/` e `skyrim/` — os do Skyrim rodam contra o mock, que simula a §22.7 dos CONTRACTS): cada um precisa compilar sem erros e rodar alguns segundos contra o `mock` sem nenhum erro
de script (`ProjectModeUnitTests`, `ProjectHostTests`). Um exemplo novo entra nos testes sozinho — acrescente-o
também à lista `TestUtil.ExampleProjectNames`. `midia/` e `vrchat/` têm testes próprios (`MediaToolsTests`,
`EntityParametersTests`), e `ia/` também (`Ai/ExamplesAiTests`: compila, confere o manifesto e roda cada exemplo
contra o `mock` **sem** o motor-llm e **com** o `FakeMotor`); uma pasta de grupo nova precisa entrar nas listas de
`TestUtil` (o teste de organização avisa).
