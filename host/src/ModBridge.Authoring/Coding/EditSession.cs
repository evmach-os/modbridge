using System.Text;

namespace ModBridge.Authoring.Coding;

/// <summary>Quem grava de verdade (no Studio, o <c>ProjectService</c>, que mantém o editor e o Roslyn em dia).</summary>
public interface IProjectWriter
{
    /// <summary>Grava o texto inteiro do arquivo (criando a pasta).</summary>
    void Write(string fullPath, string text);

    /// <summary>Apaga o arquivo (desfazer de um arquivo novo).</summary>
    void Delete(string fullPath);
}

/// <summary>Uma alteração proposta pela IA (ainda não gravada).</summary>
/// <param name="Path">Caminho relativo ao projeto, com <c>/</c>.</param>
/// <param name="IsNew">Arquivo novo.</param>
/// <param name="Added">Linhas acrescentadas.</param>
/// <param name="Removed">Linhas removidas.</param>
/// <param name="Lines">O diff.</param>
public sealed record ProposedChange(string Path, bool IsNew, int Added, int Removed, IReadOnlyList<DiffLine> Lines);

/// <summary>Um lote aplicado, que dá para desfazer.</summary>
/// <param name="Id">Número do lote.</param>
/// <param name="Title">O pedido que o gerou.</param>
/// <param name="Files">Arquivos gravados.</param>
/// <param name="AppliedAt">Quando.</param>
public sealed record AppliedBatch(int Id, string Title, IReadOnlyList<string> Files, DateTimeOffset AppliedAt);

/// <summary>
/// As edições da IA ficam na memória até o usuário aplicar: a IA lê, edita e compila por cima desta camada, o usuário vê o diff
/// e só <see cref="Apply"/> grava no disco. Cada aplicação guarda o texto anterior para <see cref="Undo"/>. Nos dois sentidos, um
/// arquivo que mudou por fora no meio do caminho é conflito: nada é sobrescrito.
/// </summary>
public sealed class EditSession(ProjectSandbox sandbox, IProjectWriter writer)
{
    private const int MaxUndo = 50;

    private sealed class Staged(string? original)
    {
        public string? Original { get; } = original;

        public string Text { get; set; } = original ?? string.Empty;

        public bool Changed => Original is null || Original != Text;
    }

    private sealed record Batch(AppliedBatch Info, IReadOnlyList<(string Path, string? Before, string After)> Files);

    private readonly object _lock = new();
    private readonly SortedDictionary<string, Staged> _staged = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Batch> _applied = [];
    private int _nextBatch = 1;

    /// <summary>A cerca do projeto.</summary>
    public ProjectSandbox Sandbox => sandbox;

    /// <summary>Há alteração proposta?</summary>
    public bool HasChanges
    {
        get
        {
            lock (_lock)
            {
                return _staged.Values.Any(s => s.Changed);
            }
        }
    }

    /// <summary>Lotes aplicados, do mais novo para o mais antigo.</summary>
    public IReadOnlyList<AppliedBatch> Applied
    {
        get
        {
            lock (_lock)
            {
                return _applied.Select(b => b.Info).Reverse().ToList();
            }
        }
    }

    /// <summary>O texto como a IA o vê: a proposta, se houver; senão o disco.</summary>
    public string Read(string relative)
    {
        var full = sandbox.ResolveRead(relative);
        var key = sandbox.Normalize(relative, write: false);
        lock (_lock)
        {
            return _staged.TryGetValue(key, out var staged)
                ? staged.Text
                : ReadDisk(full) ?? throw new AuthoringException($"O arquivo não existe: {key}");
        }
    }

    /// <summary>O arquivo existe (no disco ou proposto)?</summary>
    public bool Exists(string relative)
    {
        var full = sandbox.ResolveRead(relative);
        lock (_lock)
        {
            return _staged.ContainsKey(sandbox.Normalize(relative, write: false)) || File.Exists(full);
        }
    }

