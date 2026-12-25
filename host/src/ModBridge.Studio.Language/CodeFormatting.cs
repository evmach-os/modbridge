using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Options;
using Microsoft.CodeAnalysis.Text;

namespace ModBridge.Studio.Language;

/// <summary>
/// Formatação com o <see cref="Formatter"/> do Roslyn, estilo padrão do .NET (4 espaços, sem tabs, chaves em linha
/// própria — Allman). Devolve só as trocas de espaço em branco (edições mínimas), sem reescrever o documento.
/// </summary>
internal static class CodeFormatting
{
    /// <summary>Formata o documento inteiro.</summary>
    public static async Task<IReadOnlyList<TextEditInfo>> FormatDocumentAsync(
        Workspace workspace, Document document, CancellationToken cancellationToken)
    {
        var (text, root) = await LoadAsync(document, cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return [];
        }

        var changes = Formatter.GetFormattedTextChanges(root, root.FullSpan, workspace, CreateOptions(workspace, text), cancellationToken);
        return ToEdits(text, changes, null);
    }

    /// <summary>Formata um trecho (offsets).</summary>
    public static async Task<IReadOnlyList<TextEditInfo>> FormatRangeAsync(
        Workspace workspace, Document document, int startLine, int startColumn, int endLine, int endColumn, CancellationToken cancellationToken)
    {
        var (text, root) = await LoadAsync(document, cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return [];
        }

        var start = TextPositions.ToOffset(text, startLine, startColumn);
        var end = TextPositions.ToOffset(text, endLine, endColumn);
        if (end < start)
        {
            (start, end) = (end, start);
        }

        // Como no Visual Studio: o trecho vira linhas inteiras, incluindo a quebra de linha anterior — sem ela o
        // Roslyn não reindenta o primeiro token do trecho (a indentação é trivia da linha anterior).
        var firstLine = text.Lines.GetLineFromPosition(start);
        var lastLine = text.Lines.GetLineFromPosition(end);
        var spanStart = firstLine.LineNumber > 0 ? text.Lines[firstLine.LineNumber - 1].End : firstLine.Start;
        var span = TextSpan.FromBounds(spanStart, lastLine.End);
        var changes = Formatter.GetFormattedTextChanges(root, span, workspace, CreateOptions(workspace, text), cancellationToken);
        return ToEdits(text, changes, null);
    }

    /// <summary>
    /// Formatação ao digitar, como no Visual Studio: <c>}</c> formata o bloco e a instrução/membro dono dele;
    /// <c>;</c> formata a instrução/declaração que terminou; Enter formata a linha anterior (sem mexer na linha nova,
    /// para não desfazer a indentação automática do editor).
    /// </summary>
    /// <param name="workspace">Workspace (serviços de formatação).</param>
    /// <param name="document">Documento.</param>
    /// <param name="line">Linha do cursor depois da digitação (1-based).</param>
    /// <param name="column">Coluna do cursor depois da digitação (1-based).</param>
    /// <param name="typed">Caractere digitado.</param>
    /// <param name="cancellationToken">Cancelamento.</param>
    public static async Task<IReadOnlyList<TextEditInfo>> FormatOnTypeAsync(
        Workspace workspace, Document document, int line, int column, char typed, CancellationToken cancellationToken)
    {
        var (text, root) = await LoadAsync(document, cancellationToken).ConfigureAwait(false);
        if (root is null || text.Length == 0)
        {
            return [];
        }

        var position = TextPositions.ToOffset(text, line, column);
        TextSpan? span;
        TextSpan? allowed = null;
        switch (typed)
        {
            case '}':
                span = GetCloseBraceSpan(root, position);
                break;
            case ';':
                span = GetSemicolonSpan(root, position);
                break;
            case '\n':
            case '\r':
                span = GetPreviousLineSpan(text, position);
                allowed = span;
                break;
            default:
                return [];
        }

        if (span is null || span.Value.IsEmpty)
        {
            return [];
        }

        var changes = Formatter.GetFormattedTextChanges(root, span.Value, workspace, CreateOptions(workspace, text), cancellationToken);
        return ToEdits(text, changes, allowed);
    }

