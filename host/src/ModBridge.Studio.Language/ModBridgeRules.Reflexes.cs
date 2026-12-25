using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ModBridge.Studio.Language;

/// <summary>
/// Regras dos reflexos (<c>[Reflex]</c>, pasta <c>Reflexos/</c>), com os mesmos códigos das regras dos cérebros:
/// MB0007 (reflexo fora de <c>Reflexos/</c>), MB0006 (classe que o runtime ignora) e MB0005 (nome de reflexo repetido,
/// em <see cref="ReportDuplicateActions"/>). (MB0009 olha um <c>Events = [...]</c> no atributo, se um dia existir.)
/// <para>
/// Um reflexo é a classe que deriva de <c>ModBridge.Scripting.ReflexBrain&lt;TSense&gt;</c> (que implementa a ponte
/// interna <c>IReflexDriver</c>); a regra de pasta vale também para qualquer classe com <c>[Reflex]</c>.
/// </para>
/// </summary>
internal static partial class ModBridgeRules
{
    /// <summary>Tipo de declaração nomeada: reflexo.</summary>
    public const string ReflexKind = "reflex";

    private const string ReflexAttributeName = "ModBridge.Scripting.ReflexAttribute";
    private const string ReflexDriverName = "ModBridge.Scripting.IReflexDriver";
    private const string ReflexBaseName = "ModBridge.Scripting.ReflexBrain`1";

    /// <summary>Regras de reflexo de uma classe (chamado por <see cref="AnalyzeClass"/>).</summary>
    private static void AnalyzeReflexClass(AnalysisContext context, TypeDeclarationSyntax declaration, INamedTypeSymbol symbol)
    {
        var compilation = context.Model.Compilation;
        var attributeType = compilation.GetTypeByMetadataName(ReflexAttributeName);
        var driverType = compilation.GetTypeByMetadataName(ReflexDriverName);
        var baseType = compilation.GetTypeByMetadataName(ReflexBaseName);
        if (attributeType is null && driverType is null && baseType is null)
        {
            return;
        }

        var attribute = attributeType is null
            ? null
            : symbol.GetAttributes().FirstOrDefault(a => Same(a.AttributeClass, attributeType));
        var isReflex = Implements(symbol, driverType) || DerivesFrom(symbol, baseType);
        if (attribute is null && !isReflex)
        {
            return;
        }

        // MB0009: Events com evento desconhecido (o atributo pode estar em qualquer parte da classe).
        if (attribute is not null)
        {
            AnalyzeReflexAttribute(context, attribute);
        }

        if (!IsPrimaryDeclaration(symbol, declaration))
        {
            return;
        }

        var identifierSpan = declaration.Identifier.Span;

        // MB0007: reflexo fora de Reflexos/ (só no modo projeto, para arquivos dentro da raiz).
        if (context.Folders is not null && !symbol.IsAbstract && !ProjectLayout.IsInReflexesFolder(context.Folders))
        {
            context.Report(
                BrainFolderId,
                "warning",
                $"Reflexo '{symbol.Name}' fora de {ProjectLayout.ReflexesFolder}/.",
                identifierSpan);
        }

        // MB0006: o runtime ignora.
        if (attribute is not null && !isReflex)
        {
            context.Report(
                IgnoredComponentId,
                "info",
                $"'{symbol.Name}' tem [Reflex] mas não deriva de ReflexBrain<T>: o runtime ignora esta classe.",
                identifierSpan);
            return;
        }

        if (symbol.IsAbstract || !IsEffectivelyPublic(symbol))
        {
            context.Report(
                IgnoredComponentId,
                "info",
                $"'{symbol.Name}' é abstrata ou não pública: o runtime ignora esta classe.",
                identifierSpan);
        }
        else if (attribute is null)
        {
            context.Report(
                IgnoredComponentId,
                "info",
                $"'{symbol.Name}' deriva de ReflexBrain<T> mas não tem [Reflex(\"nome\")]: o runtime ignora esta classe.",
                identifierSpan);
        }
    }

    /// <summary>MB0009 em <c>[Reflex(..., Events = [...])]</c>.</summary>
    private static void AnalyzeReflexAttribute(AnalysisContext context, AttributeData attribute)
    {
        var reference = attribute.ApplicationSyntaxReference;
        if (reference is null || reference.SyntaxTree != context.Tree ||
            reference.GetSyntax(context.CancellationToken) is not AttributeSyntax syntax)
        {
            return;
        }

        foreach (var (name, value) in attribute.NamedArguments)
        {
            if (name != "Events" || value.Kind != TypedConstantKind.Array || value.IsNull)
            {
                continue;
            }

            var argument = syntax.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == name);
            if (argument is null)
            {
                continue;
            }

            var elements = GetArrayElements(argument.Expression);
            var values = value.Values;
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i].Value is not string eventType || IsKnownEvent(eventType.Trim()))
                {
                    continue;
                }

                var span = elements.Count == values.Length ? elements[i].Span : argument.Expression.Span;
                context.Report(
                    UnknownWakeOnId,
                    "warning",
                    $"Events com tipo de evento desconhecido: \"{eventType}\" (fora do catálogo de eventos e sem curinga que case com algum).",
                    span);
            }
        }
    }

    /// <summary>A classe deriva (em qualquer nível) de <paramref name="baseType"/>?</summary>
    private static bool DerivesFrom(INamedTypeSymbol symbol, INamedTypeSymbol? baseType)
    {
        if (baseType is null)
        {
            return false;
        }

        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType))
            {
                return true;
            }
        }

        return false;
    }
}
