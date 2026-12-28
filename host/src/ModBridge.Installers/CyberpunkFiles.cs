using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ModBridge.Installers;

/// <summary>
/// O que o ModBridge pôs em <c>bin\x64</c> (<c>modbridge-install.json</c>), com o hash de cada arquivo. Só o que está aqui, com um
/// dos hashes anotados, pode ser trocado ou apagado. É gravado <b>antes</b> da cópia, com <see cref="Pending"/>: se ela parar no
/// meio, a próxima instalação ou remoção ainda sabe o que é nosso.
/// </summary>
internal sealed class CyberpunkManifest
{
    /// <summary>Nome do manifesto, em <c>bin\x64</c>.</summary>
    public const string FileName = "modbridge-install.json";

    /// <summary>Manifesto do <c>games/cyberpunk/scripts/deploy-dev.ps1</c>: <c>{ "arquivo.dll": "HASH" }</c>.</summary>
    public const string DevFileName = "modbridge-dev.json";

    /// <summary>Final das cópias temporárias.</summary>
    public const string TempSuffix = ".modbridge-tmp";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Versão do formato.</summary>
    public int Schema { get; set; } = 1;

    /// <summary>Versão do ModBridge que instalou.</summary>
    public string? Version { get; set; }

    /// <summary>Quando (UTC).</summary>
    public DateTime InstalledAt { get; set; }

    /// <summary>Versão do executável do jogo naquele dia.</summary>
    public string? GameVersion { get; set; }

    /// <summary>A cópia começou e não terminou.</summary>
    public bool Pending { get; set; }

    /// <summary>Arquivos.</summary>
    public List<Entry> Files { get; set; } = [];

    /// <summary>Veio do <c>deploy-dev.ps1</c>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FromDev { get; private set; }

    /// <summary>Um arquivo nosso.</summary>
    public sealed class Entry
    {
        /// <summary>Nome em <c>bin\x64</c>.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>SHA-256 do que foi copiado.</summary>
        public string Sha256 { get; set; } = string.Empty;

        /// <summary>Hashes de versões nossas que ainda podem estar lá (atualização que parou no meio).</summary>
        public List<string> Older { get; set; } = [];

        /// <summary>O conteúdo é nosso?</summary>
        public bool Owns(string hash) => Same(Sha256, hash) || Older.Any(o => Same(o, hash));

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A entrada de um arquivo, ou nulo.</summary>
    public Entry? Find(string name) => Files.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Lê o nosso manifesto; sem ele, o do <c>deploy-dev.ps1</c>. Nulo = nenhum que dê para ler.</summary>
    public static CyberpunkManifest? Load(string bin)
    {
        var own = Read(Path.Combine(bin, FileName), text => JsonSerializer.Deserialize<CyberpunkManifest>(text, s_json));
        var dev = Read(Path.Combine(bin, DevFileName), text => new CyberpunkManifest
        {
            FromDev = true,
            InstalledAt = File.GetLastWriteTimeUtc(Path.Combine(bin, DevFileName)),
            Files = [.. (JsonSerializer.Deserialize<Dictionary<string, string>>(text) ?? []).Select(p => new Entry { Name = p.Key, Sha256 = p.Value })],
        });
        if (own is null || dev is null)
        {
            return own ?? dev;
        }

        // Os dois: a troca do manifesto de desenvolvimento pelo nosso parou no meio.
        foreach (var file in dev.Files)
        {
            if (own.Find(file.Name) is { } mine)
            {
                mine.Older.Add(file.Sha256);
            }
            else
            {
                own.Files.Add(file);
            }
        }

        return own;
    }

    /// <summary>Grava de uma vez (arquivo temporário e troca).</summary>
    public void Save(string bin)
    {
        var path = Path.Combine(bin, FileName);
        var temp = path + TempSuffix;
        File.WriteAllText(temp, JsonSerializer.Serialize(this, s_json));
        File.Move(temp, path, overwrite: true);
    }

