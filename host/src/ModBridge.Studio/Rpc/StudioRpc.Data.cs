using System.IO;
using ModBridge.Memory;
using ModBridge.Scripting;
using ModBridge.Studio.Services;

namespace ModBridge.Studio.Rpc;

/// <summary>
/// "Dados do personagem" (explorador, aba Memória do painel IA, painel Aprendizado): <c>project/openDataFolder</c> abre no
/// Explorer do Windows a pasta de dados do projeto aberto (<see cref="ScriptProject.StateDirectory"/>:
/// <c>&lt;projeto&gt;/.state</c> ou, vinculado a um nativo, <c>&lt;ModBridgeHome&gt;/nativos/&lt;id&gt;/.state</c>) ou, dentro
/// dela, a memória ou o aprendizado. Formato no README.
/// </summary>
internal sealed partial class StudioRpc
{
    /// <summary>Pasta do aprendizado dentro da pasta de dados (o mesmo nome de <c>LearningStores.FolderName</c>, interno ao Scripting).</summary>
    private const string LearningFolderName = "aprendizado";

    private void RegisterData()
    {
        _rpc.Handle<DataFolderParams, DataFolderResultDto>("project/openDataFolder", OpenDataFolderAsync);
    }

    /// <summary>
    /// Acha o alvo fora da thread da UI e o mostra no Explorer. Alvo ainda não gravado (o projeto nunca rodou, ou não usa
    /// memória/reflexos): abre a pasta de dados, criando-a vazia se for preciso (só quando o usuário pede para abrir).
    /// </summary>
    private async Task<DataFolderResultDto> OpenDataFolderAsync(DataFolderParams p, CancellationToken ct)
    {
        var (project, root) = RequireProject("Abra um projeto primeiro: a pasta de dados é a do projeto aberto.");
        var result = await Task.Run(() => LocateDataFolder(project, root, p?.Target), ct);
        _shell.RevealInExplorer(result.Path);
        return result;
    }

    private static DataFolderResultDto LocateDataFolder(ScriptProject project, string root, string? target)
    {
        string stateDirectory;
        try
        {
            stateDirectory = Path.GetFullPath(project.StateDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            throw new StudioException("Não foi possível achar a pasta de dados do projeto: " + ex.Message);
        }

        // Formato da memória como está no manifesto em disco (o mesmo caminho da aba Memória com o projeto parado).
        MemoryOptions options;
        try
        {
            options = MemoryBrowser.ProjectOptions(root).Options;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            options = ProjectMemorySettings.Default.ToOptions(Path.Combine(stateDirectory, MemoryOptions.DefaultFolderName));
        }

        var sqlite = options.Storage == MemoryStorage.Sqlite;
        var wanted = (target ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "" or "state" => stateDirectory,
            "memory" => sqlite ? options.DatabasePath : Path.GetFullPath(options.Directory),
            "learning" => Path.Combine(stateDirectory, LearningFolderName),
            _ => throw new StudioException($"Alvo desconhecido: \"{target}\" (use state, memory ou learning)."),
        };

        var found = File.Exists(wanted) || Directory.Exists(wanted);
        var created = false;
        if (!found && !Directory.Exists(stateDirectory))
        {
            try
            {
                Directory.CreateDirectory(stateDirectory);
                created = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new StudioException($"Não foi possível criar a pasta de dados ({stateDirectory}): {ex.Message}");
            }
        }

        // "state" que acabou de ser criada conta como encontrada (é ela mesma que foi pedida).
        var path = found ? wanted : stateDirectory;
        return new DataFolderResultDto(path, stateDirectory, found || PathUtil.SamePath(wanted, stateDirectory), created, sqlite ? "sqlite" : "json");
    }
}
