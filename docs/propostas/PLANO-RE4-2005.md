# Plano — Resident Evil 4 (2005): terceira pessoa moderna e imagem completa

> Aprovado em 2026-12-28, em implementação. **(hipótese)** = ainda precisa ser provado no jogo.
> O remake tem plano próprio: [PLANO-RE4-REMAKE.md](PLANO-RE4-REMAKE.md).

## Resumo

- **O controle moderno é viável.** Dois mods abertos já fazem o básico nesta mesma versão do jogo.
- **A imagem é a parte difícil.** O jogo é de **32 bits em DirectX 9**; o DLSS e a geração da NVIDIA que temos são só de 64 bits. A solução é
  um programa nosso de 64 bits ao lado do jogo, que recebe a imagem pela memória da placa e a mostra.
- **Upscaling:** é o DLSS, chamado pelo ModBridge. Um upscaling próprio está **fora deste plano**.
- **Trocar só o controle deixa o jogo fácil demais.** Os inimigos foram feitos para quem não anda e atira ao mesmo tempo, então o plano ajusta
  os dois juntos.

## 1. O que há no computador

| | |
| --- | --- |
| Versão | Steam 1.1.0, build 10112090, `bio4.exe` SHA-256 `19aed4af…ee4a`: a mesma já mapeada pelos mods abertos |
| Arquitetura | 32 bits (x86), DirectX 9, endereço base variável |
| Proteção | Sem seção `.bind`: código legível no disco |
| Proxy | Importa `d3d9`, `xinput1_3` e `dinput8` |
| Ritmo | A lógica anda a 30 ou 60 quadros; acima disso, só com quadros gerados |

## 2. Controle: de tanque para terceira pessoa

### Como fica

| | Hoje | Proposta |
| --- | --- | --- |
| Andar | para a frente e girar | para onde o analógico aponta, em relação à câmera |
| Câmera | presa às costas | livre, sobre o ombro, com troca de lado; para em paredes |
| Mirar | parado | **andando devagar**, com a câmera perto do ombro |
| Mira | laser | **retículo**, e o tiro vai para onde ele está; o laser é opção |
| Correr | segurar | segurar ou alternar; vira na hora, sem parar |
| Recarregar | parado, mirando | andando, sem mirar |
| Faca | botão e parado | golpe rápido com um botão; aparar na hora certa |
| Desviar | só nos momentos do jogo | **passo rápido** para o lado, com recuperação |
| Trocar de arma | abrir a maleta | atalhos, sem abrir a maleta |
| Pegar itens | tela a cada item | direto para a maleta; chaves e tesouros mantêm a tela |
| Botões de reação | apertar rápido | **como no original**, com o ritmo corrigido a 60 quadros; segurar e automático são opções |
| Teclado e mouse | limitado | **estilo jogo de tiro**, completo: ver abaixo |

O modo clássico continua a um clique, para quem quer o jogo como era.

### Teclado e mouse, estilo jogo de tiro

Pedido em 2026-12-28. Vale tanto quanto o controle: nenhuma etapa fecha só com um dos dois.

| Ação | Tecla padrão |
| --- | --- |
| Andar, inclusive de lado e para trás | W A S D |
| Olhar e mirar | mouse |
| Mirar sobre o ombro | botão direito (segurar ou alternar) |
| Atirar | botão esquerdo; sem mirar, Leon ergue a arma e atira no retículo |
| Correr | Shift |
| Desviar | Espaço |
| Recarregar | R |
| Usar, pegar, chutar | E |
| Faca | F; botão esquerdo com a faca na mão |
| Trocar de arma | 1 a 5 ou a roda do mouse; Q volta à anterior |
| Granada | G |
| Trocar o lado da câmera | botão do meio |
| Ashley: esperar ou seguir | C |
| Maleta e mapa | Tab e M |

- **Mouse direto:** 1 para 1, sem aceleração nem suavização, e o giro não depende dos quadros por segundo. O tiro sai onde o retículo está.
- **Sensibilidade** separada para olhar, mirar e luneta, com eixo invertido opcional. Na luneta, a roda do mouse muda a ampliação.
- **Todas as teclas podem ser trocadas** no ModBridge, e os avisos na tela mostram a tecla certa.
- **Trocar no meio do jogo:** usar o mouse ou o controle muda os avisos na hora, sem menu.
- **Menus, maleta e mercador** com o ponteiro do mouse. Botões de reação usam E e Espaço.
- **Quadros gerados** não aceleram a mira: o mouse vale nos quadros do jogo. Por isso a baixa latência fica ligada junto.

### O equilíbrio

Com o mouse, acertar a cabeça é bem mais fácil do que o jogo previa. O ajuste dos inimigos é medido separado para mouse e para controle.


