using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace ModBridge.Studio.Language;

/// <summary>Onde a navegação procura e como obtém os documentos de metadados.</summary>
/// <param name="MainProjectId">Projeto principal (código do usuário) no instantâneo.</param>
/// <param name="MetadataProjectId">Projeto dos documentos de metadados (<c>ModBridge.Metadados</c>); nulo se ainda não existe.</param>
/// <param name="GetMetadataDocument">Gera (ou reusa) o documento de metadados de um tipo de topo.</param>
internal sealed record NavigationScope(
    ProjectId MainProjectId,
    ProjectId? MetadataProjectId,
    Func<INamedTypeSymbol, CancellationToken, MetadataDocument> GetMetadataDocument);

/// <summary>
/// Ir para definição (F12), referências (Shift+F12) e implementações (Ctrl+F12) sobre o Roslyn (<see cref="SymbolFinder"/>).
/// </summary>
/// <remarks>
/// <para>
/// O símbolo sob o cursor vem do <see cref="SymbolLocator"/> e é normalizado: extensão reduzida → original, genérico
/// construído → definição, alias → alvo, acessor → propriedade/evento, construtor implícito → tipo, <c>this</c>/<c>base</c>
/// → tipo. Namespace não navega.
/// </para>
/// <para>
/// Com o cursor num documento de metadados, tipos e membros voltam a ser os símbolos de metadados da compilação
/// principal (pelo id de documentação); parâmetros e parâmetros de tipo ficam no próprio documento.
/// </para>
/// <para>
/// Referências e implementações só devolvem código do usuário (projeto principal); nunca locais dentro dos documentos
/// de metadados. Resultados sem duplicatas, ordenados por caminho, linha e coluna.
/// </para>
/// </remarks>
internal static class NavigationProvider
{
    /// <summary>
    /// Definição: as declarações no código do usuário (classe partial → várias); senão, se o símbolo vem de uma DLL,
    /// um único destino no documento de metadados do tipo de topo (no nome do símbolo).
    /// </summary>
    public static async Task<IReadOnlyList<NavigationTarget>> GetDefinitionsAsync(
        Document document, int position, NavigationScope scope, CancellationToken ct)
    {
        var resolved = await ResolveAsync(document, position, scope, ct).ConfigureAwait(false);
        return resolved is null ? [] : Sort(GetDefinitions(resolved, scope, ct));
    }

    /// <summary>Referências no código do usuário (e, com <paramref name="includeDeclaration"/>, as declarações dele).</summary>
    public static async Task<IReadOnlyList<NavigationTarget>> GetReferencesAsync(
        Document document, int position, bool includeDeclaration, NavigationScope scope, CancellationToken ct)
    {
        var resolved = await ResolveAsync(document, position, scope, ct).ConfigureAwait(false);
        if (resolved is null || resolved.InMetadataDocument)
        {
            return [];
        }

        var solution = resolved.Solution;
        if (solution.GetProject(scope.MainProjectId) is not { } mainProject)
        {
            return [];
        }

        // Só os documentos do usuário: nem os de metadados nem o de usings globais (sem caminho).
        var documents = mainProject.Documents.Where(d => !string.IsNullOrEmpty(d.FilePath)).ToImmutableHashSet();
        if (documents.IsEmpty)
        {
            return [];
        }

        var referencedSymbols = await SymbolFinder.FindReferencesAsync(resolved.Symbol, solution, documents, ct).ConfigureAwait(false);
        var result = new List<NavigationTarget>();
        foreach (var referenced in referencedSymbols)
        {
            foreach (var reference in referenced.Locations)
            {
                if (!reference.IsImplicit && ToTarget(reference.Location, solution, scope.MainProjectId, isMetadata: false) is { } target)
                {
                    result.Add(target);
                }
            }

            // Acessores (get/set/add/remove) vêm em cascata da propriedade/evento: a declaração deles não é uma
            // referência (o Visual Studio também não os lista).
            if (includeDeclaration && !IsAccessor(referenced.Definition))
            {
                result.AddRange(SourceTargets(referenced.Definition.Locations, solution, scope.MainProjectId, isMetadata: false));
            }
        }

        return Sort(result);
    }

