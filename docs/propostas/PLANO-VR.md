# Plano — VR (OpenXR)

> Proposta de 2026-12-25, revista no mesmo dia: o primeiro jogo passou do Skyrim SE para o **Cyberpunk 2077**. Nada daqui
> está implementado. Itens marcados **(hipótese)** ainda precisam ser provados no jogo.

## 1. Decisões do usuário

| Tema | Decisão |
| --- | --- |
| Origem | **Mod próprio.** A regra "só mods próprios" vale para VR: nenhum mod de VR de terceiros é integrado |
| Primeiro jogo | **Cyberpunk 2077** |
| Jogos seguintes | Ready or Not, Elden Ring, The Witcher 3 Remastered, Borderlands 2, Dragon's Dogma 2 |
| Meta | 6DoF **e** controles de movimento |
| Câmera | Primeira e terceira pessoa (ver §6: no Cyberpunk a terceira pessoa nativa é só nos veículos) |
| Postura | Sentado e em pé |
| Companheiro em VR | Tudo: conversar, reagir a gestos, trocar objetos, lutar junto |
| Equipamento | Quest 3 por Virtual Desktop a 120 Hz, RTX 5090, i7-13700KF |
| Gráficos | Pode reduzir para manter a fluidez |
| Co-op | O mod nasce preparado para co-op (§6A) |
| Publicação | Possível. O VR será tratado como publicável e **gratuito** desde o início |
| Testes | Usuário disponível todos os dias com o headset |

O Skyrim SE saiu da fila de VR, porque já existe o Skyrim VR. O ModBridge do Skyrim continua como está e participa da
Fase 0.

### Requisitos vindos do que o usuário já testou no Cyberpunk

| Problema relatado | Requisito do nosso mod |
| --- | --- |
| Instalação difícil | Instalar, abrir e remover pelo Studio, sem copiar arquivos à mão. Entra cedo (VR1), não só na publicação |
| Vinheta e bordas escuras, presas à "tela" | Nenhum efeito de tela plana na imagem VR, e imagem até a borda do campo de visão (§5) |
| Sem controles de movimento | Marco próprio (VR4) |
| O mundo não responde | Marco próprio (VR5): tocar, pegar, apertar, e pessoas que reagem |

O usuário lembra de outros incômodos sem detalhes. Acrescentar aqui conforme aparecerem.

## 2. Limites

- **OpenXR** é a única API de VR. O loader da Khronos conta como biblioteca geral, não como biblioteca de modding.
- **Sem RED4ext, redscript, Cyber Engine Tweaks, ArchiveXL ou TweakXL**, como já define `games/cyberpunk/README.md`.
- **Código de terceiros:** existe um port VR do Cyberpunk com licença MIT (`dariulone/cyberpunk-vr-port`). Pode ser
  estudado; trecho reaproveitado exige aviso em `AVISOS-DE-TERCEIROS.md`. Ele acompanha componentes com outras licenças,
  que ficam de fora. O ERVR (Elden Ring) é GPL e o UEVR é "todos os direitos reservados": não copiar nem usar como base.
- **CD PROJEKT RED:** em janeiro de 2026 a empresa derrubou um mod VR pago do Cyberpunk e disse aceitar uma versão gratuita.
  O módulo VR não pode ser cobrado nem entrar numa oferta comercial do ModBridge. Reler as regras para fãs antes de publicar.
- **Sem contornar anti-cheat.** Elden Ring só offline, com o Easy Anti-Cheat desligado.
- Nenhum arquivo dos jogos é redistribuído.

## 3. Arquitetura

```
 Cyberpunk2077.exe
 └─ proxy DLL própria (mb-loader) ──► modbridge_cyberpunk.dll
     ├─ adaptador VR do Cyberpunk: ganchos do D3D12, câmera, vistas por olho, HUD, corpo e armas
     ├─ acesso ao RTTI do motor: classes, propriedades e funções por nome
     ├─ mb-vr (crate novo): sessão OpenXR, swapchains, poses, ações, vibração, gestos
     │       ├─ poses a cada quadro ──► memória compartilhada (F0.3) ──► SDK C#
     │       └─ gestos e poses resumidas ──► bridge ──► Host / Studio / scripts C# / IA
     └─ mb-shim: sessão com o bridge (Game Link)
```

