using System.Text.Json;

namespace ModBridge.Runtime.Updates;

/// <summary>As escolhas da pessoa sobre atualizar.</summary>
/// <param name="Check">Ver sozinho se há versão nova.</param>
/// <param name="Auto">Baixar e trocar ao fechar, sem perguntar.</param>
/// <param name="Betas">Avisar também dos pré-lançamentos.</param>
public sealed record UpdateOptions(bool Check = true, bool Auto = false, bool Betas = false);

/// <summary>Como terminou a última troca.</summary>
/// <param name="Text">Vazio = deu certo.</param>
public sealed record UpdateOutcome(string From, string To, string Text = "");

/// <summary>Uma versão guardada da última conferência, para o aviso não precisar da internet.</summary>
public sealed record KnownRelease(string Version, DateTimeOffset At, string Notes, long Size);

/// <summary>O que fica em <c>atualizacao.json</c>, na pasta de dados.</summary>
public sealed record UpdateState
{
    public UpdateOptions Options { get; init; } = new();

    /// <summary>A última conferência que deu certo.</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>Antes disto, não confere sozinho.</summary>
    public DateTimeOffset NextCheck { get; init; }

    /// <summary>"Ignorar esta versão".</summary>
    public string Ignored { get; init; } = "";

    /// <summary>"Depois": sem aviso até aqui.</summary>
    public DateTimeOffset LaterUntil { get; init; }

    public IReadOnlyList<KnownRelease> Releases { get; init; } = [];

    /// <summary>A pessoa ainda não viu como terminou.</summary>
    public UpdateOutcome? Outcome { get; init; }

    /// <summary>Depois de trocar de versão, falta oferecer a atualização do mod nos jogos.</summary>
    public bool OfferMods { get; init; }

    /// <summary>As pastas em que o .NET extraiu esta versão e a anterior.</summary>
    public IReadOnlyList<string> Extracted { get; init; } = [];
}

/// <summary>Lê e grava o <see cref="UpdateState"/>.</summary>
public sealed class UpdateStore(string file)
{
    private readonly Lock _lock = new();
    private UpdateState? _state;

    public UpdateState State
    {
        get
        {
            lock (_lock)
            {
                return _state ??= Load();
            }
        }
    }

    /// <summary>Muda e grava. Sem conseguir gravar, vale só até fechar.</summary>
    public void Change(Func<UpdateState, UpdateState> change)
    {
        lock (_lock)
        {
            _state = change(_state ??= Load());
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                SafeFile.Write(file, JsonSerializer.Serialize(_state));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // pasta de dados fora do ar
            }
        }
    }

    private UpdateState Load()
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(file)) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }
}
