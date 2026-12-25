# Plano de evolução: co-op no Skyrim, companheira, parceiro autônomo, voz, criar mods conversando e diagnóstico

> 23/12/2026. **Implementado na 0.7.0 e compilado; nada foi verificado ainda** (nem testes, nem jogo). Tudo sai numa versão só. Baseada na leitura do código da 0.6.1 e dos textos do Skyrim instalado
> neste PC. O que ainda depende de teste no jogo está marcado como **a provar**.

## 1. Resumo

| Frente | O que já existe | O que falta | Tamanho |
| --- | --- | --- | --- |
| **A. Diagnóstico com 1 clique** | Logs espalhados; o do bridge só fica na memória | Juntar, conferir, consertar e exportar | P |
| **B. Companheira** | **O mesmo projeto já serve Minecraft e Skyrim** e reconhece o jogo sozinho; ela já se cala quando você fala | Limpar os textos de missão, perfil para outros jogos, interromper como numa conversa, ver a tela | M |
| **C. Som vindo do jogo** | Minecraft já toca na posição dela; no Skyrim a voz sai pelo Studio | Tocar de dentro do Skyrim; paredes e ambiente nos dois | M |
| **D. Boca com a voz** | Minecraft tem animação de fala, sem relação com o som; no Skyrim a cabeça dos avatares é rígida | Sinal de boca junto do áudio; boca que abre nos avatares | M (Minecraft) / G (Skyrim) |
| **E. Criar mods conversando** | Painel Programar: propõe, compila e corrige até 5 vezes | Começar do zero, rodar no jogo, ler o erro e corrigir | M |
| **F. Multiplayer níveis 1 a 3** | Estado do jogador e dos NPCs, criação de personagem, voz comprimida | Rede entre PCs, "boneco" suave, combate e loot do host | G |
| **G. Parceiro autônomo** | Uma tarefa simples depois de 2 min parado, só no Minecraft; o `05-PlayerIA` já decide sozinho, mas joga pelo jogador | Levar aquela forma de decidir para o parceiro, nos dois jogos, com você em prioridade | M/G |

P, M e G são relativos entre si, não prazos.

**Tudo é entregue junto, na 0.7.0.** A ordem interna é A → B → C → D → E → G → F, com os testes de viabilidade (§3) **logo no
começo**: se um deles falhar, você decide o que fazer antes de o resto ser construído em cima.

## 2. Decisões

**Já tomadas por você**

1. Multiplayer com os níveis 1 a 3: presença, mundo básico e combate co-op. Campanha compartilhada fica fora.
2. O **host é o dono da verdade**: as regras e os resultados são dele.
3. Sincronização a cada **30 ms**.
4. **Uma versão só** com todas as frentes.
5. **Loot: cada jogador tem a sua cópia.**
6. Longe do host, o convidado joga sozinho e tem o botão **Ir até o host**.
7. O jogo **não pausa** com menus abertos durante o co-op.
8. A boca mexe na **Lucy**, no **Kael** e nos **personagens do jogo** que tiverem animação de rosto.
9. O Skyrim **não tinha tradução** quando ela se perdeu nas missões (§5.2).
10. Entram também: **interromper a fala dela** (§5.3), **ela ver a tela** (§5.4) e o **parceiro autônomo** (§10).

**Que vêm das regras do projeto**

- O mod do jogo continua sendo uma API fina. Regras de co-op ficam no ModBridge, nunca no plugin.
- Só mods próprios: nada do Skyrim Together entra aqui.
- Compilar durante o desenvolvimento; testes longos no fim; testes no jogo com o `.exe` gerado.

## 3. Primeiro: testes de viabilidade

Protótipos descartáveis. Cada um responde uma pergunta antes de investir na frente.

| # | Pergunta | Passa se | Se não passar |
| --- | --- | --- | --- |
| V1 | Um NPC com a IA desligada segue posições recebidas a cada 30 ms sem tremer nem deslizar? | Andar, correr, pular e virar parecem naturais, inclusive com 80 ms de atraso | Tentar mover pela IA do jogo com correção; se ficar ruim, F para no nível 1 ou é cancelada |
| V2 | A vida de um inimigo pode ser mandada só pelo host? | O golpe do convidado não mata nem fere localmente antes da resposta | Nível 3 vira "cada um luta com os seus inimigos" |
| V3 | O Skyrim pode continuar rodando com menus abertos? | Inventário e mapa abertos, mundo andando, sem travar | Volta para você decidir; a saída seria o host pausar todos, com aviso |
| V4 | O plugin consegue tocar a voz de dentro do jogo? | Sai do processo do jogo, acompanha a posição e respeita o volume | Fica a saída atual pelo Studio |
| V5 | Ossos próprios de boca num avatar funcionam no jogo? | A mandíbula mexe sem deformar o rosto | Trocar a textura da boca (5 desenhos) na Lucy e no Kael |
| V6 | O modelo local entende um print do jogo? | Em 20 prints fixos de cada jogo, acerta o assunto principal em pelo menos 15 | Usar imagem mais detalhada ou modelo maior; se não bastar, a opção nasce desligada |