Andar mirando e desviar muda a dificuldade. Uma opção **Inimigos adaptados** (ligada com o controle moderno) faz:

- aproximação mais rápida e menos tempo parados em volta;
- arremessos na direção para onde Leon vai;
- menos tempo atordoado, sem mudar vida nem dano;
- tudo proporcional à dificuldade escolhida e à que o jogo ajusta sozinho.

Andar mirando é bem mais lento que correr, e o desvio tem intervalo. A meta é o tempo e o dano das lutas ficarem perto dos do jogo original.

### Onde é difícil

- **Não há animação de andar de lado mirando.** Os mods atuais encaixam o andar comum nas pernas, e ele salta em alguns pontos. Fazemos a mistura
  entre pernas e tronco e ajustamos os pés ao chão; a conta de passos do `mb-vr-hands` (`gait`) ajuda.
- **Ada, Ashley, Krauser, Hunk e Wesker** têm esqueletos próprios. Leon primeiro, os outros depois.
- **Câmeras fixas, chefes e trechos especiais** (lago, vagonete, jet ski, Ashley sozinha) ficam no controle do jogo até serem tratados um a um.
- **Colisão:** mover Leon por fora pode atravessar paredes. O movimento tem de passar pela colisão do jogo.

### Fazer nosso ou usar um pronto?

**Fazer o nosso**, pela regra do projeto e porque precisamos do mesmo código para câmera, DLSS e mods. Mas sem partir do zero: `re4_tweaks` (zlib),
`re4uhd-modern-controls` (MIT) e o `re4-research` (BSD) documentam endereços e estruturas desta versão. Todos exigem crédito em
`AVISOS-DE-TERCEIROS.md`. O nosso não funciona junto dos outros mods de controle, e a instalação avisa se achar um.

## 3. Imagem: upscaling, quadros gerados e baixa latência

### O obstáculo e a saída

As DLLs da NVIDIA são de 64 bits, e um processo de 32 não as carrega. O kit público do DLSS não tem versão de Windows em 32 bits.

```
 bio4.exe (32 bits, DirectX 9Ex)              modbridge-imagem.exe (64 bits, DirectX 11/12)
 cena, profundidade, câmera, movimento ─► texturas ─► DLSS ─► nitidez ─► HUD
 HUD à parte                            compartilhadas    └─► quadros gerados ─► tela
 comandos e som ◄──────────── ritmo do quadro ◄── baixa latência
```

- Nada passa pelo processador: o DirectX 9Ex compartilha texturas com o DirectX 11, e daí para o DirectX 12 já fazemos isso no `mb-d3d11`.
- O DirectX 9Ex não tem fila de espera nas texturas compartilhadas: a ordem entre os dois programas é nossa responsabilidade.
- O programa ao lado fica no compartilhado e serve a qualquer jogo de 32 bits, como Borderlands 2, que já está na fila.
- **Se ele falhar, o jogo volta a mostrar a própria imagem**, sem fechar.
- **Descartado:** converter o jogo para Vulkan (DXVK) dentro dele. Continua de 32 bits, então não resolve o DLSS.

### O que cada escolha vira

| | NVIDIA | ModBridge |
| --- | --- | --- |
| Upscaling | DLSS e DLAA (RTX) | não há; fora deste plano |
| Quadros gerados | DLSS Frame Generation (RTX 40 ou mais nova) | Reprojeção (qualquer placa) |
| Baixa latência | Pelo driver (o que o Reflex faz) | A nossa espera |
| Nitidez | a mesma, depois de qualquer um dos dois | |

A **baixa latência pelo driver** pede o dispositivo que mostra a imagem, que aqui é o do programa ao lado, enquanto os comandos são lidos no jogo.
Funcionar com os dois separados é **(hipótese)**; se não der, vale a nossa espera, que não depende disso.

### O que cada recurso traz neste jogo

Qualquer placa atual roda este jogo com folga. Os ganhos reais são **DLAA** (acaba o serrilhado de folhas, cercas e cabelos) e **quadros gerados**
(60 vira 120). Ampliar pouco ajuda no desempenho: o modo padrão deve ser DLAA, e não Qualidade.

### O que precisa ser descoberto no jogo

- **Profundidade:** o DirectX 9 não deixa lê-la direto; trocamos o formato dela por um legível (INTZ) **(hipótese: o jogo aceita)**.
- **Movimento:** o jogo não o calcula. Do cenário, sai da profundidade e da câmera, como no Dark Souls III. De personagens, é preciso guardar os
  ossos do quadro anterior; sem isso, eles borram ao se mexer.
