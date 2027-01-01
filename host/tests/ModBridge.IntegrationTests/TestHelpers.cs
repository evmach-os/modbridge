using System.Collections.Concurrent;
using System.Diagnostics;
using ModBridge.Scripting;

namespace ModBridge.IntegrationTests;

/// <summary>Log que guarda as linhas (e opcionalmente repassa ao console).</summary>
internal sealed class CapturingLog : IScriptLog
{
    private readonly ConcurrentQueue<(DateTime At, ScriptLogLevel Level, string Category, string Message)> _lines;
    private readonly string _category;
    private readonly bool _echo;

    public CapturingLog(string category = "test", bool echo = true)
        : this(new ConcurrentQueue<(DateTime, ScriptLogLevel, string, string)>(), category, echo)
    {
    }

    private CapturingLog(
        ConcurrentQueue<(DateTime At, ScriptLogLevel Level, string Category, string Message)> lines,
        string category,
        bool echo)
    {
        _lines = lines;
        _category = category;
        _echo = echo;
    }

    public IReadOnlyList<string> Messages => _lines.Select(l => $"[{l.Category}] {l.Message}").ToList();

    public IReadOnlyList<string> Errors =>
        _lines.Where(l => l.Level == ScriptLogLevel.Error).Select(l => $"[{l.Category}] {l.Message}").ToList();

    public void Write(ScriptLogLevel level, string message)
    {
        _lines.Enqueue((DateTime.UtcNow, level, _category, message));
        if (_echo)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {level} [{_category}] {message}");
        }
    }

    public IScriptLog ForCategory(string category) => new CapturingLog(_lines, category, _echo);

    public bool Contains(string text) => _lines.Any(l => l.Message.Contains(text, StringComparison.Ordinal));

    public void Info(string message) => Write(ScriptLogLevel.Info, message);
}

/// <summary>Ajudantes de espera e de pastas temporárias.</summary>
internal static class TestUtil
{
    /// <summary>Repete <paramref name="condition"/> até ser verdadeira ou o tempo acabar.</summary>
    public static async Task<bool> PollAsync(Func<Task<bool>> condition, TimeSpan timeout, CancellationToken ct, TimeSpan? interval = null)
    {
        var start = Stopwatch.GetTimestamp();
        var pause = interval ?? TimeSpan.FromMilliseconds(50);
        var frozen = TimeSpan.Zero;
        while (Stopwatch.GetElapsedTime(start) - frozen < timeout)
        {
            if (await condition())
            {
                return true;
            }

            // A máquina do GitHub às vezes para por segundos: o que este processo ficou parado não conta. Uma demora de verdade ainda falha.
            var before = Stopwatch.GetTimestamp();
            await Task.Delay(pause, ct);
            var late = Stopwatch.GetElapsedTime(before) - pause;
            if (late > TimeSpan.FromMilliseconds(500))
            {
                frozen += late;
                Console.WriteLine($"[espera] o teste ficou parado por {late.TotalSeconds:0.0} s");
            }
        }

        return await condition();
    }

    /// <summary>Versão síncrona da condição.</summary>
    public static Task<bool> PollAsync(Func<bool> condition, TimeSpan timeout, CancellationToken ct, TimeSpan? interval = null) =>
        PollAsync(() => Task.FromResult(condition()), timeout, ct, interval);

