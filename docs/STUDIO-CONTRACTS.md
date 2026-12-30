# ModBridge Studio — Contratos

Contrato entre as partes do **ModBridge Studio** (IDE para escrever as interações em C#, Lua ou TypeScript): o modo
projeto do `ModBridge.Scripting`, os serviços de linguagem (`ModBridge.Studio.Language`) e o app
(`ModBridge.Studio`). Complementa o [CONTRACTS.md](CONTRACTS.md); a IA local (motor-llm, cérebros, painel IA)
tem contrato próprio em [IA-CONTRACTS.md](IA-CONTRACTS.md). Mudou algo aqui? Atualize todos os lados.

Decisões do usuário (2026-12-19): janela própria (.NET 10 + WebView2) com o editor **Monaco**
embutido localmente; pastas com **handlers tipados**; IDE **integrado ao host** (executar/parar,
log, eventos, sessão); **autocomplete** com opção de desligar — desligado, não roda nem em
segundo plano.

## 1. Estrutura de um projeto

```
<projeto>/
├── modbridge.project.json      manifesto (abaixo)
├── Principal/                  ação principal: classes IModScript (OnStart/OnTick/OnEvent/OnStop)
├── Eventos/
│   └── <tipo do evento>/       ação de evento: classes [OnEvent("<tipo>")] : IEventHandler
│                               (ex.: Eventos/companion.interact/, Eventos/entity.died/, Eventos/entity.todos/)
├── Acoes/
│   ├── Sincronas/              ações síncronas: [Action("nome")] : ISyncAction
│   └── Assincronas/            ações assíncronas: [Action("nome")] : IAsyncAction
├── Cerebros/                   cérebros (IA local): [Brain("nome")] : Brain<T> — percebem, pedem uma decisão à IA e agem
├── Reflexos/                   reflexos (aprendizado, nível 1): [Reflex("nome")] : ReflexBrain<TSense> — agem a cada tique e aprendem (§10)
├── Planos/                     receitas de planos em JSON (*.json, grupo "plans"; não compiladas) — ctx.Plans (§11)
├── Conexoes/                   conexão com o jogo: IConnectionHandler (sessão conectou/caiu)
└── Compartilhado/              código comum (helpers, tipos) usado pelas outras pastas
```

- Todos os `*.cs` do projeto (recursivo, exceto `bin/`, `obj/`, `.state/`, `.studio/`) são
  compilados **juntos num só assembly** (um `AssemblyLoadContext` coletável por versão). Assim
  handlers, ações e helpers se enxergam.
- As pastas são convenção de organização e servem ao IDE (modelos, ícones, validações §6). O
  runtime descobre os componentes pelos tipos/atributos, não pela pasta.
- Nomes de pasta do evento: o próprio tipo (`companion.interact`). Curinga: como `*` não é
  permitido em nomes de pasta no Windows, usa-se a palavra **`todos`** no lugar dele —
  `Eventos/entity.todos/` ↔ `[OnEvent("entity.*")]`, `Eventos/todos/` ↔ `[OnEvent("*")]`. O atributo
  continua com `*`; só a pasta usa `todos`.

`modbridge.project.json`:

```json
{
  "formatVersion": 1,
  "name": "Meu projeto",
  "description": "",
  "sdkVersion": "0.1",
  "tickMs": 50,
  "session": ""
}
```

`session` vazio = a única sessão conectada. Seção opcional **`ai`** (perfis de IA local; `formatVersion` continua 1;
sem ela vale `AiSettings.Default`, só o perfil `padrao` com o modelo padrão do motor) — formato e regras em
[IA-CONTRACTS §3.1](IA-CONTRACTS.md#31-perfis-ai-no-modbridgeprojectjson):

```json
"ai": {
  "defaultProfile": "visao",
  "profiles": {
    "visao":  { "model": "gemma-4-E2B-it", "device": "gpu:0", "preload": true },
    "rapido": { "model": "Qwen3.5-0.8B", "device": "gpu:1", "fallback": ["visao"] }
  }
}
```

O `SaveManifest` só escreve `ai` se ela existia ou não é a padrão. Um diretório é projeto se tiver esse arquivo; sem ele, o
host continua no modo antigo (um arquivo = um script, `_shared/`), que segue suportado.

Propriedades opcionais dos **nativos e opções sem código** (§9): `"native"` (marca um nativo), `"nativeRef"` (o projeto
usa um nativo), `"nativeOrigin"` (o projeto veio de um nativo), `"options"` (opções declaradas) e `"optionValues"`
(valores escolhidos). Propriedades que o host não conhece voltam como estavam no `SaveManifest`.

## 2. API do modo projeto (`ModBridge.Scripting`, namespace `ModBridge.Scripting`)

Tipos para quem escreve o projeto:

```csharp
/// Ação de evento. Pode haver vários [OnEvent] na mesma classe.
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class OnEventAttribute : Attribute
{
    public OnEventAttribute(string eventType);   // "companion.interact", "entity.*", "*"
    public string EventType { get; }
    public string? EntityId { get; init; }        // filtro opcional (source ou target)
}
public interface IEventHandler
{
    Task HandleAsync(ScriptContext ctx, GameEvent e);
}

/// Ação nomeada, chamável por scripts, handlers e pelo botão "Executar ação" do Studio.
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ActionAttribute : Attribute
{
    public ActionAttribute(string name);
    public string Name { get; }
    public string? Description { get; init; }
    public ActionConcurrency Concurrency { get; init; }   // padrão Replace
}
public enum ActionConcurrency { Replace, Queue, Parallel, Skip }

/// Síncrona: roda inteira dentro do tick de quem chama, sem esperar o jogo. Chamadas ao SDK são
/// disparadas com ctx.Fire(...) (sem await; erros vão para o log).
public interface ISyncAction { void Run(ScriptContext ctx, ActionArgs args); }

/// Assíncrona: pode esperar respostas do jogo e durar vários ticks; cancelável.
public interface IAsyncAction { Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct); }

/// Conexão com o jogo (sessão).
public interface IConnectionHandler
{
    Task OnConnectedAsync(ScriptContext ctx);
    Task OnDisconnectedAsync(ScriptContext ctx, string reason);
}

/// Argumentos de ação (valores JSON-serializáveis).
public sealed class ActionArgs : IReadOnlyDictionary<string, object?>
{
    public static ActionArgs Empty { get; }
    public static ActionArgs Of(params (string Key, object? Value)[] items);
    public T Get<T>(string key, T defaultValue = default!);
    // + membros de IReadOnlyDictionary
}
```

Acréscimos ao `ScriptContext` (valem também no modo antigo, onde `Actions` fica vazio):

```csharp
public ActionRunner Actions { get; }
public void Fire(Func<Task> call, string? description = null);   // dispara sem esperar; loga erro

public sealed class ActionRunner
{
    public void Run(string name, ActionArgs? args = null);                      // síncrona
    public Task RunAsync(string name, ActionArgs? args = null, CancellationToken ct = default); // assíncrona (ou síncrona embrulhada)
    public bool IsRunning(string name);
    public void Cancel(string name);
    public IReadOnlyList<ActionInfo> List();
}
public sealed record ActionInfo(string Name, string Kind /* "sync" | "async" */, string? Description, ActionConcurrency Concurrency, string File);
```

Estado: cada componente (script principal, handler, ação, conexão) tem seu `ctx.State`, preservado
entre recargas por nome de classe completo (mesma regra do modo antigo: JSON).

Runtime do projeto:

```csharp
public sealed class ScriptProject
{
    public const string ManifestFileName = "modbridge.project.json";
    public static bool IsProject(string directory);
    public static ScriptProject Load(string directory);              // lê o manifesto
    public static ScriptProject Create(string directory, string name, string? description = null); // cria pastas + manifesto
    public string Directory { get; }
    public ProjectManifest Manifest { get; }
    public IReadOnlyList<string> GetSourceFiles();                   // *.cs (regras de exclusão do §1)
    public void SaveManifest();
    public static IReadOnlyList<ProjectFolder> StandardFolders { get; }   // Principal, Eventos, Acoes/Sincronas, ...
}
public sealed record ProjectManifest(int FormatVersion, string Name, string Description, string SdkVersion, int TickMs, string Session);
public sealed record ProjectFolder(string RelativePath, string Kind, string DisplayName, string Description);
// Kind: "main" | "events" | "sync-actions" | "async-actions" | "brains" | "reflexes" | "connections" | "shared"
// "brains" = Cerebros/ ("Cérebros"), depois de Acoes/Assincronas (IA-CONTRACTS §4)
// "reflexes" = Reflexos/ ("Reflexos"), logo depois de Cerebros/ (§10)

public sealed class ProjectHostOptions
{
    public string ProjectDirectory { get; set; }
    public bool WatchForChanges { get; set; } = true;        // hot reload ao salvar
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(120);
    public string? StateDirectory { get; set; }              // padrão <projeto>/.state
    public IScriptLog? Log { get; set; }
    public TimeSpan StopTimeout { get; set; } = TimeSpan.FromSeconds(3);
}

public sealed class ProjectHost : IAsyncDisposable
{
    public ProjectHost(ModBridgeClient client, GameSession session, ProjectHostOptions options);
    public ScriptProject Project { get; }
    public int Version { get; }
    public ProjectBuildResult? LastBuild { get; }
    public event EventHandler<ProjectBuildResult>? Built;           // a cada compilação (ok ou não)
    public event EventHandler<ScriptErrorEventArgs>? ScriptError;   // erro em tempo de execução
    public Task<ProjectBuildResult> StartAsync(CancellationToken ct = default);   // compila, carrega, OnStart/OnConnected
    public Task<ProjectBuildResult> ReloadAsync(CancellationToken ct = default);  // erro de compilação = mantém a versão anterior rodando
    public void Tick();
    public void DispatchEvent(GameEvent e);
    public Task<long> RunTickLoopAsync(TimeSpan interval, long maxTicks = 0, CancellationToken ct = default);
    public Task PumpEventsAsync(CancellationToken ct = default);    // assina Events e despacha
    public Task RunActionAsync(string name, ActionArgs? args = null, CancellationToken ct = default);
    public IReadOnlyList<WeakReference> GetUnloadedContexts();
    public Task StopAsync(CancellationToken ct = default);
}
public sealed record ProjectBuildResult(
    bool Success, int Version, IReadOnlyList<ScriptDiagnostic> Diagnostics, TimeSpan Duration,
    IReadOnlyList<ProjectComponentInfo> Components);
public sealed record ProjectComponentInfo(
    string Kind /* "main" | "event" | "sync-action" | "async-action" | "connection" | "brain" */,
    string Name, string TypeName, string File, string? EventType);
```

`ModBridge.Host` ganha `--project <pasta>` (usa o `ProjectHost`).

**Cérebros e IA local** (resumo; contrato em [IA-CONTRACTS §4](IA-CONTRACTS.md#4-scripting-namespace-modbridgescripting)):

- `[Brain("nome", Profile = ..., EveryMs = 3000, WakeOn = [...], MaxCallsPerMinute = 30, StartEnabled = true, DryRun = false)]`
  numa classe pública derivada de `Brain<TDecision>` (decisão tipada, via JSON) ou de `Brain` (= `Brain<string>`,
  texto livre ou só ferramentas). Sem o atributo, a classe é ignorada (regra MB0006, §6).
- A classe sobrescreve `Perceive(Perception p, BrainCycle cycle)` (monta o pedido: `Prompt`, `Screen`, `Context`,
  `Note`, `Facts`, `Conversation`, `Profile`, `Vote`, `Skip`) e `ActAsync(decisão, ctx, cycle, ct)`; opcionais:
  `SystemPrompt`, `Tools(ctx)` (só com `string`), `ShouldThink`, `Fallback` (motor fechado/erro de IA),
  `OnStartAsync`/`OnStopAsync`.
- Ciclo: `start` → a cada `EveryMs` e a cada evento de `WakeOn`; **sem fila** (gatilho durante um ciclo vira
  "pendente"); `DryRun` decide e registra sem agir.
- `ScriptContext` ganha `Brains` (`BrainController`: `List`, `Start`, `Stop`, `Wake`, `SetDryRun`, `IsRunning`);
  extensões `ctx.Ai(perfil?)` (`AiClient`), `ctx.Llm()` (cliente cru do motor) e `ctx.AiMemory()`.
- `ProjectHost` ganha `ListBrains()`, `ControlBrain(nome, ação)` e o evento `BrainCycleCompleted`;
  `ProjectManifest` ganha `Ai` (`AiSettings`). `ScriptCompiler.DefaultUsings` + `ModBridge.Llm` e `ModBridge.Ai`.

Catálogo de eventos (fonte única para o IDE e para as validações; espelha o CONTRACTS §4/§5):

```csharp
public static class EventCatalog
{
    public static IReadOnlyList<EventTypeInfo> All { get; }
    public static bool IsKnown(string eventTypeOrPattern);          // tipo do catálogo ou curinga que casa com algum ("entity.*", "*")
    public static bool Matches(string pattern, string eventType);    // "entity.*" casa "entity.died"
    /// Tipos disponíveis para uma sessão com estas capacidades (session.* sempre).
    public static IReadOnlyList<EventTypeInfo> ForCapabilities(IEnumerable<string> capabilities);
}
public sealed record EventTypeInfo(string Type, string Description, string? Capability,
    string Source, string Target, IReadOnlyList<string> DataKeys, string? Payload);
```

Mapa evento → capacidade: `entity.*` e `player.chat` → `events.entity`; `sound.played` →
`perception.hearing`; `perception.changed` → `events.perception`; `companion.*` →
`events.companion`; `session.opened`/`session.closed` → nenhuma; `entity.updated` → nenhuma (opt-in).

`ProjectTemplates` (§5) e `EventCatalog` ficam em `ModBridge.Scripting`.

## 3. Serviços de linguagem (`ModBridge.Studio.Language`, net10.0)

Pacotes: `Microsoft.CodeAnalysis.CSharp.Workspaces` e `Microsoft.CodeAnalysis.CSharp.Features`
**5.12.0** (o Features exige versões idênticas; toda a solução usa Roslyn 5.12.0). Namespace
`ModBridge.Studio.Language`. Linhas e colunas **1-based** (como o Monaco), exceto os semantic
tokens, que seguem o formato LSP (0-based, codificação relativa).

```csharp
public sealed class LanguageServiceOptions
{
    public IReadOnlyList<string> AdditionalReferences { get; set; } = [];   // além de TPA + Sdk + Scripting + Llm + Ai + Google.Protobuf
    public bool CompletionEnabled { get; set; } = true;
}

public sealed class LanguageService : IDisposable
{
    public LanguageService(LanguageServiceOptions? options = null);
    public static IReadOnlyList<string> TokenTypes { get; }       // legenda dos semantic tokens (ordem = índice)
    public static IReadOnlyList<string> TokenModifiers { get; }
    public void OpenProject(string projectDirectory);             // carrega todos os .cs (regras do §1)
    public void CloseProject();
    public void SetDocument(string path, string text);            // cria ou atualiza (texto do editor, não do disco)
    public void RemoveDocument(string path);
    public void RenameDocument(string oldPath, string newPath);   // os três ignoram caminhos de metadados

    public Task<int[]> GetSemanticTokensAsync(string path, CancellationToken ct = default);
    public Task<IReadOnlyList<DiagnosticInfo>> GetDiagnosticsAsync(string path, CancellationToken ct = default);   // compilador + regras MB (§6)
    public Task<IReadOnlyList<DiagnosticInfo>> GetProjectDiagnosticsAsync(CancellationToken ct = default);
    public Task<IReadOnlyList<TextEditInfo>> FormatDocumentAsync(string path, CancellationToken ct = default);
    public Task<IReadOnlyList<TextEditInfo>> FormatRangeAsync(string path, int startLine, int startColumn, int endLine, int endColumn, CancellationToken ct = default);
    public Task<IReadOnlyList<TextEditInfo>> FormatOnTypeAsync(string path, int line, int column, char typed, CancellationToken ct = default); // '}' ';' '\n'

    /// Liga/desliga o autocomplete. Desligado: nenhum serviço de completion é criado/aquecido e as
    /// chamadas abaixo retornam vazio sem tocar no Roslyn Features; trabalho em andamento é cancelado.
    public bool CompletionEnabled { get; set; }
    public Task<CompletionListInfo> GetCompletionsAsync(string path, int line, int column, CancellationToken ct = default);
    public Task<CompletionItemInfo> ResolveCompletionAsync(string path, CompletionItemInfo item, CancellationToken ct = default); // documentação sob demanda
    public Task<SignatureHelpInfo?> GetSignatureHelpAsync(string path, int line, int column, CancellationToken ct = default);   // também desligado com CompletionEnabled=false
    public Task<HoverInfo?> GetHoverAsync(string path, int line, int column, CancellationToken ct = default);

    // navegação (F12 / Ctrl+F12 / Shift+F12) e documentos de metadados
    public static string MetadataRoot { get; }                    // %TEMP%\modbridge-metadados (virtual, nunca gravado)
    public static bool IsMetadataPath(string path);
    public Task<IReadOnlyList<NavigationTarget>> GetDefinitionsAsync(string path, int line, int column, CancellationToken ct = default);
    public Task<IReadOnlyList<NavigationTarget>> GetImplementationsAsync(string path, int line, int column, CancellationToken ct = default);
    public Task<IReadOnlyList<NavigationTarget>> GetReferencesAsync(string path, int line, int column, bool includeDeclaration, CancellationToken ct = default);
    public Task<MetadataDocumentInfo?> GetMetadataDocumentAsync(string path, CancellationToken ct = default);
}

public sealed record DiagnosticInfo(string File, string Id, string Severity /* error|warning|info|hint */, string Message,
    int StartLine, int StartColumn, int EndLine, int EndColumn);
public sealed record TextEditInfo(int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText);
public sealed record CompletionListInfo(IReadOnlyList<CompletionItemInfo> Items, bool IsIncomplete);
public sealed record CompletionItemInfo(string Label, string Kind /* nome do CompletionItemKind do Monaco */, string InsertText,
    string? Detail, string? Documentation, string SortText, string FilterText,
    int ReplaceStartLine, int ReplaceStartColumn, int ReplaceEndLine, int ReplaceEndColumn, string? Data);
public sealed record SignatureHelpInfo(IReadOnlyList<SignatureInfo> Signatures, int ActiveSignature, int ActiveParameter);
public sealed record SignatureInfo(string Label, string? Documentation, IReadOnlyList<ParameterInfo> Parameters);
public sealed record ParameterInfo(string Label, string? Documentation);
public sealed record HoverInfo(string Markdown, int StartLine, int StartColumn, int EndLine, int EndColumn);
public sealed record NavigationTarget(string Path, int StartLine, int StartColumn, int EndLine, int EndColumn, bool IsMetadata);
public sealed record MetadataDocumentInfo(string Path, string Title, string Text);   // só leitura
```

Cores: **só** pela classificação do Roslyn (`Classifier`). Palavra-chave contextual (`var`, `async`,
`await`, `value`, `record`, `get`, `set`, `init`, `yield`, `nameof`, `where`...) só é colorida quando
o compilador a classifica como palavra-chave naquele ponto. No editor, o tokenizador léxico do
Monaco para C# fica **desligado**: comentários e strings também vêm do Roslyn. Lua e TypeScript usam as cores do próprio Monaco;
os tipos vêm de `lang/types` e os diagnósticos do motor pelos mesmos `lang/diagnostics` e `lang/projectDiagnostics`.

Legenda mínima dos tokens (`TokenTypes`): `keyword`, `controlKeyword`, `namespace`, `class`,
`record`, `struct`, `interface`, `enum`, `enumMember`, `delegate`, `typeParameter`, `method`,
`extensionMethod`, `property`, `field`, `event`, `parameter`, `variable`, `constant`, `label`,
`string`, `stringEscape`, `number`, `comment`, `xmlDoc`, `operator`, `preprocessor`, `excluded`.
Modificador: `static`.

### 3.1 Navegação e documentos de metadados

RPC (JSON camelCase): `lang/definition` e `lang/implementations` (`{path, line, column}`),
`lang/references` (`{path, line, column, includeDeclaration}`; ausente = `true`) → `NavigationTarget[]`
(`{path, startLine, startColumn, endLine, endColumn, isMetadata}`, fim exclusivo);
`lang/metadataDocument` (`{path}`) → `{path, title, text}` ou `null`. Arquivo desconhecido ou nada
sob o cursor: lista vazia (nunca erro).

- **Símbolo**: o do cursor (declaração ou referência; aceita o cursor logo depois do nome),
  normalizado — extensão reduzida → original, genérico construído → definição, alias → alvo,
  acessor → propriedade/evento, construtor implícito → tipo, `this`/`base`/`var`/`int` → o tipo.
  Namespace → vazio.
- **Definição (F12)**: declarações no código do usuário (classe `partial` → várias; locais e
  parâmetros → a declaração). Símbolo de DLL → **um** destino `isMetadata` no documento de
  metadados do tipo de topo, no nome do símbolo (parâmetro → o dono; senão o tipo; senão linha 1).
- **Referências (Shift+F12)**: `SymbolFinder.FindReferencesAsync` só nos documentos do usuário;
  com `includeDeclaration`, as declarações no código do usuário. Vale para símbolos de DLL (ex.:
  todas as chamadas de `ctx.Log.Info`). Nunca locais em documentos de metadados.
- **Implementações (Ctrl+F12)**, só código do usuário: interface → quem implementa; classe →
  derivadas (transitivo; + ela mesma se não for abstrata — ex.: em `Brain<T>`, os cérebros);
  membro de interface/`abstract`/`virtual`/`override` → implementações e overrides (+ ele mesmo se
  tiver corpo). Outros símbolos: o mesmo que a definição.
- Resultados sem duplicatas, ordenados por caminho, linha e coluna.

**Documentos de metadados** (como o "[from metadata]" do Visual Studio; só leitura):

- Caminho virtual, nunca gravado: `Path.Combine(MetadataRoot, <assembly>, <nome de metadados do
  tipo de topo> + ".cs")`, ex. `…\modbridge-metadados\ModBridge.Scripting\ModBridge.Scripting.ScriptContext.cs`.
  A pasta é o assembly que **define** o tipo (para `List<T>` com as referências do runtime:
  ``System.Private.CoreLib\System.Collections.Generic.List`1.cs``). Título: nome de exibição + ` [metadados]`
  (`ScriptContext [metadados]`, `List<T> [metadados]`).
- Texto: `#region Assembly <identidade>` + aviso + `#endregion`, `using` dos namespaces citados
  (System primeiro), `namespace` em bloco e o tipo com membros `public`/`protected`/`protected
  internal` (sem implícitos, acessores, construtor estático nem membros gerados de record), a
  documentação XML em `///`, sem corpo (`;`). Atributos: só `[Flags]` e `[Obsolete]`.
- Ficam num segundo projeto do workspace (`ModBridge.Metadados`, mesmas opções e referências, sem os
  usings globais): cores (`GetSemanticTokensAsync`), hover e as três navegações funcionam no caminho
  virtual (F12 dentro da aba leva ao tipo/membro de metadados ou à declaração local). Diagnósticos,
  formatação e autocomplete devolvem vazio; `GetProjectDiagnosticsAsync` só vê o projeto principal.
- `OpenProject`/`CloseProject` descartam os documentos; `GetMetadataDocumentAsync` regenera pelo
  caminho (acha o assembly entre as referências e o tipo pelo nome de metadados; não achou → `null`).

## 4. O app (`ModBridge.Studio`, net10.0-windows, WPF + `Microsoft.Web.WebView2` 1.0.4402.50)

- Uma janela; dentro, um WebView2 com a UI web servida localmente por
  `SetVirtualHostNameToFolderMapping("studio.modbridge", <pasta wwwroot>)`. Sem internet em uso.
- **Monaco `monaco-editor` 0.58.0** (MIT). Não vai versionado no repositório: um target MSBuild
  baixa `https://registry.npmjs.org/monaco-editor/-/monaco-editor-0.58.0.tgz`, confere o SHA-512
  `Lj5hlfT4zdM5GSG9VxTHslWnwibGBvO6d9Mq/+9zmb1CkTZnib4+uAZUKl1zg+tMHRgY2OGax6hHKZNBtldR1g==`
  (integridade publicada pelo npm), extrai `package/min/vs/**` para `obj/` (cache) e copia para a
  saída em `wwwroot/monaco/vs`. Falha de download/hash = erro de build com mensagem clara.
- Ponte JS ↔ .NET: `window.chrome.webview.postMessage` / `WebMessageReceived`, JSON-RPC simples
  (`{id, method, params}` → `{id, result}` ou `{id, error}`; notificações sem `id`). O app é dono
  dos dois lados e documenta os métodos em `host/src/ModBridge.Studio/README.md`.
- Funcionalidades:
  - explorador do projeto com as pastas do §1 (ícone por tipo), abas, salvar (Ctrl+S), salvar tudo,
    novo/abrir projeto, projetos recentes, renomear/excluir arquivo;
  - **novo arquivo por tipo** (modelos §5): ação principal, ação de evento (escolhendo o tipo de
    evento — lista do catálogo + o que a sessão conectada suporta), ação síncrona, ação
    assíncrona, cérebro, conexão, compartilhado;
  - **exemplos**: galeria agrupada por pasta (`host/examples/<grupo>/<exemplo>`: Geral, Minecraft, VRChat, Mídia, IA local…), aberta como cópia
    num diretório escolhido (o original nunca é alterado); versões do mesmo exemplo num cartão só e exemplos com IA
    só com a IA ativa (regra no §7);
  - **nativos** e **opções sem código** (§9): galeria "Nativos…", projeto vazio que usa um nativo (arquivos do nativo só
    leitura com selo "nativo"), "Tornar este projeto seu?" na primeira tecla, painel **Opções**;
  - editor: cores do §3, validação ao digitar (marcadores + painel **Problemas**), auto-indentação
    e formatação ao digitar `}`/`;`/Enter, "Formatar documento" (Shift+Alt+F), formatar ao salvar
    (opção), hover, ajuda de assinatura e autocomplete (opção);
  - **configurações** persistidas em `%LOCALAPPDATA%\ModBridge\studio.json`: autocomplete
    (padrão ligado), formatar ao salvar, tema claro/escuro, tamanho da fonte, projetos recentes,
    endereço do Control API;
  - **execução integrada**: conectar ao bridge (status), escolher a sessão, ver capacidades;
    Executar/Parar o projeto (`ProjectHost`), hot reload ao salvar, botão "Executar ação"
    (lista de ações do projeto), painel **Console** (log dos scripts e da compilação), painel
    **Eventos** (ao vivo, com filtro por tipo), e erros de execução no Console com arquivo:linha.
- Autocomplete desligado: o front-end **remove** os provedores de completion e signature help do
  Monaco e não manda nenhuma requisição desses tipos; o back-end põe
  `LanguageService.CompletionEnabled = false`.
- **IA local** (motor-llm; contrato e RPC `ai/*`, `run/brains`, `run/brainControl` em
  [IA-CONTRACTS §6](IA-CONTRACTS.md#6-studio)):
  - barra de status: item **IA** (ponto colorido + modelo, ou "fechado"; o clique abre IA e modelos), alimentado pelo
    `AiStatusMonitor` do `ModBridge.Runtime` (IA-CONTRACTS §5);
  - painel inferior **IA** (ao lado de Console/Problemas/Eventos) com as vistas **Chamadas** (hora, origem,
    perfil → modelo, resultado, ms, tokens; ao expandir: system, contexto, prompt, miniatura do print, resposta,
    ferramentas), **Cérebros** (iniciar/parar/acordar/"só registrar" e a última decisão) e **Memória** (memória dos
    personagens; abaixo);
  - diálogo **IA e modelos** (barras e bandeja), o único lugar da **IA padrão** (`aiDefaultModel`), com o teste dela
    (`ai/test` com o perfil `modelo:padrao`), **Modelos online**, modelos com Carregar (gpu:0, gpu:1, cpu)/Descarregar e, em
    Avançado, placas e caminho do motor;
  - **Opções › IA deste projeto** (`project/ai`, `project/saveAi`): a opção `ai-model` do projeto ou, sem ela, o `model` do
    perfil padrão. A primeira gravação copia o manifesto para `.studio/modbridge.project.antes-ia.json`;
  - **Opções › Avançado › Perfis de IA do código**: editor da seção `ai`, com teste por perfil;
  - Criar mod, Programar e Blender mostram a IA em uso e mandam o modelo; a escolha própria deles fica em
    `localStorage` (`mb.agentModels`; as chaves antigas `mb.mod`, `mb.coding` e `mb.blender` são lidas uma vez e mantidas);
  - **modelos online** (RPC `ai/online`, `ai/acceptOnline {textVersion}`, `ai/revokeOnline` — IA-CONTRACTS §6): o aceite
    é do **motor** (fonte única; o Studio não guarda nada). `state.aiOnline` no front-end (consultado ao abrir o diálogo
    e depois de cada decisão; notificação interna `aiOnline`). Modelo online = nome `provedor:modelo` (`isOnlineName` em
    `ai.js`, a mesma regra de `AiMotors.IsOnlineModel`): selo `badge online` com o provedor e "dados saem do computador"
    nas listas (`modelChoiceLabel`, linhas da tabela, editor de perfis, ai-model das Opções, rastro). Escolher um online
    sem o aceite (`ensureOnlineConsent`) abre o diálogo com `title`/`text` do motor **sem mudar uma palavra**; "Aceitar"
    manda a `textVersion` mostrada (origem `modbridge-studio`); "Agora não" desfaz a escolha. Escolher como IA padrão um
    modelo online grava `aiDefaultModel` depois do aceite. Revogar volta
    `aiDefaultModel` online para `""`. `ai/test` com `consentRequired` mostra o botão do aceite. `ai/trace`: `provider` e
    `costUsd` (selo e "custo: US$ …" na chamada);
  - explorador: grupo **Cérebros** com ícone próprio; bandeja: linha da IA na dica, item "IA: …" e "Abrir motor-llm";
  - configurações (`studio.json`): `aiEnabled` (padrão ligado; desligado = nenhuma consulta ao motor),
    `motorLlmPath`, `startMotorWithStudio` (padrão desligado), `aiDefaultModel` (o modelo de IA padrão do ModBridge;
    vazio = o padrão do motor-llm — aplicado ao processo em `AiMotors.DefaultModel`: todo perfil sem `model` e toda
    opção `ai-model` deixada no padrão usam esse modelo, em todos os projetos, a partir do próximo pedido; IA.md §4.1).
- **Memória dos personagens** (`ModBridge.Memory`, `ctx.Memory("Nome")` / `ctx.Memory("Nome", global: true)`): aba
  **Memória** do painel IA. Lista agrupada por mundo (a global à parte, por último) com fatos/episódios/relações e
  "atualizado há…"; ao escolher uma: resumo, fatos (chave → valor JSON), relações (afinidade de -1 a 1 em barra + selo,
  encontros, visto por último, última nota) e episódios (mais novos primeiro: hora, tipo, sobre, importância, texto);
  apagar um item; **Limpar memória** (confirma). De onde vem:
  - projeto aberto **rodando no Studio** (F5 ou segundo plano, mesmo processo): o `ProjectHost.Memory` dele, ao vivo
    (apagar mexe nas mesmas instâncias que os scripts usam e grava na hora); a aba relê a cada 3 s enquanto visível;
  - projeto **parado**: um `MemoryStore` temporário na pasta do projeto, no formato da seção `memory` do manifesto
    (`ScriptProject.CreateMemoryOptions()`: `"storage": "json"` → `<projeto>/.state/memoria`, padrão; `"sqlite"` →
    `<projeto>/.state/memoria.db`), gravado e descartado ao fim de cada operação; sem nada gravado ainda, a lista vem
    vazia e nada é criado; manifesto ilegível = o padrão (JSON) e um aviso (`warning`);
  - sem projeto: lista vazia.
  - **Limpar** = `MemoryStore.DeleteAsync`: apaga a memória do disco e, ao vivo, esvazia a instância que os scripts
    seguram (eles continuam usando, do zero); o personagem sai da lista até ganhar algo novo.

  | Método | Parâmetros | Resultado |
  | --- | --- | --- |
  | `memory/list` | — | `{projectDirectory, source:"none"\|"running"\|"disk", storage:"json"\|"sqlite"\|null, location, memories:[{world, name, isGlobal, facts, episodes, relationships, hasSummary, updatedAtMs}], warning}` |
  | `memory/get` | `{world, name}` | `{world, name, isGlobal, summary, facts:[{key, value}], episodes:[{id, time, text, kind, about, importance, source, gameDay}], relationships:[{who, affinity, meetings, firstSeenMs, lastSeenMs, notes}], updatedAtMs, source}` ou `null` |
  | `memory/deleteFact` | `{world, name, key}` | a memória atualizada (como `memory/get`) ou `null` |
  | `memory/deleteEpisode` | `{world, name, id}` | idem |
  | `memory/deleteRelationship` | `{world, name, who}` | idem |
  | `memory/clear` | `{world, name}` | a lista atualizada (como `memory/list`) |

  `world` é o que veio em `memory/list` (a global usa `_global`, `MemoryStore.GlobalWorld`); nomes sem diferenciar
  maiúsculas; tempos em ms (Unix). A parte sem WPF (`Services/MemoryBrowser.cs`) é compilada também pelos testes do
  Studio (`MemoryBrowserTests`).

## 5. Modelos de arquivo (novos arquivos pelo IDE)

| Tipo | Pasta | Conteúdo inicial |
| --- | --- | --- |
| Ação principal | `Principal/` | `public sealed class X : ModScript` com `OnStart`, `OnTick` comentado |
| Ação de evento | `Eventos/<tipo>/` | `[OnEvent("<tipo>")] public sealed class X : IEventHandler` |
| Ação síncrona | `Acoes/Sincronas/` | `[Action("x")] public sealed class X : ISyncAction` |
| Ação assíncrona | `Acoes/Assincronas/` | `[Action("x")] public sealed class X : IAsyncAction` |
| Cérebro (kind `brain`) | `Cerebros/` | `[Brain("x", EveryMs = 3000, WakeOn = ["player.chat"])] public sealed class X : Brain<X.Decisao>` com `Perceive` e `ActAsync` (modelo em [IA-CONTRACTS §4.2](IA-CONTRACTS.md#42-execução-runner)) |
| Reflexo (kind `reflex`) | `Reflexos/` | `[Reflex("x", TickMs = 150)] public sealed class X : ReflexBrain<X.Sentido>` com `Configure` (percepção, ações, impacto, bom senso, trava) |
| Conexão | `Conexoes/` | `public sealed class X : IConnectionHandler` |
| Compartilhado | `Compartilhado/` | `public static class X { }` |

Os modelos ficam em `ModBridge.Scripting` (`ProjectTemplates.Create(kind, className, eventType?)`,
retorna o texto) para que Studio e testes usem os mesmos.

## 6. Validações próprias (além do compilador)

Diagnósticos com id `MBxxxx`, calculados pelos serviços de linguagem:

| Id | Severidade | Regra |
| --- | --- | --- |
| MB0001 | warning | Classe em `Eventos/<tipo>/` sem `[OnEvent]`, ou com tipo diferente do nome da pasta (`todos` na pasta = `*` no atributo) |
| MB0002 | warning | Tipo de evento desconhecido (fora do catálogo do CONTRACTS §5 e sem curinga) |
| MB0003 | warning | `ISyncAction` fora de `Acoes/Sincronas/` ou `IAsyncAction` fora de `Acoes/Assincronas/` |
| MB0004 | warning | Ação síncrona com `await`, `.Result`, `.Wait()` ou `GetAwaiter().GetResult()` |
| MB0005 | error | Dois `[Action]` com o mesmo nome no projeto, dois `[Brain]` com o mesmo nome, ou dois `[Reflex]` com o mesmo nome (sem diferenciar maiúsculas) |
| MB0006 | info | `IEventHandler`/`ISyncAction`/`IAsyncAction`/`IConnectionHandler` sem o atributo exigido, derivada de `Brain<T>` sem `[Brain]`, `[Reflex]` sem `ReflexBrain<T>` (ou o contrário), ou classe abstrata/não pública (o runtime ignora) |
| MB0007 | warning | Classe derivada de `Brain<T>` fora de `Cerebros/`, ou reflexo (`ReflexBrain<T>`/`[Reflex]`) fora de `Reflexos/` |
| MB0008 | warning | Perfil de IA desconhecido: `[Brain(Profile = "x")]`, `ctx.Ai("x")` ou `.Profile("x")` com literal fora de `ai.profiles` do manifesto (e ≠ `padrao`) |
| MB0009 | warning | `WakeOn` com tipo de evento desconhecido (catálogo, aceita curinga) |
| MB0010 | warning | Cérebro com `Tools` sobrescrito e decisão tipada (`TDecision` ≠ `string`): as ferramentas são ignoradas |
| MB0020 | error | (Do `ProjectHost`, ao compilar.) O projeto usa um nativo (`"nativeRef"`) que não foi encontrado na pasta de nativos: nada compila; a versão anterior, se houver, continua (§9) |

As regras MB0005–MB0010 dos cérebros estão em [IA-CONTRACTS §6](IA-CONTRACTS.md#6-studio).

## 7. Exemplos (`host/examples/`)

Organizados por grupo (`host/examples/<grupo>/<exemplo>`; id na galeria = `"<grupo>/<exemplo>"`; o
`host/examples/LEIAME.md` explica o layout):

- `geral/` — só a API genérica; rodam em qualquer jogo com as capacidades usadas e **contra o mock sem
  alteração**. Simples: `01-OlaMundo` (principal), `02-DiaENoite` (principal + ação síncrona),
  `03-OuvirSons` (evento `sound.played`), `04-CompanheiroAmigo` (evento `companion.interact`),
  `05-ContadorDeQuedas` (evento `entity.died` + estado), `09-GestosNoVr` (evento `vr.gesture`),
  `10-RegrasNoVr` (principal + evento `vr.rule`). Complexos: `06-GuardaPatrulha`,
  `07-AssistenteDeColeta`, `08-ArenaDeOndas`.
- `<jogo>/` — um conjunto por jogo implementado, com **3 simples de categorias diferentes
  (movimentação, NPC, pensamento/reação) + 2 complexos (segundo player/companheiro; ação-reação do
  player principal)**, usando IDs e regras do jogo mas só pelo SDK; também rodam contra o mock sem
  lançar erros; o `LEIAME.md` termina com "Compatível com outros jogos: sim/não (motivo)". Hoje:
  `minecraft/`, `vrchat/`, `cyberpunk/` e `darksouls3/`; `bg3/` e `witcher3/` só com o LEIAME até existirem os shims.
- `midia/` — ferramentas de mídia (§15 do CONTRACTS): `01-Prints`, `02-ClipesDeAudio`,
  `03-ReplayDeMomentos`.
- `ia/` — **IA local** (motor-llm; galeria "IA local", depois de Mídia; guia em [IA.md](IA.md), contrato em
  [IA-CONTRACTS §9](IA-CONTRACTS.md#9-exemplos-hostexamplesia)). Simples: `01-OQueEstouVendo` (visão: print + prompt +
  system + contexto numa linha), `02-NpcQueConversa` (NPC que responde no chat), `03-ReacaoAoPerigo`
  (`DecideAsync<T>` com enum). Complexos: `04-CompanheiroComCerebro` (cérebro com ferramentas do companheiro) e
  `05-ConselhoDeIAs` (cérebro do jogador com votação entre perfis e `DryRun`). Todos têm a seção `ai` (perfis
  `visao` e `rapido`), rodam contra o mock **com e sem** o motor e o `LEIAME.md` termina com "Compatível com
  outros jogos: sim/não (motivo)".

**Galeria** (`Services/ExampleCatalog.cs`, sem WPF, testado em `ExampleCatalogTests`):

- **Versões**: exemplos com o **mesmo número** no início da pasta, **na mesma categoria** (ex.:
  `minecraft/06-MemoriaDoParceiro` e `minecraft/06-MemoriaDoParceiroIA`), são versões do mesmo exemplo: **um cartão**
  com a escolha **sem IA** / **com IA** (as sem IA primeiro; a primeira é a padrão; se duas versões tiverem o mesmo
  rótulo, vale o nome da pasta sem o número). Pastas sem número nunca se juntam. O nível continua pelo número (06 =
  complexo nos grupos de jogo). `examples/list` devolve um item por cartão, com `versions:[{id, label, name,
  description, summary, fileCount, requiresAi}]`; o `id` copiado é o da versão escolhida.
- **Exemplo que usa IA** = categoria `ia/` **ou** `"requiresAi": true` na raiz do `modbridge.project.json` (ignorado pelo
  runtime). Com a IA **não ativa** (IA desligada ou motor-llm fechado — `enabled && available` do status, o mesmo da
  barra de status), o botão de abrir fica desligado com a dica "Precisa da IA local ativa (IA e modelos…)" e um atalho
  para o diálogo **IA e modelos**; o cartão muda na hora com `ai/status`. O `examples/copy` aplica a mesma regra no .NET
  (consulta o motor antes de recusar) e responde com erro claro.

Os testes descobrem os projetos por grupo: todos compilam sem erros; `geral/` e os de jogo rodam contra o
mock; `midia/`, `vrchat/` e `ia/` têm suítes próprias (`ia/`: `host/tests/ModBridge.IntegrationTests/Ai/ExamplesAiTests.cs`,
sem o motor e com o FakeMotor; o grupo está em `TestUtil.SeparatelyTestedExampleGroups`).

## 8. Distribuição e execução em segundo plano

Decisões do usuário (2026-12-19): **um único `ModBridge.exe`**; o **bridge roda como processo
filho** iniciado e supervisionado pelo app; **modo bandeja** (com a janela fechada, o bridge e o
projeto ativo continuam; o projeto roda sozinho quando um jogo conecta; opção de iniciar com o
Windows); **instalação assistida do mod** por jogo.

### 8.1 Pacote

- `tools/publish.ps1` (raiz) gera `dist/ModBridge.exe`: compila o bridge em release
  (`modbridge-bridge.exe` e `modbridge.exe`), o
  Studio (com o Monaco) e publica com `dotnet publish -r win-x64 --self-contained
  -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true
  -p:ModBridgeBundleDir=<staging>`; grava também `dist/ModBridge.exe.sha256`.
- **Build rápido** (pedido do usuário): compressão do single-file **desligada por padrão**
  (`EnableCompressionInSingleFile=false`; o bundler do .NET não tem nível de compressão, só
  liga/desliga) — `-Compress` liga quando se quer um .exe menor; sem ReadyToRun e sem trimming;
  `-SkipBridge` reaproveita o bridge já compilado; o cargo é
  incremental e o Monaco fica em cache no `obj/`. O script mostra o tempo de cada etapa.
- `IncludeAllContentForSelfExtract`: na primeira execução o .NET extrai tudo (pasta temporária do
  usuário) e o app roda de lá, então `AppContext.BaseDirectory` e `Assembly.Location` funcionam e o
  Roslyn encontra as referências para compilar os scripts.
- Layout dentro do pacote (relativo a `AppContext.BaseDirectory`): `bridge/modbridge-bridge.exe`,
  `bridge/modbridge.exe`, `catalogo.json` (a cópia da lista dos mods; `-Catalogo <arquivo>` usa outra, `-ExigirCatalogo` para sem ela), `drivers/ViGEmBus_<versão>.exe` (instalador oficial,
  SHA-256 conferido no publish e no uso), `examples/**`, `nativos/**` (§9), `wwwroot/**` (com `wwwroot/monaco/vs/**`).
- **Nenhum mod de jogo vai dentro**: `tools/conferir-pacote.ps1` recusa a montagem e o `.exe` que tenham um. Eles são baixados (CONTRACTS §28.1).
- Sem dependências instaladas além do WebView2 Runtime: bridge com runtime C estático (`bridge/.cargo/config.toml`).
- **Pasta de dados** (`ModBridgeHome.ApplyKnownLocation`): `MODBRIDGE_HOME`; `dados` ao lado do `.exe`; `%ProgramData%\Evmach\ModBridge`, se
  existe. Sem nenhuma, `DataLocationWindow` pergunta antes de gravar qualquer coisa. Onde esta documentação diz
  `%LOCALAPPDATA%\ModBridge`, leia "a pasta de dados".
- **Modo portátil** (`ModBridgeHome`, em `ModBridge.Runtime`): a pasta `dados` ao lado do `ModBridge.exe` vira a pasta
  de dados (define `MODBRIDGE_HOME` no processo; o bridge filho herda). `tools/ModBridge-portatil.cmd` (copiado para
  `dist/` e incluído no `.zip` da release) cria a pasta e põe a extração do pacote em `dados\.net`
  (`DOTNET_BUNDLE_EXTRACT_BASE_DIR`).
- O `ModBridge.Studio.csproj` inclui `$(ModBridgeBundleDir)\**` como conteúdo quando a propriedade
  é passada (sem ela, build de desenvolvimento normal).
- `.github/workflows/versao.yml`: uma tag `v*` testa, roda o `publish.ps1 -Compress` e publica
  `ModBridge-<versão>-windows-x64.zip` + `SHA256SUMS.txt` ([VERSOES.md](VERSOES.md)).

### 8.2 `ModBridge.Runtime` (net10.0, Windows)

```csharp
namespace ModBridge.Runtime;

/// Onde achar os executáveis: opção explícita → MODBRIDGE_BRIDGE_EXE → <base>/bridge/ →
/// (desenvolvimento) <repo>/bridge/target/{release,debug}/.
public static class BridgeLocator
{
    public static string? FindBridgeExe(string? explicitPath = null);
    public static string? FindCliExe(string? explicitPath = null);   // modbridge.exe
}

public enum BridgeState { Stopped, Starting, Running, Attached, Crashed, Failed }

public sealed class BridgeSupervisorOptions
{
    public string? ExecutablePath { get; set; }
    public IReadOnlyList<string> Arguments { get; set; } = ["--no-prompt"];   // consentimento do gamepad é pela GUI
    public bool RestartOnCrash { get; set; } = true;
    public TimeSpan RestartDelay { get; set; } = TimeSpan.FromSeconds(2);
    public int MaxRestartsPerMinute { get; set; } = 5;
    public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromSeconds(20);
}

/// Inicia o bridge como processo filho (Job Object: morre junto com o app), espera
/// MODBRIDGE_READY, reinicia se cair. Se já houver um bridge respondendo no pipe padrão, só
/// se anexa a ele (State = Attached, não inicia outro).
public sealed class BridgeSupervisor : IAsyncDisposable
{
    public BridgeSupervisor(BridgeSupervisorOptions? options = null);
    public BridgeState State { get; }
    public bool OwnsProcess { get; }
    public string? ControlAddress { get; }      // ex.: "pipe://modbridge-control"
    public string? GameLinkAddress { get; }
    public event EventHandler<BridgeState>? StateChanged;
    public event EventHandler<BridgeLogLine>? Log;   // stdout/stderr do bridge
    public Task StartAsync(CancellationToken ct = default);
    public Task StopAsync(CancellationToken ct = default);   // só encerra se OwnsProcess
}
public sealed record BridgeLogLine(DateTimeOffset Time, string Text, bool IsError);

public enum AgentState { Idle, WaitingForBridge, WaitingForGame, Running, Error }

public sealed class ProjectAgentOptions
{
    public string ProjectDirectory { get; set; } = "";
    public string? ControlAddress { get; set; }
    public string? Game { get; set; }                 // null = qualquer jogo; senão só sessões desse jogo
    public IScriptLog? Log { get; set; }
}

/// Roda o projeto ativo sozinho: espera o bridge, espera uma sessão de jogo, inicia o ProjectHost
/// (tick + eventos); quando a sessão cai, para e volta a esperar.
public sealed class ProjectAgent : IAsyncDisposable
{
    public ProjectAgent(ProjectAgentOptions options);
    public AgentState State { get; }
    public string? SessionId { get; }
    public ProjectHost? Host { get; }
    public event EventHandler<AgentState>? StateChanged;
    public event EventHandler<ProjectBuildResult>? Built;
    public event EventHandler<ScriptErrorEventArgs>? ScriptError;
    public Task StartAsync(CancellationToken ct = default);
    public Task StopAsync(CancellationToken ct = default);
}

/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run
public static class AutoStart
{
    public static bool IsEnabled(string appName = "ModBridge");
    public static void Enable(string exePath, string arguments = "--tray", string appName = "ModBridge");
    public static void Disable(string appName = "ModBridge");
}

/// Uma instância só: a segunda repassa os argumentos à primeira (pipe local) e sai.
public sealed class SingleInstance : IDisposable
{
    public static SingleInstance? TryAcquire(string name, Action<string[]> onSecondInstance);
}

public static class GamepadDriver
{
    public static Task<int> RunSetupAsync(string? cliPath = null, CancellationToken ct = default); // modbridge.exe setup gamepad --yes
}
```

### 8.3 `ModBridge.Installers` (net10.0)

```csharp
namespace ModBridge.Installers;

public enum InstallState { NotDetected, GameFound, LoaderMissing, Installed, Outdated, UnsupportedVersion, NotSupportedYet }
public sealed record GameInstallTarget(string Id, string DisplayName, string ModsDirectory, string? LoaderVersion);
public sealed record GameInstallStatus(InstallState State, string Message, IReadOnlyList<GameInstallTarget> Targets, string? HelpUrl)
{
    public IReadOnlyList<GameNote> Notes { get; init; }   // avisos do jogo; o diagnóstico mostra cada um
}
public sealed record GameNote(string Id, string Title, string Text, bool Warning);
public sealed record InstallResult(bool Success, string Message, string? InstalledPath);

public interface IGameModInstaller
{
    string GameId { get; }            // "minecraft", "bg3", "witcher3", "cyberpunk"
    string DisplayName { get; }
    GameInstallStatus Detect(string? gameDirectory = null);
    Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default);
    Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default);
}

public static class GameInstallers
{
    public static IReadOnlyList<IGameModInstaller> All { get; }   // um por conector: baixado, compilado ao lado ou só conhecido pelo catálogo
    public static string? FindBundledMod(string gameId);          // <base>/mods/<jogo>/...
}
```

Minecraft: detecta `%APPDATA%\.minecraft` (ou a pasta informada), lê `launcher_profiles.json`,
lista os perfis Fabric com loader ≥ 0.20.1 para 26.4.x (`versions/fabric-loader-<loader>-26.4.x`)
e a pasta `mods` de cada um (`gameDir` do perfil ou `.minecraft/mods`); instala copiando o `.jar`
(remove `modbridge-*.jar` antigos); sem Fabric → `LoaderMissing` com link para
`https://fabricmc.net/use/installer/` e a versão exata a escolher. Fabric API é opcional (avisa).
BG3/Witcher 3: `NotSupportedYet` com a fase do ROADMAP. Skyrim, Cyberpunk e Dark Souls III: §8.4.

### 8.4 Integração no Studio

- Argumentos: `--tray` (inicia minimizado na bandeja), `--project <pasta>` (abre o projeto).
- Ao abrir: `SingleInstance`; `BridgeSupervisor.StartAsync`; se houver projeto ativo, o
  `ProjectAgent` começa a esperar jogo.
- Bandeja (`NotifyIcon`): Abrir Studio · Projeto ativo: <nome> · Executar/Parar · Iniciar com o
  Windows (✓) · Sair. Fechar a janela esconde na bandeja (opção); Sair encerra agente e bridge.
- Painel/diálogo **Jogos e mods**: status por jogo (`Detect`), botão Instalar/Atualizar/Remover;
  **Controle virtual**: status do ViGEmBus e botão Instalar (`GamepadDriver.RunSetupAsync`, com
  o consentimento na GUI).
- **Skyrim** no mesmo painel (`SkyrimInstaller`, fase 8): o cartão traz `skyrim` (`SkyrimCardDto`: pasta, versão,
  loja, SKSE, `Plugins.txt`, `bAlwaysActive`, arquivos do SKSE achados em Downloads, build do SKSE no pacote).
  Estados: `notDetected`, `unsupportedVersion` ("Skyrim X ainda não suportado (ModBridge suporta 1.7.104)"; GOG, Epic
  e Microsoft Store também), `loaderMissing` (sem SKSE ou SKSE de outra versão), `gameFound`, `installed`, `outdated`
  (arquivos instalados ≠ pacote, por SHA-256). Métodos: `skyrim/installSkse { source: "archive"|"bundled",
  archivePath? }` (consentimento na GUI antes, como o ViGEmBus), `skyrim/setAlwaysActive { enabled }`
  (`SkyrimCustom.ini`, `[General]`), `skyrim/launch` (`skse64_loader.exe` na pasta do jogo). Instalar/remover o
  ModBridge usa `games/install` / `games/uninstall` com o alvo `game`; o "arquivo do mod" é a pasta
  `mods/skyrim/` do pacote (dev: `games/skyrim/dist/`). Tudo o que é copiado vai para o manifesto
  `Data\SKSE\ModBridge\install.json`; remover apaga só o que está nele (e devolve os arquivos substituídos).
- **Cyberpunk** no mesmo painel (`CyberpunkInstaller`): o cartão traz `cyberpunk` (`CyberpunkCardDto`: pasta, versão, modo, runtime
  OpenXR ativo, outros mods, última abertura). O alvo é `game`; o "arquivo do mod" é a pasta `mods/cyberpunk/` do pacote (dev:
  `games/cyberpunk/dist/`).
  - **Busca:** pasta escolhida (`cyberpunkDirectory` no `studio.json`), depois todas as bibliotecas da Steam. `MB_CYBERPUNK_DIR` vale
    mais que as duas (testes). Só a 2.51 da Steam (arquivo 3.0.88.65183); outra versão ou loja → `unsupportedVersion`, e só dá para remover.
  - **Arquivos:** `bin\x64\modbridge-install.json` guarda o SHA-256 de cada DLL e é gravado **antes** da cópia, com `pending`. As DLLs
    são copiadas com nome temporário, conferidas e só então trocadas, a `hid.dll` por último: se parar no meio, o jogo abre sem o
    ModBridge e o cartão mostra **Reparar**. Um arquivo com o nosso nome e hash desconhecido nunca é trocado nem apagado. O
    `modbridge-dev.json` do `deploy-dev.ps1` é reconhecido e absorvido. Com o jogo aberto, nada muda.
  - **Modo:** `%LOCALAPPDATA%\ModBridge\cyberpunk\vr.toml`, chave `enabled` no topo (falta = monitor): é só como o jogo **começa**; dentro dele valem o menu do F8, o F8 segurado por 3 s (troca entre monitor e VR) e o painel do controle; nenhum deles grava `enabled`. O Studio só mexe nessa linha e em `[start]`
    (continuar do último save, menu no headset ou no monitor, voltar ao VR); as outras chaves são do [mb-vr-d3d12](../bridge/crates/mb-vr-d3d12/README.md). Remover o mod não apaga o arquivo. Aqui
    `%LOCALAPPDATA%` é literal, mesmo no modo portátil: é onde a DLL lê.
  - **Última abertura:** vem do `modbridge.log` mais novo (`bin\x64` ou `%LOCALAPPDATA%\ModBridge`) e de
    `cyberpunk\modbridge-cyberpunk.log`. O leitor (`CyberpunkLogs`) depende do texto destas linhas; quem mudar uma muda a outra:
    `proxy carregada em`, `… .dll ligada`, `o jogo segue sem o ModBridge: `, `desligado: `, `leitura desligada: `, `VR ligado`,
    `a imagem do jogo está no headset`, `… . Tentando de novo sozinho`, `VR desligado: `.
  - **Métodos:** `games/install`, `games/uninstall`, `cyberpunk/setVr { enabled }`, `cyberpunk/setDirectory { directory }` (nulo volta à
    Steam), `cyberpunk/setVrStart { continueLast?, menuOnMonitor? }`,
    `cyberpunk/setVrPlay { performance?, walkByHand?, hud?, frames?, dlss?, ownDlss?, latency?, followBody?, sharpness?, manualReload? }`, `cyberpunk/setMonitorPlay { frames?, dlss?, ownDlss?, latency?, sharpness? }` (o jogo no monitor, `[monitor]`), `cyberpunk/enterVr` (com o jogo aberto), `cyberpunk/headset` →
    `{ state: connected | missing | unknown, name }` e `cyberpunk/launch` (`steam://rungameid/1091500`; fora da Steam, o executável).
    Em VR e sem mods do próprio jogo, abre por `steam.exe -applaunch` com `--launcher-skip -skipStartScreen`.
  - **Headset:** `modbridge-bridge --vr-headset` pergunta ao runtime num processo à parte e responde em três linhas (situação, runtime,
    headset). Só com o Virtual Desktop: os outros abririam o programa deles na tela, então a resposta é `unknown`.
- **Baixar o mod** (`ConnectorStudioService`; tela em `js/connectors.js`, regras em `js/connector-rules.js`): `connectors/state` e `connectors/check` → `ConnectorsStateDto`;
  `connectors/prepare { gameId }` baixa, confere e deixa pronto, ou atualiza → `ConnectorResultDto`; `connectors/cancel` e `connectors/back { gameId }`; evento `connectors/changed` com o
  estado inteiro, também durante o download. A procura é a cada 6 horas e ao abrir. Com o jogo aberto, nada é trocado. O cartão do jogo traz `art` (o desenho, em `data:`) e `removing`.
- **Jogos que entram por DLL** (`DllGameInstaller`): os de `conectores/`, todos pelo `ConnectorInstaller` (CONTRACTS §28). O cartão traz `dllGame` (`DllGameCardDto`), com os textos e o desenho em `screen`; o `app/init` traz `connectors` (`{ id, name, gallery }`), para os nomes e filtros. As DLLs seguem as mesmas regras do Cyberpunk
  (`DllPackage` e `DllManifest`), na pasta do executável, com a `dinput8.dll` por último. Só nas versões conhecidas.
  - **Offline (Dark Souls III):** a tela mostra o aviso antes da primeira instalação, e o atalho `--play` nunca instala sozinho pela primeira vez. Se um arquivo
    nosso mudou e ficou na pasta, remover responde erro, para ninguém voltar ao online achando que a pasta está limpa.
  - **Métodos:** `dllGame/setMonitorPlay { gameId, frames?, dlss?, ownDlss?, latency?, fill?, sharpness? }` (`[monitor]` do `%LOCALAPPDATA%\ModBridge\<jogo>\vr.toml`),
    `dllGame/setVr { gameId, enabled }`, `dllGame/setVrPlay { gameId, … }` (os campos do `cyberpunk/setVrPlay`) e `dllGame/enterVr { gameId }`, só nos jogos com `HasVr` (nos outros o cartão traz `vr` nulo),
    `dllGame/setChoice { gameId, key, value }` (`[game]` do mesmo arquivo; `choices` e `choiceValues` do cartão), `dllGame/setDirectory { gameId, directory }` (`gameDirectories` no `studio.json`) e `dllGame/findNvidia { gameId, directory }`: copia `nvngx_dlss.dll` e
    `nvngx_dlssg.dll` do jogo da pessoa que tiver a versão mais nova (nulo = procurar nas bibliotecas da Steam). Abrir é `games/launch`.
- Configurações (`studio.json`): projeto ativo, rodar projeto ativo automaticamente (padrão
  ligado), fechar para a bandeja (padrão ligado), iniciar com o Windows (padrão desligado).

### 8.5 Status do mod por jogo (bandeja e Studio)

Pedido do usuário: mostrar na bandeja e no Studio se o mod foi detectado e se está executando.

```csharp
namespace ModBridge.Runtime;

public enum GameLinkState
{
    ModNotInstalled,   // jogo não detectado ou mod não encontrado nas pastas do jogo
    ModInstalled,      // mod encontrado no disco (IGameModInstaller.Detect), jogo não conectado
    Connected,         // há sessão desse jogo no bridge (o mod está executando)
    ScriptsRunning,    // conectado e o projeto ativo está rodando nessa sessão
}

public sealed record GameStatus(
    string GameId, string DisplayName, GameLinkState State,
    bool ModInstalled, string? ModVersion, string? InstalledPath,
    bool Connected, string? SessionId, string? GameVersion, IReadOnlyList<string> Sides,  // ex.: ["client","server"]
    DateTimeOffset? ConnectedSince, bool ScriptsRunning, string Summary);                 // Summary: texto curto pt-BR

public sealed class GameStatusMonitorOptions
{
    public string? ControlAddress { get; set; }
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);        // sessões (barato: ListSessions)
    public TimeSpan InstallCheckInterval { get; set; } = TimeSpan.FromSeconds(30); // disco (Detect)
    public Func<string, bool>? IsScriptsRunning { get; set; }   // sessionId → o agente está rodando nela?
}

/// Junta instalação (ModBridge.Installers) + sessões do bridge (ListSessions e eventos
/// session.opened/closed) num status por jogo. Também reporta sessões de jogos sem instalador
/// conhecido (ex.: "mock").
public sealed class GameStatusMonitor : IAsyncDisposable
{
    public GameStatusMonitor(GameStatusMonitorOptions? options = null);
    public IReadOnlyList<GameStatus> Current { get; }
    public event EventHandler<IReadOnlyList<GameStatus>>? Changed;
    public event EventHandler<GameStatus>? GameConnected;
    public event EventHandler<GameStatus>? GameDisconnected;
    public Task StartAsync(CancellationToken ct = default);
    public Task RefreshAsync(CancellationToken ct = default);   // força checagem (ex.: depois de instalar)
    public Task StopAsync(CancellationToken ct = default);
}
```

Na bandeja: o ícone muda conforme o melhor estado (cinza = bridge parado; azul = bridge ok,
nenhum jogo; verde = jogo conectado; verde com ponto = scripts rodando; vermelho = erro do bridge),
a dica mostra uma linha por jogo (`Summary`), e há notificação (opção, padrão ligado) quando um jogo
conecta/desconecta. No Studio: barra de status com o jogo conectado e o painel **Jogos e mods**
com o estado de cada jogo.

## 9. Nativos e opções sem código

Decisões do usuário (contrato 1.6, v0.3.6): "nativos" são projetos prontos mantidos com o app (nesta versão: **Parceiro
com IA** e **Parceiro sem IA**, as versões completas dos exemplos 06; os exemplos continuam). Um projeto VAZIO pode
**usar** um nativo (só leitura, atualiza com o app); ao começar a editar, o Studio oferece "tornar seu" (cópia). Opções
sem código num formulário ("Opções"), com os valores no manifesto do projeto.

### 9.1 Nativos no repositório e no pacote

- `host/nativos/<id>/` (ex.: `parceiro-ia`, `parceiro`): um projeto comum cujo `modbridge.project.json` tem a seção

  ```json
  "native": { "id": "parceiro-ia", "title": "Parceiro com IA", "description": "...", "requiresAi": true, "version": "0.3.6" }
  ```

  (`id` ausente = nome da pasta; `title`/`description` ausentes = os do manifesto; `requiresAi` também vale na raiz, como
  nos exemplos). Id válido: letras/números ASCII, `-`, `_`, `.`, até 64, sem começar com ponto.
- Build: o `ModBridge.Studio.csproj` copia `host/nativos/**` (sem `bin/`, `obj/`, `.state/`, `.studio/`) para
  `<saída>/nativos`; no publish vão dentro do `ModBridge.exe` (`IncludeAllContentForSelfExtract`), como os exemplos.
- Onde o app procura: `NativeProjects.DefaultDirectory` = `MODBRIDGE_NATIVES` (desenvolvimento, `ModBridge.Host`, testes)
  ou `<AppContext.BaseDirectory>/nativos`. Dados dos vinculados: `NativeProjects.DefaultDataDirectory` =
  `<MODBRIDGE_HOME ou %LOCALAPPDATA%\ModBridge>/nativos` (a mesma regra do `ModBridgeHome`, inclusive o modo portátil).

### 9.2 Projeto vinculado (`"nativeRef"`)

```json
{ "formatVersion": 1, "name": "Meu parceiro", "description": "", "sdkVersion": "0.1", "tickMs": 50, "session": "",
  "nativeRef": "parceiro-ia", "optionValues": { "nome": "Lia" } }
```

- Só um projeto **vazio** (sem `.cs` próprios; `NativeProjects.IsEmpty`) pode ser vinculado (`NativeProjects.Link`); um já
  vinculado pode trocar de nativo; `NativeProjects.Unlink` volta a vazio.
- `ScriptProject` resolve o `nativeRef` ao ler/reler o manifesto: `Native` (o nativo), `SourceDirectory` (= pasta do
  nativo), `GetSourceFiles()` (os `.cs` do nativo; `GetOwnSourceFiles()` = os do projeto), `StateDirectory`
  (`<dados>/nativos/<id>/.state`; a memória de personagem fica em `<estado>/memoria`). Herda do nativo `tickMs` e as
  seções `ai`/`memory` **que o projeto não tiver** (uma seção do projeto vale mais); o `SaveManifest` nunca grava no
  projeto o que veio do nativo.
- Nativo não encontrado: `NativeError` com o motivo; o `ProjectHost` não compila e publica o erro **MB0020** (a versão
  anterior, se houver, continua).
- `ProjectHost`: `ProjectHostOptions.NativesDirectory` / `NativesDataDirectory` (nulo = os padrões acima);
  `StateDirectory` nulo = `ScriptProject.StateDirectory`.

### 9.3 Tornar seu (`NativeProjects.Fork`)

Copia o estado (`<dados>/nativos/<id>/.state` → `<projeto>/.state`, sobrescrevendo) e os arquivos e subpastas do nativo
(sem sobrescrever os que o projeto já tem; o manifesto do nativo não é copiado); depois mescla no manifesto do projeto
`tickMs`, as seções `ai`/`memory` herdadas e as propriedades do nativo que o projeto não tem (`options`, `requiresAi`...;
nunca `native`), tira `nativeRef` e grava `"nativeOrigin": {"id", "version"}`. O Studio para antes a execução do projeto
(F5 e segundo plano), para o estado estar gravado. Falhou no meio: nada muda no manifesto; repetir completa a cópia.

### 9.4 Opções sem código

- Declaração em `"options"` (do nativo, no vinculado; senão do próprio projeto): `[ { "key", "label", "type", "default",
  "choices", "help", "min", "max" } ]`; `type`: `string` | `int` | `double` | `bool` | `choice` | `ai-model` | `ai-voice`
  (desconhecido = `string`); `choices`: textos ou `{value, label}`; itens sem `key` (ou repetidos) são ignorados; padrão
  inválido = sem padrão.
- `ai-voice` (`ProjectOptionTypes.AiVoice`; também `aivoice`, `ai_voice`, `voz`): uma voz do motor-llm, em texto de até 80
  letras. `""` = a voz padrão do motor; o nome de uma voz salva; ou o gênero (`masculino`, `feminino`, `outros`), com ou sem a
  idade. Nos scripts, `ctx.Voice.Speak(texto, voice: valor)`; se nenhuma servir, fala a padrão e a tela Áudio avisa. No
  Studio, a lista vem de `audio/voices` (com o motor fechado, só a padrão, os gêneros e o valor salvo).
- `ai-model` (`ProjectOptionTypes.AiModel`; também `aimodel`, `ai_model`, `modelo-ia`): um modelo de IA do motor-llm, em
  texto. `""` = **o modelo de IA padrão do ModBridge** (o do diálogo IA e modelos, `aiDefaultModel`); qualquer outro valor
  = o nome de um modelo (qualquer nome vale, mesmo com o motor fechado ou fora das `choices`, que aqui são só sugestões).
  Sem `"default"` (ou com um inválido), o padrão é `""`. Valor: texto sem espaços nas pontas, até 200 caracteres, sem
  quebra de linha; número, booleano, objeto ou lista = inválido. Nos scripts, o valor vira perfil de IA com
  `ctx.Ai().ProfileForModel(valor)` (IA.md §4.1). Exemplo:
  `{ "key": "modelo", "label": "Modelo de IA", "type": "ai-model", "help": "Padrão do ModBridge = o do diálogo IA e modelos." }`.
  Compatibilidade: uma opção antiga de modelo em `choice` continua um `choice` (só a lista); trocar a declaração para
  `ai-model` mantém os valores salvos (eram nomes de perfil = nomes de modelo, e `ProfileForModel` acha o perfil pelo nome).
- Valores em `"optionValues"` do manifesto do **projeto** (o vinculado continua vinculado), normalizados pelo tipo
  (`"3"` → 3 num `int`, `"1,5"` → 1.5 num `double`, `"sim"` → true, `choice` sem diferença de maiúsculas, `ai-model` sem
  espaços nas pontas); `null` = volta ao padrão. `ScriptProject.SetOptionValues` confere tudo antes de gravar (inválido =
  `ArgumentException`, nada gravado).
- Scripts: `ctx.Options` (`ScriptOptions`): `Get<T>(chave)` (salvo, senão o padrão; sem valor = `KeyNotFoundException`;
  não converte = `InvalidCastException`), `Get(chave, reserva)`, `TryGet`, `Has`, `IsSet`, `Keys`, `Definitions`.
- Com o projeto rodando: as opções entram no hash da versão do `ProjectHost`; gravar o manifesto (watcher) recarrega
  mesmo sem mudança no código — o `OnStart` da versão nova já lê os valores novos (o `ctx.State` continua).

### 9.5 Studio

- Barra de ferramentas: **Nativos** (galeria no estilo da de exemplos: título, selos IA/nativo/versão, descrição, `.cs` e
  opções; os que exigem IA desligados sem a IA ativa, com o atalho **IA e modelos…**) e **Opções**. Sem projeto (ou com um
  projeto que já tem código), escolher um nativo cria um projeto novo (vazio) e o vincula.
- Projeto vazio: aviso **"Projeto vazio — usar um nativo?"** no Explorador (lista de nativos) e na tela inicial.
- Vinculado: faixa no Explorador (nativo, versão, **Tornar seu…**, **Opções…**, **Trocar…**, **Deixar de usar**); os
  arquivos do nativo aparecem nas pastas-padrão com o selo **nativo** (`FileDto.native`), abrem em abas só leitura (selo
  "nativo"; `fs/read` aceita a pasta do nativo; `fs/write`/renomear/excluir recusam com "só leitura"); os serviços de
  linguagem trabalham sobre a pasta do nativo. **Novo arquivo** pergunta "Tornar este projeto seu?".
- Primeira tecla numa aba do nativo (`onDidAttemptReadOnlyEdit` do Monaco) → "Tornar este projeto seu? Os arquivos do
  nativo serão copiados para o projeto e ele deixa de atualizar sozinho" → **Sim**: `natives/fork`, reabre as mesmas abas
  (agora do projeto, mesma posição) e aplica a tecla; **Não**: continua só leitura (sem perguntar de novo por 30 s).
- Painel **Opções**: formulário pelos tipos (texto, número com `min`/`max`, caixa de seleção, lista, modelo de IA),
  ajuda, padrão e **Voltar ao padrão**; grava com `project/saveOptions`. `ai-model`: lista com **A padrão
  (`<modelo atual>`)** (valor `""`; o modelo atual = `aiDefaultModel`, senão o padrão do motor), todos os modelos que o
  motor informa (`ai/status`: carregado/carregando, padrão do motor, padrão do ModBridge; os online com o provedor e
  "dados saem do computador" — só listados com o aceite), as `choices` como sugestões e
  **Outro (digitar o nome)…**; com o motor fechado, o valor salvo e "Outro…"; a lista se refaz quando o motor abre
  (notificação `ai/status`). Escolher o padrão numa opção cujo `default` é `""` grava `null` (volta ao padrão).

| Método | Parâmetros | Resultado |
| --- | --- | --- |
| `natives/list` | — | `[{id, title, description, version, requiresAi, name, fileCount, optionCount, directory, titles}]` (por título); `titles` = `native.titles` (jogo → título): o front mostra o do jogo conectado |
| `natives/link` | `{id}` | `ProjectInfo` do projeto reaberto (vinculado). Erros: sem projeto, projeto com `.cs`, nativo inexistente, IA não ativa para `requiresAi` (consulta o motor antes de recusar), manifesto inválido |
| `natives/replace`, `examples/replace` | `{id}` | `{project, backupDirectory, stateBrought, stateLeftBehind}` — "Substituir o atual…": para a execução, guarda o projeto inteiro numa pasta ao lado (`<pasta> (antes de <data>)`), confere a cópia, esvazia e passa a usar o nativo (ou a cópia do exemplo). Ficam o nome e a sessão; vindo do mesmo nativo, também as opções e a memória (se o nativo ainda não tiver uma) |
| `natives/unlink` | — | `ProjectInfo` (volta a vazio) |
| `natives/fork` | — | `{project: ProjectInfo, nativeDirectory, copied:[rel], skipped:[rel], stateCopied}` — para a execução do projeto (F5 e agente) antes de copiar |
| `project/options` | — | `{source:"native"\|"project"\|"none", nativeId, nativeTitle, options:[{key, label, type, default, choices:[{value, label}], help, min, max}], values:{chave: valor}, running}` — `type`: `string`\|`int`\|`double`\|`bool`\|`choice`\|`ai-model`\|`ai-voice` |
| `project/saveOptions` | `{values:{chave: valor\|null}}` | o mesmo de `project/options`, atualizado; inválido = erro com o motivo (nada gravado) |

`ProjectInfo` ganha `native` (`{id, title, description, version, requiresAi, directory, error}` ou `null`),
`nativeOrigin` (`{id, version}` ou `null`), `optionCount` e `isEmpty`; `files[]` ganha `native` (arquivo do nativo, só
leitura; `relativePath` relativo à pasta do nativo).

Testes: `host/tests/ModBridge.IntegrationTests/NativeProjectsTests.cs` (catálogo, vínculo, opções e "tornar seu" em pastas
temporárias com um nativo de teste; projeto vinculado rodando no `ProjectHost` contra o mock — padrões, recarga pelas
opções, estado na pasta de dados, MB0020 — e o mesmo projeto depois de tornado seu); `AiModelOptionTests.cs` (opção
`ai-model`: declaração, padrão `""`, validação, gravação, e a troca de um `choice` antigo de modelo para `ai-model`);
`host/tests/ModBridge.Studio.Tests/StudioAiDefaultModelTests.cs` (o `aiDefaultModel` do `studio.json` até o perfil
resolvido de um projeto).

## 10. Aprendizado (reflexos) — painel "Aprendizado"

Desenho e contrato: [propostas/APRENDIZADO-3-NIVEIS.md](propostas/APRENDIZADO-3-NIVEIS.md) (a §9 manda). Guia:
[IA.md §8.1](IA.md#81-três-níveis-reflexo-escolher-e-deliberação).

- **Runtime** (`ModBridge.Scripting`, pasta `Learning/`): `[Reflex]` + `ReflexBrain<TSense>` em `Reflexos/` (kind de
  componente `reflex`, `ProjectComponentKinds.Reflex`); um runner por reflexo ligado à versão (tique próprio); o
  aprendizado fica no host (`LearningMemory`) e sobrevive ao hot reload; `ctx.Reflexes` (`IReflexes`); o nível 2 vem
  de `ReflexChoosers` (o ambiente de IA do projeto) ou de `ProjectHostOptions.ReflexChooser`.
- **Gravação**: `<estado>/aprendizado/<nome>/` — JSON (`modelo.json`, `estatisticas.json`, `definicao.json`,
  `historico.jsonl`, `pontos/<id>.json` + `.motor`) ou SQLite (`aprendizado.db`: `documents`, `history`,
  `snapshots`), conforme `memory.storage`; com a gravação automática da memória, na recarga e ao parar.
- **Ajustes** (impactos, bom senso, travas, modo treino): seção `"learning"` do manifesto do projeto —
  `{ "<reflexo>": { "impacts": { "<id>": { "value", "windowS", "halfLifeS", "enabled" } }, "priors":
  { "caracteristica=valor|acao": peso }, "locks": { "caracteristica=valor|acao": peso | "-inf" }, "training": bool } }`.
  Gravar relê o arquivo e troca só essa seção (as outras chaves ficam); o `ScriptProject.SaveManifest` também a
  preserva. Com o projeto rodando, valem na hora.
- **API para o Studio**: `ProjectHost.Learning` (ao vivo) e `LearningCenter.OpenOffline(pasta)` (o que está gravado),
  com a mesma interface; os retornos são registros públicos (`LearningReflexSummary`, `LearningNowInfo`,
  `LearningDecisionInfo`, `LearningWeightsInfo`, `LearningImpactInfo`, `LearningPriorsInfo`, `LearningCurvePoint`,
  `LearningSnapshotInfo`, `LearningOk`, `LearningReprocessResult`).

### 10.1 RPCs `learning/*` (`Services/LearningStudioService.cs`)

Pelo mesmo caminho da aba Memória: projeto aberto rodando no Studio (F5 ou segundo plano) → ao vivo; parado → do disco
(`learning/now` = `decidedBy: "nenhum"`); sem projeto → `learning/list` vazio. Todos com `{ name }` salvo
`learning/list`. Tempos em ms Unix; `exploration*`, `prob`, `probLlm` de 0 a 1; `onTimePct` de 0 a 100.

| Método | Parâmetros extras | Retorno |
| --- | --- | --- |
| `learning/list` | — | `[{ name, task, running, enabled, training, decisions, avgRewardRecent, explorationRecent, level2 }]` — `level2` nulo quando o reflexo não usa o motor; senão `{ available, model, calls (último minuto), latencyMsAvg, onTimePct, lastError }` |
| `learning/now` | — | `{ at, decidedBy: "reflexo"\|"motor"\|"emergencia"\|"nenhum", currentAction, tacticUntil, critical, key, features: [{ name, label, value }], scores: [{ action, score, allowed, blockedBy, prob, probLlm }] }` |
| `learning/decisions` | `limit` (100), `beforeId` | as mais recentes primeiro: `[{ id, at, level: 0 (emergência)\|1 (reflexo)\|2 (motor), action, explored, key, features, alternatives: [{ action, score, prob, probLlm }], rewards: [{ impact, value, detail, at }], total, closed, executed, why: [{ feature, weight }] }]` |
| `learning/weights` | — | `{ actions, bias: [{ action, weight }], rows: [{ feature, value, label, count, cells: [{ action, weight, count, locked, lockValue, forbidden }] }] }` — "proibido" (−∞) volta como `−1e9` |
| `learning/weights/set` | `feature`, `value`, `action`, `weight?`, `lock?`, `unlock?` | `{ ok }` — `{ weight, lock: true }` trava no valor (≤ −1e6 = proibido); `{ unlock: true }` destrava; só `weight` muda o peso aprendido |
| `learning/impacts` | — | `[{ id, label, kind: "evento"\|"continuo"\|"manual", description, value, perAmount (bool), windowS, halfLifeS, causal, enabled, defaultValue, overridden }]` |
| `learning/impacts/set` | `id`, `value?`, `windowS?`, `halfLifeS?`, `enabled?`, `reset?` | `{ ok }` |
| `learning/priors` | — | `{ priors: [{ feature, value, action, weight, defaultWeight, overridden }], rules: [{ kind: "proibir"\|"emergencia", action, description }] }` |
| `learning/priors/set` | `feature`, `value`, `action`, `weight?`, `reset?` | `{ ok }` |
| `learning/curve` | `minutes` (60) | `[{ at, avgReward, decisions, exploration }]` (um ponto por minuto) |
| `learning/training/set` | `on` | `{ ok }` |
| `learning/snapshots` | — | `[{ id, label, at, decisions, includesMotor }]` |
| `learning/snapshots/create` \| `/restore` \| `/delete` | `label` \| `id` \| `id` | `{ ok, id? }` |
| `learning/export` \| `learning/import` | `path` | `{ ok }` — arquivo `.aprendizado` (exportar sem extensão ganha `.aprendizado`) |
| `learning/reprocess` | — | `{ decisions, motorSent }` |
| `learning/reset` | `includeMotor` | `{ ok }` |
| `learning/suggestions` | — | sugestões de peso pendentes do nível 4 (NIVEL-4-E-PLANOS §9.3), mais novas primeiro: `[{ id, at, kind: "impacto"\|"bom_senso", target, current, suggested, reason }]` — `target` = o id do impacto ou `caracteristica=valor\|acao` (a chave do manifesto); `current` = o valor de agora (nulo = bom senso ainda não declarado) |
| `learning/suggestions/accept` | `id` | `{ ok, id }` — aplica pelo mesmo caminho de `learning/impacts/set` (`value` = `suggested`) ou `learning/priors/set` (`weight` = `suggested`) e tira da lista |
| `learning/suggestions/reject` | `id` | `{ ok, id }` — tira da lista sem aplicar |

Erros (reflexo desconhecido, parâmetro inválido, disco) voltam como o erro de RPC de sempre; sugestão que não existe (já
aceita ou recusada) também.

**Sugestões** (nível 4, [IA.md §8.4](IA.md#84-sugestões-de-pesos-depois-de-cada-luta)): depois de cada luta, a IA
revisa as decisões dos reflexos e gera no máximo 3; **nada é aplicado sozinho**. Ficam em
`<estado>/aprendizado/<reflexo>/sugestoes.json` (lista JSON, até 30 por reflexo; a mesma mudança de novo troca a
anterior; arquivo estragado = lista vazia). API: `LearningCenter.Suggestions(nome)`, `AcceptSuggestionAsync(nome, id)`,
`RejectSuggestion(nome, id)` (ao vivo e parado, como o resto do painel); retorno `LearningSuggestionInfo`.

### 10.2 Diálogos de arquivo

| Método | Parâmetros | Retorno |
| --- | --- | --- |
| `dialog/pickFile` | `{ title, filters: [{ name, extensions: ["aprendizado"] }] }` | `{ path }` (nulo = cancelado) |
| `dialog/saveFile` | `{ title, defaultName, filters }` | `{ path }` (nulo = cancelado; pergunta antes de sobrescrever; extensão do 1º filtro) |

## 11. Planos — aba "Planos"

Desenho e contrato: [propostas/NIVEL-4-E-PLANOS.md](propostas/NIVEL-4-E-PLANOS.md) (§9.1 e §9.4). Guia:
[SCRIPTS.md §6.9](SCRIPTS.md#69-planos); o nível 4: [IA.md §8.3](IA.md#83-nível-4-refletir).

- **Runtime** (`ModBridge.Scripting`, pasta `Plans/`): `ctx.Plans` (`IPlans`) — um `PlanController` por versão do
  projeto (a recarga cancela os planos em andamento); habilidades, condições e receitas em código registradas pelos
  componentes; receitas JSON em `Planos/` (do projeto ou, vinculado, do nativo — só leitura), relidas quando mudam;
  um plano ativo por agente (`PlanRun`). O nível 4 entra por `PlanController.Reflector` (`IPlanReflector`, interno).
- **Gravação**: `<estado>/planos/historico.jsonl` (as últimas 50 execuções terminadas, uma por linha, no formato de
  `plans/active`) e `<estado>/planos/reflexoes.jsonl` (gravado pelo nível 4).
- **API para o Studio**: `ProjectHost.Plans` (ao vivo) e `PlanCenter.OpenOffline(projeto)` (o que está gravado), com a
  mesma interface (`Active`, `History`, `Reflections`, `Recipes`, `Cancel`); retornos `PlanRunInfo`, `RecipeInfo`.

### 11.1 RPCs `plans/*` (`Rpc/StudioRpc.Plans.cs`)

Pelo mesmo caminho do Aprendizado e da Memória: projeto aberto rodando no Studio (F5 ou segundo plano) → ao vivo;
parado → do disco (`plans/active` vazio); sem projeto → listas vazias. camelCase; tempos em ms Unix; enums como texto.

| Método | Parâmetros | Retorno |
| --- | --- | --- |
| `plans/active` | — | `[{ agent, runId, plan, currentIndex, status, order, orderFrom, said, history, revisions, startedAt, endedAt, reason, question, reflect }]` (ver abaixo) |
| `plans/history` | `{ limit }` (50) | as execuções terminadas, mais novas primeiro, no mesmo formato |
| `plans/reflections` | `{ limit }` (100) | as linhas de `reflexoes.jsonl`, mais novas primeiro, como o nível 4 gravou (`ReflectionRecord`: `{ at, agent, runId, goal, trigger, verdict, reason, said, lesson, applied, valid, note, error, ms, tokens, ... }`); linhas inválidas são puladas |
| `plans/lessons` | — | `[{ character, id, at, text, importance, source }]` — episódios de tipo `licao` nas memórias **globais**, mais novos primeiro |
| `plans/recipes` | — | `[{ name, description, source: "codigo"\|"json", path, readOnly, error }]` — ao vivo: as JSON e as em código (`path` = o `.cs` que registrou; `readOnly`), inclusive a em código que uma JSON de mesmo nome substitui (por nome, a JSON vem antes; nos scripts vale a JSON); parado: só as JSON. `path` da JSON = o arquivo (abre no editor); `readOnly` = nativo vinculado; `error` = JSON inválido (não pode ser usada) |
| `plans/now` | — | `{ what, why, next, since, controls }` do `ctx.ShowNow`, ou `null` |
| `plans/control` | `{ action }` | `{ ok, message }` — só as ações que estão em `controls` |
| `plans/cancel` | `{ runId }` | `{ ok, message }` — `ok` falso = projeto parado ou o plano já terminou |

Formato de uma execução:

- `status` do plano: `"running"` \| `"succeeded"` \| `"failed"` \| `"cancelled"` \| `"waitingAnswer"`; `reason` = motivo do
  fim; `question` = a pergunta pendente (em `waitingAnswer`); `reflect` = o nível 4 pode mexer.
- `plan`: `{ id, goal, origin: "receita"|"ia"|"reflexao", recipe, steps: [{ id, skill, args, description, skipIf,
  doneWhen, timeoutS, alternatives }] }` — o plano atual (os passos feitos ficam; a revisão troca os que faltam).
- `history`: `[{ index, stepId, skill, description, status: "done"|"skipped"|"failed"|"running", startedAt, endedAt,
  durationMs, reason, alternative, detail, progress }]` — os passos feitos (interrompido/cancelado vira `failed` com o
  motivo); com o plano rodando, o último é o passo atual (`running`, `endedAt` nulo, `alternative` = a alternativa
  rodando, `detail`/`progress` = o andamento).
- `revisions`: `[{ at, verdict: "replanejar"|"ajustar"|"reforcar"|"desistir"|"perguntar"|"resposta", reason, said,
  stepId, args, plan }]` — `plan` = o plano depois de `replanejar` (ou o proposto em `perguntar`); `resposta` traz
  `reason` = `sim`/`não`.

## 12. Criação assistida — painéis "Criar mod", "Programar" e "Blender"

Lógica em `ModBridge.Authoring` (net10.0, sem WPF): `Coding/` (cerca, propostas, agente, criar mod), `Blender/` (localizar, conectar, agente),
`Avatars/` (avatares do usuário e envio). No Studio, `Services/CodingService.cs` e `Services/BlenderService.cs`. RPCs no README.

- **Cerca** (`ProjectSandbox`): todo caminho do modelo é conferido ao ler, ao propor, ao aplicar e ao desfazer. Um agente não tem
  outra porta para o disco.
- **Criar mod** (`ModCreationService`, RPCs `mod/*`): o modelo propõe, o host garante. Três perguntas e as capacidades do cartão são
  conferidas em `ModPlanner`; a sessão conectada vale mais que a tabela `GameAbilities` (num conector, `supports.abilities` do manifesto), que precisa acompanhar o que cada mod declara.
- **Nada roda sem clique**: a execução para antes de gravar uma correção (o `ProjectHost` recarregaria), e a IA não mexe no projeto
  ativo. "Aplicar" no Programar é recusado com o mod rodando.
- **Aviso antes de rodar** (`CodeSafety`): por sintaxe, em `mod/rehearse`, `mod/play` e `run/start` (`RunService.StartGuard`). O aceite
  é da assinatura do código, fica só na memória do Studio e nunca no projeto, que pode vir de outra pessoa.
- **Ensaio** (`ModRehearsal`, `MockGame` do Runtime, o mesmo do servidor MCP): bridge `--mock` próprio e estado temporário. O código
  roda de verdade no computador: o mock protege o save, não o PC.
- **Versões** (`ModVersions`): `.studio/versoes/<n>`, até 50, sem o manifesto e sem arquivos acima de 512 KB.
- **Aceite dos online** (`MotorConversation.OpenAsync`): conferido no motor antes de abrir a sessão; sem ele, erro com código
  `consent` e nenhum pedido enviado.
- **Protocolo do Blender** (`tools/mb-blender/mb_blender/server.py`): JSON por linha em 127.0.0.1, porta livre, chave de 32 bytes por
  sessão entregue por um convite de uso único, um cliente por vez. O add-on roda as operações na thread principal, em etapas.
- **Corpo sempre vestido, sempre adulto**: garantido no add-on (`character.py`), não no prompt. A malha neutra entra antes do
  primeiro redesenho, os moldes do MPFB não são desenhados, e `ensure_dressed` confere antes de captura, `.blend` e exportação. A
  idade tem piso de 0,5 (25 anos na escala do MakeHuman), aplicado também ao estado lido do `.blend`.
- **Python livre**: a ferramenta só existe com a opção ligada; o add-on recusa sem a permissão da sessão, e cada código passa por
  `blender/pythonAsk`.
- **Form ids**: os do pacote (0x800–0x82E e 0x830) não mudam; os do usuário vão de 0x840 a 0xFFF, 3 por avatar e 1 por objeto, e nunca são
  reaproveitados. Avatar feminino leva `male_model` e `female_model`; masculino, só `male_model`.
- **Instalação** (`SkyrimInstaller.InstallAvatarsAsync`): seção `avatars` do manifesto, separada da do mod; recusa com o jogo aberto;
  mantém `<nome>.physics.json`. Reinstalar o mod chama `RuntimeService.ReapplySkyrimAvatars`.
- **Objetos** (`blender/sendItem`, `blender/removeItem`): `exportar_objeto` no add-on → `mb_avatar objeto` → `AvatarStore.SaveItem` →
  registro `MISC` com o modelo em `modbridge\objeto\<nome>\`. O plugin acha o objeto por essa pasta, não pelo título.
- **`blender/edit {name, item}`**: abre a cena guardada por `guardar` na exportação (`AvatarStore.BlendFile`) ou monta a receita do pacote.
- **`skyrim/drop {name}` e `skyrim/appearance {name}`** (`SkyrimLiveService`): agem na sessão escolhida, só se ela for do Skyrim. A
  aparência também é gravada na memória global "Parceiro" (fato `aparencia`); `default` = a do jogo.
- **Malha de fora**: `importar_malha {caminho, osso, altura_m, autor, licenca, redistribuir}`; os créditos seguem até o avatar.
- **Geração 3D** (`MeshGenerator`, RPCs `blender/mesh*`): as portas ficam no .NET, não na tela. Gerador por API exige o aceite da versão
  atual do texto (`GetOnlineStatusAsync`; o motor devolve o aceite de uma versão antiga como não aceito), `PaidConfirmed` e um custo
  atual que não passe de `ShownCost`. Sem isso nenhum `Gerar3d` é enviado. Descrição de pessoa é recusada (`CheckObject`, por palavras).
- **Tarefa 3D**: o fluxo de `Gerar3d` não é fechado ao cancelar, porque a tarefa seguiria sendo paga. Cancelar manda `Cancelar3d`, espera
  até 20 s e repassa o que o motor disse da cobrança. Os arquivos ficam em `<dados>\blender\gerados`; o motor também os guarda.
- **Aperfeiçoar** (`blender/meshRefine`, botão em "Gerados"): `Aperfeicoar3d` do motor, no TRELLIS.2 1024 deste computador. Só para peça
  com `canRefine`; a original fica e a nova não é importada sozinha. Num motor antigo, `canRefine` é sempre falso e o botão não aparece.
- **Otimizar para jogo** (`blender/meshOptimize`, botão em "Gerados"): `Otimizar3d` do motor, que faz a versão leve com a nota de semelhança.
  Só para peça com `canOptimize`; num motor antigo o botão não aparece. Os créditos continuam os da original (`GeneratedMesh.Origin`).
- **Objeto pesado para o Skyrim**: com mais de 10 mil triângulos, `exportar_objeto {inteiro}` grava também a malha sem redução, e o
  `AvatarSender` manda ela ao motor (uso "perto"). Sem o motor, ou com um modelo que ele não aceita, vai a redução simples até 30 mil, e a
  mensagem final diz isso. Material que precisa ser assado segue sempre a redução simples.
- **Importar a malha gerada**: `importar_malha` com `gerada: true` e `{nome, maior_lado_m, girar_z, max_triangulos, osso, personagem}`:
  junta tudo num objeto, reduz, escala pelo maior lado, põe a origem na base (ou o ponto do osso), pinta com a cor por vértice (assada em
  textura ao exportar). `transformar` aceita `girar`.
  `acessorio {tipo, onde, cor, cor_detalhe, escala, cravada, sangue}` monta uma peça pronta pelo tamanho do corpo; `criar_forma`
  aceita `ponto` e devolve o tamanho, a distância do corpo e um `aviso` quando a peça ficou solta (`mb_blender/acessorios.py`).
- **Animação de vídeo** (`MotionExtractor`, RPCs `blender/motion*`): exige `versao_protocolo` 9 em `Saude`; abaixo disso `motionStatus` volta
  com `supported: false` e o aviso, sem chamar os rpcs novos. O vídeo vai ao motor pelo caminho (`video_caminho`). Cancelar manda
  `CancelarMovimento` e espera até 20 s. Os `.glb` ficam em `<dados>\blender\movimentos`; o motor também os guarda.
- **Prévia do vídeo** (`VideoPreview`): `https://video.modbridge/<chave>` é respondido dentro do WebView2, só para o arquivo escolhido, em
  pedaços (`Range`); a chave muda a cada escolha e deixa de valer ao fechar o diálogo.
- **`aplicar_movimento`** `{caminho, armadura, nome, no_lugar, escala_auto, mapa, inicio, fps}` no add-on: cria uma ação nova pela função
  `aplicar` de `mb_blender/movimento.py`, cópia idêntica de `motor-llm/recursos/blender/movimento.py` (mude lá e copie). `mapa` liga osso do
  personagem → osso do movimento (nulo = de fora). Devolve `{animacao, armadura, inicio, fim, quadros, ossos_ligados, sem_par, avisos}`. Sem
  `armadura`: a selecionada, a única da cena ou o último personagem.
  Junto: `listar_armaduras`, `listar_animacoes`, `tocar_animacao {animacao}`, `parar_animacao` e `apagar_animacao {animacao}`. A ação criada leva
  a propriedade `mb_movimento`; `tocar` e `apagar` recusam as outras. A prévia usa o intervalo de prévia do Blender e o devolve ao parar.
- **Movimento e a IA**: `aplicar_movimento` só existe se o motor tem movimentos prontos, e recebe o id de um deles; o caminho sai do Studio.
  Ela não tem `apagar_animacao`. `blender/operation` não aceita `aplicar_movimento`: pelo painel, é `blender/motionApply`.
- **Exportar com animação**: `exportar.py` tira a animação da cópia da cena antes de assar, e o `.glb` sai na pose de descanso.
- **`gerar_malha`** (ferramenta da IA): só existe se o motor tem um gerador pronto. Cada chamada abre `blender/meshAsk`; a resposta
  `blender/meshAnswer {id, order}` é do usuário, que escolhe o gerador. O modelo não informa gerador, custo nem confirmação. Nenhum gerador pago vem pré-escolhido na tela: o
  padrão do motor aparece marcado, e o pré-escolhido é ele se for local, senão o melhor modelo local instalado.
