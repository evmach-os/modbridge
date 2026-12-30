namespace ModBridge.Installers;

/// <summary>Situação dos arquivos do ModBridge na pasta do jogo.</summary>
public enum ModFilesState
{
    /// <summary>Nada nosso.</summary>
    None,

    /// <summary>Tudo no lugar e igual ao do pacote.</summary>
    Complete,

    /// <summary>Tudo no lugar, mas de outra versão do ModBridge.</summary>
    Outdated,

    /// <summary>Falta arquivo, ou a instalação parou no meio.</summary>
    Incomplete,
}

/// <summary>
/// As DLLs de um jogo sem carregador de mods: a proxy, que o jogo abre sozinho, e a do ModBridge, que a proxy abre. Põe, atualiza,
/// conserta e tira. Arquivo que não é nosso nunca é trocado nem apagado (<see cref="DllManifest"/>).
/// </summary>
/// <param name="proxy">DLL que o jogo carrega.</param>
/// <param name="payload">DLL do ModBridge.</param>
/// <param name="folder">Pasta das DLLs, relativa à do jogo e à do pacote.</param>
/// <param name="move">Põe a cópia temporária no lugar (testes: queda no meio).</param>
/// <param name="programs">Outros programas nossos que vão junto. Sem um deles, o pacote não vale.</param>
internal sealed class DllPackage(string proxy, string payload, string folder, Action<string, string>? move, IReadOnlyList<string>? programs = null)
{
    /// <summary>O que a proxy escreve ao lado do executável.</summary>
    public const string LogName = "modbridge.log";

    private readonly string[] _required = [payload, .. programs ?? [], proxy];

