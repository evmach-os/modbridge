using System.Text;
using Microsoft.CodeAnalysis;

namespace ModBridge.Studio.Language;

/// <summary>
/// Hover: símbolo sob o cursor (declaração ou referência) exibido como em uma assinatura C#, mais o resumo da
/// documentação XML, em Markdown. Usa só o modelo semântico (nada do Roslyn Features); o símbolo vem do
/// <see cref="SymbolLocator"/> (o mesmo da navegação).
/// </summary>
internal static class HoverProvider
{
    private static readonly SymbolDisplayFormat s_format = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeVariance,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters |
            SymbolDisplayMemberOptions.IncludeType |
            SymbolDisplayMemberOptions.IncludeContainingType |
            SymbolDisplayMemberOptions.IncludeRef |
            SymbolDisplayMemberOptions.IncludeConstantValue,
        delegateStyle: SymbolDisplayDelegateStyle.NameAndSignature,
        extensionMethodStyle: SymbolDisplayExtensionMethodStyle.Default,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType |
            SymbolDisplayParameterOptions.IncludeName |
            SymbolDisplayParameterOptions.IncludeDefaultValue |
            SymbolDisplayParameterOptions.IncludeModifiers |
            SymbolDisplayParameterOptions.IncludeExtensionThis,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        localOptions: SymbolDisplayLocalOptions.IncludeType | SymbolDisplayLocalOptions.IncludeConstantValue,
        kindOptions: SymbolDisplayKindOptions.IncludeNamespaceKeyword |
            SymbolDisplayKindOptions.IncludeTypeKeyword |
            SymbolDisplayKindOptions.IncludeMemberKeyword,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>Hover na posição (offset do caractere sob o mouse) ou nulo.</summary>
    public static async Task<HoverInfo?> GetAsync(Document document, int position, CancellationToken cancellationToken)
    {
        var located = await SymbolLocator.FindAsync(document, position, cancellationToken).ConfigureAwait(false);
        if (located is null)
        {
            return null;
        }

        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var token = located.Token;
        var markdown = BuildMarkdown(located.Symbol, located.Model, token.SpanStart, cancellationToken);
        var (startLine, startColumn) = TextPositions.ToLineColumn(text, token.Span.Start);
        var (endLine, endColumn) = TextPositions.ToLineColumn(text, token.Span.End);
        return new HoverInfo(markdown, startLine, startColumn, endLine, endColumn);
    }

    private static string BuildMarkdown(ISymbol symbol, SemanticModel model, int position, CancellationToken cancellationToken)
    {
        string display;
        try
        {
            display = symbol is INamespaceOrTypeSymbol
                ? symbol.ToDisplayString(s_format)
                : symbol.ToMinimalDisplayString(model, position, s_format);
        }
        catch (ArgumentException)
        {
            display = symbol.ToDisplayString(s_format);
        }

        var sb = new StringBuilder();
        sb.Append("```csharp\n").Append(KindPrefix(symbol)).Append(display).Append("\n```");

        var docs = symbol is IParameterSymbol parameter
            ? ParameterDocs(parameter, cancellationToken)
            : DocumentationFormatter.ForSymbol(symbol, cancellationToken);
        if (!string.IsNullOrWhiteSpace(docs.Summary))
        {
            sb.Append("\n\n").Append(docs.Summary);
        }

        if (!string.IsNullOrWhiteSpace(docs.Returns))
        {
            sb.Append("\n\n**Retorna:** ").Append(docs.Returns);
        }

        return sb.ToString();
    }

    private static DocumentationParts ParameterDocs(IParameterSymbol parameter, CancellationToken cancellationToken)
    {
        var owner = DocumentationFormatter.ForSymbol(parameter.ContainingSymbol, cancellationToken);
        return owner.Parameters.TryGetValue(parameter.Name, out var doc)
            ? new DocumentationParts(doc, null, new Dictionary<string, string>())
            : DocumentationParts.Empty;
    }

    private static string KindPrefix(ISymbol symbol) => symbol switch
    {
        ILocalSymbol { IsConst: true } => "(constante local) ",
        ILocalSymbol => "(variável local) ",
        IParameterSymbol => "(parâmetro) ",
        IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => string.Empty,
        IFieldSymbol { IsConst: true } => "(constante) ",
        IFieldSymbol => "(campo) ",
        IRangeVariableSymbol => "(variável de consulta) ",
        ILabelSymbol => "(rótulo) ",
        ITypeParameterSymbol => "(parâmetro de tipo) ",
        IMethodSymbol { MethodKind: MethodKind.ReducedExtension } => "(extensão) ",
        IMethodSymbol { MethodKind: MethodKind.LocalFunction } => "(função local) ",
        _ => string.Empty,
    };
}
