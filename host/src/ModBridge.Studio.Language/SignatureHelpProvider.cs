using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ModBridge.Studio.Language;

/// <summary>
/// Ajuda de assinatura própria (o serviço do Roslyn é interno): acha a lista de argumentos em volta do cursor
/// (chamada, <c>new</c>, <c>base(...)</c>/<c>this(...)</c>, indexador, atributo), pega as sobrecargas pelo modelo
/// semântico e escolhe o parâmetro ativo pela quantidade de vírgulas (ou pelo nome, em argumento nomeado).
/// </summary>
internal static class SignatureHelpProvider
{
    private static readonly SymbolDisplayFormat s_typeFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat s_parameterFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType |
            SymbolDisplayParameterOptions.IncludeName |
            SymbolDisplayParameterOptions.IncludeDefaultValue |
            SymbolDisplayParameterOptions.IncludeModifiers |
            SymbolDisplayParameterOptions.IncludeExtensionThis,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>Calcula a ajuda de assinatura na posição (offset) ou nulo se o cursor não está numa lista de argumentos.</summary>
    public static async Task<SignatureHelpInfo?> GetAsync(Document document, int position, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return null;
        }

        var site = FindCallSite(root, position);
        if (site is null)
        {
            return null;
        }

        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return null;
        }

        var candidates = GetCandidates(model, site.Owner, position, cancellationToken);
        if (candidates.Count == 0)
        {
            return null;
        }

        var resolved = GetResolvedSymbol(model, site.Owner, cancellationToken);
        var activeSignature = ChooseActiveSignature(candidates, resolved, site.ArgumentIndex);
        var signatures = new List<SignatureInfo>(candidates.Count);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            signatures.Add(BuildSignature(candidate, model, position, cancellationToken));
        }

        var activeParameter = site.ArgumentIndex;
        if (site.ArgumentName is not null)
        {
            var parameters = GetParameters(candidates[activeSignature]);
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].Name == site.ArgumentName)
                {
                    activeParameter = i;
                    break;
                }
            }
        }
        else
        {
            // Depois do último parâmetro "params", o ativo continua sendo ele.
            var parameters = GetParameters(candidates[activeSignature]);
            if (parameters.Length > 0 && activeParameter >= parameters.Length && parameters[^1].IsParams)
            {
                activeParameter = parameters.Length - 1;
            }
        }

        return new SignatureHelpInfo(signatures, activeSignature, activeParameter);
    }

    private sealed record CallSite(SyntaxNode Owner, int ArgumentIndex, string? ArgumentName);

    private static CallSite? FindCallSite(SyntaxNode root, int position)
    {
        var end = root.FullSpan.End;
        var probe = end == 0 ? 0 : Math.Clamp(position, 0, end - 1);
        var token = root.FindToken(probe);
        for (var node = token.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case ArgumentListSyntax list when IsInside(list.OpenParenToken, list.CloseParenToken, position) && list.Parent is not null:
                    return CreateSite(list.Parent, list.Arguments, position, a => a.NameColon?.Name.Identifier.ValueText);

                case BracketedArgumentListSyntax brackets
                    when brackets.Parent is ElementAccessExpressionSyntax access &&
                        IsInside(brackets.OpenBracketToken, brackets.CloseBracketToken, position):
                    return CreateSite(access, brackets.Arguments, position, a => a.NameColon?.Name.Identifier.ValueText);

                case AttributeArgumentListSyntax attributeArguments
                    when attributeArguments.Parent is AttributeSyntax attribute &&
                        IsInside(attributeArguments.OpenParenToken, attributeArguments.CloseParenToken, position):
                    return CreateSite(attribute, attributeArguments.Arguments, position, a => a.NameColon?.Name.Identifier.ValueText);

                // Dentro de um corpo de lambda/bloco a ajuda da chamada de fora não vale mais.
                case StatementSyntax or MemberDeclarationSyntax or AccessorDeclarationSyntax:
                    return null;
            }
        }

        return null;
    }

    private static CallSite CreateSite<TArgument>(
        SyntaxNode owner,
        SeparatedSyntaxList<TArgument> arguments,
        int position,
        Func<TArgument, string?> getName)
        where TArgument : SyntaxNode
    {
        var index = arguments.GetSeparators().Count(s => s.SpanStart < position);
        string? name = null;
        if (index < arguments.Count)
        {
            name = getName(arguments[index]);
        }

        return new CallSite(owner, index, string.IsNullOrEmpty(name) ? null : name);
    }

    private static bool IsInside(SyntaxToken open, SyntaxToken close, int position) =>
        !open.IsMissing &&
        open.Span.End <= position &&
        (close.IsMissing || close.Span.Length == 0 || position <= close.SpanStart);

    private static List<ISymbol> GetCandidates(SemanticModel model, SyntaxNode owner, int position, CancellationToken cancellationToken)
    {
        var group = new List<ISymbol>();
        switch (owner)
        {
            case InvocationExpressionSyntax invocation:
                group.AddRange(model.GetMemberGroup(invocation.Expression, cancellationToken));
                if (group.Count == 0 &&
                    model.GetTypeInfo(invocation.Expression, cancellationToken).Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke })
                {
                    group.Add(invoke);
                }

                break;

            case BaseObjectCreationExpressionSyntax creation:
                if (model.GetTypeInfo(creation, cancellationToken).Type is INamedTypeSymbol { TypeKind: not TypeKind.Delegate } created)
                {
                    group.AddRange(created.InstanceConstructors);
                }

                break;

            case ConstructorInitializerSyntax initializer:
                group.AddRange(model.GetMemberGroup(initializer, cancellationToken));
                if (group.Count == 0 && model.GetEnclosingSymbol(initializer.SpanStart, cancellationToken)?.ContainingType is { } containing)
                {
                    var target = initializer.IsKind(SyntaxKind.BaseConstructorInitializer) ? containing.BaseType : containing;
                    if (target is not null)
                    {
                        group.AddRange(target.InstanceConstructors);
                    }
                }

                break;

            case PrimaryConstructorBaseTypeSyntax primaryBase:
                if (model.GetTypeInfo(primaryBase.Type, cancellationToken).Type is INamedTypeSymbol baseType)
                {
                    group.AddRange(baseType.InstanceConstructors);
                }

                break;

            case ElementAccessExpressionSyntax access:
                for (var type = model.GetTypeInfo(access.Expression, cancellationToken).Type; type is not null; type = type.BaseType)
                {
                    group.AddRange(type.GetMembers().OfType<IPropertySymbol>().Where(p => p.IsIndexer));
                }

                break;

            case AttributeSyntax attribute:
                group.AddRange(model.GetMemberGroup(attribute, cancellationToken));
                if (group.Count == 0 && model.GetTypeInfo(attribute, cancellationToken).Type is INamedTypeSymbol attributeType)
                {
                    group.AddRange(attributeType.InstanceConstructors);
                }

                break;
        }

        return group
            .Where(s => s is IMethodSymbol or IPropertySymbol)
            .Where(s => model.IsAccessible(position, s))
            .Distinct(SymbolEqualityComparer.Default)
            .ToList();
    }

    private static ISymbol? GetResolvedSymbol(SemanticModel model, SyntaxNode owner, CancellationToken cancellationToken)
    {
        var info = model.GetSymbolInfo(owner, cancellationToken);
        return info.Symbol ?? (info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] : null);
    }

    private static int ChooseActiveSignature(List<ISymbol> candidates, ISymbol? resolved, int argumentIndex)
    {
        if (resolved is not null)
        {
            var key = Canonical(resolved);
            for (var i = 0; i < candidates.Count; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(Canonical(candidates[i]), key))
                {
                    return i;
                }
            }
        }

        // Sem resolução (código incompleto): a primeira sobrecarga que comporta o argumento atual.
        for (var i = 0; i < candidates.Count; i++)
        {
            var parameters = GetParameters(candidates[i]);
            if (parameters.Length > argumentIndex || (parameters.Length > 0 && parameters[^1].IsParams))
            {
                return i;
            }
        }

        return 0;
    }

    private static ISymbol Canonical(ISymbol symbol) =>
        (symbol is IMethodSymbol { ReducedFrom: { } reducedFrom } ? reducedFrom : symbol).OriginalDefinition;

    private static ImmutableArray<IParameterSymbol> GetParameters(ISymbol symbol) => symbol switch
    {
        IMethodSymbol method => method.Parameters,
        IPropertySymbol property => property.Parameters,
        _ => ImmutableArray<IParameterSymbol>.Empty,
    };

    private static SignatureInfo BuildSignature(ISymbol symbol, SemanticModel model, int position, CancellationToken cancellationToken)
    {
        var docs = DocumentationFormatter.ForSymbol(symbol, cancellationToken);
        var sb = new StringBuilder();
        var close = ")";
        switch (symbol)
        {
            case IMethodSymbol { MethodKind: MethodKind.Constructor } constructor:
                sb.Append(constructor.ContainingType.ToMinimalDisplayString(model, position, s_typeFormat)).Append('(');
                break;

            case IMethodSymbol { MethodKind: MethodKind.DelegateInvoke } invoke:
                sb.Append(ReturnType(invoke, model, position)).Append(' ')
                  .Append(invoke.ContainingType.ToMinimalDisplayString(model, position, s_typeFormat)).Append('(');
                break;

            case IMethodSymbol method:
                sb.Append(ReturnType(method, model, position)).Append(' ');
                if (method.ContainingType is { } containingType)
                {
                    sb.Append(containingType.ToMinimalDisplayString(model, position, s_typeFormat)).Append('.');
                }

                sb.Append(method.Name);
                if (method.TypeParameters.Length > 0)
                {
                    sb.Append('<').Append(string.Join(", ", method.TypeParameters.Select(t => t.Name))).Append('>');
                }

                sb.Append('(');
                break;

            case IPropertySymbol indexer:
                sb.Append(indexer.Type.ToMinimalDisplayString(model, position, s_typeFormat)).Append(" this[");
                close = "]";
                break;
        }

        var parameters = new List<ParameterInfo>();
        var first = true;
        foreach (var parameter in GetParameters(symbol))
        {
            if (!first)
            {
                sb.Append(", ");
            }

            first = false;
            var label = parameter.ToMinimalDisplayString(model, position, s_parameterFormat);
            sb.Append(label);
            docs.Parameters.TryGetValue(parameter.Name, out var parameterDoc);
            parameters.Add(new ParameterInfo(label, parameterDoc));
        }

        sb.Append(close);
        return new SignatureInfo(sb.ToString(), docs.Summary, parameters);
    }

    private static string ReturnType(IMethodSymbol method, SemanticModel model, int position) =>
        method.ReturnsVoid ? "void" : method.ReturnType.ToMinimalDisplayString(model, position, s_typeFormat);
}