V1 a V3 usam dois PCs, ou um PC com um "jogador gravado" reproduzido pelo bridge. O segundo caso já basta para V1.

## 4. Frente A: diagnóstico com 1 clique

**Hoje:** Studio, MCP, plugin do Skyrim e Minecraft gravam cada um no seu lugar. O bridge escreve só no stderr, e o Studio
guarda apenas as últimas linhas em memória: se ele fechar, a causa se perde.

**Entrega:** botão **Diagnosticar** na barra de status e na bandeja.

1. **Gravar o log do bridge em arquivo**, com rotação de 1 MB, como o `studio.log`.
2. **Conferir**, cada item com verde, amarelo ou vermelho e uma frase simples:
   - bridge no ar e portas livres;
   - versão do jogo, SKSE, plugin e mod do Minecraft;
   - jogo conectado, versão do protocolo e capacidades que faltam;
   - motor-llm aberto, modelo baixado, memória da placa, voz e microfone;
   - espaço em disco e, quando F existir, VPN, firewall e atraso até os amigos.
3. **Consertar** pelo próprio item quando for seguro (reinstalar o mod, reiniciar o bridge). Nada elevado sem aceite.
4. **Salvar relatório:** um `.zip` com um `.md` e os logs. Uma prévia mostra tudo antes de salvar.

**Privacidade:** nome de usuário, caminhos pessoais, IPs, chaves, códigos de convite, conversas, memória e áudio não entram.
**O relatório nunca é enviado sozinho.**

**Pronto quando:** cinco defeitos provocados (jogo sem SKSE, plugin antigo, porta ocupada, motor fechado, modelo ausente) são
apontados corretamente, e uma busca pelo nome do usuário dentro do `.zip` não acha nada.

## 5. Frente B: a companheira

### 5.1 O mesmo companheiro em vários jogos

**Você está certo: já faz.** `PartnerGame.Detect` escolhe o perfil pela sessão, e habilidades, receitas e comandos mudam
junto. Nome e lembranças globais acompanham; as lembranças de mundo ficam separadas. O que falta:

- **Jogo sem perfil** cai hoje no do Minecraft. Criar um perfil **genérico**, que só conversa e usa o que o jogo declarar.
- **Dois jogos abertos** exigem escolher a sessão à mão. Usar o que está em primeiro plano e mostrar qual foi escolhido.
- **Título no Studio:** aparece sempre "Parceiro com IA", mesmo no Skyrim (já é um TODO no código).
- **Trocar de jogo sem reiniciar** o projeto: conferir e corrigir o que ficar preso ao anterior.

### 5.2 Por que ela se perdia nas missões

Li os textos oficiais do seu Skyrim: **507.854 textos com acento ou letra especial, todos em UTF-8 válido.** No jogo sem
mods, portanto, o acento não é a causa, e **o seu não tinha tradução**. Sobram as duas primeiras causas da tabela; a terceira
entra só como proteção para quem usa tradução:

| Causa | O que a IA recebe | Conserto |
| --- | --- | --- |
| **Marcas do jogo não resolvidas.** 694 textos em inglês têm `<Alias=...>` ou `<Global=...>`, e o plugin manda o objetivo cru | `Return to <Alias=QuestGiver>` | O plugin resolve pelo próprio jogo (**a provar**). Reserva no host: trocar por "alguém", "um lugar" ou retirar |
| **Missões internas sem nome.** O nativo usa o identificador como nome | "Uma missão nova: Skyrim.esm\|0x01A2B3. Tô contigo." | Não comentar nem guardar missão sem nome visível |
| **Tradução ou mod em codificação antiga** (Windows-1252). O byte inválido é substituído no envio e o texto se perde | `Miss�o` | No plugin: se não for UTF-8 válido, converter da codificação configurada, com 1252 como padrão |

