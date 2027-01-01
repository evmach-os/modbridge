# Resident Evil 4 remake em VR: o que falta

Só os itens que ainda não têm solução, ou que ninguém viu no headset. Os 166 que já têm código e os 17 vistos no jogo saíram em 01/01/2027, e estão no histórico do git com a tabela de toda a campanha. O co-op está no
[plano](PLANO-UNIFICADO.md).

### As regras

- **R0**: a que já existe: olhos no personagem, mãos livres, braços da animação nos golpes, escadas e portas.
- **R1, veículo**: olhos em quem está sentado; o que o veículo anda e vira leva a pessoa junto; o balanço da animação não; a cabeça e a mira são dela.
- **R2, peça que prende o corpo**: ação `Jacked`; os braços são os da animação e a vista fica no tronco. `ACTING` já a tem (`get_IsJacked`); falta ver no jogo.
- **R3, arma fixa**: a arma segue a mira da pessoa; as mãos ficam nela.
- **R4, câmera de peça (3, 4, 5)**: a mesma regra do veículo: quem a pessoa controla tem a vista nos olhos do corpo. Se a câmera do jogo mostra algo que os olhos não veriam, ele aparece numa tela, sem tirar a pessoa do VR.
- **R5, botões**: cada botão que o jogo pede tem gesto ou botão.
- **RC, corpo colado nos olhos**: amigo ou acompanhante some, nos dois olhos, enquanto a cabeça da pessoa está dentro do corpo dele. Inimigo que agarra e quem aparece numa cena não somem.
- **R6, cenas**: a escolha da pessoa (em volta ou em tela).
- **R7, telas**: tela grande, com laser.
- **R8, Ashley**: o mesmo código, sem armas.

### Que botão cada coisa pede

Lido do jogo em 01/01/2027, um botão por vez (`share.hid.Command.isDown`; o número do comando é o murmur3 do nome, em UTF-8, com semente `ffffffff`).

| Botão | O que o jogo faz com ele | No headset, com o personagem livre |
| --- | --- | --- |
| A | interagir, terreno, quebrar caixa, golpe final, soltar-se | A, ou o gesto |
| B | agachar, desviar | B, ou abaixar-se |
| X | recarregar | X |
| LB | faca, aparar | gatilho esquerdo |
| RB | correr | L3 |
| L3 | correr, zoom da mira | L3 |
| R3 | ordem para quem acompanha | R3, ou o gesto |
| LT | erguer a arma, ou a lanterna da Ashley | erguer o braço; com a Ashley, fechar a mão |
| RT | atirar, cravar a faca quando agarrado | gatilho direito com a arma na mão, ou o gesto |
| direcional | atalhos | menu segurado e o analógico esquerdo |

Com o corpo preso numa peça, num veículo ou numa câmera de peça, **tudo chega ao jogo como no controle**, e os laterais são LB e RB.

Os avisos na tela (`InteractTriggerKey.calcKeyType`) usam os mesmos: A, B, R3, o gatilho direito e o analógico.

### Falta fazer ou descobrir

| Item | O quê | Situação |
| --- | --- | --- |
| interação com o gatilho (`InputKeyType.Shot`) | O jogo tem esse aviso, e de mãos vazias o gatilho direito não chega a ele | falta achar que peça o usa |
| vr-113, 117, 122 | El Gigante (subir e cravar), Verdugo (chuveiros), Saddler (olho) | falta saber se a câmera deles é a de golpe, em que tudo passa |
| vr-199 | O cabelo granulado de perto | falta comparar com o jogo no monitor |

### Com código, nunca visto no headset

| Item | O quê |
| --- | --- |
| vr-88 a 92 | Ashley sozinha: vista, mãos, lanterna, passar por baixo, agarrada. Até a 1.1.5 a lanterna não subia; o conserto da 1.1.6 não foi visto |
| vr-96 | Arpão acertando o Del Lago (erguer e lançar já foi visto) |
| vr-99 | Jet ski (o mesmo caminho do barco e do vagonete), e frear e pular no vagonete |
| vr-107, 127 a 132, 138, 141 | Guindaste, discos, esferas, senhas, painel, prensa, relógio, manivela e alavanca |
| vr-36, 74, 79, 81, 124 | Armadilha de urso, derrubar escada, correr de algo, esconder-se, aparar a motosserra |
| vr-181, 182, 185 a 188, 190, 192, 193 | Botões no meio da cena, pular cena, avisos da interação, segurar, atalhos |

### Visto no jogo, com o headset simulado

Barco (vr-95), Del Lago pela vista de quem dirige (vr-112), erguer e lançar o arpão (vr-96), enigma da igreja (vr-129) com a câmera de peça do tipo 3, e o
vagonete (vr-99): vista sentada, 60 s de equilíbrio pelo analógico, e tiros.

Fora da lista: os lasers (vr-110) só aceitam comandos da história da Ada, e virar de costas (vr-51) é a própria pessoa virando.

## Onde ficam as peças raras (lido do jogo em 31/12)

Pela árvore de cenas: `Environments/stNN_NNN/gimmick_stNN_NNN`. Vale para o salto de capítulo mais `leva` até o lugar.

| Peça | Ambiente | Lugar |
| --- | --- | --- |
| Jet ski (`GmJetSki`) | st59_900 | -304; 23; -186 |
| Peça em dupla (`GmDoubleInteract`) | st52_202 | 122; 24; 16 |
| Barcos do lago (`GmBoat`) | st46_900 | 286; -8; 134 e 232; -8; 57 |
| Vagonetes (`GmRailCar`) | st55_900 | 448; -33; -314 e outros 35 |

Outros lugares: Del Lago no capítulo 1_3, barco em 232; -8; 57 e chefe (código 4063232) nascendo em 279; -8; -16, a 86 m; canhão em -230; 2; 62, entrando por 50300; vagonete do
capítulo 4_2 em 198; -23; -167, entrando por 55202, com a barreira aos 915 m, os barris aos 1371 m e a chegada aos 2482 m.

**Lições do roteiro:** a ordem da lista de peças muda quando uma área carrega, então não se guarda o número da posição (o vagonete de quem joga vem de
`RailCarManager.getPlayerRailCar`); o inimigo da pessoa simulada só vale depois de anunciado com o tipo certo; o chefe do lago engole quem não dirige em uns 58 s.

## Mods que servem de guia (nunca de dependência)

| Mod | O que se sabe | Serve para |
| --- | --- | --- |
| [REFramework](https://github.com/praydog/REFramework) (MIT) | Já é o nosso guia do sistema de tipos e do segundo olho | Motor e VR |
| [Multiplayer Mod, de claybtv](https://www.nexusmods.com/residentevil42023/mods/6539) | Co-op da campanha para dois. Notícias falam em inimigo que trava, inventário que pausa o jogo do outro e Del Lago instável. Código, licença e o que ele exige: não conferidos, a página recusa leitura automática | Comparar o que é difícil no co-op |