    private static async Task<(SourceText Text, SyntaxNode? Root)> LoadAsync(Document document, CancellationToken cancellationToken)
    {
        var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        return (text, root);
    }

    /// <summary>Opções: 4 espaços, sem tabs, quebra de linha igual à do documento; o resto é o padrão do .NET.</summary>
    private static OptionSet CreateOptions(Workspace workspace, SourceText text) =>
        workspace.CurrentSolution.Options
            .WithChangedOption(FormattingOptions.UseTabs, LanguageNames.CSharp, false)
            .WithChangedOption(FormattingOptions.TabSize, LanguageNames.CSharp, 4)
            .WithChangedOption(FormattingOptions.IndentationSize, LanguageNames.CSharp, 4)
            .WithChangedOption(FormattingOptions.NewLine, LanguageNames.CSharp, TextPositions.DetectNewLine(text));

    private static TextSpan? GetCloseBraceSpan(SyntaxNode root, int position)
    {
        var token = FindTokenEndingAt(root, position, SyntaxKind.CloseBraceToken);
        if (token is null)
        {
            return null;
        }

        var owner = FindBraceOwner(token.Value);
        return owner is null ? null : TextSpan.FromBounds(owner.FullSpan.Start, token.Value.Span.End);
    }

    private static TextSpan? GetSemicolonSpan(SyntaxNode root, int position)
    {
        var token = FindTokenEndingAt(root, position, SyntaxKind.SemicolonToken);
        if (token is null || token.Value.Parent is null)
        {
            return null;
        }

        var owner = token.Value.Parent;

        // "for (a; b; c)": o ";" do cabeçalho não termina instrução.
        if (owner is ForStatementSyntax)
        {
            return null;
        }

        return TextSpan.FromBounds(owner.FullSpan.Start, token.Value.Span.End);
    }

    private static TextSpan? GetPreviousLineSpan(SourceText text, int position)
    {
        var lineNumber = text.Lines.GetLineFromPosition(position).LineNumber;
        if (lineNumber == 0)
        {
            return null;
        }

        var previous = text.Lines[lineNumber - 1];
        var span = previous.Span;
        for (var i = span.Start; i < span.End; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return span;
            }
        }

        return null;
    }

    /// <summary>Token do tipo pedido que termina na posição do cursor (o caractere recém-digitado).</summary>
    private static SyntaxToken? FindTokenEndingAt(SyntaxNode root, int position, SyntaxKind kind)
    {
        if (position <= 0)
        {
            return null;
        }

        var token = root.FindToken(Math.Min(position - 1, Math.Max(0, root.FullSpan.End - 1)));
        if (token.IsKind(kind) && !token.IsMissing && token.Span.End == position)
        {
            return token;
        }

        return null;
    }

    /// <summary>
    /// Dono do bloco fechado por <c>}</c>: sobe de blocos/cláusulas (else, catch, finally, lambda, inicializador) até a
    /// instrução ou membro que os contém — é o trecho que o VS formata.
    /// </summary>
    private static SyntaxNode? FindBraceOwner(SyntaxToken closeBrace)
    {
        for (var node = closeBrace.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case BlockSyntax block when block.Parent is BlockSyntax or SwitchSectionSyntax or GlobalStatementSyntax:
                    return block;
                case BlockSyntax:
                    continue;
                case StatementSyntax or MemberDeclarationSyntax or AccessorDeclarationSyntax or SwitchSectionSyntax:
                    return node;
                case CompilationUnitSyntax:
                    return null;
            }
        }

        return closeBrace.Parent;
    }

    private static IReadOnlyList<TextEditInfo> ToEdits(SourceText text, IEnumerable<TextChange> changes, TextSpan? allowed)
    {
        var edits = new List<TextEditInfo>();
        foreach (var change in changes.OrderBy(c => c.Span.Start))
        {
            if (allowed is { } limit && (change.Span.Start < limit.Start || change.Span.End > limit.End))
            {
                continue;
            }

            var newText = change.NewText ?? string.Empty;
            if (text.ToString(change.Span) == newText)
            {
                continue;
            }

            edits.Add(TextPositions.ToEdit(text, change));
        }

        return edits;
    }
}