As duas primeiras saem da leitura do código. A confirmação é no jogo: registrar o texto cru de algumas missões antes e depois do
conserto.

Mais quatro ajustes no que chega à IA:

- Nome e objetivo vão entre aspas e marcados como **texto do jogo**, para um título de missão não ser lido como ordem.
- A busca por nome ignora acento e maiúscula e aceita aproximação ("Bleak Falls" acha "Bleak Falls Barrow").
- Nomes próprios ficam como o jogo escreve; ela não traduz por conta própria.
- Registros antigos com `�`, `<Alias` ou identificador no lugar do nome são corrigidos ou descartados na leitura da memória.

**Pronto quando:** um conjunto fixo com as três causas e textos em português, francês, polonês, russo e japonês chega limpo; e,
no jogo, `!missoes` lista só missões com nome legível.

### 5.3 Interromper a fala dela

**Já existe em parte, e eu tinha dito o contrário.** Com o microfone ligado, a opção "Ela se cala quando eu começo a falar" vem
ligada e corta a voz depois de cerca de 0,3 s de fala sua. Falta o que faz parecer conversa:

| Falta | Como fica |
| --- | --- |
| **Ela não sabe que foi cortada.** O corte para o som, mas não chega ao cérebro | O cérebro recebe até onde ela falou. Se você perguntar "o quê?", ela retoma; se mudar de assunto, larga |
| **Resposta que ainda está sendo pensada** | Você falou de novo: o pedido antigo é cancelado e os dois viram um só (hoje: **a conferir**) |
| **Caixa de som.** O microfone ouve a voz dela, e o corte passa a esperar a transcrição | Descontar do microfone o som que o próprio ModBridge está tocando. Com a voz saindo pelo Skyrim (frente C), o plugin avisa quando cada trecho toca |
| **Tosse, "aham" e risada** cortam a fala | Baixar o volume na hora e só parar de vez se continuar sendo fala. "Aham" não corta |

**Pronto quando:** em 20 interrupções com fone, ela cala em até 0,4 s em pelo menos 18; em 5 minutos de caixa de som, não se corta
sozinha mais de uma vez; e "o que você ia dizer?" funciona.

### 5.4 Ela vê a tela

**Hoje:** tirar o print e mandar ao modelo já funciona nos scripts (`WithScreen`, exemplo `01-OQueEstouVendo`). O parceiro não usa.

- **Quando você pergunta:** "o que é aquilo?", "tá vendo isso?", "lê essa placa". A IA ganha a ferramenta **olhar_tela**.
- **Print junto com os dados do jogo.** A lista do que está perto, com nome e distância, vai no mesmo pedido. O jogo diz *o que*
  existe; a imagem ajuda a saber *para qual* você aponta. Assim ela inventa menos.
- **Ela vê a SUA tela**, não pelos olhos dela, e fala assim: "aí na sua frente".
- **Por conta própria**, só no parceiro autônomo e se você ligar: um olhar a cada poucos minutos, nunca em combate.
- **Privacidade:** só a janela do jogo, só na memória. Com modelo online, a imagem sai do computador: exige o aceite que já existe
  e um aviso próprio na opção.
- **Custo:** a resposta demora mais que a de texto e usa a placa de vídeo. O tempo será medido em V6. Modelo sem visão: ela diz que
  não consegue ver, em vez de chutar.

**Pronto quando:** passa em V6, e a pergunta feita por voz recebe resposta sem travar o jogo.

## 6. Frente C: som vindo do jogo

**Skyrim (principal).** O plugin passa a declarar `companion.voice` e recebe os mesmos pedaços de áudio que o Minecraft já
recebe (contrato §25). Ele toca por uma saída própria (XAudio2) **dentro do processo do jogo**:

- posição da boca dela e da câmera **a cada quadro**, em vez de uma consulta a cada 120 ms;
- pausa junto com o jogo e obedece ao volume de vozes dele;
- sem suporte ou com falha, volta a sair pelo Studio, como hoje. Nunca pelos dois.

Escolhi a saída própria porque ela aceita som em pedaços e não depende de achar o sistema de áudio interno do Skyrim, que
muda a cada atualização. O preço é que o eco do ambiente precisa ser nosso.

**Som realista, nos dois jogos**

