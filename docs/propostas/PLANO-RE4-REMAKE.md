# Plano — Resident Evil 4 (remake, 2023): monitor, VR e mods

> Aprovado em 2026-12-28, em implementação. **(hipótese)** = ainda precisa ser provado no jogo.
> O jogo de 2005 tem plano próprio: [PLANO-RE4-2005.md](PLANO-RE4-2005.md).

## Resumo

- **Dá para fazer, e o caminho é parecido com o do Cyberpunk.** É DirectX 12, 64 bits, e o motor (RE Engine) tem um sistema de tipos
  consultável pelo nome, como o do Cyberpunk.
- **O maior risco é o 3D dos dois olhos**, e por isso ele é provado antes de qualquer gesto.
- **Os comandos** vêm do Cyberpunk na base e do RE4 VR do Quest na postura de combate, com mudanças onde os dois ports oficiais foram
  criticados.
- Já existe um mod gratuito de VR para este jogo (RE4VR, sobre o REFramework). Pela regra do projeto, o nosso é próprio; ele serve de
  régua: precisamos igualar o que ele faz e ganhar em imagem, instalação e integração.

## 1. O que há no computador

| | |
| --- | --- |
| Versão | Steam, build 22377325, `re4.exe` SHA-256 `a1082b15…a5b7` |
| Arquitetura | 64 bits; o executável cita DirectX 11 e 12 |
| Upscaling do jogo | FSR 1 e FSR 2. **Sem DLSS, sem Reflex e sem geração de quadros** no executável |
| Proteção | Seção `.bind` (SteamStub): o código só fica legível depois que o jogo o abre na memória. Denuvo saiu em fevereiro de 2026 e o substituto, em março |
| Conferência do próprio código | O motor confere a memória dele a cada quadro; o REFramework precisa tratar isso **(hipótese: vale nesta versão)** |
| Proxy | Importa `dinput8`, `version`, `winmm`, `dxgi`: o `mb-proxy` tem por onde entrar |
| Saves | Na nuvem da Steam: precisam ficar separados, como no Dark Souls III |

É um jogo de uma pessoa, sem servidor na campanha. Os placares de Mercenários são online: com o mod ligado, não enviar placar.

## 2. O que já está pronto e serve

| Parte | Situação |
| --- | --- |
| OpenXR, painel, conforto, tela grande, atalhos | pronto (`mb-vr`, `mb-vr-d3d12`) |
| Gestos, coldres, braços, corpo, canhoto, mira pela mão | pronto (`mb-vr-hands`) |
| DLSS, Ray Reconstruction, nitidez, histórico por olho | pronto (`mb-dlss`), se dermos cor, profundidade, movimento e câmera |
| Reprojeção, geração da NVIDIA, baixa latência | pronto (`mb-vr-d3d12`, `mb-dlss`, `mb-latency`) |
| HUD na mão, luneta que amplia só no vidro | pronto; falta separar o HUD deste jogo |
| Regras em C#, co-op, avisos | pronto |

**Falta fazer:**

1. **Ler o sistema de tipos da RE Engine** (`re-types`): achar classes, campos e funções pelo nome e chamá-las na thread do jogo. Fica no
   compartilhado, porque o mesmo motor serve a RE2, RE3, RE7, Village, Requiem, Devil May Cry 5 e Dragon's Dogma 2 (já na fila de VR).
2. **DLSS num jogo DirectX 12 que não o traz.** Hoje, no DirectX 12, os dados chegam pelo Streamline do Cyberpunk. Aqui os tiramos da entrada do
   FSR 2 do jogo. Também fica no compartilhado: serve a todo jogo que tenha FSR 2.
3. **Reload manual por tipo de arma**, que o Cyberpunk não tem (lá é um gesto só).
4. O adaptador do jogo e a tela dele no Studio.

## 3. Comandos em VR: o que trazer e o que mudar

Referências: **Quest** (port oficial do jogo de 2005), **PS VR2** (modo oficial do remake), **RE4VR** (mod) e o **nosso Cyberpunk**.

