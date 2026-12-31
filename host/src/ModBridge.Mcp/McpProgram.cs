using ModBridge.Runtime;
using ModBridge.Scripting;

namespace ModBridge.Mcp;

/// <summary>Argumentos de <c>mcp --project &lt;pasta&gt;</c>.</summary>
/// <param name="ProjectDirectory">Pasta do projeto (absoluta).</param>
/// <param name="Warnings">Argumentos ignorados.</param>
public sealed record McpCommandLine(string ProjectDirectory, IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// Lê <c>mcp --project &lt;pasta&gt;</c> (também <c>--project=&lt;pasta&gt;</c>). Sem <c>--project</c>: a pasta atual.
    /// Argumentos desconhecidos são ignorados (com aviso no log): o comando é um contrato com os arquivos de IA.
    /// </summary>
    /// <exception cref="ArgumentException"><c>--project</c> sem valor ou caminho inválido.</exception>
    public static McpCommandLine Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? project = null;
        var warnings = new List<string>();
        var start = args.Count > 0 && string.Equals(args[0]?.Trim(), McpProgram.Command, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        for (var i = start; i < args.Count; i++)
        {
            var arg = (args[i] ?? string.Empty).Trim();
            if (string.Equals(arg, "--project", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    throw new ArgumentException("--project precisa da pasta do projeto.");
                }

                project = args[++i];
            }
            else if (arg.StartsWith("--project=", StringComparison.OrdinalIgnoreCase))
            {
                project = arg["--project=".Length..];
            }
            else if (arg.Length > 0)
            {
                warnings.Add(arg);
            }
        }

        project = string.IsNullOrWhiteSpace(project) ? Directory.GetCurrentDirectory() : project.Trim().Trim('"');
        try
        {
            project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(project)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"Pasta do projeto inválida: {project} ({ex.Message})", ex);
        }

        return new McpCommandLine(project, warnings);
    }
}

/// <summary>
/// Ponto de entrada <c>ModBridge.exe mcp --project "&lt;pasta&gt;"</c> (e <c>ModBridge.Host mcp ...</c>): servidor MCP por
/// stdio. O stdout é exclusivo do protocolo: o <see cref="Console.Out"/> passa a apontar para o stderr; logs vão para o
/// stderr e para <c>&lt;dados&gt;/mcp.log</c>. Sem janela, sem bandeja, sem instância única: um processo por cliente.
/// Termina quando o cliente fecha o stdin.
/// </summary>
public static class McpProgram
{
    /// <summary>Primeiro argumento que liga o modo MCP.</summary>
    public const string Command = "mcp";

    /// <summary>Ajuda (vai para o stderr).</summary>
    public const string Usage = """
        Uso: ModBridge.exe mcp --project "<pasta do projeto>"

        Servidor MCP (Model Context Protocol) do ModBridge por stdio, para ferramentas de IA (Claude Code, Copilot,
        Cursor, Gemini, Codex, Grok...). Não abre janela. As ferramentas verificam, rodam (no jogo ou no jogo simulado) e
        observam o projeto: info_projeto, verificar_projeto, buscar_documentacao, listar_eventos, listar_capacidades,
        rodar_projeto, parar_projeto, ler_logs, estado_do_jogo, enviar_chat, ler_memoria, resumo_aprendizado.
        Veja docs/STUDIO.md, seção "Servidor MCP".
        """;

    /// <summary>Os argumentos pedem o modo MCP (primeiro argumento <c>mcp</c>)?</summary>
    public static bool IsMcpCommand(IReadOnlyList<string>? args) =>
        args is { Count: > 0 } && string.Equals(args[0]?.Trim(), Command, StringComparison.OrdinalIgnoreCase);

    /// <summary>Versão do ModBridge (a do assembly).</summary>
    public static string Version => typeof(McpProgram).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// Roda o servidor no stdin/stdout do processo até o cliente fechar a entrada. Devolve o código de saída (0 = ok,
    /// 1 = falha, 2 = argumentos inválidos).
    /// </summary>
    public static async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        ModBridge.Runtime.ConnectorKnowledge.Use();
        // 1. O stdout é só do protocolo: pega os streams crus agora; qualquer Console.Write perdido (de qualquer
        //    biblioteca) passa a ir para o stderr. Num WinExe isso funciona porque o cliente MCP abre o processo com
        //    stdin/stdout/stderr redirecionados (sem console nenhum).
        var stdout = Console.OpenStandardOutput();
        var stdin = Console.OpenStandardInput();
        var stderr = Console.Error;
        Console.SetOut(stderr);

        // 2. Mesma pasta de dados do app (ao lado do programa ou no ProgramData).
        ModBridgeHome.ApplyKnownLocation();
        string? logPath = null;
        try
        {
            logPath = ModBridgeHome.PathOf("mcp.log");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
        }

        using var log = new McpLog(stderr, logPath);
        McpCommandLine options;
        try
        {
            options = McpCommandLine.Parse(args);
        }
        catch (ArgumentException ex)
        {
            log.Error(ex.Message);
            try
            {
                stderr.WriteLine(Usage);
            }
            catch (IOException)
            {
            }

            return 2;
        }

        foreach (var warning in options.Warnings)
        {
            log.Warn($"argumento ignorado: {warning}");
        }

        log.Info($"servidor MCP do ModBridge {Version} (pid {Environment.ProcessId}) para {options.ProjectDirectory}.");
        if (!ScriptProject.IsProject(options.ProjectDirectory))
        {
            log.Warn($"{options.ProjectDirectory} não tem {ScriptProject.ManifestFileName}: as ferramentas vão explicar o erro.");
        }

        try
        {
            await using var server = new ModBridgeMcpServer(new McpProjectContext(options.ProjectDirectory, log));
            await server.RunAsync(stdin, stdout, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Error("falha no servidor MCP: " + ex);
            return 1;
        }

        log.Info("servidor MCP encerrado.");
        return 0;
    }
}
