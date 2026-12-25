namespace ModBridge.Ai;

/// <summary>Log da camada de IA (o ModBridge.Scripting liga ao log dos scripts). Mensagens em português.</summary>
public interface IAiLog
{
    /// <summary>Detalhe para diagnóstico.</summary>
    void Debug(string message);

    /// <summary>Informação.</summary>
    void Info(string message);

    /// <summary>Aviso (a IA seguiu, mas algo não saiu como pedido).</summary>
    void Warning(string message);

    /// <summary>Erro.</summary>
    void Error(string message, Exception? ex = null);
}

/// <summary>Log que descarta tudo (padrão quando ninguém passa um).</summary>
public sealed class NullAiLog : IAiLog
{
    private NullAiLog()
    {
    }

    /// <summary>A instância única.</summary>
    public static NullAiLog Instance { get; } = new();

    /// <summary>Descarta.</summary>
    public void Debug(string message)
    {
    }

    /// <summary>Descarta.</summary>
    public void Info(string message)
    {
    }

    /// <summary>Descarta.</summary>
    public void Warning(string message)
    {
    }

    /// <summary>Descarta.</summary>
    public void Error(string message, Exception? ex = null)
    {
    }
}