    /// <summary>As DLLs não têm versão própria: vale a do ModBridge que as trouxe.</summary>
    public static string OwnVersion => typeof(DllPackage).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private bool Required(string name) => _required.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>As DLLs do pacote, com a proxy por último. Vazio se faltar um dos nossos.</summary>
    public IReadOnlyList<(string Source, string Name)> Plan(string? package)
    {
        var from = package is null ? null : Path.Combine(package, folder);
        if (from is null || !_required.All(n => File.Exists(Path.Combine(from, n))))
        {
            return [];
        }

        return [.. Directory.EnumerateFiles(from, "*.dll").Concat((programs ?? []).Select(p => Path.Combine(from, p))).Select(f => (Source: f, Name: Path.GetFileName(f)))
            .OrderBy(f => string.Equals(f.Name, proxy, StringComparison.OrdinalIgnoreCase)).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>O que há em <paramref name="bin"/>, e os arquivos com o nome dos nossos que não são nossos.</summary>
    public (ModFilesState State, List<string> Foreign) Examine(string bin, DllManifest? manifest, string? package)
    {
        var bundled = Plan(package).ToDictionary(p => p.Name, p => SkyrimFileOps.Sha256(p.Source), StringComparer.OrdinalIgnoreCase);
        var foreign = new List<string>();
        int ours = 0, missing = 0, different = 0;
        var names = _required.Union(bundled.Keys, StringComparer.OrdinalIgnoreCase)
            .Union(manifest?.Files.Select(f => f.Name) ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var path = Path.Combine(bin, name);
            if (!File.Exists(path))
            {
                // DLL que só o pacote novo tem: falta de verdade, mas é atualização, não conserto.
                if (manifest?.Find(name) is null && !Required(name))
                {
                    different++;
                }
                else
                {
                    missing++;
                }

                continue;
            }

            var hash = SkyrimFileOps.Sha256(path);
            var same = bundled.TryGetValue(name, out var wanted) && string.Equals(wanted, hash, StringComparison.OrdinalIgnoreCase);
            if (!same && manifest?.Find(name)?.Owns(hash) != true)
            {
                foreign.Add(name);
                continue;
            }

            ours++;
            different += bundled.Count > 0 && !same ? 1 : 0;
        }

        var state = manifest is null && ours == 0 ? ModFilesState.None
            : missing > 0 || foreign.Count > 0 || manifest?.Pending == true ? ModFilesState.Incomplete
            : different > 0 ? ModFilesState.Outdated
            : ModFilesState.Complete;
        return (state, foreign);
    }

    /// <summary>Instala, atualiza ou conserta. Nulo = certo; senão, o motivo, e nada foi copiado.</summary>
    /// <param name="version">A versão a anotar; nula = a do ModBridge.</param>
    /// <exception cref="IOException">Parou no meio: a próxima instalação conserta.</exception>
    public string? Install(string bin, string package, string? gameVersion, CancellationToken ct, string? version = null)
    {
        var plan = Directory.Exists(package) ? Plan(package) : [];
        if (plan.Count == 0)
        {
            return $"Faltam {string.Join(" e ", _required)} em {package}.";
        }

        var before = DllManifest.Load(bin);
        var next = new DllManifest { Version = version ?? OwnVersion, InstalledAt = DateTime.UtcNow, GameVersion = gameVersion, Pending = true };
        foreach (var (source, name) in plan)
        {
            var old = before?.Find(name);
            var entry = new DllManifest.Entry { Name = name, Sha256 = DllManifest.Hash(source) };
            var path = Path.Combine(bin, name);
            if (File.Exists(path) && DllManifest.Hash(path) is var now && !entry.Owns(now) && old?.Owns(now) != true)
            {
                return $"Já existe {name} em {bin}, e não é o do ModBridge. Nada foi copiado: remova o mod que usa esse arquivo e tente de novo.";
            }

            entry.Older = old is null ? [] : [old.Sha256, .. old.Older];
            next.Files.Add(entry);
        }

        // Nossos que não vêm mais no pacote: continuam anotados até sair.
        var gone = before?.Files.Where(f => next.Find(f.Name) is null).ToList() ?? [];
        next.Files.AddRange(gone);

        ct.ThrowIfCancellationRequested();
        next.Save(bin);
        foreach (var (source, name) in plan)
        {
            var temp = Path.Combine(bin, name + DllManifest.TempSuffix);
            Clear(temp);
            File.Copy(source, temp, overwrite: true);
            File.SetAttributes(temp, FileAttributes.Normal);
            if (!next.Find(name)!.Owns(DllManifest.Hash(temp)))
            {
                throw new IOException($"{name} mudou durante a cópia.");
            }
        }

        // Todas copiadas e conferidas: agora só troca. A proxy é a última, porque sem ela o jogo ignora as outras.
        foreach (var (_, name) in plan)
        {
            var path = Path.Combine(bin, name);
            Clear(path);
            (move ?? ((from, to) => File.Move(from, to, overwrite: true)))(path + DllManifest.TempSuffix, path);
        }

        foreach (var file in gone)
        {
            RemoveOurs(bin, file);
            next.Files.Remove(file);
        }

        foreach (var file in next.Files)
        {
            file.Older = [];
        }

        next.Pending = false;
        next.InstalledAt = DateTime.UtcNow;
        next.Save(bin);
        File.Delete(Path.Combine(bin, DllManifest.DevFileName));
        return null;
    }

    /// <summary>Tira só o que é nosso e não mudou. Devolve os que ficaram; depois de <paramref name="also"/>, o manifesto sai.</summary>
    public IReadOnlyList<string> Uninstall(string bin, string? package, Action? also = null)
    {
        var manifest = DllManifest.Load(bin) ?? new DllManifest();

        // Copiadas à mão, sem manifesto: só as idênticas às do pacote.
        foreach (var (source, name) in Plan(package))
        {
            if (manifest.Find(name) is null)
            {
                manifest.Files.Add(new DllManifest.Entry { Name = name, Sha256 = DllManifest.Hash(source) });
            }
        }

        var kept = new List<string>();
        foreach (var file in manifest.Files.OrderBy(f => string.Equals(f.Name, proxy, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList())
        {
            Clear(Path.Combine(bin, file.Name + DllManifest.TempSuffix), delete: true);
            if (!RemoveOurs(bin, file))
            {
                kept.Add(file.Name);
            }
        }

        also?.Invoke();

        // Por último: se algo acima falhar, o manifesto continua dizendo o que falta tirar.
        File.Delete(Path.Combine(bin, DllManifest.FileName + DllManifest.TempSuffix));
        File.Delete(Path.Combine(bin, DllManifest.FileName));
        File.Delete(Path.Combine(bin, DllManifest.DevFileName));
        if (kept.Count == 0)
        {
            File.Delete(Path.Combine(bin, LogName));
        }

        return kept;
    }

    /// <summary>Roda <paramref name="action"/> e transforma um erro de arquivo numa frase para a pessoa.</summary>
    public static InstallResult Guarded(string bin, string what, Func<InstallResult> action)
    {
        try
        {
            return action();
        }
        catch (UnauthorizedAccessException)
        {
            // O Windows também responde "acesso negado" quando o arquivo só está em uso.
            return new InstallResult(false, $"Não foi possível {what}: " + (CanWrite(bin)
                ? "outro programa está usando os arquivos. Feche o jogo e a Steam e tente de novo."
                : $"o Windows não deixou gravar em {bin}. Confira se o antivírus bloqueou ou abra o ModBridge como administrador só para isto."), null);
        }
        catch (IOException ex)
        {
            return new InstallResult(false, $"Não foi possível {what}: {ex.Message} Feche o jogo e a Steam e tente de novo.", null);
        }
    }

    private static bool CanWrite(string directory)
    {
        try
        {
            using var probe = new FileStream(
                Path.Combine(directory, Guid.NewGuid().ToString("N") + DllManifest.TempSuffix), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Apaga o arquivo se o conteúdo for nosso. Falso = é de outro e ficou.</summary>
    private static bool RemoveOurs(string bin, DllManifest.Entry file)
    {
        var path = Path.Combine(bin, file.Name);
        if (!File.Exists(path))
        {
            return true;
        }

        if (!file.Owns(DllManifest.Hash(path)))
        {
            return false;
        }

        Clear(path, delete: true);
        return true;
    }

    /// <summary>Tira o "somente leitura" de um arquivo nosso e, se pedido, o apaga.</summary>
    private static void Clear(string path, bool delete = false)
    {
        if (!File.Exists(path))
        {
            return;
        }

        if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        if (delete)
        {
            File.Delete(path);
        }
    }
}
