using System.Text.Json.Nodes;
using ModBridge.Mcp.Rpc;

namespace ModBridge.Mcp;

/// <summary>
/// As ferramentas do servidor MCP do ModBridge (docs/propostas/ARQUIVOS-IA.md §5), com nomes, descrições (pt-BR),
/// esquemas e tempos limite. Os nomes são um contrato com os arquivos de IA dos projetos: não renomeie.
/// </summary>
public static class ModBridgeTools
{
    /// <summary>Nomes, na ordem do <c>tools/list</c>.</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "info_projeto",
        "verificar_projeto",
        "buscar_documentacao",
        "listar_eventos",
        "listar_capacidades",
        "rodar_projeto",
        "parar_projeto",
        "ler_logs",
        "estado_do_jogo",
        "enviar_chat",
        "ler_memoria",
        "resumo_aprendizado",
    ];

    internal static IReadOnlyList<McpTool> Create(McpProjectContext context, ProjectRunner runner, ProjectVerifier verifier) =>
    [
        new McpTool
        {
            Name = "info_projeto",
            Title = "Informações do projeto",
            Description =
                "Resumo do projeto do ModBridge: nome, versão do ModBridge, jogo, se usa um nativo (código só leitura), os arquivos de código por " +
                "pasta-padrão (Principal, Eventos, Acoes/Sincronas, Acoes/Assincronas, Cerebros, Reflexos, Conexoes, Compartilhado), " +
                "se está rodando agora (no Studio, em segundo plano ou por este MCP), memória, aprendizado e arquivos de IA. " +
                "Comece por aqui.",
            InputSchema = Schema(),
            Timeout = TimeSpan.FromSeconds(20),
            Handler = (_, _) => Task.Run<JsonNode>(() => ProjectInspector.Describe(context, runner)),
        },
        new McpTool
        {
            Name = "verificar_projeto",
            Title = "Verificar (compilar) o projeto",
            Description =
                "Compila o projeto sem rodar e devolve os diagnósticos do compilador C# (CSxxxx) e das regras do ModBridge (MBxxxx) " +
                "— os mesmos do painel Problemas do Studio — com local arquivo:linha:coluna e como resolver. Use depois de cada " +
                "mudança no código; ok=true quando não há erros.",
            InputSchema = Schema(
                ("incluir_avisos", Bool("Incluir avisos e informações, além dos erros.", true), false),
                ("maximo", Int("Máximo de diagnósticos devolvidos (os erros primeiro).", 50, 1, 200), false)),
            Timeout = TimeSpan.FromMinutes(3),
            Handler = async (args, ct) => await verifier.VerifyAsync(
                    args.GetBool("incluir_avisos", true),
                    args.GetInt("maximo", 50, 1, 200),
                    ct)
                .ConfigureAwait(false),
        },
        new McpTool
        {
            Name = "buscar_documentacao",
            Title = "Buscar na documentação",
            Description =
                "Busca na documentação do projeto (.modbridge/ai/: guia, referência completa da API desta versão, guia do jogo e " +
                "receitas) — ou na documentação embutida do ModBridge, se a pasta não existir — e devolve os trechos mais " +
                "relevantes com arquivo, seção e linha. Use antes de escrever código para achar tipos, métodos, eventos e exemplos " +
                "(ex.: \"ctx.Memory\", \"companion.interact\", \"ação assíncrona\").",
            InputSchema = Schema(
                ("consulta", Str("Palavras a buscar (nomes de tipos/métodos/eventos ou o assunto, em português)."), true),
                ("maximo", Int("Quantos trechos devolver.", 5, 1, 10), false)),
            Timeout = TimeSpan.FromSeconds(20),
            Handler = (args, _) =>
            {
                var query = args.RequireString("consulta");
                var max = args.GetInt("maximo", 5, 1, 10);
                return Task.Run<JsonNode>(() =>
                {
                    var local = DocumentationSearch.LoadFolder(context.AiFilesDirectory);
                    var (source, files) = local.Count > 0
                        ? (".modbridge/ai do projeto", local)
                        : ("documentação embutida do ModBridge (o projeto ainda não tem .modbridge/ai)", DocumentationSearch.Embedded);
                    var hits = DocumentationSearch.Search(files, query, max);
                    return DocumentationSearch.ToJson(source, query, hits, files.Count);
                });
            },
        },
        new McpTool
        {
            Name = "listar_eventos",
            Title = "Listar eventos",
            Description =
                "Lista os tipos de evento do catálogo (para [OnEvent(\"tipo\")] e WakeOn) com descrição, capacidade exigida, " +
                "source/target e chaves de data. Com um jogo conectado, marca os que chegam de verdade (disponivel). " +
                "filtro restringe por texto (ex.: \"companion\").",
            InputSchema = Schema(
                ("jogo", Str("Jogo (ex.: minecraft, vrchat); vazio = o conectado, se houver."), false),
                ("filtro", Str("Texto para filtrar pelo tipo ou pela descrição."), false)),
            Timeout = TimeSpan.FromSeconds(20),
            Handler = async (args, ct) => await GameTools.ListEventsAsync(context, runner, args.GetString("jogo"), args.GetString("filtro"), ct)
                .ConfigureAwait(false),
        },
        new McpTool
        {
            Name = "listar_capacidades",
            Title = "Listar capacidades",
            Description =
                "Capacidades do jogo: com um jogo conectado, as que a sessão declara (o que ele sabe fazer) e as que faltam; sem " +
                "jogo, todas as conhecidas. Confira antes de usar algo que nem todo jogo tem (ctx.Session.Capabilities.Has(...)).",
            InputSchema = Schema(("jogo", Str("Jogo (ex.: minecraft); vazio = o conectado, se houver."), false)),
            Timeout = TimeSpan.FromSeconds(20),
            Handler = async (args, ct) => await GameTools.ListCapabilitiesAsync(context, runner, args.GetString("jogo"), ct)
                .ConfigureAwait(false),
        },
        new McpTool
        {
            Name = "rodar_projeto",
            Title = "Rodar o projeto",
            Description =
                "Roda o projeto pelo tempo pedido e devolve: compilação, componentes carregados, erros de script (com " +
                "arquivo:linha), eventos vistos e o fim do log. mock=true roda no jogo simulado (bridge próprio com --mock, sem o " +
                "jogo; estado e memória numa pasta temporária); mock=false roda no jogo conectado ao bridge do ModBridge. " +
                "manter_rodando=true continua rodando depois de responder (para testar com enviar_chat/estado_do_jogo/ler_logs; " +
                "pare com parar_projeto; para sozinho em 30 min). Recusa se o projeto já estiver rodando no Studio ou em segundo " +
                "plano: nesse caso use ler_logs.",
            InputSchema = Schema(
                ("segundos", Int("Quanto tempo rodar (e observar) antes de responder.", 30, 1, 600), false),
                ("mock", Bool("true = jogo simulado (não precisa do jogo); false = jogo conectado.", false), false),
                ("manter_rodando", Bool("Continuar rodando depois de responder (até parar_projeto).", false), false),
                ("sessao", Str("Sessão de jogo (só com mock=false; vazio = a do manifesto, senão a conectada)."), false)),
            Timeout = TimeSpan.FromMinutes(12),
            ReadOnly = false,
            Handler = async (args, ct) => await runner.RunAsync(
                    new RunRequest(
                        args.GetInt("segundos", 30, 1, 600),
                        args.GetBool("mock", false),
                        args.GetBool("manter_rodando", false),
                        args.GetString("sessao")),
                    ct)
                .ConfigureAwait(false),
        },
        new McpTool
        {
            Name = "parar_projeto",
            Title = "Parar o projeto",
            Description =
                "Para a execução iniciada por este servidor MCP (rodar_projeto com manter_rodando=true) e devolve o resumo. Não " +
                "para execuções do Studio nem do segundo plano (diz como parar por lá).",
            InputSchema = Schema(),
            Timeout = TimeSpan.FromSeconds(60),
            ReadOnly = false,
            Handler = async (_, _) => await runner.StopAsync().ConfigureAwait(false),
        },
        new McpTool
        {
            Name = "ler_logs",
            Title = "Ler o log do projeto",
            Description =
                "Últimas linhas do log do projeto (.state/execucao.log): da execução atual — no Studio (F5), em segundo plano, no " +
                "ModBridge.Host ou por este MCP — ou da última que rodou. Mostra compilações, erros com pilha e o que os scripts " +
                "escrevem com ctx.Log.",
            InputSchema = Schema(("ultimas", Int("Quantas linhas (as mais recentes).", 200, 1, 1000), false)),
            Timeout = TimeSpan.FromSeconds(15),
            Handler = (args, _) =>
            {
                var lines = args.GetInt("ultimas", 200, 1, 1000);
                return Task.Run<JsonNode>(() => ProjectInspector.ReadLogs(context, runner, lines));
            },
        },
        new McpTool
        {
            Name = "estado_do_jogo",
            Title = "Estado do jogo",
            Description =
                "Foto do jogo agora: sessão, jogador (posição, vida, mãos, fome), outros jogadores, entidades perto (até 15, no " +
                "raio) e parceiros/companheiros (dono, vida, alvo). Usa a execução deste MCP se houver (inclusive o jogo " +
                "simulado), senão o jogo conectado ao bridge.",
            InputSchema = Schema(("raio", Int("Raio da busca de entidades perto do jogador.", 24, 4, 128), false)),
            Timeout = TimeSpan.FromSeconds(20),
            Handler = async (args, ct) => await GameTools.GameStateAsync(context, runner, args.GetInt("raio", 24, 4, 128), ct)
                .ConfigureAwait(false),
        },
        new McpTool
        {
            Name = "enviar_chat",
            Title = "Enviar chat como o jogador",
            Description =
                "Manda uma mensagem no chat como o jogador (se o jogo tiver a capacidade player.chat) — para testar comandos do " +
                "projeto como !seguir — e devolve as linhas que o log do projeto ganhou nos segundos seguintes. Comandos do jogo " +
                "(começando com /) não são enviados. O projeto precisa estar rodando para reagir.",
            InputSchema = Schema(
                ("texto", Str("A mensagem (ex.: \"!seguir\")."), true),
                ("esperar_segundos", Int("Quanto esperar pela reação antes de ler o log.", 3, 0, 20), false)),
            Timeout = TimeSpan.FromSeconds(45),
            ReadOnly = false,
            Handler = async (args, ct) => await GameTools.SendChatAsync(
                    context,
                    runner,
                    args.RequireString("texto"),
                    args.GetInt("esperar_segundos", 3, 0, 20),
                    ct)
                .ConfigureAwait(false),
        },
        new McpTool
        {
            Name = "ler_memoria",
            Title = "Ler a memória dos personagens",
            Description =
                "Lê, sem mudar nada, a memória dos personagens do projeto (a do painel Memória do Studio). Sem personagem: a " +
                "lista (nome, mundo, quantos fatos/episódios/relações). Com personagem: resumo, fatos, últimos episódios e " +
                "relações (afinidade).",
            InputSchema = Schema(
                ("personagem", Str("Nome do personagem (vazio = listar todos)."), false),
                ("mundo", Str("Mundo (vazio = a global, senão a mais recente)."), false)),
            Timeout = TimeSpan.FromSeconds(20),
            Handler = async (args, ct) =>
            {
                var project = context.LoadProject();
                return await MemoryReader.ReadAsync(project, args.GetString("personagem"), args.GetString("mundo"), ct).ConfigureAwait(false);
            },
        },
        new McpTool
        {
            Name = "resumo_aprendizado",
            Title = "Resumo do aprendizado",
            Description =
                "Lê, sem mudar nada, o que os reflexos ([Reflex]) aprenderam: decisões, estatísticas e os pesos mais fortes " +
                "(característica → ação). Com reflexo, também o viés por ação, a definição e as últimas decisões.",
            InputSchema = Schema(
                ("reflexo", Str("Nome do reflexo (vazio = todos, resumidos)."), false),
                ("maximo_pesos", Int("Quantos pesos mais fortes mostrar.", 12, 1, 50), false)),
            Timeout = TimeSpan.FromSeconds(20),
            Handler = (args, _) =>
            {
                var reflex = args.GetString("reflexo");
                var max = args.GetInt("maximo_pesos", 12, 1, 50);
                return Task.Run<JsonNode>(() =>
                {
                    var project = context.LoadProject();
                    return LearningReader.Summarize(project.StateDirectory, reflex, max);
                });
            },
        },
    ];

    /// <summary>Instruções para a IA (vão na resposta do <c>initialize</c>).</summary>
    internal static string Instructions(McpProjectContext context)
    {
        string name;
        try
        {
            name = context.LoadProject().Manifest.Name;
        }
        catch (McpToolException)
        {
            name = Path.GetFileName(context.ProjectDirectory);
        }

        return $"Servidor do ModBridge para o projeto \"{name}\" ({context.ProjectDirectory}). Ciclo: info_projeto → " +
               "buscar_documentacao (API e receitas desta versão) → editar o código → verificar_projeto até ok=true → " +
               "rodar_projeto(mock=true) → com o jogo aberto, rodar_projeto(mock=false) (ou manter_rodando=true + enviar_chat/" +
               "estado_do_jogo/ler_logs + parar_projeto). Se o projeto já estiver rodando no Studio ou em segundo plano, não rode " +
               "de novo: use ler_logs. As regras do projeto estão no AGENTS.md.";
    }

    // ------------------------------------------------------------------ esquemas

    private static JsonObject Schema(params (string Name, JsonObject Property, bool Required)[] properties)
    {
        var props = new JsonObject();
        var required = new JsonArray();
        foreach (var (name, property, isRequired) in properties)
        {
            props[name] = property;
            if (isRequired)
            {
                required.Add(name);
            }
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
        };
        if (required.Count > 0)
        {
            schema["required"] = required;
        }

        return schema;
    }

    private static JsonObject Str(string description) => new()
    {
        ["type"] = "string",
        ["description"] = description,
    };

    private static JsonObject Int(string description, int defaultValue, int min, int max) => new()
    {
        ["type"] = "integer",
        ["description"] = description,
        ["default"] = defaultValue,
        ["minimum"] = min,
        ["maximum"] = max,
    };

    private static JsonObject Bool(string description, bool defaultValue) => new()
    {
        ["type"] = "boolean",
        ["description"] = description,
        ["default"] = defaultValue,
    };
}

