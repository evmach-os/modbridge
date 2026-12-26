using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModBridge.Memory;
using ModBridge.Scripting;

namespace ModBridge.Mcp;

/// <summary><c>info_projeto</c> e <c>ler_logs</c>.</summary>
internal static class ProjectInspector
{
    private const int MaxFilesPerFolder = 30;
    private const int MaxLogChars = 60_000;

    // ------------------------------------------------------------------ info_projeto

    public static JsonObject Describe(McpProjectContext context, ProjectRunner runner)
    {
        var project = context.LoadProject();
        var manifest = project.Manifest;
        var info = new JsonObject
        {
            ["nome"] = manifest.Name,
            ["pasta"] = project.Directory,
        };
        if (!string.IsNullOrWhiteSpace(manifest.Description))
        {
            info["descricao"] = manifest.Description;
        }

        info["sdkVersion"] = manifest.SdkVersion;
        info["tickMs"] = manifest.TickMs;
        if (!string.IsNullOrWhiteSpace(manifest.Session))
        {
            info["sessao"] = manifest.Session;
        }

        var (game, gameSource) = GameOf(context, project);
        var result = new JsonObject
        {
            ["projeto"] = info,
            ["modbridge"] = new JsonObject
            {
                ["versao"] = McpProgram.Version,
                ["executavel"] = Environment.ProcessPath,
            },
            ["jogo"] = game,
        };
        result["jogoDe"] = game is null
            ? "não informado (sem .modbridge/ai/versao.json): use listar_capacidades com o jogo conectado"
            : gameSource;

        if (project.IsLinked)
        {
            var native = new JsonObject
            {
                ["id"] = project.NativeRef,
                ["somenteLeitura"] = true,
                ["aviso"] = "O código vem do nativo e é só leitura: para mudar, torne o projeto seu no Studio (Tornar seu…).",
            };
            if (project.Native is { } n)
            {
                native["titulo"] = n.Info.Title;
                native["versao"] = n.Info.Version;
            }

            if (project.NativeError is { } error)
            {
                native["erro"] = error;
            }

            result["nativo"] = native;
        }
        else if (project.NativeOrigin is { } origin)
        {
            result["copiadoDoNativo"] = $"{origin.Id} {origin.Version}";
        }

        result["componentes"] = Components(context, project);
        result["execucao"] = RunState(context, runner);

        var aiFiles = new JsonObject { ["pasta"] = ".modbridge/ai" };
        if (Directory.Exists(context.AiFilesDirectory))
        {
            aiFiles["existe"] = true;
            try
            {
                aiFiles["arquivos"] = Directory.EnumerateFiles(context.AiFilesDirectory, "*.md", SearchOption.AllDirectories).Count();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            if (ReadJsonFile(Path.Combine(context.AiFilesDirectory, "versao.json")) is JsonObject version)
            {
                var versionInfo = new JsonObject();
                foreach (var (key, value) in version)
                {
                    if (value is JsonValue && versionInfo.Count < 8 && !key.Contains("hash", StringComparison.OrdinalIgnoreCase))
                    {
                        versionInfo[key] = value.DeepClone();
                    }
                }

                aiFiles["versao"] = versionInfo;
            }
        }
        else
        {
            aiFiles["existe"] = false;
            aiFiles["aviso"] = "Sem os arquivos de IA: abra o projeto no Studio para gerar (buscar_documentacao usa a documentação embutida).";
        }

        result["arquivosDeIa"] = aiFiles;

        try
        {
            var options = project.CreateMemoryOptions();
            var path = options.Storage == MemoryStorage.Sqlite ? options.DatabasePath : options.Directory;
            result["memoria"] = new JsonObject
            {
                ["formato"] = options.Storage.ToString().ToLowerInvariant(),
                ["local"] = context.Relative(path),
                ["temDados"] = options.Storage == MemoryStorage.Sqlite ? File.Exists(path) : Directory.Exists(path),
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException)
        {
            result["memoria"] = new JsonObject { ["erro"] = ex.Message };
        }

        var learningRoot = Path.Combine(project.StateDirectory, "aprendizado");
        var reflexes = new JsonArray();
        try
        {
            if (Directory.Exists(learningRoot))
            {
                foreach (var dir in Directory.EnumerateDirectories(learningRoot).Order(StringComparer.OrdinalIgnoreCase).Take(20))
                {
                    reflexes.Add(Path.GetFileName(dir));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        result["aprendizado"] = reflexes;
        result["proximosPassos"] =
            "buscar_documentacao para a API e as receitas; edite o código; verificar_projeto; rodar_projeto(mock=true); " +
            "com o jogo aberto, rodar_projeto(mock=false) — ou, se ele já roda no Studio, ler_logs.";
        return result;
    }

    private static JsonArray Components(McpProjectContext context, ScriptProject project)
    {
        var root = project.SourceDirectory;
        var prefix = project.IsLinked ? "(nativo) " : string.Empty;
        var folders = ScriptProject.StandardFolders
            .OrderByDescending(f => f.RelativePath.Length)
            .ToList();
        var byFolder = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var others = new List<string>();
        foreach (var file in project.GetSourceFiles())
        {
            string relative;
            try
            {
                relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                continue;
            }

            var folder = folders.FirstOrDefault(f => relative.StartsWith(f.RelativePath + "/", StringComparison.OrdinalIgnoreCase));
            if (folder is null)
            {
                others.Add(prefix + relative);
                continue;
            }

            if (!byFolder.TryGetValue(folder.RelativePath, out var list))
            {
                byFolder[folder.RelativePath] = list = [];
            }

            list.Add(prefix + relative);
        }

        var result = new JsonArray();
        foreach (var folder in ScriptProject.StandardFolders)
        {
            if (!byFolder.TryGetValue(folder.RelativePath, out var files))
            {
                continue;
            }

            result.Add(new JsonObject
            {
                ["pasta"] = folder.RelativePath,
                ["tipo"] = folder.DisplayName,
                ["total"] = files.Count,
                ["arquivos"] = new JsonArray(files.Take(MaxFilesPerFolder).Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
            });
        }

        if (others.Count > 0)
        {
            result.Add(new JsonObject
            {
                ["pasta"] = "(outras)",
                ["tipo"] = "fora das pastas-padrão (compilados juntos; bom para código comum é Compartilhado/)",
                ["total"] = others.Count,
                ["arquivos"] = new JsonArray(others.Take(MaxFilesPerFolder).Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
            });
        }

        return result;
    }

    private static JsonObject RunState(McpProjectContext context, ProjectRunner runner)
    {
        var marker = ProjectRunMarker.TryRead(context.ProjectDirectory);
        var studio = context.StudioReader();
        var state = new JsonObject { ["rodando"] = marker is not null };
        if (marker is not null)
        {
            state["por"] = marker.Owner;
            state["descricao"] = "rodando " + ProjectRunOwners.Describe(marker.Owner);
            if (marker.StartedAt is { } started)
            {
                state["desde"] = started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrEmpty(marker.SessionId))
            {
                state["sessao"] = marker.SessionId;
            }
        }

        if (runner.DescribeActive() is { } mine)
        {
            state["execucaoDesteMcp"] = mine;
        }

        var isActive = studio.IsActive(context.ProjectDirectory);
        state["studio"] = new JsonObject
        {
            ["aberto"] = studio.IsOpen,
            ["projetoAtivo"] = isActive,
            ["rodarAutomaticamente"] = studio.AutoRunActiveProject,
        };
        if (marker is null && studio.IsOpen && isActive && studio.AutoRunActiveProject)
        {
            state["aviso"] = "É o projeto ativo do ModBridge: ele roda sozinho em segundo plano quando um jogo conectar.";
        }

        return state;
    }

    private static (string? Game, string? Source) GameOf(McpProjectContext context, ScriptProject project)
    {
        if (ReadJsonFile(Path.Combine(context.AiFilesDirectory, "versao.json")) is JsonObject version)
        {
            foreach (var key in new[] { "jogo", "game" })
            {
                if (version[key] is JsonValue value && value.TryGetValue<string>(out var game) && !string.IsNullOrWhiteSpace(game))
                {
                    return (game, ".modbridge/ai/versao.json");
                }
            }
        }

        foreach (var key in new[] { "game", "jogo" })
        {
            try
            {
                if (project.GetManifestProperty(key) is { ValueKind: JsonValueKind.String } element
                    && element.GetString() is { Length: > 0 } game)
                {
                    return (game, ScriptProject.ManifestFileName);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
            }
        }

        return (null, null);
    }

    private static JsonNode? ReadJsonFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonNode.Parse(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ ler_logs

    public static JsonObject ReadLogs(McpProjectContext context, ProjectRunner runner, int lines)
    {
        var marker = ProjectRunMarker.TryRead(context.ProjectDirectory);
        var tail = ProjectRunMarker.ReadLogTail(context.ProjectDirectory, lines).ToList();
        var cut = 0;
        var total = tail.Sum(l => l.Length + 1);
        while (tail.Count > 0 && total > MaxLogChars)
        {
            total -= tail[0].Length + 1;
            tail.RemoveAt(0);
            cut++;
        }

        var result = new JsonObject
        {
            ["rodando"] = marker is not null,
        };
        if (marker is not null)
        {
            result["rodandoPor"] = marker.Owner;
            result["fonte"] = "execução atual, " + ProjectRunOwners.Describe(marker.Owner);
        }
        else
        {
            result["fonte"] = tail.Count == 0 ? "nenhuma" : "última execução (já parou)";
        }

        if (runner.DescribeActive() is { } mine)
        {
            result["execucaoDesteMcp"] = mine;
        }

        result["arquivo"] = $".state/{ProjectRunMarker.LogFileName}";
        result["total"] = tail.Count;
        if (cut > 0)
        {
            result["cortadas"] = cut;
        }

        result["linhas"] = new JsonArray(tail.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray());
        if (tail.Count == 0)
        {
            result["mensagem"] =
                "Nenhum log ainda: ele aparece quando o projeto roda (Studio, segundo plano, ModBridge.Host ou rodar_projeto) " +
                "nesta versão do ModBridge.";
        }

        return result;
    }
}