    /// <summary>
    /// Implementações no código do usuário: interface → tipos que a implementam; classe → derivadas (+ ela mesma, se não
    /// for abstrata); membro de interface/abstract/virtual/override → implementações e overrides (+ ele mesmo, se tiver
    /// corpo). Outros símbolos: o mesmo que a definição.
    /// </summary>
    public static async Task<IReadOnlyList<NavigationTarget>> GetImplementationsAsync(
        Document document, int position, NavigationScope scope, CancellationToken ct)
    {
        var resolved = await ResolveAsync(document, position, scope, ct).ConfigureAwait(false);
        if (resolved is null)
        {
            return [];
        }

        var symbol = resolved.Symbol;
        if (resolved.InMetadataDocument || !IsImplementable(symbol))
        {
            return Sort(GetDefinitions(resolved, scope, ct));
        }

        var solution = resolved.Solution;
        if (solution.GetProject(scope.MainProjectId) is not { } mainProject)
        {
            return [];
        }

        var projects = ImmutableHashSet.Create(mainProject);
        var found = new List<ISymbol>();
        switch (symbol)
        {
            case INamedTypeSymbol { TypeKind: TypeKind.Interface } interfaceType:
                found.AddRange(await SymbolFinder.FindImplementationsAsync(
                    interfaceType, solution, transitive: true, projects: projects, cancellationToken: ct).ConfigureAwait(false));
                break;

            case INamedTypeSymbol classType:
                found.AddRange(await SymbolFinder.FindDerivedClassesAsync(
                    classType, solution, transitive: true, projects: projects, cancellationToken: ct).ConfigureAwait(false));
                if (!classType.IsAbstract)
                {
                    found.Add(classType);
                }

                break;

            default:
                found.AddRange(await SymbolFinder.FindImplementationsAsync(
                    symbol, solution, projects: projects, cancellationToken: ct).ConfigureAwait(false));
                found.AddRange(await SymbolFinder.FindOverridesAsync(symbol, solution, projects, ct).ConfigureAwait(false));
                if (!symbol.IsAbstract)
                {
                    found.Add(symbol);
                }

                break;
        }

        // Varredura direta dos tipos do usuário: garante o resultado mesmo quando a herança passa por tipos de
        // metadados (ex.: Brain<T> → Brain → cérebro do usuário).
        var compilation = await mainProject.GetCompilationAsync(ct).ConfigureAwait(false);
        if (compilation is not null)
        {
            found.AddRange(ScanSourceTypes(compilation, symbol, ct));
        }

        var result = new List<NavigationTarget>();
        foreach (var item in found)
        {
            result.AddRange(SourceTargets(item.Locations, solution, scope.MainProjectId, isMetadata: false));
        }

        return Sort(result);
    }

    // ------------------------------------------------------------------ símbolo sob o cursor

    private static async Task<ResolvedSymbol?> ResolveAsync(Document document, int position, NavigationScope scope, CancellationToken ct)
    {
        var located = await SymbolLocator.FindAsync(document, position, ct).ConfigureAwait(false);
        if (located is null)
        {
            return null;
        }

        var symbol = Normalize(located, ct);
        if (symbol is null)
        {
            return null;
        }

        var solution = document.Project.Solution;
        if (!document.Project.Id.Equals(scope.MetadataProjectId))
        {
            return new ResolvedSymbol(symbol, solution, InMetadataDocument: false);
        }

        // Cursor na aba de metadados: tipos e membros voltam a ser os símbolos de metadados da compilação principal.
        if (MetadataAsSource.TryGetDeclarationId(symbol) is { } id && solution.GetProject(scope.MainProjectId) is { } mainProject)
        {
            var compilation = await mainProject.GetCompilationAsync(ct).ConfigureAwait(false);
            if (compilation is not null && DocumentationCommentId.GetFirstSymbolForDeclarationId(id, compilation) is { } mapped)
            {
                return new ResolvedSymbol(mapped.OriginalDefinition, solution, InMetadataDocument: false);
            }
        }

        // Parâmetro, parâmetro de tipo...: fica no próprio documento de metadados.
        return new ResolvedSymbol(symbol, solution, InMetadataDocument: true);
    }