| Efeito | Como | Observação |
| --- | --- | --- |
| Parede abafa | Raio entre a boca dela e a câmera, a cada 100 ms; corta agudos e volume aos poucos | Minecraft: efeitos do OpenAL, se a placa de som aceitar; senão, só volume |
| Porta ou quina | Três raios em vez de um; abafa em parte | Evita o som ligar e desligar |
| Ambiente | Eco leve em caverna, médio em salão, nenhum ao ar livre | Pelo tipo de lugar que o jogo já informa |
| Distância | Volume e agudos caem; sussurro alcança menos que grito | Usa a emoção já escolhida |

**Pronto quando:** de olhos fechados você aponta onde ela está; atrás de uma parede soa abafada, sem estalos; pausar o jogo
cala a voz; e os dois jogos mantêm o FPS.

## 7. Frente D: a boca mexe com a voz

O ModBridge já tem o áudio antes de tocar. Dele sai uma **trilha de boca**: a cada 40 ms, o quanto abre e o formato (fechada, A,
E, I, O, U). Ela viaja **dentro do pedaço de áudio**, então não perde a sincronia. O cálculo é local e não usa a IA.

| Etapa | O que faz |
| --- | --- |
| D1 | Abertura pelo volume da fala. Já resolve a maior parte da impressão |
| D2 | Formato das vogais pelo som |
| D3 | Emoção por cima: sorriso, raiva, medo |

**Em cada corpo**

- **Minecraft:** a viseira já tem quadros de fala, trocados por um padrão fixo de tempo. Eles passam a seguir a trilha.
- **Skyrim, personagens do jogo:** o rosto original tem fonemas próprios, e os headers do SKSE descrevem essa estrutura. O plugin
  escreve os valores. Vale para a companheira com rosto do jogo e para qualquer NPC que fale com a **nossa** voz. As falas
  originais já mexem a boca sozinhas e não são tocadas. Quem não tem animação de rosto (animais, dragões, elmo fechado) fica como
  está. Provável, mas **a provar**.
- **Skyrim, Lucy e Kael:** é a parte cara. A cabeça é uma peça rígida. Precisa de:
  1. boca com abertura e interior no modelo;
  2. ossos próprios de mandíbula e lábios no `mb-avatar`, movidos pelo plugin com a técnica da saia (V5);
  3. gerar e enviar os dois de novo.

  A Lucy vem primeiro para acertar a técnica; o Kael usa a mesma. **Twist, Seed-san e avatares importados ficam com a boca
  parada** nesta versão.

**Pronto quando:** num vídeo gravado do jogo, boca e som ficam a até 80 ms um do outro; ela fecha a boca nas pausas e no corte da
fala; e você aprova a Lucy e o Kael de perto.

## 8. Frente E: criar mods conversando

O painel **Programar** já lê o projeto, propõe mudanças em diff, compila e devolve os erros ao modelo. Faltam as pontas:
começar sem projeto e saber se **funcionou no jogo**.

1. **Conversa.** "Quero um vendedor de poções que só aparece à noite." A IA faz no máximo três perguntas e mostra um cartão: o
   que o mod faz, em qual jogo e o que **não** dá para fazer ali, conforme as capacidades reais.
2. **Montagem.** Cria o projeto a partir do modelo ou exemplo mais próximo, em vez de começar do zero.
3. **Compila** e corrige, como hoje.
4. **Ensaio** no jogo simulado (mock), sem risco para o seu save.
5. **No jogo**, depois do seu "Rodar". Lê erros e eventos e corrige, até três vezes.
6. **"Funcionou como você queria?"** Se não, você descreve o que viu e volta ao passo 3. Cada versão tem um botão para voltar.

As ferramentas de rodar, ler logs e consultar o jogo já existem no MCP; a frente as leva para dentro do Studio.

**Segurança.** Um projeto é um programa com as suas permissões. Antes de rodar, um aviso destaca código que mexe em arquivos,
rede, processos ou registro. Nada roda sem o seu clique, e modelo online só com o aceite que já existe.

**Qualidade.** Antes de prometer, medir: 20 pedidos fixos (10 simples, 7 médios, 3 difíceis) em cada nível de modelo local e em
um online. O número decide qual modelo a tela recomenda. Minha expectativa, sem medição: os locais pequenos resolvem os
simples e se perdem nos médios.

**Pronto quando:** pelo menos 8 dos 10 simples funcionam sem edição manual no modelo recomendado.

## 9. Frente F: multiplayer no Skyrim

De 2 a 4 jogadores, cada um com o próprio jogo, na mesma rede ou por Hamachi/Radmin. Minecraft e VRChat não mudam.

