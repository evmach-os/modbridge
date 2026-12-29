using System.Runtime.InteropServices;
using System.Text.Json;

namespace ModBridge.Runtime.Updates;

/// <summary>
/// A pasta do programa, e a troca de versão nela. A versão nova espera pronta em <see cref="Next"/>; trocar é guardar a atual em
/// <see cref="Previous"/> e pôr a nova no lugar.
/// </summary>
/// <remarks>
/// <b>Se algo parar no meio</b>: o programa é o último a mudar, e muda de uma vez só (um nome que passa a apontar para o outro arquivo, com o programa
/// aberto). Antes disso, a versão antiga abre e desfaz o resto (<see cref="Recover"/>); depois, a nova abre e termina. Num disco sem hard link
/// (pen drive em exFAT), são dois passos: entre eles, o <c>ModBridge-portatil.cmd</c> traz de volta o que está em <see cref="Previous"/>.
/// <para>
/// <b>O que é da pessoa</b>: só muda o que está na lista do pacote antigo (<see cref="PackageList"/>) e continua como veio. A pasta de dados,
/// arquivos postos ali e textos editados ficam.
/// </para>
/// </remarks>
public sealed class ProgramFolder
{
    private const string JournalName = "troca.json";

    private readonly string _program;
    private readonly string _folder;
    private readonly string _work;
    private readonly ReleaseVersion _running;

    /// <param name="program">O executável em uso (a pessoa pode ter mudado o nome dele).</param>
    /// <param name="running">A versão em uso.</param>
    public ProgramFolder(string program, ReleaseVersion running)
    {
        _program = Path.GetFullPath(program);
        _folder = Path.GetDirectoryName(_program)!;
        _work = Path.Combine(_folder, ".atualizacao");
        _running = running;
        Next = Path.Combine(_work, "nova");
        Previous = Path.Combine(_folder, "versao-anterior");
    }

    /// <summary>O executável.</summary>
    public string Program => _program;

    /// <summary>Onde a versão nova espera, extraída e conferida. No mesmo disco: a troca é só de nomes.</summary>
    public string Next { get; }

    /// <summary>A versão anterior, inteira. Só a última.</summary>
    public string Previous { get; }

    /// <summary>A versão guardada em <see cref="Previous"/>; nulo = nenhuma.</summary>
    public ReleaseVersion? PreviousVersion => VersionIn(Previous);

    /// <summary>A versão que espera em <see cref="Next"/>; nulo = nenhuma.</summary>
    public ReleaseVersion? NextVersion => VersionIn(Next);

    /// <summary>Existe até a versão nova dizer que abriu.</summary>
    public string Waiting => Path.Combine(_work, "esperando-abrir");

    /// <summary>Chamado antes de cada passo (testes: corta ali).</summary>
    internal Action<string>? Step { get; set; }

    /// <summary>Faz de conta que o disco não tem hard link (testes).</summary>
    internal bool NoLinks { get; set; }

    /// <summary>Por que esta cópia não se atualiza sozinha; nulo = pode.</summary>
    public string? WhyNot() => ModBridgeHome.CanWrite(_folder)
        ? null
        : $"O Windows não deixa gravar em {_folder}. Mova a pasta do ModBridge para um lugar seu, ou baixe a versão nova à mão.";

    /// <summary>Põe a versão de <see cref="Next"/> no lugar da atual. Se não der, desfaz e lança <see cref="UpdateException"/>.</summary>
    public void Swap()
    {
        var next = PackageList.Read(Next);
        if (next is null || next.FirstWrong(Next) is not null)
        {
            throw new UpdateException("A versão baixada não está mais inteira. Baixe de novo.");
        }

        try
        {
            var current = Keep();
            var added = next.Files.Keys.Where(name => !current.Files.ContainsKey(name) && !File.Exists(Target(name))).ToList();
            At("diario");
            SafeFile.Write(Journal, JsonSerializer.Serialize(new Entry(_running.ToString(), next.Version.ToString(), next.Files[PackageList.Program], added)));
            Forward(next, current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                Recover();
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                // o diário fica: a próxima abertura termina ou desfaz
            }

            if (PackageList.HashOf(_program) == next.Files[PackageList.Program])
            {
                return; // a nova já está no lugar; só faltou arrumar
            }

            throw new UpdateException("Não foi possível trocar os arquivos: " + ex.Message + " A versão atual continua.", ex);
        }
    }

    /// <summary>Volta para a versão guardada: ela vira a próxima, e a atual, a guardada.</summary>
    public void TakePrevious()
    {
        ReleaseSource.Remove(Next);
        Directory.CreateDirectory(_work);
        try
        {
            Directory.Move(Previous, Next);
        }
        catch (IOException)
        {
            // Um programa aberto dali (a versão que acabou de sair do lugar) segura a pasta, mas deixa copiar.
            Directory.CreateDirectory(Next);
            foreach (var file in Directory.GetFiles(Previous))
            {
                SafeFile.Copy(file, Path.Combine(Next, Path.GetFileName(file)));
            }
        }
    }

