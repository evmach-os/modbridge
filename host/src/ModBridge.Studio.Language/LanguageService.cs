using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using ModBridge.Scripting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.Text;
using RoslynCompletionItem = Microsoft.CodeAnalysis.Completion.CompletionItem;

namespace ModBridge.Studio.Language;

/// <summary>
/// Serviços de linguagem C# do ModBridge Studio sobre o Roslyn: cores (semantic tokens), validação (compilador +
/// regras MB), formatação, autocomplete, ajuda de assinatura, hover e navegação (definição, referências,
/// implementações e documentos de metadados).
/// </summary>
/// <remarks>
/// <para>
/// Mantém um <see cref="AdhocWorkspace"/> com um único projeto: todos os <c>.cs</c> do projeto ModBridge aberto,
/// compilados com as mesmas opções e referências do runtime (<c>ScriptCompiler</c>). O texto dos documentos é o do
/// editor (<see cref="SetDocument"/>), não o do disco.
/// </para>
/// <para>
/// Documentos de metadados (assinaturas de uma DLL, como o "[from metadata]" do Visual Studio) ficam num segundo projeto
/// do mesmo workspace (<c>ModBridge.Metadados</c>, criado sob demanda, mesmas opções e referências) para que cores,
/// hover e navegação funcionem neles pelos caminhos de sempre. Têm caminho virtual sob <see cref="MetadataRoot"/>
/// (nunca gravado em disco), não entram em diagnósticos/formatação/autocomplete e são descartados ao abrir/fechar
/// projeto (<see cref="GetMetadataDocumentAsync"/> os regenera pelo caminho).
/// </para>
/// <para>
/// Thread-safe: mudanças no workspace são serializadas; consultas trabalham num instantâneo (snapshot) imutável e
/// aceitam cancelamento. Linhas e colunas são 1-based (como o Monaco), exceto nos semantic tokens (formato LSP).
/// Arquivos desconhecidos produzem resultados vazios (não exceções).
/// </para>
/// <para>
/// Com <see cref="CompletionEnabled"/> desligado nenhum serviço de completion do Roslyn é criado nem aquecido,
/// completion/ajuda de assinatura retornam vazio na hora e o que estiver em andamento é cancelado.
/// </para>
/// </remarks>
public sealed class LanguageService : IDisposable
{
    private static readonly CompletionListInfo s_emptyCompletions = new([], false);

    private readonly object _gate = new();
    private readonly AdhocWorkspace _workspace;
    private readonly ImmutableArray<MetadataReference> _references;
    private readonly Dictionary<string, DocumentId> _documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MetadataEntry> _metadataDocuments = new(StringComparer.OrdinalIgnoreCase);
    private readonly ProjectAiProfiles _aiProfiles = new();
    private ProjectId _projectId;
    private ProjectId? _metadataProjectId;
    private readonly Dictionary<string, string> _scripts = new(StringComparer.OrdinalIgnoreCase); // Lua, TypeScript e JavaScript
    private string? _projectRoot;
    private bool _completionEnabled;
    private CompletionService? _completionService;
    private CancellationTokenSource _completionCancellation = new();
    private CompletionCache? _completionCache;
    private long _completionGeneration;
    private bool _disposed;

    /// <summary>Cria o serviço (sem projeto aberto: documentos avulsos podem ser adicionados com <see cref="SetDocument"/>).</summary>
    /// <param name="options">Opções (nulo = padrão).</param>
    public LanguageService(LanguageServiceOptions? options = null)
    {
        options ??= new LanguageServiceOptions();
        _completionEnabled = options.CompletionEnabled;
        _references = ScriptWorkspaceSetup.GetReferences(options.AdditionalReferences);
        _workspace = new AdhocWorkspace(ScriptWorkspaceSetup.Host);
        _projectId = CreateProject(null, []);
    }

    /// <summary>
    /// Legenda dos tipos de semantic token (a posição na lista é o índice usado em <see cref="GetSemanticTokensAsync"/>):
    /// <c>keyword, controlKeyword, namespace, class, record, struct, interface, enum, enumMember, delegate,
    /// typeParameter, method, extensionMethod, property, field, event, parameter, variable, constant, label, string,
    /// stringEscape, number, comment, xmlDoc, operator, preprocessor, excluded</c>.
    /// </summary>
    public static IReadOnlyList<string> TokenTypes { get; } = Array.AsReadOnly(SemanticTokensEncoder.TokenTypes);

    /// <summary>Legenda dos modificadores (bit = índice): <c>static</c>.</summary>
    public static IReadOnlyList<string> TokenModifiers { get; } = Array.AsReadOnly(SemanticTokensEncoder.TokenModifiers);

    /// <summary>
    /// Pasta (virtual) dos documentos de metadados: <c>%TEMP%\modbridge-metadados</c>. Cada documento tem o caminho
    /// <c>&lt;MetadataRoot&gt;\&lt;nome do assembly&gt;\&lt;nome de metadados do tipo de topo&gt;.cs</c> (ex.:
    /// <c>...\ModBridge.Scripting\ModBridge.Scripting.ScriptContext.cs</c>) e nunca é gravado em disco.
    /// </summary>
    public static string MetadataRoot { get; } =
        Path.TrimEndingDirectorySeparator(ProjectLayout.NormalizePath(Path.Combine(Path.GetTempPath(), "modbridge-metadados")));

