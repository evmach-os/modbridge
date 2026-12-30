namespace ModBridge.Installers;

/// <summary>Situação do mod do ModBridge num jogo.</summary>
public enum InstallState
{
    /// <summary>O jogo não foi encontrado no disco.</summary>
    NotDetected,

    /// <summary>Jogo (e loader, quando houver) encontrado; o mod não está instalado.</summary>
    GameFound,

    /// <summary>Jogo encontrado, mas falta o loader de mods compatível (ex.: Fabric no Minecraft).</summary>
    LoaderMissing,

    /// <summary>Mod instalado e atualizado.</summary>
    Installed,

    /// <summary>Mod instalado, mas mais antigo que o que vem no pacote.</summary>
    Outdated,

    /// <summary>Jogo ainda não suportado (previsto numa fase futura do ROADMAP).</summary>
    NotSupportedYet,

    /// <summary>
    /// Jogo encontrado e não precisa de mod: o ModBridge conversa com ele por uma interface oficial (ex.: VRChat via
    /// OSC). Para o status, conta como "pronto" (igual a <see cref="Installed"/>); instalar/remover não faz nada.
    /// </summary>
    NotRequired,

    /// <summary>
    /// Jogo encontrado, mas numa versão (ou loja) que o ModBridge não suporta (ex.: Skyrim fora da 1.7.104, ou da GOG).
    /// Nada é instalado; "remover" continua disponível se o mod já estiver no disco.
    /// </summary>
    UnsupportedVersion,
}

/// <summary>Um lugar onde o mod pode ser instalado (ex.: um perfil Fabric do Minecraft).</summary>
/// <param name="Id">Identificador estável do alvo (ex.: <c>profile:&lt;id&gt;</c>).</param>
/// <param name="DisplayName">Nome para mostrar ao usuário.</param>
/// <param name="ModsDirectory">Pasta onde o arquivo do mod vai.</param>
/// <param name="LoaderVersion">Versão do loader (ex.: Fabric 0.20.1), se houver.</param>
public sealed record GameInstallTarget(string Id, string DisplayName, string ModsDirectory, string? LoaderVersion)
{
    /// <summary>Arquivo do mod já instalado neste alvo (nulo = não instalado).</summary>
    public string? InstalledModFile { get; init; }

    /// <summary>Versão do mod já instalado neste alvo, quando conhecida.</summary>
    public string? InstalledModVersion { get; init; }

    /// <summary>Versão do jogo deste alvo (ex.: 26.4.1), quando conhecida.</summary>
    public string? GameVersion { get; init; }
}

/// <summary>Resultado da detecção de um jogo.</summary>
/// <param name="State">Situação geral.</param>
/// <param name="Message">Explicação curta em pt-BR (o que foi achado e o que fazer).</param>
/// <param name="Targets">Alvos de instalação compatíveis.</param>
/// <param name="HelpUrl">Link de ajuda (ex.: instalador do Fabric), se houver.</param>
public sealed record GameInstallStatus(
    InstallState State,
    string Message,
    IReadOnlyList<GameInstallTarget> Targets,
    string? HelpUrl)
{
    /// <summary>Versão do mod instalado (a mais nova entre os alvos), quando houver.</summary>
    public string? InstalledVersion { get; init; }

    /// <summary>Arquivo do mod instalado (o do alvo com a versão mais nova), quando houver.</summary>
    public string? InstalledPath { get; init; }

    /// <summary>Versão do mod que vem no pacote do ModBridge, quando conhecida.</summary>
    public string? BundledVersion { get; init; }

    /// <summary>Avisos do jogo para o diagnóstico (ex.: outro mod que pode atrapalhar).</summary>
    public IReadOnlyList<GameNote> Notes { get; init; } = [];

    /// <summary>O mod está no disco (<see cref="InstallState.Installed"/> ou <see cref="InstallState.Outdated"/>)?</summary>
    public bool IsModInstalled => State is InstallState.Installed or InstallState.Outdated;

    /// <summary>
    /// O jogo está pronto para conectar sem instalar nada: mod no disco (<see cref="IsModInstalled"/>) ou jogo que não
    /// precisa de mod (<see cref="InstallState.NotRequired"/>).
    /// </summary>
    public bool IsReady => IsModInstalled || State == InstallState.NotRequired;
}

/// <summary>Um aviso sobre o jogo ou a instalação.</summary>
/// <param name="Id">Nome estável dentro do jogo.</param>
/// <param name="Title">O que foi conferido.</param>
/// <param name="Text">Uma frase simples.</param>
/// <param name="Warning">Pede atenção (falso = só informa).</param>
public sealed record GameNote(string Id, string Title, string Text, bool Warning);

/// <summary>Resultado de instalar ou remover o mod.</summary>
/// <param name="Success">Deu certo?</param>
/// <param name="Message">Mensagem em pt-BR para o usuário.</param>
/// <param name="InstalledPath">Arquivo instalado (nulo ao remover ou em caso de erro).</param>
public sealed record InstallResult(bool Success, string Message, string? InstalledPath);

/// <summary>Os saves de um jogo no disco.</summary>
/// <param name="Directory">A pasta.</param>
/// <param name="Files">O padrão dos arquivos (<c>*.sl2</c>), também nas subpastas.</param>
public sealed record GameSaves(string Directory, string Files);

/// <summary>Instalador que sabe onde o jogo grava: é de onde sai a cópia antes de o progresso dos amigos entrar (CONTRACTS §26.8).</summary>
public interface IGameSaves
{
    /// <summary>Onde estão; nulo = não achou.</summary>
    GameSaves? FindSaves();
}

/// <summary>Instalação assistida do mod/shim do ModBridge num jogo.</summary>
public interface IGameModInstaller
{
    /// <summary>Id do jogo: <c>minecraft</c>, <c>vrchat</c>, <c>skyrim</c>, <c>bg3</c>, <c>witcher3</c>, <c>cyberpunk</c>. Num jogo que chega por conector, o <c>game</c> do manifesto.</summary>
    string GameId { get; }

    /// <summary>Nome do jogo para mostrar.</summary>
    string DisplayName { get; }

    /// <summary>O mod sabe jogar com amigos: a sala pode abrir com o jogo ainda fechado.</summary>
    bool HasCoop => false;

    /// <summary>Procura o jogo (na pasta informada ou na padrão), o loader e o mod já instalado.</summary>
    GameInstallStatus Detect(string? gameDirectory = null);

    /// <summary>
    /// Instala (ou atualiza) o mod no alvo, removendo versões antigas. <paramref name="modFile"/> é o arquivo do mod (no
    /// Minecraft, o jar) ou a pasta com os arquivos (no Skyrim).
    /// </summary>
    Task<InstallResult> InstallAsync(GameInstallTarget target, string modFile, CancellationToken ct = default);

    /// <summary>Remove o mod do alvo.</summary>
    Task<InstallResult> UninstallAsync(GameInstallTarget target, CancellationToken ct = default);
}
