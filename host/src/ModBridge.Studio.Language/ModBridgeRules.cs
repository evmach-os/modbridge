using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using ModBridge.Scripting;

namespace ModBridge.Studio.Language;

/// <summary>
/// Validações próprias do ModBridge (STUDIO-CONTRACTS §6 e IA-CONTRACTS §6), calculadas com o modelo semântico do
/// Roslyn: MB0001 (pasta de evento), MB0002 (evento desconhecido), MB0003 (pasta de ação), MB0004 (ação síncrona que
/// espera), MB0005 (nome de ação ou de cérebro repetido), MB0006 (componente que o runtime ignora), MB0007 (cérebro
/// fora de <c>Cerebros/</c>), MB0008 (perfil de IA desconhecido), MB0009 (<c>WakeOn</c> com evento desconhecido) e
/// MB0010 (ferramentas ignoradas num cérebro com decisão tipada).
/// </summary>
internal static partial class ModBridgeRules
{
    public const string FolderEventMismatchId = "MB0001";
    public const string UnknownEventId = "MB0002";
    public const string ActionFolderId = "MB0003";
    public const string BlockingSyncActionId = "MB0004";
    public const string DuplicateActionId = "MB0005";
    public const string IgnoredComponentId = "MB0006";
    public const string BrainFolderId = "MB0007";
    public const string UnknownProfileId = "MB0008";
    public const string UnknownWakeOnId = "MB0009";
    public const string IgnoredToolsId = "MB0010";

    /// <summary>Tipo de declaração nomeada: ação.</summary>
    public const string ActionKind = "action";

    /// <summary>Tipo de declaração nomeada: cérebro.</summary>
    public const string BrainKind = "brain";

    private const string OnEventAttributeName = "ModBridge.Scripting.OnEventAttribute";
    private const string ActionAttributeName = "ModBridge.Scripting.ActionAttribute";
    private const string EventHandlerName = "ModBridge.Scripting.IEventHandler";
    private const string SyncActionName = "ModBridge.Scripting.ISyncAction";
    private const string AsyncActionName = "ModBridge.Scripting.IAsyncAction";
    private const string ConnectionHandlerName = "ModBridge.Scripting.IConnectionHandler";
    private const string BrainAttributeName = "ModBridge.Scripting.BrainAttribute";
    private const string BrainGenericName = "ModBridge.Scripting.Brain`1";
    private const string PerceptionName = "ModBridge.Scripting.Perception";
    private const string AiScriptExtensionsName = "ModBridge.Scripting.AiScriptExtensions";
    private const string AiRequestName = "ModBridge.Ai.AiRequest";
    private const string AiEnvironmentName = "ModBridge.Ai.AiEnvironment";

    /// <summary>Uma classe com <c>[Action("nome")]</c> ou <c>[Brain("nome")]</c> no projeto (ver <c>Kind</c>).</summary>
    public sealed record ActionDeclaration(string Name, string? FilePath, SyntaxTree Tree, TextSpan Span, string Kind = ActionKind);

    /// <summary>
    /// Coleta as declarações nomeadas do projeto — ações (<c>[Action("nome")]</c>) e cérebros (<c>[Brain("nome")]</c>)
    /// — para a MB0005.
    /// </summary>
    public static async Task<IReadOnlyList<ActionDeclaration>> CollectNamedComponentsAsync(
        IEnumerable<Document> documents,
        CancellationToken cancellationToken)
    {
        var result = new List<ActionDeclaration>();
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root is null || !MayHaveNamedAttribute(root))
            {
                continue;
            }

            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (model is null)
            {
                continue;
            }

            var actionAttribute = model.Compilation.GetTypeByMetadataName(ActionAttributeName);
            var brainAttribute = model.Compilation.GetTypeByMetadataName(BrainAttributeName);
            var reflexAttribute = model.Compilation.GetTypeByMetadataName(ReflexAttributeName);
            if (actionAttribute is null && brainAttribute is null && reflexAttribute is null)
            {
                return result;
            }

            foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (!IsClassDeclaration(declaration) ||
                    model.GetDeclaredSymbol(declaration, cancellationToken) is not { } symbol)
                {
                    continue;
                }

                foreach (var attribute in symbol.GetAttributes())
                {
                    string kind;
                    if (actionAttribute is not null && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, actionAttribute))
                    {
                        kind = ActionKind;
                    }
                    else if (brainAttribute is not null && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, brainAttribute))
                    {
                        kind = BrainKind;
                    }
                    else if (reflexAttribute is not null && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, reflexAttribute))
                    {
                        kind = ReflexKind;
                    }
                    else
                    {
                        continue;
                    }

                    if (GetFirstStringArgument(attribute) is not { } name ||
                        GetAttributeArgumentSpan(attribute, root.SyntaxTree, cancellationToken) is not { } span)
                    {
                        continue;
                    }

                    result.Add(new ActionDeclaration(name, document.FilePath, root.SyntaxTree, span, kind));
                }
            }
        }

        return result;
    }

    /// <summary>Diagnósticos MB de um documento.</summary>
    /// <param name="document">Documento.</param>
    /// <param name="projectRoot">Raiz do projeto (nulo = modo avulso: regras de pasta não se aplicam).</param>
    /// <param name="projectActions">
    /// Ações e cérebros do projeto inteiro (de <see cref="CollectNamedComponentsAsync"/>); nulo = coleta agora.
    /// </param>
    /// <param name="cancellationToken">Cancelamento.</param>
    /// <param name="aiProfiles">
    /// Perfis de IA do manifesto (<c>ai.profiles</c> + <c>padrao</c>) para a MB0008; nulo = desconhecidos (regra desligada).
    /// </param>
    public static async Task<IReadOnlyList<DiagnosticInfo>> AnalyzeAsync(
        Document document,
        string? projectRoot,
        IReadOnlyList<ActionDeclaration>? projectActions,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? aiProfiles = null)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return [];
        }

        var compilation = model.Compilation;
        var types = new KnownTypes(
            compilation.GetTypeByMetadataName(OnEventAttributeName),
            compilation.GetTypeByMetadataName(ActionAttributeName),
            compilation.GetTypeByMetadataName(EventHandlerName),
            compilation.GetTypeByMetadataName(SyncActionName),
            compilation.GetTypeByMetadataName(AsyncActionName),
            compilation.GetTypeByMetadataName(ConnectionHandlerName),
            compilation.GetTypeByMetadataName(BrainAttributeName),
            compilation.GetTypeByMetadataName(BrainGenericName),
            compilation.GetTypeByMetadataName(PerceptionName),
            compilation.GetTypeByMetadataName(AiScriptExtensionsName),
            compilation.GetTypeByMetadataName(AiRequestName),
            compilation.GetTypeByMetadataName(AiEnvironmentName));

        var tree = root.SyntaxTree;
        var filePath = document.FilePath ?? tree.FilePath;
        var folders = ProjectLayout.GetRelativeDirectorySegments(projectRoot, filePath);
        var context = new AnalysisContext(tree, filePath ?? string.Empty, model, types, folders, aiProfiles, cancellationToken);

        foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsClassDeclaration(declaration) ||
                model.GetDeclaredSymbol(declaration, cancellationToken) is not { } symbol)
            {
                continue;
            }

            AnalyzeClass(context, declaration, symbol);
        }

        // MB0008: perfis de IA em chamadas (ctx.Ai("x"), .Profile("x"), .Vote("a", "b"), env.For("x")).
        if (aiProfiles is not null)
        {
            AnalyzeProfileInvocations(context, root);
        }

        if (types.ActionAttribute is not null || types.BrainAttribute is not null)
        {
            projectActions ??= await CollectNamedComponentsAsync(document.Project.Documents, cancellationToken).ConfigureAwait(false);
            ReportDuplicateActions(context, projectActions);
        }

        return context.Results
            .DistinctBy(d => (d.Id, d.StartLine, d.StartColumn, d.EndLine, d.EndColumn, d.Message))
            .ToList();
    }

    private static void AnalyzeClass(AnalysisContext context, TypeDeclarationSyntax declaration, INamedTypeSymbol symbol)
    {
        var types = context.Types;
        var attributes = symbol.GetAttributes();
        var onEvents = types.OnEventAttribute is null
            ? new List<AttributeData>()
            : attributes.Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, types.OnEventAttribute)).ToList();
        var hasAction = types.ActionAttribute is not null &&
            attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, types.ActionAttribute));

        var isEventHandler = Implements(symbol, types.EventHandler);
        var isSyncAction = Implements(symbol, types.SyncAction);
        var isAsyncAction = Implements(symbol, types.AsyncAction);
        var isConnection = Implements(symbol, types.ConnectionHandler);
        var brainBase = FindBrainBase(symbol, types.BrainGeneric);
        var isBrain = brainBase is not null;
        var brainAttribute = types.BrainAttribute is null
            ? null
            : attributes.FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, types.BrainAttribute));
        var isPrimary = IsPrimaryDeclaration(symbol, declaration);
        var isTopLevel = declaration.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax;
        var identifierSpan = declaration.Identifier.Span;

        // MB0001: classe em Eventos/<tipo>/ sem [OnEvent] ou com tipo diferente da pasta.
        var eventFolder = ProjectLayout.GetEventFolder(context.Folders);
        if (eventFolder is not null && isTopLevel && !symbol.IsStatic && types.OnEventAttribute is not null)
        {
            if (onEvents.Count == 0)
            {
                context.Report(
                    FolderEventMismatchId,
                    "warning",
                    $"Classe '{symbol.Name}' está em {ProjectLayout.EventsFolder}/{eventFolder}/ mas não tem [OnEvent(\"{eventFolder}\")].",
                    identifierSpan);
            }
            else
            {
                foreach (var onEvent in onEvents)
                {
                    if (GetFirstStringArgument(onEvent) is not { } eventType ||
                        GetAttributeArgumentSpan(onEvent, context.Tree, context.CancellationToken) is not { } span ||
                        FolderAccepts(eventFolder, eventType))
                    {
                        continue;
                    }

                    context.Report(
                        FolderEventMismatchId,
                        "warning",
                        $"[OnEvent(\"{eventType}\")] não corresponde à pasta {ProjectLayout.EventsFolder}/{eventFolder}/.",
                        span);
                }
            }
        }

        // MB0002: tipo de evento fora do catálogo (e sem curinga que case com algum).
        foreach (var onEvent in onEvents)
        {
            if (GetFirstStringArgument(onEvent) is not { } eventType ||
                GetAttributeArgumentSpan(onEvent, context.Tree, context.CancellationToken) is not { } span ||
                IsKnownEvent(eventType))
            {
                continue;
            }

            context.Report(
                UnknownEventId,
                "warning",
                $"Tipo de evento desconhecido: \"{eventType}\" (fora do catálogo de eventos e sem curinga que case com algum).",
                span);
        }

        // MB0003: ação fora da pasta certa (só no modo projeto, para arquivos dentro da raiz).
        if (context.Folders is not null && !symbol.IsAbstract)
        {
            if (isSyncAction && !ProjectLayout.IsInSyncActionsFolder(context.Folders))
            {
                context.Report(
                    ActionFolderId,
                    "warning",
                    $"Ação síncrona '{symbol.Name}' (ISyncAction) fora de {ProjectLayout.ActionsFolder}/{ProjectLayout.SyncActionsFolder}/.",
                    identifierSpan);
            }

            if (isAsyncAction && !ProjectLayout.IsInAsyncActionsFolder(context.Folders))
            {
                context.Report(
                    ActionFolderId,
                    "warning",
                    $"Ação assíncrona '{symbol.Name}' (IAsyncAction) fora de {ProjectLayout.ActionsFolder}/{ProjectLayout.AsyncActionsFolder}/.",
                    identifierSpan);
            }
        }

        // MB0004: ação síncrona que espera (await, .Result, .Wait(), GetAwaiter().GetResult()) dentro do Run.
        if (isSyncAction && types.SyncAction is not null)
        {
            AnalyzeSyncRun(context, symbol, types.SyncAction);
        }

        // MB0007: cérebro fora de Cerebros/ (só no modo projeto, para arquivos dentro da raiz).
        if (isBrain && isPrimary && context.Folders is not null && !symbol.IsAbstract &&
            !ProjectLayout.IsInBrainsFolder(context.Folders))
        {
            context.Report(
                BrainFolderId,
                "warning",
                $"Cérebro '{symbol.Name}' (Brain<T>) fora de {ProjectLayout.BrainsFolder}/.",
                identifierSpan);
        }

        // MB0008 (Profile = "x") e MB0009 (WakeOn) no [Brain].
        if (brainAttribute is not null)
        {
            AnalyzeBrainAttribute(context, brainAttribute);
        }

        // MB0010: Tools sobrescrito num cérebro com decisão tipada (TDecision ≠ string): o runtime ignora.
        if (brainBase is { TypeArguments.Length: 1 } && brainBase.TypeArguments[0].SpecialType != SpecialType.System_String)
        {
            AnalyzeIgnoredTools(context, symbol, brainBase, identifierSpan, isPrimary);
        }

        // Reflexos ([Reflex], Reflexos/): MB0006, MB0007 e MB0009 (MB0005 vem de ReportDuplicateActions).
        AnalyzeReflexClass(context, declaration, symbol);

        // MB0006: [Brain] numa classe que não deriva de Brain<T>.
        if (isPrimary && brainAttribute is not null && !isBrain)
        {
            context.Report(
                IgnoredComponentId,
                "info",
                $"'{symbol.Name}' tem [Brain] mas não deriva de Brain<T> (ou Brain): o runtime ignora esta classe.",
                identifierSpan);
        }

        // MB0006: componente que o runtime ignora (sem o atributo exigido, abstrato ou não público).
        if (isPrimary && (isEventHandler || isSyncAction || isAsyncAction || isConnection || isBrain))
        {
            if (symbol.IsAbstract || !IsEffectivelyPublic(symbol))
            {
                context.Report(
                    IgnoredComponentId,
                    "info",
                    $"'{symbol.Name}' é abstrata ou não pública: o runtime ignora esta classe.",
                    identifierSpan);
            }
            else
            {
                if (isEventHandler && types.OnEventAttribute is not null && onEvents.Count == 0)
                {
                    context.Report(
                        IgnoredComponentId,
                        "info",
                        $"'{symbol.Name}' implementa IEventHandler mas não tem [OnEvent(\"tipo\")]: o runtime ignora esta classe.",
                        identifierSpan);
                }

                if ((isSyncAction || isAsyncAction) && types.ActionAttribute is not null && !hasAction)
                {
                    var kind = isSyncAction ? "ISyncAction" : "IAsyncAction";
                    context.Report(
                        IgnoredComponentId,
                        "info",
                        $"'{symbol.Name}' implementa {kind} mas não tem [Action(\"nome\")]: o runtime ignora esta classe.",
                        identifierSpan);
                }

                if (isBrain && types.BrainAttribute is not null && brainAttribute is null)
                {
                    context.Report(
                        IgnoredComponentId,
                        "info",
                        $"'{symbol.Name}' deriva de Brain<T> mas não tem [Brain(\"nome\")]: o runtime ignora esta classe.",
                        identifierSpan);
                }
            }
        }
    }

    /// <summary>MB0008 (<c>Profile = "x"</c>) e MB0009 (<c>WakeOn</c>) num <c>[Brain]</c>.</summary>
    private static void AnalyzeBrainAttribute(AnalysisContext context, AttributeData attribute)
    {
        var reference = attribute.ApplicationSyntaxReference;
        if (reference is null || reference.SyntaxTree != context.Tree ||
            reference.GetSyntax(context.CancellationToken) is not AttributeSyntax syntax)
        {
            return;
        }

        foreach (var (name, value) in attribute.NamedArguments)
        {
            var argument = syntax.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == name);
            if (argument is null)
            {
                continue;
            }

            if (name == "Profile" && value.Kind == TypedConstantKind.Primitive && value.Value is string profile)
            {
                ReportUnknownProfile(context, profile, argument.Expression.Span);
            }
            else if (name == "WakeOn" && value.Kind == TypedConstantKind.Array && !value.IsNull)
            {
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
                        $"WakeOn com tipo de evento desconhecido: \"{eventType}\" (fora do catálogo de eventos e sem curinga que case com algum).",
                        span);
                }
            }
        }
    }

    /// <summary>Elementos de <c>["a", "b"]</c>, <c>new[] { ... }</c> ou <c>new string[] { ... }</c>.</summary>
    private static IReadOnlyList<ExpressionSyntax> GetArrayElements(ExpressionSyntax expression) => expression switch
    {
        CollectionExpressionSyntax collection => collection.Elements.OfType<ExpressionElementSyntax>().Select(e => e.Expression).ToList(),
        ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions.ToList(),
        ImplicitArrayCreationExpressionSyntax implicitArray => implicitArray.Initializer.Expressions.ToList(),
        _ => [],
    };

    /// <summary>MB0010: <c>Tools</c> sobrescrito (na classe ou numa base até <c>Brain&lt;T&gt;</c>) com decisão tipada.</summary>
    private static void AnalyzeIgnoredTools(
        AnalysisContext context,
        INamedTypeSymbol symbol,
        INamedTypeSymbol brainBase,
        TextSpan identifierSpan,
        bool isPrimary)
    {
        for (var current = symbol; current is not null && !SymbolEqualityComparer.Default.Equals(current, brainBase); current = current.BaseType)
        {
            var tools = current.GetMembers("Tools").OfType<IMethodSymbol>().FirstOrDefault(m => m.IsOverride && m.Parameters.Length == 1);
            if (tools is null)
            {
                continue;
            }

            var decision = brainBase.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var message =
                $"'{symbol.Name}' tem decisão tipada ({decision}): as ferramentas de Tools são ignoradas. "
                + "Use Brain (decisão em texto) para a IA usar ferramentas.";
            var location = tools.Locations.FirstOrDefault(l => l.IsInSource && l.SourceTree == context.Tree);
            if (SymbolEqualityComparer.Default.Equals(current, symbol) && location is not null)
            {
                context.Report(IgnoredToolsId, "warning", message, location.SourceSpan);
            }
            else if (isPrimary)
            {
                context.Report(IgnoredToolsId, "warning", message, identifierSpan);
            }

            return;
        }
    }

    /// <summary>
    /// MB0008 nas chamadas com perfil constante: <c>ctx.Ai("x")</c>, <c>.Profile("x")</c> (percepção ou pedido),
    /// <c>p.Vote("a", "b")</c> e <c>env.For("x")</c>.
    /// </summary>
    private static void AnalyzeProfileInvocations(AnalysisContext context, SyntaxNode root)
    {
        var types = context.Types;
        if (types.Perception is null && types.AiScriptExtensions is null && types.AiRequest is null && types.AiEnvironment is null)
        {
            return;
        }

        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var methodName = invocation.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => null,
            };
            if (methodName is not ("Ai" or "Profile" or "Vote" or "For"))
            {
                continue;
            }

            if (context.Model.GetOperation(invocation, context.CancellationToken) is not IInvocationOperation operation)
            {
                continue;
            }

            var method = operation.TargetMethod.ReducedFrom ?? operation.TargetMethod;
            var container = method.ContainingType?.OriginalDefinition;
            string? parameterName = method.Name switch
            {
                "Ai" when Same(container, types.AiScriptExtensions) => "profile",
                "Profile" when Same(container, types.Perception) || Same(container, types.AiRequest) => "name",
                "Vote" when Same(container, types.Perception) => "profiles",
                "For" when Same(container, types.AiEnvironment) => "profile",
                _ => null,
            };
            if (parameterName is null)
            {
                continue;
            }

            foreach (var argument in operation.Arguments)
            {
                if (argument.Parameter?.Name != parameterName)
                {
                    continue;
                }

                if (argument.ArgumentKind == ArgumentKind.ParamArray)
                {
                    if (argument.Value is IArrayCreationOperation { Initializer: { } initializer })
                    {
                        foreach (var element in initializer.ElementValues)
                        {
                            if (element.ConstantValue is { HasValue: true, Value: string listed })
                            {
                                ReportUnknownProfile(context, listed, element.Syntax.Span);
                            }
                        }
                    }
                }
                else if (!argument.IsImplicit && argument.Value.ConstantValue is { HasValue: true, Value: string profile })
                {
                    ReportUnknownProfile(context, profile, argument.Value.Syntax.Span);
                }
            }
        }
    }

    private static void ReportUnknownProfile(AnalysisContext context, string profile, TextSpan span)
    {
        var profiles = context.AiProfiles;
        var name = profile.Trim();
        // "modelo:<nome>" é um perfil por modelo, criado na hora (AiSettings.ProfileForModel / Resolve): sempre existe.
        if (profiles is null || name.Length == 0 || profiles.Contains(name) || ModBridge.Ai.AiSettings.IsModelProfileName(name))
        {
            return;
        }

        var known = string.Join(", ", profiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
        context.Report(
            UnknownProfileId,
            "warning",
            $"Perfil de IA desconhecido: \"{name}\" (perfis do manifesto: {known}).",
            span);
    }

    private static bool Same(INamedTypeSymbol? a, INamedTypeSymbol? b) =>
        a is not null && b is not null && SymbolEqualityComparer.Default.Equals(a, b);

    /// <summary>O <c>Brain&lt;T&gt;</c> fechado na cadeia de bases (ou nulo).</summary>
    private static INamedTypeSymbol? FindBrainBase(INamedTypeSymbol symbol, INamedTypeSymbol? brainGeneric)
    {
        if (brainGeneric is null)
        {
            return null;
        }

        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, brainGeneric))
            {
                return current;
            }
        }

        return null;
    }

    private static void AnalyzeSyncRun(AnalysisContext context, INamedTypeSymbol symbol, INamedTypeSymbol syncAction)
    {
        var interfaceRun = syncAction.GetMembers("Run").OfType<IMethodSymbol>().FirstOrDefault();
        if (interfaceRun is null || symbol.FindImplementationForInterfaceMember(interfaceRun) is not IMethodSymbol run)
        {
            return;
        }

        foreach (var reference in run.DeclaringSyntaxReferences)
        {
            if (reference.SyntaxTree != context.Tree)
            {
                continue;
            }

            if (reference.GetSyntax(context.CancellationToken) is not MethodDeclarationSyntax method)
            {
                continue;
            }

            SyntaxNode? body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
            if (body is null)
            {
                continue;
            }

            foreach (var node in body.DescendantNodesAndSelf(descendIntoChildren: n => !IsAsyncFunction(n)))
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var blocking = GetBlockingConstruct(context.Model, node, context.CancellationToken);
                if (blocking is { } found)
                {
                    context.Report(
                        BlockingSyncActionId,
                        "warning",
                        $"Ação síncrona não pode esperar o jogo: '{found.Text}' bloqueia o tick. Dispare com ctx.Fire(...) ou use uma IAsyncAction.",
                        found.Span);
                }
            }
        }
    }

    private static (string Text, TextSpan Span)? GetBlockingConstruct(SemanticModel model, SyntaxNode node, CancellationToken cancellationToken)
    {
        switch (node)
        {
            case AwaitExpressionSyntax awaitExpression:
                return ("await", awaitExpression.AwaitKeyword.Span);

            case CommonForEachStatementSyntax forEach when forEach.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword):
                return ("await foreach", forEach.AwaitKeyword.Span);

            case UsingStatementSyntax usingStatement when usingStatement.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword):
                return ("await using", usingStatement.AwaitKeyword.Span);

            case LocalDeclarationStatementSyntax local when local.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword):
                return ("await using", local.AwaitKeyword.Span);

            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Result" } memberAccess
                when IsTaskMember(GetSymbol(model, memberAccess, cancellationToken)):
                return (".Result", memberAccess.Name.Span);

            case InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "GetResult",
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetAwaiter" }
                    }
                }
            } getResult:
                return ("GetAwaiter().GetResult()", getResult.Span);

            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Wait" } waitAccess } wait
                when IsTaskMember(GetSymbol(model, wait, cancellationToken)):
                return (".Wait()", TextSpan.FromBounds(waitAccess.Name.SpanStart, wait.Span.End));

            default:
                return null;
        }
    }

    private static ISymbol? GetSymbol(SemanticModel model, SyntaxNode node, CancellationToken cancellationToken)
    {
        var info = model.GetSymbolInfo(node, cancellationToken);
        return info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
    }

    /// <summary>Membro de <c>System.Threading.Tasks.Task</c>/<c>Task&lt;T&gt;</c>/<c>ValueTask&lt;T&gt;</c>?</summary>
    private static bool IsTaskMember(ISymbol? symbol)
    {
        var type = symbol?.ContainingType;
        return type is not null &&
            type.Name is "Task" or "ValueTask" &&
            type.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks";
    }

    private static bool IsAsyncFunction(SyntaxNode node) => node switch
    {
        AnonymousFunctionExpressionSyntax function => function.Modifiers.Any(t => t.IsKind(SyntaxKind.AsyncKeyword)),
        LocalFunctionStatementSyntax local => local.Modifiers.Any(t => t.IsKind(SyntaxKind.AsyncKeyword)),
        _ => false,
    };

    private static void ReportDuplicateActions(AnalysisContext context, IReadOnlyList<ActionDeclaration> actions)
    {
        // Reflexos: o nome é a chave do aprendizado gravado, sem diferenciar maiúsculas (como no runtime).
        foreach (var group in actions.GroupBy(a => (a.Kind, a.Kind == ReflexKind ? a.Name.ToLowerInvariant() : a.Name)))
        {
            var all = group.ToList();
            if (all.Count < 2)
            {
                continue;
            }

            foreach (var action in all)
            {
                if (action.Tree != context.Tree)
                {
                    continue;
                }

                var others = all
                    .Where(o => !ReferenceEquals(o, action))
                    .Select(o => string.IsNullOrEmpty(o.FilePath) ? "?" : Path.GetFileName(o.FilePath))
                    .Distinct(StringComparer.OrdinalIgnoreCase);
                var message = action.Kind switch
                {
                    BrainKind => $"Cérebro \"{action.Name}\" declarado mais de uma vez no projeto (também em {string.Join(", ", others)}).",
                    ReflexKind => $"Reflexo \"{action.Name}\" declarado mais de uma vez no projeto (também em {string.Join(", ", others)}).",
                    _ => $"Ação \"{action.Name}\" declarada mais de uma vez no projeto (também em {string.Join(", ", others)}).",
                };
                context.Report(DuplicateActionId, "error", message, action.Span);
            }
        }
    }

    private static bool FolderAccepts(string folder, string eventType)
    {
        if (string.Equals(folder, eventType, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Pasta com curinga (ex.: Eventos/entity.*/) aceita os tipos que casam com ela.
        try
        {
            return folder.Contains('*', StringComparison.Ordinal) && EventCatalog.Matches(folder, eventType);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsKnownEvent(string eventType)
    {
        try
        {
            return EventCatalog.IsKnown(eventType);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool Implements(INamedTypeSymbol symbol, INamedTypeSymbol? @interface) =>
        @interface is not null && symbol.AllInterfaces.Contains(@interface, SymbolEqualityComparer.Default);

    private static bool IsClassDeclaration(TypeDeclarationSyntax declaration) =>
        declaration is ClassDeclarationSyntax ||
        (declaration is RecordDeclarationSyntax record && !record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword));

    /// <summary>A declaração é a primeira da classe (evita repetir avisos em classes parciais)?</summary>
    private static bool IsPrimaryDeclaration(INamedTypeSymbol symbol, TypeDeclarationSyntax declaration)
    {
        var first = symbol.DeclaringSyntaxReferences.FirstOrDefault();
        return first is null || (first.SyntaxTree == declaration.SyntaxTree && first.Span == declaration.Span);
    }

    private static bool IsEffectivelyPublic(INamedTypeSymbol symbol)
    {
        for (INamedTypeSymbol? current = symbol; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility != Accessibility.Public)
            {
                return false;
            }
        }

        return true;
    }

    private static string? GetFirstStringArgument(AttributeData attribute) =>
        attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string : null;

    /// <summary>Trecho do primeiro argumento do atributo (ou do atributo inteiro), se ele está nesta árvore.</summary>
    private static TextSpan? GetAttributeArgumentSpan(AttributeData attribute, SyntaxTree tree, CancellationToken cancellationToken)
    {
        var reference = attribute.ApplicationSyntaxReference;
        if (reference is null || reference.SyntaxTree != tree)
        {
            return null;
        }

        if (reference.GetSyntax(cancellationToken) is not AttributeSyntax syntax)
        {
            return reference.Span;
        }

        var argument = syntax.ArgumentList?.Arguments.FirstOrDefault();
        return argument?.Span ?? syntax.Span;
    }

    /// <summary>Filtro barato (sintático) antes de pedir o modelo semântico.</summary>
    private static bool MayHaveNamedAttribute(SyntaxNode root) =>
        root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax or AttributeListSyntax)
            .OfType<AttributeSyntax>()
            .Any(a => GetSimpleName(a.Name) is "Action" or "ActionAttribute" or "Brain" or "BrainAttribute" or "Reflex" or "ReflexAttribute");

    private static string GetSimpleName(NameSyntax name) => name switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => name.ToString(),
    };

    private sealed record KnownTypes(
        INamedTypeSymbol? OnEventAttribute,
        INamedTypeSymbol? ActionAttribute,
        INamedTypeSymbol? EventHandler,
        INamedTypeSymbol? SyncAction,
        INamedTypeSymbol? AsyncAction,
        INamedTypeSymbol? ConnectionHandler,
        INamedTypeSymbol? BrainAttribute,
        INamedTypeSymbol? BrainGeneric,
        INamedTypeSymbol? Perception,
        INamedTypeSymbol? AiScriptExtensions,
        INamedTypeSymbol? AiRequest,
        INamedTypeSymbol? AiEnvironment);

    private sealed class AnalysisContext(
        SyntaxTree tree,
        string filePath,
        SemanticModel model,
        KnownTypes types,
        string[]? folders,
        IReadOnlySet<string>? aiProfiles,
        CancellationToken cancellationToken)
    {
        public SyntaxTree Tree { get; } = tree;

        public SemanticModel Model { get; } = model;

        public KnownTypes Types { get; } = types;

        public string[]? Folders { get; } = folders;

        /// <summary>Perfis de IA do manifesto (nulo = desconhecidos: MB0008 desligada).</summary>
        public IReadOnlySet<string>? AiProfiles { get; } = aiProfiles;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public List<DiagnosticInfo> Results { get; } = [];

        public void Report(string id, string severity, string message, TextSpan span)
        {
            var (startLine, startColumn, endLine, endColumn) = TextPositions.ToRange(Tree.GetLineSpan(span, CancellationToken));
            Results.Add(new DiagnosticInfo(filePath, id, severity, message, startLine, startColumn, endLine, endColumn));
        }
    }
}
