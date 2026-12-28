using System.IO;
using ModBridge.Studio.Language;
using ModBridge.Studio.Rpc;

namespace ModBridge.Studio.Services;

/// <summary>
/// Envolve o <see cref="LanguageService"/> (Roslyn): criado sob demanda, chamadas pesadas fora da thread da UI e
/// documentos do editor sincronizados (aberto/alterado/fechado/renomeado/excluído).
/// </summary>
internal sealed class LanguageHost : IDisposable
{
    private readonly LanguageServiceOptions _options;
    private readonly object _gate = new();
    private readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);
    private LanguageService? _service;
    private volatile string? _root;

    public LanguageHost(bool completionEnabled)
    {
        _options = new LanguageServiceOptions { CompletionEnabled = completionEnabled };
    }

    /// <summary>Legenda dos semantic tokens (estática).</summary>
    public static LegendDto Legend => new(LanguageService.TokenTypes, LanguageService.TokenModifiers);

    /// <summary>Desligado no modo jogar: abrir um projeto (para mudar as opções dele) não carrega o Roslyn.</summary>
    public bool Enabled { get; set; } = true;

    public bool HasProject => _root is not null;

    /// <summary>Autocomplete/ajuda de assinatura. Desligado: o serviço não cria nem aquece nada disso.</summary>
    public bool CompletionEnabled
    {
        get => _options.CompletionEnabled;
        set
        {
            LanguageService? service;
            lock (_gate)
            {
                _options.CompletionEnabled = value;
                service = _service;
            }

            if (service is not null)
            {
                service.CompletionEnabled = value;
            }
        }
    }

    private LanguageService Service
    {
        get
        {
            lock (_gate)
            {
                return _service ??= new LanguageService(_options);
            }
        }
    }

    // ------------------------------------------------------------------ projeto

    /// <summary>Carrega todos os .cs do projeto (fora da thread da UI).</summary>
    public Task OpenProjectAsync(string root, CancellationToken ct) => !Enabled ? Task.CompletedTask : Task.Run(
        () =>
        {
            var service = Service;
            lock (_gate)
            {
                _open.Clear();
            }

            if (_root is not null)
            {
                service.CloseProject();
            }

            service.OpenProject(root);
            _root = root;
        },
        ct);

    public void CloseProject()
    {
        LanguageService? service;
        lock (_gate)
        {
            _open.Clear();
            service = _service;
        }

        if (_root is not null)
        {
            _root = null;
            service?.CloseProject();
        }
    }

    // ------------------------------------------------------------------ documentos

    /// <summary>Documento aberto no editor (o texto do editor passa a valer, não o do disco).</summary>
    public void OpenDocument(string path, string text)
    {
        if (!Accepts(path))
        {
            return;
        }

        lock (_gate)
        {
            _open.Add(path);
        }

        Service.SetDocument(path, text);
    }

    /// <summary>Texto do editor mudou.</summary>
    public void ChangeDocument(string path, string text) => OpenDocument(path, text);

    /// <summary>Aba fechada: volta a valer o texto do disco (ou sai do projeto, se o arquivo não existe).</summary>
    public void CloseDocument(string path)
    {
        if (!Accepts(path))
        {
            return;
        }

        lock (_gate)
        {
            _open.Remove(path);
        }

        RevertToDisk(path);
    }

    /// <summary>Texto gravado/criado pelo Studio.</summary>
    public void SetDocument(string path, string text)
    {
        if (Accepts(path))
        {
            Service.SetDocument(path, text);
        }
    }

    public void RemoveDocument(string path)
    {
        if (!HasProject || !PathUtil.IsCode(path))
        {
            return;
        }

        lock (_gate)
        {
            _open.Remove(path);
        }

        Service.RemoveDocument(path);
    }

    public void RenameDocument(string oldPath, string newPath)
    {
        if (!HasProject)
        {
            return;
        }

        var oldCs = PathUtil.IsCode(oldPath);
        var newCs = PathUtil.IsCode(newPath);
        lock (_gate)
        {
            if (_open.Remove(oldPath) && newCs)
            {
                _open.Add(newPath);
            }
        }

        if (oldCs && newCs)
        {
            Service.RenameDocument(oldPath, newPath);
        }
        else if (oldCs)
        {
            Service.RemoveDocument(oldPath);
        }
        else if (newCs)
        {
            RevertToDisk(newPath);
        }
    }

    /// <summary>Arquivo mudou fora do Studio. Abertos no editor: o front-end decide (recarrega se não estiver sujo).</summary>
    public void OnDiskChanged(string path)
    {
        if (!Accepts(path))
        {
            return;
        }

        lock (_gate)
        {
            if (_open.Contains(path))
            {
                return;
            }
        }

        RevertToDisk(path);
    }

    /// <summary>Front-end recarregou: todos os documentos voltam ao texto do disco.</summary>
    public void RevertAllOpen()
    {
        string[] open;
        lock (_gate)
        {
            open = [.. _open];
            _open.Clear();
        }

        foreach (var path in open)
        {
            RevertToDisk(path);
        }
    }

    private void RevertToDisk(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Service.SetDocument(path, ReadShared(path));
            }
            else
            {
                Service.RemoveDocument(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Arquivo ocupado (sendo gravado por outro programa): o próximo evento do watcher tenta de novo.
        }
    }

    private bool Accepts(string path)
    {
        var root = _root;
        return root is not null && PathUtil.IsCode(path) && PathUtil.IsInside(root, path);
    }

    internal static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // ------------------------------------------------------------------ consultas (fora da thread da UI)

    public Task<int[]> GetSemanticTokensAsync(string path, CancellationToken ct) =>
        Run(s => s.GetSemanticTokensAsync(path, ct), Array.Empty<int>(), ct);

    public Task<IReadOnlyList<DiagnosticInfo>> GetDiagnosticsAsync(string path, CancellationToken ct) =>
        Run(s => s.GetDiagnosticsAsync(path, ct), (IReadOnlyList<DiagnosticInfo>)Array.Empty<DiagnosticInfo>(), ct);

    public Task<IReadOnlyList<DiagnosticInfo>> GetProjectDiagnosticsAsync(CancellationToken ct) =>
        Run(s => s.GetProjectDiagnosticsAsync(ct), (IReadOnlyList<DiagnosticInfo>)Array.Empty<DiagnosticInfo>(), ct);

    public Task<IReadOnlyList<TextEditInfo>> FormatDocumentAsync(string path, CancellationToken ct) =>
        Run(s => s.FormatDocumentAsync(path, ct), (IReadOnlyList<TextEditInfo>)Array.Empty<TextEditInfo>(), ct);

    public Task<IReadOnlyList<TextEditInfo>> FormatRangeAsync(RangeParams p, CancellationToken ct) =>
        Run(
            s => s.FormatRangeAsync(p.Path, p.StartLine, p.StartColumn, p.EndLine, p.EndColumn, ct),
            (IReadOnlyList<TextEditInfo>)Array.Empty<TextEditInfo>(),
            ct);

    public Task<IReadOnlyList<TextEditInfo>> FormatOnTypeAsync(string path, int line, int column, char typed, CancellationToken ct) =>
        Run(s => s.FormatOnTypeAsync(path, line, column, typed, ct), (IReadOnlyList<TextEditInfo>)Array.Empty<TextEditInfo>(), ct);

    public Task<CompletionListInfo> GetCompletionsAsync(string path, int line, int column, CancellationToken ct) =>
        CompletionEnabled
            ? Run(s => s.GetCompletionsAsync(path, line, column, ct), EmptyCompletions, ct)
            : Task.FromResult(EmptyCompletions);

    public Task<CompletionItemInfo> ResolveCompletionAsync(string path, CompletionItemInfo item, CancellationToken ct) =>
        CompletionEnabled
            ? Run(s => s.ResolveCompletionAsync(path, item, ct), item, ct)
            : Task.FromResult(item);

    public Task<SignatureHelpInfo?> GetSignatureHelpAsync(string path, int line, int column, CancellationToken ct) =>
        CompletionEnabled
            ? Run(s => s.GetSignatureHelpAsync(path, line, column, ct), (SignatureHelpInfo?)null, ct)
            : Task.FromResult<SignatureHelpInfo?>(null);

    public Task<HoverInfo?> GetHoverAsync(string path, int line, int column, CancellationToken ct) =>
        Run(s => s.GetHoverAsync(path, line, column, ct), (HoverInfo?)null, ct);

    public Task<IReadOnlyList<NavigationTarget>> GetDefinitionsAsync(string path, int line, int column, CancellationToken ct) =>
        Run(s => s.GetDefinitionsAsync(path, line, column, ct), (IReadOnlyList<NavigationTarget>)Array.Empty<NavigationTarget>(), ct);

    public Task<IReadOnlyList<NavigationTarget>> GetImplementationsAsync(string path, int line, int column, CancellationToken ct) =>
        Run(s => s.GetImplementationsAsync(path, line, column, ct), (IReadOnlyList<NavigationTarget>)Array.Empty<NavigationTarget>(), ct);

    public Task<IReadOnlyList<NavigationTarget>> GetReferencesAsync(string path, int line, int column, bool includeDeclaration, CancellationToken ct) =>
        Run(
            s => s.GetReferencesAsync(path, line, column, includeDeclaration, ct),
            (IReadOnlyList<NavigationTarget>)Array.Empty<NavigationTarget>(),
            ct);

    /// <summary>Documento de metadados (aba só leitura) pelo caminho virtual; nulo se não for de metadados.</summary>
    public Task<MetadataDocumentInfo?> GetMetadataDocumentAsync(string path, CancellationToken ct) =>
        Run(s => s.GetMetadataDocumentAsync(path, ct), (MetadataDocumentInfo?)null, ct);

    private static CompletionListInfo EmptyCompletions => new([], false);

    private Task<T> Run<T>(Func<LanguageService, Task<T>> call, T empty, CancellationToken ct)
    {
        if (!HasProject)
        {
            return Task.FromResult(empty);
        }

        var service = Service;
        return Task.Run(() => call(service), ct);
    }

    public void Dispose()
    {
        LanguageService? service;
        lock (_gate)
        {
            service = _service;
            _service = null;
        }

        service?.Dispose();
    }
}