```
 Skyrim ↔ bridge  (host)  ◄══ rede local ou VPN ══►  bridge ↔ Skyrim  (convidado 1)
              regras do co-op                   ◄══►  bridge ↔ Skyrim  (convidado 2)
```

### 9.1 Ligação

- **Porta nova, só para o co-op** (`47810`), aberta apenas enquanto a sala existir. O Control API e o Game Link **não têm
  autenticação e continuam só em `127.0.0.1`**.
- **Convite:** o host clica em "Abrir sala" e manda um código com endereço, porta, chave e identidade do host. Vale para aquela
  sala, e o host ainda aprova cada entrada.
- **Transporte:** QUIC, em Rust. Posições vão sem confirmação (perdeu, vem a próxima); dano, loot e chat vão com garantia.
  Tudo criptografado, mesmo se a VPN tiver estranhos. Pacotes de até 1.200 bytes, para caber nas VPNs.
- **Na entrada**, confere versão do jogo, do ModBridge e do protocolo, e a lista de plugins. Se algo difere, diz **o quê**.
- Queda: 10 s para voltar no mesmo lugar. **Se o host sair, a sala acaba**; não há troca de host.

### 9.2 Os 30 ms

Hoje o plugin manda um retrato completo de tudo num raio de 64 m a cada 50 ms, em JSON. Só reduzir esse número multiplicaria o
trabalho por 1,7 em todo projeto. O plano cria um **canal separado e leve**:

| Dado | Ritmo |
| --- | --- |
| Posição, direção, velocidade e movimento dos jogadores | **30 ms** |
| Inimigos em combate ou a até 20 m de alguém | **30 ms** |
| Outros NPCs próximos | 90 ms |
| Vida, dano, morte, loot, equipamento, chat | Na hora em que acontece |
| Hora e clima | 1 s, e na hora quando mudam |

- A 60 FPS um quadro dura 16,7 ms; o envio alterna entre 1 e 2 quadros para dar **30 ms de média**. Abaixo de 33 FPS, o
  ritmo é o do jogo.
- Quem recebe desenha com cerca de **60 a 90 ms de atraso proposital**, para deslizar entre posições em vez de pular. Somado à
  rede, o amigo aparece uns 100 a 150 ms no passado. É isso que dá fluidez; mandar mais rápido não substitui.
- Estimativa com 4 jogadores e 20 inimigos: cerca de 25 KB/s por convidado e 75 KB/s de envio no host. A medir em V1.
- O retrato de 50 ms continua como está para scripts e IA.

### 9.3 O host é o dono da verdade

O convidado **pede**; o host decide e avisa todos.

| Situação | Quem calcula | Quem decide |
| --- | --- | --- |
| Andar | O próprio jogador, na hora | Host recusa salto impossível |
| Golpe em inimigo | O atacante, com as armas e perks dele | **Host:** confere alcance e limite, desconta a vida e avisa |
| Vida, alvo e morte do inimigo | Host | **Host** |
| Inimigo acerta um convidado | Host | **Host** manda o dano; o jogo do convidado aplica a armadura |
| Loot de corpo e baú | Host sorteia o conteúdo | **Host:** cada jogador recebe **a sua cópia** e a retira uma vez só |
| Item largado no chão por um jogador | – | **Host:** é um só; o primeiro que pegar leva. Serve para dar itens ao amigo |
| Hora, clima, esperar e dormir | – | **Host**; o convidado não adianta o tempo |
| Fogo amigo e dificuldade | – | **Host**, nas opções da sala. Fogo amigo começa desligado |

O convidado vê o golpe e o som na hora; só a vida espera a resposta. Assim não parece travado.

**Limite importante.** O Skyrim só simula a região onde o jogador está. O host não consegue decidir uma luta numa masmorra em
que ele não entrou. Na primeira versão, **combate e loot compartilhados valem na região do host**. Longe dele o convidado
continua no chat e na lista, joga sozinho no mundo dele e vê o aviso "fora da região do host", com o botão **Ir até o host**.

**Como funciona a cópia do loot.** O host guarda, por corpo e por baú, o que cada jogador já retirou. Reabrir, sair e voltar ou
reconectar não repõe nada. Baú de casa ou de guardar coisas não é copiado: cada um usa o do próprio save. Itens de missão saem só
para quem tem a missão no próprio save.

**Ir até o host.** Botão no Studio e atalho no jogo. Leva o convidado, com a companheira, para perto do host. Fica indisponível em
combate, com o convidado caído ou com o host carregando uma área, e diz por quê.

### 9.4 Os três níveis

