using System.Diagnostics;

namespace ModBridge.Installers;

/// <summary>Outro mod na pasta do jogo que pode atrapalhar. Só aviso: o ModBridge nunca mexe nele.</summary>
/// <param name="Id">Nome estável.</param>
/// <param name="Name">Nome para mostrar.</param>
/// <param name="Text">O que pode acontecer e o que fazer.</param>
/// <param name="Files">Arquivos que denunciaram, relativos à pasta do jogo.</param>
public sealed record ModConflict(string Id, string Name, string Text, IReadOnlyList<string> Files);

/// <summary>Um mod daquele jogo que o conector conhece.</summary>
/// <param name="Id">Nome estável.</param>
/// <param name="Name">Nome para mostrar. Uma DLL que diz ser dele também o denuncia.</param>
/// <param name="Text">O que pode acontecer e o que fazer.</param>
/// <param name="Marks">Arquivos ou pastas dele, relativos à do jogo; o último nome pode ter <c>*</c>.</param>
/// <param name="Dlls">DLLs do Windows que ele imita, ao lado do executável.</param>
public sealed record KnownMod(string Id, string Name, string Text, IReadOnlyList<string> Marks, IReadOnlyList<string> Dlls);

/// <summary>Procura outros mods na pasta de um jogo (só leitura): os que o conector conhece e os que servem a qualquer jogo.</summary>
internal static class ModConflicts
{
    /// <summary>DLLs do Windows que mods costumam imitar.</summary>
    private static readonly string[] s_proxies =
    [
        "dxgi.dll", "d3d11.dll", "d3d12.dll", "d3d9.dll", "version.dll", "winmm.dll", "dinput8.dll", "dsound.dll", "winhttp.dll", "wininet.dll",
        "xinput1_3.dll", "xinput1_4.dll", "xinput9_1_0.dll",
    ];

    /// <param name="game">Pasta do jogo.</param>
    /// <param name="to">A do executável, dentro dela.</param>
    /// <param name="ours">A DLL que o ModBridge usa para entrar.</param>
    /// <param name="known">Os mods que o conector conhece.</param>
    /// <param name="vr">O jogo tem VR.</param>
    /// <param name="describe">Descrição gravada numa DLL, ou nulo.</param>
    public static IReadOnlyList<ModConflict> Find(string game, string to, string ours, IEnumerable<KnownMod> known, bool vr, Func<string, string?> describe)
    {
        var found = new List<ModConflict>();
        var bin = Path.Combine(game, to);
        var proxies = s_proxies.Where(p => !string.Equals(p, ours, StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(bin, p)))
            .Select(p => (Name: p, By: describe(Path.Combine(bin, p)) ?? string.Empty))
            .Where(p => !p.By.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)).ToList();
        KnownMod[] common =
        [
            new("reshade", "ReShade", "Muda a imagem do jogo" + (vr ? " e pode estragar a do VR. Desligue-o para jogar em VR." : ". Se a imagem falhar, teste sem ele."),
                [Path.Combine(to, "ReShade.ini"), Path.Combine(to, "reshade-shaders")], ["dxgi.dll", "d3d12.dll", "d3d11.dll", "d3d9.dll"]),
            new("vortex", "Vortex", "O Vortex gerencia mods nesta pasta. Se ele perguntar sobre os arquivos do ModBridge, mantenha-os.",
                [.. new[] { string.Empty, to }.Distinct().Select(r => Path.Combine(r, "vortex.deployment*.json"))], []),
        ];

        // Cada DLL aparece uma vez: no mod que a trouxe ou, sem dono conhecido, no fim.
        foreach (var mod in known.UnionBy(common, m => m.Id))
        {
            var files = mod.Marks.SelectMany(m => Marked(game, m)).ToList();
            var mine = proxies.Where(p => p.By.Contains(mod.Name, StringComparison.OrdinalIgnoreCase)
                || (files.Count > 0 && mod.Dlls.Contains(p.Name, StringComparer.OrdinalIgnoreCase))).ToList();
            files.AddRange(mine.Select(p => Path.Combine(to, p.Name)));
            if (files.Count > 0)
            {
                proxies.RemoveAll(mine.Contains);
                found.Add(new ModConflict(mod.Id, mod.Name, mod.Text, files));
            }
        }

        foreach (var (name, by) in proxies)
        {
            found.Add(new ModConflict("proxy:" + name, name,
                $"{(by.Length > 0 ? $"É de \"{by}\"." : "Não sabemos de qual mod é.")} Entra no jogo do mesmo jeito que o ModBridge. Se o jogo não abrir, ou a imagem falhar, teste sem ela.",
                [Path.Combine(to, name)]));
        }

        return found;
    }

    private static IEnumerable<string> Marked(string game, string mark)
    {
        if (!mark.Contains('*', StringComparison.Ordinal))
        {
            return Path.Exists(Path.Combine(game, mark)) ? [mark] : [];
        }

        var folder = Path.GetDirectoryName(mark) ?? string.Empty;
        try
        {
            var directory = Path.Combine(game, folder);
            return Directory.Exists(directory) ? [.. Directory.EnumerateFiles(directory, Path.GetFileName(mark)).Select(f => Path.Combine(folder, Path.GetFileName(f)))] : [];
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