    /// <summary>Propõe o texto inteiro de um arquivo (novo ou não). Mantém o fim de linha que o arquivo já usa.</summary>
    public string Write(string relative, string text)
    {
        var full = sandbox.ResolveWrite(relative);
        var key = sandbox.Normalize(relative, write: true);
        if (Encoding.UTF8.GetByteCount(text) > ProjectSandbox.MaxFileBytes)
        {
            throw new AuthoringException($"{key}: texto grande demais (máx. {ProjectSandbox.MaxFileBytes / 1024} KB).");
        }

        lock (_lock)
        {
            if (!_staged.TryGetValue(key, out var staged))
            {
                staged = new Staged(ReadDisk(full));
                _staged[key] = staged;
            }

            var crlf = (staged.Original ?? "\r\n").Contains("\r\n", StringComparison.Ordinal);
            var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            staged.Text = crlf ? normalized.Replace("\n", "\r\n", StringComparison.Ordinal) : normalized;
        }

        return key;
    }

    /// <summary>Troca um trecho que aparece uma única vez no arquivo (o fim de linha não precisa bater).</summary>
    public string Replace(string relative, string oldText, string newText)
    {
        var current = Read(relative).Replace("\r\n", "\n", StringComparison.Ordinal);
        var wanted = (oldText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (wanted.Length == 0)
        {
            throw new AuthoringException("Informe o trecho antigo (copie-o do arquivo).");
        }

        var first = current.IndexOf(wanted, StringComparison.Ordinal);
        if (first < 0)
        {
            throw new AuthoringException("O trecho antigo não está no arquivo: leia o arquivo de novo e copie o trecho exatamente, com os espaços.");
        }

        if (current.IndexOf(wanted, first + 1, StringComparison.Ordinal) >= 0)
        {
            throw new AuthoringException("O trecho antigo aparece mais de uma vez: inclua mais linhas em volta.");
        }

        var replacement = (newText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Write(relative, string.Concat(current.AsSpan(0, first), replacement, current.AsSpan(first + wanted.Length)));
    }

    /// <summary>Caminho absoluto e texto de cada proposta (para compilar por cima do disco).</summary>
    public IReadOnlyList<(string FullPath, string Text)> Overlay()
    {
        lock (_lock)
        {
            return _staged.Select(p => (Path.Combine(sandbox.Root, p.Key.Replace('/', Path.DirectorySeparatorChar)), p.Value.Text)).ToList();
        }
    }

    /// <summary>As propostas com o diff.</summary>
    public IReadOnlyList<ProposedChange> Changes()
    {
        lock (_lock)
        {
            return _staged
                .Where(p => p.Value.Changed)
                .Select(p =>
                {
                    var lines = TextDiff.Compute(p.Value.Original, p.Value.Text);
                    return new ProposedChange(
                        p.Key, p.Value.Original is null, lines.Count(l => l.Kind == "add"), lines.Count(l => l.Kind == "del"), lines);
                })
                .ToList();
        }
    }

    /// <summary>Joga fora as propostas (todas, ou só <paramref name="paths"/>).</summary>
    public void Discard(IReadOnlyCollection<string>? paths = null)
    {
        lock (_lock)
        {
            foreach (var key in Selected(paths))
            {
                _staged.Remove(key);
            }
        }
    }

    /// <summary>Grava as propostas (todas, ou só <paramref name="paths"/>). Ou grava todas, ou nenhuma.</summary>
    /// <exception cref="AuthoringException">Nada a aplicar, arquivo mudou por fora ou falha ao gravar (o que foi gravado volta).</exception>
    public AppliedBatch Apply(string title, IReadOnlyCollection<string>? paths = null)
    {
        lock (_lock)
        {
            var files = Selected(paths)
                .Where(k => _staged[k].Changed)
                .Select(k => (Path: k, Before: _staged[k].Original, After: _staged[k].Text))
                .ToList();
            if (files.Count == 0)
            {
                throw new AuthoringException("Não há alterações para aplicar.");
            }

            // Confere tudo de novo antes de gravar a primeira: caminho dentro do projeto e disco igual ao que a IA leu.
            foreach (var (path, before, _) in files)
            {
                if (ReadDisk(sandbox.ResolveWrite(path)) != before)
                {
                    throw new AuthoringException($"{path} mudou depois que a IA o leu. Descarte a proposta (ou só este arquivo) e peça de novo.");
                }
            }

            WriteAll(files.Select(f => (f.Path, f.Before, (string?)f.After)).ToList());
            var info = new AppliedBatch(_nextBatch++, title, files.Select(f => f.Path).ToList(), DateTimeOffset.Now);
            _applied.Add(new Batch(info, files));
            if (_applied.Count > MaxUndo)
            {
                _applied.RemoveAt(0);
            }

            foreach (var file in files)
            {
                _staged.Remove(file.Path);
            }

            return info;
        }
    }

    /// <summary>Desfaz o último lote aplicado: devolve o texto anterior e apaga os arquivos que eram novos.</summary>
    /// <exception cref="AuthoringException">Nada a desfazer ou algum arquivo mudou depois de aplicado.</exception>
    public AppliedBatch Undo()
    {
        lock (_lock)
        {
            if (_applied.Count == 0)
            {
                throw new AuthoringException("Não há alteração aplicada para desfazer.");
            }

            var batch = _applied[^1];
            foreach (var (path, _, after) in batch.Files)
            {
                if (ReadDisk(sandbox.ResolveWrite(path)) != after)
                {
                    throw new AuthoringException($"{path} foi alterado depois de aplicado: desfazer apagaria essas mudanças. Desfaça à mão (Ctrl+Z no editor).");
                }
            }

            WriteAll(batch.Files.Select(f => (f.Path, (string?)f.After, f.Before)).ToList());
            _applied.RemoveAt(_applied.Count - 1);
            foreach (var file in batch.Files)
            {
                _staged.Remove(file.Path); // uma proposta feita por cima do lote perdeu a base
            }

            return batch.Info;
        }
    }

    private List<string> Selected(IReadOnlyCollection<string>? paths) =>
        paths is null
            ? [.. _staged.Keys]
            : _staged.Keys.Where(k => paths.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();

    private void WriteAll(List<(string Path, string? From, string? To)> files)
    {
        var done = new List<(string Path, string? From)>();
        try
        {
            foreach (var (path, from, to) in files)
            {
                Put(path, to);
                done.Add((path, from));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            foreach (var (path, from) in done)
            {
                try
                {
                    Put(path, from);
                }
                catch (Exception inner) when (inner is not OutOfMemoryException)
                {
                    throw new AuthoringException($"Falha ao gravar ({ex.Message}) e ao devolver {path} ({inner.Message}): confira esse arquivo.", ex);
                }
            }

            throw new AuthoringException($"Nada foi alterado: {ex.Message}", ex);
        }
    }

    private void Put(string path, string? text)
    {
        var full = sandbox.ResolveWrite(path);
        if (text is null)
        {
            writer.Delete(full);
        }
        else
        {
            writer.Write(full, text);
        }
    }

    private static string? ReadDisk(string full)
    {
        if (!File.Exists(full))
        {
            return null;
        }

        try
        {
            if (new FileInfo(full).Length > ProjectSandbox.MaxFileBytes)
            {
                throw new AuthoringException($"{Path.GetFileName(full)} é grande demais para a IA (máx. {ProjectSandbox.MaxFileBytes / 1024} KB).");
            }

            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AuthoringException($"Não foi possível ler {Path.GetFileName(full)}: {ex.Message}", ex);
        }
    }
}

/// <summary>Grava direto no disco (testes e uso fora do Studio).</summary>
public sealed class DiskProjectWriter : IProjectWriter
{
    /// <inheritdoc />
    public void Write(string fullPath, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temp = fullPath + ".mb-tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, fullPath, overwrite: true);
    }

    /// <inheritdoc />
    public void Delete(string fullPath) => File.Delete(fullPath);
}
