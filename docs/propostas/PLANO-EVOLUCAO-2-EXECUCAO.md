# Plano do 2º conjunto de evoluções: modo execução e mod compilado

> 23/12/2026. **Só plano; nada foi implementado.** Versão **0.8.0**, uma entrega só, depois da
> [0.7.0](PLANO-EVOLUCAO-MULTIPLAYER.md). Parte do [estudo da compilação](ESTUDO-COMPILAR-MOD.md).

## 1. Resumo

Hoje, para jogar com um mod pronto, você abre a mesma ferramenta que serve para criá-lo. O plano separa as duas coisas:

| | **Studio** | **Execução** (novo) |
| --- | --- | --- |
| Para quê | Criar, editar e testar | Só jogar com mods prontos |
| O que carrega | Editor, compilador, IA de código, Blender, depuração | Bridge, o mod e o que ele usa |
| Janela | Completa | Ícone na bandeja e uma janela pequena |
| O mod | Código, compilado a cada execução | Já compilado |

São três frentes, e cada uma é a base da seguinte:

| Frente | Entrega | Tamanho |
| --- | --- | --- |
| **A. Mod pronto** | Botão **Gerar mod** no Studio: cria um arquivo `.mbmod` | M |
| **B. Modo execução** | ModBridge leve que roda os `.mbmod` | M |
| **C. Mod completo** | O executor vai junto com o mod: o amigo só abre o jogo | G |

A e B já deixam o jogo mais leve para você e permitem mandar mods a quem tem o ModBridge. C é a compilação que você pediu.

## 2. O que fica mais leve, e o que não fica

**Já existe um começo:** `ModBridge.exe --tray` roda o projeto ativo sem criar a janela. Mesmo assim ele carrega o programa do Studio,
compila o projeto ao iniciar e mantém as consultas de status (jogos a cada 2 s, IA a cada 3 s).

| Parte | No modo execução |
| --- | --- |
| Janela do Studio (um navegador embutido) | **Sai** |
| Compilador de C# e ajuda do editor | **Saem**: o mod já vem compilado |
| Programar, Blender, exemplos, painéis de aprendizado e memória | **Saem** |
| Consultas repetidas de status | Trocadas por avisos, ou bem mais raras |
| Captura de tela, áudio, VRChat | Só ligam se o mod usar. O bridge já tem as opções de desligar captura e VRChat |
| Bridge e mod do jogo | **Iguais** |
| **Modelo de IA na placa de vídeo** | **Igual.** O modo execução não deixa a IA mais leve |

Ou seja: a economia é de **memória e processador**. Num mod com IA, o maior peso continua sendo o modelo. O que dá para fazer ali é
**não abrir o motor quando nenhum mod usa IA** e fechá-lo ao sair do jogo, se foi o ModBridge que abriu.

### Metas

**São metas, não medições.** Sua máquina está ocupada com outras implementações, então nenhum número de desempenho de hoje vale. A
medição é a etapa 1, com ela livre.

| Medida, sem contar jogo e motor de IA | Meta |
| --- | --- |
| Memória | Menos da metade do Studio com a janela aberta |
| Processador, sem jogo aberto | Perto de zero (até 0,5% da máquina) |
| Mod pronto depois de abrir | Até 3 s |
| Efeito no FPS | Nunca pior que com o Studio |

**Como medir:** o mesmo mod, 3 vezes em cada caso (Studio aberto, `--tray`, execução), com o jogo simulado e depois com o real. Um roteiro
faz tudo sozinho, para repetir antes e depois.

## 3. Frente A: gerar o mod pronto

**No Studio:** **Gerar mod** → nome, versão, autor, ícone, jogos → opções que o jogador pode mudar → conferência → arquivo.

**Dentro do `.mbmod`** (um zip com outro nome):

- o projeto compilado, sem o código-fonte, a menos que você marque para incluir;
- opções, planos e avatares usados, com os créditos;
- o nativo que ele usa (como o parceiro), na versão certa;
- uma ficha: nome, autor, versão, jogo, capacidades necessárias, se usa IA e a versão mínima do ModBridge.

**Nunca entram:** memória e conversas da companheira, chaves, caminhos do seu PC e nome de usuário. A conferência mostra a lista completa
do que vai.

**No código:** o projeto já é compilado em memória a cada execução. Falta gravar o resultado e o `ProjectHost` aceitar carregar pronto.

**Pronto quando:** os exemplos e os nativos geram `.mbmod` e se comportam igual ao projeto original no jogo simulado; e uma busca pelo nome
do usuário dentro do arquivo não acha nada.

## 4. Frente B: modo execução

### 4.1 Como você usa

- **Dois cliques num `.mbmod`:** mostra nome, autor e o que ele usa (tela, microfone, IA, arquivos) e pergunta se quer instalar.
- **Janela pequena:** lista de mods com ligar e desligar, opções de cada um, jogo conectado e **Abrir no Studio**.
- **Bandeja:** ligar, parar, silenciar a voz, sair.
- **Abre com o jogo:** fica adormecido, acorda quando o jogo conecta, liga os mods dele e volta a dormir quando você sai.
- **No Studio:** botão **Jogar**, que gera o mod, fecha o Studio e passa para o modo execução.

### 4.2 Como é feito

