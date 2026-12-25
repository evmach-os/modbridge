using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ModBridge.Studio.Language;

/// <summary>Símbolo achado sob o cursor, com o token e o modelo semântico usados para achá-lo.</summary>
/// <param name="Symbol">Símbolo (declaração ou referência), sem normalização.</param>
/// <param name="Token">Token do identificador (ou <c>this</c>/<c>base</c>/tipo predefinido).</param>
/// <param name="Model">Modelo semântico do documento.</param>
internal sealed record LocatedSymbol(ISymbol Symbol, SyntaxToken Token, SemanticModel Model);

/// <summary>
/// Acha o símbolo sob o cursor (usado pelo hover e pela navegação): o token interessante na posição (aceita o cursor
/// logo depois do identificador) e o símbolo dele — o declarado, se o token é o nome de uma declaração, senão o
/// referenciado (em <c>new T(...)</c> e em atributos o Roslyn pode devolver o construtor).
/// </summary>
internal static class SymbolLocator
{
    /// <summary>Símbolo na posição (offset do caractere sob o cursor) ou nulo.</summary>
    public static async Task<LocatedSymbol?> FindAsync(Document document, int position, CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        var text = await document.GetTextAsync(ct).ConfigureAwait(false);
        if (root is null || text.Length == 0)
        {
            return null;
        }

        var token = FindInterestingToken(root, Math.Clamp(position, 0, text.Length));
        if (token is null)
        {
            return null;
        }

        var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        if (model is null)
        {
            return null;
        }

        var tokenValue = token.Value;
        var symbol = GetSymbol(model, tokenValue, ct);
        return symbol is null ? null : new LocatedSymbol(symbol, tokenValue, model);
    }

    /// <summary>Token interessante na posição (identificador, <c>this</c>, <c>base</c> ou tipo predefinido) ou nulo.</summary>
    public static SyntaxToken? FindInterestingToken(SyntaxNode root, int position)
    {
        var end = root.FullSpan.End;
        if (end == 0)
        {
            return null;
        }

        var token = root.FindToken(Math.Min(position, end - 1));
        if (IsInteresting(token) && token.Span.Contains(position))
        {
            return token;
        }

        // Cursor logo depois do identificador (ex.: fim da palavra).
        if (position > 0)
        {
            var previous = root.FindToken(Math.Min(position - 1, end - 1));
            if (IsInteresting(previous) && previous.Span.End == position)
            {
                return previous;
            }
        }

        return null;
    }

    /// <summary>Símbolo do token: o declarado (se o token é o nome da declaração) ou o referenciado.</summary>
    public static ISymbol? GetSymbol(SemanticModel model, SyntaxToken token, CancellationToken ct)
    {
        var node = token.Parent;
        if (node is null)
        {
            return null;
        }

        // Declaração (classe, método, variável, parâmetro...): o identificador é o nome declarado.
        var declared = model.GetDeclaredSymbol(node, ct);
        if (declared is not null && declared.Locations.Any(l => l.IsInSource && l.SourceSpan == token.Span))
        {
            return declared;
        }

        // Referência (em "new T(...)" e em atributos o Roslyn pode devolver o construtor, que também serve).
        var info = model.GetSymbolInfo(node, ct);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        if (symbol is not null)
        {
            return symbol;
        }

        return declared ?? model.GetTypeInfo(node, ct).Type;
    }

    private static bool IsInteresting(SyntaxToken token) =>
        token.IsKind(SyntaxKind.IdentifierToken) ||
        token.IsKind(SyntaxKind.ThisKeyword) ||
        token.IsKind(SyntaxKind.BaseKeyword) ||
        (token.Parent is PredefinedTypeSyntax);
}
