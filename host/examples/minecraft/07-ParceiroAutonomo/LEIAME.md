# Minecraft 07 — Parceiro autônomo

Um parceiro que **vive a própria rotina**: junta madeira e pedra, faz ferramentas e tochas, vigia à noite, explora de dia e leva para
você o que está faltando. Você chama, ele larga tudo e vem.

## Como usar

1. Abra o exemplo no Studio (galeria de exemplos) e rode com F5, com o jogo aberto.
2. Deixe quieto: em poucos segundos ele escolhe um objetivo. No painel **Planos**, a linha **Agora** mostra o que ele faz, por quê e o próximo passo.
3. Peça algo no meio (chat, voz ou clique): ele larga na hora, atende, fica um minuto com você e volta ao que fazia, se ainda fizer sentido.

| Diga | O que acontece |
| --- | --- |
| `fica comigo` · `me segue` | Fica com você até o "pode ir" |
| `pode ir` · `faz o que quiser` | Volta a agir sozinho |
| `para` | Larga o que faz e espera o "pode ir" |
| `não mexe aqui` · `!proteger 20` | Não quebra nada em volta de onde você está |
| `pode mexer aqui` | Tira a proteção |
| `depois me traz ferro` | Vira uma promessa: vem antes das coisas dele (precisa da IA) |

## Este projeto não tem código

Ele **usa** o nativo **Parceiro com IA** (`"nativeRef"` no `modbridge.project.json`) com a opção **Iniciativa** em `autônomo`. Tudo se
ajusta em **Opções**: objetivo, distância, quanto tempo fica com você. Para mexer no código, use **Tornar seu**; a decisão está em
`Compartilhado/PartnerAutonomy.cs` e o que ele não pode quebrar, em `Compartilhado/PartnerGuard.cs`.

## Limites

- Vai até 64 m de você. Com pouca vida ou sem arma, não vai atrás de ferro, carvão nem caverna.
- Não quebra material de construção, nem nada perto de um lugar marcado (`!marcar casa`) ou protegido. O jogo não diz quem pôs cada
  bloco: **proteja o que não quer perder** e teste primeiro num mundo separado.
- Com outros jogadores no mundo, fica desligado (há uma opção para ligar).
- Precisa do ModBridge no jogo. **Sem a IA ele funciona**, só não conversa, não desempata e não cria objetivos novos.

Compatível com outros jogos: sim, com ressalvas (a rotina é genérica, mas as tarefas de madeira, pedra e tochas são do Minecraft; para o
Skyrim, use o `skyrim/07-CompanheiraAutonoma`).