    /// <summary>O caminho é de um documento de metadados (sob <see cref="MetadataRoot"/>)?</summary>
    /// <param name="path">Caminho (qualquer forma; é normalizado).</param>
    public static bool IsMetadataPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = ProjectLayout.NormalizePath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return fullPath.StartsWith(MetadataRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Liga/desliga o autocomplete. Desligado: nenhum serviço de completion é criado/aquecido e
    /// <see cref="GetCompletionsAsync"/>, <see cref="ResolveCompletionAsync"/> e <see cref="GetSignatureHelpAsync"/>
    /// retornam vazio sem tocar no Roslyn Features; trabalho em andamento é cancelado. Religado, o serviço é criado
    /// de novo só no primeiro pedido.
    /// </summary>
    public bool CompletionEnabled
    {
        get
        {
            lock (_gate)
            {
                return _completionEnabled;
            }
        }

        set
        {
            CancellationTokenSource? toCancel = null;
            lock (_gate)
            {
                if (_completionEnabled == value)
                {
                    return;
                }

                _completionEnabled = value;
                if (!value && !_disposed)
                {
                    // Solta o serviço e cancela o que estiver rodando; religado, tudo é criado de novo sob demanda.
                    _completionService = null;
                    _completionCache = null;
                    toCancel = _completionCancellation;
                    _completionCancellation = new CancellationTokenSource();
                }
            }

            // Sem Dispose: pedidos em andamento ainda podem ligar tokens a esta fonte (já cancelada).
            toCancel?.Cancel();
        }
    }

    /// <summary>Sonda para testes: o serviço de completion do Roslyn já foi obtido (e não descartado ao desligar)?</summary>
    internal bool IsCompletionServiceCreated
    {
        get
        {
            lock (_gate)
            {
                return _completionService is not null;
            }
        }
    }

    // ------------------------------------------------------------------ projeto e documentos

    /// <summary>
    /// Abre um projeto: carrega do disco todos os <c>.cs</c> (recursivo, exceto <c>bin/</c>, <c>obj/</c>,
    /// <c>.state/</c> e <c>.studio/</c>) num projeto novo, descartando o anterior.
    /// </summary>
    /// <param name="projectDirectory">Pasta do projeto (a que tem o <c>modbridge.project.json</c>).</param>
    public void OpenProject(string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var root = ProjectLayout.NormalizePath(projectDirectory);
        var files = new List<(string Path, string Text)>();
        foreach (var path in ProjectLayout.EnumerateSourceFiles(root))
        {
            files.Add((path, ReadFile(path)));
        }

        var scripts = ScriptProject.EnumerateSourceFiles(root, [".lua", ".ts", ".js"]).Select(p => (Path: ProjectLayout.NormalizePath(p), Text: ReadFile(p))).ToList();

        lock (_gate)
        {
            ThrowIfDisposed();
            _completionCache = null;
            _projectId = CreateProject(root, files);
            _scripts.Clear();
            foreach (var (path, text) in scripts)
            {
                _scripts[path] = text;
            }
        }

        _aiProfiles.Reset(root);
    }

    /// <summary>Fecha o projeto (fica um projeto vazio, sem raiz).</summary>
    public void CloseProject()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            _completionCache = null;
            _projectId = CreateProject(null, []);
            _scripts.Clear();
        }

