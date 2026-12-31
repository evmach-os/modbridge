namespace ModBridge.Installers;

/// <summary>Um jogo que chega por conector, seja qual for o jeito de instalar.</summary>
public interface IConnectorGame : IGameModInstaller
{
    /// <summary>O manifesto, já conferido.</summary>
    ConnectorManifest Manifest { get; }

    /// <summary>A pasta do jogo que a pessoa escolheu. Quem não deixa escolher ignora.</summary>
    string? ChosenDirectory
    {
        get => null;
        set { }
    }

    /// <summary>O que instalar, entre os arquivos do conector; nulo = não está ali.</summary>
    /// <param name="folder">A pasta dos arquivos do jogo.</param>
    string? FindPayload(string folder);

    /// <summary>Abre o jogo do jeito que o mod dele precisa.</summary>
    InstallResult Launch();
}
