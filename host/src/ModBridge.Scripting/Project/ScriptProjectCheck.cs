using ModBridge.Ai;
using ModBridge.Scripting.Lang;

namespace ModBridge.Scripting;

/// <summary>Confere um projeto em Lua ou TypeScript sem rodar: sintaxe, componentes e nomes (Studio, criação por conversa e MCP).</summary>
public static class ScriptProjectCheck
{
    /// <summary>
    /// Os mesmos diagnósticos que o projeto teria ao carregar. O motor lê as declarações de cada arquivo; nenhuma função do
    /// script é chamada e o jogo não é tocado.
    /// </summary>
    /// <param name="project">O projeto (dá a linguagem e a pasta).</param>
    /// <param name="files">Caminho absoluto → texto, como está no editor.</param>
    public static IReadOnlyList<ScriptDiagnostic> Check(ScriptProject project, IReadOnlyDictionary<string, string> files)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(files);
        if (ProjectLanguages.Problem(project) is { } problem)
        {
            return [new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "MB0021", problem, project.ManifestPath, 1, 1)];
        }

        var language = project.Language;
        var extensions = ProjectLanguages.Extensions(language);
        var sources = files.Where(f => ProjectLanguages.IsSource(f.Key, extensions))
            .OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
            .Select(f => new ScriptSourceFile(f.Key, f.Value)).ToList();
        if (language == ProjectLanguages.CSharp || sources.Count == 0)
        {
            return [];
        }

        var found = new List<ScriptDiagnostic>();
        using var scripts = LangProject.Load(language, project.SourceDirectory, sources, new Quiet(), () => null, found);
        if (scripts is not null)
        {
            var errors = 0;
            ProjectHost.CheckDuplicates(scripts.Plans, found, ref errors);
            foreach (var plan in scripts.Plans)
            {
                CheckPlace(project, plan, (id, message) => found.Add(new ScriptDiagnostic(ScriptDiagnosticSeverity.Warning, id, message, plan.File, 1, 1)));
            }
        }

        return found;
    }

    /// <summary>As regras de pasta e de perfil do C# (MB0001, MB0003, MB0007, MB0008).</summary>
    private static void CheckPlace(ScriptProject project, ComponentPlan plan, Action<string, string> report)
    {
        var parts = plan.Key.Split('/');
        if (parts.Length > 2 && Is(parts[0], "Eventos"))
        {
            var expected = ScriptProject.EventTypeFromFolder(parts[1]);
            if (!plan.IsHandler)
            {
                report("MB0001", $"{plan.Key}: está na pasta de \"{expected}\", mas não tem event = \"{expected}\"");
            }
            else if (!plan.Patterns.Any(p => Is(p.Pattern, expected)))
            {
                report("MB0001", $"{plan.Key}: está na pasta de \"{expected}\", mas reage a {string.Join(", ", plan.Patterns.Select(p => $"\"{p.Pattern}\""))}");
            }
        }

        if (plan.ActionName is not null)
        {
            var folder = plan.IsSyncAction ? "Sincronas" : "Assincronas";
            if (parts.Length < 3 || !Is(parts[0], "Acoes") || !Is(parts[1], folder))
            {
                report("MB0003", $"{plan.Key}: ação {(plan.IsSyncAction ? "síncrona" : "assíncrona")} fora de Acoes/{folder}/");
            }
        }

        if ((plan.Brain is not null && !Is(parts[0], "Cerebros")) || (plan.Reflex is not null && !Is(parts[0], "Reflexos")))
        {
            report("MB0007", plan.Brain is not null ? $"{plan.Key}: cérebro fora de Cerebros/" : $"{plan.Key}: reflexo fora de Reflexos/");
        }

        var profiles = project.Manifest.Ai.Profiles;
        if (plan.Brain?.Profile is { } profile && !Is(profile, AiSettings.DefaultProfileName) && !profiles.Keys.Any(k => Is(k, profile)))
        {
            report("MB0008", $"{plan.Key}: perfil de IA desconhecido \"{profile}\" (perfis do manifesto: {string.Join(", ", profiles.Keys.Order(StringComparer.OrdinalIgnoreCase))})");
        }

        static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Quiet : IScriptLog
    {
        public void Write(ScriptLogLevel level, string message)
        {
        }

        public IScriptLog ForCategory(string category) => this;
    }
}

/// <summary>A API do ModBridge descrita para editores de Lua e TypeScript.</summary>
public static class EditorTypes
{
    /// <summary>Pasta (relativa ao projeto) dos arquivos gerados.</summary>
    public const string Folder = ".modbridge/types";

    /// <summary>O <c>modbridge.d.ts</c>.</summary>
    public static string TypeScript => LangTypes.TypeScript;

    /// <summary>O <c>modbridge.lua</c> (anotações do Lua Language Server).</summary>
    public static string Lua => LangTypes.Lua;

    /// <summary>
    /// Grava a descrição da API na pasta do projeto, para outros editores (VS Code), e a configuração deles se faltar. Projeto em C#:
    /// nada. Só grava o que mudou.
    /// </summary>
    public static void Write(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.IsLinked || project.Language == ProjectLanguages.CSharp)
        {
            return;
        }

        var lua = project.Language == ProjectLanguages.Lua;
        var folder = Path.Combine(project.Directory, ".modbridge", "types");
        Directory.CreateDirectory(folder);
        Save(Path.Combine(folder, lua ? "modbridge.lua" : "modbridge.d.ts"), lua ? Lua : TypeScript, replace: true);
        Save(
            Path.Combine(project.Directory, lua ? ".luarc.json" : "tsconfig.json"),
            lua
                ? """
                  {
                    "runtime.version": "Lua 5.4",
                    "workspace.library": [".modbridge/types"]
                  }

                  """
                : """
                  {
                    "compilerOptions": {
                      "target": "ES2023",
                      "module": "ESNext",
                      "moduleResolution": "Bundler",
                      "lib": ["ES2023"],
                      "types": [],
                      "strict": true,
                      "noEmit": true
                    },
                    "include": ["**/*.ts", "**/*.js", ".modbridge/types/modbridge.d.ts"]
                  }

                  """,
            replace: false);
    }

    private static void Save(string path, string text, bool replace)
    {
        if (File.Exists(path) && (!replace || File.ReadAllText(path) == text))
        {
            return;
        }

        File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
    }
}
