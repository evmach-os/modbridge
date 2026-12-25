using System.Text;
using System.Text.Json;

namespace ModBridge.Scripting;

/// <summary>
/// Histórico dos planos em disco: <c>&lt;estado&gt;/planos/historico.jsonl</c>, uma execução terminada por linha
/// (<see cref="PlanRunInfo"/>, camelCase), só as últimas 50. Grava em segundo plano, uma de cada vez (arquivo
/// temporário + troca). Na mesma pasta, o nível 4 grava <c>reflexoes.jsonl</c> (lido por <see cref="ReadJsonLines"/>).
/// </summary>
internal sealed class PlanHistoryStore
{
    /// <summary>Pasta dentro do estado do projeto.</summary>
    public const string FolderName = "planos";

    /// <summary>Arquivo do histórico.</summary>
    public const string HistoryFileName = "historico.jsonl";

    /// <summary>Arquivo das reflexões (gravado pelo nível 4).</summary>
    public const string ReflectionsFileName = "reflexoes.jsonl";

    /// <summary>Execuções guardadas.</summary>
    public const int DefaultLimit = 50;

    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _lock = new();
    private readonly IScriptLog? _log;
    private Task _tail = Task.CompletedTask;

    /// <param name="folder">Pasta (<c>&lt;estado&gt;/planos</c>).</param>
    /// <param name="limit">Execuções guardadas (padrão 50).</param>
    /// <param name="log">Avisos de gravação.</param>
    public PlanHistoryStore(string folder, int limit = DefaultLimit, IScriptLog? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Folder = Path.GetFullPath(folder);
        Limit = Math.Max(1, limit);
        _log = log;
    }

    /// <summary>A pasta.</summary>
    public string Folder { get; }

    /// <summary>Execuções guardadas.</summary>
    public int Limit { get; }

    /// <summary><c>historico.jsonl</c>.</summary>
    public string HistoryPath => Path.Combine(Folder, HistoryFileName);

    /// <summary><c>reflexoes.jsonl</c>.</summary>
    public string ReflectionsPath => Path.Combine(Folder, ReflectionsFileName);

    /// <summary>A pasta dos planos dentro do estado do projeto.</summary>
    public static string FolderFor(string stateDirectory) => Path.Combine(stateDirectory, FolderName);

    /// <summary>Acrescenta uma execução (em segundo plano; erros só no log).</summary>
    public void Append(PlanRunInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var line = JsonSerializer.Serialize(info, PlanJson.Options);
        lock (_lock)
        {
            _tail = _tail.ContinueWith(_ => Write(line), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Termina quando tudo o que foi acrescentado até agora estiver gravado.</summary>
    public Task FlushAsync()
    {
        lock (_lock)
        {
            return _tail;
        }
    }

    /// <summary>As execuções de um <c>historico.jsonl</c>, da mais nova para a mais velha (linhas inválidas são puladas).</summary>
    public static IReadOnlyList<PlanRunInfo> ReadHistory(string path, int limit)
    {
        var result = new List<PlanRunInfo>();
        var lines = ReadLines(path);
        for (var i = lines.Count - 1; i >= 0 && result.Count < limit; i--)
        {
            try
            {
                if (JsonSerializer.Deserialize<PlanRunInfo>(lines[i], PlanJson.Options) is { } info)
                {
                    result.Add(info);
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                // Linha de um formato antigo ou cortada: pula.
            }
        }

        return result;
    }

    /// <summary>Os objetos JSON de um <c>.jsonl</c>, do mais novo para o mais velho (linhas inválidas são puladas).</summary>
    public static IReadOnlyList<JsonElement> ReadJsonLines(string path, int limit)
    {
        var result = new List<JsonElement>();
        var lines = ReadLines(path);
        for (var i = lines.Count - 1; i >= 0 && result.Count < limit; i--)
        {
            try
            {
                using var doc = JsonDocument.Parse(lines[i]);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    result.Add(doc.RootElement.Clone());
                }
            }
            catch (JsonException)
            {
            }
        }

        return result;
    }

    /// <summary>As linhas não vazias de um arquivo (vazio se não existe ou não deu para ler).</summary>
    public static IReadOnlyList<string> ReadLines(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return [];
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var lines = new List<string>();
                while (reader.ReadLine() is { } line)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        lines.Add(line.Trim());
                    }
                }

                return lines;
            }
            catch (FileNotFoundException)
            {
                return [];
            }
            catch (DirectoryNotFoundException)
            {
                return [];
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 3)
            {
                Thread.Sleep(30); // trocando o arquivo agora
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return [];
            }
        }
    }

    private void Write(string line)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var lines = ReadLines(HistoryPath).ToList();
                lines.Add(line);
                if (lines.Count > Limit)
                {
                    lines.RemoveRange(0, lines.Count - Limit);
                }

                var temp = HistoryPath + ".tmp";
                File.WriteAllText(temp, string.Join('\n', lines) + "\n", s_utf8);
                File.Move(temp, HistoryPath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 3)
            {
                Thread.Sleep(50);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _log?.Warn($"planos: não deu para gravar o histórico ({HistoryPath}): {ex.Message}");
                return;
            }
        }
    }
}