    private static CyberpunkManifest? Read(string path, Func<string, CyberpunkManifest?> parse)
    {
        try
        {
            if (!File.Exists(path) || parse(File.ReadAllText(path)) is not { } manifest)
            {
                return null;
            }

            // Só nomes simples de DLL: o manifesto decide o que é apagado e não pode apontar para fora da pasta.
            manifest.Files = [.. (manifest.Files ?? []).Where(f => f is { Name.Length: > 0, Sha256.Length: 64 } && IsPlainDll(f.Name))];
            foreach (var file in manifest.Files)
            {
                file.Older ??= [];
            }

            return manifest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Nome de DLL sem pasta?</summary>
    internal static bool IsPlainDll(string name) =>
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>SHA-256 lido agora, sem cache: decide o que pode ser trocado ou apagado.</summary>
    public static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}

/// <summary>
/// A chave <c>enabled</c> do <c>%LOCALAPPDATA%\ModBridge\cyberpunk\vr.toml</c>: verdadeiro = VR, falso = monitor. Quem lê o arquivo é a
/// DLL dentro do jogo; aqui só essa linha muda, e as outras chaves e os comentários ficam como estão.
/// </summary>
internal static partial class CyberpunkVrConfig
{
    private const string StartSection = "start";
    private const string MonitorSection = "monitor";

    private const string NewFile = "# VR do ModBridge no Cyberpunk 2077: true = VR, false = monitor. O Studio muda esta linha.\r\n";

    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>VR ligado? Nulo = nunca escolhido (sem arquivo ou sem a chave), que vale como monitor.</summary>
    public static bool? Get(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }

            var lines = Split(s_utf8.GetString(File.ReadAllBytes(file)).TrimStart('\uFEFF'));
            var at = FindKey(lines);
            return at < 0 ? null : EnabledLine().Match(lines[at]).Groups["value"].Value == "true";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>O que acontece ao abrir o jogo em VR (<c>[start]</c>). Sem arquivo ou sem a chave, o padrão da DLL.</summary>
    public static CyberpunkVrStart GetStart(string file)
    {
        try
        {
            var lines = File.Exists(file) ? Split(s_utf8.GetString(File.ReadAllBytes(file))) : [];
            string? Value(string key) => ReadKey(lines, StartSection, key);
            return new CyberpunkVrStart(Value("continue_last") != "false", Value("menu") is "\"monitor\"" or "'monitor'",
                long.TryParse(Value("enter"), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new CyberpunkVrStart(true, false, 0);
        }
    }

    /// <summary>Grava <c>[start]</c>, sem mexer no resto do arquivo.</summary>
    public static void SetStart(string file, CyberpunkVrStart start) => Put(file,
        (StartSection, "continue_last", start.ContinueLast ? "true" : "false"),
        (StartSection, "menu", start.MenuOnMonitor ? "\"monitor\"" : "\"headset\""),
        (StartSection, "enter", start.Enter.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Como se joga em VR. Sem arquivo ou sem a chave, o padrão da DLL.</summary>
    public static CyberpunkVrPlay GetPlay(string file)
    {
        try
        {
            var lines = File.Exists(file) ? Split(s_utf8.GetString(File.ReadAllBytes(file))) : [];
            return new CyberpunkVrPlay(ReadKey(lines, "stereo", "mode") is "\"depth\"" or "'depth'", ReadKey(lines, "comfort", "walk") is "\"hand\"" or "'hand'",
                OneOf(ReadKey(lines, "comfort", "hud"), CyberpunkVrPlay.HudChoices),
                OneOf(ReadKey(lines, "frames", "ratio"), CyberpunkVrPlay.FrameChoices), OneOf(ReadKey(lines, "dlss", "mode"), CyberpunkVrPlay.DlssChoices),
                ReadKey(lines, "dlss", "from") is not ("\"game\"" or "'game'"), OneOf(ReadKey(lines, "latency", "mode"), CyberpunkVrPlay.LatencyChoices));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new CyberpunkVrPlay(false, false, CyberpunkVrPlay.HudChoices[0], CyberpunkVrPlay.FrameChoices[0], CyberpunkVrPlay.DlssChoices[0], true, CyberpunkVrPlay.LatencyChoices[0]);
        }
    }

    /// <summary>Um valor que a DLL não conhece vale o padrão, como nela.</summary>
    private static string OneOf(string? value, IReadOnlyList<string> choices) =>
        value?.Trim('"', '\'') is { } name && choices.Contains(name) ? name : choices[0];

    private static string Known(string value, IReadOnlyList<string> choices) =>
        choices.Contains(value) ? $"\"{value}\"" : throw new ArgumentException($"Opção desconhecida: {value}", nameof(value));

    /// <summary>O que vale com o jogo no monitor (<c>[monitor]</c>). Sem arquivo ou sem a chave, tudo como o jogo faz.</summary>
    public static CyberpunkMonitorPlay GetMonitor(string file)
    {
        try
        {
            var lines = File.Exists(file) ? Split(s_utf8.GetString(File.ReadAllBytes(file))) : [];
            string? Value(string key) => ReadKey(lines, MonitorSection, key);
            return new CyberpunkMonitorPlay(OneOf(Value("frames"), CyberpunkMonitorPlay.FrameChoices), OneOf(Value("dlss"), CyberpunkVrPlay.DlssChoices),
                Value("dlss_from") is "\"mod\"" or "'mod'", OneOf(Value("latency"), CyberpunkMonitorPlay.LatencyChoices));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new CyberpunkMonitorPlay();
        }
    }

    /// <summary>Grava só o que não é nulo, sem mexer no resto do arquivo. Vale na hora, mesmo com o jogo aberto.</summary>
    public static void SetMonitor(string file, string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null)
    {
        List<(string, string, string)> changes = [];
        if (frames is not null)
        {
            changes.Add((MonitorSection, "frames", Known(frames, CyberpunkMonitorPlay.FrameChoices)));
        }

        if (dlss is not null)
        {
            changes.Add((MonitorSection, "dlss", Known(dlss, CyberpunkVrPlay.DlssChoices)));
        }

        if (ownDlss is { } own)
        {
            changes.Add((MonitorSection, "dlss_from", own ? "\"mod\"" : "\"game\""));
        }

        if (latency is not null)
        {
            changes.Add((MonitorSection, "latency", Known(latency, CyberpunkMonitorPlay.LatencyChoices)));
        }

        Put(file, [.. changes]);
    }

    /// <summary>Grava só o que não é nulo, sem mexer no resto do arquivo. Vale na hora, mesmo com o jogo aberto.</summary>
    public static void SetPlay(string file, bool? performance, bool? walkByHand, string? hud, string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null)
    {
        List<(string, string, string)> changes = [];
        if (performance is { } fast)
        {
            changes.Add(("stereo", "mode", fast ? "\"depth\"" : "\"full\""));
        }

        if (walkByHand is { } hand)
        {
            changes.Add(("comfort", "walk", hand ? "\"hand\"" : "\"head\""));
        }

        if (hud is not null)
        {
            changes.Add(("comfort", "hud", Known(hud, CyberpunkVrPlay.HudChoices)));
        }

        if (frames is not null)
        {
            changes.Add(("frames", "ratio", Known(frames, CyberpunkVrPlay.FrameChoices)));
        }

        if (dlss is not null)
        {
            changes.Add(("dlss", "mode", Known(dlss, CyberpunkVrPlay.DlssChoices)));
        }

        if (ownDlss is { } own)
        {
            changes.Add(("dlss", "from", own ? "\"mod\"" : "\"game\""));
        }

        if (latency is not null)
        {
            changes.Add(("latency", "mode", Known(latency, CyberpunkVrPlay.LatencyChoices)));
        }

        Put(file, [.. changes]);
    }

    private static string? ReadKey(List<string> lines, string section, string key) =>
        Find(lines, section, key) is var (_, at) && at >= 0 ? StartLine().Match(lines[at]).Groups["value"].Value : null;

    private static void Put(string file, params (string Section, string Key, string Value)[] changes)
    {
        var text = File.Exists(file) ? s_utf8.GetString(File.ReadAllBytes(file)) : NewFile + "enabled = false\r\n";
        var end = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = Split(text);
        foreach (var (name, key, value) in changes)
        {
            One(name, key, value);
        }

        Write(file, string.Concat(lines));

        void One(string name, string key, string value)
        {
            var (section, at) = Find(lines, name, key);
            if (at >= 0)
            {
                var m = StartLine().Match(lines[at]);
                lines[at] = m.Groups["key"].Value + value + m.Groups["rest"].Value;
                return;
            }

            if (section < 0)
            {
                if (lines.Count > 0 && !lines[^1].EndsWith('\n'))
                {
                    lines[^1] += end;
                }

                lines.Add($"[{name}]{end}");
                section = lines.Count - 1;
            }
            else if (!lines[section].EndsWith('\n'))
            {
                lines[section] += end;
            }

            lines.Insert(section + 1, $"{key} = {value}{end}");
        }
    }

    /// <summary>A linha da seção e a da chave nela, ou -1.</summary>
    private static (int Section, int At) Find(List<string> lines, string name, string key)
    {
        var section = lines.FindIndex(l => SectionLine().IsMatch(l) && l.Split('#')[0].Trim() == $"[{name}]");
        if (section < 0)
        {
            return (-1, -1);
        }

        for (var i = section + 1; i < lines.Count && !SectionLine().IsMatch(lines[i]); i++)
        {
            if (StartLine().Match(lines[i]) is { Success: true } m && m.Groups["name"].Value == key)
            {
                return (section, i);
            }
        }

        return (section, -1);
    }

    /// <summary>Grava a escolha (arquivo temporário e troca).</summary>
    public static void Set(string file, bool enabled)
    {
        var value = enabled ? "true" : "false";
        var text = File.Exists(file) ? s_utf8.GetString(File.ReadAllBytes(file)) : NewFile + $"enabled = {value}\r\n";
        var mark = text.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        var lines = Split(text[mark.Length..]);
        var at = FindKey(lines);
        if (at >= 0)
        {
            var m = EnabledLine().Match(lines[at]);
            lines[at] = m.Groups["key"].Value + value + m.Groups["rest"].Value;
        }
        else
        {
            // Antes de qualquer [seção]: depois dela, a chave seria da seção.
            lines.Insert(0, $"enabled = {value}" + (text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n"));
        }

        Write(file, mark + string.Concat(lines));
    }

    private static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + CyberpunkManifest.TempSuffix;
        File.WriteAllBytes(temp, s_utf8.GetBytes(text));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Linhas com o próprio fim de linha, para gravar de volta sem mudar nada.</summary>
    private static List<string> Split(string text) => [.. AnyLine().Matches(text).Select(m => m.Value)];

    /// <summary>Linha da chave no começo do arquivo (fora de seções e de textos de várias linhas), ou -1.</summary>
    private static int FindKey(List<string> lines)
    {
        string? inside = null;
        for (var i = 0; i < lines.Count; i++)
        {
            if (inside is null)
            {
                if (SectionLine().IsMatch(lines[i]))
                {
                    return -1;
                }

                if (EnabledLine().IsMatch(lines[i]))
                {
                    return i;
                }
            }

            if (inside is null && lines[i].TrimStart().StartsWith('#'))
            {
                continue;
            }

            foreach (Match quote in MultilineQuote().Matches(lines[i]))
            {
                inside = inside is null ? quote.Value : inside == quote.Value ? null : inside;
            }
        }

        return -1;
    }

    [GeneratedRegex(@"[^\n]*\n|[^\n]+$")]
    private static partial Regex AnyLine();

    [GeneratedRegex(@"^(?<key>[ \t]*(?:enabled|""enabled""|'enabled')[ \t]*=[ \t]*)(?<value>[^\s#]*)(?<rest>[\s\S]*)$")]
    private static partial Regex EnabledLine();

    [GeneratedRegex(@"^(?<key>[ \t]*(?<name>[a-z_]+)[ \t]*=[ \t]*)(?<value>""[^""\r\n]*""|'[^'\r\n]*'|[^\s#]*)(?<rest>[\s\S]*)$")]
    private static partial Regex StartLine();

    [GeneratedRegex(@"^\s*\[\[?[^\[\]]+\]\]?\s*(#.*)?$")]
    private static partial Regex SectionLine();

    [GeneratedRegex("\"\"\"|'''")]
    private static partial Regex MultilineQuote();
}

/// <summary>Como o VR começa: <c>[start]</c> do <c>vr.toml</c>.</summary>
/// <param name="ContinueLast">O último save abre sozinho, com 5 segundos para escolher outro.</param>
/// <param name="MenuOnMonitor">O headset só liga dentro da partida.</param>
/// <param name="Enter">Mudar o número liga o VR de novo com o jogo aberto.</param>
public sealed record CyberpunkVrStart(bool ContinueLast, bool MenuOnMonitor, long Enter);

/// <summary>Como se joga em VR: <c>[stereo]</c> e <c>[comfort]</c> do <c>vr.toml</c>.</summary>
/// <param name="Performance">O jogo desenha um olho e o outro é reconstruído; senão, desenha os dois.</param>
/// <param name="WalkByHand">Anda para onde a mão do analógico aponta; senão, para onde a pessoa olha.</param>
/// <param name="Hud">Onde fica o HUD: na mão sem arma, com a aparência do jogo (<c>wrist</c>), em holograma ou como relógio, ou sempre à vista.</param>
/// <param name="Frames">Quadros gerados para cada tantos do jogo: a Reprojeção, do ModBridge, ou <c>nvidia</c>. Os do próprio jogo não chegam ao headset.</param>
/// <param name="Dlss">O modo do DLSS; <c>game</c> = o do menu do jogo.</param>
/// <param name="OwnDlss">Quem amplia é o DLSS do ModBridge; senão, o do jogo.</param>
/// <param name="Latency">Baixa latência: a do ModBridge, ela com Boost, nenhuma ou a do jogo.</param>
public sealed record CyberpunkVrPlay(bool Performance, bool WalkByHand, string Hud, string Frames, string Dlss, bool OwnDlss, string Latency)
{
    /// <summary>O primeiro é o padrão.</summary>
    public static IReadOnlyList<string> HudChoices { get; } = ["wrist", "hologram", "watch", "screen"];

    /// <summary>O primeiro é o padrão.</summary>
    public static IReadOnlyList<string> FrameChoices { get; } = ["off", "1:1", "2:3", "1:2", "1:3", "auto", "nvidia"];

    /// <summary>O primeiro é o padrão.</summary>
    public static IReadOnlyList<string> DlssChoices { get; } = ["game", "dlaa", "quality", "balanced", "performance", "ultra"];

    /// <summary>O primeiro é o padrão.</summary>
    public static IReadOnlyList<string> LatencyChoices { get; } = ["on", "boost", "off", "game"];
}

/// <summary>O jogo no monitor, com o VR desligado. O padrão é tudo como o jogo faz.</summary>
/// <param name="Frames">Um quadro gerado para cada um do jogo: pela NVIDIA, pela Reprojeção do ModBridge ou como no menu do jogo.</param>
/// <param name="Dlss">O modo do DLSS; <c>game</c> = o do menu do jogo.</param>
/// <param name="OwnDlss">Quem amplia é o DLSS do ModBridge; senão, o do jogo.</param>
/// <param name="Latency">Baixa latência: a do jogo, a do ModBridge, ela com Boost ou nenhuma.</param>
public sealed record CyberpunkMonitorPlay(string Frames = "game", string Dlss = "game", bool OwnDlss = false, string Latency = "game")
{
    /// <summary>O primeiro é o padrão.</summary>
    public static IReadOnlyList<string> FrameChoices { get; } = ["game", "nvidia", "reprojection"];

    /// <summary>O primeiro é o padrão.</summary>
    public static IReadOnlyList<string> LatencyChoices { get; } = ["game", "on", "boost", "off"];
}

/// <summary>A última vez que o jogo abriu com o ModBridge, pelos logs das DLLs.</summary>
/// <param name="At">Quando a proxy foi carregada.</param>
/// <param name="On">O ModBridge ligou.</param>
/// <param name="Reason">Motivo, em linguagem simples, se não ligou (ou se ligou e parou).</param>
/// <param name="VrOn">O VR ligou (nulo = os logs não dizem).</param>
/// <param name="VrReason">Motivo do VR não ter ligado.</param>
/// <param name="LogFile">De onde veio.</param>
public sealed record CyberpunkStart(DateTime At, bool On, string? Reason, bool? VrOn, string? VrReason, string LogFile);

/// <summary>
/// Lê os logs das DLLs: <c>modbridge.log</c> (<c>data [quem] mensagem</c>, hora local) e <c>modbridge-cyberpunk.log</c>
/// (<c>dataZ NÍVEL thread alvo: mensagem</c>, em UTC). As linhas do VR (mb-vr-d3d12) valem nos dois.
/// </summary>
internal static partial class CyberpunkLogs
{
    private const int TailBytes = 256 * 1024;

    /// <summary>A abertura mais recente entre os <c>modbridge.log</c> dados, completada com o log da leitura. Nulo = nenhuma.</summary>
    public static CyberpunkStart? LastStart(IEnumerable<string> proxyLogs, string gameLog)
    {
        var last = proxyLogs.Select(f => ParseProxy(Tail(f), f)).OfType<CyberpunkStart>().MaxBy(s => s.At);
        return last is null ? null : WithGameLog(last, Tail(gameLog));
    }

    internal static CyberpunkStart? ParseProxy(IReadOnlyList<string> lines, string file)
    {
        CyberpunkStart? start = null;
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
                start = text.Contains(CyberpunkInstaller.GameExecutable, StringComparison.OrdinalIgnoreCase)
                    ? new CyberpunkStart(at, false, null, null, null, file)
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
                    start = start with { Reason = Simple(missing) };
                }
                else if (text.Contains("ficou desligada", StringComparison.Ordinal))
                {
                    start = start with { Reason = start.Reason ?? "A DLL do ModBridge se desligou sem dizer o motivo." };
                }
            }
            else if (After(text, "desligado: ") is { } reason)
            {
                start = start with { Reason = Simple(reason) };
            }
            else
            {
                start = Vr(start, text);
            }
        }

        return start;
    }

    internal static CyberpunkStart WithGameLog(CyberpunkStart start, IReadOnlyList<string> lines)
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

    private static CyberpunkStart Vr(CyberpunkStart start, string text)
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
    private static string Simple(string reason) => reason switch
    {
        "" => "A DLL do ModBridge não disse o motivo.",
        _ when reason.Contains("versão desconhecida", StringComparison.Ordinal) || reason.Contains("executável carregado não é", StringComparison.Ordinal) =>
            "O ModBridge não conhece esta versão do jogo.",
        _ when reason.Contains("não está na pasta", StringComparison.Ordinal) =>
            $"Falta a {CyberpunkInstaller.PayloadDll} na pasta do jogo (o antivírus pode ter tirado). Repare a instalação.",
        _ when reason.Contains("não carregou", StringComparison.Ordinal) || reason.Contains("modbridge_start", StringComparison.Ordinal) =>
            $"O Windows não conseguiu carregar a {CyberpunkInstaller.PayloadDll}. Repare a instalação.",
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

/// <summary>Outro mod na pasta do jogo que pode atrapalhar. Só aviso: o ModBridge nunca mexe nele.</summary>
/// <param name="Id">Nome estável.</param>
/// <param name="Name">Nome para mostrar.</param>
/// <param name="Text">O que pode acontecer e o que fazer.</param>
/// <param name="Files">Arquivos que denunciaram, relativos à pasta do jogo.</param>
public sealed record CyberpunkConflict(string Id, string Name, string Text, IReadOnlyList<string> Files);

/// <summary>Procura outros mods conhecidos (só leitura).</summary>
internal static class CyberpunkConflicts
{
    private const string Bin = @"bin\x64";

    /// <summary>DLLs do Windows que mods costumam imitar. O jogo não traz nenhuma delas em <c>bin\x64</c>.</summary>
    private static readonly string[] s_proxies =
    [
        "dxgi.dll", "d3d11.dll", "d3d12.dll", "version.dll", "winmm.dll", "dinput8.dll", "dsound.dll", "winhttp.dll", "wininet.dll",
        "xinput1_3.dll", "xinput1_4.dll", "xinput9_1_0.dll",
    ];

    /// <summary>O que há na pasta do jogo.</summary>
    /// <param name="game">Pasta do jogo.</param>
    /// <param name="describe">Descrição gravada numa DLL, ou nulo.</param>
    public static IReadOnlyList<CyberpunkConflict> Find(string game, Func<string, string?> describe)
    {
        var found = new List<CyberpunkConflict>();
        var bin = Path.Combine(game, Bin);
        var proxies = s_proxies.Where(p => File.Exists(Path.Combine(bin, p)))
            .Select(p => (Name: p, By: describe(Path.Combine(bin, p)) ?? string.Empty))
            .Where(p => !p.By.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)).ToList();

        // Cada DLL aparece uma vez: no mod que a trouxe ou, sem dono conhecido, no fim.
        void Add(string id, string name, string text, IEnumerable<string> marks, Func<(string Name, string By), bool> owns)
        {
            var files = marks.Where(m => Path.Exists(Path.Combine(game, m))).ToList();
            var mine = proxies.Where(p => p.By.Contains(name, StringComparison.OrdinalIgnoreCase) || (files.Count > 0 && owns(p))).ToList();
            files.AddRange(mine.Select(p => Path.Combine(Bin, p.Name)));
            if (files.Count > 0)
            {
                proxies.RemoveAll(mine.Contains);
                found.Add(new CyberpunkConflict(id, name, text, files));
            }
        }

        var otherVr = Files(bin, "CyberpunkVR*").Select(f => Path.Combine(Bin, f)).ToList();
        Add("othervr", "Outro mod de VR", "Dois mods de VR não funcionam juntos. Para usar o VR do ModBridge, desinstale o outro.", otherVr,
            p => p.Name is "dxgi.dll" or "d3d12.dll" or "d3d11.dll");
        Add("red4ext", "RED4ext", "Costuma conviver com o ModBridge. Se o jogo não abrir, teste sem ele.",
            [@"red4ext\RED4ext.dll"], p => p.Name == "winmm.dll");
        Add("cet", "Cyber Engine Tweaks", "Costuma conviver com o ModBridge. Se o jogo não abrir ou a imagem falhar, teste sem ele.",
            [Bin + @"\plugins\cyber_engine_tweaks.asi", Bin + @"\plugins\cyber_engine_tweaks"], p => p.Name == "version.dll");
        Add("reshade", "ReShade", "Muda a imagem do jogo e pode estragar a do VR. Desligue-o para jogar em VR.",
            [Bin + @"\ReShade.ini", Bin + @"\reshade-shaders"], p => p.Name is "dxgi.dll" or "d3d12.dll" or "d3d11.dll");

        string[] roots = [string.Empty, Bin, @"archive\pc\mod", "red4ext", "r6"];
        var vortex = roots.SelectMany(r => Files(Path.Combine(game, r), "vortex.deployment*.json").Select(f => Path.Combine(r, f))).ToList();
        Add("vortex", "Vortex", "O Vortex gerencia mods nesta pasta. Se ele perguntar sobre os arquivos do ModBridge, mantenha-os.", vortex, _ => false);

        foreach (var (name, by) in proxies)
        {
            found.Add(new CyberpunkConflict("proxy:" + name, name,
                $"{(by.Length > 0 ? $"É de \"{by}\"." : "Não sabemos de qual mod é.")} Entra no jogo do mesmo jeito que o ModBridge. Se o jogo não abrir, teste sem ela.",
                [Path.Combine(Bin, name)]));
        }

        return found;
    }

    private static IEnumerable<string> Files(string directory, string pattern)
    {
        try
        {
            return Directory.Exists(directory) ? [.. Directory.EnumerateFiles(directory, pattern).Select(f => Path.GetFileName(f))] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Quem fez a DLL ("Microsoft..." primeiro, para reconhecer as do Windows) e o que ela diz ser.</summary>
    public static string? Describe(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var company = info.CompanyName?.Trim() ?? string.Empty;
            var description = (string.IsNullOrWhiteSpace(info.FileDescription) ? info.ProductName : info.FileDescription)?.Trim() ?? string.Empty;
            return company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) || description.Length == 0 ? company : description;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>O programa que atende o VR no Windows (runtime OpenXR ativo).</summary>
/// <param name="Name">Nome para mostrar.</param>
/// <param name="Manifest">Arquivo <c>.json</c> dele.</param>
/// <param name="Exists">O arquivo existe (falso = o programa foi desinstalado).</param>
public sealed record OpenXrRuntimeInfo(string Name, string Manifest, bool Exists)
{
    /// <summary>Dá para perguntar pelo headset sem que nada apareça na tela.</summary>
    public bool Asks => Name == OpenXrRuntimes.VirtualDesktop;
}

/// <summary>Lê o runtime OpenXR ativo, na ordem do loader da Khronos. Não muda nada.</summary>
public static class OpenXrRuntimes
{
    internal const string VirtualDesktop = "Virtual Desktop";

    /// <summary>O runtime ativo agora, ou nulo.</summary>
    public static OpenXrRuntimeInfo? Active() => Describe(ActiveManifest());

    /// <summary>Caminho do <c>.json</c>: <c>XR_RUNTIME_JSON</c>, senão <c>HKLM\SOFTWARE\Khronos\OpenXR\1\ActiveRuntime</c>.</summary>
    public static string? ActiveManifest()
    {
        if (Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") is { Length: > 0 } forced)
        {
            return forced;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1", writable: false);
            return key?.GetValue("ActiveRuntime") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Nome do runtime; nulo sem nenhum ativo.</summary>
    public static OpenXrRuntimeInfo? Describe(string? manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest))
        {
            return null;
        }

        var file = Path.GetFileName(manifest);
        var known = file.ToLowerInvariant() switch
        {
            var f when f.Contains("virtualdesktop", StringComparison.Ordinal) => VirtualDesktop,
            var f when f.Contains("steamxr", StringComparison.Ordinal) => "SteamVR",
            var f when f.Contains("oculus", StringComparison.Ordinal) => "Meta Quest Link",
            var f when f.Contains("mixedreality", StringComparison.Ordinal) => "Windows Mixed Reality",
            _ => null,
        };
        try
        {
            if (!File.Exists(manifest))
            {
                return new OpenXrRuntimeInfo(known ?? file, manifest, false);
            }

            using var json = JsonDocument.Parse(File.ReadAllText(manifest));
            var name = json.RootElement.TryGetProperty("runtime", out var r) && r.TryGetProperty("name", out var n) ? n.GetString() : null;
            return new OpenXrRuntimeInfo(known ?? (string.IsNullOrWhiteSpace(name) ? file : name), manifest, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new OpenXrRuntimeInfo(known ?? file, manifest, true);
        }
    }
}
