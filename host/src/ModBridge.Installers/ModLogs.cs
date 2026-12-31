using System.Globalization;
using System.Text.RegularExpressions;

namespace ModBridge.Installers;

/// <summary>A última vez que o jogo abriu com o ModBridge, pelos logs das DLLs.</summary>
/// <param name="At">Quando a proxy foi carregada.</param>
/// <param name="On">O ModBridge ligou.</param>
/// <param name="Reason">Motivo, em linguagem simples, se não ligou (ou se ligou e parou).</param>
/// <param name="VrOn">O VR ligou (nulo = os logs não dizem).</param>
/// <param name="VrReason">Motivo do VR não ter ligado.</param>
/// <param name="LogFile">De onde veio.</param>
public sealed record ModStart(DateTime At, bool On, string? Reason, bool? VrOn, string? VrReason, string LogFile);

/// <summary>
/// Lê os logs das DLLs: <c>modbridge.log</c> (<c>data [quem] mensagem</c>, hora local) e <c>modbridge-&lt;jogo&gt;.log</c>
/// (<c>dataZ NÍVEL thread alvo: mensagem</c>, em UTC). As linhas do VR (mb-vr-d3d12) valem nos dois.
/// </summary>
internal static partial class ModLogs
{
    private const int TailBytes = 256 * 1024;

    /// <summary>A abertura mais recente entre os <c>modbridge.log</c> dados, completada com o log da leitura. Nulo = nenhuma.</summary>
    public static ModStart? LastStart(IEnumerable<string> proxyLogs, string gameLog, string executable, string payload)
    {
        var last = proxyLogs.Select(f => ParseProxy(Tail(f), f, executable, payload)).OfType<ModStart>().MaxBy(s => s.At);
        return last is null ? null : WithGameLog(last, Tail(gameLog));
    }

    internal static ModStart? ParseProxy(IReadOnlyList<string> lines, string file, string executable, string payload)
    {
        ModStart? start = null;
        foreach (var line in lines)
        {
            if (ProxyLine().Match(line) is not { Success: true } m
                || !DateTime.TryParseExact(m.Groups["at"].Value, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at))
            {
                continue;
            }

            var who = m.Groups["who"].Value;
            var text = m.Groups["text"].Value.Trim();
            if (who == "proxy" && text.StartsWith("proxy carregada", StringComparison.Ordinal))
            {
                // O log da pasta de dados é o mesmo para qualquer jogo.
                start = text.Contains(executable, StringComparison.OrdinalIgnoreCase)
                    ? new ModStart(at, false, null, null, null, file)
                    : null;
                continue;
            }

            if (start is null)
            {
                continue;
            }

            if (who == "proxy")
            {
                if (text.EndsWith(".dll ligada", StringComparison.Ordinal))
                {
                    start = start with { On = true };
                }
                else if (After(text, "o jogo segue sem o ModBridge: ") is { } missing)
                {
                    start = start with { Reason = Simple(missing, payload) };
                }
                else if (text.Contains("ficou desligada", StringComparison.Ordinal))
                {
                    start = start with { Reason = start.Reason ?? "A DLL do ModBridge se desligou sem dizer o motivo." };
                }
            }
            else if (After(text, "desligado: ") is { } reason)
            {
                start = start with { Reason = Simple(reason, payload) };
            }
            else
            {
                start = Vr(start, text);
            }
        }

        return start;
    }

    internal static ModStart WithGameLog(ModStart start, IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (GameLine().Match(line) is not { Success: true } m
                || !DateTimeOffset.TryParse(m.Groups["at"].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                || at.LocalDateTime < start.At)
            {
                continue;
            }

            var text = m.Groups["text"].Value.Trim();
            if (After(text, "leitura desligada: ") is { } reason)
            {
                start = start with { Reason = $"A leitura do jogo parou ({reason})." };
            }
            else if (text.StartsWith("a leitura do jogo parou", StringComparison.Ordinal))
            {
                start = start with { Reason = "A leitura do jogo parou por um erro interno." };
            }
            else
            {
                start = Vr(start, text);
            }
        }

        return start;
    }

    private static ModStart Vr(ModStart start, string text)
    {
        const string Retrying = ". Tentando de novo sozinho";
        if (text == "a imagem do jogo está no headset")
        {
            return start with { VrOn = true, VrReason = null };
        }

        if (text.StartsWith("VR ligado", StringComparison.Ordinal))
        {
            // Ainda não é imagem no headset.
            return start with { VrOn = false, VrReason = "O headset não chegou a mostrar a imagem." };
        }

        if (text.EndsWith(Retrying, StringComparison.Ordinal))
        {
            return start with { VrOn = false, VrReason = Simple(text[..^Retrying.Length]) };
        }

        // Desligar a pedido ou fechar o jogo não é falha: fica o que valia antes.
        return After(text, "VR desligado: ") is { } reason && reason != "o jogo está como antes"
            ? start with { VrOn = false, VrReason = Simple(reason.Split(". O jogo segue na tela normal")[0]) }
            : start;
    }

    private static string? After(string text, string prefix) => text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : null;

    /// <summary>Troca os motivos conhecidos por uma frase simples; os outros ficam como a DLL escreveu.</summary>
    private static string Simple(string reason, string payload = "DLL do ModBridge") => reason switch
    {
        "" => "A DLL do ModBridge não disse o motivo.",
        _ when reason.Contains("versão desconhecida", StringComparison.Ordinal) || reason.Contains("executável carregado não é", StringComparison.Ordinal) =>
            "O ModBridge não conhece esta versão do jogo.",
        _ when reason.Contains("não está na pasta", StringComparison.Ordinal) =>
            $"Falta a {payload} na pasta do jogo (o antivírus pode ter tirado). Repare a instalação.",
        _ when reason.Contains("não carregou", StringComparison.Ordinal) || reason.Contains("modbridge_start", StringComparison.Ordinal) =>
            $"O Windows não conseguiu carregar a {payload}. Repare a instalação.",
        _ => char.ToUpper(reason[0], CultureInfo.CurrentCulture) + reason[1..].TrimEnd('.') + ".",
    };

    /// <summary>Final do arquivo; o jogo pode estar escrevendo nele.</summary>
    private static string[] Tail(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(-Math.Min(stream.Length, TailBytes), SeekOrigin.End);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"^(?<at>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}) \[(?<who>[^\]]+)\] (?<text>.+)$")]
    private static partial Regex ProxyLine();

    [GeneratedRegex(@"^(?<at>\d{4}-\d\d-\d\dT\S+Z)\s+(?:ERROR|WARN|INFO|DEBUG|TRACE)\s+.*?\w+(?:::\w+)*: (?<text>.+)$")]
    private static partial Regex GameLine();
}