    /// <summary>Cria uma pasta temporária única.</summary>
    public static string NewTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), "modbridge-tests", $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Apaga uma pasta, ignorando erros.</summary>
    public static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Pasta dos scripts de exemplo copiados para a saída do teste.</summary>
    public static string ExampleScriptsDirectory => Path.Combine(AppContext.BaseDirectory, "scripts");

    /// <summary>Pasta dos projetos de exemplo (<c>host/examples</c>) copiados para a saída do teste.</summary>
    public static string ExamplesDirectory => Path.Combine(AppContext.BaseDirectory, "examples");

    /// <summary>
    /// Os projetos de exemplo conhecidos, relativos a <see cref="ExamplesDirectory"/> e com <c>/</c>:
    /// <c>geral/</c> (API genérica, STUDIO-CONTRACTS §7) e uma pasta por jogo (<c>minecraft/</c>...).
    /// </summary>
    public static IReadOnlyList<string> ExampleProjectNames { get; } =
    [
        "geral/01-OlaMundo",
        "geral/02-DiaENoite",
        "geral/03-OuvirSons",
        "geral/04-CompanheiroAmigo",
        "geral/05-ContadorDeQuedas",
        "geral/06-GuardaPatrulha",
        "geral/07-AssistenteDeColeta",
        "geral/08-ArenaDeOndas",
        "geral/09-GestosNoVr",
        "geral/10-RegrasNoVr",
        "linguagens/01-OlaMundo-Lua",
        "linguagens/01-OlaMundo-TypeScript",
        "linguagens/02-DiaENoite-Lua",
        "linguagens/02-DiaENoite-TypeScript",
        "linguagens/03-OuvirSons-Lua",
        "linguagens/03-OuvirSons-TypeScript",
        "linguagens/04-CompanheiroAmigo-Lua",
        "linguagens/04-CompanheiroAmigo-TypeScript",
        "linguagens/05-ContadorDeQuedas-Lua",
        "linguagens/05-ContadorDeQuedas-TypeScript",
        "linguagens/06-GuardaPatrulha-Lua",
        "linguagens/06-GuardaPatrulha-TypeScript",
        "linguagens/07-AssistenteDeColeta-Lua",
        "linguagens/07-AssistenteDeColeta-TypeScript",
        "linguagens/08-ArenaDeOndas-Lua",
        "linguagens/08-ArenaDeOndas-TypeScript",
        "linguagens/09-CompanheiroComCerebro-Lua",
        "linguagens/09-CompanheiroComCerebro-TypeScript",
        "linguagens/10-MemoriaDaNina-Lua",
        "linguagens/10-MemoriaDaNina-TypeScript",
        "linguagens/11-RecadosEntreAmigos-Lua",
        "linguagens/11-RecadosEntreAmigos-TypeScript",
        "linguagens/12-GestosNoVr-Lua",
        "linguagens/12-GestosNoVr-TypeScript",
        "linguagens/13-RegrasNoVr-Lua",
        "linguagens/13-RegrasNoVr-TypeScript",
        "cyberpunk/01-ParceiraDeRua",
        "cyberpunk/02-MeusGestosNoVr",
        "darksouls3/01-PlacarDeBatalha",
        "darksouls3/02-EstusNaHora",
        "darksouls3/03-PontoDeRetorno",
        "minecraft/01-Movimentacao",
        "minecraft/02-NpcGuarda",
        "minecraft/03-PensarEReagir",
        "minecraft/04-SegundoPlayer",
        "minecraft/05-AcaoReacao",
        "minecraft/05-PlayerIA",
        "minecraft/06-MemoriaDoParceiro",
        "minecraft/06-MemoriaDoParceiroIA",
        "minecraft/07-ParceiroAutonomo",
        "skyrim/01-EsperarEAcampar",
        "skyrim/02-PortasEBaus",
        "skyrim/03-MagiaDeCura",
        "skyrim/04-CompanheiraDeAventura",
        "skyrim/05-AcaoReacao",
        "skyrim/05-PlayerIA",
        "skyrim/06-MemoriaDaCompanheira",
        "skyrim/06-MemoriaDaCompanheiraIA",
        "skyrim/07-CompanheiraAutonoma",
    ];

    /// <summary>
    /// Grupos de <c>host/examples</c> cobertos pelos testes genéricos de exemplos (compilar + rodar contra o mock):
    /// <c>geral</c> e as pastas de jogo sem suíte própria.
    /// </summary>
    public static IReadOnlyList<string> ExampleGroups { get; } = ["geral", "linguagens", "minecraft", "skyrim", "bg3", "witcher3", "cyberpunk", "darksouls3"];

    /// <summary>
    /// Grupos com suíte própria (não entram nas teorias genéricas): <c>midia</c> (MediaToolsTests), <c>vrchat</c>
    /// (EntityParametersTests) e <c>ia</c> (Ai/ExamplesAiTests: com e sem o motor-llm).
    /// </summary>
    public static IReadOnlyList<string> SeparatelyTestedExampleGroups { get; } = ["midia", "vrchat", "ia"];

    /// <summary>Grupos que não são de um jogo (não levam o marcador "Compatível com outros jogos").</summary>
    public static IReadOnlyList<string> NonGameExampleGroups { get; } = ["geral", "linguagens", "midia"];

    /// <summary>Grupos de jogo que ainda só têm o <c>LEIAME.md</c> (shim por fazer).</summary>
    public static IReadOnlyList<string> PlaceholderExampleGroups { get; } = ["bg3", "witcher3"];

    /// <summary>
    /// Projetos encontrados nos grupos de <paramref name="groups"/> (padrão: <see cref="ExampleGroups"/>) dentro de
    /// <see cref="ExamplesDirectory"/> — pastas com <c>modbridge.project.json</c>, em qualquer profundidade —, relativos
    /// e com <c>/</c> (ex.: <c>geral/01-OlaMundo</c>), em ordem. Vazio se os exemplos não foram copiados.
    /// </summary>
    public static IReadOnlyList<string> DiscoverExampleProjects(IEnumerable<string>? groups = null)
    {
        var root = ExamplesDirectory;
        var found = new List<string>();
        foreach (var group in groups ?? ExampleGroups)
        {
            var groupDir = Path.Combine(root, group);
            if (!Directory.Exists(groupDir))
            {
                continue;
            }

            foreach (var dir in Directory.EnumerateDirectories(groupDir, "*", SearchOption.AllDirectories))
            {
                if (ScriptProject.IsProject(dir))
                {
                    found.Add(Path.GetRelativePath(root, dir).Replace(Path.DirectorySeparatorChar, '/'));
                }
            }
        }

        found.Sort(StringComparer.Ordinal);
        return found;
    }

    /// <summary>
    /// Os descobertos mais os conhecidos (um conhecido que não foi copiado vira um caso de teste que falha com
    /// mensagem clara, em vez de sumir da teoria).
    /// </summary>
    public static IReadOnlyList<string> AllExampleProjects() =>
        DiscoverExampleProjects()
            .Union(ExampleProjectNames, StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>Caminho absoluto de um exemplo (<c>geral/01-OlaMundo</c>) na saída do teste.</summary>
    public static string ExamplePath(string relativeName) =>
        Path.Combine(ExamplesDirectory, relativeName.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Escreve um arquivo (criando as pastas) com caminho relativo usando <c>/</c>.</summary>
    public static string WriteFile(string root, string relativePath, string text)
    {
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Quantas mensagens do log contêm o texto.</summary>
    public static int CountMessages(CapturingLog log, string text) =>
        log.Messages.Count(m => m.Contains(text, StringComparison.Ordinal));

    /// <summary>Posição da primeira mensagem que contém o texto (-1 se nenhuma).</summary>
    public static int IndexOfMessage(CapturingLog log, string text)
    {
        var messages = log.Messages;
        for (var i = 0; i < messages.Count; i++)
        {
            if (messages[i].Contains(text, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Copia uma pasta (recursivo).</summary>
    public static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }
}