        _aiProfiles.Reset(null);
    }

    /// <summary>
    /// Cria ou atualiza um documento com o texto do editor (não lê o disco). Com projeto aberto, só entram
    /// <c>.cs</c> dentro da raiz e fora das pastas ignoradas; os demais são ignorados — exceto o
    /// <c>modbridge.project.json</c> da raiz, cujos perfis de IA (<c>ai.profiles</c>) passam a valer para a MB0008.
    /// Caminhos de metadados (<see cref="IsMetadataPath"/>) são ignorados.
    /// </summary>
    /// <param name="path">Caminho do arquivo.</param>
    /// <param name="text">Texto atual no editor.</param>
    public void SetDocument(string path, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = ProjectLayout.NormalizePath(path);
        if (IsMetadataPath(fullPath))
        {
            return;
        }

        if (_aiProfiles.IsManifest(fullPath))
        {
            _aiProfiles.SetText(text ?? string.Empty);
            return;
        }

        var sourceText = SourceText.From(text ?? string.Empty, Encoding.UTF8);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (IsScript(fullPath))
            {
                if (_projectRoot is { } root && !ScriptProject.IsExcludedPath(root, fullPath))
                {
                    _scripts[fullPath] = text ?? string.Empty;
                }

                return;
            }

            if (_documents.TryGetValue(fullPath, out var id))
            {
                var solution = _workspace.CurrentSolution.WithDocumentText(id, sourceText, PreservationMode.PreserveIdentity);
                Apply(solution);
                return;
            }

            if (ProjectLayout.IsProjectSourceFile(_projectRoot, fullPath))
            {
                AddDocumentCore(fullPath, sourceText);
            }
        }
    }

    /// <summary>Remove um documento (arquivo excluído). Caminhos de metadados são ignorados.</summary>
    /// <param name="path">Caminho do arquivo.</param>
    public void RemoveDocument(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = ProjectLayout.NormalizePath(path);
        if (IsMetadataPath(fullPath))
        {
            return;
        }

        lock (_gate)
        {
            ThrowIfDisposed();
            _scripts.Remove(fullPath);
            if (_documents.Remove(fullPath, out var id))
            {
                Apply(_workspace.CurrentSolution.RemoveDocument(id));
            }
        }
    }

    /// <summary>Renomeia/move um documento, mantendo o texto atual. Caminhos de metadados são ignorados.</summary>
    /// <param name="oldPath">Caminho antigo.</param>
    /// <param name="newPath">Caminho novo.</param>
    public void RenameDocument(string oldPath, string newPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);
        var oldFull = ProjectLayout.NormalizePath(oldPath);
        var newFull = ProjectLayout.NormalizePath(newPath);
        if (IsMetadataPath(oldFull) || IsMetadataPath(newFull))
        {
            return;
        }

        lock (_gate)
        {
            ThrowIfDisposed();
            if (_scripts.Remove(oldFull, out var script) && IsScript(newFull))
            {
                _scripts[newFull] = script;
            }

            if (!_documents.TryGetValue(oldFull, out var id))
            {
                return;
            }

            // O texto está em memória (TextLoader de texto pronto): a leitura completa na hora.
            var document = _workspace.CurrentSolution.GetDocument(id);
            SourceText text;
            if (document is null)
            {
                text = SourceText.From(string.Empty, Encoding.UTF8);
            }
            else if (!document.TryGetText(out var loaded))
            {
                text = document.GetTextAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            else
            {
                text = loaded;
            }

            _documents.Remove(oldFull);
            Apply(_workspace.CurrentSolution.RemoveDocument(id));

            if (_documents.TryGetValue(newFull, out var existing))
            {
                Apply(_workspace.CurrentSolution.WithDocumentText(existing, text, PreservationMode.PreserveIdentity));
            }
            else if (ProjectLayout.IsProjectSourceFile(_projectRoot, newFull))
            {
                AddDocumentCore(newFull, text);
            }
        }
    }

    // ------------------------------------------------------------------ cores

    /// <summary>
    /// Semantic tokens do documento inteiro, no formato LSP (<c>[deltaLine, deltaStartChar, length, tokenType,
    /// tokenModifiers]*</c>, 0-based e relativo ao token anterior; tokens nunca atravessam linhas). Tipos e
    /// modificadores indexam <see cref="TokenTypes"/>/<see cref="TokenModifiers"/>. Cores vêm só da classificação do
    /// Roslyn: palavras contextuais (<c>var</c>, <c>async</c>, <c>await</c>, <c>record</c>...) só são
    /// <c>keyword</c> onde o compilador as trata como palavra-chave. Vale também para documentos de metadados.
    /// </summary>
    public async Task<int[]> GetSemanticTokensAsync(string path, CancellationToken ct = default)
    {
        var document = GetDocumentSnapshot(path, includeMetadata: true);
        if (document is null)
        {
            return [];
        }

        var text = await document.GetTextAsync(ct).ConfigureAwait(false);
        if (text.Length == 0)
        {
            return [];
        }

        var spans = await Classifier.GetClassifiedSpansAsync(document, new TextSpan(0, text.Length), ct).ConfigureAwait(false);
        return SemanticTokensEncoder.Encode(text, spans, ct);
    }

    // ------------------------------------------------------------------ diagnósticos

    /// <summary>Diagnósticos do documento: erros/avisos do compilador (os mesmos do runtime) + regras MB (§6).</summary>
    public async Task<IReadOnlyList<DiagnosticInfo>> GetDiagnosticsAsync(string path, CancellationToken ct = default)
    {
        if (IsScript(path))
        {
            var full = ProjectLayout.NormalizePath(path);
            return (await CheckScriptsAsync(ct).ConfigureAwait(false) ?? []).Where(d => string.Equals(d.File, full, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var (document, root) = GetDocumentSnapshotWithRoot(path);
        if (document is null)
        {
            return [];
        }

        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        if (model is null)
        {
            return [];
        }

        var result = new List<DiagnosticInfo>();
        foreach (var diagnostic in model.GetDiagnostics(null, ct))
        {
            if (IsReported(diagnostic))
            {
                result.Add(ToDiagnosticInfo(diagnostic, document.FilePath));
            }
        }

        result.AddRange(await ModBridgeRules.AnalyzeAsync(document, root, null, ct, root is null ? null : _aiProfiles.Get()).ConfigureAwait(false));
        return Sort(result);
    }

    /// <summary>Diagnósticos do projeto inteiro (todos os documentos).</summary>
    public async Task<IReadOnlyList<DiagnosticInfo>> GetProjectDiagnosticsAsync(CancellationToken ct = default)
    {
        if (await CheckScriptsAsync(ct).ConfigureAwait(false) is { } scripts)
        {
            return scripts;
        }

        Project? project;
        string? root;
        DocumentId? globalUsingsId;
        lock (_gate)
        {
            ThrowIfDisposed();
            project = _workspace.CurrentSolution.GetProject(_projectId);
            root = _projectRoot;
            globalUsingsId = project?.Documents.FirstOrDefault(d => d.Name == ScriptWorkspaceSetup.GlobalUsingsDocumentName)?.Id;
        }

        if (project is null)
        {
            return [];
        }

        var compilation = await project.GetCompilationAsync(ct).ConfigureAwait(false);
        if (compilation is null)
        {
            return [];
        }

        SyntaxTree? globalUsingsTree = null;
        if (globalUsingsId is not null && project.GetDocument(globalUsingsId) is { } globalUsings)
        {
            globalUsingsTree = await globalUsings.GetSyntaxTreeAsync(ct).ConfigureAwait(false);
        }

        var result = new List<DiagnosticInfo>();
        foreach (var diagnostic in compilation.GetDiagnostics(ct))
        {
            if (!IsReported(diagnostic) || (globalUsingsTree is not null && diagnostic.Location.SourceTree == globalUsingsTree))
            {
                continue;
            }

            result.Add(ToDiagnosticInfo(diagnostic, null));
        }

        var sourceDocuments = project.Documents.Where(d => d.Id != globalUsingsId).ToList();
        var actions = await ModBridgeRules.CollectNamedComponentsAsync(sourceDocuments, ct).ConfigureAwait(false);
        var aiProfiles = root is null ? null : _aiProfiles.Get();
        foreach (var document in sourceDocuments)
        {
            ct.ThrowIfCancellationRequested();
            result.AddRange(await ModBridgeRules.AnalyzeAsync(document, root, actions, ct, aiProfiles).ConfigureAwait(false));
        }

        return Sort(result);
    }

    private static bool IsScript(string path) => ProjectLanguages.OfFile(path) is ProjectLanguages.Lua or ProjectLanguages.TypeScript;

    /// <summary>Confere um projeto em Lua ou TypeScript; nulo = é um projeto em C#, sem arquivos das outras linguagens.</summary>
    private async Task<IReadOnlyList<DiagnosticInfo>?> CheckScriptsAsync(CancellationToken ct)
    {
        string? root;
        Dictionary<string, string> files;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_scripts.Count == 0 || _projectRoot is null)
            {
                return null;
            }

            root = _projectRoot;
            files = new Dictionary<string, string>(_scripts, StringComparer.OrdinalIgnoreCase);
        }

        return await Task.Run(
            () =>
            {
                ScriptProject project;
                try
                {
                    project = ScriptProject.Load(root);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    return null;
                }

                return Sort(ScriptProjectCheck.Check(project, files).Select(d => new DiagnosticInfo(
                    d.FilePath ?? string.Empty,
                    d.Id,
                    d.Severity switch { ScriptDiagnosticSeverity.Error => "error", ScriptDiagnosticSeverity.Warning => "warning", _ => "info" },
                    d.Message,
                    Math.Max(1, d.Line),
                    Math.Max(1, d.Column),
                    Math.Max(1, d.Line),
                    Math.Max(1, d.Column) + 1)).ToList());
            },
            ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ formatação

    /// <summary>Formata o documento inteiro (edições mínimas de espaço em branco).</summary>
    public async Task<IReadOnlyList<TextEditInfo>> FormatDocumentAsync(string path, CancellationToken ct = default)
    {
        var document = GetDocumentSnapshot(path);
        return document is null
            ? []
            : await CodeFormatting.FormatDocumentAsync(_workspace, document, ct).ConfigureAwait(false);
    }

    /// <summary>Formata um trecho (posições 1-based, fim exclusivo).</summary>
    public async Task<IReadOnlyList<TextEditInfo>> FormatRangeAsync(
        string path, int startLine, int startColumn, int endLine, int endColumn, CancellationToken ct = default)
    {
        var document = GetDocumentSnapshot(path);
        return document is null
            ? []
            : await CodeFormatting.FormatRangeAsync(_workspace, document, startLine, startColumn, endLine, endColumn, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Formatação ao digitar <c>}</c>, <c>;</c> ou Enter (<c>'\n'</c>). A posição é a do cursor logo depois do
    /// caractere digitado (como o Monaco informa). Outros caracteres não geram edições.
    /// </summary>
    public async Task<IReadOnlyList<TextEditInfo>> FormatOnTypeAsync(string path, int line, int column, char typed, CancellationToken ct = default)
    {
        var document = GetDocumentSnapshot(path);
        return document is null
            ? []
            : await CodeFormatting.FormatOnTypeAsync(_workspace, document, line, column, typed, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ autocomplete

    /// <summary>
    /// Sugestões na posição do cursor (1-based). Desligado (<see cref="CompletionEnabled"/> falso): lista vazia,
    /// sem tocar no Roslyn. A documentação de cada item vem depois, por <see cref="ResolveCompletionAsync"/>.
    /// </summary>
    public async Task<CompletionListInfo> GetCompletionsAsync(string path, int line, int column, CancellationToken ct = default)
    {
        if (!TryBeginCompletionWork(path, out var document, out var disableToken))
        {
            return s_emptyCompletions;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disableToken);
        var token = linked.Token;
        try
        {
            var service = GetOrCreateCompletionService(document);
            if (service is null)
            {
                return s_emptyCompletions;
            }

            var text = await document.GetTextAsync(token).ConfigureAwait(false);
            var position = TextPositions.ToOffset(text, line, column);
            var list = await service.GetCompletionsAsync(document, position, CompletionTrigger.Invoke, cancellationToken: token).ConfigureAwait(false);
            var items = list.ItemsList;
            if (items.Count == 0)
            {
                return s_emptyCompletions;
            }

            var (startLine, startColumn) = TextPositions.ToLineColumn(text, list.Span.Start);
            var (endLine, endColumn) = TextPositions.ToLineColumn(text, list.Span.End);
            var generation = Interlocked.Increment(ref _completionGeneration);
            var result = new List<CompletionItemInfo>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var item = items[i];
                var insertText = item.Properties.TryGetValue("InsertionText", out var insertion) && !string.IsNullOrEmpty(insertion)
                    ? insertion
                    : item.DisplayText;
                result.Add(new CompletionItemInfo(
                    Label: item.DisplayTextPrefix + item.DisplayText + item.DisplayTextSuffix,
                    Kind: CompletionKinds.FromTags(item.Tags),
                    InsertText: insertText,
                    Detail: string.IsNullOrEmpty(item.InlineDescription) ? null : item.InlineDescription,
                    Documentation: null,
                    SortText: item.SortText,
                    FilterText: item.FilterText,
                    ReplaceStartLine: startLine,
                    ReplaceStartColumn: startColumn,
                    ReplaceEndLine: endLine,
                    ReplaceEndColumn: endColumn,
                    Data: string.Create(CultureInfo.InvariantCulture, $"{generation}:{i}")));
            }

            lock (_gate)
            {
                if (_completionEnabled && !_disposed)
                {
                    _completionCache = new CompletionCache(generation, document, items);
                }
            }

            return new CompletionListInfo(result, false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Cancelado porque o autocomplete foi desligado no meio do caminho.
            return s_emptyCompletions;
        }
    }

    /// <summary>
    /// Completa um item com detalhe (assinatura) e documentação (Markdown), sob demanda. Item desconhecido, lista
    /// antiga ou autocomplete desligado: devolve o próprio item.
    /// </summary>
    public async Task<CompletionItemInfo> ResolveCompletionAsync(string path, CompletionItemInfo item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        CompletionCache? cache;
        CompletionService? service;
        CancellationToken disableToken;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_completionEnabled)
            {
                return item;
            }

            cache = _completionCache;
            service = _completionService;
            disableToken = _completionCancellation.Token;
        }

        if (cache is null || service is null || !TryParseData(item.Data, out var generation, out var index) ||
            generation != cache.Generation || index < 0 || index >= cache.Items.Count ||
            !SamePath(cache.Document.FilePath, path))
        {
            return item;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disableToken);
        try
        {
            var description = await service.GetDescriptionAsync(cache.Document, cache.Items[index], linked.Token).ConfigureAwait(false);
            var text = description?.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                return item;
            }

            text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            var newLine = text.IndexOf('\n', StringComparison.Ordinal);
            var detail = newLine < 0 ? text : text[..newLine].Trim();
            var documentation = newLine < 0 ? null : text[(newLine + 1)..].Trim();
            return item with
            {
                Detail = detail,
                Documentation = string.IsNullOrEmpty(documentation) ? item.Documentation : documentation,
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return item;
        }
    }

    /// <summary>
    /// Ajuda de assinatura na posição (1-based), ou nulo fora de uma lista de argumentos. Também desligada com
    /// <see cref="CompletionEnabled"/> falso (retorna nulo sem trabalho).
    /// </summary>
    public async Task<SignatureHelpInfo?> GetSignatureHelpAsync(string path, int line, int column, CancellationToken ct = default)
    {
        if (!TryBeginCompletionWork(path, out var document, out var disableToken))
        {
            return null;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disableToken);
        try
        {
            var text = await document.GetTextAsync(linked.Token).ConfigureAwait(false);
            var position = TextPositions.ToOffset(text, line, column);
            return await SignatureHelpProvider.GetAsync(document, position, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ hover

    /// <summary>
    /// Hover na posição (1-based, caractere sob o mouse): assinatura do símbolo + resumo da documentação. Vale também
    /// para documentos de metadados.
    /// </summary>
    public async Task<HoverInfo?> GetHoverAsync(string path, int line, int column, CancellationToken ct = default)
    {
        var document = GetDocumentSnapshot(path, includeMetadata: true);
        if (document is null)
        {
            return null;
        }

        var text = await document.GetTextAsync(ct).ConfigureAwait(false);
        var position = TextPositions.ToOffset(text, line, column);
        return await HoverProvider.GetAsync(document, position, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ navegação

    /// <summary>
    /// Ir para definição (F12) na posição (1-based). Símbolo do código do usuário → suas declarações (classe partial →
    /// várias); símbolo de uma DLL → um destino <see cref="NavigationTarget.IsMetadata"/> no documento de metadados do
    /// tipo de topo (gerado na primeira vez). Vale também dentro de documentos de metadados. Nada sob o cursor ou
    /// arquivo desconhecido: lista vazia.
    /// </summary>
    public async Task<IReadOnlyList<NavigationTarget>> GetDefinitionsAsync(string path, int line, int column, CancellationToken ct = default)
    {
        var (document, scope) = GetNavigationSnapshot(path);
        if (document is null || scope is null)
        {
            return [];
        }

        var text = await document.GetTextAsync(ct).ConfigureAwait(false);
        var position = TextPositions.ToOffset(text, line, column);
        return await NavigationProvider.GetDefinitionsAsync(document, position, scope, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ir para implementações (Ctrl+F12) na posição (1-based): tipos que implementam a interface, classes derivadas
    /// (+ a própria, se não for abstrata), implementações/overrides do membro (+ o próprio, se tiver corpo). Só código do
    /// usuário. Outros símbolos: o mesmo que <see cref="GetDefinitionsAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<NavigationTarget>> GetImplementationsAsync(string path, int line, int column, CancellationToken ct = default)
    {
        var (document, scope) = GetNavigationSnapshot(path);
        if (document is null || scope is null)
        {
            return [];
        }

        var text = await document.GetTextAsync(ct).ConfigureAwait(false);
        var position = TextPositions.ToOffset(text, line, column);
        return await NavigationProvider.GetImplementationsAsync(document, position, scope, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Referências (Shift+F12) do símbolo na posição (1-based), só no código do usuário (nunca nos documentos de
    /// metadados), sem duplicatas e ordenadas por caminho, linha e coluna. Com <paramref name="includeDeclaration"/>,
    /// as declarações no código do usuário também entram. Funciona para símbolos de DLLs (ex.: todas as chamadas de
    /// <c>ctx.Log.Info</c>).
    /// </summary>
    public async Task<IReadOnlyList<NavigationTarget>> GetReferencesAsync(
        string path, int line, int column, bool includeDeclaration, CancellationToken ct = default)
    {
        var (document, scope) = GetNavigationSnapshot(path);
        if (document is null || scope is null)
        {
            return [];
        }

        var text = await document.GetTextAsync(ct).ConfigureAwait(false);
        var position = TextPositions.ToOffset(text, line, column);
        return await NavigationProvider.GetReferencesAsync(document, position, includeDeclaration, scope, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Documento de metadados de um caminho virtual (de um <see cref="NavigationTarget"/> com
    /// <see cref="NavigationTarget.IsMetadata"/>). Se não está em memória (ex.: projeto reaberto), é regenerado pelo
    /// caminho (pasta = assembly, arquivo = nome de metadados do tipo). Caminho que não é de metadados ou tipo não
    /// achado: nulo.
    /// </summary>
    public async Task<MetadataDocumentInfo?> GetMetadataDocumentAsync(string path, CancellationToken ct = default)
    {
        if (!IsMetadataPath(path))
        {
            return null;
        }

        var fullPath = ProjectLayout.NormalizePath(path);
        Project? project;
        ProjectId projectId;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_metadataDocuments.TryGetValue(fullPath, out var cached))
            {
                return ToInfo(cached.Document);
            }

            projectId = _projectId;
            project = _workspace.CurrentSolution.GetProject(projectId);
        }

        if (project is null || !MetadataAsSource.TryParsePath(fullPath, out var assemblyName, out var typeName))
        {
            return null;
        }

        var compilation = await project.GetCompilationAsync(ct).ConfigureAwait(false);
        var type = compilation is null ? null : MetadataAsSource.FindType(compilation, assemblyName, typeName);
        return type is null ? null : ToInfo(GetOrAddMetadataDocument(type, projectId, ct));
    }

    /// <summary>Libera o workspace e cancela o trabalho de autocomplete em andamento.</summary>
    public void Dispose()
    {
        CancellationTokenSource? toCancel;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _completionService = null;
            _completionCache = null;
            _documents.Clear();
            _metadataDocuments.Clear();
            _metadataProjectId = null;
            toCancel = _completionCancellation;
        }

        toCancel.Cancel();
        _workspace.Dispose();
    }

    // ------------------------------------------------------------------ internos

    /// <summary>Recria o projeto (sob o lock). Os documentos de metadados (e o projeto deles) são descartados.</summary>
    private ProjectId CreateProject(string? root, IReadOnlyList<(string Path, string Text)> files)
    {
        var projectId = ProjectId.CreateNewId("ModBridge");
        var documents = new List<DocumentInfo>(files.Count + 1)
        {
            DocumentInfo.Create(
                DocumentId.CreateNewId(projectId, ScriptWorkspaceSetup.GlobalUsingsDocumentName),
                ScriptWorkspaceSetup.GlobalUsingsDocumentName,
                loader: TextLoader.From(TextAndVersion.Create(SourceText.From(ScriptWorkspaceSetup.GlobalUsingsSource, Encoding.UTF8), VersionStamp.Create())),
                isGenerated: true),
        };

        _documents.Clear();
        foreach (var (path, text) in files)
        {
            var info = CreateDocumentInfo(projectId, root, path, SourceText.From(text, Encoding.UTF8));
            if (_documents.TryAdd(path, info.Id))
            {
                documents.Add(info);
            }
        }

        var projectInfo = ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            name: "ModBridge.Project",
            assemblyName: "ModBridge.Project",
            language: LanguageNames.CSharp,
            compilationOptions: ScriptWorkspaceSetup.CompilationOptions,
            parseOptions: ScriptWorkspaceSetup.ParseOptions,
            documents: documents,
            metadataReferences: _references);

        _workspace.ClearSolution();
        _metadataDocuments.Clear();
        _metadataProjectId = null;
        _workspace.AddProject(projectInfo);
        _projectRoot = root;
        return projectId;
    }

    /// <summary>Cria o projeto dos documentos de metadados (sob o lock): mesmas opções e referências, sem usings globais.</summary>
    private ProjectId CreateMetadataProject()
    {
        var projectId = ProjectId.CreateNewId("ModBridge.Metadados");
        var projectInfo = ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            name: "ModBridge.Metadados",
            assemblyName: "ModBridge.Metadados",
            language: LanguageNames.CSharp,
            compilationOptions: ScriptWorkspaceSetup.CompilationOptions,
            parseOptions: ScriptWorkspaceSetup.ParseOptions,
            metadataReferences: _references);
        _workspace.AddProject(projectInfo);
        return projectId;
    }

    /// <summary>
    /// Documento de metadados do tipo de topo: o já gerado ou um novo (gerado fora do lock). Só entra no workspace se o
    /// projeto principal ainda é <paramref name="mainProjectId"/>; senão é devolvido sem guardar (regenerado sob demanda).
    /// </summary>
    private MetadataDocument GetOrAddMetadataDocument(INamedTypeSymbol topLevelType, ProjectId mainProjectId, CancellationToken ct)
    {
        var path = MetadataAsSource.GetPath(topLevelType);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_metadataDocuments.TryGetValue(path, out var cached))
            {
                return cached.Document;
            }
        }

        // Gerar pode levar alguns ms nos tipos grandes do .NET: fora do lock.
        var generated = MetadataAsSource.Generate(topLevelType, ct);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_metadataDocuments.TryGetValue(path, out var cached))
            {
                return cached.Document;
            }

            if (!_projectId.Equals(mainProjectId))
            {
                return generated;
            }

            var projectId = _metadataProjectId ??= CreateMetadataProject();
            var info = DocumentInfo.Create(
                DocumentId.CreateNewId(projectId, generated.Path),
                Path.GetFileName(generated.Path),
                sourceCodeKind: SourceCodeKind.Regular,
                loader: TextLoader.From(TextAndVersion.Create(generated.Text, VersionStamp.Create(), generated.Path)),
                filePath: generated.Path);
            _workspace.AddDocument(info);
            _metadataDocuments[generated.Path] = new MetadataEntry(info.Id, generated);
            return generated;
        }
    }

    private static MetadataDocumentInfo ToInfo(MetadataDocument document) =>
        new(document.Path, document.Title, document.Text.ToString());

    /// <summary>Adiciona um documento (sob o lock).</summary>
    private void AddDocumentCore(string fullPath, SourceText text)
    {
        var info = CreateDocumentInfo(_projectId, _projectRoot, fullPath, text);
        _workspace.AddDocument(info);
        _documents[fullPath] = info.Id;
    }

    private static DocumentInfo CreateDocumentInfo(ProjectId projectId, string? root, string fullPath, SourceText text)
    {
        var folders = ProjectLayout.GetRelativeDirectorySegments(root, fullPath) ?? [];
        return DocumentInfo.Create(
            DocumentId.CreateNewId(projectId, fullPath),
            Path.GetFileName(fullPath),
            folders: folders,
            sourceCodeKind: SourceCodeKind.Regular,
            loader: TextLoader.From(TextAndVersion.Create(text, VersionStamp.Create(), fullPath)),
            filePath: fullPath);
    }

    private void Apply(Solution solution)
    {
        if (!_workspace.TryApplyChanges(solution))
        {
            throw new InvalidOperationException("Não foi possível aplicar a mudança no workspace do Roslyn.");
        }
    }

    private Document? GetDocumentSnapshot(string path, bool includeMetadata = false) =>
        GetDocumentSnapshotWithRoot(path, includeMetadata).Document;

    /// <summary>
    /// Instantâneo do documento: procura no projeto principal e, com <paramref name="includeMetadata"/>, depois nos
    /// documentos de metadados (cores, hover e navegação; diagnósticos e formatação não os veem).
    /// </summary>
    private (Document? Document, string? Root) GetDocumentSnapshotWithRoot(string path, bool includeMetadata = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (null, null);
        }

        var fullPath = ProjectLayout.NormalizePath(path);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_documents.TryGetValue(fullPath, out var id))
            {
                return (_workspace.CurrentSolution.GetDocument(id), _projectRoot);
            }

            if (includeMetadata && _metadataDocuments.TryGetValue(fullPath, out var entry))
            {
                return (_workspace.CurrentSolution.GetDocument(entry.Id), _projectRoot);
            }

            return (null, _projectRoot);
        }
    }

    /// <summary>Instantâneo para a navegação: o documento (do projeto principal ou de metadados) e o escopo da busca.</summary>
    private (Document? Document, NavigationScope? Scope) GetNavigationSnapshot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (null, null);
        }

        var fullPath = ProjectLayout.NormalizePath(path);
        lock (_gate)
        {
            ThrowIfDisposed();
            DocumentId? id = null;
            if (_documents.TryGetValue(fullPath, out var documentId))
            {
                id = documentId;
            }
            else if (_metadataDocuments.TryGetValue(fullPath, out var entry))
            {
                id = entry.Id;
            }

            var document = id is null ? null : _workspace.CurrentSolution.GetDocument(id);
            if (document is null)
            {
                return (null, null);
            }

            var mainProjectId = _projectId;
            var scope = new NavigationScope(
                mainProjectId,
                _metadataProjectId,
                (type, token) => GetOrAddMetadataDocument(type, mainProjectId, token));
            return (document, scope);
        }
    }

    /// <summary>Checa se o autocomplete está ligado e tira o instantâneo do documento + token de "desligou".</summary>
    private bool TryBeginCompletionWork(string path, out Document document, out CancellationToken disableToken)
    {
        document = null!;
        disableToken = default;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var fullPath = ProjectLayout.NormalizePath(path);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_completionEnabled || !_documents.TryGetValue(fullPath, out var id) ||
                _workspace.CurrentSolution.GetDocument(id) is not { } snapshot)
            {
                return false;
            }

            document = snapshot;
            disableToken = _completionCancellation.Token;
            return true;
        }
    }

    /// <summary>Obtém o serviço de completion do Roslyn, criando-o só agora (nunca com o autocomplete desligado).</summary>
    private CompletionService? GetOrCreateCompletionService(Document document)
    {
        lock (_gate)
        {
            if (!_completionEnabled || _disposed)
            {
                return null;
            }

            _completionService ??= CompletionService.GetService(document);
            return _completionService;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static string ReadFile(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static bool SamePath(string? documentPath, string path)
    {
        if (string.IsNullOrEmpty(documentPath) || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return string.Equals(documentPath, ProjectLayout.NormalizePath(path), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseData(string? data, out long generation, out int index)
    {
        generation = 0;
        index = -1;
        if (string.IsNullOrEmpty(data))
        {
            return false;
        }

        var colon = data.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 &&
            long.TryParse(data.AsSpan(0, colon), NumberStyles.Integer, CultureInfo.InvariantCulture, out generation) &&
            int.TryParse(data.AsSpan(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
    }

    /// <summary>Mesmo filtro do runtime: erros e avisos, sem os suprimidos.</summary>
    private static bool IsReported(Diagnostic diagnostic) =>
        !diagnostic.IsSuppressed && diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning;

    private static DiagnosticInfo ToDiagnosticInfo(Diagnostic diagnostic, string? fallbackFile)
    {
        var severity = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => "error",
            DiagnosticSeverity.Warning => "warning",
            DiagnosticSeverity.Info => "info",
            _ => "hint",
        };
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        var location = diagnostic.Location;
        if (!location.IsInSource)
        {
            return new DiagnosticInfo(fallbackFile ?? string.Empty, diagnostic.Id, severity, message, 1, 1, 1, 1);
        }

        var file = location.SourceTree?.FilePath;
        if (string.IsNullOrEmpty(file))
        {
            file = fallbackFile ?? string.Empty;
        }

        var (startLine, startColumn, endLine, endColumn) = TextPositions.ToRange(location.GetLineSpan());
        return new DiagnosticInfo(file, diagnostic.Id, severity, message, startLine, startColumn, endLine, endColumn);
    }

    private static IReadOnlyList<DiagnosticInfo> Sort(List<DiagnosticInfo> diagnostics) =>
        diagnostics
            .OrderBy(d => d.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.StartLine)
            .ThenBy(d => d.StartColumn)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>Última lista de completion (para o resolve achar o item do Roslyn pelo <c>Data</c>).</summary>
    private sealed record CompletionCache(long Generation, Document Document, IReadOnlyList<RoslynCompletionItem> Items);

    /// <summary>Documento de metadados no workspace (id no projeto <c>ModBridge.Metadados</c> + o gerado).</summary>
    private sealed record MetadataEntry(DocumentId Id, MetadataDocument Document);
}