1. **Presença:** sala e convite; ver o amigo com nome, avatar e equipamento; andar, correr, pular, nadar, agachar; chat; lista de
   jogadores com atraso; ir até o amigo, com autorização dele.
2. **Mundo básico:** hora e clima; sacar arma, golpear, bloquear, arco e magia visíveis; portas; e a **companheira de cada um**
   visível para todos, com a voz dela tocando no jogo do amigo (usa a frente C). A IA roda só no PC do dono.
3. **Combate co-op:** mesmos inimigos, com a mesma vida, alvo e morte; quedas e levantar o amigo; uma cópia do loot para cada um; inimigos criados
   pelo jogo durante a partida recebem uma identidade comum da sala.

**Fora:** missões e diálogos compartilhados, casamento e casas, montaria, crimes, saves da sala, mais de 4 jogadores, consoles.
Cada um mantém o próprio save. **Recomendar um save separado para o co-op**, com cópia automática ao entrar.

### 9.5 Onde entra no código

| Peça | Lugar | Papel |
| --- | --- | --- |
| Rede entre bridges | crate nova `bridge/crates/mb-peer` | Sala, convite, criptografia, ritmo de 30 ms. Sem nome de jogo |
| Regras do co-op | projeto novo `host/src/ModBridge.Coop` | Dano, loot, permissões. Testável com o mock |
| Primitivas novas | `games/skyrim/plugin` | Criar boneco, seguir posições, aplicar vida, bloquear dano local, abrir ou esvaziar loot |
| Contrato | protocolo **1.11**, só acréscimos | Capacidades `coop.puppet`, `coop.pose`, `coop.combat` |
| Tela | Studio | Abrir sala, entrar, jogadores, opções |

### 9.6 Critérios de pronto

- Nível 1: 30 minutos com dois PCs em VPN, sem queda e sem boneco preso.
- Nível 2: hora com no máximo 1 minuto do jogo de diferença; toda troca de equipamento aparece em até 1 s.
- Nível 3: 50 inimigos derrotados em dupla com vida e morte iguais nos dois lados; cada jogador retira a sua cópia
  do loot exatamente uma vez, inclusive depois de reconectar.
- Com 100 ms de atraso e 2% de perda simulados, continua jogável.
- Quem não abre sala não tem porta aberta nem perda de FPS.

## 10. Frente G: parceiro autônomo

**A ideia:** ele vive a própria rotina, entende a situação, decide, planeja e age. Você chama, ele larga tudo e vem.

### 10.1 O que já existe

- **No Parceiro com IA:** depois de 2 minutos sem ordens, e no máximo a cada 4, escolhe **uma** de cinco tarefas (recolher itens,
  madeira, pedra, tochas, vigiar), a até 32 m de você. **No Skyrim a lista está vazia.** Uma ordem sua já cancela na hora.
- **No exemplo `05-PlayerIA`:** um jogador que decide sozinho. Dá pontos a cada necessidade, escolhe, monta o plano, reflete e
  aprende. Mas controla **o seu personagem** e não obedece ao chat.

A frente junta os dois: **a forma de decidir do 05 no corpo do parceiro**, que continua ouvindo você.

### 10.2 Exemplo novo, mesmo código

Faço o **exemplo 7** (`07-ParceiroAutonomo` no Minecraft e `07-CompanheiraAutonoma` no Skyrim), mas **sem copiar o parceiro**. Ele
tem cerca de 12 mil linhas; uma cópia faria todo conserto ser feito duas vezes. O nativo **Parceiro com IA** ganha a opção
**Iniciativa**, e o exemplo 7 é um projeto que usa o nativo com ela no máximo, com objetivos e explicação próprios.

| Iniciativa | Comportamento |
| --- | --- |
| **Só quando peço** | Não faz nada sozinho |
| **Ajuda de vez em quando** (padrão do nativo) | O de hoje |
| **Autônomo** (padrão do exemplo 7) | Sempre tem algo em andamento: objetivo, plano e motivo |

### 10.3 Quem manda, em ordem

1. **Perigo imediato:** o reflexo de combate, que já funciona sem IA.
2. **Você.** Chat, voz ou clique. Ele responde na hora, **guarda onde parou** e atende.
3. **Proteger você:** vida baixa ou inimigo perto interrompe o que ele fazia, mesmo sem você pedir.
4. **O que ele prometeu** e ainda não entregou.
5. **As necessidades dele:** vida, comida, ferramenta, arma, abrigo.
6. **O objetivo do momento.**
7. **Curiosidade:** explorar, olhar, comentar.

