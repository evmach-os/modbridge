# Dark Souls III — como jogar com o ModBridge

Funciona com a versão **1.15.2** da Steam. Numa versão desconhecida nada liga, o jogo abre normalmente e o motivo aparece na tela Jogar.

> **Só offline.** Mods no online podem banir a conta. Com o mod instalado, o ModBridge fecha a internet para o jogo: sem mensagens,
> invasões e invocações. O jogo começa direto no modo offline, sem o acordo do serviço online; se ele aparecer, recuse. Para voltar ao online, **remova o mod**.
>
> **O save é separado.** Com o mod, o jogo usa `saves\darksouls3` na [pasta de dados](../../COMO-RODAR.md#pacote-pronto-modbridgeexe-e-modo-portátil) do
> ModBridge: `dados` ao lado do programa ou `%ProgramData%\Evmach\ModBridge`, a que você escolheu. Na primeira vez, essa pasta recebe uma cópia dos
> seus saves; depois disso, o que você faz com o mod não aparece no save normal, nem o contrário. Nunca copie um save de lá para o jogo
> online: almas, itens ou chefes alterados podem banir a conta. Se o mod não conseguir separar os saves, ele não liga: a tela **Jogar**
> diz o motivo, e o jogo abre offline com o seu save normal.

## Instalar e jogar

1. No ModBridge, abra **Jogar** e escolha **Dark Souls III**.
2. Aperte **Instalar e jogar** e confirme o aviso do offline.
3. Em **Tela**, escolha "Cheia, sem bordas". Para usar a tela como no menu do jogo, deixe nele o modo em **janela**.

A mesma tela repara, atualiza e remove. Remover tira só o que o ModBridge pôs: o jogo volta ao seu save normal, e os saves do mod e as escolhas
de imagem ficam guardados.

## Imagem

As escolhas ficam na tela **Jogar** e valem na hora, mesmo com o jogo aberto; só a resolução do jogo espera ele abrir de novo.

| Opção | O que faz |
| --- | --- |
| Tela | "Cheia, sem bordas": o jogo abre na resolução do monitor, e a do Windows não muda. A tela cheia exclusiva do jogo fica fechada |
| DLSS | O jogo desenha menor, e a NVIDIA amplia. **DLAA** mantém a resolução e deixa a imagem mais limpa. Pede uma placa RTX |
| Nitidez | Realça os detalhes depois do DLSS, sem mexer no HUD. O padrão é 30% |
| Quadros gerados | Um a mais para cada um do jogo, que para em 60 por segundo. **NVIDIA** pede uma RTX 40 ou mais nova; **Reprojeção** é do ModBridge, serve a qualquer placa e não atrasa; **XeSS**, da Intel, também, erra menos em volta do que se mexe e atrasa meio intervalo |
| Baixa latência | O jogo lê os comandos mais tarde, e eles aparecem mais cedo. Ajuda quando a placa está no limite. "Automática" liga com os quadros gerados |

Com "Cheia, sem bordas", o ModBridge escolhe a resolução do jogo quando ele abre: a do monitor ou, com o DLSS ampliando, a mais próxima do
que o modo pede (num monitor 2560x1440, Qualidade desenha em 1680x945). Mudou a tela ou o DLSS com o jogo aberto? Abra-o de novo para a
resolução acompanhar. O que estava no menu do jogo volta quando você desliga a opção.

Sem ela, que resolução escolher no jogo, com o DLSS ligado:

| Monitor | DLAA | Qualidade | Desempenho |
| --- | --- | --- | --- |
| 1920x1080 | 1920x1080 | 1280x720 | 960x540 (o jogo não oferece) |
| 2560x1440 | 2560x1440 | 1706x960 (o jogo não oferece; use 1920x1080 com DLAA ou 1280x720 em Desempenho) | 1280x720 |
| 3840x2160 | 3840x2160 | 2560x1440 | 1920x1080 |

**Arquivos do DLSS.** O jogo não os traz, e eles são da NVIDIA: não vêm com o ModBridge. O botão **Baixar**, na linha do DLSS, traz o arquivo do endereço dela,
depois de você aceitar a licença. **Já tenho em outro jogo** copia os de outro jogo seu que tenha DLSS, sem mudar nada nele. Sem eles, a
Reprojeção e a baixa latência funcionam.

**Arquivos do XeSS.** O mesmo, com a Intel: o botão **Baixar** fica logo abaixo de Quadros gerados, e o XeSS entra na lista depois. Enquanto ele gera, a baixa latência
é a da Intel, sozinha. Até os arquivos chegarem, a Reprojeção faz os quadros.

Os quadros gerados e o DLSS aparecem só em janela ou sem bordas, nunca na tela cheia exclusiva do jogo. Nela, o ModBridge
os deixa parados, e o HUD continua onde sempre esteve.

Enquanto a imagem na tela sai do DLSS, o ModBridge deixa de fora a suavização de bordas do jogo, que briga com a dele. Se o DLSS parar (tela
cheia exclusiva, placa sem DLSS), a do jogo volta sozinha, na hora. O menu de opções do jogo continua com a sua escolha.

## Jogar com amigos

Cada um no próprio computador, com o próprio jogo e o próprio save, na mesma rede ou por VPN. A sala é do ModBridge e **não usa os
servidores do jogo**: não precisa de brasa nem de sinal de invocação, e o jogo continua offline. Todos precisam da mesma versão.

1. Um abre a sala em **Jogar com amigos**, com o jogo aberto ou fechado, e manda o convite ou o link. Os outros o abrem, e quem abriu a sala aceita cada um.
2. Cada um abre o jogo pelo ModBridge, em qualquer ordem. Quando o host e um amigo carregam o personagem, a partida começa sozinha.
3. Encontrem-se na mesma área do jogo.

**O que é de todos**

- Ver o amigo andar, correr, rolar, defender, dar parry, golpear, atirar com o arco e usar magia, e falar com ele por voz ou texto.
- Os inimigos veem e atacam o amigo como atacam você, mesmo longe de você, e as emboscadas acordam quando ele chega.
- As almas dos inimigos, para quem lutou.
- Itens e almas de chefe, itens-chave e o que está no chão ou em baú: **um para cada jogador**.
- A vida dos inimigos e dos chefes: o golpe de qualquer um vale para todos.
- Chefes derrotados, fogueiras acesas, portas e escadas abertas com a sala aberta: ficam no save de cada um. Antes da primeira
  mudança, o ModBridge guarda uma cópia do seu save. Dá para desligar na tela da sala.

**O que é de cada um**: nível, frascos, missões, conversas e o que um inimigo comum deixa cair (cada jogo sorteia o seu).

**Bom saber**

- O amigo aparece com o rosto, o corpo e a roupa que criou, e a roupa muda quando ele troca. Se algo impedir, ele aparece como um
  cavaleiro. Uma arma ou armadura que o seu jogo não tem (de um mod ou de uma expansão) não aparece.
- Se o jogo fechar ao criar o corpo do amigo, na vez seguinte ele vem como cavaleiro, e na outra o ModBridge tenta de novo.
- Quem abriu a sala é dono dos inimigos: um inimigo tranquilo no mundo dele fica tranquilo no dos amigos, e o que ele já derrotou cai também no
  jogo de quem chega, sem dar almas.
- Só você começa um chefe ou atravessa uma névoa no seu mundo: um amigo andando ali não faz isso por você.
- Se um amigo derrotar um chefe **longe de você**, a derrota passa a valer no seu mundo. O jogo entrega os itens do chefe (a alma
  dele e o que abre o caminho, como a Espada Serpentina), mas não as almas da luta. A conquista da Steam desse chefe pode sair
  também. Se quer vencer cada chefe você mesmo, desligue "Dividir chefes e lugares de descanso" antes.
- Se esse chefe já estava carregado no seu jogo, **descanse numa fogueira**: ele some, e as almas da vitória vêm.
- Uma porta que o amigo abriu aparece aberta quando a área recarrega: **saia para o menu e continue**. Descansar não basta.
- O jogo não abre duas vezes no mesmo computador: cada pessoa precisa do seu.
- **Quem morre espera**: a câmera passa a acompanhar um amigo. Você volta quando alguém vivo sentar numa fogueira, ao lado dela, ou, se todos
  morrerem, na fogueira de quem abriu a sala. Com mais de um amigo, **A** (ou **Tab**) troca de quem você assiste, e o analógico direito
  gira a câmera. Suas almas ficam onde você morreu, como sempre. Se o amigo sair da sala, você volta como no jogo.
- O amigo só aparece até uns 90 metros de onde você morreu: mais longe, a câmera segue o caminho dele sem mostrá-lo; em outra área, volta para
  o seu corpo.
- Dois personagens seus com o mesmo nome e a mesma classe contam como o mesmo save.
- Elevadores e alavancas que vão e voltam não são divididos.

## Mods

Sessão: `darksouls3-1`, com uma partida aberta. O que os scripts podem fazer está na
[tabela de capacidades](https://github.com/evmach-os/modbridge-conectores/blob/main/conectores/darksouls3/README.md#capacidades). Exemplos prontos:
[host/examples/darksouls3](../../../host/examples/darksouls3/LEIAME.md).

| Item | Valor |
| --- | --- |
| Título da janela | `DARK SOULS III` |
| Processo | `DarkSoulsIII` |
| Eixo vertical | Y |
| Parâmetros que dá para mudar | `health`, `focus` e `souls` |

O input virtual e a captura do bridge funcionam como em qualquer jogo: [COMO-RODAR.md §15](../../COMO-RODAR.md#15-jogos-sem-shim-input-e-captura).

## Problemas comuns

Se você mudou o ModBridge de lugar, abra o jogo por ele uma vez: é assim que o jogo fica sabendo da pasta nova. Se a pasta antiga ainda
existir, os saves vão junto.

| O que aparece | O que fazer |
| --- | --- |
| "Já existe dinput8.dll" | Outro mod usa esse arquivo (o Mod Engine, por exemplo). Remova-o; o ModBridge não troca arquivo dos outros |
| O DLSS não liga | Ele só aparece na tela Jogar com uma placa RTX. Se houver o botão **Baixar** na linha dele, falta o arquivo |
| Nada muda na imagem | O jogo está em tela cheia. Escolha "Cheia, sem bordas" e abra-o de novo |
| O HUD ou os avisos não aparecem | Escolha "Cheia, sem bordas" e abra o jogo de novo. Se continuar, o registro (caminho na linha abaixo) diz o motivo |
| O mod não ligou | O motivo aparece na tela Jogar. O registro completo fica em `darksouls3\modbridge-darksouls3.log`, na pasta de dados |
