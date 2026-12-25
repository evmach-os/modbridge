using System.Collections.Concurrent;
using System.IO;
using ModBridge.AiFiles;
using ModBridge.Scripting;

namespace ModBridge.Studio.Services;

/// <summary>
/// Arquivos de IA dos projetos no Studio (proposta ARQUIVOS-IA §3): a geração fica no <see cref="AiFilesGenerator"/>
/// (ModBridge.AiFiles); aqui só os ganchos e o log.
/// <list type="bullet">
/// <item><description>abrir projeto (<see cref="ProjectService.OpenAsync"/>): cria se faltar, regera se a versão, o jogo, o
/// caminho do exe, a pasta ou o vínculo com um nativo mudou — e é por aí que criar, copiar exemplo, usar nativo e "tornar
/// seu" também passam (todos reabrem o projeto);</description></item>
/// <item><description>copiar exemplo: <see cref="NoteExampleCopy"/> antes de abrir (a categoria do exemplo vira o jogo);</description></item>
/// <item><description>"tornar seu": <see cref="RequestRegeneration"/> antes de abrir (força);</description></item>
/// <item><description>comando "Atualizar arquivos de IA" (<c>ai-files/update</c>): <see cref="Update"/> força;</description></item>
/// <item><description>"Abrir com IA" (<c>ai-tools/open</c>): <see cref="Ensure"/> antes de abrir a ferramenta.</description></item>
/// </list>
/// Avisos (ponteiro editado, JSON inválido...) vão para o painel Console. As pastas de exemplos e de nativos do
/// ModBridge nunca recebem os arquivos (só as cópias).
/// </summary>
internal sealed class AiFilesService
{
    private const string LogCategory = "studio";

    private readonly ConsoleSink _console;
    private readonly ConcurrentDictionary<string, string> _gameHints = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _forced = new(StringComparer.OrdinalIgnoreCase);

    public AiFilesService(ConsoleSink console)
    {
        _console = console;
    }

    /// <summary>Executável usado nas configs MCP (<c>"&lt;exe&gt;" mcp --project "&lt;pasta&gt;"</c>).</summary>
    public static string? ExePath => Environment.ProcessPath;

    /// <summary>
    /// Um exemplo foi copiado para <paramref name="targetDirectory"/>: se a categoria (<c>minecraft/...</c>) é um jogo, ela
    /// vira o jogo do projeto; a próxima abertura regera tudo.
    /// </summary>
    public void NoteExampleCopy(string targetDirectory, string exampleId)
    {
        var key = Key(targetDirectory);
        var segments = (exampleId ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 2 && GameGuide.Normalize(segments[0]) is { } game && game != GameGuide.Generic)
        {
            _gameHints[key] = game;
        }

        _forced[key] = true;
    }

    /// <summary>A próxima abertura de <paramref name="directory"/> regera os arquivos mesmo sem mudança (ex.: "tornar seu").</summary>
    public void RequestRegeneration(string directory) => _forced[Key(directory)] = true;

