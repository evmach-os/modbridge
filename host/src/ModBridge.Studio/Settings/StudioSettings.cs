using System.IO;
using System.Text;
using System.Text.Json;
using ModBridge.Ai;
using ModBridge.Runtime;

namespace ModBridge.Studio.Settings;

/// <summary>Configurações do Studio, persistidas em <c>%LOCALAPPDATA%\ModBridge\studio.json</c>.</summary>
public sealed class StudioSettings
{
    /// <summary>Autocomplete e ajuda de assinatura (desligado: nada roda, nem em segundo plano).</summary>
    public bool CompletionEnabled { get; set; } = true;

    /// <summary>Formatar o documento C# ao salvar.</summary>
    public bool FormatOnSave { get; set; }

    /// <summary><c>dark</c>, <c>light</c> ou <c>system</c> (igual ao Windows).</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>Tamanho do texto da janela, em %: 100, 115 ou 130.</summary>
    public int TextScale { get; set; } = 100;

    /// <summary>
    /// O que o atalho comum abre: <c>jogar</c> (ModBridge, leve) ou <c>studio</c> (ModBridge Studio). Vazio = ainda não
    /// escolhido: abre o Studio e pergunta. Os atalhos com <c>--jogar</c> e <c>--studio</c> não dependem disto.
    /// </summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>Fechar a janela (e o WebView2) quando um jogo abrir, no modo jogar.</summary>
    public bool CloseOnPlay { get; set; } = true;

    /// <summary>
    /// Mod de cada jogo: id do jogo (minúsculo) → pasta do projeto; vazio = nenhum. Jogo fora da lista usa o
    /// <see cref="ActiveProject"/>.
    /// </summary>
    public Dictionary<string, string> GameMods { get; set; } = [];

    /// <summary>Tamanho da fonte do editor (px).</summary>
    public int FontSize { get; set; } = 14;

    /// <summary>Projetos recentes (mais recente primeiro).</summary>
    public List<string> RecentProjects { get; set; } = [];

    /// <summary>Endereço do Control API (<c>pipe://nome</c> ou <c>tcp://host:porta</c>); vazio = automático (pipe → TCP).</summary>
    public string ControlAddress { get; set; } = string.Empty;

    /// <summary>Conectar ao bridge ao abrir (e tentar de novo enquanto estiver fora).</summary>
    public bool AutoConnect { get; set; } = true;

    /// <summary>Reabrir o último projeto ao iniciar.</summary>
    public bool ReopenLastProject { get; set; } = true;

    /// <summary>
    /// Projeto ativo (pasta absoluta; vazio = nenhum): o que roda sozinho em segundo plano (ProjectAgent) quando um
    /// jogo conecta, mesmo com a janela fechada na bandeja.
    /// </summary>
    public string ActiveProject { get; set; } = string.Empty;

    /// <summary>Rodar o projeto ativo automaticamente quando um jogo conectar.</summary>
    public bool AutoRunActiveProject { get; set; } = true;

    /// <summary>Fechar a janela esconde o Studio na bandeja (o bridge e o projeto ativo continuam).</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Notificação da bandeja quando um jogo conecta/desconecta.</summary>
    public bool GameNotifications { get; set; } = true;

    /// <summary>Iniciar com o Windows (espelho do valor em HKCU\...\Run; o registro é a fonte da verdade).</summary>
    public bool StartWithWindows { get; set; }

    /// <summary>O aviso "o ModBridge continua na bandeja" já foi mostrado.</summary>
    public bool TrayHintShown { get; set; }

    /// <summary>IA local (motor-llm) ligada: status na bandeja/Studio. Desligada = monitor parado, nenhuma consulta ao motor.</summary>
    public bool AiEnabled { get; set; } = true;

    /// <summary>Pastas escolhidas à mão dos jogos que entram por DLL, pelo id (sem o jogo = procurar na Steam).</summary>
    public Dictionary<string, string> GameDirectories { get; set; } = [];

    /// <summary>A pasta escolhida de um jogo que entra por DLL, ou nulo.</summary>
    public string? GetGameDirectory(string gameId) =>
        GameDirectories.GetValueOrDefault(gameId);

    /// <summary>O que o arquivo tem e este ModBridge não conhece: a pasta de um jogo já teve um campo só dela (<c>&lt;jogo&gt;Directory</c>).</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Others { get; set; }

    /// <summary>
    /// Lê a pasta guardada num campo só do jogo. Se o arquivo tem o campo, ele vale: a versão que o usa pode ter gravado por último.
    /// O campo continua lá e em dia (<see cref="SetGameDirectory"/>), porque a pessoa pode voltar para essa versão.
    /// </summary>
    internal void BringOldDirectories(IEnumerable<string> games)
    {
        foreach (var game in games)
        {
            if (OldFieldOf(game) is not { } old || Others![old] is not { ValueKind: JsonValueKind.String } value)
            {
                continue;
            }

            if (value.GetString()!.Trim() is { Length: > 0 } directory)
            {
                GameDirectories[game] = directory;
            }
            else
            {
                GameDirectories.Remove(game);
            }
        }
    }

