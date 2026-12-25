namespace ModBridge.Memory;

/// <summary>Opções de um <see cref="MemoryStore"/>.</summary>
public sealed class MemoryOptions
{
    /// <summary>Nome padrão da pasta das memórias dentro da pasta de estado (<c>.state/memoria</c>).</summary>
    public const string DefaultFolderName = "memoria";

    /// <summary>Nome do banco no formato <see cref="MemoryStorage.Sqlite"/>.</summary>
    public const string DatabaseFileName = "memoria.db";

    /// <summary>
    /// Pasta das memórias: <c>&lt;projeto&gt;/.state/memoria</c>. No formato JSON, os arquivos ficam dentro dela
    /// (<c>&lt;mundo&gt;/&lt;nome&gt;.json</c>). No SQLite, o banco é <see cref="DatabasePath"/>: <c>memoria.db</c> ao lado
    /// da pasta quando ela se chama <c>memoria</c> (<c>&lt;projeto&gt;/.state/memoria.db</c>) ou dentro dela nos outros casos
    /// (passar <c>&lt;projeto&gt;/.state</c> também dá <c>&lt;projeto&gt;/.state/memoria.db</c>).
    /// </summary>
    public required string Directory { get; init; }

    /// <summary>Formato em disco (padrão: JSON).</summary>
    public MemoryStorage Storage { get; init; } = MemoryStorage.Json;

    /// <summary>
    /// Espera entre a primeira mudança e a gravação automática (as mudanças desse intervalo vão juntas). Zero ou
    /// negativo desliga a gravação automática (só <see cref="CharacterMemory.SaveAsync"/>, <see cref="MemoryStore.FlushAsync"/>
    /// e o descarte gravam). Padrão: 3 s.
    /// </summary>
    public TimeSpan AutosaveDelay { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Episódios por memória antes de compactar (passou disso, compacta em segundo plano). Padrão: 300.</summary>
    public int MaxEpisodes { get; init; } = 300;

    /// <summary>Episódios mais novos mantidos inteiros depois da compactação. Padrão: 150.</summary>
    public int KeepAfterCompaction { get; init; } = 150;

    /// <summary>Relógio (testes trocam). As datas dos episódios e das relações vêm dele.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Resume episódios antigos (IA). Nulo = sem IA: a compactação corta os episódios mais velhos e menos importantes.
    /// Pode ser trocado com o store aberto (vale para a próxima compactação).
    /// </summary>
    public MemorySummarizer? Summarizer { get; set; }

    /// <summary>
    /// Avisos do store (falha ao gravar, arquivo inválido deixado de lado, resumo que falhou). Nulo = silencioso.
    /// Chamado em qualquer thread; não deve lançar.
    /// </summary>
    public Action<string>? Log { get; init; }

    /// <summary>Caminho do banco no formato <see cref="MemoryStorage.Sqlite"/> (ver <see cref="Directory"/>).</summary>
    public string DatabasePath
    {
        get
        {
            var full = Path.GetFullPath(Directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = Path.GetDirectoryName(full);
            return string.Equals(Path.GetFileName(full), DefaultFolderName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(parent)
                ? Path.Combine(parent, DatabaseFileName)
                : Path.Combine(full, DatabaseFileName);
        }
    }

    /// <summary>Pasta padrão das memórias dentro de uma pasta de estado: <c>&lt;estado&gt;/memoria</c>.</summary>
    /// <param name="stateDirectory">Pasta de estado (ex.: <c>&lt;projeto&gt;/.state</c>).</param>
    public static string DefaultDirectory(string stateDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        return Path.Combine(Path.GetFullPath(stateDirectory), DefaultFolderName);
    }
}
