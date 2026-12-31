namespace ModBridge.Installers;

/// <summary>Uma versão do jogo que o conector conhece.</summary>
/// <param name="Label">A versão, como a pessoa a conhece.</param>
/// <param name="Stamp">Data da compilação e tamanho na memória (<see cref="ExecutableStamp"/>), quando o executável diz sempre a mesma versão. Nulo: vale a do arquivo.</param>
public sealed record ConnectorVersion(string Label, string? Stamp);

/// <summary>
/// O <c>manifest.json</c> de um conector: tudo o que o ModBridge precisa saber de um jogo para achá-lo, instalar o mod e mostrá-lo na tela.
/// Só dados: quem lê e confere é o <see cref="ConnectorReader"/>. Formato: <c>docs/CONTRACTS.md</c>, "Manifesto do conector".
/// </summary>
public sealed record ConnectorManifest
{
    /// <summary>A pasta dos arquivos do jogo, no pacote do conector.</summary>
    public const string FilesFolder = "mod";

    /// <summary>Nome completo do jogo, tudo junto. Não muda depois de publicado.</summary>
    public required string Id { get; init; }

    /// <summary>Nome curto, já em uso nas sessões, nos mods e nas pastas de dados. Sem ele no arquivo, vale o <see cref="Id"/>.</summary>
    public required string Game { get; init; }

    /// <summary>Nome para mostrar.</summary>
    public required string Name { get; init; }

    /// <summary>Versão do conector. A de um que não foi publicado é <c>0.0.0</c>.</summary>
    public required string Version { get; init; }

    /// <summary>Jeito de instalar.</summary>
    public required string Kind { get; init; }

    /// <summary>
    /// A pasta de onde o manifesto foi lido. Os arquivos do jogo ficam em <see cref="FilesFolder"/>, dentro dela. Vazia: veio do catálogo, e o
    /// conector ainda não está neste computador.
    /// </summary>
    public required string Source { get; init; }

    /// <summary>O jogo procura os arquivos dele a partir da pasta de cima, e não da do executável.</summary>
    public bool StartsAtRoot { get; init; }

    /// <summary>Como achar o jogo.</summary>
    public required GameFind Find { get; init; }

    /// <summary>App id na Steam.</summary>
    public string Steam => Find.Steam;

    /// <summary>Pasta do jogo em <c>steamapps\common</c>.</summary>
    public string Folder => Find.Folder;

    /// <summary>Executável, em <see cref="To"/>.</summary>
    public string Executable => Find.Executable;

    /// <summary>As versões conhecidas do jogo; a primeira é a que se recomenda.</summary>
    public required IReadOnlyList<ConnectorVersion> Versions { get; init; }

    /// <summary>Pasta do executável e das DLLs, dentro da do jogo; vazia = a própria.</summary>
    public string To => Find.To;

    /// <summary>DLL que o jogo carrega sozinho.</summary>
    public string Proxy { get; init; } = string.Empty;

    /// <summary>DLL do ModBridge, que a proxy abre.</summary>
    public string Mod { get; init; } = string.Empty;

    /// <summary>Outros programas nossos que vão junto.</summary>
    public IReadOnlyList<string> Programs { get; init; } = [];

    /// <summary>Instalar muda algo fora do mod: só com o sim da pessoa.</summary>
    public bool AsksBeforeInstall { get; init; }

    /// <summary>Extensão dos saves (<c>*.sav</c>).</summary>
    public string SavePattern { get; init; } = string.Empty;

    /// <summary>Por que o mod deste jogo não pode ser baixado; nulo = pode. Quem o compila continua usando o seu.</summary>
    public string? NoPackage { get; init; }

    /// <summary>Joga em VR.</summary>
    public bool Vr { get; init; }

    /// <summary>O VR ainda está em desenvolvimento: a tela avisa, e a pessoa pode ligá-lo mesmo assim.</summary>
    public bool VrInProgress { get; init; }

    /// <summary>Tem co-op.</summary>
    public bool Coop { get; init; }

    /// <summary>Nível do progresso dividido (0 a 4).</summary>
    public int Progress { get; init; }

    /// <summary>O que o jogo sabe fazer, pelos nomes de <c>CapabilityNames</c>.</summary>
    public IReadOnlyList<string> Abilities { get; init; } = [];

    /// <summary>Palavras que, no código de um projeto, indicam este jogo.</summary>
    public IReadOnlyList<string> Words { get; init; } = [];

    /// <summary>Há exemplos deste jogo: ele aparece sempre nos filtros das galerias.</summary>
    public bool Gallery { get; init; }

    /// <summary>O que só este jogo tem a escolher.</summary>
    public IReadOnlyList<GameChoice> Choices { get; init; } = [];

    /// <summary>O que a pessoa precisa saber antes de instalar.</summary>
    public string Notice { get; init; } = string.Empty;

    /// <summary>Título do aviso, ou nulo.</summary>
    public string? NoticeTitle { get; init; }

    /// <summary>A situação de quem está instalado, ou nulo.</summary>
    public string? InstalledText { get; init; }

    /// <summary>O que dizer depois de remover, ou nulo.</summary>
    public string? RemovedText { get; init; }

    /// <summary>O que fazer se algo nosso mudou e ficou na pasta, ou nulo.</summary>
    public string? KeptText { get; init; }

    /// <summary>Os textos da tela Jogar.</summary>
    public GameScreen Screen { get; init; } = new(string.Empty, string.Empty, string.Empty);
}

/// <summary>Os textos e o desenho de um jogo que entra por DLL, na tela Jogar.</summary>
/// <param name="Note">O que a pessoa precisa saber com o mod instalado.</param>
/// <param name="Dlss">O que o DLSS faz neste jogo.</param>
/// <param name="Frames">O que os quadros gerados fazem neste jogo.</param>
/// <param name="Play">O botão de jogar.</param>
/// <param name="InstallAndPlay">O botão que confirma a instalação, quando ela pede o sim da pessoa.</param>
/// <param name="DlssFill">O mesmo de <paramref name="Dlss"/> com a janela sem bordas; nulo = igual.</param>
/// <param name="Fill">A janela sem bordas é uma escolha.</param>
/// <param name="Latency">A baixa latência é uma escolha.</param>
/// <param name="Removing">O que muda ao remover o mod; nulo = nada a dizer.</param>
/// <param name="Art">A faixa do jogo, em <c>data:</c>; nulo = a do programa.</param>
public sealed record GameScreen(
    string Note,
    string Dlss,
    string Frames,
    string Play = "Jogar",
    string InstallAndPlay = "Instalar e jogar",
    string? DlssFill = null,
    bool Fill = false,
    bool Latency = true,
    string? Removing = null,
    string? Art = null);

/// <summary>Um manifesto que o ModBridge não aceita, e por quê.</summary>
/// <param name="Folder">Nome da pasta do conector.</param>
/// <param name="Reason">O motivo, em português.</param>
public sealed record RefusedConnector(string Folder, string Reason);
