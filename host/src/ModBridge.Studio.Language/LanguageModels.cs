namespace ModBridge.Studio.Language;

/// <summary>
/// Diagnóstico (compilador ou regra própria <c>MBxxxx</c>). Linhas e colunas 1-based; colunas em unidades UTF-16
/// (como o Monaco). O fim é exclusivo.
/// </summary>
/// <param name="File">Caminho completo do arquivo (vazio para diagnósticos sem local).</param>
/// <param name="Id">Id do diagnóstico (ex.: <c>CS1002</c>, <c>MB0004</c>).</param>
/// <param name="Severity"><c>error</c>, <c>warning</c>, <c>info</c> ou <c>hint</c>.</param>
/// <param name="Message">Mensagem.</param>
/// <param name="StartLine">Linha inicial (1-based).</param>
/// <param name="StartColumn">Coluna inicial (1-based).</param>
/// <param name="EndLine">Linha final (1-based).</param>
/// <param name="EndColumn">Coluna final (1-based, exclusiva).</param>
public sealed record DiagnosticInfo(
    string File,
    string Id,
    string Severity,
    string Message,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn);

/// <summary>
/// Edição de texto (troca o trecho [início, fim) por <paramref name="NewText"/>). Posições 1-based, relativas ao texto
/// original; uma lista de edições é ordenada e sem sobreposição (aplicar todas de uma vez, como o Monaco faz).
/// </summary>
/// <param name="StartLine">Linha inicial (1-based).</param>
/// <param name="StartColumn">Coluna inicial (1-based).</param>
/// <param name="EndLine">Linha final (1-based).</param>
/// <param name="EndColumn">Coluna final (1-based, exclusiva).</param>
/// <param name="NewText">Texto novo.</param>
public sealed record TextEditInfo(int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText);

/// <summary>Lista de sugestões do autocomplete.</summary>
/// <param name="Items">Itens.</param>
/// <param name="IsIncomplete">Se verdadeiro, o editor deve pedir de novo ao continuar digitando.</param>
public sealed record CompletionListInfo(IReadOnlyList<CompletionItemInfo> Items, bool IsIncomplete);

/// <summary>Item do autocomplete.</summary>
/// <param name="Label">Texto mostrado.</param>
/// <param name="Kind">Nome do <c>CompletionItemKind</c> do Monaco (ex.: <c>Method</c>, <c>Property</c>, <c>Keyword</c>).</param>
/// <param name="InsertText">Texto inserido ao aceitar.</param>
/// <param name="Detail">Detalhe curto (assinatura, namespace...); preenchido por <see cref="LanguageService.ResolveCompletionAsync"/>.</param>
/// <param name="Documentation">Documentação (Markdown); preenchida sob demanda por <see cref="LanguageService.ResolveCompletionAsync"/>.</param>
/// <param name="SortText">Chave de ordenação.</param>
/// <param name="FilterText">Texto usado para filtrar.</param>
/// <param name="ReplaceStartLine">Linha inicial do trecho substituído (1-based).</param>
/// <param name="ReplaceStartColumn">Coluna inicial do trecho substituído (1-based).</param>
/// <param name="ReplaceEndLine">Linha final do trecho substituído (1-based).</param>
/// <param name="ReplaceEndColumn">Coluna final do trecho substituído (1-based, exclusiva).</param>
/// <param name="Data">Identificador opaco do item (devolva-o intacto em <see cref="LanguageService.ResolveCompletionAsync"/>).</param>
public sealed record CompletionItemInfo(
    string Label,
    string Kind,
    string InsertText,
    string? Detail,
    string? Documentation,
    string SortText,
    string FilterText,
    int ReplaceStartLine,
    int ReplaceStartColumn,
    int ReplaceEndLine,
    int ReplaceEndColumn,
    string? Data);

/// <summary>Ajuda de assinatura (parâmetros da chamada em edição).</summary>
/// <param name="Signatures">Sobrecargas disponíveis.</param>
/// <param name="ActiveSignature">Índice da sobrecarga ativa.</param>
/// <param name="ActiveParameter">Índice do parâmetro ativo.</param>
public sealed record SignatureHelpInfo(IReadOnlyList<SignatureInfo> Signatures, int ActiveSignature, int ActiveParameter);

/// <summary>Uma assinatura (sobrecarga).</summary>
/// <param name="Label">Assinatura completa (ex.: <c>void IScriptLog.Info(string message)</c>).</param>
/// <param name="Documentation">Resumo da documentação XML (Markdown) ou nulo.</param>
/// <param name="Parameters">Parâmetros; cada rótulo é um trecho de <paramref name="Label"/>.</param>
public sealed record SignatureInfo(string Label, string? Documentation, IReadOnlyList<ParameterInfo> Parameters);

/// <summary>Parâmetro de uma assinatura.</summary>
/// <param name="Label">Rótulo (trecho da assinatura, ex.: <c>string message</c>).</param>
/// <param name="Documentation">Documentação do parâmetro (Markdown) ou nulo.</param>
public sealed record ParameterInfo(string Label, string? Documentation);

/// <summary>Conteúdo do hover (símbolo sob o mouse).</summary>
/// <param name="Markdown">Texto em Markdown (assinatura em bloco <c>csharp</c> + resumo da documentação).</param>
/// <param name="StartLine">Linha inicial do trecho (1-based).</param>
/// <param name="StartColumn">Coluna inicial do trecho (1-based).</param>
/// <param name="EndLine">Linha final do trecho (1-based).</param>
/// <param name="EndColumn">Coluna final do trecho (1-based, exclusiva).</param>
public sealed record HoverInfo(string Markdown, int StartLine, int StartColumn, int EndLine, int EndColumn);

/// <summary>
/// Destino de navegação (definição, referência, implementação). Linhas e colunas 1-based; a coluna final é exclusiva.
/// </summary>
/// <param name="Path">
/// Caminho completo do arquivo. Com <paramref name="IsMetadata"/> é um caminho virtual sob
/// <see cref="LanguageService.MetadataRoot"/> (nunca gravado em disco): o texto vem de
/// <see cref="LanguageService.GetMetadataDocumentAsync"/>.
/// </param>
/// <param name="StartLine">Linha inicial (1-based).</param>
/// <param name="StartColumn">Coluna inicial (1-based).</param>
/// <param name="EndLine">Linha final (1-based).</param>
/// <param name="EndColumn">Coluna final (1-based, exclusiva).</param>
/// <param name="IsMetadata">O destino está num documento gerado a partir dos metadados de uma DLL (só leitura).</param>
public sealed record NavigationTarget(string Path, int StartLine, int StartColumn, int EndLine, int EndColumn, bool IsMetadata);

/// <summary>
/// Documento gerado a partir dos metadados de uma DLL (assinaturas + documentação XML, sem o corpo dos métodos), como
/// o "[from metadata]" do Visual Studio. Só leitura.
/// </summary>
/// <param name="Path">Caminho virtual (sob <see cref="LanguageService.MetadataRoot"/>; nunca gravado em disco).</param>
/// <param name="Title">Título da aba (ex.: <c>List&lt;T&gt; [metadados]</c>).</param>
/// <param name="Text">Texto C# gerado.</param>
public sealed record MetadataDocumentInfo(string Path, string Title, string Text);