- **HUD:** separar da cena, para não borrar nem ser duplicado nos quadros gerados.
- **Memória:** passar para o DirectX 9Ex muda como as texturas são guardadas, e o jogo tem limite de memória por ser de 32 bits.
- **Pós-efeitos** que supõem a resolução cheia (desfoque, filtro laranja, luneta).

## 4. Mecânicas e correções que entram junto

- **Tela:** proporção certa em telas largas, sem faixas em 16:10, campo de visão, sem bordas, taxa do monitor certa, imagem sem o borrão do port.
- **60 quadros:** velocidade de objetos que caem, portas e botões de reação.
- **Ashley:** esperar e seguir com um botão, sair da frente da mira e, por opção, não levar tiro de Leon.
- **Maleta:** organizar com um botão.

Novos golpes ou conteúdos ficam para depois, como mods.

## 5. Mods e VR

- **Mods:** depois do controle e da imagem, ler e agir pela API que já existe. O `mb-shim` precisa compilar em 32 bits.
- **VR:** fora deste plano. O jogo de 2005 já tem o port oficial no Quest, e a sua prioridade em VR é o remake.

## 6. Etapas

| | Entrega | Prova |
| --- | --- | --- |
| **C0** | Base de 32 bits: compilar a parte comum em x86, entrar e sair, conferir a versão, saves separados | 10 minutos sem queda; save original idêntico |
| **C1** | Câmera livre e andar em relação a ela | Vilarejo inteiro sem prender em parede, com mouse e com controle |
| **C2** | Mouse direto, andar mirando, recarregar andando, retículo que acerta, pernas | Tiros no centro do retículo em 5 distâncias; o mesmo movimento do mouse gira igual a 30, 60 e 120 quadros |
| **C3** | Desvio, faca rápida, atalhos, itens diretos, troca de teclas e menus com o mouse | Capítulo 1 inteiro só com teclado e mouse, e de novo só com o controle |
| **C4** | Inimigos adaptados | Tempo e dano das lutas perto dos do original |
| **I0** | **Prova que decide a imagem:** textura do jogo no programa ao lado e na tela | 10 minutos a 60, sem quadro fora de ordem |
| **I1** | Profundidade, câmera, movimento e HUD separados | Imagens conferidas em três cenas |
| **I2** | DLSS, DLAA e nitidez | Comparação com e sem |
| **I3** | Quadros gerados (NVIDIA e Reprojeção) e baixa latência (as duas) | 120 na tela, com o atraso medido |
| **C5** | Chefes, trechos especiais e outros personagens | Campanha completa |
| **F** | Tela em Jogar, guia, instalar e remover; mods | Remover sem sobrar arquivo |

As linhas **C** e **I** só dependem de C0 e podem andar ao mesmo tempo.

**Se I0 falhar**, sobra o DirectX 9Ex com cópia pela memória comum, com alguns milissegundos a mais por quadro. Paro e trago a medida antes de seguir.

## 7. Ordem entre os dois jogos

Os dois andam **ao mesmo tempo** (decisão de 2026-12-28). Dentro de cada um, a etapa seguinte só começa com a anterior provada.

- **2005:** C0 a C3, depois I0 a I3, C4, C5 e F.
- **Remake:** R0 a R9 em ordem; os extras (R10) por último.

## 8. Decisões tomadas (2026-12-28)

| Tema | Decisão |
| --- | --- |
| Ordem | Os dois jogos ao mesmo tempo |
| Teclado e mouse | Estilo jogo de tiro, com o mesmo peso do controle |
| Desvio | Passo rápido, com intervalo |
| Inimigos adaptados | Ligados por padrão, com opção de desligar |
| Mira | Retículo; laser opcional |
| Botões de reação | Como no original, com a correção dos 60 quadros |
| Upscaling próprio | Fora deste plano; só o DLSS |

## Fontes

- [re4uhd-modern-controls](https://github.com/TuxLux40/re4uhd-modern-controls) e as [notas de engenharia dele](https://github.com/TuxLux40/re4uhd-modern-controls/blob/HEAD/docs/RE-NOTES.md), [RE4ClassicModernControls](https://github.com/MaSieS4Fun/RE4ClassicModernControls), [re4_tweaks](https://github.com/nipkownix/re4_tweaks), [re4-research](https://github.com/emoose/re4-research)
- [Kit do DLSS](https://github.com/NVIDIA/DLSS), [NVAPI](https://github.com/NVIDIA/nvapi) (esta tem 32 bits)
- [Microsoft: compartilhar imagens entre versões do DirectX](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/surface-sharing-between-windows-graphics-apis)
- [NVIDIA RTX Remix Bridge](https://github.com/NVIDIAGameWorks/bridge-remix): a mesma divisão entre 32 e 64 bits, em outro projeto