    private static ISymbol? Normalize(LocatedSymbol located, CancellationToken ct)
    {
        var symbol = located.Symbol;
        if (symbol is IAliasSymbol alias)
        {
            symbol = alias.Target;
        }

        if (symbol is IParameterSymbol { IsThis: true } thisParameter)
        {
            // this → o tipo; base → o tipo base.
            var parent = located.Token.Parent;
            symbol = (parent is null ? null : located.Model.GetTypeInfo(parent, ct).Type) ?? thisParameter.Type;
        }

        if (symbol is IMethodSymbol { ReducedFrom: { } reducedFrom })
        {
            symbol = reducedFrom;
        }

        if (symbol is IMethodSymbol
            {
                MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise,
                AssociatedSymbol: { } associated
            })
        {
            symbol = associated;
        }

        if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor, IsImplicitlyDeclared: true, ContainingType: { } constructedType })
        {
            symbol = constructedType;
        }

        while (true)
        {
            if (symbol is IArrayTypeSymbol array)
            {
                symbol = array.ElementType;
            }
            else if (symbol is IPointerTypeSymbol pointer)
            {
                symbol = pointer.PointedAtType;
            }
            else
            {
                break;
            }
        }

        if (symbol is INamespaceSymbol or IDiscardSymbol)
        {
            return null;
        }

        return symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ILabelSymbol
            ? symbol
            : symbol.OriginalDefinition;
    }

    // ------------------------------------------------------------------ definição

    private static List<NavigationTarget> GetDefinitions(ResolvedSymbol resolved, NavigationScope scope, CancellationToken ct)
    {
        var symbol = resolved.Symbol;
        var solution = resolved.Solution;
        if (resolved.InMetadataDocument)
        {
            return scope.MetadataProjectId is null
                ? []
                : SourceTargets(symbol.Locations, solution, scope.MetadataProjectId, isMetadata: true);
        }

        var source = SourceTargets(symbol.Locations, solution, scope.MainProjectId, isMetadata: false);
        if (source.Count > 0)
        {
            return source;
        }

        if (MetadataAsSource.GetTopLevelType(symbol) is { } topLevel && topLevel.Locations.Any(l => l.IsInMetadata))
        {
            var metadata = scope.GetMetadataDocument(topLevel, ct);
            return [MetadataTarget(metadata, symbol)];
        }

        return [];
    }

    /// <summary>Destino no documento de metadados: o nome do símbolo; senão o do dono (método/tipo); senão a linha 1.</summary>
    private static NavigationTarget MetadataTarget(MetadataDocument document, ISymbol symbol)
    {
        var span = new TextSpan(0, 0);
        for (var current = symbol; current is not null; current = current.ContainingSymbol)
        {
            if (MetadataAsSource.TryGetDeclarationId(current.OriginalDefinition) is { } id &&
                document.Anchors.TryGetValue(id, out var anchor))
            {
                span = anchor;
                break;
            }
        }

        var (startLine, startColumn) = TextPositions.ToLineColumn(document.Text, span.Start);
        var (endLine, endColumn) = TextPositions.ToLineColumn(document.Text, span.End);
        return new NavigationTarget(document.Path, startLine, startColumn, endLine, endColumn, IsMetadata: true);
    }

    // ------------------------------------------------------------------ implementações

    private static bool IsImplementable(ISymbol symbol) => symbol switch
    {
        INamedTypeSymbol { TypeKind: TypeKind.Interface or TypeKind.Class } => true,
        IMethodSymbol or IPropertySymbol or IEventSymbol =>
            symbol.ContainingType is { TypeKind: TypeKind.Interface } || symbol.IsAbstract || symbol.IsVirtual || symbol.IsOverride,
        _ => false,
    };

    /// <summary>Tipos e membros do usuário que implementam/derivam/sobrescrevem o alvo (mesma compilação).</summary>
    private static List<ISymbol> ScanSourceTypes(Compilation compilation, ISymbol target, CancellationToken ct)
    {
        var result = new List<ISymbol>();
        foreach (var type in GetSourceTypes(compilation, ct))
        {
            switch (target)
            {
                case INamedTypeSymbol { TypeKind: TypeKind.Interface } interfaceType:
                    if ((type.TypeKind is TypeKind.Class or TypeKind.Struct) &&
                        type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, interfaceType)))
                    {
                        result.Add(type);
                    }

                    break;

                case INamedTypeSymbol classType:
                    for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
                    {
                        if (SymbolEqualityComparer.Default.Equals(baseType.OriginalDefinition, classType))
                        {
                            result.Add(type);
                            break;
                        }
                    }

                    break;

                default:
                    AddMemberImplementations(type, target, result);
                    break;
            }
        }

        return result;
    }

    private static void AddMemberImplementations(INamedTypeSymbol type, ISymbol target, List<ISymbol> result)
    {
        // Overrides (a cadeia inteira: override de override também vale).
        foreach (var member in type.GetMembers())
        {
            for (var overridden = GetOverridden(member); overridden is not null; overridden = GetOverridden(overridden))
            {
                if (SymbolEqualityComparer.Default.Equals(overridden.OriginalDefinition, target))
                {
                    result.Add(member);
                    break;
                }
            }
        }

        // Implementações de membro de interface.
        if (target.ContainingType is not { TypeKind: TypeKind.Interface } targetInterface ||
            type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        foreach (var implemented in type.AllInterfaces)
        {
            if (!SymbolEqualityComparer.Default.Equals(implemented.OriginalDefinition, targetInterface))
            {
                continue;
            }

            foreach (var member in implemented.GetMembers(target.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(member.OriginalDefinition, target) &&
                    type.FindImplementationForInterfaceMember(member) is { } implementation)
                {
                    result.Add(implementation);
                }
            }
        }
    }

    private static ISymbol? GetOverridden(ISymbol symbol) => symbol switch
    {
        IMethodSymbol method => method.OverriddenMethod,
        IPropertySymbol property => property.OverriddenProperty,
        IEventSymbol @event => @event.OverriddenEvent,
        _ => null,
    };

    /// <summary>Todos os tipos declarados no código do usuário (inclusive aninhados).</summary>
    private static List<INamedTypeSymbol> GetSourceTypes(Compilation compilation, CancellationToken ct)
    {
        var result = new List<INamedTypeSymbol>();
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(compilation.Assembly.GlobalNamespace);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();
            if (current is INamespaceSymbol ns)
            {
                foreach (var member in ns.GetMembers())
                {
                    pending.Push(member);
                }

                continue;
            }

            if (current is INamedTypeSymbol type)
            {
                result.Add(type);
                foreach (var nested in type.GetTypeMembers())
                {
                    pending.Push(nested);
                }
            }
        }

        return result;
    }

    // ------------------------------------------------------------------ destinos

    private static List<NavigationTarget> SourceTargets(
        IEnumerable<Location> locations, Solution solution, ProjectId projectId, bool isMetadata)
    {
        var result = new List<NavigationTarget>();
        foreach (var location in locations)
        {
            if (ToTarget(location, solution, projectId, isMetadata) is { } target)
            {
                result.Add(target);
            }
        }

        return result;
    }

    /// <summary>Destino de um local em código-fonte de um documento (com caminho) do projeto dado; nulo fora dele.</summary>
    private static NavigationTarget? ToTarget(Location location, Solution solution, ProjectId projectId, bool isMetadata)
    {
        if (!location.IsInSource || location.SourceTree is not { } tree)
        {
            return null;
        }

        var document = solution.GetDocument(tree);
        if (document is null || !document.Project.Id.Equals(projectId) || string.IsNullOrEmpty(document.FilePath))
        {
            return null;
        }

        var (startLine, startColumn, endLine, endColumn) = TextPositions.ToRange(location.GetLineSpan());
        return new NavigationTarget(document.FilePath, startLine, startColumn, endLine, endColumn, isMetadata);
    }

    private static bool IsAccessor(ISymbol symbol) =>
        symbol is IMethodSymbol
        {
            MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or
                MethodKind.EventRaise,
        };

    private static IReadOnlyList<NavigationTarget> Sort(IEnumerable<NavigationTarget> targets) =>
        targets
            .Distinct()
            .OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.StartLine)
            .ThenBy(t => t.StartColumn)
            .ThenBy(t => t.EndLine)
            .ThenBy(t => t.EndColumn)
            .ToList();

    /// <summary>Símbolo normalizado e o instantâneo em que ele vale.</summary>
    /// <param name="Symbol">Símbolo (da compilação principal, exceto quando <paramref name="InMetadataDocument"/>).</param>
    /// <param name="Solution">Instantâneo da solução.</param>
    /// <param name="InMetadataDocument">Símbolo local a um documento de metadados (parâmetro, parâmetro de tipo...).</param>
    private sealed record ResolvedSymbol(ISymbol Symbol, Solution Solution, bool InMetadataDocument);
}