Acabou o seu pedido, ele fica com você por um tempo (padrão 1 minuto) e **retoma o plano**, se ainda fizer sentido.
"Fica comigo" suspende a autonomia até você liberar; "pode ir" devolve.

### 10.4 Como ele decide

```
 situação  →  pontos por necessidade  →  plano  →  passo a passo  →  deu certo?  →  lição
 (a cada 3 s)   (código, sem IA)       (receita ou IA)                (nível 4)
```

- **O código decide o rotineiro; a IA decide o que pede juízo:** empate, objetivo novo, plano sem receita, falha. Assim ele não fica
  parado pensando nem ocupa a placa o tempo todo. **Sem o motor de IA, continua funcionando** com as receitas prontas.
- **Ele cria os próprios objetivos** a partir do que viu e lembra: "faltou ferro ontem", "você disse que queria uma casa".
- **Não fica indeciso:** só troca de plano por algo bem mais importante; o que falhou pesa menos por uns minutos.
- **Fala pouco:** avisa ao começar algo que muda o seu jogo e ao terminar. O resto fica no Studio, numa linha "Agora": o que faz,
  por quê e o próximo passo.

| Jogo | O que ele faz sozinho |
| --- | --- |
| **Minecraft** | Madeira, pedra, carvão, ferro e ferramentas; comida; tochas; abrigo à noite; explorar e marcar lugares; trazer o que você está precisando |
| **Skyrim** | Vigiar, curar você, revistar corpos depois da luta, abrir baús sem dono, olhar em volta, sentar e descansar na cidade, comentar o lugar e a missão. **Só com o que o plugin já oferece**; conversar com NPCs e comprar ficam fora |

### 10.5 Limites

- **Distância:** vai até 64 m de você (ajustável). Longe demais, o jogo descarrega a área e ele para de existir ali.
- **Suas coisas:** não quebra bloco colocado por jogador nem mexe no seu baú sem pedir. O jogo não diz quem pôs cada bloco; ele
  evita materiais de construção, a volta da sua casa e os lugares que você proteger ("não mexe aqui"). **Não é garantia total.**
- **Skyrim:** nada que tenha dono, para não gerar crime no seu nome. **A provar:** o plugin precisa informar o dono do objeto.
- **Perigo:** não desce em caverna nem começa briga sozinho com pouca vida ou sem arma.
- **Servidor de Minecraft com outras pessoas:** a autonomia começa desligada; valem as permissões de hoje.
- Botão **Parar** no Studio e "para" no chat funcionam sempre.

**Pronto quando:** em 30 minutos sem ordens, em cada jogo, ele conclui pelo menos 5 planos no Minecraft e 5 ações úteis no Skyrim, sem
ficar mais de 1 minuto parado sem motivo; em 20 chamados no meio de uma tarefa, larga e responde em até 2 s (sem contar o tempo da
IA para conversar); retoma o que fazia; e nenhuma construção marcada como protegida perde bloco.

## 11. Como a versão única é construída

Uma entrega, a **0.7.0**. As etapas abaixo são internas; nenhuma vira versão separada.

| Etapa | Conteúdo | Só avança se |
| --- | --- | --- |
| 1 | Testes de viabilidade V1 a V6 | Resultado mostrado a você. **Se algum falhar, você decide:** plano B da tabela, ou tirar aquela parte |
| 2 | A (diagnóstico) e B (companheira, interromper e ver a tela) | Compila |
| 3 | C (som) e D (boca): Minecraft, personagens do jogo, Lucy, Kael | Compila; imagens da Lucy e do Kael aprovadas por você |
| 4 | E (criar mods conversando) | Compila; os 20 pedidos medidos |
| 5 | G (parceiro autônomo): Minecraft, depois Skyrim, e os dois exemplos | Compila; decisões conferidas com o jogo simulado |
| 6 | F (multiplayer): ligação, nível 1, nível 2, nível 3 | Compila; regras conferidas com o jogo simulado |
| 7 | Testes longos de tudo, `.exe` e pacote portátil | Sem falhas abertas, ou listadas no relatório |
| 8 | Teste dentro dos jogos, com o pacote gerado | Critérios de pronto de cada frente |

O contrato novo (protocolo 1.11) é escrito inteiro antes da etapa 2, porque som, boca e co-op mexem nas mesmas mensagens.