| Ação | Quest | PS VR2 | Proposta |
| --- | --- | --- | --- |
| Visão | primeira pessoa | primeira pessoa, com cortes para a terceira | **Primeira pessoa em tudo o que se joga** |
| Pistola | perto da mão da arma | frente da cintura | **Quadril da mão da arma**, como no Cyberpunk |
| Armas longas | ombro, só uma | uma em cada ombro | **Uma em cada ombro** (escopeta e rifle/metralhadora) |
| Faca | não consta | peito; sacada sem querer | **Bainha no peito, do lado da mão livre**, com zona menor e lateral segurado |
| Granadas | não consta | peito; sacadas sem querer | **Peito, do lado da mão da arma**, na outra ponta do peito em relação à faca. Arremesso real |
| Munição | junto da mão livre | quadril esquerdo | **Quadril da mão livre**, no lugar em que já se recarrega no Cyberpunk |
| Cura | maleta | maleta, com pausa | **Meio do cinto, levada ao pescoço**: no Cyberpunk sai do peito, que aqui já tem faca e granadas. Usa a erva ou o spray mais fraco que resolva. A maleta continua valendo |
| Recarga | por peça | por peça, com opção de um botão | **Manual por arma** (padrão): tirar o carregador, pôr o novo e puxar o ferrolho. Gesto simples e um botão são opções |
| Duas mãos | não consta | não consta | **Firmar com a outra mão** reduz o balanço, como no Cyberpunk |
| Aparar | não consta | golpe da faca na hora certa | **Faca no caminho do golpe, na hora certa.** Segurar parada também apara, com mais desgaste |
| Pegada invertida | não consta | gatilho | **Gatilho com a faca na mão**, para finalizar e matar em silêncio |
| Chute e suplex | animação em outra câmera | terceira pessoa; o mais criticado | **Empurrão ou soco real com a mão livre** no inimigo atordoado, e o jogo faz o golpe em primeira pessoa, com a cabeça estável. Opção: câmera do jogo em tela |
| Soltar-se de quem agarra | sacudir os controles | não consta | **Sacudir**, ou cravar a faca |
| Desviar | não consta | botão | **Abaixar de verdade** quando o jogo oferece, ou botão |
| Lanterna | não consta | segue a cabeça | **Segue a cabeça** (o jogo a acende só onde precisa); opção na mão livre |
| Pegar item | voa para a mão | mão ou botão | **Mão perto e lateral**; de longe, aponte e puxe |
| Portas, gavetas | físicas | botão, em terceira pessoa | **Mão na maçaneta e lateral**; empurrar rápido = chutar a porta |
| Escadas e saltos | pula para o destino | animação em terceira pessoa | **Animação curta em primeira pessoa**, com bordas escuras |
| Ashley | não consta | não consta | **Gesto com a mão livre:** mão aberta para a frente = fique longe; puxar para si = fique perto. Também no HUD da mão |
| HUD | relógio | na tela | **Holograma ou relógio na mão**, com vida, munição e troca rápida |
| Maleta | abre sem parar | menu | **Tela grande**, com o ponteiro. Maleta 3D fica para depois |
| Mercador | não consta | não consta | **Tela grande com ponteiro**, na primeira versão |
| Cenas | tela plana | parte em tela | **Em 3D por padrão**, do lugar da câmera do jogo, com a cabeça livre; opção em tela grande |
| Vagonete, barco, jet ski | não consta | inclinar o corpo no vagonete | **Atirar livre, inclinar para equilibrar**; mãos no guidão para guiar |

**Tudo o que se saca do corpo aparece preso nele o tempo todo** (pedido de 28/12/2026): pistola no coldre, faca na bainha, granadas no colete, só o que a
pessoa tem. O item some do corpo enquanto está na mão, e o lugar visto é o mesmo da pega. A conta nasce no `mb-vr-hands`.

"Não consta" = as páginas lidas não falam disso; não quer dizer que falte.

