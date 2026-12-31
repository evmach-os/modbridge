using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace ModBridge.Scripting;

/// <summary>
/// Modelos de arquivo para novos arquivos do projeto (STUDIO-CONTRACTS §5). O Studio e os testes usam os mesmos.
/// O código gerado compila com os usings padrão (<see cref="ScriptCompiler.DefaultUsings"/>).
/// </summary>
public static partial class ProjectTemplates
{
    /// <summary>Ação principal (<c>Principal/</c>).</summary>
    public const string Main = "main";

    /// <summary>Ação de evento (<c>Eventos/&lt;tipo&gt;/</c>).</summary>
    public const string Event = "event";

    /// <summary>Ação síncrona (<c>Acoes/Sincronas/</c>).</summary>
    public const string SyncAction = "sync-action";

    /// <summary>Ação assíncrona (<c>Acoes/Assincronas/</c>).</summary>
    public const string AsyncAction = "async-action";

    /// <summary>Cérebro de IA (<c>Cerebros/</c>).</summary>
    public const string Brain = "brain";

    /// <summary>Reflexo — aprendizado, nível 1 (<c>Reflexos/</c>).</summary>
    public const string Reflex = "reflex";

    /// <summary>Conexão (<c>Conexoes/</c>).</summary>
    public const string Connection = "connection";

    /// <summary>Compartilhado (<c>Compartilhado/</c>).</summary>
    public const string Shared = "shared";

    /// <summary>Tipos de modelo aceitos por <see cref="Create(string, string, string?)"/>.</summary>
    public static IReadOnlyList<string> Kinds { get; } = [Main, Event, SyncAction, AsyncAction, Brain, Reflex, Connection, Shared];

    /// <summary>
    /// Texto inicial de um arquivo novo.
    /// </summary>
    /// <param name="kind"><c>main</c> | <c>event</c> | <c>sync-action</c> | <c>async-action</c> | <c>brain</c> | <c>connection</c> | <c>shared</c>.</param>
    /// <param name="className">Nome da classe (identificador C# válido; precisa ser único no projeto).</param>
    /// <param name="eventType">Para <c>event</c>: tipo ou curinga (padrão <c>"*"</c>).</param>
    /// <exception cref="ArgumentException">Tipo de modelo desconhecido ou nome de classe inválido.</exception>
    public static string Create(string kind, string className, string? eventType = null) => Create(kind, className, eventType, ProjectLanguages.CSharp);

    /// <summary>Como o outro, na linguagem do projeto (<see cref="ProjectLanguages"/>).</summary>
    /// <exception cref="ArgumentException">Tipo de modelo desconhecido ou nome inválido.</exception>
    public static string Create(string kind, string className, string? eventType, string language)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (!IsValidClassName(className))
        {
            throw new ArgumentException($"'{className}' não é um nome válido (letras, números e _, sem começar com número nem usar palavra reservada).", nameof(className));
        }

        var text = language != ProjectLanguages.CSharp ? ScriptTemplate(kind, className, eventType, language == ProjectLanguages.Lua) : kind switch
        {
            Main => MainTemplate(className),
            Event => EventTemplate(className, string.IsNullOrWhiteSpace(eventType) ? "*" : eventType.Trim()),
            SyncAction => SyncActionTemplate(className, ToActionName(className)),
            AsyncAction => AsyncActionTemplate(className, ToActionName(className)),
            Brain => BrainTemplate(className, ToActionName(className)),
            Reflex => ReflexTemplate(className, ToActionName(className)),
            Connection => ConnectionTemplate(className),
            Shared => SharedTemplate(className),
            _ => throw new ArgumentException(
                $"Tipo de modelo desconhecido: '{kind}'. Use: {string.Join(", ", Kinds)}.",
                nameof(kind)),
        };