    private string? OldFieldOf(string gameId) =>
        Others?.Keys.FirstOrDefault(k => string.Equals(k, gameId + "Directory", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Abrir o jogo também pela Área de Trabalho Remota (<c>[game] allow_remote_desktop</c> no ModBridge.toml dele). Nulo = nunca escolhido no
    /// Studio (vale o que estiver no arquivo). Reaplicado ao instalar ou atualizar o mod. Guardado em <c>&lt;jogo&gt;AllowRemoteDesktop</c>.
    /// </summary>
    public bool? GetAllowRemoteDesktop(string gameId) =>
        Others?.GetValueOrDefault(gameId + "AllowRemoteDesktop").ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    /// <summary>Guarda a escolha.</summary>
    public void SetAllowRemoteDesktop(string gameId, bool allow) =>
        (Others ??= [])[gameId + "AllowRemoteDesktop"] = JsonSerializer.SerializeToElement(allow);

    /// <summary>Guarda a pasta escolhida; nulo = esquecer.</summary>
    public void SetGameDirectory(string gameId, string? directory)
    {
        if (directory is null)
        {
            GameDirectories.Remove(gameId);
        }
        else
        {
            GameDirectories[gameId] = directory;
        }

        if (OldFieldOf(gameId) is { } old)
        {
            Others![old] = JsonSerializer.SerializeToElement(directory ?? string.Empty);
        }
    }

    /// <summary>
    /// Caminho do <c>MotorLLM.exe</c> (vazio = desconhecido). Preenchido sozinho quando o processo
    /// <c>MotorLLM</c> é visto rodando; usado por "Abrir motor-llm".
    /// </summary>
    public string MotorLlmPath { get; set; } = string.Empty;

    /// <summary>Abrir o motor-llm junto com o ModBridge (se o caminho for conhecido e ele não estiver aberto).</summary>
    public bool StartMotorWithStudio { get; set; }

    /// <summary>
    /// Modelo de IA padrão do ModBridge (diálogo "IA e modelos"; vazio = o modelo padrão do motor-llm): todo perfil sem
    /// <c>model</c> (o <c>padrao</c>) e toda opção <c>ai-model</c> deixada no padrão usam este modelo, em todos os
    /// projetos. Aplicado ao processo por <see cref="StudioAiDefaults.Apply"/> (<c>AiMotors.DefaultModel</c>).
    /// </summary>
    public string AiDefaultModel { get; set; } = string.Empty;

    /// <summary>Painel "Criar mod" (criar um mod conversando). Desligado, o painel some e o Studio recusa os pedidos dele.</summary>
    public bool ModCreationEnabled { get; set; } = true;

    /// <summary>
    /// Ferramenta de IA aberta sozinha ao abrir um projeto ("Abrir com IA": <c>claude</c>, <c>codex</c>, <c>gemini</c>,
    /// <c>grok</c>, <c>code</c>, <c>cursor</c>); vazio = nenhuma. Vale quando o manifesto do projeto não define a sua
    /// (<c>"aiTools": { "autoOpen": ... }</c>).
    /// </summary>
    public string AutoOpenAiTool { get; set; } = string.Empty;

    /// <summary><c>blender.exe</c> escolhido no painel Blender (vazio = o mais novo achado).</summary>
    public string BlenderPath { get; set; } = string.Empty;

    /// <summary>Posição e tamanho da janela.</summary>
    public WindowPlacement? Window { get; set; }
}

/// <summary>Os dois modos do app: jogar (leve, sem editor) e criar.</summary>
internal static class StudioMode
{
    public const string Play = "jogar";

    public const string Studio = "studio";

    /// <summary>O modo pelo nome, ou nulo se não for um dos dois.</summary>
    public static string? Normalize(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        Play => Play,
        Studio => Studio,
        _ => null,
    };

    /// <summary>Nome do programa em cada modo (título da janela, bandeja).</summary>
    public static string AppName(string mode) => mode == Play ? "ModBridge" : "ModBridge Studio";
}

/// <summary>Posição/tamanho da janela (coordenadas WPF, sem maximizar).</summary>
public sealed class WindowPlacement
{
    public double Left { get; set; }

    public double Top { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public bool Maximized { get; set; }
}

/// <summary>Leitura/gravação thread-safe das configurações.</summary>
internal sealed class SettingsStore
{
    public const int MaxRecentProjects = 12;

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object _lock = new();
    private StudioSettings _current;

    public SettingsStore(string? filePath = null)
    {
        FilePath = filePath ?? DefaultPath;
        _current = Load(FilePath);
    }

    public static string DefaultPath => ModBridgeHome.PathOf("studio.json");

    public string FilePath { get; }

    /// <summary>Cópia das configurações atuais.</summary>
    public StudioSettings Current
    {
        get
        {
            lock (_lock)
            {
                return Clone(_current);
            }
        }
    }

    /// <summary>Altera, normaliza e grava. Devolve uma cópia do resultado.</summary>
    public StudioSettings Update(Action<StudioSettings> change)
    {
        lock (_lock)
        {
            change(_current);
            Normalize(_current);
            Save(FilePath, _current);
            return Clone(_current);
        }
    }

    public StudioSettings AddRecent(string directory) => Update(s =>
    {
        s.RecentProjects.RemoveAll(p => string.Equals(p, directory, StringComparison.OrdinalIgnoreCase));
        s.RecentProjects.Insert(0, directory);
    });

    public StudioSettings RemoveRecent(string directory) => Update(s =>
        s.RecentProjects.RemoveAll(p => string.Equals(p, directory, StringComparison.OrdinalIgnoreCase)));

    private static StudioSettings Load(string path)
    {
        StudioSettings? settings = null;
        try
        {
            if (File.Exists(path))
            {
                settings = JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(path), s_json);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            StudioDiagnostics.Write("configurações inválidas; usando o padrão", ex);
            try
            {
                File.Copy(path, path + ".invalido", overwrite: true);
            }
            catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException)
            {
            }
        }

        settings ??= new StudioSettings();
        Normalize(settings);
        return settings;
    }

    private static void Save(string path, StudioSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, s_json), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StudioDiagnostics.Write("falha ao gravar as configurações", ex);
        }
    }