    /// <summary>Gancho da abertura do projeto: nunca lança (falha = aviso no Console).</summary>
    public AiFilesResult? EnsureOnOpen(ScriptProject project)
    {
        try
        {
            return Run(project, force: false, explicitRequest: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StudioDiagnostics.Write("arquivos de IA (abrir projeto)", ex);
            _console.Warn(LogCategory, $"Arquivos de IA não foram atualizados: {ex.Message}");
            return null;
        }
    }

    /// <summary>"Atualizar arquivos de IA": regera tudo (ponteiros editados continuam protegidos).</summary>
    /// <exception cref="StudioException">Não foi possível gerar.</exception>
    public AiFilesResult Update(ScriptProject project) => RunOrThrow(project, force: true);

    /// <summary>Antes de "Abrir com IA": garante os arquivos em dia (regera só se algo mudou).</summary>
    /// <exception cref="StudioException">Não foi possível gerar.</exception>
    public AiFilesResult Ensure(ScriptProject project) => RunOrThrow(project, force: false);

    private AiFilesResult RunOrThrow(ScriptProject project, bool force)
    {
        try
        {
            return Run(project, force, explicitRequest: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            StudioDiagnostics.Write("arquivos de IA", ex);
            throw new StudioException($"Não foi possível gerar os arquivos de IA: {ex.Message}");
        }
    }

    private AiFilesResult Run(ScriptProject project, bool force, bool explicitRequest)
    {
        var directory = project.Directory;
        var key = Key(directory);
        if (IsBundledProject(directory))
        {
            _gameHints.TryRemove(key, out _);
            _forced.TryRemove(key, out _);
            const string Message = "Pasta de exemplos/nativos do ModBridge: os arquivos de IA não são gravados aqui (só nas cópias).";
            if (explicitRequest)
            {
                _console.Info(LogCategory, Message);
            }

            return new AiFilesResult(AiFilesStatus.Disabled, GameGuide.Generic, GameGuide.DisplayName(GameGuide.Generic), string.Empty, [], [], [Message]);
        }

        _gameHints.TryRemove(key, out var hint);
        force |= _forced.TryRemove(key, out _);
        var result = AiFilesGenerator.Generate(AiFilesRequest.FromProject(project, ExePath, hint, force));
        Report(result, explicitRequest);
        return result;
    }

    private void Report(AiFilesResult result, bool explicitRequest)
    {
        switch (result.Status)
        {
            case AiFilesStatus.Disabled:
                if (explicitRequest)
                {
                    _console.Info(LogCategory, $"Arquivos de IA desligados neste projeto (\"{AiFilesGenerator.ManifestEnabledKey}\": false no manifesto).");
                }

                break;
            case AiFilesStatus.UpToDate:
                if (explicitRequest)
                {
                    _console.Debug(LogCategory, $"Arquivos de IA em dia (jogo: {result.GameName}).");
                }

                break;
            case AiFilesStatus.Generated:
                var count = result.Written.Count;
                _console.Info(
                    LogCategory,
                    count == 0
                        ? $"Arquivos de IA conferidos ({result.Reason}; jogo: {result.GameName}): nada mudou."
                        : $"Arquivos de IA atualizados ({result.Reason}; jogo: {result.GameName}): {count} arquivo(s) — AGENTS.md, CLAUDE.md, "
                          + ".modbridge/ai/ (guia, referência da API, jogo, receitas), skills do Claude, ponteiros, configs MCP e .claude/settings.json.");
                break;
        }

        foreach (var warning in result.Warnings)
        {
            _console.Warn(LogCategory, "Arquivos de IA: " + warning);
        }
    }

    /// <summary>A pasta é (ou está dentro de) um exemplo ou nativo do ModBridge (do app ou do repositório)?</summary>
    internal static bool IsBundledProject(string directory)
    {
        string full;
        try
        {
            full = Path.GetFullPath(directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        foreach (var name in new[] { "examples", "nativos" })
        {
            var appFolder = Path.Combine(AppContext.BaseDirectory, name);
            if (PathUtil.SamePath(appFolder, full) || PathUtil.IsInside(appFolder, full))
            {
                return true;
            }
        }

        if (PathUtil.SamePath(NativeProjects.DefaultDirectory, full) || PathUtil.IsInside(NativeProjects.DefaultDirectory, full))
        {
            return true;
        }

        // Repositório: host/examples/** e host/nativos/**.
        for (var dir = new DirectoryInfo(full); dir?.Parent is not null; dir = dir.Parent)
        {
            if ((string.Equals(dir.Name, "examples", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(dir.Name, "nativos", StringComparison.OrdinalIgnoreCase))
                && string.Equals(dir.Parent.Name, "host", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string Key(string directory)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return directory;
        }
    }
}
