# Skyrim 07 — Companheira autônoma

Uma companheira que **não espera ordens**: cura você quando a vida cai, revista os corpos depois da luta, abre baús sem dono, vigia à
noite, senta para descansar na cidade e comenta o lugar. Você chama, ela larga tudo e vem.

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

- Só mexe em baú que **o jogo diz que não tem dono**. Se o jogo não informar, ela não abre.
- Não compra, não conversa com NPCs e não começa briga sozinha.
- Passeia só quando você está parado há um minuto, e no máximo a 20 m.
- Comentar o lugar e olhar a sua tela precisam da IA; o resto funciona sem ela.

Compatível com outros jogos: sim, com ressalvas (a rotina é genérica, mas cura, corpos e baús com dono são do Skyrim; para o Minecraft,
use o `minecraft/07-ParceiroAutonomo`).
