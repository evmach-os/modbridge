using System.IO;
using ModBridge.Coop.Meeting;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio;

/// <summary>
/// Opções da linha de comando (CONTRACTS §8.4): <c>--tray</c> (inicia só na bandeja, sem abrir a janela) e
/// <c>--project &lt;pasta&gt;</c> (abre o projeto no Studio), <c>--jogar</c> / <c>--studio</c> (o modo, um por atalho) e
/// <c>--play &lt;jogo&gt;</c> (abre o jogo, sem janela). Um <c>modbridge://</c> vem de um site: sozinho manda na linha inteira, e só como convite.
/// </summary>
internal sealed record StartupOptions(bool Tray, string? ProjectDirectory, string? Mode = null, string? Play = null, string? Invite = null)
{
    /// <summary>A linha veio de um link: nada mais nela vale.</summary>
    public static bool IsLink(IReadOnlyList<string> args) =>
        args.Any(a => (a ?? "").TrimStart().StartsWith(InviteLink.Scheme + ":", StringComparison.OrdinalIgnoreCase));

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        if (IsLink(args))
        {
            return new StartupOptions(false, null, Invite: args is [var link] && InviteLink.FromProtocol(link) is not null ? link : null);
        }

        var tray = false;
        string? project = null, mode = null, play = null;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = (args[i] ?? string.Empty).Trim();
            if (string.Equals(arg, "--tray", StringComparison.OrdinalIgnoreCase))
            {
                tray = true;
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal) && StudioMode.Normalize(arg[2..]) is { } wanted)
            {
                mode = wanted;
            }
            else if (string.Equals(arg, "--play", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                play = args[++i];
            }
            else if (string.Equals(arg, "--project", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                project = args[++i];
            }
            else if (arg.StartsWith("--project=", StringComparison.OrdinalIgnoreCase))
            {
                project = arg["--project=".Length..];
            }
        }

        return new StartupOptions(tray, NormalizeDirectory(project), project is null ? mode : StudioMode.Studio, play);
    }

    /// <summary>Argumentos normalizados (caminho absoluto) para repassar à instância que já está aberta.</summary>
    public string[] ToArgs()
    {
        if (Invite is not null)
        {
            return [Invite];
        }

        var list = new List<string>();
        if (Tray)
        {
            list.Add("--tray");
        }

        if (ProjectDirectory is not null)
        {
            list.Add("--project");
            list.Add(ProjectDirectory);
        }

        if (Mode is not null)
        {
            list.Add("--" + Mode);
        }

        if (Play is not null)
        {
            list.Add("--play");
            list.Add(Play);
        }

        return list.ToArray();
    }

    private static string? NormalizeDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"')));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
