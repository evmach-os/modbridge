namespace ModBridge.Runtime;

/// <summary>
/// Linha <c>MODBRIDGE_READY control_pipe=&lt;nome ou -&gt; control_tcp=&lt;host:porta&gt; gamelink=&lt;host:porta&gt;</c>
/// escrita pelo bridge quando todos os listeners estão abertos (CONTRACTS §3).
/// </summary>
/// <param name="ControlPipe">Nome do pipe do Control API (sem <c>\\.\pipe\</c>), ou nulo.</param>
/// <param name="ControlTcp">Endereço TCP do Control API (<c>host:porta</c>), ou nulo.</param>
/// <param name="GameLink">Endereço do Game Link (<c>host:porta</c>), ou nulo.</param>
internal sealed record BridgeReadyLine(string? ControlPipe, string? ControlTcp, string? GameLink)
{
    /// <summary>Prefixo da linha.</summary>
    public const string Prefix = "MODBRIDGE_READY";

    /// <summary>Endereço preferido do Control API: <c>pipe://nome</c> se houver pipe, senão <c>tcp://host:porta</c>.</summary>
    public string? ControlAddress => ControlPipe is not null
        ? $"pipe://{ControlPipe}"
        : ControlTcp is not null ? $"tcp://{ControlTcp}" : null;

    /// <summary>Lê a linha; falso se não for a linha de pronto.</summary>
    public static bool TryParse(string? line, out BridgeReadyLine ready)
    {
        ready = new BridgeReadyLine(null, null, null);
        if (line is null)
        {
            return false;
        }

        var text = line.Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)
            || (text.Length > Prefix.Length && !char.IsWhiteSpace(text[Prefix.Length])))
        {
            return false;
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in text[Prefix.Length..].Split(' ', '\t').Where(p => p.Length > 0))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            fields[part[..eq]] = part[(eq + 1)..];
        }

        ready = new BridgeReadyLine(
            NormalizePipe(fields.GetValueOrDefault("control_pipe")),
            NullIfDash(fields.GetValueOrDefault("control_tcp")),
            NullIfDash(fields.GetValueOrDefault("gamelink")));
        return true;
    }

    private static string? NullIfDash(string? value) =>
        string.IsNullOrWhiteSpace(value) || value == "-" ? null : value;

    private static string? NormalizePipe(string? value)
    {
        value = NullIfDash(value);
        if (value is null)
        {
            return null;
        }

        if (value.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var idx = value.LastIndexOf('\\');
            value = value[(idx + 1)..];
        }

        if (value.StartsWith("pipe://", StringComparison.OrdinalIgnoreCase))
        {
            value = value["pipe://".Length..];
        }

        return value.Length == 0 ? null : value;
    }
}