- **O caminho do quadro fica todo no processo do jogo.** O bridge não participa dele.
- **`mb-vr` não conhece nenhum jogo.** O adaptador diz como desenhar cada olho, separar o HUD, onde fica o corpo e como
  aplicar as mãos.
- **VR desligado por padrão.** Falhou um gancho, o jogo segue em tela plana, com o motivo no log.
- **Versão desconhecida do jogo:** o VR não liga.

### O que já existe e o que falta

| Peça | Situação |
| --- | --- |
| Busca por assinaturas (`mb-loader`) | Pronta e testada |
| Proxy DLL e gancho inline (`mb-loader`) | **A fazer.** Bloqueiam tudo no Cyberpunk e servem aos jogos seguintes |
| Sessão com o bridge (`mb-shim`) | Pronta, em uso no Skyrim |
| Acesso ao RTTI, leitura do jogador e NPCs | **A fazer** (era a fase 11 do ROADMAP) |
| Ganchos do D3D12 e OpenXR | **A fazer** |

## 4. Fase 0 — Comunicação rápida (antes do VR)

Vale para o que o ModBridge já faz hoje, não só para o VR. O gRPC continua; os dados frequentes ganham uma via rápida.

### Ponto de partida

| Medida | Valor | Fonte |
| --- | --- | --- |
| host → bridge → jogo → host (named pipe, Minecraft) | p50 0,55 ms · p95 0,93 ms · máx. 3,8 ms (13,4 ms em outra rodada) | `docs/benchmarks/` |
| bridge ↔ jogo | p50 0,14 ms | idem |
| Intervalo do estado no Skyrim | 50 ms por padrão, mínimo de 10 ms no código | `snapshot.period_ms` |
| Intervalo do estado no Minecraft | 50 ms (o tick do jogo) | `ARCHITECTURE.md` |

O maior atraso é o intervalo do estado, não o transporte. Trocar só o gRPC economizaria menos de 1 ms.

### Qual via para cada dado

| Via | Uso |
| --- | --- |
| **gRPC / Game Link** (como hoje) | Sessão, capacidades, comandos, eventos, IA, Studio, configuração |
| **Memória compartilhada** (nova) | Estado que se repete e em que só o mais recente importa: jogador, entidades próximas e, no VR, cabeça e mãos |
| **Código nativo no jogo** | Câmera, estéreo, mira e mãos. Nunca esperam outro processo |
| **C# em WebAssembly no jogo** | Só se o protótipo F0.4 provar que compensa |

### Etapas

| Etapa | Entrega | Pronto quando |
| --- | --- | --- |
| **F0.1 — Medir** | Benchmark da idade do estado (do instante no jogo até o script) e do tempo gasto na thread do jogo, em Minecraft e Skyrim | Números registrados em `docs/benchmarks/` |
| **F0.2 — Intervalo** | Testar 50, 25, 16 e 10 ms no Skyrim | Novo padrão escolhido pelos números, sem perda de fps perceptível |
| **F0.3 — Memória compartilhada** | O shim escreve o estado; o SDK lê direto. Skyrim primeiro, depois Minecraft | Os scripts existentes rodam sem mudança; p95 da entrega abaixo de 0,1 ms (meta); fechar qualquer um dos lados não trava o outro |
| **F0.4 — Protótipo de WebAssembly** | Um script C# mínimo rodando no processo, fora da versão entregue | Relatório com tempo de compilação, custo por quadro, hot reload, memória e o que do C# não funciona; decisão de seguir ou descartar |

### Regras do F0.3