### O que muda em relação ao Cyberpunk

- **O combate é mais lento e de perto.** Recarregar e aparar valem como decisão, não como atraso. Por isso a faca ganha lugar fixo no corpo.
- **O jogo deixa a pessoa mais forte em VR:** mirar com a mão é mais rápido que com o controle. Uma opção liga o balanço e o coice de volta.
- **Sem scanner, telefone e implantes:** a mão na cabeça e no ouvido fica livre. A cabeça vira a lanterna.
- **Faca e granadas dividem o peito**, como no PS VR2, onde uma análise reclamou de sacar a errada. Para evitar isso, cada uma fica numa ponta, com uma
  faixa vazia no meio; o `mb-vr-hands` precisa aceitar zonas por item e
  avisar com uma vibração diferente em cada uma.

### Problemas do jogo em VR a tratar desde o início

- A animação de Leon carrega o corpo: a câmera precisa ignorar o balanço e os giros dela.
- O tiro parte do centro da câmera **(hipótese)**: tem de partir do cano.
- Cenas em 3D: os cortes e os movimentos de câmera podem enjoar. Corte com escurecimento curto, horizonte sempre reto e troca para a tela grande pelo
  painel, sem sair da cena.
- Efeitos de tela (grão, distorção, aberração, névoa azul, desfoque) desligados só em VR.
- Os mods atuais relatam folhagem e cabelo diferentes entre os olhos, mapa com camadas erradas e a cena da gôndola em Caminhos Distintos.
  São os primeiros lugares a conferir.

## 4. No monitor

| Função | Como |
| --- | --- |
| DLSS e DLAA do ModBridge | Dados da entrada do FSR 2. Com ray tracing, Ray Reconstruction só se o jogo entregar as camadas necessárias **(hipótese)** |
| Sem placa RTX | O FSR 2 do jogo continua disponível |
| Quadros gerados | NVIDIA ou Reprojeção |
| Baixa latência | Do ModBridge (na NVIDIA, pelo driver; nas outras, a nossa espera). O jogo não traz Reflex |
| Nitidez | A nossa, depois do DLSS |
| Outros | Tela cheia sem bordas, campo de visão, telas largas |

## 5. Mods e IA

Mesmo nível dos outros jogos, pela API que já existe:

- **Ler:** jogador, Ashley, inimigos por perto, vida, munição, maleta, capítulo, dificuldade.
- **Agir:** andar, olhar, atirar, dar itens, criar inimigos, mudar vida e velocidade, avisos na tela.
- **Comandar personagens:** Ashley e Luis seguem ordens e, com a IA, conversam. A primeira meta é Ashley.
- **Ajustes prontos:** dificuldade, inimigos mais agressivos, sem interface, mercador com outros preços.
- **Co-op:** fora deste plano. O jogo foi feito para uma pessoa; avaliar depois que tudo acima estiver pronto.

## 6. Etapas

Cada uma termina com algo que dá para ver. A seguinte só começa com a anterior provada.

| | Entrega | Prova |
| --- | --- | --- |
| **R0** | A DLL entra e sai sem mudar nada; versão conferida; saves separados | 10 minutos de jogo sem queda; save original idêntico byte a byte |
| **R1** | Sistema de tipos: posição, vida, arma, inimigos | Valores iguais aos da tela em três lugares |
| **R2** | **3D dos dois olhos: prova que decide o VR** | Imagem dos dois olhos do mesmo instante, com folhagem, cabelo e água |
| **R3** | Monitor: DLSS, quadros gerados, baixa latência, nitidez, telas em Jogar | Comparação em três cenas, com e sem |
| **R4** | VR básico: cabeça, HUD na mão, menus em tela, cenas em 3D, conforto | Do menu ao vilarejo sem teclado |
| **R5** | Mãos: coldres, mira pelo cano, duas mãos, **recarga manual por arma** (e a simples), faca, granada, cura | O cerco do vilarejo inteiro |
| **R6** | Aparar, finalizar, golpes corpo a corpo, portas, itens, escadas | Capítulos 1 a 5 |
| **R7** | Veículos, lunetas, Ashley por gestos | Uma passada por cena especial |
| **R8** | Mods e IA: ler, agir, comandar | Os exemplos do projeto rodando neste jogo |
| **R9** | Guia do jogo, instalação e remoção pelo Studio | Instalar, jogar e remover sem sobrar arquivo |
| **R10** | Extras, em entrega separada: Caminhos Distintos (com o gancho da Ada) e Mercenários | Os dois jogados em VR do começo ao fim |

