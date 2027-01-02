using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ModBridge.Installers;

/// <summary>
/// A chave <c>enabled</c> do <c>vr.toml</c>: verdadeiro = VR, falso = monitor. Quem lê o arquivo é a
/// DLL dentro do jogo; aqui só essa linha muda, e as outras chaves e os comentários ficam como estão.
/// </summary>
internal static partial class VrConfig
{
    private const string StartSection = "start";
    private const string MonitorSection = "monitor";

    private const string GameSection = "game";

    private const string NewFile = "# Escolhas do ModBridge neste jogo; o Studio muda este arquivo. enabled: true = VR, false = monitor.\r\n";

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
    public static VrStart GetStart(string file)
    {
        try
        {
            var lines = File.Exists(file) ? Split(s_utf8.GetString(File.ReadAllBytes(file))) : [];
            string? Value(string key) => ReadKey(lines, StartSection, key);
            return new VrStart(Value("continue_last") != "false", Value("menu") is "\"monitor\"" or "'monitor'",
                long.TryParse(Value("enter"), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new VrStart(true, false, 0);
        }
    }

    /// <summary>Grava <c>[start]</c>, sem mexer no resto do arquivo.</summary>
    public static void SetStart(string file, VrStart start) => Put(file,
        (StartSection, "continue_last", start.ContinueLast ? "true" : "false"),
        (StartSection, "menu", start.MenuOnMonitor ? "\"monitor\"" : "\"headset\""),
        (StartSection, "enter", start.Enter.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Como se joga em VR. Sem arquivo ou sem a chave, o padrão da DLL.</summary>
    /// <param name="file">O <c>vr.toml</c> do jogo.</param>
    /// <param name="bodyItems">O padrão do jogo para mostrar os equipamentos no corpo.</param>
    /// <param name="palmByLook">O padrão do jogo para abrir o painel da palma.</param>
    public static VrPlay GetPlay(string file, bool bodyItems = false, bool palmByLook = false)
    {
        try
        {
            var lines = File.Exists(file) ? Split(s_utf8.GetString(File.ReadAllBytes(file))) : [];
            return new VrPlay(ReadKey(lines, "stereo", "mode") is "\"depth\"" or "'depth'", ReadKey(lines, "comfort", "walk") is "\"hand\"" or "'hand'",
                OneOf(ReadKey(lines, "comfort", "hud"), VrPlay.HudChoices),
                OneOf(ReadKey(lines, "frames", "ratio"), VrPlay.FrameChoices), OneOf(ReadKey(lines, "dlss", "mode"), VrPlay.DlssChoices),
                ReadKey(lines, "dlss", "from") is not ("\"game\"" or "'game'"), OneOf(ReadKey(lines, "latency", "mode"), VrPlay.LatencyChoices),
                ReadKey(lines, "comfort", "body_tracking") != "false", Strength(ReadKey(lines, "dlss", "sharpness")) ?? 0,
                ReadKey(lines, "comfort", "reload") is not ("\"simple\"" or "'simple'"),
                ReadKey(lines, "comfort", "body_items") is { } shown ? shown == "true" : bodyItems,
                ReadKey(lines, "comfort", "palm") is { } palm ? palm is "\"look\"" or "'look'" : palmByLook,
                ReadKey(lines, "comfort", "hold_weapon") is "\"keep\"" or "'keep'");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new VrPlay(false, false, VrPlay.HudChoices[0], VrPlay.FrameChoices[0], VrPlay.DlssChoices[0], true, VrPlay.LatencyChoices[0], BodyItems: bodyItems, PalmByLook: palmByLook);
        }
    }

    /// <summary>Um valor que a DLL não conhece vale o padrão, como nela.</summary>
    private static string OneOf(string? value, IReadOnlyList<string> choices) =>
        value?.Trim('"', '\'') is { } name && choices.Contains(name) ? name : choices[0];

    /// <summary>De 0 a 1; nulo = não está no arquivo.</summary>
    private static double? Strength(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? Math.Clamp(n, 0, 1) : null;

    private static string Written(double strength) => Math.Clamp(strength, 0, 1).ToString("0.0#", CultureInfo.InvariantCulture);

    private static string Known(string value, IReadOnlyList<string> choices) =>
        choices.Contains(value) ? $"\"{value}\"" : throw new ArgumentException($"Opção desconhecida: {value}", nameof(value));

    /// <summary>Uma escolha só daquele jogo (<c>[game]</c>), ou o padrão dela.</summary>
    public static string GetGameChoice(string file, GameChoice choice)
    {
        try
        {
            var lines = File.Exists(file) ? Split(s_utf8.GetString(File.ReadAllBytes(file))) : [];
            return ReadKey(lines, choice.Section ?? GameSection, choice.Key)?.Trim('"', '\'') is { } value && choice.Accepts(value) ? value : choice.Options[0].Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return choice.Options[0].Value;
        }
    }

    /// <summary>Grava uma escolha só daquele jogo, sem mexer no resto do arquivo.</summary>
    public static void SetGameChoice(string file, GameChoice choice, string value) =>
        Put(file, (choice.Section ?? GameSection, choice.Key, choice.Accepts(value) ? choice.Written(value) : throw new ArgumentException($"Opção desconhecida: {value}", nameof(value))));

    /// <summary>O que vale com o jogo no monitor (<c>[monitor]</c>). Sem arquivo ou sem a chave, tudo como o jogo faz.</summary>
    public static MonitorPlay GetMonitor(string file)
    {
        try
        {
            var lines = File.Exists(file) ? Split(s_utf8.GetString(File.ReadAllBytes(file))) : [];
            string? Value(string key) => ReadKey(lines, MonitorSection, key);
            return new MonitorPlay(OneOf(Value("frames"), MonitorPlay.FrameChoices), OneOf(Value("dlss"), VrPlay.DlssChoices),
                Value("dlss_from") is "\"mod\"" or "'mod'", OneOf(Value("latency"), MonitorPlay.LatencyChoices),
                Value("window") is "\"fill\"" or "'fill'",
                Strength(Value("sharpness")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new MonitorPlay();
        }
    }

    /// <summary>Grava só o que não é nulo, sem mexer no resto do arquivo. Vale na hora, mesmo com o jogo aberto.</summary>
    public static void SetMonitor(string file, string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, bool? fill = null, double? sharpness = null)
    {
        List<(string, string, string)> changes = [];
        if (frames is not null)
        {
            changes.Add((MonitorSection, "frames", Known(frames, MonitorPlay.FrameChoices)));
        }

        if (dlss is not null)
        {
            changes.Add((MonitorSection, "dlss", Known(dlss, VrPlay.DlssChoices)));
        }

        if (ownDlss is { } own)
        {
            changes.Add((MonitorSection, "dlss_from", own ? "\"mod\"" : "\"game\""));
        }

        if (latency is not null)
        {
            changes.Add((MonitorSection, "latency", Known(latency, MonitorPlay.LatencyChoices)));
        }

        if (fill is { } whole)
        {
            changes.Add((MonitorSection, "window", whole ? "\"fill\"" : "\"game\""));
        }

        if (sharpness is { } sharp)
        {
            changes.Add((MonitorSection, "sharpness", Written(sharp)));
        }

        Put(file, [.. changes]);
    }

    /// <summary>Grava só o que não é nulo, sem mexer no resto do arquivo. Vale na hora, mesmo com o jogo aberto.</summary>
    public static void SetPlay(string file, bool? performance, bool? walkByHand, string? hud, string? frames = null, string? dlss = null, bool? ownDlss = null, string? latency = null, bool? followBody = null, double? sharpness = null, bool? manualReload = null, bool? bodyItems = null, bool? palmByLook = null, bool? keepWeapon = null)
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

        if (manualReload is { } manual)
        {
            changes.Add(("comfort", "reload", manual ? "\"manual\"" : "\"simple\""));
        }

        if (palmByLook is { } look)
        {
            changes.Add(("comfort", "palm", look ? "\"look\"" : "\"button\""));
        }

        if (keepWeapon is { } keep)
        {
            changes.Add(("comfort", "hold_weapon", keep ? "\"keep\"" : "\"grip\""));
        }

        if (bodyItems is { } items)
        {
            changes.Add(("comfort", "body_items", items ? "true" : "false"));
        }

        if (followBody is { } body)
        {
            changes.Add(("comfort", "body_tracking", body ? "true" : "false"));
        }

        if (hud is not null)
        {
            changes.Add(("comfort", "hud", Known(hud, VrPlay.HudChoices)));
        }

        if (frames is not null)
        {
            changes.Add(("frames", "ratio", Known(frames, VrPlay.FrameChoices)));
        }

        if (dlss is not null)
        {
            changes.Add(("dlss", "mode", Known(dlss, VrPlay.DlssChoices)));
        }

        if (ownDlss is { } own)
        {
            changes.Add(("dlss", "from", own ? "\"mod\"" : "\"game\""));
        }

        if (sharpness is { } sharp)
        {
            changes.Add(("dlss", "sharpness", Written(sharp)));
        }

        if (latency is not null)
        {
            changes.Add(("latency", "mode", Known(latency, VrPlay.LatencyChoices)));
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
        var temp = file + DllManifest.TempSuffix;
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
public sealed record VrStart(bool ContinueLast, bool MenuOnMonitor, long Enter);

/// <summary>Como se joga em VR: <c>[stereo]</c> e <c>[comfort]</c> do <c>vr.toml</c>.</summary>
/// <param name="Performance">O jogo desenha um olho e o outro é reconstruído; senão, desenha os dois.</param>
/// <param name="WalkByHand">Anda para onde a mão do analógico aponta; senão, para onde a pessoa olha.</param>
/// <param name="Hud">Onde fica o HUD: na mão sem arma, com a aparência do jogo (<c>wrist</c>), em holograma ou como relógio, ou sempre à vista.</param>
/// <param name="Frames">Quadros gerados para cada tantos do jogo: a Reprojeção, do ModBridge, ou <c>nvidia</c>. Os do próprio jogo não chegam ao headset.</param>
/// <param name="Dlss">O modo do DLSS; <c>game</c> = o do menu do jogo.</param>
/// <param name="OwnDlss">Quem amplia é o DLSS do ModBridge; senão, o do jogo.</param>
/// <param name="Latency">Baixa latência: a do ModBridge, ela com Boost, nenhuma ou a do jogo.</param>
/// <param name="FollowBody">Usa o corpo visto pelo headset ou por rastreadores; o que faltar sai das contas do ModBridge.</param>
/// <param name="Sharpness">A nitidez posta depois do DLSS do ModBridge, de 0 a 1, além da do menu do jogo.</param>
/// <param name="ManualReload">Cada arma se recarrega pelos passos dela, com as mãos; senão, com um gesto só.</param>
/// <param name="BodyItems">Armas, faca, granadas e munição aparecem no corpo. Escondidas, a mão as pega do mesmo jeito.</param>
/// <param name="PalmByLook">O painel da palma abre só com o olhar; senão, enquanto o botão de cima da mesma mão está seguro.</param>
/// <param name="KeepWeapon">A arma fica na mão até ser levada ao lugar dela; senão, só enquanto o lateral está apertado.</param>
public sealed record VrPlay(bool Performance, bool WalkByHand, string Hud, string Frames, string Dlss, bool OwnDlss, string Latency, bool FollowBody = true, double Sharpness = 0, bool ManualReload = true, bool BodyItems = false, bool PalmByLook = false, bool KeepWeapon = false)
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
/// <param name="Frames">Um quadro gerado para cada um do jogo: pela NVIDIA, pela Reprojeção do ModBridge, por ele com a imagem anterior e a nova (<c>middle</c>), pelo XeSS da Intel ou como no menu do jogo.</param>
/// <param name="Dlss">O modo do DLSS; <c>game</c> = o do menu do jogo.</param>
/// <param name="OwnDlss">Quem amplia é o DLSS do ModBridge; senão, o do jogo.</param>
/// <param name="Latency">Baixa latência: a do jogo, a do ModBridge, ela com Boost ou nenhuma.</param>
/// <param name="Fill">A janela sem bordas, do tamanho e na resolução do monitor (só nos jogos em DirectX 11).</param>
/// <param name="Sharpness">A nitidez posta depois do DLSS do ModBridge, de 0 a 1; nulo = o costume de cada jogo.</param>
public sealed record MonitorPlay(string Frames = "game", string Dlss = "game", bool OwnDlss = false, string Latency = "game", bool Fill = false, double? Sharpness = null)
{
    /// <summary>O primeiro é o padrão.</summary>
    public static IReadOnlyList<string> FrameChoices { get; } = ["game", "nvidia", "reprojection", "xess"];

    /// <summary>O primeiro é o padrão.</summary>
    public static IReadOnlyList<string> LatencyChoices { get; } = ["game", "on", "boost", "off"];
}