- Layout fixo e com versão, documentado no CONTRACTS §8, com a publicação por sequência que os quadros de tela já usam.
- Um mapeamento por sessão, para aceitar dois jogos ou dois clientes ao mesmo tempo. Só o usuário atual tem acesso.
- O leitor confere versão e tamanhos antes de usar os dados, e nunca bloqueia o jogo.
- Eventos **não** vão por aqui: não podem se perder, e a memória guarda só o estado mais recente.
- Sem o mapeamento (jogo sem shim, versão antiga, host em outro PC), o SDK usa o caminho atual sozinho.
- No Minecraft 20 atualizações por segundo é o limite do tick; ali o ganho é só no transporte.
- O Cyberpunk já nasce com essa via, quando o seu shim existir.

**O F0.4 não bloqueia o VR.** L1 e VR0 (§6) podem começar depois do F0.3.

## 5. Estéreo

**Escolha:** a simulação roda uma vez e o motor desenha o mundo por duas câmeras, com a mesma pose prevista. O port MIT
descreve esse resultado ("both eyes are rendered by the engine itself"), o que indica que a REDengine 4 permite. Falta
provar com o nosso código **(hipótese)**.

| Alternativa | Por que não |
| --- | --- |
| Alternar os olhos a cada quadro | Fantasmas e desconforto. Só como modo de diagnóstico |
| Reconstruir o segundo olho pela profundidade | Artefatos nas bordas, em vidros e transparências, comuns em Night City |

Pontos de atenção:

- **Uma simulação por par de olhos:** a segunda vista não pode avançar física, animação nem partículas.
- **Histórico por olho:** DLSS e outros efeitos temporais precisam de um histórico para cada olho. Começar sem eles.
- **Efeitos de tela** (reflexos, oclusão, neblina, exposição) podem divergir entre os olhos: desligar e reativar um a um.
- **HUD, menus, celular e braindance:** textura própria, exibida como camada OpenXR.

### Imagem correta

- **Projeção exata de cada olho,** a que o headset informa por OpenXR, sem cortar nem esticar uma imagem de monitor.
- **Desligados sempre em VR:** vinheta, aberração cromática, granulação, desfoque de movimento, profundidade de campo e
  reflexos de lente.
- **Efeitos colados na tela** (dano, scanner, falhas de implante, chuva na câmera): refeitos no mundo ou removidos.
- **A causa das bordas escuras vistas pelo usuário não foi identificada.** Pode ser o efeito do jogo, corte da imagem ou
  outro filtro. No VR3, conferir as bordas dos dois olhos nos PNGs e no headset.
- **Vinheta de conforto** só como opção, desligada por padrão.

### Fluidez

O orçamento a 120 Hz é de 8,3 ms para os dois olhos.

1. Primeira meta: **60 fps reais e estáveis, com a reprojeção do Virtual Desktop até 120 Hz**.
2. Depois: 90 fps nativos, com DLSS por olho.
3. **Ray tracing, path tracing e geração de quadros desligados** no início. O ray tracing volta como opção se sobrar tempo
   de GPU.

## 6. Marcos

A Fase 0 (§4) vem antes. Os marcos VR terminam no headset, com um registro em `docs/`.