- **Programa novo e separado**, `ModBridge.Player`, sem WPF, navegador embutido ou compilador. Só esconder a janela do Studio não basta: os
  pedaços pesados continuariam carregados, e a frente C precisa de um executável pequeno.
- Para você continua sendo **um ModBridge só**: ele vai dentro do pacote e a tela inicial pergunta **Criar** ou **Jogar**.
- Aproveita o que existe: `BridgeSupervisor`, `ProjectHost`, memória e voz. O `ModBridge.Host` já roda projetos sem o Studio e serve de ponto de
  partida.
- Hoje o serviço de voz e microfone só é ligado pelo Studio, e a biblioteca de scripts depende do compilador. **Separar os dois é a maior
  parte do trabalho.**
- **Studio e execução nunca rodam o mesmo mod ao mesmo tempo.** Ao abrir o Studio, a execução passa a vez. A memória da companheira é a mesma
  nos dois.
- A janela pequena usa controles do próprio Windows, não navegador.

### 4.3 Vários mods juntos

Podem rodar vários, desde que não disputem a mesma coisa. Se dois controlam a companheira ou o jogador, a tela avisa e pede para escolher
um. Um mod com erro é desligado sozinho, sem derrubar os outros.

**Pronto quando:** atinge as metas do §2; roda 2 horas de jogo sem a memória crescer sem parar; trocar entre Studio e execução não perde
lembranças; e o parceiro com IA, voz e microfone funciona como no Studio.

## 5. Frente C: o mod completo

O mesmo `.mbmod` com o `ModBridge.Player` junto. O jogo abre o executor ao iniciar e o fecha ao sair.

- **Minecraft primeiro:** um `.jar` na pasta de mods, com Fabric.
- **Skyrim depois:** um `.zip` para o gerenciador de mods, com SKSE64 instalado pelo amigo.
- **Um executor para todos.** O primeiro mod instala; os próximos usam o mesmo. Sem isso, dois mods disputariam as mesmas portas.
- **Com IA:** o amigo ainda precisa do motor-llm ou de uma chave dele. Sem isso, o mod roda no modo sem IA e avisa.
- **Só Windows.**

**Teste antes de construir:** um `.jar` que abre e fecha o executor num PC sem ModBridge, com o antivírus do Windows ligado. **Se for barrado,
eu paro e você decide:** assinatura digital, que é paga, ou um instalador pequeno do modo execução mais o `.mbmod`.

**Pronto quando:** num PC limpo, o amigo põe o arquivo na pasta, abre o jogo e o mod funciona; ao fechar o jogo, nenhum processo sobra; e
dois mods completos funcionam juntos.

## 6. Etapas

| Etapa | Conteúdo | Só avança se |
| --- | --- | --- |
| 1 | Medir o consumo de hoje, com a máquina livre; teste do antivírus (§5) | Números e resultado mostrados a você |
| 2 | A: formato `.mbmod`, gerar e carregar pronto | Compila; mesmo comportamento no jogo simulado |
| 3 | B: separar compilador e voz do Studio; `ModBridge.Player` | Compila; o Studio continua igual |
| 4 | B: janela pequena, bandeja, abrir com o jogo, **Criar** ou **Jogar** | Compila |
| 5 | C: Minecraft, depois Skyrim | Compila; passou no teste da etapa 1 |
| 6 | Testes longos, medição repetida e pacote | Sem falhas abertas, ou listadas no relatório |
| 7 | Teste dentro dos jogos e num PC limpo | Critérios de pronto |

**Por que depois da 0.7.0:** ela muda a voz, o parceiro e o contrato com o jogo, que são o que vai dentro do mod. Um cuidado já vale nela:
**código novo de voz e autonomia não deve depender do Studio.** Isso evita refazer na 0.8.0.

## 7. Riscos

| Risco | O que fazer |
| --- | --- |
| Antivírus barra o mod completo | Teste na etapa 1; A e B não dependem disso |
| Separar o compilador quebra o Studio | Etapa própria, com os testes atuais do Studio |
| Economia menor que o esperado | Medir antes; se quase todo o peso for a IA, você fica sabendo na etapa 1 |
| Mod antigo num ModBridge novo | Versão mínima na ficha e mensagem clara; gerar de novo no Studio |
| Mod malicioso de terceiros | Mostrar autor e o que ele usa antes de instalar. **Não é uma proteção:** o mod roda com as suas permissões |
| Sites de mods recusam executáveis | Publicar só o `.mbmod`; confirmar as regras de cada site |

## 8. Decisões

**Tomadas por você**

1. A compilação fica no 2º conjunto de evoluções.
2. O ModBridge ganha um modo execução, que só roda mods prontos e é o primeiro passo para a compilação.

**Que adotei, e você pode mudar**

1. O amigo pode instalar o ModBridge uma vez (A e B); o arquivo único (C) vem em seguida, na mesma versão.
2. O foco é compartilhar com amigos. Publicar em sites fica para depois.
3. Mods com e sem IA são aceitos, mas a IA nunca vai dentro do arquivo.
4. O código-fonte não vai junto, a menos que você marque.

**Ideias que ficaram da conversa anterior**, fora deste plano até você confirmar: "onde a gente parou?", diário da aventura, relação que
evolui, companheira conversando com os dois jogadores no co-op e voz entre amigos.