/// <summary>O servidor MCP do ModBridge para um projeto: as ferramentas + o protocolo + a execução do projeto.</summary>
public sealed class ModBridgeMcpServer : IAsyncDisposable
{
    private readonly ProjectRunner _runner;
    private readonly ProjectVerifier _verifier;

    /// <summary>Cria o servidor (nada roda até <see cref="RunAsync"/> ou <see cref="McpServer.HandleMessageAsync"/>).</summary>
    public ModBridgeMcpServer(McpProjectContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Context = context;
        _runner = new ProjectRunner(context);
        _verifier = new ProjectVerifier(context);
        Protocol = new McpServer(
            new McpServerInfo("modbridge", "ModBridge", McpProgram.Version, ModBridgeTools.Instructions(context)),
            ModBridgeTools.Create(context, _runner, _verifier),
            context.Log.Info);
    }

    /// <summary>O projeto atendido.</summary>
    public McpProjectContext Context { get; }

    /// <summary>A camada de protocolo (JSON-RPC).</summary>
    public McpServer Protocol { get; }

    /// <summary>Atende pelo par de streams até a entrada fechar.</summary>
    public Task RunAsync(Stream input, Stream output, CancellationToken ct = default) => Protocol.RunAsync(input, output, ct);

    /// <summary>Para a execução do projeto feita pelo MCP (se houver) e solta o serviço de linguagem.</summary>
    public async ValueTask DisposeAsync()
    {
        await _runner.DisposeAsync().ConfigureAwait(false);
        _verifier.Dispose();
    }
}