| Marco | Entrega | Pronto quando |
| --- | --- | --- |
| **L1 — Carregador** | Proxy DLL e gancho inline no `mb-loader` | Num programa de teste, o gancho entra e sai 1.000 vezes sem falha; o Cyberpunk abre com a nossa DLL e joga 30 min normalmente |
| **L2 — Leitura do jogo** | RTTI; posição, câmera, vida e arma do jogador | A sessão `cyberpunk-1` aparece no bridge com posição correta |
| **VR0 — Sessão** | `mb-vr` com D3D12 e programa de teste próprio, fora do jogo | Uma cena simples aparece no Quest com cabeça e mãos corretas, abre e fecha 20 vezes sem falha |
| **VR1 — Tela no Cyberpunk** | O jogo numa tela virtual; instalar, abrir e remover pelo Studio | Instala e remove sem tocar em arquivos à mão; 30 min de jogo; menus, carregamentos e viagem rápida sem queda; desligar o VR volta ao jogo normal |
| **VR2 — Cabeça** | Câmera 6DoF, ainda com a mesma imagem nos dois olhos | Olhar e se inclinar corresponde ao movimento real; recentralizar funciona sentado e em pé |
| **VR3 — Estéreo** | Dois olhos, escala correta, HUD legível, sem efeitos de tela plana | Nenhuma borda escura ou recorte visível; interior, rua cheia e carro a 60 fps estáveis; 30 min sem desconforto causado por erro de imagem |
| **VR4 — Mãos** | Mira pela arma, golpes, vibração, coldres, implantes e as interações do lote A | Uma missão com combate completa sem gamepad, teclado ou mouse; cada item do lote A funciona 9 em 10 vezes |
| **VR5 — Mundo que responde** | Interações dos lotes B e C (prioridade alta), depois D e E | Cada item dos lotes B e C funciona 9 em 10 vezes só com as mãos; nenhuma dispara sem querer em 30 min. D e E não seguram o VR6 |
| **VR6 — Veículos, câmera e conforto** | Lote V: volante, guidão e tiro pela janela; câmera em primeira e terceira pessoa, giro em passos, vinheta opcional, altura, canhoto | Atravessar a cidade dirigindo sem salto de câmera |
| **VR7 — API e companheiro** | `vr.*` no SDK; gestos, troca de objetos e combate em dupla | O mesmo script de gesto roda no `mock` e no Cyberpunk; o companheiro obedece a voz + gesto |
| **VR8 — Publicação** | Atualização, compatibilidade por versão, guia | Instalar do zero em outro PC seguindo só o guia |

VR0 não depende de L1 nem de L2: podem andar em paralelo.

**Pontos de decisão**

1. **Fim do L2:** se o acesso ao motor for instável, rever antes de investir na imagem.
2. **Fim do VR3:** se o estéreo não ficar estável, rever antes de investir nas mãos.

### Notas

- **Terceira pessoa:** a pé, o Cyberpunk é em primeira pessoa. A terceira pessoa entra nos veículos (VR6). A pé seria um
  trabalho extra de câmera e animação, fora destes marcos.
- **Mira e mãos** são aplicadas localmente, no quadro. Não passam pelo bridge.
- **Golpes** vêm da velocidade e da direção da mão, com distância mínima e intervalo, para evitar golpe acidental. O dano
  passa pelas regras do jogo.
- **Cenas em que o jogo controla a câmera** (diálogos, cenas roteirizadas, braindance): a posição da cabeça continua livre;
  a rotação imposta vira tela virtual ou transição escura.
- **Mundo que responde (VR5):** usa primeiro as interações e reações que o jogo já tem, acionadas pela mão. Objetos que o
  jogo trata como cenário fixo não passam a ter física. A lista está abaixo.
- **O companheiro é a parte mais distante:** exige criar e comandar NPC pelo RTTI, que ainda não existe no Cyberpunk.

### Interações escolhidas pelo usuário

Dificuldade estimada, sem teste no jogo: F = o jogo já tem a ação; M = precisa de adaptação; D = quase tudo é nosso.

| Lote | Marco | Prioridade | Interações |
| --- | --- | --- | --- |
| **A — Combate e scanner** | VR4 | Alta | 1 coldres (M) · 2 recarga manual (D) · 3 arma com duas mãos (M) · 4 arremessar granada (M) · 5 bloquear e desviar com a katana (M) · 6 agarrar e finalizar (M) · 7 injetor de cura (M) · 24 scanner com a mão na têmpora (F) · 25 hackear apontando (F) |
| **B — Pessoas e objetos** | VR5 | Alta | 8 render ou assustar com a arma (M) · 11 responder diálogos apontando (F) · 14 botões e elevadores (M) · 16 pegar itens e armas (M) · 18 caixas, malas e gavetas (M) · 23 celular no ouvido (M) |
| **C — Uso e tecnologia** | VR5 | Alta | 12 entregar e receber na mão (D) · 20 beber no bar (D) · 21 comer e usar máquinas (M) · 26 cabo pessoal (M) · 27 computadores por toque (M) |
| **V — Veículos** | VR6 | Alta | 28 volante e guidão (M) · 29 atirar pela janela (M) |
| **D — Mundo vivo** | VR5, depois de C | Média | 10 empurrar e tocar pessoas (D) · 13 dançar (D) · 15 portas com a mão (M) · 17 largar e arremessar objetos (D) · 22 carinho no gato (M) · 30 corpo no espelho (D) |
| **E — Restante** | VR5, no fim | Baixa / depois | 19 vasculhar e carregar corpos (M) · 9 cumprimentar com resposta (D) |

