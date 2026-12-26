using System.Diagnostics;
using System.Text.Json.Nodes;
using ModBridge.Scripting;
using ModBridge.Studio.Language;

namespace ModBridge.Mcp;

/// <summary>
/// <c>verificar_projeto</c>: os mesmos diagnósticos do painel Problemas do Studio (compilador C# + regras MB), sem rodar
/// nada. O serviço de linguagem (Roslyn) é criado uma vez por servidor e reaproveitado; uma verificação por vez.
/// </summary>
internal sealed class ProjectVerifier : IDisposable
{
    private readonly McpProjectContext _context;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LanguageService? _language;

    public ProjectVerifier(McpProjectContext context)
    {
        _context = context;
    }

    public async Task<JsonObject> VerifyAsync(bool includeWarnings, int max, CancellationToken ct)
    {
        var project = _context.LoadProject();
        var sourceRoot = project.SourceDirectory;
        var nativeRoot = project.IsLinked ? sourceRoot : null;
        var sw = Stopwatch.StartNew();

        var items = new List<(int Rank, string File, int Line, int Column, JsonObject Json)>();
        if (project.NativeError is { } nativeError)
        {
            items.Add((0, ScriptProject.ManifestFileName, 1, 1, Diagnostic(
                "erro",
                "MB0020",
                $"{ScriptProject.ManifestFileName}:1:1",
                nativeError)));
        }

        IReadOnlyList<DiagnosticInfo> found;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            found = await Task.Run(
                    async () =>
                    {
                        _language ??= new LanguageService(new LanguageServiceOptions { CompletionEnabled = false });
                        _language.OpenProject(sourceRoot);
                        return await _language.GetProjectDiagnosticsAsync(ct).ConfigureAwait(false);
                    },
                    ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        foreach (var d in found)
        {
            var (rank, severity) = d.Severity switch
            {
                "error" => (0, "erro"),
                "warning" => (1, "aviso"),
                "info" => (2, "informação"),
                _ => (3, "dica"),
            };
            if (rank >= 3 || (!includeWarnings && rank > 0))
            {
                continue;
            }

            var file = _context.Relative(d.File, nativeRoot, "(nativo) ");
            var where = string.IsNullOrEmpty(file) ? "(projeto)" : $"{file}:{d.StartLine}:{d.StartColumn}";
            items.Add((rank, file, d.StartLine, d.StartColumn, Diagnostic(severity, d.Id, where, d.Message)));
        }

        var errors = items.Count(i => i.Rank == 0);
        var warnings = items.Count(i => i.Rank == 1);
        var infos = items.Count(i => i.Rank == 2);
        var ordered = items
            .OrderBy(i => i.Rank)
            .ThenBy(i => i.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Line)
            .ThenBy(i => i.Column)
            .ToList();

        var list = new JsonArray();
        foreach (var item in ordered.Take(max))
        {
            list.Add(item.Json);
        }

        var fileCount = project.GetSourceFiles().Count;
        var result = new JsonObject
        {
            ["ok"] = errors == 0,
            ["resumo"] = errors == 0
                ? warnings == 0 ? "Sem erros nem avisos: o projeto compila." : $"Compila, com {warnings} aviso(s)."
                : $"{errors} erro(s) e {warnings} aviso(s): o projeto não roda até corrigir os erros.",
            ["erros"] = errors,
            ["avisos"] = warnings,
            ["informacoes"] = infos,
            ["arquivosCs"] = fileCount,
            ["duracaoMs"] = (long)sw.Elapsed.TotalMilliseconds,
            ["diagnosticos"] = list,
        };
        if (ordered.Count > max)
        {
            result["omitidos"] = ordered.Count - max;
        }

        if (project.IsLinked)
        {
            result["nativo"] = $"O código é do nativo '{project.NativeRef}' (só leitura): para mudar, torne o projeto seu no Studio.";
        }

        result["proximoPasso"] = fileCount == 0
            ? "O projeto não tem código: crie um arquivo em Principal/ (em C#, classe : ModScript — veja buscar_documentacao(\"ModScript\"); em Lua ou TypeScript, veja .modbridge/types)."
            : errors > 0
                ? "Corrija os erros (local = arquivo:linha:coluna) e rode verificar_projeto de novo."
                : "Rode rodar_projeto com mock=true para testar sem o jogo; depois, com o jogo aberto, mock=false.";
        return result;
    }

    public void Dispose()
    {
        _language?.Dispose();
        _language = null;
    }

    /// <summary>Um diagnóstico no formato das ferramentas (gravidade, código, local, mensagem, como resolver).</summary>
    public static JsonObject Diagnostic(string severity, string id, string where, string message) => new()
    {
        ["gravidade"] = severity,
        ["codigo"] = id,
        ["local"] = where,
        ["mensagem"] = message,
        ["comoResolver"] = DiagnosticHints.ForOrGeneric(id, severity == "erro"),
    };

    /// <summary>Diagnóstico de compilação/carga do <see cref="ProjectHost"/> no formato das ferramentas.</summary>
    public static JsonObject FromScript(McpProjectContext context, ScriptDiagnostic d, string? nativeRoot)
    {
        var severity = d.Severity switch
        {
            ScriptDiagnosticSeverity.Error => "erro",
            ScriptDiagnosticSeverity.Warning => "aviso",
            _ => "informação",
        };
        var file = context.Relative(d.FilePath, nativeRoot, "(nativo) ");
        var where = string.IsNullOrEmpty(file) ? "(projeto)" : $"{file}:{d.Line}:{d.Column}";
        return Diagnostic(severity, d.Id, where, d.Message);
    }
}