/// <summary>
/// A aba "Planos" do Studio vista do .NET (RPCs <c>plans/*</c>): a mesma API com o projeto rodando
/// (<see cref="ProjectHost.Plans"/>: planos ativos, cancelar, receitas em código e JSON) ou parado
/// (<see cref="OpenOffline(ScriptProject)"/>: histórico, reflexões e receitas JSON do disco; nada ativo).
/// </summary>
public sealed class PlanCenter
{
    private readonly Func<PlanController?> _live;
    private readonly PlanRecipeFolder _recipes;

    internal PlanCenter(Func<PlanController?> live, string folder, PlanRecipeFolder recipes)
    {
        _live = live;
        Folder = Path.GetFullPath(folder);
        _recipes = recipes;
    }

    /// <summary>Abre o que está gravado de um projeto parado (pasta de estado e <c>Planos/</c> do projeto ou do nativo vinculado).</summary>
    public static PlanCenter OpenOffline(ScriptProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return new PlanCenter(() => null, PlanHistoryStore.FolderFor(project.StateDirectory), PlanRecipeFolder.For(project));
    }

    /// <summary>Abre o que está gravado de um projeto parado, pela pasta.</summary>
    /// <exception cref="FileNotFoundException">A pasta não é um projeto.</exception>
    public static PlanCenter OpenOffline(string projectDirectory) => OpenOffline(ScriptProject.Load(projectDirectory));

    /// <summary>Ao vivo (projeto rodando, com uma versão carregada)?</summary>
    public bool IsLive => _live() is not null;

    /// <summary>Pasta dos planos no estado do projeto (<c>.state/planos</c>).</summary>
    public string Folder { get; }

    /// <summary><c>historico.jsonl</c>.</summary>
    public string HistoryPath => Path.Combine(Folder, PlanHistoryStore.HistoryFileName);

    /// <summary><c>reflexoes.jsonl</c> (gravado pelo nível 4).</summary>
    public string ReflectionsPath => Path.Combine(Folder, PlanHistoryStore.ReflectionsFileName);

    /// <summary>A pasta das receitas JSON (<c>Planos/</c> do projeto ou do nativo vinculado).</summary>
    public string? RecipesFolder => _recipes.FolderPath;

    /// <summary><c>plans/active</c>: os planos ativos (vazio com o projeto parado).</summary>
    public IReadOnlyList<PlanRunInfo> Active()
    {
        if (_live() is not { } controller)
        {
            return [];
        }

        return controller.ActiveRuns.Select(r => r.Snapshot()).ToList();
    }

    /// <summary><c>plans/history</c>: as execuções terminadas, da mais nova para a mais velha.</summary>
    public IReadOnlyList<PlanRunInfo> History(int limit = 50) =>
        PlanHistoryStore.ReadHistory(HistoryPath, Math.Clamp(limit, 1, 1000));

    /// <summary><c>plans/reflections</c>: as reflexões do nível 4, da mais nova para a mais velha (como estão no arquivo).</summary>
    public IReadOnlyList<JsonElement> Reflections(int limit = 100) =>
        PlanHistoryStore.ReadJsonLines(ReflectionsPath, Math.Clamp(limit, 1, 5000));

    /// <summary>
    /// <c>plans/recipes</c>: ao vivo, as JSON e as em código (inclusive a que uma JSON de mesmo nome substitui; por nome, a
    /// JSON antes; inválidas com o erro); parado, só as JSON.
    /// </summary>
    public IReadOnlyList<RecipeInfo> Recipes()
    {
        if (_live() is { } controller)
        {
            return controller.ListRecipes(forStudio: true);
        }

        return _recipes.All()
            .Select(r => r.ToInfo())
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary><c>plans/cancel</c>: cancela um plano ativo. Falso = projeto parado, ou o plano já terminou.</summary>
    public bool Cancel(string runId, string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(runId) || _live()?.FindRun(runId) is not { } run || run.IsFinished)
        {
            return false;
        }

        run.Cancel(string.IsNullOrWhiteSpace(reason) ? "cancelado no Studio" : reason.Trim());
        return true;
    }
}
