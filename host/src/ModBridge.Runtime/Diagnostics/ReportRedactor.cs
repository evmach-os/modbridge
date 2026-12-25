using System.Text.RegularExpressions;

namespace ModBridge.Runtime.Diagnostics;

/// <summary>
/// Tira do relatório o que é pessoal: usuário, computador, pastas, IPs, chaves, convites, e-mails e linhas que podem trazer
/// conversa. Na dúvida, tira: perder uma linha do log custa menos que vazar uma conversa.
/// </summary>
public sealed partial class ReportRedactor
{
    private readonly Regex? _names;

    /// <param name="names">Nomes a esconder (nulo = o usuário e o computador atuais).</param>
    public ReportRedactor(IEnumerable<string>? names = null)
    {
        var list = (names ?? CurrentNames())
            .Where(n => !string.IsNullOrWhiteSpace(n) && n.Trim().Length >= 2)
            .Select(n => Regex.Escape(n.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(n => n.Length)
            .ToList();
        _names = list.Count == 0 ? null : new Regex(string.Join('|', list), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>O texto sem o que é pessoal.</summary>
    public string Clean(string text)
    {
        text = InviteRegex().Replace(text, "<convite>");
        text = EmailRegex().Replace(text, "<e-mail>");
        text = UncRegex().Replace(text, @"<pasta>\");
        text = FolderRegex().Replace(text, @"<pasta>\");
        text = SecretRegex().Replace(text, "<chave>");
        text = LongTokenRegex().Replace(text, m => m.Value.Any(char.IsDigit) && m.Value.Any(char.IsLetter) ? "<chave>" : m.Value);
        text = Ipv4Regex().Replace(text, m => m.Value is "127.0.0.1" or "0.0.0.0" ? m.Value : "<ip>");
        text = Ipv6Regex().Replace(text, "<ip>");
        return _names?.Replace(text, "<nome>") ?? text;
    }

    /// <summary>Um log inteiro: linhas que podem ter conversa saem, o resto passa por <see cref="Clean"/>.</summary>
    public string CleanLog(string log)
    {
        var lines = log.Split('\n').Select(l => l.TrimEnd('\r'));
        var output = new List<string>();
        var removed = 0;
        foreach (var line in lines)
        {
            if (TalkRegex().IsMatch(line))
            {
                removed++;
                continue;
            }

            if (removed > 0)
            {
                output.Add($"[{removed} linha(s) fora: podiam conter conversa]");
                removed = 0;
            }

            output.Add(Clean(line));
        }

        if (removed > 0)
        {
            output.Add($"[{removed} linha(s) fora: podiam conter conversa]");
        }

        return string.Join(Environment.NewLine, output);
    }

    private static IEnumerable<string> CurrentNames()
    {
        yield return Environment.UserName;
        yield return Environment.MachineName;
        yield return Environment.UserDomainName;
        // A pasta do perfil pode ter outro nome (conta Microsoft).
        yield return Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/'));
    }

    [GeneratedRegex(@"\bMB1-[0-9A-Za-z]+")]
    private static partial Regex InviteRegex();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<![\\\w:])\\\\[^\\/\s""']+[\\/](?:[^\\/\r\n""'<>|:*?]+[\\/]+)*")]
    private static partial Regex UncRegex();

    [GeneratedRegex(@"(?<![A-Za-z])[A-Za-z]:[\\/]+(?:[^\\/\r\n""'<>|:*?]+[\\/]+)*")]
    private static partial Regex FolderRegex();

    [GeneratedRegex(@"(?i)(?<=\b(?:api[_-]?key|key|token|secret|senha|password|chave|authorization|bearer)\b[""']?\s*[:= ]\s*[""']?)[^\s""',;]{6,}")]
    private static partial Regex SecretRegex();

    [GeneratedRegex(@"(?<![\w-])[A-Za-z0-9+/_]{28,}={0,2}(?![\w-])")]
    private static partial Regex LongTokenRegex();

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])")]
    private static partial Regex Ipv4Regex();

    [GeneratedRegex(@"(?<![\w:])(?:[0-9a-fA-F]{1,4}:){3,7}[0-9a-fA-F:]*|(?<![\w:])[0-9a-fA-F]{1,4}::[0-9a-fA-F:]+")]
    private static partial Regex Ipv6Regex();

    [GeneratedRegex(@"(?i)\b(chat|say|said|speech|speak|heard|transcri\w*|fala|falou|disse|ouvi\w*|conversa|prompt|subtitle|legenda|mem[oó]ria|texto|message=|text=)\b")]
    private static partial Regex TalkRegex();
}