**R2 e R4 só fecham com a lista de VR do [COMPARTILHADO](../COMPARTILHADO.md) cumprida**, a mesma do Cyberpunk: cada olho desenhado na resolução
do headset, e não na do monitor; a distância entre os olhos vinda do headset; vista centralizada ao entrar no mundo; menus em tela grande; painel
e saída pelo controle; opções da pessoa sem mudança. Quadros por segundo só valem medidos nessa resolução.

**R2 decide a técnica.** Em ordem de preferência: o jogo desenha os dois olhos no mesmo quadro; ele desenha um, e o outro sai da
profundidade (modo desempenho, já pronto); quadros alternados só como último recurso, porque borram e tremem.

**Riscos**

| Risco | O que fazemos |
| --- | --- |
| O motor não aceita duas vistas no mesmo quadro | O modo desempenho já cobre; decidir em R2 |
| Atualização do jogo muda endereços | Achar pelos nomes do sistema de tipos; o resto por assinatura. Versão desconhecida: nada liga |
| A conferência de memória fecha o jogo | Resolver em R0. O tratamento só evita a queda de um mod local; não mexe em DRM |
| Cabelo em fios e ray tracing pesados em VR | Ajustes próprios só no VR, sem gravar nas opções da pessoa |

## 7. Decisões tomadas (2026-12-28)

| Tema | Decisão |
| --- | --- |
| Chutes e suplex | Primeira pessoa; câmera do jogo como opção |
| Recarga | Manual por arma |
| Cenas | Em 3D; tela grande como opção |
| Faca e granadas | As duas no peito |
| Caminhos Distintos e Mercenários | Só depois da campanha pronta (R10) |
| Upscaling próprio | Fora deste plano; DLSS ou o FSR do jogo |

## 8. Regras

- Só código próprio. REFramework (MIT) pode ser **estudado**; trecho aproveitado leva aviso em `AVISOS-DE-TERCEIROS.md`. Sobre o RE4VR não vi
  licença: usar só como referência de jogo, sem olhar o código.
- Nenhum arquivo do jogo é redistribuído. O VR continua gratuito.

## Fontes

- [Meta: como o RE4 foi refeito para o Quest](https://developers.meta.com/horizon/blog/rebuilding-resident-evil-4-what-it-took-to-bring-capcoms-classic-to-oculus-quest-2/) e [análise do Road to VR](https://roadtovr.com/?p=170719)
- PS VR2: [análise do UploadVR](https://www.uploadvr.com/resident-evil-4-remake-vr-review/), [teste do UploadVR](https://www.uploadvr.com/resident-evil-4-vr-mode-hands-on-psvr-2/), [teste](https://blog.playstation.com/?p=384677) e [entrevista](https://blog.playstation.com/?p=387147) no PlayStation Blog
- [REFramework](https://github.com/praydog/REFramework); RE4VR: [guia](https://www.biohazardvr.com/re4) e [ficha com os limites conhecidos](https://pcvrcentral.com/mods/resident-evil-4-2023-re4vr)
- Proteção: [entrada](https://www.notebookcheck.net/Resident-Evil-4-PC-Remake-DRM-swap-tanks-FPS-and-reviews.1222021.0.html) e [retirada](https://finance.biggo.com/news/202603040120_Resident-Evil-4-Remake-DRM-Removed) da que substituiu o Denuvo