Enquanto uma interação não tem gesto, ela funciona apontando e apertando um botão. Nada do jogo fica inacessível.

### Coldres

| Posição | Preferência |
| --- | --- |
| Ombro direito e ombro esquerdo (costas) | Armas de duas mãos: fuzis, escopetas, rifles de precisão |
| Quadril direito e quadril esquerdo | Armas de uma mão: pistolas, revólveres, espadas, tacos e facas |

- É preferência, não bloqueio: se a área estiver cheia, a arma vai para a posição livre mais próxima do seu tipo. O
  usuário pode fixar cada arma numa posição.
- Submetralhadora e taco grande ficam no quadril por padrão, com opção de mudar.
- **Conferir no L2 quantas armas o jogo deixa equipar.** O usuário indica 4; a lembrança de quem escreveu este plano é de
  3 espaços de arma mais o implante de braço. Se forem 3, a quarta posição fica livre; os implantes têm gesto próprio (abaixo).
- Altura e distância ajustáveis, com perfis para sentado e em pé. Modo canhoto espelha tudo.
- Granada e injetor ficam no peito, um de cada lado, para não disputar o quadril **(sugestão, a confirmar no headset)**.

### Implantes

Ideia do usuário: acionar com as mãos vazias, por combinação de botões. Entra no VR4, com o lote A. "Gatilho" é o do
indicador; "lateral" é o do dedo médio.

| Implante | Acionar | Usar |
| --- | --- | --- |
| Lâminas de Louva-a-deus | Mãos vazias, segurar os dois laterais | Golpe com o braço; estocada para a frente com as duas = salto |
| Fio monofilamento (chicote) | Mão vazia, segurar gatilho + lateral **na mão do chicote** | O movimento do braço conduz o fio |
| Braços de Gorila *(sugestão)* | O mesmo das lâminas | Socos; puxar o braço para trás carrega o golpe |
| Lança-projéteis *(sugestão)* | O mesmo do chicote, na mão do lançador | Mirar com o punho e apertar o gatilho |
| Sandevistan, Berserk e semelhantes *(sugestão)* | Apertar os dois analógicos juntos | — |

**Ordem (decisão do usuário):** foco no chicote e nas lâminas; os outros também serão feitos.

1. **Lâminas**, primeiro: validam o gesto, o braço e o golpe pelo movimento, que o chicote reaproveita.
2. **Chicote**: o fio precisa seguir a mão, com curva e atraso próprios, e acertar onde passa. É o mais difícil dos dois.
3. **Braços de Gorila, lança-projéteis, Sandevistan e Berserk**, depois dos dois primeiros. Não seguram o VR5.

*Lâminas e chicote prontos quando:* der para vencer um combate inteiro só com cada um, acionar e recolher funcionar 9 em 10
vezes, e nenhum acionar sem querer em 30 min.

- **Segurar cerca de 0,3 s aciona, e o implante fica ativo.** Repetir o gesto recolhe. Assim não é preciso apertar os
  botões durante a luta inteira. Opção para quem preferir "ativo só enquanto segura".
- **Não aciona** com arma ou objeto na mão, nem com a mão num coldre ou perto de algo que dá para pegar: ali o lateral
  significa pegar.
- Sacar uma arma recolhe o implante. Vibração crescente enquanto segura e um pulso ao acionar.
- O gesto só vale para o implante equipado. Conferir no L2 quais estão disponíveis e se o jogo aceita mais de um de braço.
- Todas as combinações podem ser trocadas.

**Gestos perto da cabeça** (ombro, ouvido e têmpora) podem se confundir. O ombro exige a mão atrás da linha da cabeça e o
botão de segurar; o ouvido só vale com o celular tocando; a têmpora exige o gatilho. Uma vibração leve avisa ao entrar em
cada zona.