    private static void Normalize(StudioSettings s)
    {
        s.Theme = (s.Theme ?? string.Empty).Trim().ToLowerInvariant() is var theme && theme is "light" or "system" ? theme : "dark";
        s.TextScale = s.TextScale is 115 or 130 ? s.TextScale : 100;
        s.Mode = StudioMode.Normalize(s.Mode) ?? string.Empty;
        var gameMods = new Dictionary<string, string>();
        foreach (var (game, directory) in s.GameMods ?? [])
        {
            if (!string.IsNullOrWhiteSpace(game))
            {
                gameMods[game.Trim().ToLowerInvariant()] = (directory ?? string.Empty).Trim();
            }
        }

        s.GameMods = gameMods;
        s.FontSize = Math.Clamp(s.FontSize <= 0 ? 14 : s.FontSize, 10, 32);
        s.ControlAddress = (s.ControlAddress ?? string.Empty).Trim();
        s.ActiveProject = (s.ActiveProject ?? string.Empty).Trim();
        s.GameDirectories ??= [];
        s.BringOldDirectories(ModBridge.Installers.Connectors.All.Select(c => c.Game));
        s.MotorLlmPath = (s.MotorLlmPath ?? string.Empty).Trim().Trim('"');
        s.AiDefaultModel = StudioAiDefaults.Normalize(s.AiDefaultModel);
        var autoOpen = (s.AutoOpenAiTool ?? string.Empty).Trim().ToLowerInvariant();
        s.AutoOpenAiTool = autoOpen is "none" or "nenhuma" or "nenhum" ? string.Empty : autoOpen;
        s.RecentProjects ??= [];
        var distinct = s.RecentProjects
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxRecentProjects)
            .ToList();
        s.RecentProjects = distinct;
        if (s.Window is { } w && (double.IsNaN(w.Width) || double.IsNaN(w.Height) || w.Width < 200 || w.Height < 150))
        {
            s.Window = null;
        }
    }

    private static StudioSettings Clone(StudioSettings s) =>
        JsonSerializer.Deserialize<StudioSettings>(JsonSerializer.Serialize(s, s_json), s_json) ?? new StudioSettings();
}

/// <summary>
/// O modelo de IA padrão do ModBridge (<see cref="StudioSettings.AiDefaultModel"/>) no processo: os projetos rodam
/// dentro do app (F5, projeto ativo em segundo plano, teste de perfil) e a camada de IA lê
/// <see cref="AiMotors.DefaultModel"/> a cada pedido — trocar no Studio vale na hora, sem recarregar os projetos.
/// </summary>
internal static class StudioAiDefaults
{
    /// <summary>O nome limpo (sem espaços nas pontas; inválido = vazio, o padrão do motor).</summary>
    public static string Normalize(string? model) =>
        AiMotors.TryNormalizeModelName(model, out var clean, out _) ? clean : string.Empty;

    /// <summary>Motivo em pt-BR se o nome não serve (quebra de linha, longo demais); nulo se serve.</summary>
    public static string? Validate(string? model) =>
        AiMotors.TryNormalizeModelName(model, out _, out var error) ? null : "Modelo de IA padrão: " + error;

    /// <summary>Aplica o modelo das configurações ao processo. Devolve verdadeiro se ele mudou.</summary>
    public static bool Apply(StudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var before = AiMotors.DefaultModel;
        AiMotors.DefaultModel = Normalize(settings.AiDefaultModel);
        return !string.Equals(before, AiMotors.DefaultModel, StringComparison.Ordinal);
    }
}