    /// <summary>Termina ou desfaz uma troca que parou no meio. Chame ao abrir.</summary>
    /// <returns>De, para, e se a versão nova ficou; nulo = não havia nada pela metade.</returns>
    public (string From, string To, bool Done)? Recover()
    {
        Tidy();
        if (!File.Exists(Journal))
        {
            if (!Directory.Exists(Previous) && NextVersion is { } left && left.CompareTo(_running) < 0)
            {
                Directory.Move(Next, Previous); // parou logo depois do TakePrevious
            }

            return null;
        }

        Entry? entry;
        try
        {
            entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(Journal));
        }
        catch (JsonException)
        {
            entry = null;
        }

        var current = PackageList.Read(Previous);
        if (entry is null || current is null)
        {
            File.Delete(Journal);
            return null;
        }

        var done = PackageList.HashOf(_program) == entry.Program;
        if (done && PackageList.Read(Next) is { } next)
        {
            Forward(next, current);
        }
        else if (!done)
        {
            Undo(entry, current);
        }

        File.Delete(Journal);
        return (entry.From, entry.To, done);
    }

    // Guarda a versão atual: o programa e o que continua como veio. Com hard link não gasta disco, e é ele que deixa trocar o programa aberto.
    private PackageList Keep()
    {
        At("guardar");
        Discard(Previous);
        Directory.CreateDirectory(Previous);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [PackageList.Program] = PackageList.HashOf(_program) ?? string.Empty };
        foreach (var (name, hash) in PackageList.Read(_folder)?.Files ?? new Dictionary<string, string>())
        {
            if (name != PackageList.Program && PackageList.HashOf(Target(name)) == hash)
            {
                files[name] = hash;
            }
        }

        foreach (var name in files.Keys)
        {
            At("guardar " + name);
            // Só o programa: um texto com dois nomes mudaria nos dois se a pessoa o editasse.
            if (NoLinks || name != PackageList.Program || !CreateHardLink(Path.Combine(Previous, name), Target(name), 0))
            {
                SafeFile.Copy(Target(name), Path.Combine(Previous, name));
            }
        }

        var list = new PackageList(_running, files);
        list.Write(Previous);
        return list;
    }

    // Pode ser repetido: depois de uma queda, passa de novo por cima do que já foi feito.
    private void Forward(PackageList next, PackageList current)
    {
        foreach (var (name, hash) in next.Files.Where(f => f.Key != PackageList.Program))
        {
            At("arquivo " + name);
            var here = PackageList.HashOf(Target(name));
            if (here is null || (here != hash && current.Files.GetValueOrDefault(name) == here))
            {
                SafeFile.Copy(Path.Combine(Next, name), Target(name));
            }
        }

        foreach (var (name, hash) in current.Files.Where(f => !next.Files.ContainsKey(f.Key)))
        {
            At("tirar " + name);
            if (PackageList.HashOf(Target(name)) == hash)
            {
                File.Delete(Target(name));
            }
        }

        At("programa");
        if (PackageList.HashOf(_program) != next.Files[PackageList.Program])
        {
            ReplaceProgram(Path.Combine(Next, PackageList.Program));
        }

        At("lista");
        next.Write(_folder);
        At("limpar");
        Discard(Next);
        File.Delete(Journal);
    }

    private void ReplaceProgram(string next)
    {
        try
        {
            File.Move(next, _program, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(next) && File.Exists(_program))
        {
            // Sem hard link, o Windows não troca um programa aberto, mas deixa mudar o nome dele.
            var leaving = Trash();
            File.Move(_program, leaving);
            At("sem programa");
            try
            {
                File.Move(next, _program);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                File.Move(leaving, _program);
                throw;
            }
        }
    }

    private void Undo(Entry entry, PackageList current)
    {
        foreach (var (name, hash) in current.Files.Where(f => f.Key != PackageList.Program))
        {
            if (PackageList.HashOf(Target(name)) != hash)
            {
                SafeFile.Copy(Path.Combine(Previous, name), Target(name));
            }
        }

        var next = PackageList.Read(Next);
        foreach (var name in entry.Added.Where(PackageList.IsSafeName))
        {
            if (next is not null && PackageList.HashOf(Target(name)) == next.Files.GetValueOrDefault(name))
            {
                File.Delete(Target(name));
            }
        }

        Discard(Previous);
    }

    private string Journal => Path.Combine(_work, JournalName);

    private string Target(string name) => name.Equals(PackageList.Program, StringComparison.OrdinalIgnoreCase) ? _program : Path.Combine(_folder, name);

    private static ReleaseVersion? VersionIn(string folder) => File.Exists(Path.Combine(folder, PackageList.Program)) ? PackageList.Read(folder)?.Version : null;

    private void At(string step) => Step?.Invoke(step);

    private string Trash()
    {
        Directory.CreateDirectory(_work);
        return Path.Combine(_work, "lixo-" + Guid.NewGuid().ToString("N"));
    }

    // O que um programa ainda aberto segura sai do caminho agora e some numa próxima abertura.
    private void Discard(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(folder))
        {
            try
            {
                File.Delete(file);
            }
            catch (UnauthorizedAccessException)
            {
                File.Move(file, Trash());
            }
        }

        Directory.Delete(folder, recursive: true);
    }

    private void Tidy()
    {
        if (!Directory.Exists(_work))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(_work, "lixo-*").Concat(Directory.GetFiles(_work, "*.zip")))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ainda aberto: fica para a próxima
            }
        }
    }

    private sealed record Entry(string From, string To, string Program, IReadOnlyList<string> Added);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, nint security);
}