## 6A. Co-op

O Cyberpunk não tem multiplayer. O co-op usa a sala que já existe no ModBridge (CONTRACTS §26: 2 a 4 jogadores, convite,
rede criptografada, regras no host C#), hoje usada só pelo Skyrim. A sala é neutra; as primitivas dentro do jogo
(boneco, vida, loot) precisam ser feitas no Cyberpunk.

### Desde o início (regras para L2 a VR7)

- Toda entidade tem id estável; estado e ação ficam separados de quem os causou. Nada supõe um jogador só.
- Golpe, tiro e interação com a mão geram uma ação ("acertei X com Y"), que pode ser aplicada aqui ou enviada ao host.
- Corpo, mãos e implantes são desenhados a partir de uma pose, não direto do headset: a mesma função serve para o amigo.
- Jogador em VR e jogador em tela plana podem estar na mesma sala. O VR nunca é exigido (ver "Modo monitor").

### Modo monitor (requisito do usuário)

Grupo do usuário: 2 amigos com VR e 5 sem. Com ele, são até **8 pessoas: 3 em VR e 5 no monitor**.

- **Um instalador só.** O Studio pergunta "VR" ou "monitor". Sem headset nem runtime OpenXR, instala e abre normalmente.
- **No modo monitor, nada de VR é carregado:** nem OpenXR, nem estéreo, nem mudança de imagem. O jogo mantém teclado, mouse,
  gamepad e gráficos normais, inclusive ray tracing.
- **Mesmas regras de co-op** para todos: vida, dano, loot, resgate e voz.
- Quem está no monitor vê as mãos e os gestos de quem está em VR. Quem está em VR vê o amigo do monitor com as animações
  normais do jogo.
- O que é gesto em VR tem tecla no monitor: entregar um item, levantar o amigo, acenar, apontar.
- Trocar de modo não muda o save nem exige reinstalar.
- Cada amigo precisa do próprio jogo, na mesma versão.

**Tamanho da sala:** hoje o limite é 4. Meta de 8, em degraus de 2, 4 e 8, cada um medido antes do próximo. O host precisa
de mais envio de rede e mais CPU a cada pessoa; se 8 não ficar estável, o limite publicado é o que passar no teste.

### O que muda no protocolo

- `CoopPose` leva hoje posição, giro e velocidade do corpo. Entra um bloco **opcional** com cabeça, duas mãos e dedos,
  relativos ao corpo. O pacote continua limitado a 1.100 bytes.
- O limite contra salto impossível é de 60 m/s (216 km/h), definido para o Skyrim. Os veículos do Cyberpunk podem passar
  disso: o limite passa a ser informado pelo jogo.

### Marcos

| Marco | Entrega | Pronto quando |
| --- | --- | --- |
| **CO1 — Ver o amigo** | Boneco do amigo, com cabeça, mãos, arma e implante visíveis; voz | Dois PCs andam juntos por 30 min, um em VR e outro no monitor; um PC sem nenhum programa de VR instala e entra na sala |
| **CO2 — Lutar junto** | Inimigos, vida, queda e resgate, loot por jogador | Um combate de rua completo a dois, sem inimigo duplicado nem loot perdido |
| **CO3 — Veículos** | Passageiro e motorista, tiro pela janela | Atravessar a cidade no mesmo carro sem o passageiro se soltar |
| **CO4 — Grupo grande** | Salas de 4 e depois de 8, com VR e monitor misturados | 30 min com 3 em VR e 5 no monitor, com combate, sem queda e sem perda perceptível de fps |

CO1 vem depois do VR7, porque o boneco do amigo e o companheiro dependem da mesma peça: criar e mover NPC. O CO1 pode ser
antecipado se essa peça ficar pronta antes.

### Limites

- Cada um usa o próprio jogo e o próprio save, na mesma versão.
- **O progresso da história é o do host** (decisão do usuário). Os amigos ajudam nas missões dele; nada de missão é gravado
  no save deles. Loot, dinheiro e experiência ficam com cada um, no próprio save.
- O CO2 cobre os combates das missões do host. Ver os NPCs da história e ouvir os diálogos no jogo dos amigos fica para
  depois do CO2, sem promessa. Pedestres comuns não são compartilhados.
- Menus deixam de pausar o mundo enquanto a sala estiver aberta.

### Opções da sala

O host escolhe ao abrir a sala; todos veem as opções antes de entrar. Mudança com a sala aberta vale só para o loot, o
dinheiro e a XP seguintes.

| Opção | Valores (padrão em negrito) |
| --- | --- |
| Loot | **Cópia para cada um** · quem pegar primeiro leva · sorteio entre os participantes |
| Dinheiro | **Valor inteiro para cada um** · dividido · quem pegar leva |
| XP | **Todos que participaram do combate** · só quem derrotou |

- Item de missão fica sempre com o host, em qualquer opção.
- O que cada um recebe fica no próprio save, em qualquer opção.
- No sorteio, quem não pode receber (caiu da sala, por exemplo) sai, e o item vai para outro.

### Tempo no co-op: Sandevistan e Berserk

Ideia do usuário: em vez da câmera lenta forte, misturar um mundo um pouco mais lento com quem ativou mais rápido.

| Quem | Ritmo inicial, a ajustar em teste |
| --- | --- |
| Inimigos | 40% da velocidade normal |
| Amigos, veículos e o resto do mundo | 80% (20% mais lento) |
| Quem ativou | Mãos em tempo real; corrida, recarga, saque e golpes animados cerca de 25% mais rápidos |

- **Por que separar os inimigos:** em VR a mão de quem ativou já se move em tempo real e não pode ser acelerada. Só com o
  mundo a 80%, a vantagem dele seria pequena. Os inimigos mais lentos devolvem o efeito sem prender os amigos.
- O host liga e desliga o efeito em todos no mesmo instante combinado. Os efeitos **não se somam**: quem também ativar deixa
  de ser afetado, e o mundo continua a 80%.
- Depende de o jogo aceitar ritmos diferentes por personagem **(hipótese)**. Se não aceitar: mundo a 80% para todos e só a
  velocidade de quem ativou aumenta.
- Fora do co-op, a câmera lenta original continua.

**O que sente quem foi afetado, em VR** (ideia do usuário):

- **A cabeça nunca atrasa.** Câmera atrasada causa enjoo.
- **A mão do jogo fica pesada:** segue a mão real com velocidade máxima, sem atraso em movimento lento. A arma mira para onde a
  mão do jogo aponta, não a real.
- **Vibração** cresce com a distância entre a mão real e a do jogo. Mover devagar não vibra.
- A entrada e a saída são graduais, em cerca de 0,3 s, para a mão não saltar.
- Som abafado e um rastro leve nas mãos. **Nada de escurecer as bordas.**
- Opção de reduzir ou desligar o peso das mãos; a lentidão de 20% continua valendo.

**No monitor:** a câmera fica livre; andar, recarregar e golpear ficam 20% mais lentos, a arma segue a mira com um leve peso
e o gamepad vibra.

*Pronto quando (CO2):* um combate com três ativações seguidas não deixa ninguém fora de sincronia, e quem foi afetado
entende o que aconteceu sem explicação.

### Outros jogos

| Jogo | Co-op |
| --- | --- |
| Ready or Not | Já tem. O VR precisa funcionar só no PC de quem usa, sem exigir nada dos amigos **(a confirmar)** |
| Elden Ring | O online oficial exige o anti-cheat, então fica fora. Co-op só por mod de terceiros ou pela nossa sala |
| Borderlands 2 | O jogo normal tem; a versão oficial em VR é só para um jogador |
| Witcher 3, Dragon's Dogma 2 | Não têm. Mesmo caminho do Cyberpunk, com primitivas novas em cada jogo |

## 7. API `vr.*`

Versão aditiva do protocolo, sem nada específico de um jogo.

| Capacidade | Conteúdo |
| --- | --- |
| `vr.status` | Ativo ou não, runtime, taxa, postura, motivo da falha |
| `vr.pose` | Cabeça e mãos em metros: a cada quadro pela memória compartilhada (F0.3), a 20–30 Hz pelo gRPC |
| `vr.input` | Botões, gatilhos e analógicos |
| `vr.haptics` | Vibração por mão, com força e duração |
| `vr.gesture` | Eventos: apontar, acenar, chamar, parar, oferecer, pegar |

## 8. Verificação

- **Sem headset:** cálculos de projeção, poses e gestos com testes em Rust; o plugin grava a imagem dos dois olhos em PNG
  para conferir paralaxe, HUD e efeitos divergentes.
- **Com headset, pelo usuário:** conforto, escala, legibilidade, latência percebida e gestos. Roteiro curto por marco.
- **Medidas:** tempo de CPU e GPU por olho e quadros perdidos, gravados em log.

### Preparar o Cyberpunk

Conferido em 2026-12-25: o jogo não está instalado, mas a pasta tem restos de RED4ext, ReShade, arquivos `CyberpunkVR` e
as DLLs `dxgi.dll`, `version.dll` e `winmm.dll`. Elas seriam carregadas numa reinstalação e disputariam o lugar da nossa
proxy. Guardar o que interessar e reinstalar numa pasta limpa. Não apagar nada sem o aceite do usuário.

Versão alvo: a atual da Steam no início do L1. Pelas notas publicadas, a 2.51, de 8 de dezembro de 2026. Desligar as
atualizações automáticas durante o desenvolvimento.

## 9. Jogos seguintes

| Ordem | Jogo | Situação do VR | O que confirmar antes |
| --- | --- | --- | --- |
| 1 | **Ready or Not** | A Unreal tem renderização estéreo própria **(hipótese: utilizável no jogo final)** | Versão da engine; não está instalado |
| 2 | **Elden Ring** | Motor próprio, sem suporte a VR | Uso só offline; ganchos por versão |
| 3 | **The Witcher 3 Remastered** | Há um mod MIT com estéreo e sem controles de movimento, que pode ser estudado | Já instalado (executável 5.0.0.1145604). |
| 4 | **Borderlands 2** | **Já existe versão oficial, Borderlands 2 VR, na Steam:** só um jogador, avaliações mistas | Se ela atende. Uma conversão própria exige DLL de 32 bits e um caminho gráfico novo, a confirmar no executável |
| 5 | **Dragon's Dogma 2** | RE Engine. O REFramework (MIT) traz VR 6DoF genérico; não achei controles de movimento para este jogo | Versão do jogo; não está instalado. Terceira pessoa nativa: definir a câmera |

Os três primeiros aproveitam o carregador, o D3D12 e o `mb-vr` do Cyberpunk. O adaptador de câmera, HUD e mãos é novo em cada jogo.

## 10. Riscos

| Risco | Impacto | Resposta |
| --- | --- | --- |
| Engenharia reversa da REDengine 4 | Nada funciona sem ela | L1 e L2 antes da imagem; resolver tudo por nome pelo RTTI |
| A segunda vista altera o estado do jogo | Sem estéreo correto | Provar cedo, num interior simples; decisão no fim do VR3 |
| Cyberpunk pesado demais para dois olhos | Quadros perdidos | 60 fps com reprojeção, sem ray tracing, DLSS por olho, menos multidão |
| Atualização do jogo | VR para | Assinaturas e cache por versão; o VR se desliga sozinho |
| Conflito com outros mods e proxies | Jogo não abre ou VR falha | Instalação limpa; detectar e avisar |
| Leitura de estado pela metade na memória compartilhada | Posições erradas no script | Sequência conferida antes e depois da cópia; teste de estresse com escritor e leitor concorrentes |
| Direitos do estúdio | Mod removido | Gratuito, sem arquivos do jogo, regras relidas antes de publicar |
| Enjoo, sobretudo em veículos | Uso inviável | Opções de conforto já no VR2; parar a sessão ao primeiro sinal |

## 11. Primeiro passo

F0.1: medir a idade do estado no Minecraft e no Skyrim. Depois F0.2 e F0.3, e então L1 e VR0.
