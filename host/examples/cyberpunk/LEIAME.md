# Exemplos — Cyberpunk 2077

O mod lê o jogador e os NPCs, e os scripts já criam e comandam personagens. O que cada capacidade faz:
[modbridge-conectores/conectores/cyberpunk2077/README.md](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/cyberpunk2077/README.md#capacidades).

| Exemplo | O que mostra |
| --- | --- |
| [`01-ParceiraDeRua`](01-ParceiraDeRua) | A Judy aparece, cumprimenta e segue o jogador |
| [`02-MeusGestosNoVr`](02-MeusGestosNoVr) | No VR: desliga um gesto do jogo, troca a ação de outro e cria lugares no corpo |

## Exemplos de `geral/`

| Exemplo | No Cyberpunk |
| --- | --- |
| `01-OlaMundo` | Sim |
| `06-GuardaPatrulha` | Sim, com um tipo do Cyberpunk (`Character.Judy`) |
| `08-ArenaDeOndas` | Em parte: cria e manda atacar, com um tipo que luta (ex.: `Character.tyger_claws_gangster1_ranged1_nue_wa`); sem `events.entity`, não sabe quem morreu |
| `09-GestosNoVr` | Sim, com o VR ligado |
| `10-RegrasNoVr` | Sim, com o VR ligado: o gesto sai no log; sem `companion.*`, não há a quem chamar |
| `02-DiaENoite`, `03-OuvirSons`, `04-CompanheiroAmigo`, `05-ContadorDeQuedas`, `07-AssistenteDeColeta` | Ainda não: faltam `world.time`, `perception.hearing`, `companion.*` e `events.entity` |

## Ideias

- **Netrunner parceiro**: companheiro que segue e reage a tiroteios.
- **Patrulha**: personagens que andam por uma quadra e notam o jogador.
