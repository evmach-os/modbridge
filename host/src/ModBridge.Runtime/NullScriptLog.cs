using ModBridge.Scripting;

namespace ModBridge.Runtime;

/// <summary>Log que descarta tudo (quando ninguém informou um).</summary>
internal sealed class NullScriptLog : IScriptLog
{
    public static readonly NullScriptLog Instance = new();

    private NullScriptLog()
    {
    }

    public void Write(ScriptLogLevel level, string message)
    {
    }

    public IScriptLog ForCategory(string category) => this;
}
