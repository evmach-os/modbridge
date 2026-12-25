# ModBridge + IA local (motor-llm) — Contratos

Contrato entre as partes da integração do ModBridge com o **motor-llm** (app `EvMachMotorLLM.exe`, motor de LLM
local: <https://github.com/evmach-os/motor-llm>). Complementa o [CONTRACTS.md](CONTRACTS.md) e o
[STUDIO-CONTRACTS.md](STUDIO-CONTRACTS.md). Mudou algo aqui? Atualize todos os lados.

Decisões do usuário (2026-12-19):
- **só IAs locais** do motor-llm, em **perfis** com nome (nada sai da máquina); sem provedores de nuvem;
- a IA mora **só no host C#**; o bridge Rust não muda;
- o "cérebro" é um **tipo novo de componente**, na pasta **`Cerebros/`** (`[Brain]`);
- o cliente `ModBridge.Llm` é **copiado** do motor-llm para o modbridge e passa a ser mantido aqui.

Decisão do usuário (2026-12-21, v0.4): **por padrão** continua tudo local; modelos **online** (`provedor:modelo`, pelo
motor-llm v3) são opcionais e só depois do **aceite explícito** de que os dados saem do computador — aceito uma vez,
vale; um online pode virar o padrão; a fonte da verdade do aceite é o **motor** (§2.2).

Objetivo: o script só diz **o que** mandar (print, prompt, system, contexto) e recebe texto ou uma decisão tipada; a
conexão, a reserva entre modelos, o contexto do jogo e as ferramentas de jogo já vêm prontos.

Regras gerais (valem para todo o código novo):
- O motor é **opcional**. Sem ele, nada quebra: `IsAvailableAsync` → `false`, exceções com frase clara em pt-BR,
  variantes `...OrDefault...` que nunca lançam (exceto `OperationCanceledException`), cérebros usam `Fallback`.
- **Hot reload**: código no contexto padrão (`ModBridge.Llm`, `ModBridge.Ai`, `ModBridge.Scripting`) **não guarda**
  objeto, tipo ou delegate de script depois que a chamada termina. Sessões do motor são identificadas por **nome**.
- Identificadores em inglês; mensagens, logs e documentação XML em português (pt-BR). `<summary>` em todo membro público.
- Marcadores de pendência só no formato aceito pelo lint do CI (`TODO(fase-N, jogo):`); pendência do motor vira comentário `Nota:`.
- Sem pacote NuGet novo nos projetos de produção. Nos testes, só `Grpc.AspNetCore.Server` (§7).
- **Agentes não compilam nem testam** (regra do usuário: testes só depois de tudo implementado). Escreva com cuidado:
  confira assinaturas lendo o código existente.

## 1. Estrutura

```
proto/motorllm/v1/motorllm.proto            cópia do contrato do motor + a PROPOSTA do nível 2 (§2.1) (pacote motorllm.v1, C# MotorLlm.Protocolo.V1)
host/src/ModBridge.Llm/                     cliente do motor (net10.0) — Google.Protobuf, Grpc.Net.Client, Grpc.Tools
host/src/ModBridge.Ai/                      camada de IA para jogos (net10.0) — refs: ModBridge.Sdk, ModBridge.Llm, ModBridge.Memory
host/src/ModBridge.Scripting/               + refs ModBridge.Llm e ModBridge.Ai; ctx.Llm(), ctx.Ai(), [Brain], runner
host/src/ModBridge.Studio.Language/         + referências, grupo "brains", regras MB0007–MB0010
host/src/ModBridge.Runtime/                 + AiStatusMonitor
host/src/ModBridge.Studio/                  + painel IA, diálogo "IA e modelos", status, RPC ai/*
host/tests/ModBridge.Testing/               biblioteca de testes: FakeMotor (servidor gRPC do motorllm.v1 em named pipe)
host/tests/ModBridge.Ai.Tests/              xunit.v3 (MTP): Llm/, Ai/, RealMotor/
host/tests/ModBridge.IntegrationTests/Ai/   testes que precisam do bridge + mock (contexto, ferramentas, cérebros, exemplos)
host/examples/ia/                           5 exemplos (§9)
docs/IA.md                                  guia do usuário
```

Grafo: `ModBridge.Llm` ← `ModBridge.Ai` ← `ModBridge.Scripting` ← (Host, Studio.Language, Runtime, Studio);
`ModBridge.Memory` (memória persistente dos personagens) ← `ModBridge.Ai` e `ModBridge.Scripting`.
O `ModBridge.sln` é atualizado **na consolidação** (nenhum agente edita o `.sln`).

## 2. `ModBridge.Llm` — cliente do motor

Origem: `motor-llm/clientes/csharp/ModBridge.Llm/*.cs` (11 arquivos) e
`motor-llm/clientes/csharp/integracao-modbridge/ModBridge.Llm.csproj`. Copiar e **estender sem quebrar** a API do guia
`motor-llm/docs/INTEGRACAO_MODBRIDGE.md`. No csproj, `GrpcServices="Both"` (a base do servidor gerada só usa
`Grpc.Core.Api`, que já vem com o `Grpc.Net.Client`; o FakeMotor dos testes herda dela).

Acréscimos (namespace `ModBridge.Llm`):

```csharp
// Modelo por sessão e por pedido (o contrato já aceita: AbrirSessao.modelo, Gerar.modelo, PedidoGerar.modelo).
// null/"" = LlmOptions.Model; vazio também = o modelo padrão do motor.
public LlmSession Session(string name, string system = "", LlmParams? defaults = null, string? model = null);
public LlmLiveSession Live(string name, LlmLiveOptions options, string system = "", LlmParams? defaults = null, string? model = null);
public IAsyncEnumerable<LlmDelta> StreamAsync(string question, string system = "", LlmParams? parameters = null,
    IReadOnlyList<LlmImage>? images = null, string jsonSchema = "", string? model = null,
    IReadOnlyList<LlmAudio>? audio = null, CancellationToken ct = default);
public Task<LlmReply> SendAsync(string question, string system = "", LlmParams? parameters = null,
    IReadOnlyList<LlmImage>? images = null, string jsonSchema = "", string? model = null,
    IReadOnlyList<LlmAudio>? audio = null, CancellationToken ct = default);
public Task<string> AskAsync(string question, string system = "", LlmParams? parameters = null, string? model = null, CancellationToken ct = default);
public Task<T> AskJsonAsync<T>(string question, string system = "", LlmParams? parameters = null, string? model = null, CancellationToken ct = default);
public Task<string> DescribeImageAsync(LlmImage image, string question = "Descreva a imagem em uma frase.", string system = "",
    LlmParams? parameters = null, string? model = null, CancellationToken ct = default);
/// Ferramentas numa pergunta avulsa: usa uma sessão temporária (nome único), fechada no fim.
public Task<LlmReply> AskWithToolsAsync(string question, LlmToolbox tools, string system = "", LlmParams? parameters = null,
    IReadOnlyList<LlmImage>? images = null, string? model = null, CancellationToken ct = default);

// LlmSession: imagens/áudio também com ferramentas e no envio
public Task<LlmReply> AskWithToolsAsync(string text, LlmToolbox tools, LlmParams? parameters = null,
    IReadOnlyList<LlmImage>? images = null, CancellationToken ct = default);
public Task<LlmReply> SendAsync(string text, LlmParams? parameters = null, IReadOnlyList<LlmImage>? images = null,
    IReadOnlyList<LlmAudio>? audio = null, CancellationToken ct = default);   // e StreamAsync equivalente
public string Model { get; }   // o modelo da sessão ("" = padrão do motor)

// LlmParams (record): + 
public int? Priority { get; init; }     // Gerar.prioridade — maior sai antes
public bool? Replace { get; init; }     // Gerar.substituir — só em sessão: cancela a geração em curso/na fila dela

// Gestão de modelos e saúde
public Task<LlmModel> LoadModelAsync(string model, string? device = null, LlmResidency residency = LlmResidency.Default,
    IProgress<LlmLoadProgress>? progress = null, CancellationToken ct = default);     // rpc Carregar (até "pronto")
public Task UnloadModelAsync(string model, CancellationToken ct = default);           // rpc Descarregar
public Task<LlmHealth> GetHealthAsync(CancellationToken ct = default);                 // rpc Saude
/// Empurrado pelo motor no canal (EstadoModelo). Para o Studio/runtime — scripts NÃO assinam (hot reload).
public event EventHandler<LlmModel>? ModelChanged;

public enum LlmResidency { Default, Disk, Ram, Vram }
public sealed record LlmLoadProgress(string Stage, float Progress, LlmModel Model);
public sealed record LlmGpu(int Index, string Name, ulong VramTotal, ulong VramFree, string Architecture);
public sealed record LlmHealth(string MotorVersion, int ProtocolVersion, IReadOnlyList<LlmModel> Models, int Clients,
    int Sessions, int Queued, ulong RamTotal, ulong RamFree, IReadOnlyList<LlmGpu> Gpus);

// LlmModel: mantém o construtor posicional atual e ganha propriedades init:
//   Audio, Video (bool); Architecture, Repository, Precision, Error (string); ContextMax (int);
//   BytesRam, BytesVram, BytesDisk (ulong); Progress (float);
//   bool IsReady => State is "NaVram" or "NaRam";   bool IsLoading => State == "Carregando";
// State é o nome do enum Situacao do C# gerado: Desconhecida, Ausente, NoDisco, Carregando, NaRam, NaVram, Erro.

// Áudio — pronto na API; hoje o motor responde SEM_SUPORTE_A_MIDIA (→ LlmMediaNotSupportedException).
public sealed class LlmAudio
{
    public static LlmAudio FromWav(byte[] wav);
    public static LlmAudio FromPcm(ReadOnlyMemory<byte> data, int sampleRate, int channels, LlmSampleFormat format);
}
public enum LlmSampleFormat { F32Le, S16Le }

// LlmToolbox: ferramenta sem tipo (o esquema vem pronto) e nomes
public LlmToolbox Add(string name, string description, string parametersJsonSchema, Func<string, CancellationToken, Task<string>> run);
public IReadOnlyList<string> Names { get; }
```

Comportamento que não muda: `MotorLlmClient.Shared`, resolução de endereço (explícito → `MOTORLLM_ENDERECO` → pipe
`motor-llm` → TCP 47950), cache de disponibilidade de 3 s, reconexão e reabertura de sessão pelo nome, exceções
(`LlmException`, `LlmUnavailableException`, `LlmMediaNotSupportedException`, `LlmOnlineConsentRequiredException`).

### 2.2 Modelos online — contrato (versão 3 do motor-llm)

Desenho: `motor-llm/docs/ONLINE.md` e `motor-llm/docs/INTEGRACAO_MODBRIDGE.md` (§ Modelos online). **Estado
(2026-12-21):** a cópia `proto/motorllm/v1/motorllm.proto` é **idêntica** à do motor (commit `b0d302c`, versão 3: só
acréscimos). `LlmOnline.cs` copiado **igual**; em `Exceptions.cs`, `Models.cs` e `MotorLlmClient.cs` entrou só o diff do
motor, sobre as adaptações daqui (o cliente do modbridge já era maior: áudio, gestão de modelos, aprendizado).

```csharp
// Nome de um modelo online: "provedor:modelo" (anthropic, openai, xai, nvidia, google, deepseek, minimax, zai, openrouter)
public Task<LlmOnlineStatus> GetOnlineStatusAsync(CancellationToken ct = default);   // rpc Online; motor v2 → Supported = false
public Task<LlmOnlineStatus> AcceptOnlineConsentAsync(uint textVersion, string origin = "", CancellationToken ct = default);
public Task<LlmOnlineStatus> RevokeOnlineConsentAsync(string origin = "", CancellationToken ct = default);   // rpc DecidirConsentimento
public sealed record LlmOnlineStatus(bool Supported, LlmOnlineConsent Consent, IReadOnlyList<LlmOnlineProvider> Providers);
public sealed record LlmOnlineConsent(bool Accepted, DateTimeOffset? AcceptedAt, string AcceptedBy, DateTimeOffset? RevokedAt,
    uint TextVersion, string Title, string Text);
public sealed record LlmOnlineProvider(string Id, string Name, bool HasKey, IReadOnlyList<string> Recommended);  // a chave nunca sai do motor

// LlmModel: + bool IsOnline, string Provider (init); State "Online" (Situacao.Online) conta em IsReady
// LlmMetrics: + string Provider, double CostUsd (init; 0 = local ou desconhecido)
// LlmException: + string Reason (Erro.motivo / trailer gRPC "motivo"): consentimento_online | sem_chave | chave_invalida |
//   cota | limite_taxa | modelo_inexistente | tempo_esgotado | provedor_fora | recusado | pedido_recusado | rede | provedor
public sealed class LlmOnlineConsentRequiredException : LlmException;   // Code = ConsentimentoOnline, Reason = consentimento_online
```

**Adaptação do modbridge** (no `Traduzir`, marcada no código): o `Traduzir` daqui lê `Aborted`/`Unknown` como "a conexão
caiu". Com o trailer `motivo`, o erro é do pedido/provedor: `consentimento_online` → `LlmOnlineConsentRequiredException`;
outro motivo → `LlmException` com `Reason` e o código pelo status (`NotFound` → `ModeloInexistente`, `OutOfRange` →
`ContextoExcedido`, `InvalidArgument` → `PedidoInvalido`, o resto → `ProvedorOnline`) — nunca `LlmUnavailableException`.

O aceite é **global e mora no motor** (fonte única): sem ele, os online não aparecem em `ListModelsAsync`, não viram
padrão e todo pedido a um deles falha. A camada `ModBridge.Ai` e o Studio seguem §3.1, §3.6 e §6.

### 2.1 Nível 2 "Escolher" — contrato (versão 2 do motor-llm)

Desenho: [propostas/APRENDIZADO-3-NIVEIS.md](propostas/APRENDIZADO-3-NIVEIS.md) (§4.7, §9.2, §6); o pedido ao motor e a
resposta dele: [propostas/MOTOR-LLM-ESCOLHER.md](propostas/MOTOR-LLM-ESCOLHER.md) (§0 manda sobre o resto, §4, §5).

**Estado (2026-12-20): motor pronto.** A cópia `proto/motorllm/v1/motorllm.proto` é **idêntica** à do motor
(`prototipos/motor-llm/protocolo/proto/motorllm.proto`, versão 2). O que o cliente segue da §0 do motor:
- o Escolher lê numa sessão derivada: da sessão do cérebro usa só o system (a ficha) + o `papel`, sem o histórico;
- parciais seriam só prévia: o modbridge manda **um** `Resultado` por decisão, o final, com o **total** e **todas** as partes;
- `TREINO` explora entre todas as opções recebidas (o modbridge só manda as válidas e só pede treino fora de perigo);
- a **frase canônica** e o `papel` precisam ficar **estáveis** (mudar o formato faz as experiências antigas parecerem
  menos parecidas) e as **ações vão sempre na mesma ordem** (a ordem declarada; a máscara só tira as inválidas).

**Proto** (`proto/motorllm/v1/motorllm.proto`) — os números do nível 2:

| Onde | Campo | Nº |
| --- | --- | --- |
| `DoCliente.conteudo` | `Escolher escolher` / `Resultado resultado` | 8 / 9 |
| `DoMotor.conteudo` | `Escolha escolha` | **12** (a §4 sugeria 11, que no motor é `uso_ferramenta`) |
| `Capacidades` | `bool escolher` / `bool aprendizado` | 8 / 9 |
| `service Motor` | `Tarefas`, `Tarefa`, `ZerarTarefa`, `ExportarTarefa`, `ImportarTarefa`, `Reprocessar` | — |
| mensagens | `Exploracao`, `OpcaoEscolha`, `Escolher`, `ProbOpcao`, `Escolha`, `ParteRecompensa`, `Resultado`, `PedidoTarefa`, `ResumoTarefa`, `ListaTarefas`, `PontoCurva`, `DecisaoRegistrada`, `DetalheTarefa`, `ArquivoTarefa`, `NovaRecompensa`, `PedidoReprocessar` | os da §4 |
| além da §4 (já no proto do motor) | `Escolha.modelo`; `ResumoTarefa.decisoes`, `abertas`; `DecisaoRegistrada.estado`, `experiencias`, `ms_calculo` | 11; 7, 8; 12, 13, 14 |

O `Ola` do cliente passa a mandar `versao_protocolo = 2`.

**Cliente** (`ModBridge.Llm`: `MotorLlmClient.Learning.cs`, `LlmLearning.cs`):

```csharp
// LlmModel: + bool Choose { get; init; } (capacidade escolher)  + bool Learning { get; init; } (aprendizado)
public Task<LlmChoice> ChooseAsync(string task, string situation, IReadOnlyList<LlmChoiceOption> options,
    LlmExploration exploration, TimeSpan deadline, string? model = null, string? sessionId = null, string? role = null,
    CancellationToken ct = default);
public bool ReportOutcome(string decisionId, double reward, bool final, bool executed,
    IReadOnlyList<LlmRewardPart>? parts = null, string? note = null, Action<string>? log = null);   // nunca lança
public Task<IReadOnlyList<LlmLearningTask>> ListLearningTasksAsync(CancellationToken ct = default);
public Task<LlmLearningTaskDetail> GetLearningTaskAsync(string task, string? model = null, CancellationToken ct = default);
public Task ResetLearningTaskAsync(string task, string? model = null, CancellationToken ct = default);
public Task<LlmLearningTaskFile> ExportLearningTaskAsync(string task, string? model = null, CancellationToken ct = default);
public Task ImportLearningTaskAsync(string task, byte[] content, string? model = null, CancellationToken ct = default);
public Task ReprocessAsync(string task, IReadOnlyList<LlmReprocessItem> rewards, string? model = null, CancellationToken ct = default);

public enum LlmExploration { Auto, Off, Training }
public sealed record LlmChoiceOption(string Name, string Description = "");
public sealed record LlmChoice(string RequestId, string DecisionId, string Chosen, bool Explored,
    IReadOnlyDictionary<string, double> Probabilities, IReadOnlyDictionary<string, double> LlmProbabilities,
    int Experiences, int QueueMs, int ComputeMs, bool Late);          // + init: Model, LateOnClient
public sealed record LlmRewardPart(string Impact, double Value, string Detail = "");
public sealed record LlmReprocessItem(string DecisionId, double Reward, IReadOnlyList<LlmRewardPart> Parts);
public sealed record LlmLearningTask(string Model, string Task, long Experiences, double RecentAverageReward,
    double RecentExploration, DateTimeOffset? LastActivity);           // + init: Decisions, Open
public sealed record LlmLearningPoint(DateTimeOffset At, double AverageReward, int Decisions);
public sealed record LlmLearningDecision(string DecisionId, DateTimeOffset? At, string Situation,
    IReadOnlyDictionary<string, double> Probabilities, IReadOnlyDictionary<string, double> LlmProbabilities, string Chosen,
    bool Explored, bool Executed, double Reward, IReadOnlyList<LlmRewardPart> Parts, string Note);   // + init: State, Experiences, ComputeMs
public sealed record LlmLearningTaskDetail(LlmLearningTask Summary, IReadOnlyList<LlmLearningPoint> Curve, IReadOnlyList<LlmLearningDecision> Recent);
public sealed record LlmLearningTaskFile(string Model, string Task, byte[] Content);
```

- `ChooseAsync`: pelo canal, com `pedido_id` (registra antes de enviar, como os outros pedidos). O prazo vale dos dois
  lados: `prazo_ms` = o que sobrou depois de abrir o canal; venceu aqui → `Cancelar` + `LlmChoice(Late, LateOnClient)`,
  e se a `Escolha` chegar depois (até 15 s) o cliente manda sozinho `Resultado(final, executada = false)`. Atrasada
  não tem `DecisionId`. 2+ opções com nomes distintos (senão `ArgumentException`); `Erro` do motor → `LlmException`
  com o código; canal fora → `LlmUnavailableException`.
- `ReportOutcome`: dispara e esquece, não reconecta; canal fora → `false` e o motivo em `log`; os envios saem na ordem
  (parcial antes do final).
- Gestão: rpcs unárias. `Unimplemented` (motor da versão 1) → `LlmException(PedidoInvalido)` "atualize o motor";
  `NotFound` (tarefa) → `LlmException(ModeloInexistente)`. `model` nulo = `LlmOptions.Model` (vazio = padrão do motor).

**Ponte com os reflexos** (`ModBridge.Scripting`, `host/src/ModBridge.Scripting/Ai/MotorReflexChooser.cs`):
`MotorReflexChooser : IReflexChooser` (interface da §9.2, em `Learning/IReflexChooser.cs`). Fica no assembly do
Scripting, ao lado do `ScriptAi`: a interface é de lá e o Scripting já referencia o Ai (o contrário seria ciclo).
- **Como chega ao runner:** um `[ModuleInitializer]` chama `ReflexChoosers.Register(MotorReflexChooser.Create)` ao
  carregar o assembly; o runner pega `ReflexChoosers.For(ctx.AiEnvironment)` — o mesmo `AiEnvironment` por onde os
  cérebros LLM recebem a IA —, um chooser por ambiente. Um `Register` posterior (teste com chooser falso, `null`) troca.
- `IsAvailable(model)`: modelo = o informado → o do perfil padrão (`ai.profiles`) → o padrão do motor; precisa de
  `Choose && Learning` e não estar em `Erro`/`Ausente`. Responde pela última lista de modelos (consulta em segundo plano
  a cada 5 s; nunca bloqueia; a 1ª chamada dá falso). `IsAvailableAsync(model, ct)` consulta na hora. O motor caiu num
  `ChooseAsync` → falso até a próxima consulta; erro do motor → pausa de 10 s.
- `ChooseAsync`: nulo (só nível 1) com motor fechado, erro do motor, menos de 2 opções ou escolha fora da lista (que é
  fechada no motor com `executada = false`). Avisos com freio (1/min por assunto) no log da IA.
- `SessionId` do pedido = o nome do cérebro (`sessionOfBrain`): vira `mb:<sessão>:<cérebro>` pelo
  `AiEnvironment.FindConversationSession` (público, novo) se a conversa do cérebro já falou com o motor; senão vazio.
  `mb:…` passa como está. `SESSAO_INEXISTENTE` → refaz sem a sessão, no prazo que sobrou, e a deixa de fora por 30 s.
  `SessionOfBrain(nome)` expõe a mesma resolução.
- `Report` → `ReportOutcome` (nunca lança). `ExportAsync` → nulo sem motor, sem aprendizado ou com a tarefa
  desconhecida; `ImportAsync`, `ResetAsync` e `ReprocessAsync` lançam `LlmUnavailableException`/`LlmException`.

**Testes:** `FakeMotor` (parcial `FakeMotor.Learning.cs`) — `FakeModel { Choose, Learning }` (padrão falso), `Chooser`,
`ChooseDelay`, `IgnoreChooseDeadline`, `ChooseRequests`, `Outcomes`, `Reprocessed`, `LearningTasks` e os seis rpcs;
`ModBridge.Ai.Tests/Llm/LlmChooseTests.cs` (cliente) e `Ai/MotorReflexChooserTests.cs` (ponte).

## 3. `ModBridge.Ai` — camada de IA para jogos (namespace `ModBridge.Ai`)

### 3.1 Perfis (`ai` no `modbridge.project.json`)

```json
"ai": {
  "defaultProfile": "visao",
  "address": null,
  "trace": true,
  "profiles": {
    "visao":  { "model": "gemma-4-E2B-it", "device": "gpu:0", "preload": true, "maxTokens": 120, "imageTokens": 140 },
    "rapido": { "model": "Qwen3.5-0.8B", "device": "gpu:1", "maxTokens": 40, "temperature": 0, "fallback": ["visao"] }
  }
}
```

```csharp
public sealed record AiProfile
{
    public string Name { get; init; } = "padrao";
    public string Model { get; init; } = "";              // "" = modelo padrão do ModBridge (AiMotors.DefaultModel), senão o do motor;
                                                           // "provedor:modelo" = online (só com o aceite no motor; §2.2)
    public string? Device { get; init; }                   // placa esperada; o motor gera na placa configurada NELE (só aviso se divergir)
    public bool Preload { get; init; }                     // carregar ao iniciar o projeto (sem bloquear)
    public string SystemPrompt { get; init; } = "";        // system do perfil (JSON: "system"). Nome evita conflito com o namespace System
    public int? MaxTokens { get; init; }
    public float? Temperature { get; init; }
    public bool? Think { get; init; }
    public int Priority { get; init; }
    public int ImageTokens { get; init; } = 140;           // orçamento padrão de WithScreen/WithImage (70|140|280|560|1120)
    public int ContextTokens { get; init; } = 600;         // teto aproximado do contexto do jogo (≈ 4 caracteres/token)
    public int ConversationTokens { get; init; } = 8192;   // teto de uma conversa: passou, recomeça do system (0 = sem teto)
    public IReadOnlyList<string> Fallback { get; init; } = [];   // perfis tentados em ordem quando este não serve/falha (local ↔ online)
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);   // JSON: "timeoutMs"
    public int MaxCallsPerMinute { get; init; }            // 0 = sem limite
}

public sealed record AiSettings
{
    public const string DefaultProfileName = "padrao";
    public const string ModelProfilePrefix = "modelo:";                     // perfis por modelo, criados na hora por Resolve
    public const string DefaultModelProfileName = "modelo:padrao";          // limites do perfil padrão + o modelo padrão do ModBridge
    public string DefaultProfile { get; init; } = DefaultProfileName;
    public IReadOnlyDictionary<string, AiProfile> Profiles { get; init; }   // sempre contém "padrao" (modelo padrão)
    public string? Address { get; init; }                  // "pipe://nome" | "tcp://host:porta" | null = resolução padrão
    public bool Trace { get; init; } = true;
    public static AiSettings Default { get; }
    public static AiSettings Parse(System.Text.Json.JsonElement aiSection);  // tolerante a campos ausentes; erro → AiException (pt-BR)
    public void WriteTo(System.Text.Json.Utf8JsonWriter writer);            // escreve o objeto "ai" (para salvar o manifesto)
    public AiProfile Resolve(string? name);                // null/"" = DefaultProfile; desconhecido → AiException com a lista de perfis.
                                                           // "modelo:<nome>" fora do manifesto = perfil por modelo (limites do perfil
                                                           // padrão, esse modelo, Device nulo, sem Preload). Perfil sem Model sai com
                                                           // AiMotors.DefaultModel, se definido (lido a cada chamada)
    public string ProfileForModel(string? model);          // valor de uma opção "ai-model" → nome de perfil (IA.md §4.1); nunca lança
    public static bool IsModelProfileName(string? name);   // "modelo:<nome>" com nome
}

public static class AiMotors   // (acréscimos v3)
{
    public static bool IsOnlineModel(string? model);       // "provedor:modelo" (nome local = pasta, nunca tem ':')
    public static string? OnlineProviderOf(string? model); // "anthropic"…, minúsculo; nulo = local/vazio
}
```

**Modelos online no pedido** (`AiRequest`): a reserva passa adiante também com `ConsentimentoOnline` (sem o aceite) e
`ProvedorOnline` (sem chave, chave inválida, cota, limite, fora do ar), além dos códigos de antes. Um perfil online
**fora da lista** do motor não é pulado na checagem (o motor só lista os online com o aceite e os adicionados nele): o
pedido vai e o motor decide. Sem reserva que sirva e com a recusa por falta do aceite →
`AiOnlineConsentRequiredException : AiException` (`Outcome = "error"`; a frase diz onde aceitar ou que ponha um perfil
local na reserva; `InnerException` = `LlmOnlineConsentRequiredException`). A pré-carga não avisa de placa num online e
avisa, num online fora da lista, que falta o aceite (ou o modelo no motor).

### 3.2 Ambiente, cliente e pedido

```csharp
public interface IAiLog { void Debug(string m); void Info(string m); void Warning(string m); void Error(string m, Exception? ex = null); }

/// Um por host de scripts (por sessão de jogo). Criado pelo ModBridge.Scripting.
public sealed class AiEnvironment
{
    public AiEnvironment(ModBridgeClient client, GameSession session, AiSettings? settings = null, IAiLog? log = null, EventMemory? memory = null);
    public ModBridgeClient Client { get; }
    public GameSession Session { get; }
    public AiSettings Settings { get; set; }                // trocado quando o manifesto muda (hot reload)
    public EventMemory Memory { get; }
    public IAiLog Log { get; }
    public MotorLlmClient Motor { get; }                    // AiMotors.Get(Settings.Address)
    public AiClient For(string? profile = null, string? source = null);   // source = nome do script/cérebro (rastro)
    public Task<IReadOnlyList<LlmModel>> GetModelsAsync(bool refresh = false, CancellationToken ct = default); // cache 10 s
    public Task PreloadAsync(CancellationToken ct = default);   // perfis com Preload; nunca lança; loga
}

/// Clientes do motor por endereço (um por processo). Get(null) = DefaultAddress se definido, senão MotorLlmClient.Shared.
public static class AiMotors
{
    public const int MaxModelNameLength = 200;
    public static string? DefaultAddress { get; set; }      // testes e configuração global
    public static string? DefaultModel { get; set; }        // o modelo de IA padrão do ModBridge (Studio: aiDefaultModel); nulo = o do motor.
                                                            // Trim; vazio = nulo. Do processo: perfis sem modelo o usam no próximo pedido
    public static bool TryNormalizeModelName(string? text, out string model, out string? error);   // trim; sem controle; ≤ 200
    public static MotorLlmClient Get(string? address);
}

public sealed class AiClient
{
    public AiProfile Profile { get; }
    public AiEnvironment Environment { get; }
    public string ProfileForModel(string? model);           // = Environment.Settings.ProfileForModel(model)
    public MotorLlmClient Motor { get; }
    public Task<bool> IsAvailableAsync(CancellationToken ct = default);
    public AiRequest Request();                             // pedido vazio
    public AiRequest Prompt(string text);                   // = Request().Prompt(text)
    public AiConversation Conversation(string name, string? system = null);
    // atalhos de uma linha
    public Task<string> AskAsync(string prompt, string? system = null, CancellationToken ct = default);
    public Task<T> DecideAsync<T>(string prompt, string? system = null, CancellationToken ct = default);
    public Task<string> LookAsync(string prompt, string? system = null, CancellationToken ct = default);   // + WithScreen()
    public Task<string> AskOrDefaultAsync(string prompt, string fallback, string? system = null, CancellationToken ct = default);
}

/// Pedido fluente, de uso único. Ordem do texto enviado ao modelo (mensagem do usuário):
///   [Contexto do jogo]\n<contexto>\n\n[Memória de <nome>]\n<memória>\n\n[<rótulo>]\n<texto>\n\n... [Pedido]\n<prompt>
/// System final = system do perfil + "\n\n" + AppendSystem, ou o de WithSystem (substitui o do perfil);
/// com ferramentas, + ToolsHint (+ a dica da memória, §3.7).
public sealed class AiRequest
{
    public AiRequest Prompt(string text);                   // várias chamadas: junta com "\n"
    public AiRequest WithSystem(string text);               // substitui o system do perfil
    public AiRequest AppendSystem(string text);             // soma ao do perfil
    public AiRequest WithContext(GameContext parts = GameContext.Default, Action<GameContextOptions>? configure = null);
    public AiRequest WithContext(string label, string text); // contexto livre ("Missão", "Regras"…)
    public AiRequest WithFacts(object facts, string label = "Dados");   // JSON compacto (LlmJson.Options)
    public AiRequest WithMemory(CharacterMemory memory, string? about = null);   // bloco [Memória de <nome>] (§3.7)
    public AiRequest WithScreen(int tokens = 0, bool saveFile = false); // print da janela do jogo da sessão (JPEG, MaxWidth 1280)
    public AiRequest WithImage(LlmImage image);
    public AiRequest WithImage(byte[] encoded, int tokens = 0);
    public AiRequest WithImageFile(string path, int tokens = 0);
    public AiRequest WithAudio(byte[] wav);                 // Nota: o motor ainda não aceita áudio → AiNotSupportedException
    public AiRequest WithAudioClip(AudioClipInfo clip);     // usa clip.Data (ou lê clip.Path)
    public AiRequest InConversation(string name);           // histórico no motor (sessão "mb:<sessão>:<nome>")
    public AiRequest WithTools(LlmToolbox tools);
    public AiRequest WithGameTools(GameToolset tools);
    public AiRequest Params(LlmParams parameters);          // sobrepõe campo a campo o perfil
    public AiRequest MaxTokens(int n);
    public AiRequest Temperature(float t);
    public AiRequest Think(bool on = true);
    public AiRequest Priority(int p);
    public AiRequest ReplacePrevious(bool on = true);       // só com InConversation
    public AiRequest Timeout(TimeSpan t);
    public AiRequest Profile(string name);                  // troca o perfil antes de enviar
    public AiRequest Tag(string tag);                        // aparece no rastro
    // terminais
    public Task<string> AskAsync(CancellationToken ct = default);
    public Task<T> DecideAsync<T>(CancellationToken ct = default);          // JSON obrigatório no esquema de T (LlmJson.SchemaFor)
    public Task<AiResult> SendAsync(CancellationToken ct = default);
    public IAsyncEnumerable<LlmDelta> StreamAsync(CancellationToken ct = default);
    public Task<string> AskOrDefaultAsync(string fallback, CancellationToken ct = default);
    public Task<T> DecideOrDefaultAsync<T>(T fallback, CancellationToken ct = default);
    public Task<AiVote<T>> VoteAsync<T>(IReadOnlyList<string> profiles, CancellationToken ct = default);   // §3.5
    public Task<AiResult> RouteAsync(string classifierProfile, IReadOnlyDictionary<string, string> routes, CancellationToken ct = default); // §3.5
    public Task<string> PreviewAsync(CancellationToken ct = default);       // system + texto que iria ao modelo (sem print, sem enviar)
}

public sealed record AiResult(
    string Text, string Thinking, string Profile, string Model, string FinishReason,
    IReadOnlyList<AiToolCallRecord> ToolCalls, LlmMetrics? Metrics, TimeSpan Elapsed,
    string Outcome /* ok | fallback */, string? FallbackFrom, string? RouteLabel, string ContextText, long TraceId);

public sealed class AiConversation
{
    public string Name { get; }
    public AiRequest Prompt(string text);                   // pedido já com InConversation(Name)
    public Task<string> AskAsync(string text, CancellationToken ct = default);
    public Task<T> DecideAsync<T>(string text, CancellationToken ct = default);
    public Task ResetAsync(CancellationToken ct = default); // fecha a sessão no motor: recomeça do system
}
```

Regras do envio:
1. **Perfil e reserva.** Antes de enviar, confere o modelo do perfil na lista (cache 10 s): ausente/erro, sem `Image`
   quando há imagem, sem `Tools` quando há ferramentas, sem `Json` em `DecideAsync`, sem `Audio` quando há áudio → passa
   ao próximo de `Fallback` (registrado como `fallback`). Erros do motor `ModeloInexistente`, `ModeloIndisponivel`,
   `SemMemoria`, `SemSuporteAMidia` também passam à reserva. Esgotou → `AiNotSupportedException` (ou a do último erro).
2. **Motor fechado** (`LlmUnavailableException`) → `AiUnavailableException` (a reserva não ajuda: é o mesmo motor).
3. **`ContextoExcedido` numa conversa** → `ResetAsync` da conversa e uma nova tentativa só com a mensagem atual (log info).
4. **Timeout** do perfil (ou `Timeout(...)`) → cancela a geração no motor → `AiTimeoutException`.
5. **Limite** `MaxCallsPerMinute` (janela deslizante, por perfil, por ambiente) → `AiRateLimitedException`.
6. `...OrDefault...`: qualquer `AiException` vira o valor reserva + aviso no log (no máximo um aviso por minuto por fonte).
7. Cada envio gera um `AiCallRecord` no `AiTrace` (se `Settings.Trace`), inclusive falhas.
8. `WithScreen` sem captura possível (sessão sem `media.screen`, janela não achada, erro do bridge) → o pedido segue
   **sem imagem**, com o bloco `[Tela]\nindisponível: <motivo>` no texto, e um aviso no log (no máximo 1/min por fonte).
   Com `Perception.Screen` no cérebro vale o mesmo.

Exceções: `AiException(string message, string outcome, string? profile, Exception? inner)` e as derivadas
`AiUnavailableException`, `AiTimeoutException`, `AiRateLimitedException`, `AiNotSupportedException`.
`OperationCanceledException` passa direto.

### 3.3 Contexto do jogo

```csharp
[Flags]
public enum GameContext
{
    None = 0, Session = 1, Player = 2, World = 4, Nearby = 8, Companions = 16, Perception = 32, RecentEvents = 64, Notes = 128,
    Default = Session | Player | World | Nearby | RecentEvents | Notes,
    All = Session | Player | World | Nearby | Companions | Perception | RecentEvents | Notes,
}

public sealed class GameContextOptions
{
    public string? ObserverId { get; set; }            // quem observa (companheiro/NPC); null = jogador local
    public double NearbyRadius { get; set; } = 24;
    public int MaxEntities { get; set; } = 12;
    public TimeSpan RecentWindow { get; set; } = TimeSpan.FromSeconds(30);
    public int MaxEvents { get; set; } = 12;
    public int MaxTokens { get; set; }                 // 0 = ContextTokens do perfil
    public bool Json { get; set; }                     // false = texto pt-BR compacto; true = JSON
    public IReadOnlyList<string>? EventTypes { get; set; }   // filtro de RecentEvents (aceita curinga)
}

public static class GameContextBuilder
{
    public static Task<string> BuildAsync(GameSession session, EventMemory memory, GameContext parts,
        GameContextOptions options, CancellationToken ct = default);
}
```

Fontes (cada seção só entra se a sessão tem a capacidade; falha numa seção = seção omitida + log debug):
`Session` → jogo e versão; `Player` → `Player.GetLocalAsync` (ou o 1º de `GetPlayersAsync`): nome, posição (1 casa),
vida/máx., pose, mundo; `World` → `World.GetAsync`: hora `hh:mm` (de `time_of_day_ms`/`day_length_ms`), clima;
`Nearby` → `Npcs.ListAsync(near, radius, limit)` + jogadores, ordenados por distância ("zombie a 6 m", nome quando
houver); `Companions` → `Companions.ListAsync`; `Perception` → `Perception.GetAsync(observer)`: vistos e sons ouvidos;
`RecentEvents` → `EventMemory`; `Notes` → notas do script (`EventMemory.Note`). Corte por `MaxTokens` remove seções na
ordem inversa: Notes por último a sair; Perception/Companions/Nearby/RecentEvents encurtam antes de sair.

Exemplo (texto):
```
Jogo: minecraft 26.4.1
Jogador: Alice em (12.3, 64.0, -5.1), vida 18/20, de pé
Mundo: 14:30, chuva
Por perto (24 m): zombie a 6 m; villager "Bob" a 10 m; cow a 15 m
Últimos 30 s: [há 4 s] Alice no chat: "vamos minerar"; [há 12 s] zombie levou 4 de dano
Notas: O jogador pediu madeira.
```

```csharp
public sealed class EventMemory
{
    public EventMemory(int capacity = 200);
    public void Record(GameEvent e);                   // o host chama para cada evento (ignora entity.updated)
    public void Note(string text);                     // fato livre do script (aparece em "Notas", últimas 10)
    public IReadOnlyList<MemoryEntry> Recent(TimeSpan window, int max = 20, IReadOnlyCollection<string>? types = null);
    public IReadOnlyList<string> Notes { get; }
    public string Describe(TimeSpan window, int max = 12, IReadOnlyCollection<string>? types = null);  // "[há 4 s] ..."
    public void Clear();
}
public sealed record MemoryEntry(DateTimeOffset Time, string Type, string Text, string? SourceId, string? TargetId);
```
Texto por tipo (dados do CONTRACTS §5): `player.chat`, `entity.damaged`, `entity.died`, `entity.spawned`,
`entity.removed`, `sound.played`, `companion.interact`, `companion.action_finished`, `entity.target_changed`,
`entity.parameters_changed`, `perception.changed`, `media.*`; genérico: `<tipo> <origem>→<alvo> {chave=valor}`.
Protocolo 1.4 (CONTRACTS §17): `companion.item_received` → `Alice deu minecraft:bread ×3 para Lia (guardou na
mochila)` / `(equipou: mão principal)`; `companion.action_finished` com `action = "mine"` → `Lia minerou 3 bloco(s)
e recolheu minecraft:raw_iron x3` ou `Lia não conseguiu minerar (missing_tool: precisa de stone_pickaxe)` (`items`
como lista de textos `"id xN"`; por tolerância, também lista de mapas `{id|item, count}`).
Protocolo 1.6 (CONTRACTS §19): `companion.task_progress` → `Lia (obter): fazendo a picareta de pedra (40%)` (sem
`detail`: `Lia (procurar): etapa caverna`; a ação vai em português: obter, procurar, escada, fabricar, colocar,
minerar); `companion.healed` → `Lia comeu minecraft:iron_ingot da mochila e recuperou 6 de vida (agora 14)` (`given`:
`... que ganhou ...`); `companion.shutdown` → `Lia desligou (sem vida: zombie)`; `companion.rebooted` → `Lia religou
(vida 10)`; `companion.action_finished`: `craft` → `Lia fabricou minecraft:stone_pickaxe x1` / `Lia não conseguiu
fabricar (missing_materials: falta minecraft:stick x2, ...)`; `place` → `Lia colocou o bloco`; `explore` → `Lia achou
uma ravina com 3 alvo(s) à vista` / `Lia não achou nada (nothing_found)`; `obtain` → `Lia obteve minecraft:raw_iron x3 e
também minecraft:coal x5` / `Lia não conseguiu obter (shutdown)`; `staircase` → `Lia cavou uma escada de 12 bloco(s)
para baixo (24 quebrado(s))`. Os itens (`crafted`, `missing`, `obtained`, `extras`) aceitam texto, lista de textos ou
lista de mapas, como o `items` do `mine`.
Protocolo 1.7 (CONTRACTS §20, piloto automático do jogador; frases em `EventMemory.PlayerTasks.cs`):
`player.task_progress` → `Steve (andar): 2/5 (40%)` (ações em português: caminho, andar, minerar, colocar, comer,
coletar, fabricar, fundir, procurar, parar); `player.task_finished` → `Steve chegou em (1.0, 64.0, 2.0) (andar)`,
`Steve quebrou minecraft:iron_ore e pegou minecraft:raw_iron x1` (sem pegar: `(caiu ...)`), `Steve coletou
minecraft:cobblestone x2`, `Steve comeu minecraft:bread (fome 20)`; na falha `Steve não conseguiu minerar: falta
stone_pickaxe` (`stuck` → ficou preso, `not_hungry` → sem fome, `protected` → bloco protegido...; motivo desconhecido
vai cru).

### 3.4 Ferramentas de jogo

```csharp
public sealed class GameToolset
{
    public static GameToolset ForCompanion(GameSession session, string companionId);
    public static GameToolset ForNpc(GameSession session, string npcId);
    public static GameToolset ForPlayer(GameSession session, string? playerId = null);
    public static GameToolset Empty(GameSession session);
    public GameToolset Only(params string[] names);
    public GameToolset Except(params string[] names);
    public GameToolset Add<TArgs>(string name, string description, Func<TArgs, CancellationToken, Task<string>> run);
    public GameToolset WithMemory(CharacterMemory memory);   // + lembrar, anotar, guardar_fato, opiniao (§3.7)
    public bool DryRun { get; set; }                   // não executa: responde "simulado: ..." e registra
    public IReadOnlyList<string> Names { get; }        // só as disponíveis nesta sessão (capacidades)
    public LlmToolbox ToToolbox(Action<AiToolCallRecord>? onCall = null);   // montada a cada pedido
}
public sealed record AiToolCallRecord(string Name, string ArgumentsJson, string Result, bool Executed, TimeSpan Elapsed, string? Error);
```

Ferramentas (nome → SDK; só entram com a capacidade da sessão; argumentos em records com nomes em inglês, JSON camelCase;
descrições em pt-BR; erro do SDK vira resultado `"erro: <mensagem>"`, nunca exceção):

| Conjunto | Ferramentas |
| --- | --- |
| Companheiro | `andar_ate`(x,y,z,speed?) · `seguir`(targetId?, distance?) · `parar` · `falar`(text) · `olhar_para`(targetId? ou x,y,z) · `atacar`(targetId) · `pegar_item`/`entregar_item` (conforme `CompanionApi`; `entregar_item` sem `item` = o último que ele pegou, 1.4) · `inventario_parceiro` · `equipar`(item?, slot?) (as duas do protocolo 1.4, abaixo) · `mudar_nome`(nome) (1.5, abaixo) · `fabricar`(item, quantidade?) · `colocar`(bloco, x?, y?, z?, face?) · `expressao`(face) · `mudar_cor`(cor) (as quatro do protocolo 1.6, abaixo) · `minerar`(alvo, quantidade?, raio?, formato?, largura?, altura?, direcao?) · `obter`(alvo, quantidade?) · `procurar`(alvo, distancia?) · `cavar_escada`(profundidade, largura?, direcao?) · `cavar_tunel`(comprimento, largura?, altura?, direcao?) · `quebrar_bloco`(x, y, z) · `vir_ate`(alvo?) (as sete de mundo, feitas pelo host — protocolo 1.8, abaixo) · `esperar`(passear?, raio?, x?, y?, z?) · `interagir`(entityId?, x?, y?, z?) · `usar_habilidade`(habilidade, targetId?, x?, y?, z?) · `mudar_aparencia`(aparencia) (as quatro do protocolo 1.9, abaixo) · `animacao`(name) · `ver_arredores` |
| NPC | `andar_ate` · `seguir` · `parar_de_seguir` · `atacar` · `limpar_alvo` · `olhar_para` · `animacao` · `falar` · `ver_arredores` |
| Jogador | `andar`(forward −1..1, strafe −1..1, durationMs ≤ 5000, sprint?) → `SetMovement` + espera + `Stop` · `parar` · `pular` · `olhar_para` · `virar`(yawDelta, pitchDelta) · `atacar`(targetId?) · `usar_item` · `falar_no_chat`(text) · `inventario` (`player.inventory`, só leitura: barra, mãos, mochila e fome) · `selecionar_slot`(slot) (`player.equip`) · `ativar`(entityId?, x?, y?, z?) (`player.autopilot`, protocolo 1.9, abaixo) · `ver_arredores` |
| Memória (`WithMemory`, qualquer conjunto) | `lembrar`(consulta, sobre?) (só leitura) · `anotar`(texto, importancia?, sobre?) · `guardar_fato`(chave, valor) · `opiniao`(quem, mudanca −0.3..0.3, motivo) — §3.7 |

`ver_arredores` (sem argumentos) devolve `GameContextBuilder` com `Player | Nearby | World`.

Ferramentas de itens do companheiro (protocolo 1.4, CONTRACTS §17) e do nome (1.5, §18); arquivo
`GameToolset.Companion.cs`; argumentos de `mudar_nome` com nomes em português no JSON, como os da memória (o `minerar`
da 1.4, que chamava `MineAsync`/`companion.mine`, foi substituído no protocolo 1.8 — tabela do host, abaixo):

| Ferramenta | Capacidade | Argumentos (JSON) | Efeito | Resultado | Em `DryRun` |
| --- | --- | --- | --- | --- | --- |
| `inventario_parceiro` | `companion.inventory` | — | `Companions.GetInventoryAsync(id)` | `mão principal: ...; mão secundária: ...` / `armadura: ...` (ou `nenhuma`) / `mochila: ...` (ou `vazia`); cada item como no `inventario` do jogador (`Nome (id) ×N [kinds]`) mais `(durabilidade d/max)` quando tem; linha `barra:` só se o jogo mandar barra | executa (só leitura) |
| `equipar` | `companion.inventory` | `item` (string\|null), `slot` (string\|null) | `slot`: vazio → `auto`; `main`/`off`/`head`/`chest`/`legs`/`feet` ou os nomes em português (`mão principal`, `mão secundária`, `cabeça`, `peito`, `pernas`, `pés`...); outro → erro sem chamar o jogo. `item` vazio ou palavra de "escolha sozinho" (`arma`, `armadura`, `melhor`, `auto`...) → `EquipAsync(id, null, slot)`; senão lê o inventário e resolve o item: `InventoryState.FindItem` (id, id sem prefixo, nome) → categoria (`kinds`; apelidos `espada`→`sword`, `escudo`→`shield`, `arco`→`bow`, `machado`→`axe`, `picareta`→`pickaxe`, `capacete`→`helmet`, `comida`→`food`...) → id/nome que contém o termo; sem leitura do inventário, manda o texto como veio | `ok: <id> equipado (<slot em pt>)`, `ok: equipou o melhor que tinha`; item que não carrega → `erro: você não carrega "<item>" (carrega: ...)`; slot desconhecido → `erro: slot "<x>" não existe; ...` | `simulado: equipar {...}` |
| `mudar_nome` | `companion.control` | `nome` (string) | Protocolo 1.5 (CONTRACTS §18): `nome` aparado; vazio → `erro: informe nome` e mais de 32 caracteres (runas) → `erro: o nome passa de 32 caracteres; ...`, os dois sem chamar o jogo. `Companions.RenameAsync(id, nome)` | `ok: agora o nome é <nome aplicado>` (o `data.name` da resposta) | `simulado: mudar_nome {...}` |

Ferramentas do parceiro autônomo (protocolo 1.6, CONTRACTS §19); arquivo `GameToolset.CompanionTasks.cs`; ordem no
conjunto: depois de `mudar_nome`, `fabricar`, `colocar`, `expressao`, `mudar_cor` (`obter`, `procurar` e `cavar_escada`
saíram daqui no protocolo 1.8 e são feitas pelo host — tabela abaixo). Todas são
efeitos (`DryRun` → `simulado: <nome> {...}`). Os apelidos são comparados por uma chave sem acento, minúscula, sem
pontuação nas pontas e sem o artigo da frente (`"Uma Picareta-de-Pedra!"` → `picareta de pedra`; `AliasKey`).
As descrições ensinam a escolher: **`obter` = ação completa** (pedidos de material: "procura ferro", "pega madeira");
**`procurar` = só achar/ir**; **`fabricar`/`colocar` = passos**; `cavar_escada`/`cavar_tunel` só quando pedirem para cavar.

| Ferramenta | Capacidade | Argumentos (JSON) | Efeito | Resultado |
| --- | --- | --- | --- | --- |
| `fabricar` | `companion.craft` | `item` (string), `quantidade` (int\|null) | `NormalizeCraftItem`: `mesa de trabalho`/`mesa`/`bancada` → `minecraft:crafting_table`, `gravetos` → `minecraft:stick`, `tocha(s)` → `minecraft:torch`, `fornalha` → `minecraft:furnace`, `baú` → `minecraft:chest`, `pedregulho`/`pedra` → `minecraft:cobblestone`...; "X de Y" com X em picareta/machado/espada/pá/enxada e Y em madeira/pedra/ferro/ouro/diamante → `minecraft:<wooden\|stone\|iron\|golden\|diamond>_<pickaxe\|axe\|sword\|shovel\|hoe>`; `tábuas` → as da madeira do primeiro tronco que ele carrega (`PlanksFor`: `birch_log` → `minecraft:birch_planks`; com `companion.inventory`; senão `minecraft:oak_planks`), `tábuas de bétula` → `minecraft:birch_planks`; nome em inglês com espaços → id (`Stone Pickaxe` → `stone_pickaxe`); id/tag como vieram. Vazio → erro; ferramenta sem material (`picareta`) → `erro: diga de que material (ex.: "picareta de madeira", ...)`. `CraftAsync(id, item, clamp(quantidade ?? 1, 1, 64))` | `ok: fabricando N de <item>; o fim chega como evento` |
| `colocar` | `companion.craft` | `bloco` (string), `x`/`y`/`z` (number\|null), `face` (string\|null) | Mesmos apelidos de `fabricar`. Com `companion.inventory`, lê o inventário e resolve o bloco carregado (`FindItem` do id → tábuas carregadas → `FindCarried`); não carrega → `erro: você não carrega "<bloco>" (carrega: ...)` sem chamar o jogo; sem leitura, manda como veio. `face` (1.8) fora de `PlaceFaces` (`up`, `down`, `north`, `south`, `east`, `west`) → `erro: face deve ser ...` sem chamar o jogo. Com `x`, `y` e `z`: `PlaceAsync(id, bloco, new Vec3(x, y, z), false, ct, face)`; sem: `PlaceAsync(id, bloco)` (à frente dele) | `ok: colocando <id> em (x, y, z)` / `ok: colocando <id> à sua frente` |
| `expressao` | `companion.control` | `face` (string) | `NormalizeFace`: `feliz`→`happy`, `bravo`→`angry`, `descansando`/`dormindo`→`resting`, `pensando`→`thinking`, `focado`→`focused`, `surpreso`→`surprised`, `machucado`→`hurt`, `triste`→`sad`, `amor`/`coração`→`love`, `falando`→`talking`, `neutro`/`normal`→`neutral`, `auto`/`automático`→`auto` (e os nomes do protocolo). Vazia → `erro: informe face ...`; desconhecida → `erro: a face "<x>" não existe; use ...`, sem chamar o jogo. `ExpressAsync(id, face, 10 s)` (`auto`: sem prazo); a antena não é da IA (é do script) | `ok: expressão <face> por 10 s` / `ok: expressão automática` |
| `mudar_cor` | `companion.control` | `cor` (string) | `CompanionSkins.FromText` (SDK): a paleta (`azul`, `vermelho`, `verde`, `amarelo`, `roxo`, `laranja`, `rosa`, `grafite`) e apelidos sem acento/maiúscula — `vermelha`/`red`, `amarela`/`yellow`, `roxa`/`lilás`/`violeta`/`purple`, `rosado`/`cor-de-rosa`/`pink`, `preto`/`cinza`/`black`/`gray`/`graphite` → `grafite`, `blue`, `green`, `orange` —; `padrão`/`default`/`normal`/`original` → `default`. Vazia → `erro: informe cor (ex.: "vermelho")`; desconhecida → `erro: a cor "<x>" não existe; use ...`, sem chamar o jogo. `Companions.SetSkinAsync(id, cor)` (só o `skin` da ação `expression`; face e antena não mudam) | `ok: agora estou <cor>` / `ok: voltei à cor padrão` |

Ferramentas de mundo do parceiro, **feitas pelo host** (protocolo 1.8, CONTRACTS §21); arquivo `GameToolset.Voxels.cs`;
ordem no conjunto: depois de `mudar_cor`, `minerar`, `obter`, `procurar`, `cavar_escada`, `cavar_tunel`, `quebrar_bloco`,
`vir_ate`. O jogo só tem primitivas (`GetBlocks`, `break_block`, `place`, `walk`); cada ferramenta valida os argumentos
sem chamar o jogo, começa um trabalho de `ModBridge.Voxels.VoxelJobs.Start(sessão, id, ação, ...)` em segundo plano (um
por parceiro: o novo cancela o anterior) e volta na hora. O fim chega como o evento sintético `host.work_finished`
(`action`, `success`, `reason`, `message`, `count`, `elapsed_ms`, `cancelled`) e o andamento como `host.work_progress`
(`action`, `detail`, `progress`), que a memória de eventos resume (`EventMemory`: "Lia terminou minerar: peguei 20 de
pedra", "Lia (obter): fazendo a picareta (40%)", "Lia parou (túnel)"). O vocabulário é o do host
(`VoxelGame.For(sessão).Vocabulary`: `pedra` = `stone`|`cobblestone`, `madeira`, `ferro`...; id/tag cru também vale) e
as 16 primeiras palavras entram nas descrições. `parar` (companheiro) chama `VoxelJobs.Stop(sessão, id)` antes do
`StopAsync`. Todas são efeitos (`DryRun` → `simulado: <nome> {...}`).

| Ferramenta | Capacidade | Argumentos (JSON) | Efeito | Resultado |
| --- | --- | --- | --- | --- |
| `minerar` | `companion.dig` | `alvo` (string), `quantidade` (int\|null), `raio` (number\|null), `formato` (string\|null), `largura` (int\|null), `altura` (int\|null), `direcao` (string\|null) | `alvo` vazio → `erro: informe alvo ...`; `Vocabulary.Resolve(alvo)` nulo → `erro: não sei o que é "<alvo>"; use ...`; `formato`: `auto`/`automatico` (padrão), `visivel`, `tunel`/`reto`, `escada`/`degraus` (ou em inglês) → `DigPattern`, outro → erro; `direcao`: `norte`/`sul`/`leste`/`oeste` (`Facing.Parse`), outra → erro. `GatherOptions { Pattern, Direction, Width = clamp(largura ?? 0, 0, 5), Height = clamp(altura ?? 0, 0, 5), Radius = raio > 0 ? clamp(raio, 4, 48) : 24 }`; trabalho `gather` = `VoxelWorker.GatherAsync(spec, clamp(quantidade ?? 1, 1, 64), opções)` | `ok: juntando N de <rótulo>; o fim chega como evento` |
| `obter` | `companion.dig` | `alvo` (string), `quantidade` (int\|null) | Vazio → erro; forma (`VoxelWorker.ShapeOf`: caverna, ravina, paredão...) → `erro: obter é para materiais; ... use procurar`; alvo desconhecido → erro. Dono = `VoxelJobs.OwnerOfAsync`; trabalho `obtain` = `ObtainAsync(spec.Key, clamp(quantidade ?? 1, 1, 64), dono)` | `ok: indo obter N de <rótulo> (ferramenta, busca, mineração e volta); o andamento e o fim chegam como eventos` |
| `procurar` | `world.blocks` | `alvo` (string), `distancia` (number\|null) | Vazio → erro; nem forma nem palavra/id conhecido → erro. Trabalho `explore` = `ExploreAsync(alvo, distancia > 0 ? min(distancia, 64) : 48)` | `ok: procurando <alvo> a até R blocos; o fim chega como evento` |
| `cavar_escada` | `companion.dig` | `profundidade` (int\|null), `largura` (int\|null), `direcao` (string\|null) | Nulo ou < 1 → `erro: informe profundidade (1 a 64 blocos)`; mais de 64 vira 64; `largura` 1 a 3 (padrão 1). Trabalho `staircase` = `StaircaseAsync(direção, profundidade, largura)` | `ok: cavando uma escada de N degraus; o fim chega como evento` |
| `cavar_tunel` | `companion.dig` | `comprimento` (int\|null), `largura` (int\|null), `altura` (int\|null), `direcao` (string\|null) | Nulo ou < 1 → `erro: informe comprimento (1 a 64 blocos)`; mais de 64 vira 64; `largura` 1 a 5 (padrão 1), `altura` 2 a 5 (padrão 2). Trabalho `tunnel` = `TunnelAsync(direção, comprimento, largura, altura)` | `ok: cavando um túnel LxA de N blocos; o fim chega como evento` |
| `quebrar_bloco` | `companion.dig` | `x`, `y`, `z` (number) | Não finito → `erro: informe x, y e z`. Trabalho `break` = `BreakAtAsync(Cell.Of(x, y, z), approach: true)` (vai até alcançar; o fim traz o drop ou o motivo do jogo, com `needed`) | `ok: indo quebrar o bloco em (x, y, z)` |
| `vir_ate` | `world.blocks` | `alvo` (string\|null) | `alvo` vazio = o dono (`VoxelJobs.OwnerOfAsync`); sem dono → `erro: não sei quem é o dono; informe alvo`. Trabalho `come` = `ComeToAsync(alvo, 2.5)` (pathfinder do host: cava e faz ponte se preciso) | `ok: indo até <alvo>` |

Ferramentas genéricas de companheira humana e RPGs (protocolo 1.9, CONTRACTS §22.6); arquivo `GameToolset.Rpg.cs`;
ordem no conjunto do companheiro: depois de `vir_ate`, `esperar`, `interagir`, `usar_habilidade`, `mudar_aparencia`; no
do jogador, `ativar` antes de `ver_arredores`. Cada uma só entra com a sua capacidade. Os esquemas de `usar_habilidade`
e `mudar_aparencia` são montados **a cada `ToToolbox`** a partir dos `params` da capacidade (`list`/`avatars`): com
lista, o campo ganha `enum`; sem, texto livre (`GameToolset.Define(..., schemaProvider)`). Os nomes são conferidos sem
ligar para maiúscula (`MatchChoice`) e vão ao jogo na grafia da lista. Todas são efeitos (`DryRun` → `simulado: ...`);
`x`/`y`/`z` só valem os três juntos e finitos. Erro do jogo (inclusive o `UNAVAILABLE` da regra de controle) vira
`erro: <mensagem>`.

| Ferramenta | Capacidade | Argumentos (JSON) | Efeito | Resultado |
| --- | --- | --- | --- | --- |
| `esperar` | `companion.control` | `passear` (bool\|null), `raio` (number\|null), `x`/`y`/`z` (number\|null) | `Companions.WaitAsync(id, passear ?? false, raio > 0 ? raio : 0, ponto?)` | `ok: esperando aqui` / `ok: esperando em (x, y, z)`, com `, passeando por perto` se `passear` |
| `interagir` | `companion.interact` | `entityId` (string\|null; `Nome #id` vira o id), `x`/`y`/`z` (number\|null) | `Companions.InteractAsync(id, entityId, ponto?)` | `ok: indo usar <alvo>` (o fim chega como `companion.action_finished`) |
| `usar_habilidade` | `companion.abilities` | `habilidade` (string; `enum` = `params.list`), `targetId` (string\|null), `x`/`y`/`z` | Vazia → `erro: informe habilidade (<lista>)`; fora da lista → `erro: a habilidade "<x>" não existe; use <lista>`, sem chamar o jogo. `Companions.UseAbilityAsync(id, nome, targetId, ponto?)` | `ok: usando <nome>` (+ ` em <alvo>`) |
| `mudar_aparencia` | `companion.appearance` | `aparencia` (string; `enum` = `params.avatars`) | Vazia → `erro: informe aparencia (<lista>)`; fora da lista → `erro: a aparência "<x>" não existe; use <lista>`, sem chamar o jogo. `Companions.SetAppearanceAsync(id, nome)` | `ok: aparência <data.avatar>` |
| `ativar` (jogador) | `player.autopilot` | `entityId` (string\|null), `x`/`y`/`z` (number\|null) | `Player.ActivateAsync(entityId, ponto?)` (não anda) | `ok: ativando <alvo>` (o fim chega como `player.task_finished`) |

### 3.5 Várias IAs decidindo

- **Reserva**: `AiProfile.Fallback` (automática, §3.2).
- **Votação**: `VoteAsync<T>(perfis)` — o mesmo conteúdo (print e contexto montados **uma vez**) vai a todos os perfis
  em paralelo; vence a maioria pela serialização JSON do valor; empate = ordem da lista; perfil que falha conta como voto
  com erro; todos falharam → lança.
  `public sealed record AiVote<T>(T Winner, IReadOnlyList<AiBallot<T>> Ballots, double Agreement);`
  `public sealed record AiBallot<T>(string Profile, T? Value, bool Ok, string? Error, TimeSpan Elapsed);`
- **Roteador**: `RouteAsync(classificador, rotas)` — o perfil classificador recebe só o prompt e escolhe um rótulo
  (JSON com enum dos rótulos); o pedido inteiro vai ao perfil da rota; `AiResult.RouteLabel` diz qual.

### 3.6 Rastro

```csharp
public static class AiTrace
{
    public static bool Enabled { get; set; } = true;
    public static event Action<AiCallRecord>? Recorded;     // Studio/runtime (contexto padrão) — scripts não assinam
    public static IReadOnlyList<AiCallRecord> Recent(int max = 100);   // anel de 200; imagem só nos 20 últimos
    public static void Clear();
}
public sealed record AiCallRecord(
    long Id, DateTimeOffset Time, string Source, string SessionId, string Profile, string Model,
    string Kind /* ask | decide | stream | vote | route | brain | tools */,
    string System, string Context, string Prompt, int ImageCount, byte[]? Image /* 1ª imagem se ≤ 300 KB */,
    string? Response, string? Thinking, IReadOnlyList<AiToolCallRecord> ToolCalls, LlmMetrics? Metrics, TimeSpan Elapsed,
    string Outcome /* ok | fallback | error | cancelled | timeout | unavailable | rateLimited */, string? Error, string? Tag)
{
    public string Provider { get; }   // modelo online: Metrics.Provider, senão o prefixo de Model; "" = local
    public bool IsOnline { get; }     // Provider != ""
    public double? CostUsd { get; }   // Metrics.CostUsd (> 0); nulo = local ou desconhecido
}
```

### 3.7 Memória do personagem (`ModBridge.Memory` + IA)

A biblioteca `ModBridge.Memory` (`MemoryStore`, `CharacterMemory`, `MemorySummarizer`...) guarda fatos, episódios,
relações e um resumo por personagem e mundo; o script a obtém com `ctx.Memory(nome, global)`. A camada de IA a usa de
três jeitos:

```csharp
public sealed partial class AiRequest
{
    public AiRequest WithMemory(CharacterMemory memory, string? about = null);
}
public sealed partial class GameToolset
{
    public GameToolset WithMemory(CharacterMemory memory);
    public sealed record RecallArgs(string Query /* "consulta" */, string? About /* "sobre" */);
    public sealed record NoteArgs(string Text /* "texto" */, double? Importance /* "importancia" */, string? About /* "sobre" */);
    public sealed record FactArgs(string Key /* "chave" */, JsonElement Value /* "valor" */);
    public sealed record OpinionArgs(string Who /* "quem" */, double Change /* "mudanca" */, string Reason /* "motivo" */);
}
public static class AiMemory
{
    public const string TraceSource = "memória";
    public const int MaxSummaryChars = 1200;
    public static MemorySummarizer CreateSummarizer(AiEnvironment env, string? profile = null);
}
```

**Bloco no pedido** (`AiRequest.WithMemory`):
1. No envio (e em `PreviewAsync`), cada memória vira o bloco `[Memória de <Name>]\n<texto>`, **logo depois** do
   `[Contexto do jogo]` e antes dos blocos com rótulo; `<texto>` = `memory.Describe(about, query: <PromptText>, maxEpisodes)`
   com as quebras de linha em `\n` (query nula sem prompt). Memória nova também entra (`Nenhuma lembrança ainda.`).
2. Teto: `AiProfile.ContextTokens × 4` caracteres, à parte do contexto do jogo. Passou → `maxEpisodes` 8 → 4 → 2 → 1 →
   0; ainda passou → corte numa quebra de linha (ou no teto) terminado em `…`. `ContextTokens ≤ 0` = sem teto.
3. Texto vazio → sem bloco. Exceção de `Describe` → sem bloco + aviso (`WarnThrottled`, 1/min por fonte).
4. Várias memórias = um bloco cada, na ordem das chamadas; a mesma instância de novo só troca o `about`.
5. O bloco faz parte de `AiResult.ContextText` e de `AiCallRecord.Context`; vale com conversa, ferramentas, votação,
   roteador (só no perfil da rota) e `StreamAsync`.

**Ferramentas** (`GameToolset.WithMemory`; escolha: no `GameToolset`, e não num conjunto separado, porque um pedido
aceita `WithGameTools` **ou** `WithTools` — assim as ferramentas da memória ganham `DryRun`, rastro e `Only`/`Except`):

| Ferramenta | Argumentos (JSON) | Efeito | Resultado | Em `DryRun` |
| --- | --- | --- | --- | --- |
| `lembrar` | `consulta` (string), `sobre` (string\|null) | `Recall(consulta, sobre, 6)`; sem achado com `sobre`, repete só pelas palavras | linha da relação com `sobre` (se houver) + `- [há 2 dias, dia 12 do jogo] texto (sobre X)`; ou `nada encontrado na memória[ sobre X]` | executa (só leitura) |
| `anotar` | `texto`, `importancia` (number\|null), `sobre` (string\|null; vírgula separa) | `Remember(texto, about, importance: clamp(0..1) ou 0.5, source: "ia")` | `ok: anotado[ (sobre X)]` | `simulado: anotar {...}` |
| `guardar_fato` | `chave`, `valor` (string\|number\|boolean) | `SetFact(chave, valor)` — texto, `long`/`double`, `bool` | `ok: chave = valor` | `simulado: ...` |
| `opiniao` | `quem`, `mudanca` (number), `motivo` | `Adjust(quem, clamp(mudanca, −0.3, 0.3), motivo)` | `ok: X — gosta (afinidade 0.35, +0.10)[ (mudança limitada a ±0.3)]` | `simulado: ...` |

- Sem capacidade (sempre disponíveis); `Only`/`Except` valem. Argumento faltando/vazio → `"erro: informe <campo>"`;
  JSON fora do esquema → `"erro: argumentos inválidos para <nome> (...)"`.
- `quem`/`sobre`: `Alice #p1` → `Alice`; `villager "Bob" #v2` → `Bob`; `#p1` → `p1`.
- Dica no system (depois de `ToolsHint`, só com ferramentas da memória disponíveis; cita só as que sobraram):
  `Você tem memória entre as conversas: use anotar para guardar o que for importante (nomes, combinados, promessas,
  gostos); guardar_fato para um dado fixo; opiniao quando alguém mudar o que você sente por ele; lembrar para buscar
  algo do passado que não está no contexto.`
- `Add<TArgs>` com o nome de uma ferramenta da memória a substitui (e ela sai da dica).

**Resumo** (`AiMemory.CreateSummarizer` → `MemoryOptions.Summarizer`; o `ProjectHost` liga com o ambiente de IA dele):
1. Sem episódios → devolve o resumo anterior (sem chamar o motor).
2. Pedido: `env.For(profile, "memória")`, `WithSystem(<system do resumo>)` (substitui o do perfil: pt-BR, terceira
   pessoa, até 1200 caracteres, manter nomes, lugares, combinados, promessas, dívidas, preferências e sentimentos),
   blocos `[Personagem]`, `[Resumo anterior]` (ou `(nenhum)`), `[Episódios, do mais antigo ao mais novo]` (uma linha
   por episódio: `- [dd/MM/yyyy HH:mm, dia N do jogo, sobre X, importância 0.8] texto`, texto até 300 caracteres;
   lista até 12 mil caracteres — passou, ficam os mais importantes, com a contagem dos de fora) e o pedido;
   `MaxTokens(600)`, `Temperature(0.2)`, `Think(false)`, `Tag("resumo de <nome>")`, prazo mínimo de 2 min (quando o do
   perfil é menor e não é "sem prazo").
3. Resposta: sem rótulo (`Resumo:`) nem aspas em volta; acima de 1200 caracteres, corta no fim da última frase que
   cabe (ou corta e termina em `…`).
4. Nulo (o store então corta os mais antigos/menos importantes) quando: motor fechado, perfil desconhecido, prazo,
   limite, erro ou resposta vazia — com aviso no log (`WarnThrottled`, fonte `memória`). Só o cancelamento do `ct`
   passa adiante.
5. Rastro: um `AiCallRecord` por resumo (inclusive falhas) com `Source = "memória"`, `Kind = "ask"`,
   `Tag = "resumo de <nome>"`.

## 4. Scripting (namespace `ModBridge.Scripting`)

- `ModBridge.Scripting.csproj`: + `ProjectReference` para `ModBridge.Llm` e `ModBridge.Ai`.
- `ScriptCompiler.DefaultUsings` + `"ModBridge.Llm"`, `"ModBridge.Ai"`; `BuildPlatformReferences().required` +
  `typeof(ModBridge.Llm.MotorLlmClient).Assembly`, `typeof(ModBridge.Ai.AiClient).Assembly`. O mesmo em
  `ModBridge.Studio.Language/ScriptWorkspaceSetup.cs` (§6).
- Extensões:
  ```csharp
  public static class LlmScriptExtensions   // do guia do motor-llm
  {
      public static MotorLlmClient Llm(this ScriptContext ctx);                // AiMotors.Get(endereço do projeto)
      public static LlmImage ToLlmImage(this Frame frame, int tokenBudget = 0);
  }
  public static class AiScriptExtensions
  {
      public static AiClient Ai(this ScriptContext ctx, string? profile = null);   // env.For(profile, source: ctx.ScriptName)
      public static EventMemory AiMemory(this ScriptContext ctx);
  }
  ```
  O `AiEnvironment` é um por `ProjectHost` (e por `ScriptHost` no modo antigo, com `AiSettings.Default`);
  `ScriptContext.CreateStandalone` cria um sob demanda. O host chama `Memory.Record(e)` em todo evento despachado.
- Manifesto: `ProjectManifest` ganha `public AiSettings Ai { get; init; } = AiSettings.Default;` (seção `ai`
  opcional; `formatVersion` continua 1). `SaveManifest` só escreve `ai` se ela existia ou não é a padrão. Mudança do
  manifesto no hot reload atualiza `AiEnvironment.Settings`.
- Pasta padrão nova: `new("Cerebros", "brains", "Cérebros", "Classes [Brain] : Brain<T>: a cada ciclo percebem o jogo, pedem uma decisão à IA local e agem.")`
  (depois de `Acoes/Assincronas`). `ScriptProject.Create` cria a pasta.
- `ProjectTemplates`: kind `"brain"` → pasta `Cerebros/`, modelo do §4.2. `ProjectComponentInfo.Kind` ganha `"brain"`.

### 4.1 API do cérebro

```csharp
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class BrainAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public string? Profile { get; init; }              // perfil de IA (null = padrão do projeto)
    public int EveryMs { get; init; } = 3000;          // ritmo; 0 = só por evento/manual
    public string[] WakeOn { get; init; } = [];        // eventos que disparam um ciclo já (aceita curinga)
    public int MaxCallsPerMinute { get; init; } = 30;
    public bool StartEnabled { get; init; } = true;
    public bool DryRun { get; init; }                  // decide e registra, sem agir
    public string? Description { get; init; }
}

public interface IBrain { }

public abstract class Brain<TDecision> : IBrain
{
    protected abstract void Perceive(Perception p, BrainCycle cycle);
    protected abstract Task ActAsync(TDecision decision, ScriptContext ctx, BrainCycle cycle, CancellationToken ct);
    protected virtual string SystemPrompt => "";       // nunca "System": esconderia o namespace System no script
    protected virtual GameToolset? Tools(ScriptContext ctx) => null;   // só com TDecision = string (MB0010)
    protected virtual bool ShouldThink(ScriptContext ctx, BrainCycle cycle) => true;
    protected virtual bool ShouldWake(ScriptContext ctx, GameEvent e) => true;      // filtra os eventos de WakeOn (falso = ignora: não interrompe nem vira ciclo)
    protected virtual TDecision? Fallback(ScriptContext ctx, BrainCycle cycle, Exception? error) => default;  // null = não age
    protected virtual Task OnStartAsync(ScriptContext ctx, CancellationToken ct) => Task.CompletedTask;
    protected virtual Task OnStopAsync(ScriptContext ctx) => Task.CompletedTask;
    protected ScriptContext Context { get; }           // definido pelo runner antes do 1º ciclo
}
/// Decisão em texto livre (ou só ferramentas).
public abstract class Brain : Brain<string> { }

public sealed record BrainCycle(long Number, BrainTrigger Trigger, DateTimeOffset Time, string BrainName);
public sealed record BrainTrigger(string Kind /* start | timer | event | manual */, GameEvent? Event, string? Reason);

public sealed class Perception
{
    public ScriptContext Ctx { get; }
    public BrainCycle Cycle { get; }
    public Perception Prompt(string text);             // padrão: "Decida o que fazer agora."
    public Perception Screen(int tokens = 0);
    public Perception Context(GameContext parts = GameContext.Default, Action<GameContextOptions>? configure = null);
    public Perception Note(string label, string text);
    public Perception Facts(object facts, string label = "Dados");
    public Perception Image(LlmImage image);
    public Perception Conversation(string? name = null);   // histórico entre ciclos (padrão: ciclos independentes; null = nome do cérebro)
    public Perception Profile(string name);            // perfil só neste ciclo
    public Perception Vote(params string[] profiles);  // votação (TDecision ≠ string)
    public Perception Skip();                          // não chama a IA neste ciclo
}

public sealed class BrainController     // ctx.Brains
{
    public IReadOnlyList<BrainInfo> List();
    public void Start(string name);
    public void Stop(string name);
    public void Wake(string name, string? reason = null);
    public void SetDryRun(string name, bool on);
    public bool IsRunning(string name);
}
public sealed record BrainInfo(string Name, string TypeName, string File, string? Profile, int EveryMs, IReadOnlyList<string> WakeOn,
    bool Running, bool DryRun, long Cycles, DateTimeOffset? LastCycleAt, string? LastOutcome, string? LastDecision, string? Description);
public sealed record BrainCycleInfo(string Brain, long Number, string TriggerKind, string? EventType, string Outcome
    /* acted | dryRun | skipped | fallback | noAction | error | cancelled | rateLimited */,
    string? Decision /* texto ou JSON */, TimeSpan ThinkTime, TimeSpan ActTime, string? Error, long? TraceId);
```

`ScriptContext` ganha `public BrainController Brains { get; }` (vazio no modo antigo). `ProjectHost` ganha
`IReadOnlyList<BrainInfo> ListBrains()`, `void ControlBrain(string name, string action /* start|stop|wake|dryRunOn|dryRunOff */)`
e `event EventHandler<BrainCycleInfo>? BrainCycleCompleted`.

### 4.2 Execução (runner)

- Descoberta: classe pública, não abstrata, derivada de `Brain<T>` com `[Brain]` → componente `"brain"` (sem o
  atributo: ignorada, como os outros tipos). Nomes de cérebro duplicados = erro de carga (como ações).
- Começa depois de `OnStart`/`OnConnected` dos outros componentes, se `StartEnabled`; para no `StopAsync`/recarga
  (cancela; espera até `StopTimeout`; chama `OnStopAsync`). Estado (`ctx.State`) preservado como os demais.
- Ciclo: `start` → depois a cada `EveryMs` (`timer`) e a cada evento de `WakeOn` (`event`) e `Wake` (`manual`).
  **Sem fila**: gatilho que chega durante um ciclo vira "pendente" (evento > manual > timer; entre iguais, o mais recente) e roda logo depois.
  Evento de `WakeOn` que chega **enquanto a IA pensa** cancela essa chamada e começa o ciclo novo; `ActAsync` nunca é
  cancelado por estímulo (só pela parada).
- Passos: `ShouldThink` → `Perceive` (síncrono; monta a percepção) → monta o `AiRequest` (perfil, system do perfil +
  `SystemPrompt` do cérebro, tag `"cérebro:<nome>"`, fonte `"cérebro:<nome>"`) → decisão (`VoteAsync`, ferramentas, `AskAsync`
  para `string`, `DecideAsync<T>` para o resto) → `ActAsync` (ou nada, em `DryRun`; ferramentas com `DryRun = true`).
- Limite `MaxCallsPerMinute`: excedeu → ciclo `rateLimited` (sem chamar a IA).
- Motor fechado/erro de IA → `Fallback(...)`; não nulo → `ActAsync(fallback)` (`fallback`); aviso no máximo 1/min.
- Erro em `Perceive`/`ActAsync` → `ScriptError` como os outros componentes; 5 erros seguidos → intervalo dobra (até 30 s),
  volta ao normal no primeiro ciclo bom.
- Cada ciclo emite `BrainCycleCompleted` e loga em debug.

Modelo do IDE (`ProjectTemplates`, kind `brain`):

```csharp
/// <summary>Cérebro: a cada ciclo percebe o jogo, pede uma decisão à IA local e age.</summary>
[Brain("{nome}", EveryMs = 3000, WakeOn = ["player.chat"])]
public sealed class {Classe} : Brain<{Classe}.Decisao>
{
    public sealed record Decisao(string Acao, string? Fala);

    protected override string SystemPrompt => "Você controla um personagem do jogo. Responda só com a decisão.";

    protected override void Perceive(Perception p, BrainCycle cycle) =>
        p.Context().Prompt("Decida o que fazer agora.");

    protected override Task ActAsync(Decisao d, ScriptContext ctx, BrainCycle cycle, CancellationToken ct)
    {
        ctx.Log.Info($"decisão: {d.Acao} {d.Fala}");
        return Task.CompletedTask;
    }
}
```

## 5. Runtime (`ModBridge.Runtime`)

```csharp
public sealed record AiStatus(bool Enabled, bool Available, string? Address, string? MotorVersion, string? DefaultModel,
    IReadOnlyList<LlmModel> Models, IReadOnlyList<LlmGpu> Gpus, int Sessions, int Queued, string Summary, DateTimeOffset CheckedAt);
public sealed class AiStatusMonitorOptions
{
    public string? Address { get; set; }
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(3);
    public bool Enabled { get; set; } = true;          // false = nenhuma consulta (nem em segundo plano)
}
public sealed class AiStatusMonitor : IAsyncDisposable
{
    public AiStatusMonitor(AiStatusMonitorOptions? options = null);
    public AiStatus Current { get; }
    public event EventHandler<AiStatus>? Changed;      // só quando muda
    public Task StartAsync(CancellationToken ct = default);
    public Task RefreshAsync(CancellationToken ct = default);
    public Task StopAsync(CancellationToken ct = default);
    public bool Enabled { get; set; }
}
```
`Summary` (pt-BR): `"IA: pronta — gemma-4-E2B-it na VRAM (gpu:0)"`, `"IA: carregando Qwen3.5-0.8B (40%)"`,
`"IA: motor-llm fechado"`, `"IA: desligada"`. Usa `GetHealthAsync` (o motor fechado responde rápido: pipe ausente).

## 6. Studio

Linguagem (`ModBridge.Studio.Language`): referências do §4; `ProjectLayout` com o grupo `brains` (`Cerebros/`); regras:

| Id | Severidade | Regra |
| --- | --- | --- |
| MB0007 | warning | Classe derivada de `Brain<T>` fora de `Cerebros/` |
| MB0008 | warning | Perfil de IA desconhecido: `[Brain(Profile = "x")]`, `ctx.Ai("x")` ou `.Profile("x")` com literal fora de `ai.profiles` do manifesto (e ≠ `padrao`) |
| MB0009 | warning | `WakeOn` com tipo de evento desconhecido (catálogo, aceita curinga) |
| MB0010 | warning | Cérebro com `Tools` sobrescrito e decisão tipada (`TDecision` ≠ `string`): as ferramentas são ignoradas |
| MB0005 | error | (ampliada) dois `[Brain]` com o mesmo nome |
| MB0006 | info | (ampliada) derivada de `Brain<T>` sem `[Brain]`, abstrata ou não pública |

App (`ModBridge.Studio`) — RPC (camelCase, documentar no README do Studio):

| Método | Parâmetros | Resultado |
| --- | --- | --- |
| `ai/status` | — | `AiStatusDto` `{enabled, available, address, motorVersion, defaultModel, models:[{name, state, device, isDefault, image, json, tools, thinking, audio, video, isReady, progress, bytesVram, bytesRam, error, isOnline, provider}], gpus:[{index, name, vramTotal, vramFree}], sessions, queued, summary, motorPath, canStartMotor}` |
| `ai/online` | — | `AiOnlineStatusDto` `{supported, accepted, acceptedAt?, acceptedBy?, revokedAt?, textVersion, title, text, providers:[{id, name, hasKey, recommended}], error?}` — o aceite como o **motor** guarda (nunca lança: motor fechado/v2 = `supported: false` + `error`) |
| `ai/acceptOnline` | `{textVersion}` | `AiOnlineStatusDto` (registra no motor, origem `modbridge-studio`; texto mudou = recusa do motor) |
| `ai/revokeOnline` | — | `AiOnlineStatusDto` (revoga no motor) |
| `ai/loadModel` | `{model, device?, residency?}` | `AiStatusDto` (progresso por `ai/loadProgress`) |
| `ai/unloadModel` | `{model}` | `AiStatusDto` |
| `ai/startMotor` | — | `{started, message}` (abre o `EvMachMotorLLM.exe` do caminho configurado/detectado) |
| `ai/profiles` | — | `{defaultProfile, address, trace, profiles:[{name, model, device, preload, system, maxTokens, temperature, think, priority, imageTokens, contextTokens, fallback, timeoutMs, maxCallsPerMinute}], fromProject}` |
| `ai/saveProfiles` | mesmo formato | idem (grava a seção `ai` do manifesto do projeto aberto, preservando o resto) |
| `ai/test` | `{profile, prompt, withScreen, withContext}` | `{text, profile, model, elapsedMs, outcome, error, traceId, note, consentRequired}` (usa a sessão selecionada; sem sessão, sem print/contexto; `consentRequired` = modelo online sem o aceite) |
| `ai/trace` | `{max?}` | `AiCallDto[]` `{id, time, source, sessionId, profile, model, kind, system, context, prompt, imageCount, image /* data:image/jpeg;base64 ou null */, response, thinking, toolCalls:[{name, argumentsJson, result, executed, elapsedMs, error}], promptTokens, generatedTokens, ttftMs, elapsedMs, outcome, error, tag, provider, costUsd}` |
| `ai/clearTrace` | — | `null` |
| `run/brains` | — | `BrainInfoDto[]` |
| `run/brainControl` | `{name, action}` | `BrainInfoDto[]` |

Notificações .NET → front-end: `ai/status` (`AiStatusDto`, só quando muda), `ai/loadProgress {model, stage, progress}`,
`ai/trace {calls: AiCallDto[]}` (lotes a cada 250 ms), `run/brainCycle` (`BrainCycleInfo` em camelCase, `thinkMs`, `actMs`).

Interface:
- barra de status: item **IA** (ponto colorido + modelo ou "fechado"; clique abre o painel IA);
- painel inferior novo **IA** (ao lado de Console/Problemas/Eventos) com duas vistas: **Chamadas** (lista: hora, origem,
  perfil → modelo, resultado, ms, tokens; ao expandir: system, contexto, prompt, miniatura do print, resposta,
  ferramentas) e **Cérebros** (lista com iniciar/parar/acordar/"só registrar" e a última decisão);
- diálogo **IA e modelos** (menu e bandeja): status do motor, **modelo de IA padrão do ModBridge** (lista dos modelos do
  motor ou "Outro…"; grava `aiDefaultModel` por `settings/update`), **Modelos online** (estado do aceite, "Ler e
  aceitar…"/"Revogar", provedores com/sem chave e os recomendados como "usar como padrão"), placas (VRAM livre), modelos
  com Carregar (placa: gpu:0, gpu:1, cpu)/Descarregar — os online com selo do provedor, "dados saem do computador" e
  "Usar como padrão" —, editor de perfis (adicionar/remover/salvar no manifesto; modelo online com selo), **Testar
  perfil** (botão do aceite quando `consentRequired`);
- **aceite dos modelos online** (o motor é a fonte da verdade): escolher um modelo online (padrão do ModBridge, campo
  Modelo do perfil, "Usar como padrão") sem o aceite abre o diálogo com `title`/`text` de `ai/online` **sem mudar uma
  palavra**; "Aceitar" chama `ai/acceptOnline` com a `textVersion` mostrada; recusar desfaz a escolha. Revogar
  (`ai/revokeOnline`) também volta `aiDefaultModel` online para o padrão do motor;
- explorador: grupo **Cérebros** com ícone próprio; "Novo arquivo" oferece **Cérebro** (`fs/newFile` kind `brain`);
- galeria: grupo `ia` ("IA local", depois de Mídia) no `ExamplesService`;
- bandeja: linha `Summary` da IA na dica e item de menu "IA: …" (abre o diálogo) + "Abrir motor-llm" quando fechado e o
  caminho é conhecido;
- configurações (`studio.json`): `aiEnabled` (padrão ligado; desligado = monitor parado, nenhuma consulta),
  `motorLlmPath` (preenchido sozinho quando o processo `EvMachMotorLLM` é visto), `startMotorWithStudio` (padrão desligado),
  `aiDefaultModel` (vazio = o padrão do motor; o `AiService` aplica em `AiMotors.DefaultModel` ao abrir e a cada
  `settings/update`).

## 7. Testes

- `host/tests/ModBridge.Testing` (classlib net10.0, `FrameworkReference Microsoft.AspNetCore.App`, pacote
  `Grpc.AspNetCore.Server` na versão 2.x alinhada ao `Grpc.Net.Client` — `PackageVersion` no `Directory.Packages.props`;
  refs `ModBridge.Llm`):
  ```csharp
  namespace ModBridge.Testing;
  public sealed class FakeMotor : IAsyncDisposable
  {
      public static Task<FakeMotor> StartAsync(FakeMotorOptions? options = null);   // Kestrel em named pipe "mb-fake-motor-<guid>" (HTTP/2)
      public LlmAddress Address { get; }
      public string AddressText { get; }                 // "pipe://mb-fake-motor-..."
      public MotorLlmClient CreateClient(LlmOptions? options = null);
      public IList<FakeModel> Models { get; }            // padrão abaixo
      public Func<FakeGenerateRequest, FakeReply> Responder { get; set; }   // padrão: "ok" (ou "{}" com esquema)
      public TimeSpan ReplyDelay { get; set; }           // atraso antes do 1º token (testes de cancelamento/timeout)
      public IReadOnlyList<FakeGenerateRequest> Requests { get; }   // cópia thread-safe
      public IReadOnlyList<string> OpenSessions { get; }
      public int CancelCount { get; }
      public Task StopAsync();                           // simula o motor fechando (pedidos em curso falham)
  }
  public sealed record FakeModel(string Name, bool Image = true, bool Json = true, bool Tools = true, bool Audio = false,
      string State = "NaVram", string Device = "gpu:0", bool IsDefault = false);
  // padrão: [ FakeModel("gemma-4-E2B-it", IsDefault: true), FakeModel("Qwen3.5-0.8B", Image: false, State: "NoDisco", Device: "gpu:1") ]
  public sealed record FakeGenerateRequest(string RequestId, string Kind /* session | oneshot */, string SessionId, string Model,
      string System, IReadOnlyList<string> Texts, int ImageCount, int AudioCount, string JsonSchema, IReadOnlyList<string> ToolNames,
      int Priority, bool Replace, IReadOnlyList<(string Name, string Content)> ToolResults);
  public sealed record FakeReply(string Text, IReadOnlyList<(string Name, string ArgumentsJson)>? ToolCalls = null, string Thinking = "");
  ```
  Implementa `Canal` (Ola/BemVindo, AbrirSessao/SessaoAberta com `reaproveitar`, Adicionar/Adicionado, Gerar → Deltas +
  Fim — ou ChamadaFerramenta + Fim "ferramenta" —, Cancelar, FecharSessao, Ping/Pong, EstadoModelo ao carregar), `Gerar`,
  `Modelos`, `Carregar` (progresso → `NaVram`), `Descarregar`, `Saude`. Imagem em modelo sem `Image` e áudio em modelo sem
  `Audio` → `Erro SEM_SUPORTE_A_MIDIA`; modelo inexistente → `MODELO_INEXISTENTE`. Deve casar com o que o cliente espera
  (ler `Canal.cs`/`MotorLlmClient.cs`).
- `ModBridge.Ai.Tests` (xunit.v3 + MTP, como `ModBridge.Runtime.Tests`; refs Llm, Ai, Scripting, Testing):
  `Llm/` (cliente contra o FakeMotor), `Ai/` (perfis, pedido, reserva, votação, roteador, rastro, memória, Preview — sem
  bridge; `AiMemoryTests`: bloco `[Memória de …]`, teto, ferramentas da memória com e sem `DryRun`, resumo com o
  FakeMotor e sem motor — memória JSON numa pasta temporária; `CompanionToolsTests` (1.4): ferramentas por
  capacidade, `DryRun`, validação, apelidos em português, texto do inventário e `minerar` pedido pelo FakeMotor;
  1.5: `mudar_nome` em `DryRun` e com nome vazio/comprido; `CompanionTaskToolsTests` (1.6): as sete ferramentas por
  capacidade, `DryRun`, validação, apelidos (`NormalizeExploreTarget`, `NormalizeCraftItem`, `NormalizeFace`,
  `CompanionSkins.FromText`, `PlanksFor`, `AliasKey`) e `obter` escolhido pelo FakeMotor; `EventMemoryTests`: textos dos eventos do 1.6),
  `RealMotor/` (contra o motor real; `Assert.Skip` se o pipe `motor-llm` não existir). Refs também `ModBridge.Memory`.
- `ModBridge.IntegrationTests/Ai/` (bridge + mock + FakeMotor): contexto do jogo, ferramentas, `WithScreen` (se houver
  captura), cérebros (ciclo, pendente sem fila, cancelamento por evento, limite, reserva, dry run, hot reload descarrega),
  exemplos `ia/` (compilam; rodam contra o mock **sem** motor — `AiMotors.DefaultAddress` num pipe inexistente — e
  **com** o FakeMotor). O csproj ganha a referência ao `ModBridge.Testing`.
- `ModBridge.Runtime.Tests`: `AiStatusMonitor` contra o FakeMotor e com endereço inexistente (ganha a referência ao
  `ModBridge.Testing`).
- `ModBridge.Studio.Tests`: MB0007–MB0010, grupo `brains`, modelo `brain`.

## 8. Donos dos arquivos (para os agentes em paralelo)

| Agente | É dono de |
| --- | --- |
| A — cliente | `proto/motorllm/**`, `host/src/ModBridge.Llm/**`, `host/tests/ModBridge.Testing/**`, `host/tests/ModBridge.Ai.Tests/ModBridge.Ai.Tests.csproj` e `Llm/`, `RealMotor/`; `host/Directory.Packages.props`; uma linha de `ProjectReference` nos csproj de `IntegrationTests` e `Runtime.Tests` |
| B1 — camada de IA | `host/src/ModBridge.Ai/**`, `host/tests/ModBridge.Ai.Tests/Ai/**`, `host/tests/ModBridge.IntegrationTests/Ai/GameContext*`, `.../Ai/GameTools*` |
| B2 — scripting | `host/src/ModBridge.Scripting/**`, `host/src/ModBridge.Studio.Language/**`, `host/src/ModBridge.Host/**`, `host/tests/ModBridge.IntegrationTests/Ai/Brain*`, testes existentes de `IntegrationTests`/`Studio.Tests` afetados por pastas/modelos, `host/tests/ModBridge.Studio.Tests/Brain*` |
| C — Studio e runtime | `host/src/ModBridge.Studio/**`, `host/src/ModBridge.Runtime/**`, `host/tests/ModBridge.Runtime.Tests/Ai*` |
| D — exemplos e docs | `host/examples/ia/**`, `host/examples/LEIAME.md`, `host/tests/ModBridge.IntegrationTests/Ai/Examples*` e o teste de descoberta de exemplos, `docs/**` (menos este arquivo), `README.md` |

Ninguém edita o `ModBridge.sln` nem este arquivo: divergências vão no relatório final do agente.

## 9. Exemplos `host/examples/ia/`

Todos com a seção `ai` (perfis `visao` = `gemma-4-E2B-it` na `gpu:0` com `preload`, e `rapido` = `Qwen3.5-0.8B` na
`gpu:1` com `fallback: ["visao"]`), `LEIAME.md` (o que faz, perfis, capacidades, "sem o motor: …", "Compatível com outros
jogos: sim/não (motivo)"), rodam contra o mock sem lançar, com e sem motor.

| Exemplo | Nível | Mostra |
| --- | --- | --- |
| `01-OQueEstouVendo` | simples (visão) | ação `descrever-tela`: print + prompt + system + contexto em uma linha; resultado no log e no chat |
| `02-NpcQueConversa` | simples (NPC) | `player.chat` perto de um NPC → o NPC responde (conversa nomeada por NPC, `rapido` com reserva) |
| `03-ReacaoAoPerigo` | simples (reação) | `entity.damaged` no jogador → `DecideAsync<Reacao>` (enum Fugir/Lutar/Ignorar) e reage |
| `04-CompanheiroComCerebro` | complexo (companheiro) | `Cerebros/Lia`: `Brain` com `GameToolset.ForCompanion`, print a cada ciclo, `WakeOn` chat/interação, conversa, fallback |
| `05-ConselhoDeIAs` | complexo (ação-reação do jogador) | `Brain<Plano>` do jogador com `Vote("visao","rapido")`, ferramentas do jogador em `DryRun` até a ação `assumir-controle` |