        // Modelos são escritos com \n; o arquivo segue o fim de linha do sistema.
        return text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", Environment.NewLine, StringComparison.Ordinal);
    }

    /// <summary>
    /// Pasta (relativa ao projeto, separador <c>/</c>) onde o Studio cria um arquivo do tipo. Para <c>event</c>,
    /// <c>Eventos/&lt;tipo&gt;</c>, com <c>*</c> trocado por <c>todos</c> (<see cref="ScriptProject.EventFolderName"/>).
    /// </summary>
    /// <exception cref="ArgumentException">Tipo de modelo desconhecido.</exception>
    public static string FolderFor(string kind, string? eventType = null) => kind switch
    {
        Main => "Principal",
        Event => "Eventos/" + ScriptProject.EventFolderName(string.IsNullOrWhiteSpace(eventType) ? "*" : eventType),
        SyncAction => "Acoes/Sincronas",
        AsyncAction => "Acoes/Assincronas",
        Brain => "Cerebros",
        Reflex => "Reflexos",
        Connection => "Conexoes",
        Shared => "Compartilhado",
        _ => throw new ArgumentException($"Tipo de modelo desconhecido: '{kind}'.", nameof(kind)),
    };

    /// <summary>
    /// Nome de ação sugerido a partir do nome da classe: <c>AcenderLuzes</c> → <c>acender-luzes</c>.
    /// </summary>
    public static string ToActionName(string className)
    {
        ArgumentNullException.ThrowIfNull(className);
        var sb = new StringBuilder(className.Length + 4);
        for (var i = 0; i < className.Length; i++)
        {
            var ch = className[i];
            if (ch == '_')
            {
                if (sb.Length > 0 && sb[^1] != '-')
                {
                    sb.Append('-');
                }

                continue;
            }

            if (char.IsUpper(ch))
            {
                var previousIsLowerOrDigit = i > 0 && (char.IsLower(className[i - 1]) || char.IsDigit(className[i - 1]));
                var nextIsLower = i + 1 < className.Length && char.IsLower(className[i + 1]);
                var previousIsUpper = i > 0 && char.IsUpper(className[i - 1]);
                if (sb.Length > 0 && sb[^1] != '-' && (previousIsLowerOrDigit || (previousIsUpper && nextIsLower)))
                {
                    sb.Append('-');
                }

                sb.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                sb.Append(ch);
            }
        }

        var name = sb.ToString().Trim('-');
        return name.Length == 0 ? "acao" : name;
    }

    /// <summary>É um identificador C# válido para nome de classe (não palavra-chave)?</summary>
    public static bool IsValidClassName(string? className) =>
        !string.IsNullOrWhiteSpace(className)
        && SyntaxFacts.IsValidIdentifier(className)
        && SyntaxFacts.GetKeywordKind(className) == SyntaxKind.None
        // "dynamic" não é SyntaxKind (é só um nome especial para o compilador): conferido à parte.
        && !string.Equals(className, "dynamic", StringComparison.Ordinal)
        && SyntaxFacts.GetContextualKeywordKind(className) is not (SyntaxKind.VarKeyword
            or SyntaxKind.RecordKeyword or SyntaxKind.FileKeyword or SyntaxKind.ScopedKeyword or SyntaxKind.RequiredKeyword);

    // ------------------------------------------------------------------ modelos

    private static string MainTemplate(string name) => $$"""
        // {{name}} — ação principal.
        //
        // Roda enquanto o projeto estiver ativo:
        // - OnStart: ao carregar (e de novo a cada hot reload, quando você salva um arquivo);
        // - OnTick: a cada tick (padrão 50 ms; ajuste "tickMs" no modbridge.project.json);
        // - OnEvent: para cada evento da sessão (prefira ações de evento na pasta Eventos/);
        // - OnStop: antes de descarregar (ctx.StopReason diz se é recarga ou parada).
        // Campos são perdidos a cada recarga: o que precisa sobreviver vai em ctx.State.

        public sealed class {{name}} : ModScript
        {
            public override Task OnStart(ScriptContext ctx)
            {
                var starts = ctx.State.Increment("inicios");
                ctx.Log.Info($"{{name}} iniciado (versão {ctx.Version}, início nº {starts}) na sessão {ctx.Session.Id}.");
                return Task.CompletedTask;
            }

            // Descomente para fazer algo periodicamente:
            //
            // public override Task OnTick(ScriptContext ctx)
            // {
            //     if (ctx.Time.Every("aviso", TimeSpan.FromSeconds(5)))
            //     {
            //         ctx.Log.Info($"tick {ctx.Time.TickCount}");
            //     }
            //
            //     return Task.CompletedTask;
            // }
        }

        """;

    private static string EventTemplate(string name, string eventType)
    {
        var info = eventType.Contains('*', StringComparison.Ordinal) ? null : EventCatalog.Find(eventType);
        var about = new StringBuilder();
        if (info is not null)
        {
            about.Append("// ").Append(info.Description).Append('\n');
            if (info.Capability is not null)
            {
                about.Append("// Capacidade da sessão: ").Append(info.Capability).Append('\n');
            }

            if (info.Source.Length > 0)
            {
                about.Append("// e.SourceId: ").Append(info.Source).Append('\n');
            }

            if (info.Target.Length > 0)
            {
                about.Append("// e.TargetId: ").Append(info.Target).Append('\n');
            }

            if (info.DataKeys.Count > 0)
            {
                about.Append("// Dados (e.GetString/GetDouble/GetBool/GetVec3): ")
                    .Append(string.Join(", ", info.DataKeys)).Append('\n');
            }

            if (info.Payload is not null)
            {
                about.Append("// Payload: e.").Append(info.Payload == "entity" ? "Entity" : "Perception").Append('\n');
            }

            if (string.Equals(info.Type, ModBridge.Sdk.EventTypes.EntityParametersChanged, StringComparison.Ordinal))
            {
                about.Append("// Parâmetros que mudaram: e.ChangedParameters (nome → valor) ou e.GetChangedParameter(\"nome\", padrao).\n");
            }
        }
        else if (eventType == "*")
        {
            about.Append("// Recebe todos os eventos da sessão (use e.Type ou e.Is(\"entity.*\") para filtrar).\n");
        }
        else
        {
            about.Append("// Recebe os eventos cujo tipo casa com \"").Append(eventType).Append("\".\n");
        }

        return $$"""
            // {{name}} — ação de evento "{{eventType}}".
            //
            {{about}}//
            // O host chama HandleAsync um evento de cada vez (fila própria desta classe). Use
            // [OnEvent("tipo", EntityId = "id")] para receber só eventos de uma entidade.

            [OnEvent("{{eventType}}")]
            public sealed class {{name}} : IEventHandler
            {
                public Task HandleAsync(ScriptContext ctx, GameEvent e)
                {
                    ctx.Log.Info($"{e.Type}: origem={e.SourceId} alvo={e.TargetId}");
                    return Task.CompletedTask;
                }
            }

            """;
    }

    private static string SyncActionTemplate(string name, string actionName) => $$"""
        // {{name}} — ação síncrona "{{actionName}}".
        //
        // Chame de qualquer script/handler com ctx.Actions.Run("{{actionName}}") (ou pelo botão "Executar ação"
        // do Studio). Roda inteira dentro do tick de quem chamou: nada de await, .Result ou .Wait() aqui.
        // Chamadas ao jogo são disparadas com ctx.Fire(...): não esperam a resposta e erros vão para o log.

        [Action("{{actionName}}", Description = "Descreva aqui o que a ação faz.")]
        public sealed class {{name}} : ISyncAction
        {
            public void Run(ScriptContext ctx, ActionArgs args)
            {
                var message = args.Get("mensagem", "olá");
                var runs = ctx.State.Increment("execucoes");
                ctx.Log.Info($"{{actionName}} (execução nº {runs}): {message}");

                // Exemplo de chamada ao jogo sem esperar:
                // if (ctx.Session.Capabilities.Has(CapabilityNames.PlayerChat))
                // {
                //     ctx.Fire(() => ctx.Session.Player.ChatAsync(message), "chat");
                // }
            }
        }

        """;

    private static string AsyncActionTemplate(string name, string actionName) => $$"""
        // {{name}} — ação assíncrona "{{actionName}}".
        //
        // Chame com ctx.Actions.Run("{{actionName}}") (começa em segundo plano) ou
        // await ctx.Actions.RunAsync("{{actionName}}") (espera terminar). Pode esperar o jogo e durar vários
        // ticks. Passe o ct adiante: ele é cancelado ao parar/recarregar o projeto ou por Actions.Cancel(...).
        // Concurrency: Replace (padrão) cancela a execução anterior; Queue enfileira; Parallel roda junto;
        // Skip ignora a chamada se já estiver rodando.

        [Action("{{actionName}}", Description = "Descreva aqui o que a ação faz.", Concurrency = ActionConcurrency.Replace)]
        public sealed class {{name}} : IAsyncAction
        {
            public async Task RunAsync(ScriptContext ctx, ActionArgs args, CancellationToken ct)
            {
                var steps = args.Get("passos", 3);
                for (var i = 1; i <= steps; i++)
                {
                    ctx.Log.Info($"{{actionName}}: passo {i} de {steps}");
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                }

                ctx.Log.Info("{{actionName}}: concluída.");
            }
        }

        """;

    private static string BrainTemplate(string name, string brainName) => $$"""
        // {{name}} — cérebro "{{brainName}}" (IA local, motor-llm).
        //
        // A cada ciclo (EveryMs, um evento de WakeOn ou ctx.Brains.Wake("{{brainName}}")): Perceive monta o que a IA
        // vê (contexto do jogo, print, notas), a IA do perfil decide (JSON no formato de Decisao) e ActAsync age.
        // Sem o motor-llm aberto, sobrescreva Fallback para decidir sem IA (senão o ciclo não age).
        // Perfis de IA: seção "ai" do modbridge.project.json ([Brain("{{brainName}}", Profile = "visao")]).

        /// <summary>Cérebro: a cada ciclo percebe o jogo, pede uma decisão à IA local e age.</summary>
        [Brain("{{brainName}}", EveryMs = 3000, WakeOn = ["player.chat"])]
        public sealed class {{name}} : Brain<{{name}}.Decisao>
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

        """;

    private static string ReflexTemplate(string name, string reflexName) => $$"""
        // {{name}} — reflexo "{{reflexName}}" (aprendizado, nível 1: age a cada tique, com ou sem IA).
        //
        // Configure declara tudo e o motor do aprendizado faz o resto: a percepção (o que ler do jogo e as
        // características), as ações, os impactos (o que é bom ou ruim), o bom senso inicial e as travas. Ele aprende
        // pesos por característica × ação com as recompensas que chegam depois de cada decisão (crédito causal). O que
        // aprendeu fica em .state/aprendizado/{{reflexName}}/ e aparece no Studio, painel "Aprendizado".
        // Para o parceiro, prefira o pacote pronto (CompanionReflex / CompanionLearning).

        [Reflex("{{reflexName}}", TickMs = 150)]
        public sealed class {{name}} : ReflexBrain<{{name}}.Sentido>
        {
            /// <summary>O que o reflexo lê do jogo a cada tique.</summary>
            public sealed class Sentido
            {
                public string? MeuId { get; init; }

                public string? Ameaca { get; init; }

                public string? AmeacaId { get; init; }

                public double? Distancia { get; init; }

                public double Vida { get; init; } = 1;
            }

            protected override void Configure(ReflexBuilder<Sentido> r, ScriptContext ctx)
            {
                // Percepção: leia o jogo aqui (nulo = nada a perceber agora).
                r.Perception(Perception<Sentido>.Create((c, ct) => Task.FromResult<Sentido?>(null)));
                r.Subject(s => s.MeuId);
                r.Category("ameaca", s => s.Ameaca, "ameaça");
                r.Buckets("distancia", s => s.Distancia, [0, 2, 4, 8, 16], "distância", "blocos");
                r.Buckets("vida", s => s.Vida * 100, [0, 30, 60, 100], "minha vida", "%");
                r.Entities(s => [s.AmeacaId]);
                r.Critical(s => s.Vida < 0.3);

                // Ações ("nada" existe sempre). Run só dispara o comando e volta.
                r.Action("recuar", "afasta-se da ameaça")
                    .When(s => s.Ameaca is not null)
                    .Target(s => s.AmeacaId)
                    .Run((c, s, ct) =>
                    {
                        c.Log.Info("recuar");
                        return Task.CompletedTask;
                    });
                r.Action("atacar", "ataca a ameaça")
                    .When(s => s.Ameaca is not null && s.Distancia < 3)
                    .Target(s => s.AmeacaId)
                    .Cooldown(TimeSpan.FromMilliseconds(600))
                    .Run((c, s, ct) =>
                    {
                        c.Log.Info("atacar");
                        return Task.CompletedTask;
                    });

                // Impactos (recompensa: + é bom, − é ruim). Onde a vida é em corações, 1 coração = 2 pontos de dano.
                r.Impact("levei_dano", "eu levo dano").On(EventTypes.EntityDamaged).Victim(Who.Self).PerAmount(-0.5);

                // Bom senso inicial e travas.
                r.Prior("ameaca=creeper", "recuar", 2);
                r.Forbid("atacar").When(s => s.Vida < 0.1).Because("vida muito baixa");
            }
        }

        """;

    private static string ConnectionTemplate(string name) => $$"""
        // {{name}} — conexão com o jogo.
        //
        // OnConnectedAsync: o projeto começou com o jogo conectado (também após cada hot reload e quando o jogo
        // reconecta). Bom lugar para preparar o mundo: achar o jogador, criar um companheiro, iniciar ações.
        // OnDisconnectedAsync: a versão está parando ou a sessão caiu. reason: "reload", "shutdown" ou
        // "session-closed" (ver DisconnectReasons). As ações do projeto já foram canceladas aqui.

        public sealed class {{name}} : IConnectionHandler
        {
            public Task OnConnectedAsync(ScriptContext ctx)
            {
                var session = ctx.Session;
                ctx.Log.Info($"conectado a {session.Id} ({session.Game} {session.GameVersion}); capacidades: {session.Capabilities}");
                return Task.CompletedTask;
            }

            public Task OnDisconnectedAsync(ScriptContext ctx, string reason)
            {
                ctx.Log.Info($"desconectado ({reason}).");
                return Task.CompletedTask;
            }
        }

        """;

    private static string SharedTemplate(string name) => $$"""
        // {{name}} — código compartilhado.
        //
        // Tudo do projeto é compilado junto: o que estiver aqui pode ser usado pelas ações principais, de evento,
        // síncronas, assíncronas e de conexão. Campos estáticos valem para a versão carregada (zeram a cada hot
        // reload); para guardar algo entre recargas, use ctx.State no componente dono do dado.

        public static class {{name}}
        {
            // Exemplo:
            // public static double Distance(Vec3 a, Vec3 b) => a.DistanceTo(b);
        }

        """;
}