**O custo de ser uma versão só:** o teste no jogo se acumula no fim, com sete frentes juntas, e um defeito numa pode segurar
todas. Para reduzir isso, cada frente tem um botão de desligar, os pontos de V1 a V6 já terão sido vistos no jogo na etapa 1, e
o diagnóstico fica pronto cedo para ajudar nas outras.

## 12. O que você testa no final

1. **Missões:** abrir algumas no Skyrim e pedir `!missoes`.
2. **Voz e boca:** Lucy, Kael e a companheira com rosto do jogo; atrás de uma parede e numa caverna. Também no Minecraft.
3. **Criar mods:** três ideias suas, conversando.
4. **Multiplayer:** dois PCs, na rede local e na VPN; uma masmorra em dupla; cada um com a sua cópia do loot; "Ir até o host".
5. **Diagnóstico:** um clique, e conferir o relatório.
6. **Conversa:** cortar a fala dela no meio, com fone e com caixa de som; perguntar "o que é aquilo?".
7. **Autônomo:** deixar meia hora sozinho em cada jogo, chamar no meio de uma tarefa e ver se ele volta a ela depois.

Antes de começar, falta fechar no jogo a entrega atual: avatares e envio de objetos mexem no mesmo
plugin que as frentes C, D e F.

## 13. Riscos

| Risco | Efeito | O que fazer |
| --- | --- | --- |
| Tudo numa versão só | Defeito numa frente atrasa as outras | Etapas com condição para avançar; cada frente pode ser desligada |
| Loot copiado para cada um | Mais ouro e itens que no jogo normal | Opção do host para reduzir o ouro; começa sem redução |
| Boneco artificial (V1) | Multiplayer sem graça | Testar primeiro; parar cedo se não convencer |
| Matar a IA e controlar a vida exige funções internas do jogo | Quebra em atualização da Steam | Assinaturas conferidas por versão, como hoje; sem elas, a capacidade não é declarada |
| Inimigos sorteados pelo nível do jogador saem diferentes em cada PC | Um vê bandido, outro vê chefe | O host manda tipo, nível e equipamento; o convidado substitui o dele |
| Save estragado no co-op | Perda de progresso | Save separado, cópia automática, bonecos nunca gravados no save |
| Mais trabalho por quadro no plugin | Queda de FPS | Medir por frente; meta de até 1 ms por quadro para tudo |
| Convidado mal-intencionado | Trapaça ou travamento | Convite, aprovação, limites no host e mensagens com tamanho máximo |
| Placa de vídeo dividida entre jogo, voz, IA e prints | Travadas | Boca e efeitos de som só na CPU; decisões rotineiras do autônomo sem IA; print só quando pedido |
| Autônomo estraga uma construção ou gasta seus itens | Perda no seu mundo | Lugares protegidos, limite de distância, nada do seu baú sem pedir; primeiro teste num mundo separado |
| Autônomo chato ou perdido | Você desliga | Fala pouco, mostra o motivo no Studio, e a Iniciativa tem três níveis |

## 14. Como cheguei aos números

- **Textos do Skyrim:** leitura, sem alterar nada, de `Data\Skyrim - Interface.bsa` (135 arquivos de texto, 9 idiomas). O jogo
  instalado aqui está em inglês e sem mods de tradução. As 694 marcas são de 41.913 textos `_english.strings`.
- **Código conferido:** `Snapshot.cpp`, `Events.cpp`, `Shim.cpp`, `Config.h` e `Cloth.cpp` do plugin; `PartnerGame.cs`,
  `PartnerChronicle.cs` e `OnQuestUpdated.cs` do nativo; `CodingAgent.cs`, `VoiceDirection.cs`, `GamePlayback.cs` e
  `BridgeSupervisor.cs` do host; `CompanionFaceTextures.java`.
- **Conferido para as frentes B e G:** `CompanionVoice.cs`, `AudioSettings.cs`, `PartnerChores.cs`, `PartnerMind.cs`, `UsefulChore.cs`,
  `PartnerSkills.Skyrim.cs` e o exemplo `05-PlayerIA`.
- **Não medido:** consumo de rede, atraso total e qualidade dos modelos ao criar mods são estimativas até os testes.

**Fora deste plano:** o modo execução e o mod compilado para mandar aos amigos ficam no 2º conjunto, a 0.8.0:
[PLANO-EVOLUCAO-2-EXECUCAO.md](PLANO-EVOLUCAO-2-EXECUCAO.md). Para não refazer trabalho, o código novo de voz e autonomia daqui não deve
depender do Studio.
