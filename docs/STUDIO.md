# ModBridge Studio — Guia do usuário

O **ModBridge Studio** é a IDE do ModBridge para escrever, validar e executar as interações em C#, Lua ou TypeScript:
uma janela própria (.NET 10 + WebView2) com o editor **Monaco** embutido, projetos organizados em
pastas por tipo de componente, cores e validação feitas pelo compilador C# (Roslyn) e execução
integrada ao bridge (executar/parar, console, eventos ao vivo, sessão).

> **Situação:** verificado na v0.2 ([VERIFICACAO-v0.2.md](VERIFICACAO-v0.2.md)). Contrato em
> [STUDIO-CONTRACTS.md](STUDIO-CONTRACTS.md). Para usar: o `ModBridge.exe` (gerado por `tools/publish.ps1`
> ou baixado da release) ou, em desenvolvimento, `dotnet run --project host/src/ModBridge.Studio`.

Veja também: [COMO-RODAR.md](COMO-RODAR.md) (bridge, mock, host), [SCRIPTS.md](SCRIPTS.md)
(a API usada dentro dos projetos) e [IA.md](IA.md) (IA local pelo motor-llm: perfis, cérebros, painel IA).

## Sumário

1. [Abrir o Studio](#1-abrir-o-studio)
2. [Projetos](#2-projetos)
3. [Novo arquivo por tipo (modelos)](#3-novo-arquivo-por-tipo-modelos)
4. [O editor](#4-o-editor)
5. [Executar o projeto](#5-executar-o-projeto)
6. [Exemplos](#6-exemplos)
7. [Atalhos](#7-atalhos)
8. [Configurações](#8-configurações)
9. [Problemas comuns](#9-problemas-comuns)
10. [Nativos e opções](#10-nativos-e-opções)
11. [Arquivos de IA e Abrir com IA](#11-arquivos-de-ia-e-abrir-com-ia)
12. [Servidor MCP](#12-servidor-mcp)

## 1. Abrir o Studio

Requisitos: os de [COMO-RODAR.md §2](COMO-RODAR.md#2-requisitos) (.NET SDK 10) mais o **WebView2
Runtime** (já vem no Windows 11; no Windows 10 pode ser preciso instalar). No primeiro build é
preciso internet: o build baixa o `monaco-editor` 0.58.0 do registro npm, confere o SHA-512 e guarda
em cache (`obj/`). Depois disso o Studio funciona sem internet: a interface é servida localmente.

```powershell
dotnet run --project host/src/ModBridge.Studio
```

Para executar projetos, deixe um bridge rodando (com `--mock` para testar sem jogo):

```powershell
bridge\target\release\modbridge-bridge.exe --mock
```

## 2. Projetos

Um projeto é uma pasta com o manifesto `modbridge.project.json` e estas pastas:

| Pasta | O que vai nela | Tipo de componente |
| --- | --- | --- |
| `Principal/` | A lógica que roda o tempo todo: preparar o mundo ao iniciar, laço por tick, reações gerais | Classes `IModScript`/`ModScript` (`OnStart`, `OnTick`, `OnEvent`, `OnStop`) |
| `Eventos/<tipo>/` | Uma subpasta por tipo de evento (`Eventos/companion.interact/`, `Eventos/entity.died/`, `Eventos/entity.*/`) com os handlers daquele evento | `[OnEvent("<tipo>")]` + `IEventHandler` |
| `Acoes/Sincronas/` | Ações instantâneas com nome: decidem e disparam, sem esperar o jogo | `[Action("nome")]` + `ISyncAction` |
| `Acoes/Assincronas/` | Ações com nome que esperam o jogo e duram vários ticks; canceláveis | `[Action("nome")]` + `IAsyncAction` |
| `Cerebros/` | **Cérebros** de IA local: a cada ciclo percebem o jogo, pedem uma decisão ao motor-llm e agem ([IA.md §8](IA.md#8-cérebros)) | `[Brain("nome")]` + `Brain<T>` (ou `Brain`, decisão em texto) |
| `Conexoes/` | O que fazer quando a sessão do jogo conecta ou cai | `IConnectionHandler` |
| `Compartilhado/` | Helpers, constantes e tipos usados pelas outras pastas | Classes comuns |

O manifesto guarda nome, descrição, versão do SDK, intervalo de tick (`tickMs`, padrão 50), a
sessão (`session` vazio = a única conectada) e, opcionalmente, a seção `ai` com os perfis de IA local
([IA.md §4](IA.md#4-perfis-ai-no-manifesto); a IA do projeto se troca em **Opções**). Todos os `.cs` do projeto (menos `bin/`, `obj/`,
`.state/` e `.studio/`) são compilados **juntos**, então qualquer arquivo enxerga os outros.

### Ações síncronas × assíncronas

A diferença é **se a ação pode esperar o jogo**:

- **Síncrona** roda inteira na hora, dentro do tick de quem a chamou. Ela não espera respostas do
  jogo: comandos saem com `ctx.Fire(...)`, que dispara sem esperar e manda eventuais erros para o
  Console. Exemplo: "virar dia" (ajusta a hora e pronto), "alternar modo do companheiro" (muda um
  valor em `ctx.State`).
- **Assíncrona** pode dar `await` no jogo, esperar tempo e durar vários ticks, e pode ser
  cancelada. Exemplo: "patrulha" (anda até um ponto, espera, anda até o próximo, até ser
  cancelada), "onda de inimigos" (cria inimigos, espera todos morrerem, mostra o placar).

```csharp
[Action("virar-dia")]                       // Acoes/Sincronas/
public sealed class VirarDia : ISyncAction
{
    public void Run(ScriptContext ctx, ActionArgs args) =>
        ctx.Fire(() => ctx.Session.World.SetTimeAsync(args.Get("ms", 0L)), "SetTime");
}

[Action("patrulha")]                        // Acoes/Assincronas/
public sealed class Patrulha : IAsyncAction
{
    public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
    {
        var npc = args.Get<string>("npc");
        var inicio = (await ctx.Session.Npcs.GetAsync(npc, ct)).Position;
        while (!ct.IsCancellationRequested)
        {
            await ctx.Session.Npcs.MoveToAsync(npc, inicio + new Vec3(5, 0, 0), ct: ct);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            await ctx.Session.Npcs.MoveToAsync(npc, inicio, ct: ct);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
    }
}
```

Usar `await`, `.Result` ou `.Wait()` numa ação síncrona gera o aviso `MB0004`. Mais detalhes,
concorrência (`Replace`, `Queue`, `Parallel`, `Skip`) e como chamar ações:
[SCRIPTS.md §6.4](SCRIPTS.md#64-ações-síncronas--assíncronas).

### Criar, abrir e salvar

- **Novo projeto:** escolha uma pasta e um nome; o Studio cria o manifesto e as pastas padrão.
- **Abrir projeto:** escolha a pasta (a que contém `modbridge.project.json`). **Projetos
  recentes** ficam listados para abrir com um clique.
- **Explorador do projeto:** mostra as pastas acima, com ícone por tipo. Pelo explorador você cria,
  renomeia e exclui arquivos.
- **Abas:** um arquivo por aba. **Salvar** (Ctrl+S) e **Salvar tudo**. Com o projeto rodando,
  salvar recarrega o código na hora (hot reload).
- Pastas sem `modbridge.project.json` (os scripts soltos de `host/scripts/`) continuam rodando pelo
  `ModBridge.Host`; no Studio, trabalhe com projetos.

## 3. Novo arquivo por tipo (modelos)

"Novo arquivo" pergunta o tipo e cria o arquivo na pasta certa, já com o esqueleto:

| Tipo | Pasta | Conteúdo inicial |
| --- | --- | --- |
| Ação principal | `Principal/` | `public sealed class X : ModScript` com `OnStart` e `OnTick` comentado |
| Ação de evento | `Eventos/<tipo>/` | `[OnEvent("<tipo>")] public sealed class X : IEventHandler` |
| Ação síncrona | `Acoes/Sincronas/` | `[Action("x")] public sealed class X : ISyncAction` |
| Ação assíncrona | `Acoes/Assincronas/` | `[Action("x")] public sealed class X : IAsyncAction` |
| Cérebro | `Cerebros/` | `[Brain("x", EveryMs = 3000, WakeOn = ["player.chat"])] public sealed class X : Brain<X.Decisao>` com `SystemPrompt`, `Perceive` e `ActAsync` |
| Conexão | `Conexoes/` | `public sealed class X : IConnectionHandler` |
| Compartilhado | `Compartilhado/` | `public static class X { }` |

Na **ação de evento** você escolhe o tipo numa lista: o catálogo de eventos
([SCRIPTS.md §7](SCRIPTS.md#7-catálogo-de-eventos)) mais o que a sessão conectada suporta. Os
modelos são os mesmos usados pelos testes (`ProjectTemplates` em `ModBridge.Scripting`).

## 4. O editor

### 4.1 Cores

Em **Lua e TypeScript**, as cores são as do Monaco. O TypeScript tem completar e erros de tipo; o Lua completa e explica os nomes da
API, mas não confere tipos. Os erros do motor e as regras `MB` aparecem no painel Problemas nas três linguagens. A linguagem é
escolhida em **Novo projeto** e em **Criar mod** ([SCRIPTS.md §13](SCRIPTS.md#13-lua-typescript-e-javascript)).

Em C#, as cores vêm **só** da classificação do compilador (Roslyn), não de uma lista de palavras. Na
prática:

- Palavras-chave contextuais (`var`, `async`, `await`, `value`, `record`, `get`, `set`, `init`,
  `yield`, `nameof`, `where`...) só ficam coloridas **onde o compilador as trata como
  palavra-chave**. Uma variável chamada `value` ou um método chamado `record` aparecem com a cor
  de variável/método.
- Comentários, strings, números e diretivas também vêm do Roslyn (o tokenizador próprio do Monaco
  para C# fica desligado).
- Tipos, métodos, propriedades, parâmetros, campos, enums, namespaces etc. têm cores próprias;
  membros `static` são marcados à parte.

### 4.2 Validação e regras MB

A validação roda **enquanto você digita**: erros e avisos aparecem sublinhados no código e
listados no painel **Problemas** (para o arquivo e para o projeto inteiro). Além dos diagnósticos
do compilador (`CSxxxx`), o Studio tem regras próprias do ModBridge:

| Id | Severidade | Regra |
| --- | --- | --- |
| `MB0001` | aviso | Classe em `Eventos/<tipo>/` sem `[OnEvent]`, ou com tipo diferente do nome da pasta |
| `MB0002` | aviso | Tipo de evento desconhecido (fora do catálogo e sem curinga) |
| `MB0003` | aviso | `ISyncAction` fora de `Acoes/Sincronas/` ou `IAsyncAction` fora de `Acoes/Assincronas/` |
| `MB0004` | aviso | Ação síncrona com `await`, `.Result`, `.Wait()` ou `GetAwaiter().GetResult()` |
| `MB0005` | erro | Dois `[Action]` com o mesmo nome no projeto, ou dois `[Brain]` com o mesmo nome |
| `MB0006` | informação | `IEventHandler`/`ISyncAction`/`IAsyncAction`/`IConnectionHandler` sem o atributo exigido, derivada de `Brain<T>` sem `[Brain]`, ou classe abstrata/não pública (o runtime ignora) |
| `MB0007` | aviso | Cérebro (derivada de `Brain<T>`) fora de `Cerebros/` |
| `MB0008` | aviso | Perfil de IA desconhecido: `[Brain(Profile = "x")]`, `ctx.Ai("x")` ou `.Profile("x")` com um nome que não está em `ai.profiles` do manifesto (nem é `padrao`) |
| `MB0009` | aviso | `WakeOn` com tipo de evento desconhecido (fora do catálogo e sem curinga) |
| `MB0010` | aviso | Cérebro com `Tools` e decisão tipada (`Brain<T>` com `T` ≠ `string`): as ferramentas são ignoradas |

### 4.3 Formatação e auto-indentação

- Ao digitar `}`, `;` ou Enter, a linha é indentada e formatada automaticamente.
- **Formatar documento:** Shift+Alt+F (formata o arquivo inteiro).
- **Formatar ao salvar:** opção nas configurações.

### 4.4 Autocomplete, ajuda de assinatura e hover

- **Autocomplete** (lista de sugestões com documentação sob demanda) e **ajuda de assinatura**
  (parâmetros do método enquanto você digita) vêm do Roslyn e conhecem o SDK do ModBridge.
- **Hover:** passe o mouse sobre um símbolo para ver tipo e documentação.
- **Desligar o autocomplete:** nas configurações. Padrão: ligado.

**Desligado, não roda nem em segundo plano.** Com o autocomplete desligado, o editor remove os
provedores de sugestão e de ajuda de assinatura e não envia nenhuma requisição desses tipos; o
serviço de linguagem não cria nem aquece o mecanismo de sugestões (as chamadas retornam vazio sem
tocar nele) e cancela o que estiver em andamento. Cores, validação, formatação e hover continuam
funcionando.

## 5. Executar o projeto

O painel **Execução** (à direita) começa fechado e lembra se você o deixou aberto. Abra pelo botão no canto da barra de
cima, por Ctrl+Alt+B ou clicando em **Bridge** ou **Ativo** na barra de status.

1. **Conectar ao bridge:** é automático; a barra de status mostra a conexão. Para reconectar à mão: painel Execução ›
   Avançado.
2. **Escolher o jogo:** com um jogo só, ele é usado. Com vários e nenhum escolhido, o painel Execução abre sozinho com a
   lista (`mock-1`, `minecraft-1`...).
3. **Executar / Parar:** compila o projeto, carrega e chama `OnStart` dos scripts principais e
   `OnConnectedAsync` das conexões; parar chama `OnStop` e salva o estado em `<projeto>/.state/`.
4. **Hot reload:** com o projeto rodando, salvar recompila e troca o código na hora, preservando o
   `ctx.State` de cada componente. **Erro de compilação** não derruba nada: a versão anterior
   continua rodando e os erros aparecem em Problemas e no Console.
5. **Executar ação** (painel Execução): lista as ações do projeto (`[Action]`) e roda a escolhida. Útil
   para testar uma ação isolada (projete as ações para terem padrões razoáveis sem argumentos).

Painéis:

| Painel | Mostra |
| --- | --- |
| **Console** | Log dos scripts (`ctx.Log`), da compilação e erros de execução com `arquivo:linha` |
| **Eventos** | Eventos da sessão ao vivo, com filtro por tipo |
| **Problemas** | Diagnósticos do compilador e regras MB |
| **IA** | Vista **Chamadas**: cada pedido à IA local (hora, origem, perfil → modelo, resultado, ms, tokens; ao expandir: system, contexto, prompt, miniatura do print, resposta e ferramentas). Vista **Cérebros**: os cérebros do projeto com iniciar/parar/acordar/"só registrar" e a última decisão. Vista **Memória**: o que os personagens do projeto lembram (`ctx.Memory`), com apagar item e limpar |
| **Aprendizado** | Os reflexos do projeto (`[Reflex]`, pasta `Reflexos/`) e o que cada um aprendeu: **Agora** (ao vivo), **Decisões** (com o porquê), **Pesos**, **Impactos**, **Bom senso**, **Curva** e **Sugestões** (do nível 4, para aceitar ou recusar), mais modo treino, pontos de restauração, exportar/importar, reprocessar e zerar ([abaixo](#aprendizado-dos-reflexos-painel-aprendizado)) |
| **Planos** | O plano ativo de cada agente, passo a passo (status, tempo, alternativa usada, motivo da falha), as revisões do nível 4 ("Refletir") e **Cancelar plano**; abas **Reflexões**, **Lições**, **Receitas** e **Histórico** ([abaixo](#planos-dos-agentes-painel-planos)) |

Contra o **mock** (sem jogo): bridge com `--mock`, sessão `mock-1`. Todos os exemplos rodam
assim (os de uma pasta de jogo, como `minecraft/`, também — o que for do jogo só não tem efeito). Contra um **jogo**: bridge sem `--mock` e o jogo com o shim conectado; veja a página do
jogo em [docs/jogos/](jogos/README.md). Com `--mock` e um jogo ao mesmo tempo existem duas
sessões: escolha a certa.

O mesmo projeto também roda fora do Studio:
`dotnet run --project host/src/ModBridge.Host -- --project <pasta>` ([COMO-RODAR.md §7](COMO-RODAR.md#7-rodar-o-host-de-scripts)).

### IA local (motor-llm)

O Studio mostra e controla a IA local ([IA.md](IA.md)); o motor (`MotorLLM.exe`) é opcional:

- **Barra de status:** item **IA** com um ponto colorido e o modelo (ou "fechado"); o clique abre **IA e modelos**.
- **Painel IA:** as vistas **Chamadas** (o rastro de cada pedido: dá para ver exatamente o que foi ao modelo),
  **Cérebros** (iniciar, parar, acordar, "só registrar" — decide sem agir — e a última decisão) e **Memória** (abaixo).
- **IA e modelos** (barra de cima, barra de status e bandeja) é o único lugar para ligar a IA, escolher a **IA padrão** e
  testá-la. Também permite os modelos online e mostra os modelos do computador, com **Carregar** (placa `gpu:0`, `gpu:1` ou
  `cpu`) e **Descarregar**. Placas e caminho do motor ficam em Avançado.
- **IA de um projeto:** em **Opções**, a primeira linha é **IA deste projeto**. "A padrão" segue a de IA e modelos. Na
  primeira troca, o Studio guarda o manifesto como era em `.studio/modbridge.project.antes-ia.json`.
- **Criar mod, Programar e Blender** usam a IA do projeto e mostram qual é. Para usar outra só neles: IA e modelos › "Outra IA
  para Criar mod, Programar e Blender".
- **Perfis de IA do código** (Opções › Avançado): só para scripts que citam um perfil pelo nome, com instruções, limites e
  reserva próprios (seção `ai` do manifesto).
- **Modelos online (opcional):** por padrão nada sai do computador. Em **IA e modelos › Modelos online**,
  "Ler e permitir…" mostra o **texto do aceite que vem do motor-llm** (o mesmo da tela dele) e, se
  você aceitar, registra **no motor** (que é quem guarda e confere o aceite, para todos os programas). Escolher um
  modelo online (`provedor:modelo`) em qualquer lista de IA sem o aceite abre esse
  diálogo; recusar desfaz a escolha. Os modelos online aparecem com o **selo do provedor** e "dados saem do
  computador"; aceito, um deles pode ser o modelo padrão do ModBridge. **Revogar** corta na hora (e o padrão do
  ModBridge online volta ao padrão do motor). As chaves dos provedores ficam só na tela do motor. No painel IA →
  Chamadas, as chamadas online mostram o provedor e o custo estimado. Detalhes: [IA.md §4.2](IA.md#42-modelos-online-opcional).
- **Bandeja:** a linha da IA na dica ("IA: pronta — …", "IA: motor-llm fechado") e "Abrir motor-llm" quando o
  caminho do app é conhecido.

### Onde ver a memória e o aprendizado

O que o personagem **lembra** (memória) e o que ele **aprende** (reflexos) fica salvo entre uma execução e outra, numa
pasta de dados. Para chegar lá:

- **Abas de baixo:** o último grupo, com **IA** (a memória é uma vista dela), **Planos** e **Aprendizado**.
- **Explorador:** o nó **Dados do personagem**, no topo da árvore, com **Memória**, **Aprendizado (reflexos)** e
  **Abrir pasta de dados**. O clique direito também abre só a memória ou só o aprendizado no Explorer do Windows.
- **Tela inicial:** a linha "Personagem pronto: Nativos. O que ele lembra: Memória. O que aprende: Aprendizado."

A **pasta de dados** é `<projeto>/.state`. Num projeto que **usa um nativo**, ela fica na pasta de dados do ModBridge,
`<ModBridgeHome>/nativos/<id>/.state` (por exemplo, `%LOCALAPPDATA%\ModBridge\nativos\parceiro-ia\.state`), porque o
código do nativo é só leitura. Lá dentro: `memoria/` (JSON, um arquivo por personagem) ou `memoria.db` (SQLite), conforme
a seção `memory` do manifesto, e `aprendizado/<reflexo>/`. Se o projeto ainda não rodou, a pasta pode não existir:
**Abrir pasta de dados** a cria vazia e avisa.

**Painel de baixo maior:** o botão no fim da barra de abas do painel (ícone de maximizar/restaurar) ou um **duplo
clique na barra de abas** faz o painel ocupar a área do editor; repetir restaura. O Studio lembra a escolha, e abrir um
arquivo traz o editor de volta. Na primeira vez que a aba Aprendizado abre, um painel baixo (menos de 320 px) cresce para
cerca de 45% da janela, para os **Pesos** e a **Curva** caberem.

### Memória dos personagens (painel IA → Memória)

O que os personagens do projeto lembram entre uma execução e outra (`ctx.Memory("Lia")`, por mundo, ou
`ctx.Memory("Lia", global: true)`, para todos os mundos):

- **Lista** à esquerda, agrupada por mundo (a memória global fica à parte, no fim), com quantos fatos, episódios e
  relações cada personagem tem e quando mudou ("atualizado há 2 min").
- Ao escolher uma: o **resumo** (os episódios antigos resumidos), os **fatos** (chave → valor), as **relações** (a
  afinidade de -1 a 1 numa barra que sai do meio — verde para amizade, vermelha para inimizade —, encontros, quando viu
  por último e a última nota) e os **episódios**, mais novos primeiro (hora, tipo, sobre quem, importância e o texto).
- A lixeira de cada linha apaga **um item**; **Limpar memória** apaga tudo daquele personagem (pede confirmação).
- Com o projeto **rodando no Studio** (F5 ou em segundo plano) a aba mostra a memória **ao vivo** e se atualiza a cada
  3 s enquanto estiver visível; apagar mexe na mesma memória que os scripts estão usando (limpar a deixa vazia e os
  scripts continuam a partir do zero). Com o projeto **parado**, ela é lida do disco (`.state/memoria/` em JSON ou
  `.state/memoria.db` em SQLite, conforme a seção `memory` do manifesto). Limpar apaga a memória do disco e o personagem
  sai da lista até lembrar de algo de novo.
- A linha de cima mostra **onde fica** (JSON ou SQLite e o caminho) e o botão **Abrir a pasta** (JSON) ou **Abrir o
  arquivo** (SQLite), que mostra a memória no Explorer do Windows. Se nada foi gravado ainda, abre a pasta de dados.

### Aprendizado dos reflexos (painel Aprendizado)

Um **reflexo** é o cérebro rápido do personagem: uma classe `[Reflex]` na pasta `Reflexos/` que, a cada tick, percebe a
situação, escolhe uma ação e aprende com o resultado (proposta em
[propostas/APRENDIZADO-3-NIVEIS.md](propostas/APRENDIZADO-3-NIVEIS.md); a IA do nível 2 em [IA.md](IA.md)). O painel
**Aprendizado** (embaixo, a última aba) mostra e ajusta o que cada reflexo aprendeu:

- **Lista** à esquerda: cada reflexo com a tarefa no motor, quantas decisões, a recompensa média recente, a exploração,
  o selo **treino** e o estado do **nível 2** (o motor-llm: disponível ou não, latência, % de respostas no prazo,
  chamadas e o último erro).
- **Agora** (ao vivo): quem decidiu (reflexo, motor ou emergência), a ação atual e até quando vale a tática do motor,
  as características da situação com o rótulo e uma barra com a nota de cada ação (verde para a direita = boa, vermelha
  para a esquerda = ruim). Ações bloqueadas aparecem apagadas, com o motivo; com o motor, também a probabilidade final
  (**Motor**) e a só do modelo (**LLM**).
- **Decisões**: linha do tempo, mais novas primeiro (hora, nível, ação, "explorou", "não executada", "aberta" e o total
  da recompensa). Ao abrir uma: a situação, as alternativas com nota e probabilidades, as recompensas que chegaram
  depois (impacto, valor, detalhe e quanto tempo depois), o total **G** e **Por que fez isso?** (as características que
  mais pesaram). **Carregar mais** busca as mais antigas (até 500 na tela).
- **Pesos**: o mapa característica = valor × ação, em cor divergente (vermelho = ruim, verde = bom, cinza = neutro; o
  número com sinal vai sempre junto), com a evidência (**n**) de cada linha e de cada célula, filtro e ordem. Clicar
  numa célula abre um editor pequeno: mudar o valor, **Travar** (o aprendizado não mexe mais nele) e **Destravar**.
  Linhas com peso travado têm o selo **travada**.
- **Impactos**: o que é bom ou ruim — valor, janela, meia-vida e ativo, editáveis; o selo **alterado** marca o que
  mudou em relação ao código e **voltar ao padrão** desfaz. Mudou um impacto? **Reprocessar** recalcula o histórico com
  a tabela nova.
- **Bom senso**: os pesos iniciais (editáveis, com **alterado** e **voltar ao padrão**) e as regras **proibir** e
  **emergência** do código (só leitura).
- **Curva**: recompensa média e exploração por minuto (15 min a 24 h), em dois gráficos com o mesmo eixo do tempo; o
  mouse mostra os valores e **Ver os números** abre a tabela.
- **Sugestões**: depois de cada luta, o nível 4 ("Refletir", [propostas/NIVEL-4-E-PLANOS.md §9.3](propostas/NIVEL-4-E-PLANOS.md#93-sugestões-de-pesos-depois-de-cada-luta))
  pode sugerir até 3 ajustes do reflexo — o valor de um **impacto** ou um peso do **bom senso**. Cada sugestão mostra o
  que muda (**atual → sugerido**, com a diferença), **por quê** e quando. **Aceitar** aplica como um ajuste feito à mão
  (vale na hora e fica no manifesto, seção `"learning"`); **Recusar** descarta. Os dois pedem uma confirmação curta.
  **Nada é aplicado sozinho.** O número de pendentes aparece na própria aba.
- **Barra do reflexo**: **Modo treino** (explora mais para aprender mais rápido, nunca em perigo crítico),
  **Restauração…** (pontos de restauração: criar com rótulo, voltar, apagar), **Exportar…** (pasta + nome do arquivo),
  **Importar…** (caminho do arquivo exportado), **Reprocessar…** (confirma e mostra quantas decisões e o que foi ao
  motor) e **Zerar…** (confirma, com a opção "também no motor"). Importar, reprocessar e zerar oferecem criar um ponto
  de restauração antes.
- Com o projeto **rodando no Studio** (F5 ou em segundo plano) o painel é **ao vivo**: Agora a cada 0,5 s e Decisões a
  cada 2 s, só enquanto o painel está à vista. **Parado**, mostra o que está gravado, com o aviso "Rode o projeto para
  ver ao vivo". Os ajustes (impactos, bom senso, travas, modo treino) valem na hora e ficam no manifesto do projeto,
  seção `"learning"` (também num nativo vinculado, sem virar cópia).
- O projeto **tem** reflexos mas a lista está vazia: ele ainda não rodou. O painel diz "Rode o projeto (F5) para começar
  a aprender; o que ele aprende fica salvo e aparece aqui", com **Executar (F5)** e **Abrir pasta de dados**.
- Projeto **sem** reflexos: o painel diz que não há nada para aprender ali, explica a pasta `Reflexos/`, oferece **Novo
  reflexo…**, o link para a documentação e lembra que um nativo (o parceiro) já vem com reflexos.

### Planos dos agentes (painel Planos)

Um pedido de tarefa ("pega 3 de ferro pra mim") vira um **plano**: uma lista de passos (fazer uma picareta, minerar,
voltar…), montada a partir de uma **receita** pronta ou composta pela IA. O **nível 4 ("Refletir")** confere de tempos em
tempos se o plano está dando certo e decide seguir, reforçar, ajustar, replanejar, desistir ou perguntar ao dono
(proposta em [propostas/NIVEL-4-E-PLANOS.md](propostas/NIVEL-4-E-PLANOS.md)). O painel **Planos** (embaixo, ao lado de
IA) mostra tudo isso:

- **Plano ativo**: um cartão por agente com o **objetivo**, o **pedido** original e de quem, a origem (receita, composto
  pela IA ou replanejado) e os **passos**, cada um com um ícone de status — feito, pulado, rodando (girando), parado,
  falhou, **alternativa usada** —, o tempo do passo (o do passo atual anda sozinho), o andamento que a habilidade
  informa e o **motivo** da falha. Passar o mouse num passo mostra as condições ("pular se", "pronto quando"), o prazo e
  as alternativas. Embaixo, as **revisões do nível 4**: o veredito com cor (seguir, reforçar, ajustar, replanejar,
  desistir, perguntar), o motivo e a fala dita no chat. Quando ele pergunta algo, o cartão avisa que espera o "sim" ou
  "não" do dono. **Cancelar plano** (pede confirmação) para o passo atual e encerra o plano.
- **Reflexões**: a linha do tempo do nível 4, mais novas primeiro — hora, agente, **gatilho** (depois da ordem, passo
  parado, passo falhou, tarefa longa, fim de luta), **veredito**, motivo, fala, tempo e tokens da chamada à IA, e a lição
  que ela gerou.
- **Lições**: o que o personagem aprendeu refletindo (memória global, até 30; as mais velhas saem). Elas entram no
  prompt dos níveis 3 e 4.
- **Receitas**: nome, descrição e origem. As em **JSON** (`Planos/*.json` no projeto) têm **Abrir no editor**; as de
  **código** (C#) têm o selo **só leitura** (e **Ver código**, quando o caminho é conhecido). Uma JSON com o mesmo nome
  vence a de código (a de código aparece como "substituída"). Num projeto que usa um nativo, as JSON do nativo abrem só
  para leitura (editar = **Tornar seu**).
- **Histórico**: as últimas 50 execuções (`.state/planos/historico.jsonl`) com agente, objetivo, resultado, passos
  feitos e duração; clicar numa abre os passos, as revisões e o motivo da falha.
- Com o projeto **rodando no Studio** (F5 ou em segundo plano) o painel é **ao vivo**: o plano ativo a cada 1 s e as
  outras abas a cada 4 s, só enquanto o painel está à vista (fora dele, o número de planos ativos na aba se atualiza a
  cada 5 s). **Parado**, a aba Plano ativo diz "Parado" (com **Executar (F5)**) e as outras mostram o que está gravado.
- Rodando, mas **sem plano**: "Nenhum plano agora. Peça uma tarefa ao parceiro; o plano aparece aqui."

A linha **Agora**, no alto, aparece quando o personagem age por conta própria (Iniciativa em `autônomo`): o que ele faz, por quê e o
que vem depois, com os botões **Parar** e **Pode ir**.

### Jogar com amigos (botão Amigos)

Funciona no Skyrim, no Cyberpunk 2077 e no [Dark Souls III](jogos/darksouls3/README.md#jogar-com-amigos). No Skyrim, de 2 a 8 pessoas, cada uma no seu computador, na mesma rede, por Hamachi, Radmin VPN ou parecido, ou por um link. Todos precisam da mesma
versão do jogo, do ModBridge e dos mesmos plugins; se algo diferir, a tela diz o quê.

1. Quem recebe os amigos (o **host**) clica em **Amigos**, escolhe o jogo, que pode estar fechado, e o tamanho (até 2, 4 ou 8; o padrão é 4) e
   abre a sala. Quem já está num save é visto pelos amigos; quem não está pode usar **Abrir o jogo** ali mesmo. Se o Windows perguntar, permita a rede. Com mais de 4, o host precisa de internet com bom envio (8 Mbit/s).
2. Mande o convite. Ele vale só para aquela sala, e o host ainda aprova cada entrada.
3. O amigo cola o convite, com o jogo aberto ou fechado. Antes de entrar, a tela mostra o jogo, quantas pessoas estão na sala, as versões, as regras
   e o que estiver diferente. Aí ele clica em **Entrar**, e o Studio copia antes os saves mais novos dele.

- **Quem manda é o host:** vida e morte dos inimigos, loot, hora, clima e fogo amigo, que começa desligado.
- **Regras:** já vêm com um bom padrão. Para mudar, o host abre **Regras e rede** antes de abrir a sala, ou **Regras da sala** depois.
  Só aparecem as que funcionam no jogo aberto; no Skyrim não há escolha de itens nem de experiência.
- **Loot:** no padrão, cada um recebe a sua cópia, uma vez só. Item largado no chão é um só: o primeiro que pegar leva.
- **Lutar e saquear juntos** só vale na região em que o host está. Fora dela, use **Ir até o host** (não funciona em combate).
- **Fechar o jogo não acaba com a sala.** Ela mostra onde cada um está: jogo fechado, no menu, carregando ou no mundo. Cada um entra no mundo do host
  sozinho, em qualquer ordem, e volta a ele depois de reabrir o jogo. Se o host fechar o dele, os outros esperam, jogando normalmente.
- **Com uma sala aberta, a janela do ModBridge não some** quando o jogo abre: é nela que você aceita quem pede para entrar. O pedido também aparece dentro
  do jogo.
- **Se o host sair da sala, ela acaba.** Quem cair tem 10 s para voltar no mesmo lugar.
- **Use um save separado** para o co-op. Missões, diálogos e casas continuam de cada um.
- **Progresso dividido** (hoje, só no Dark Souls III): portas, atalhos, chefes e lugares de descanso feitos com a sala aberta valem no save de
  cada um. A tela tem uma chave para o mundo e outra para os chefes, e mostra o que já passou. Antes da primeira mudança, ela guarda uma
  cópia do seu save; **Restaurar** a traz de volta, com o jogo fechado.
- A sala usa a porta UDP 47810, criptografada, aberta só enquanto ela existir.
- **Convite por link**, para quem está em outra casa: o **Servidor de convites** já vem preenchido, em **Regras e rede**. O host clica em **Copiar link do
  convite** e manda; o amigo clica, o ModBridge dele mostra a sala, ele clica em **Entrar na sala** e o host aprova. Ninguém precisa de conta.
  - A lista diz se a ligação é **direta** ou **pelo servidor de passagem**, usado quando os roteadores não deixam ligar direto.
  - **Não mostrar meu endereço de internet aos amigos** passa tudo pelo servidor de passagem.
  - Se a sala for de outra versão do ModBridge, a tela diz qual e oferece trocar. Ela também avisa se o jogo da sala não está no computador.
  - Se os dois computadores não se acharem em 25 segundos, a tela diz por quê. Sem servidor de passagem, algumas redes não deixam: usem a mesma
    rede, ou Radmin VPN ou Hamachi, com o convite por código.
  - **Não ligou?** Abra **Diagnóstico da ligação**, na mesma tela, e copie o texto dos dois lados. Ele diz por onde os computadores se falam, o ping, a
    perda e em que passo parou. Não traz nomes, endereços nem o convite.

**Testar com um amigo, em 5 minutos** (dois computadores, em casas diferentes, com a mesma versão do ModBridge e do jogo):

1. Com os jogos fechados, um abre a sala, copia o link e manda. O outro clica nele, confere a sala e entra; o primeiro aceita.
2. Os dois veem o caminho (**ligação direta** ou **pelo servidor de passagem**) e o ping ao lado do nome.
3. Quem **não** hospeda abre o jogo primeiro e carrega o personagem: a tela diz que está esperando o host. Depois, o host faz o mesmo, e a partida começa.
4. O host fecha o jogo e abre de novo: a sala continua, e a partida volta.
5. Copiem o diagnóstico dos dois lados, mesmo que tudo dê certo.

### A tela Jogar

À esquerda ficam os jogos, com **Procurar**, o filtro (todos, só os prontos, com amigos, com VR, favoritos) e a estrela, que põe o jogo no alto da lista. À direita, o
jogo escolhido: o botão grande instala ou atualiza o que faltar e abre o jogo, e a seta ao lado dele traz o atalho na área de trabalho, o VR de novo e a medida de desempenho.

| Aba | O que tem |
| --- | --- |
| Configurações | As opções do jogo, em grupos que abrem e fecham, com **Procurar opção deste jogo** |
| Mods | O mod que liga com este jogo |
| Amigos | Abrir uma sala ou entrar com um convite, nos jogos que têm co-op |
| Verificações | O que foi conferido, a versão do mod, a pasta, reparar, remover e o controle virtual |
| Registro | A última abertura com o mod e o relatório |

### O mod de cada jogo (tela Jogar)

O ModBridge não traz os mods dentro dele: baixa o do seu jogo quando você pede.

- **Preparar** baixa, confere e deixa pronto, com o tamanho e o andamento na tela. **Cancelar** para sem deixar nada pela metade.
- **Atualizar** aparece quando há uma versão nova do mod, com **O que mudou**. Com o jogo aberto, espera ele fechar.
- **Voltar à versão anterior**, em **Verificações › Versão do mod**, desfaz a última atualização. O ModBridge só oferece outra quando sair uma mais nova que a recusada.
- **Sem internet**, o que já foi baixado ou instalado continua funcionando.
- **Veio da 0.9.2 ou de antes?** O mod que já está no seu jogo continua valendo. O ModBridge só o troca se você pedir.

O ModBridge procura os jogos só no seu computador e não conta a ninguém quais você tem. O único pedido que sai é o do arquivo, para o GitHub do projeto.

### Cyberpunk 2077 (tela Jogar)

Só a versão 2.51 da Steam. A tela faz tudo; não é preciso copiar arquivos.

1. Escolha **Monitor** ou **VR** em **Jogar em**. Dá para trocar sem reinstalar.
2. O botão grande instala ou atualiza o mod, se faltar, e abre o jogo pela Steam. Se o ModBridge não ligar, a tela diz por quê.

- **VR:** a tela confere o programa de VR (Virtual Desktop, SteamVR…) e, no Virtual Desktop, se o headset está conectado. Sem ele, o
  botão vira **Abrir e esperar o headset**. Não precisa de teclado: veja o [guia do VR](jogos/cyberpunk/VR.md).
- **Continuar do último save:** em VR, abre o save sozinho, com cinco segundos para escolher outro.
- **No menu do jogo:** tela grande no headset, ou só no monitor até você entrar na partida.
- **Criar atalho** põe na área de trabalho um ícone que abre o jogo com estas escolhas.
- **Reparar** aparece quando a instalação parou no meio ou o antivírus tirou um arquivo.
- **Remover** tira só o que o ModBridge instalou. O jogo, os saves e os outros mods ficam.
- **Outros mods** (RED4ext, Cyber Engine Tweaks, ReShade, Vortex…) só geram um aviso; o ModBridge não mexe neles.
- **Jogo em outra pasta:** use **Trocar…** ou **Escolher a pasta do jogo…**.

### Dark Souls III (tela Jogar)

Só a versão 1.15.2 da Steam, e **só offline**: com o mod instalado, o ModBridge fecha a internet para o jogo, porque mods no online podem banir
a conta. Remova o mod para voltar ao online.

- O botão grande instala ou atualiza o mod, se faltar, e abre o jogo pela Steam.
- **Tela, DLSS, quadros gerados e baixa latência** são do ModBridge e valem na hora. O que cada um faz:
  [guia do Dark Souls III](jogos/darksouls3/README.md#imagem).
- **Arquivos do DLSS:** aparece quando faltam. **Baixar da NVIDIA** mostra a licença dela e, aceita, baixa direto do endereço dela
  uma versão fixa, já conferida. **Procurar nos meus jogos** copia os de outro jogo seu.
- **Arquivos do XeSS:** aparece quando faltam e a escolha de quadros gerados é XeSS. **Baixar da Intel** faz o mesmo, com a licença dela.

### Criar mod conversando (Criar com IA › Conversa)

Comece sem projeto: descreva o mod em português ("quero um vendedor de poções que só aparece à noite") e siga o painel.

1. **Conversa.** A IA faz no máximo três perguntas e mostra um cartão: o que o mod faz, em qual jogo e o que **não** dá para fazer
   ali. O Studio confere o cartão com as capacidades do jogo conectado; sem jogo aberto, com as que esta versão tem em cada jogo.
   Para mudar o cartão, escreva o que quer diferente.
2. **Montagem.** "Criar este mod" copia o exemplo mais parecido para a pasta escolhida, ou parte de um projeto vazio.
3. **Código.** A IA do painel Programar escreve, compila e corrige. O que compila é gravado e vira uma versão. O que não compila
   fica como proposta no Programar.
4. **Ensaio.** Roda cerca de 20 segundos num jogo simulado, com testes do cartão (escrever no chat, anoitecer, chover). O seu save,
   o estado e a memória do projeto não são tocados.
5. **No jogo.** "Rodar no jogo" exige a sessão do jogo do cartão. Se um script der erro, o mod para e a IA corrige, até três vezes
   seguidas. Rodar de novo é sempre com você.
6. **"Funcionou como você queria?"** Se não, escreva o que viu: a IA recebe também os erros, os eventos e o log. A lista de
   **Versões** volta para qualquer uma; o que estava no disco é guardado antes. O manifesto não entra nas versões.

- **Um mod é um programa com as suas permissões, também no ensaio.** Antes de rodar, o Studio mostra as linhas que mexem em arquivos,
  rede, processos, registro, código nativo ou reflexão, e só continua com o seu aceite. O aceite vale para aquele código, até
  fechar o Studio; o F5 de um mod criado aqui pede o mesmo. É um aviso, não uma barreira: a busca é pelo nome das classes.
- Enquanto o mod é o **projeto ativo**, a IA não mexe nele, porque ele recarregaria sozinho em segundo plano.
- **Modelo online** só com o aceite dos "Modelos online".
- O andamento fica em `.studio/mod.json` e as versões em `.studio/versoes/`: fechar e abrir o Studio continua de onde parou.
- **Qual modelo usar.** O painel recomenda o modelo mais leve que acertou 8 dos 10 pedidos simples da medição fixa
  (`host/tests/pedidos-mods/pedidos.json`). Enquanto ninguém mediu, ele diz isso. Para medir, com o motor-llm aberto:
  `dotnet run --project host/tools/ModBridge.ModEval -- --modelo <nome> --nivel baixo`. Depois rode cada mod no jogo, marque
  `"funcionou"` no `resultado.json` e use `--resumo <resultado.json>` para a linha do `mod-models.js`.
- Para desligar: **Configurações → Criar mod conversando**. O painel some.

### Programar com a IA do motor (Criar com IA › Programar)

O motor-llm também programa nos scripts do projeto aberto, com modelo local ou online. Escreva o pedido; a caixa
mostra a IA em uso, com **Trocar…**. A IA lê os arquivos, propõe as mudanças, compila com as mesmas regras do painel Problemas e corrige os
erros (até 5 vezes sozinha).

- **Nada é gravado sozinho.** As mudanças aparecem em diff; "Aplicar tudo" ou "Aplicar este arquivo" grava, "Desfazer" volta o
  último lote. Um arquivo que mudou nesse meio-tempo é conflito e não é sobrescrito.
- **Só a pasta do projeto.** A IA lê `.cs`, `.md`, `.txt` e `.json` do projeto e a documentação em `.modbridge/ai`. Caminhos com
  `..`, absolutos ou que passam por atalho de pasta são recusados, assim como o manifesto (para gravar), `.state` e pastas que
  começam com ponto.
- **Modelo online** só com o aceite dos "Modelos online" (IA e modelos). Sem ele, o aceite aparece e nada sai do computador.
- Um projeto que usa um nativo é só leitura: torne-o seu primeiro.

### Modelar com a IA no Blender (tela Blender)

Precisa do Blender 4.2 ou mais novo com a extensão MPFB2 e o pacote de assets CC0 do MakeHuman
([models/LICENSES.md](../tools/mb-avatar/models/LICENSES.md)). "Abrir o Blender" já conecta. Para usar um Blender que você abriu,
instale o add-on pelo painel, clique em "Conectar a um aberto" e, no Blender, em N › ModBridge › "Conectar ao Studio".

- **Acessórios prontos**, que o Blender mede e encaixa no corpo: chapéu de bruxa, cartola, coroa, chifres, auréola, óculos, cinto,
  espada, adaga (na mão ou cravada), escudo, cajado e mochila. Peça com cor e lugar: "põe uma coroa dourada nela". Para outra peça,
  a IA combina formas simples encostadas num ponto do corpo e recebe um aviso se alguma ficar solta no ar.
- Peça em português; cada passo aparece no Blender e no painel. **Pausar**, **Parar** e **Desfazer** valem na hora.
- O personagem é sempre **adulto** e fica sempre **vestido**: sem roupa escolhida, usa um macacão neutro, que volta quando a
  última roupa sai. Vale para o viewport, as capturas e o que vai para a IA.
- "Mostrar o viewport à IA" manda a imagem aos modelos que enxergam (num modelo online ela sai do computador, com o aceite).
- **Permitir Python** começa desligado a cada abertura. Ligado, cada código aparece inteiro e só roda se você aprovar.
- A IA não salva nem exporta. "Salvar .blend" pergunta antes de substituir um arquivo.
- "Importar modelo" prende um `.glb`, `.obj`, `.fbx` ou `.stl` a um osso; autor e licença vão para os créditos.

#### Gerar modelo 3D

"Gerar modelo 3D…" cria um objeto pelo motor-llm (protocolo 4) a partir de uma **descrição** ou de uma **imagem** e o põe no
Blender aberto, já com o tamanho pedido, a origem na base e a frente para você. Entra como um passo: **Desfazer** tira. A geração
corre à parte, com andamento e **Cancelar a geração**; dá para continuar modelando.

| Gerador | O que faz | Precisa de |
| --- | --- | --- |
| Neste computador (TripoSR) | imagem → 3D, com cor por vértice | instalar na tela 3D do motor; placa NVIDIA ou CPU (devagar) |
| Tripo, Meshy, fal (API) | imagem → 3D; Tripo e Meshy também texto → 3D | chave no motor, aceite e pagamento por geração |

- **Nada é gasto sozinho.** Um gerador por API mostra o custo previsto e pede uma confirmação **a cada geração**. Se o preço subir
  entre a confirmação e o envio, a geração não começa.
- **Aceite:** é o mesmo dos modelos online, com o texto que vem do motor. O texto mudou para a versão 2 (agora cobre as imagens): quem
  tinha aceitado a versão 1 vê o diálogo de novo, e até aceitar nada sai do computador. O gerador local não precisa de aceite.
- **Cancelar** depende do provedor: alguns seguem gerando e cobram. O painel mostra o que o motor informou. Fechar o Studio não cancela
  uma geração pedida no painel: o motor termina, e o modelo aparece em "Gerados…".
- **"Gerados…"** lista os modelos prontos que o motor guarda: importar de novo ou **salvar em arquivo** (`.glb`) não custa nada.
- **A IA também pode pedir** um objeto enquanto modela. O mesmo diálogo abre com a descrição dela, e é você que escolhe o gerador,
  confirma ou recusa. Para o gerador local, escolha uma imagem do objeto.
- Melhor imagem para o local: um objeto só, inteiro, visto **de frente e na altura dele** (de cima, o modelo sai inclinado), com fundo
  transparente ou de uma cor lisa.

**Limites.** A malha gerada **não tem esqueleto**. Presa a um osso (mão, cabeça, cintura…) ela acompanha esse osso, como uma caneca na
mão ou um chapéu; ela **não** vira um personagem que anda. O encaixe é aproximado: ajuste no Blender ou peça à IA. O gerador é só para
objetos. Pessoas são criadas por "criar corpo", que garante um personagem adulto e vestido; descrições de pessoas são recusadas, mas o
Studio não analisa a imagem que você escolhe. O avatar com uma malha gerada só fica "pode distribuir" se você marcar que pode.

#### Animação de vídeo

"Animação de vídeo…" tira o movimento de uma pessoa num vídeo e o põe no esqueleto do personagem aberto no Blender. Precisa do motor-llm
com o **protocolo 9** e do modelo de movimento, que se baixa no motor-llm, em **Modelos › Animação**. Um motor mais antigo pede para ser
atualizado, e o resto do painel funciona igual. Tudo roda neste computador: o vídeo não sai dele.

1. Escolha o vídeo (`.mp4` ou `.webm`) e o trecho: "Começar aqui", "Terminar aqui" ou os segundos.
2. Clique sobre a pessoa a seguir. O trecho passa a começar naquele quadro. Sem ponto, vale a maior da imagem.
3. Ajuste as opções: **No lugar** (anda sem sair do lugar), **Firmar os pés no chão**, **Repetir**, **Suavizar**, quadros por segundo e nome.
4. Escolha o esqueleto em "Aplicar em". Serve o personagem criado aqui ou qualquer armadura da cena; a selecionada no Blender já vem marcada.

A extração corre à parte, com andamento e **Cancelar a extração**. No fim o movimento entra como uma **animação nova**, num passo só do
**Desfazer**: a pose de descanso e as animações que já existiam ficam como estão.

- **"Movimentos…"** lista os prontos no motor (aplicar em outro esqueleto, salvar em `.glb`) e as animações de vídeo desta cena: tocar,
  parar a prévia e apagar. Só se apagam as criadas por aqui, e a animação de antes volta a valer.
- **A IA do painel** pode aplicar e tocar movimentos já extraídos ("faz a Lucy andar"). Ela não escolhe nem abre vídeos ou arquivos.
- **Melhor vídeo:** uma pessoa, de corpo inteiro, com a câmera parada. Mãos, pessoa cortada pela imagem e câmera em movimento saem piores; com
  confiança baixa, o painel avisa.
- A animação fica no Blender. **Enviar para o Skyrim** manda o personagem na pose de descanso, sem ela.

**Enviar para o Skyrim** gera o `.nif` e as texturas comprimidas, acrescenta o avatar ao `ModBridge.esp` e copia tudo para o jogo:
o nome passa a aparecer na lista de aparência da companheira. Precisa do jogo instalado e do Python 3.11+ com
`python -m pip install pillow etcpak`. Com o Skyrim aberto, o avatar fica guardado; feche o jogo e use "Copiar para o jogo". Os
seus avatares ficam em `%LOCALAPPDATA%\ModBridge\avatares` e voltam sozinhos quando você atualiza o ModBridge no jogo. "Não
distribuir" marca o avatar cuja origem não permite ou não foi informada.

**Usar / Usar a do jogo.** Com o jogo aberto, "Usar" põe uma aparência na companheira e "Usar a do jogo" descarrega a skin e volta à
aparência padrão do Skyrim. A escolha vai para a memória do parceiro: o projeto dela não põe a skin de volta na próxima chegada.

**Editar no Blender** abre a skin ou o objeto num Blender novo, e o que já estiver aberto fica como está. Nos seus, abre a cena guardada
no último envio (`avatares\blend`); nos do pacote feitos aqui (`lucy`, `lucy_traje`, `kael`), o Studio monta o personagem na hora. Depois
de editar, envie de novo. Um exemplo do pacote precisa de outro nome; os seus são atualizados com o mesmo nome. Os enviados antes desta
versão não têm cena guardada: abra o seu `.blend` e envie mais uma vez.

**Enviar objeto para o Skyrim** transforma um objeto solto da cena num item do jogo, que se pega, larga e empurra. Escolha o objeto (os
filhos vão junto) ou selecione vários no Blender, dê o nome, o peso e o material. Vai no tamanho que tem no Blender (1 unidade = 1 metro,
de 1 cm a 6 m), com as texturas assadas quando o material é procedural. A colisão é um contorno convexo: um anel ou uma caneca se
comportam como se fossem fechados. Transparência só vai em material com imagem ligada direto.

**Dropar na minha frente** larga uma cópia do objeto na frente do jogador. O Skyrim só lê itens novos ao abrir: depois de enviar, abra
o jogo de novo. Num script, use o nome do objeto:

```csharp
var eu = await ctx.Session.Player.GetLocalAsync(ct);
await ctx.Session.World.SpawnEntityAsync("objeto:caneca", new Vec3 { X = eu.Position.X, Y = eu.Position.Y + 1.5, Z = eu.Position.Z + 1 }, ct: ct);
```

A lista dos objetos que o jogo conhece vem em `params["objects"]` da capacidade `world.spawn`.

## 6. Exemplos

A galeria de exemplos abre uma **cópia** do exemplo numa pasta que você escolhe; o original em
`host/examples/` nunca é alterado. Os exemplos ficam em grupos (detalhes em
[host/examples/LEIAME.md](../host/examples/LEIAME.md)):

| Pasta | O que tem |
| --- | --- |
| `host/examples/geral/` | Só o SDK genérico: rodam em qualquer jogo com as capacidades usadas e contra o `mock` sem nenhuma mudança. Comece por aqui. |
| `host/examples/minecraft/` | Específicos do Minecraft (tipos de entidade, animações, regras de singleplayer × servidor). Também rodam contra o `mock` sem erros. |
| `host/examples/vrchat/` | Específicos do VRChat (OSC): ver [docs/jogos/vrchat](jogos/vrchat/README.md#exemplos). |
| `host/examples/midia/` | Ferramentas de mídia do bridge (prints, clipes, replay): ver [MIDIA.md](MIDIA.md). |
| `host/examples/ia/` | **IA local** (motor-llm): visão, NPC que conversa, decisões tipadas e cérebros; rodam com e sem o motor. Ver [IA.md](IA.md#13-exemplos). |
| `host/examples/cyberpunk/` | Parceira de rua e gestos das mãos no VR. |
| `host/examples/darksouls3/` | Placar de batalha, Estus na hora e ponto de retorno. |
| `host/examples/bg3/`, `witcher3/` | Só um `LEIAME.md` por enquanto: quais exemplos de `geral/` devem funcionar quando o shim existir e ideias de exemplos próprios. |

**Filtro por jogo:** no alto de **Exemplos** e de **Nativos**, escolha ou digite o jogo. Aparece só o que funciona nele, com
os feitos para ele antes. **Genérico** mostra os que não são de um jogo só, e **Todos**, a lista inteira. A tela abre no jogo
conectado ou, sem ele, na última escolha.

Um exemplo sem jogo próprio que não serve em todos diz em quais funciona na chave `"games"` do manifesto
(`"games": ["minecraft", "skyrim"]`). Sem ela, vale para qualquer jogo. Nos nativos, os jogos são os de `native.titles`.

Cada exemplo de jogo termina o `LEIAME.md` com `Compatível com outros jogos: sim/não (motivo)`.

**Versões "sem IA" / "com IA":** quando um exemplo existe em duas versões (mesmo número na mesma pasta, ex.:
`minecraft/06-MemoriaDoParceiro` e `06-MemoriaDoParceiroIA`), a galeria mostra **um cartão só** e você escolhe a versão
nele antes de abrir.

**Exemplos com IA:** os do grupo **IA local** e as versões **com IA** precisam da IA local **ativa** (IA ligada e o
motor-llm aberto). Sem ela, o botão **Abrir cópia…** fica desligado com o aviso "Precisa da IA local ativa" e o atalho
**IA e modelos…**; abra o motor por ali (ou pela bandeja) e o cartão libera sozinho.

### Geral (`host/examples/geral/`)

Simples:

| Exemplo | Pastas usadas | O que ensina |
| --- | --- | --- |
| `01-OlaMundo` | Principal | Estrutura mínima de um projeto, `OnStart`/`OnTick`, `ctx.Log`, `ctx.Time.Every` |
| `02-DiaENoite` | Principal + ação síncrona | Chamar uma ação com `ctx.Actions.Run`, disparar comandos com `ctx.Fire`, hora do dia (`world.time`) |
| `03-OuvirSons` | Evento `sound.played` | Handler de evento, ler `data` do evento, depender de `perception.hearing` |
| `04-CompanheiroAmigo` | Evento `companion.interact` | Reagir a uma interação com o companheiro (`events.companion`, `companion.control`) |
| `05-ContadorDeQuedas` | Evento `entity.died` + estado | `ctx.State` preservado entre recargas (salve, edite, veja o contador continuar) |
| `09-GestosNoVr` | Evento `vr.gesture` | Reagir aos gestos da mão no VR e vibrar o controle; sem headset, o mock simula o jogador (`/mb vr beckon`) |
| `10-RegrasNoVr` | Principal + evento `vr.rule` | Criar gestos num lugar do corpo com `session.Vr.SetRulesAsync` (`/mb vr at back`) |

Complexos:

| Exemplo | O que ensina |
| --- | --- |
| `06-GuardaPatrulha` | Ação **assíncrona** de patrulha (cancelamento, `Concurrency`), evento `perception.changed` disparando um alerta, e uma **conexão** que prepara o cenário |
| `07-AssistenteDeColeta` | Companheiro que coleta e entrega itens, modos alternados a cada interação (estado), código em **Compartilhado** |
| `08-ArenaDeOndas` | Ondas de inimigos, clima e hora, placar e fim de partida; usa **todas** as pastas |

### Minecraft (`host/examples/minecraft/`)

Rodam em singleplayer e num servidor com o ModBridge (pelo relé, com as permissões do servidor); cada
`LEIAME.md` explica os dois casos. São 3 simples + 3 complexos; o 06 vem em duas versões (sem IA e com IA — um
cartão só na galeria; a versão com IA só abre com a IA local ativa). Mais em
[docs/jogos/minecraft](jogos/minecraft/README.md#exemplos).

| Exemplo | Tipo | O que ensina |
| --- | --- | --- |
| `01-Movimentacao` | simples | Movimento do protagonista: rota de pontos (olhar + andar, corrida), travamento → pulo/passo de lado, volta ao início, resumo no chat |
| `02-NpcGuarda` | simples | NPC criado pelo script (`minecraft:villager`): ronda assíncrona, nota o jogador por visão/distância, saudação com tempo de espera, dispensado ao parar |
| `03-PensarEReagir` | simples | "Pensar e reagir": máquina de estados calmo/alerta/fugindo/lutando movida por hostis, dano (`entity.damaged`) e sons (`sound.played`) |
| `04-SegundoPlayer` | complexo | Companheiro "player 2" com cérebro: seguir, coletar e entregar, defender o dono, recuar, ocioso; modos por clique; multiplayer (só o próprio companheiro, permissões) |
| `05-AcaoReacao` | complexo | Reflexos integrados (autodefesa, esquiva, reforço, noite, modo construtor pelo chat, comer) e a escolha de síncrona × assíncrona e `ActionConcurrency` |
| `06-MemoriaDoParceiro` | complexo (sem IA) | O "player 2" com **memória persistente** (`ctx.Memory`): global × por mundo, fatos (lugares do `!marcar casa`/`!ir casa`, contadores), episódios com o dia do jogo, relações (presentes e pancadas), cumprimento ao voltar, `Recall`/`Describe`/`SaveAsync`, JSON × SQLite |
| `06-MemoriaDoParceiroIA` | complexo (com IA) | O mesmo parceiro com um cérebro que conversa lembrando (`WithMemory`), ferramentas de memória (anotar, lembrar, guardar fato, opinião) e resumo automático dos episódios antigos |

### IA local (`host/examples/ia/`)

Todos declaram os perfis `visao` (`gemma-4-E2B-it` na `gpu:0`) e `rapido` (`Qwen3.5-0.8B` na `gpu:1`, com reserva em
`visao`) e rodam contra o `mock` mesmo **sem** o motor-llm (respostas reserva no lugar da IA). Acompanhe as
chamadas no painel **IA**.

| Exemplo | Tipo | O que ensina |
| --- | --- | --- |
| `01-OQueEstouVendo` | simples (visão) | Ação `descrever-tela`: print + prompt + system + contexto numa linha; resultado no log e no chat |
| `02-NpcQueConversa` | simples (NPC) | `player.chat` perto de um NPC → o NPC responde (uma conversa por NPC, perfil `rapido` com reserva) e lembra de quem falou: memória por NPC, `WithMemory`, opinião pela ferramenta `opiniao` |
| `03-ReacaoAoPerigo` | simples (reação) | `entity.damaged` no jogador → `DecideOrDefaultAsync<Reacao>` (Fugir/Lutar/Ignorar) e a reação |
| `04-CompanheiroComCerebro` | complexo | Cérebro `Lia` com ferramentas do companheiro e de memória, print a cada ciclo, acorda com chat/interação, conversa, memória de combinados e lugares, `Fallback` |
| `05-ConselhoDeIAs` | complexo | Cérebro do jogador com votação `visao` × `rapido` e "só registrar" até a ação `assumir-controle` |

## 7. Atalhos

| Atalho | Ação |
| --- | --- |
| Ctrl+S | Salvar o arquivo (com o projeto rodando, recarrega) |
| Shift+Alt+F | Formatar documento |
| Ctrl+Espaço | Abrir sugestões (só com o autocomplete ligado) |
| Ctrl+Shift+Espaço | Ajuda de assinatura (só com o autocomplete ligado) |
| Ctrl+F / Ctrl+H | Procurar / substituir no arquivo |
| Ctrl+/ | Comentar/descomentar linhas |
| Alt+↑ / Alt+↓ | Mover linha |
| Ctrl+Z / Ctrl+Y | Desfazer / refazer |
| F1 | Paleta de comandos do editor |

Ctrl+S e Shift+Alt+F são definidos pelo Studio; os demais são os atalhos padrão do Monaco. A lista
será conferida quando o Studio for integrado.

## 8. Configurações

Ficam em `%LOCALAPPDATA%\ModBridge\studio.json` e são alteradas pela tela de configurações:

| Configuração | Valores |
| --- | --- |
| Autocomplete (e ajuda de assinatura) | ligado (padrão) ou desligado |
| Formatar ao salvar | ligado ou desligado |
| Tema | claro ou escuro |
| Tamanho da fonte | tamanho do texto do editor |
| Projetos recentes | lista mantida pelo Studio |
| Endereço do Control API (Avançado) | `pipe://nome` ou `tcp://host:porta` do bridge |
| IA ligada (`aiEnabled`, em **IA e modelos**) | ligada (padrão) ou desligada — desligada, o Studio não consulta o motor-llm nem em segundo plano |
| Pasta do Cyberpunk (`cyberpunkDirectory`) | vazia (padrão) = procurar na Steam; muda no cartão do jogo |
| Pasta dos outros jogos que entram por DLL (`gameDirectories`) | Idem, uma por jogo |
| Caminho do motor-llm (`motorLlmPath`, em **IA e modelos › Avançado**) | caminho do `MotorLLM.exe`; preenchido sozinho quando o processo é visto |
| Abrir o motor com o Studio (`startMotorWithStudio`, em **IA e modelos**) | desligado (padrão) ou ligado |
| Criar mod conversando (`modCreationEnabled`) | ligado (padrão) ou desligado; desligado, o painel "Criar mod" some |
| Abrir uma ferramenta de IA ao abrir um projeto (`autoOpenAiTool`) | nenhuma (padrão), `claude`, `codex`, `gemini`, `grok`, `code` ou `cursor` — vale quando o projeto não define `"aiTools": { "autoOpen": ... }` ([seção 11](#11-arquivos-de-ia-e-abrir-com-ia)) |

Para voltar ao padrão, feche o Studio e apague o `studio.json`.

### Atualizar o ModBridge

O ModBridge vê no GitHub, no máximo a cada 6 horas, se há versão nova. Sem internet, tenta depois sem reclamar. Não manda nada seu. O aviso aparece no alto da
janela, nos dois modos, com **O que mudou**, **Atualizar agora**, **Depois** (volta em um dia) e **Ignorar esta versão**.

Ao atualizar, ele baixa, confere, espera o que estiver aberto (jogo, sala com amigos ou IA trabalhando; o aviso diz qual), fecha, troca e abre de novo. Se algo
falhar no meio, ou se a versão nova não abrir, a anterior continua. Só mudam os arquivos que vieram no pacote: projetos, ajustes, saves e o que você pôs na
pasta ficam. Depois, um botão atualiza de uma vez os mods dos jogos que ficaram para trás.

Em **Ajustes › Atualizações**:

| Opção | O que faz |
| --- | --- |
| Ver se há versão nova | Confere na hora e mostra quando foi a última vez |
| Conferir ao abrir | Ligada (padrão) |
| Atualizar sozinho | Desligada (padrão). Baixa em silêncio e troca quando você fecha o ModBridge |
| Receber versões de teste | Desligada (padrão). Quem já está numa versão de teste é avisado das próximas |
| Voltar para a versão anterior | A última fica guardada em `versao-anterior`, na pasta do ModBridge |

Um convite de um amigo em outra versão oferece ir para a versão dele, mesmo mais antiga. Ao reabrir, a tela do convite vem primeiro; na primeira abertura, a
pergunta "O que você quer abrir por aqui?" fica para a próxima vez. As opções ficam em `atualizacao.json`, na pasta de dados. A cópia
compilada no seu computador não se atualiza.

### Desempenho

Em **Ajustes › Desempenho**, nos dois modos. Mostra quanto o ModBridge, o conector e o jogo gastam. Tudo fica no seu computador.

| Parte | O que faz |
| --- | --- |
| Ao vivo | Uma vez por segundo, com o último minuto em gráfico. Um limite passado fica destacado. Para quando você sai da tela ou fecha a janela |
| Gravar | Mede até você parar, mesmo com a janela fechada na bandeja. No fim, o resultado em frases, o detalhe por parte e **Copiar resultado** |
| Histórico | As gravações guardadas. Escolha duas e aperte **Comparar**; a tela avisa se o computador, o jogo ou o que estava ligado mudou |
| Quadros lentos | Com um conector que informa os quadros, os 10 piores de cada minuto, de 16 ms ou mais, vão para `desempenho/quadros-lentos-AAAA-MM-DD.csv`, na pasta de dados. Ligado sozinho; a chave desliga na hora. Some depois de 30 dias |

O mesmo sem a janela: `modbridge medir --segundos 60` (com `--json` para um programa ler).

## 9. Problemas comuns

| Sintoma | Causa provável | O que fazer |
| --- | --- | --- |
| Janela em branco ou erro do WebView2 ao abrir | WebView2 Runtime ausente | Instale o "Microsoft Edge WebView2 Runtime" (Evergreen) |
| Build falha com mensagem sobre o Monaco | Sem internet no primeiro build ou hash diferente | Tente de novo com rede; o pacote fica em cache em `obj/` |
| Cyberpunk: "O jogo foi atualizado" | O ModBridge só conhece a versão 2.51 | O jogo abre normal, sem ModBridge nem VR. Espere uma versão nova do ModBridge |
| Cyberpunk: um arquivo com o nome do nosso já está na pasta | Outro mod usa `hid.dll` | Remova o outro mod primeiro; o ModBridge não troca arquivo dos outros |
| Cyberpunk: "Ligou sem o VR" | Headset desligado ou programa de VR fechado | O motivo está ao lado. Ligue o headset: o VR tenta de novo sozinho. Se não ligar, aperte **Ligar o VR de novo** em Jogar |
| "Bridge indisponível" | Bridge fechado ou em outro endereço | Abra o bridge; confira o endereço nas configurações ([COMO-RODAR.md §16](COMO-RODAR.md#16-solução-de-problemas)) |
| Nenhuma sessão na lista | Jogo não conectou (ou o bridge está sem `--mock`) | `modbridge status`; para testar sem jogo, bridge com `--mock` |
| Comando falha com `UNIMPLEMENTED` | O jogo da sessão não tem a capacidade | Confira as capacidades da sessão e use `Capabilities.Has(...)` |
| Comando falha com `UNAVAILABLE` | O lado do jogo que atende aquilo está desconectado | Ex.: no Minecraft, entre num mundo |
| Handler de evento nunca roda | Tipo de evento errado (`MB0002`), classe sem `[OnEvent]` (`MB0006`) ou a sessão não tem a capacidade do evento | Veja o painel Problemas e o catálogo em [SCRIPTS.md §7](SCRIPTS.md#7-catálogo-de-eventos) |
| Barra de status "IA: motor-llm fechado" | O `MotorLLM.exe` não está aberto (ou escuta em outro endereço) | Abra o motor (bandeja → "Abrir motor-llm") ou confira `MOTORLLM_ENDERECO`/`ai.address`; sem ele o projeto roda com as respostas reserva ([IA.md §14](IA.md#14-solução-de-problemas)) |
| Na galeria, **Abrir cópia…** desligado com "Precisa da IA local ativa" | O exemplo usa a IA local (grupo IA local ou versão "com IA") e a IA está desligada ou o motor-llm fechado | Clique em **IA e modelos…** no cartão e abra o motor (ou ligue a IA); o cartão libera sozinho. Ou escolha a versão "sem IA" |
| Cérebro não age | Está em "só registrar" (`DryRun`), parado, sem `[Brain]` (`MB0006`) ou caindo no `Fallback` | Veja a vista **Cérebros** do painel IA e as chamadas na vista **Chamadas** |
| Erro `MB0020` ao executar ("O projeto usa o nativo …, que não foi encontrado") | O projeto usa um nativo que esta instalação do ModBridge não tem (versão antiga do app, id trocado) ou roda pelo `ModBridge.Host` sem a pasta `nativos` | Atualize o ModBridge (ou aponte `MODBRIDGE_NATIVES` para a pasta dos nativos); ou **Deixar de usar** e escolha outro |
| Não acho a memória ou o aprendizado | Ficam em painéis de baixo (IA → Memória e Aprendizado) | Abas **IA** (vista Memória) e **Aprendizado**, ou **Dados do personagem** no Explorador ([Onde ver a memória e o aprendizado](#onde-ver-a-memória-e-o-aprendizado)) |
| Aprendizado vazio, mas o projeto tem reflexos | O projeto ainda não rodou (nada gravado) | Execute (F5) e use o personagem; o aprendizado aparece e fica salvo. Com um nativo, ele fica em `<ModBridgeHome>/nativos/<id>/.state/aprendizado` |
| Painel Planos diz "Nenhum plano agora" | O projeto roda, mas nenhum agente recebeu uma tarefa (ou o projeto não usa `ctx.Plans`) | Peça uma tarefa ao parceiro no chat ("pega 3 de ferro"); as receitas prontas estão na aba **Receitas** |
| Aba **Reflexões** vazia com um plano rodando | O nível 4 precisa da IA local (motor-llm aberto e com modelo) e do cérebro com a reflexão ligada | Abra o motor (bandeja → "Abrir motor-llm"); no parceiro, a opção `reflexao` |
| Painel de baixo pequeno demais (Pesos e Curva espremidos) | Altura do painel | Duplo clique na barra de abas do painel (ou o botão de maximizar no fim dela); arraste a divisória |
| Na galeria **Nativos**, o botão desligado com "Precisa da IA local ativa" | O nativo usa a IA local e ela está desligada ou o motor-llm fechado | Clique em **IA e modelos…** no cartão e abra o motor (ou ligue a IA); o cartão libera sozinho |

## 10. Nativos e opções

**Nativos** são projetos prontos mantidos com o ModBridge (nesta versão: **Parceiro com IA** e **Parceiro sem IA**, as
versões completas e evoluídas dos exemplos 06 — os exemplos continuam lá para aprender). Eles vêm dentro do
`ModBridge.exe` (no repositório, `host/nativos/<id>/`) e **se atualizam junto com o app**.

**Usar um nativo:** num projeto **vazio** (sem `.cs`), o Explorador mostra o aviso **"Projeto vazio — usar um nativo?"**
com a lista; ou use a tela **Prontos** (sem projeto aberto, ou com um projeto que já tem código, o
Studio cria um projeto novo e o liga ao nativo). O manifesto do projeto ganha `"nativeRef": "<id>"` e:

- o projeto passa a rodar o código do nativo (F5, segundo plano, painel IA — tudo igual a um projeto comum); `tickMs` e
  as seções `ai`/`memory` vêm do nativo (uma seção `ai` salva pelas **Opções** no seu projeto vale mais);
- o Explorador mostra os arquivos do nativo com o selo **nativo**, só leitura, e uma faixa com **Tornar seu…**,
  **Opções…**, **Trocar…** e **Deixar de usar**;
- a memória e o estado ficam na pasta de dados do ModBridge (`%LOCALAPPDATA%\ModBridge\nativos\<id>\.state`, ou
  `dados\nativos\...` no modo portátil): sobrevivem às atualizações e valem por usuário;
- os nativos que usam a IA local seguem a regra da galeria de exemplos: só com a IA ativa.

**Tornar o projeto seu:** a primeira tecla numa aba do nativo pergunta **"Tornar este projeto seu?"** — **Sim** copia
os arquivos (`.cs` e subpastas) e a memória/estado para o projeto, troca `nativeRef` por
`"nativeOrigin": {"id", "version"}`, reabre tudo editável (as mesmas abas, na mesma posição) e aplica a tecla; **Não**
mantém só leitura (o Studio não pergunta de novo por alguns segundos). Também pelo menu da aba/arquivo e pelo botão
**Tornar seu…** da faixa; **Novo arquivo** num projeto vinculado faz a mesma pergunta. Depois disso o projeto não
atualiza mais com o ModBridge.

**Personagem:** num projeto com o parceiro do Cyberpunk, Opções › **Escolher** abre a tela com a aparência, o jeito de falar e o que ele faz
na história.

**Opções (sem código):** o botão **Opções** (barra de ferramentas, cabeçalho do Explorador ou faixa do nativo) existe em todo
projeto. Traz a **IA deste projeto** e as opções que o nativo (ou o seu manifesto, na lista `"options"`) declara — texto, número inteiro, número
decimal, liga/desliga ou lista — com a ajuda de cada uma, o padrão e **Voltar ao padrão**. Os valores ficam em
`"optionValues"` do manifesto do **seu** projeto (o projeto continua vinculado). Com o projeto rodando, salvar recarrega
o projeto com os valores novos. Nos scripts: `ctx.Options.Get<T>("chave")` ([SCRIPTS.md §11](SCRIPTS.md#11-opções-sem-código-ctxoptions-e-nativos)).

## 11. Arquivos de IA e Abrir com IA

Todo projeto aberto no Studio ganha **arquivos de IA**: com eles, qualquer ferramenta de IA — Claude Code, GitHub Copilot,
Cursor, Grok, Gemini CLI, Codex — consegue criar e alterar o mod do zero sabendo a estrutura, as regras e a **API exata
da versão instalada**, e verifica/roda o que fez pelo servidor MCP do ModBridge. Proposta completa:
[propostas/ARQUIVOS-IA.md](propostas/ARQUIVOS-IA.md).

| Arquivo | Para |
| --- | --- |
| `AGENTS.md` | fonte única (Codex, Copilot, Cursor, Grok, Zed...): o que é o projeto, jogo, pastas, regras, como verificar/rodar, receitas, armadilhas |
| `CLAUDE.md` | Claude Code: importa o `AGENTS.md` (`@AGENTS.md`) + skills e MCP |
| `.claude/skills/<receita>/SKILL.md` | Claude Code: uma skill por receita (`/novo-evento`, `/nova-acao`, `/novo-cerebro`, `/novo-reflexo`, `/memoria`, `/opcoes`, `/testar-projeto`, `/criar-mod-do-zero`) |
| `.github/copilot-instructions.md`, `.cursor/rules/modbridge.mdc`, `.grok/rules/modbridge.md`, `.grok/GROK.md`, `GEMINI.md` | ponteiros para o `AGENTS.md` (sem texto duplicado) |
| `.mcp.json`, `.vscode/mcp.json`, `.cursor/mcp.json` | servidor MCP `modbridge`: `"<ModBridge.exe>" mcp --project "<pasta>"` |
| `.claude/settings.json` | Claude Code: o servidor `modbridge` do `.mcp.json` já aprovado (`enabledMcpjsonServers`) e as ferramentas dele liberadas (`permissions.allow`: `mcp__modbridge` e `mcp__modbridge__*`) — só isso: nada de Bash nem de outras ferramentas |
| `.modbridge/ai/GUIA.md` | guia completo: ciclo de vida, `ScriptContext`, sessões, ações, eventos, cérebros, reflexos, memória, opções, conexões, diagnósticos MB e como resolver |
| `.modbridge/ai/REFERENCIA-API.md` | todos os tipos e membros públicos do SDK, Scripting (com os reflexos), Ai e Memory, com assinatura e documentação — gerada da versão em uso |
| `.modbridge/ai/JOGO.md` | guia do jogo do projeto + catálogo de eventos + capacidades (+ `ItemKinds`/`MobKinds` no Minecraft) |
| `.modbridge/ai/receitas/*.md` | as receitas em texto neutro |
| `.modbridge/ai/versao.json` | o que o Studio usa para saber quando atualizar (versão, jogo, data, hashes, caminho do exe) |

**Quando são criados e atualizados.** Ao criar um projeto, copiar um exemplo, usar um nativo, "Tornar este projeto seu"
e ao **abrir** um projeto: se faltam, são criados; se a versão do ModBridge, o jogo, o caminho do `ModBridge.exe`, a
pasta do projeto ou o vínculo com um nativo mudou, o Studio **regera só o que é gerado** — `.modbridge/ai/**`, o bloco
entre `<!-- modbridge:inicio vX -->` e `<!-- modbridge:fim -->` do `AGENTS.md`/`CLAUDE.md`, os ponteiros, as skills, a
entrada `modbridge` das configs MCP (as outras entradas ficam como estão) e as entradas do ModBridge no
`.claude/settings.json`.

- **Suas instruções:** escreva as suas regras na seção **"## Suas instruções"** do `AGENTS.md` (ou do `CLAUDE.md`), fora
  dos marcadores: o Studio nunca mexe nela. Um `AGENTS.md` que você já tinha (sem marcadores) vira essa seção.
- **Ponteiros e skills editados** não são sobrescritos: o Studio compara com o que ele gravou (hash no `versao.json`) e
  só avisa no Console. Para receber a versão nova, apague o arquivo e use **Atualizar arquivos de IA**.
- **Claude Code sem perguntas para o MCP (`.claude/settings.json`):** o Studio só **acrescenta** `"modbridge"` à lista
  `enabledMcpjsonServers` e `mcp__modbridge` e `mcp__modbridge__*` (as duas formas que o Claude Code aceita para "todas as
  ferramentas do servidor") a `permissions.allow`, sem duplicar e sem tirar nada: as suas outras chaves (`model`,
  `hooks`, `env`...), os outros itens das listas e as regras `deny`/`ask` ficam como estão. Exemplo de um arquivo novo:

  ```json
  {
    "enabledMcpjsonServers": [
      "modbridge"
    ],
    "permissions": {
      "allow": [
        "mcp__modbridge",
        "mcp__modbridge__*"
      ]
    }
  }
  ```

  O Studio anota no `versao.json` (`"claudeSettings"`) o que garantiu: se você **tirar** uma dessas entradas, ela não volta
  (aviso no Console); o mesmo vale se você puser `"modbridge"` em `disabledMcpjsonServers` ou `mcp__modbridge`/
  `mcp__modbridge__*` em `permissions.deny`/`ask`. JSON inválido (ou `permissions` que não é objeto, lista que não é
  lista) não é tocado — só aviso. Apagar o arquivo faz ele voltar inteiro no próximo **Atualizar arquivos de IA**. Na
  primeira vez que o Claude Code abre a pasta, ele pede para **confiar na pasta** (o `.claude/settings.json` do projeto
  só vale depois disso); daí em diante as ferramentas `verificar_projeto`, `rodar_projeto`... rodam sem perguntar. As
  outras ferramentas (Bash, editar arquivos...) continuam pedindo permissão como sempre.
- **Jogo do projeto:** a chave `"game"` do manifesto manda (`"game": "minecraft"`, `"vrchat"`, ... ou `"geral"`); sem
  ela, vale a categoria do exemplo copiado ou o que o código usa (ex.: `minecraft:` em vários `.cs`); senão, genérico.
- **Desligar:** `"aiFiles": false` no `modbridge.project.json` (nada é criado nem alterado, nem o `.claude/settings.json`).
- **Projeto que usa um nativo:** os arquivos ficam na pasta do seu projeto; o guia explica que o código é do nativo e que
  editar pede **Tornar este projeto seu**. Os exemplos e nativos do ModBridge em si nunca recebem os arquivos (só as cópias).
- Avisos (ponteiro editado, JSON inválido numa config MCP, entrada tirada do `.claude/settings.json`...) aparecem no
  painel **Console**.

**Abrir com IA.** **Criar com IA › Abrir com outra ferramenta** (com um projeto aberto), lista as ferramentas
encontradas no PATH — `claude` (Claude Code), `code` (VS Code + Copilot), `cursor`, `grok`, `gemini` e `codex` — e abre a
escolhida **na pasta do projeto**: as de terminal no Windows Terminal (ou no Prompt de Comando, se ele não existir), os
editores com a pasta. Antes de abrir, o Studio confere os arquivos de IA. O campo **"O que você quer fazer?"** é
opcional: o Claude Code, o Codex e o Gemini CLI já começam com o pedido; nas outras ferramentas o pedido é copiado para a
área de transferência para você colar. Sem nenhuma ferramenta instalada, o diálogo mostra o link de instalação de cada
uma (**Procurar de novo** depois de instalar). O mesmo diálogo tem **Atualizar arquivos de IA**, que regera tudo na hora.
A ferramenta sempre abre com a pasta do projeto como diretório de trabalho — é de lá que o Claude Code lê o `CLAUDE.md`,
o `.mcp.json` e o `.claude/settings.json`.

**Abrir sozinho ao abrir um projeto.** Para a ferramenta abrir sem clicar em nada:

- **Neste projeto:** no diálogo **Abrir com IA**, escolha a ferramenta e marque **Abrir automaticamente com este
  projeto**. Fica no manifesto: `"aiTools": { "autoOpen": "claude" }` (as outras chaves de `aiTools` ficam). Desmarcar
  grava `"autoOpen": "none"` (este projeto não abre nada sozinho, mesmo com a preferência global) — ou só tira a chave,
  se a preferência global for "Nenhuma".
- **Em todos os projetos:** **Configurações → Abrir com IA → "Abrir uma ferramenta de IA ao abrir um projeto"**:
  Nenhuma (padrão), Claude Code, Codex, Gemini, Grok, VS Code ou Cursor (`autoOpenAiTool` no `studio.json`). Vale quando
  o projeto não define a sua. O link **Preferência global…** do diálogo abre esse campo.

Ao abrir, criar ou copiar um projeto (e ao reabrir o último quando o Studio inicia), se a ferramenta configurada estiver
no PATH ela abre sozinha na pasta, como o botão (sem pedido inicial; os arquivos de IA são conferidos antes). Se não
estiver, só um aviso. **Uma vez por projeto em cada sessão do Studio:** reabrir o mesmo projeto (ou abri-lo depois de já
ter usado o botão com a mesma ferramenta) mostra um aviso no canto, sem bloquear nada — **"Abrir o Claude Code de novo?"**
com **Abrir** e **Agora não** (sumir sozinho = não abre). Recarregar a página do Studio, ligar/desligar um nativo ou
"Tornar este projeto seu" não contam como abrir o projeto.

## 12. Servidor MCP

O `ModBridge.exe` também é um **servidor MCP** (Model Context Protocol): com ele, a ferramenta de IA verifica, roda e
observa o projeto sozinha — compila e lê os erros, roda no jogo simulado ou no jogo de verdade, lê o log, olha o estado do
jogo e manda comandos de chat para testar.

```text
"<caminho do ModBridge.exe>" mcp --project "<pasta do projeto>"
```

- Fala por **stdio** (JSON-RPC, uma mensagem por linha). **Não abre janela**, nem bandeja, nem o editor: cada ferramenta
  abre o seu processo, que convive com o Studio aberto. Termina quando a ferramenta fecha a conexão.
- Os arquivos de IA (seção 11) já trazem a configuração pronta em `.mcp.json`, `.vscode/mcp.json` e `.cursor/mcp.json`,
  com o caminho do `ModBridge.exe` desta instalação, e no Claude Code o servidor já vem aprovado e com as ferramentas
  liberadas (`.claude/settings.json`). Só configure à mão se a sua ferramenta não ler esses arquivos.
- Log do servidor: no stderr (a ferramenta costuma mostrar) e em `%LOCALAPPDATA%\ModBridge\mcp.log` (no modo portátil,
  `dados\mcp.log`). Nada de credenciais nas respostas.
- Em desenvolvimento, o mesmo servidor está no `ModBridge.Host`: `ModBridge.Host.exe mcp --project "<pasta>"` (use o
  executável compilado; o `dotnet run` escreve no stdout e atrapalha o protocolo).

### Configurar à mão

Troque `C:\ModBridge\ModBridge.exe` e `D:\Projetos\MeuMod` pelos seus caminhos (no JSON, cada `\` vai dobrada: `\\`).

| Ferramenta | Onde | Configuração |
| --- | --- | --- |
| **Claude Code** | `.mcp.json` na pasta do projeto (ou `claude mcp add modbridge -- "C:\ModBridge\ModBridge.exe" mcp --project "D:\Projetos\MeuMod"`) | `{"mcpServers": {"modbridge": {"command": "C:\\ModBridge\\ModBridge.exe", "args": ["mcp", "--project", "D:\\Projetos\\MeuMod"]}}}` |
| **GitHub Copilot** (VS Code) | `.vscode/mcp.json` | `{"servers": {"modbridge": {"type": "stdio", "command": "C:\\ModBridge\\ModBridge.exe", "args": ["mcp", "--project", "D:\\Projetos\\MeuMod"]}}}` |
| **Cursor** | `.cursor/mcp.json` | `{"mcpServers": {"modbridge": {"command": "C:\\ModBridge\\ModBridge.exe", "args": ["mcp", "--project", "D:\\Projetos\\MeuMod"]}}}` |
| **Gemini CLI** | `.gemini/settings.json` na pasta do projeto | `{"mcpServers": {"modbridge": {"command": "C:\\ModBridge\\ModBridge.exe", "args": ["mcp", "--project", "D:\\Projetos\\MeuMod"], "timeout": 720000}}}` |
| **Codex** | `%USERPROFILE%\.codex\config.toml` | `[mcp_servers.modbridge]` com `command = 'C:\ModBridge\ModBridge.exe'` e `args = ["mcp", "--project", 'D:\Projetos\MeuMod']` |
| **Grok** (e outras) | a configuração de servidores MCP da ferramenta | servidor do tipo **stdio**: comando = o `ModBridge.exe`; argumentos = `mcp`, `--project`, a pasta |

- **Tempo limite:** `rodar_projeto` espera o tempo pedido (`segundos`, até 600) e mais a compilação. Se a ferramenta
  cortar chamadas longas, aumente o tempo limite dela (Gemini: `timeout` acima, em ms; Claude Code: variável
  `MCP_TOOL_TIMEOUT`, em ms) ou peça menos segundos.
- **Primeira vez:** o `ModBridge.exe` se extrai na primeira execução (pode levar alguns segundos); se a ferramenta
  desistir de esperar o servidor subir, tente de novo (no Claude Code, a variável `MCP_TIMEOUT`, em ms, aumenta essa
  espera).

### As ferramentas

| Ferramenta | Parâmetros | O que faz |
| --- | --- | --- |
| `info_projeto` | — | nome, versão do ModBridge, jogo, nativo (código só leitura), os `.cs` por pasta-padrão, se está rodando agora (Studio, segundo plano, `ModBridge.Host` ou este MCP), memória, aprendizado e arquivos de IA |
| `verificar_projeto` | `incluir_avisos` (sim), `maximo` (50) | compila sem rodar e devolve os diagnósticos C# e MB — os mesmos do painel Problemas — com `arquivo:linha:coluna` e **como resolver**; `ok` = sem erros |
| `buscar_documentacao` | `consulta`, `maximo` (5) | busca em `.modbridge/ai/` (guia, referência da API desta versão, jogo, receitas); sem essa pasta, na documentação embutida do ModBridge; devolve arquivo, seção, linha e trecho |
| `listar_eventos` | `jogo`, `filtro` | catálogo de eventos (para `[OnEvent]` e `WakeOn`) com capacidade, source/target e chaves de `data`; com um jogo conectado, marca os que chegam de verdade |
| `listar_capacidades` | `jogo` | com um jogo conectado, as capacidades da sessão e as que faltam; sem jogo, todas as conhecidas |
| `rodar_projeto` | `segundos` (30), `mock` (não), `manter_rodando` (não), `sessao` | roda o projeto e devolve compilação, componentes, erros de script com `arquivo:linha`, eventos vistos e o fim do log. `mock=true`: jogo simulado (um bridge próprio com `--mock`, sessão `mock-1`; estado e memória numa pasta temporária, sem mexer nos do projeto). `mock=false`: o jogo conectado ao bridge do ModBridge (a sessão do manifesto ou a conectada), com o estado e a memória do projeto. `manter_rodando=true`: continua depois de responder, até `parar_projeto` (ou 30 min) |
| `parar_projeto` | — | para a execução iniciada por este MCP e devolve o resumo; não para a do Studio nem a do segundo plano (diz como parar) |
| `ler_logs` | `ultimas` (200) | últimas linhas de `.state/execucao.log`: da execução atual — Studio, segundo plano, `ModBridge.Host` ou MCP — ou da última |
| `estado_do_jogo` | `raio` (24) | jogador (posição, vida, mãos, fome), outros jogadores, entidades perto e parceiros (dono, vida, alvo); usa a execução do MCP se houver (inclusive o mock), senão o jogo conectado |
| `enviar_chat` | `texto`, `esperar_segundos` (3) | manda uma mensagem como o jogador (precisa de `player.chat`) — ex.: `!seguir` — e devolve o que o log do projeto ganhou depois. Comandos do jogo (`/...`) não são enviados |
| `ler_memoria` | `personagem`, `mundo` | só leitura: a lista das memórias ou, de um personagem, resumo, fatos, últimos episódios e relações |
| `resumo_aprendizado` | `reflexo`, `maximo_pesos` (12) | só leitura: decisões, estatísticas e os pesos mais fortes de cada reflexo (`.state/aprendizado/`); com `reflexo`, também o viés e as últimas decisões |

Todas as ferramentas têm tempo limite e respondem em JSON curto; erro esperado (projeto inválido, bridge fora do ar, jogo
sem a capacidade) volta como resultado com a explicação e o que fazer.

**Um executor por projeto.** Enquanto um projeto roda — F5 no Studio, projeto ativo em segundo plano, `ModBridge.Host`
ou o próprio MCP —, `.state/execucao.json` diz quem roda (some sozinho quando para, mesmo se o processo morrer) e o log
vai também para `.state/execucao.log` (o da execução anterior fica em `execucao.anterior.log`). O `rodar_projeto` vê isso
e **recusa** rodar uma segunda cópia (as duas agiriam no mesmo jogo e gravariam o mesmo estado): ele diz quem está rodando
e sugere `ler_logs`; `estado_do_jogo` e `enviar_chat` continuam funcionando com o projeto rodando no Studio.

Ciclo sugerido para a IA: `info_projeto` → `buscar_documentacao` → editar os `.cs` → `verificar_projeto` até `ok` →
`rodar_projeto(mock=true)` → com o jogo aberto, `rodar_projeto(manter_rodando=true)` + `enviar_chat`/`estado_do_jogo`/
`ler_logs` → `parar_projeto`. A receita `testar-projeto` dos arquivos de IA segue esse caminho.
