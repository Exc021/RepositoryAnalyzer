using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Extraction;

public sealed class RelationshipExtraction
{
    public ProjectRelationships Relationships { get; } = new();
    public Dictionary<string, ReferenceSite> Sites { get; } = new(StringComparer.Ordinal);
}

public sealed class RelationshipExtractor
{
    public RelationshipExtraction Extract(Project project, Compilation compilation, ProjectEntry entry,
        SymbolExtraction symbols, string sourceRoot, CancellationToken cancellationToken = default) =>
        new Builder(project, compilation, entry, symbols, sourceRoot, cancellationToken).Extract();

    private sealed class Builder(Project project, Compilation compilation, ProjectEntry entry,
        SymbolExtraction symbols, string root, CancellationToken cancellation)
    {
        private readonly RelationshipExtraction result = new();
        private readonly Dictionary<ISymbol, SymbolTarget> targetCache = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<IAssemblySymbol, Project?> projectCache = new(SymbolEqualityComparer.Default);
        private readonly HashSet<string> referenceIds = new(StringComparer.Ordinal);
        private readonly HashSet<string> callIds = new(StringComparer.Ordinal);
        private readonly HashSet<string> inheritanceIds = new(StringComparer.Ordinal);
        private void CheckCancellation() => cancellation.ThrowIfCancellationRequested();

        public RelationshipExtraction Extract()
        {
            result.Relationships.Dependencies.AddRange(entry.Relationships.Dependencies);
            foreach (var tree in symbols.FilesByTree.Keys)
            {
                cancellation.ThrowIfCancellationRequested();
                var model = compilation.GetSemanticModel(tree);
                var syntax = tree.GetRoot(cancellation);
                var operationRoots = new HashSet<IOperation>(ReferenceEqualityComparer.Instance);
                foreach (var node in syntax.DescendantNodes())
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (node is SimpleNameSyntax or PredefinedTypeSyntax)
                        ExtractReference(model, node);

                    // Query bodies/initializers once, then walk their operation trees. Climb to
                    // the root so nested lambda/local-function bodies are never counted twice.
                    SyntaxNode? operationSyntax = node switch
                    {
                        BaseMethodDeclarationSyntax or AccessorDeclarationSyntax => node,
                        TypeDeclarationSyntax { ParameterList: not null } => node,
                        PrimaryConstructorBaseTypeSyntax => node,
                        ArrowExpressionClauseSyntax arrow => arrow.Expression,
                        EqualsValueClauseSyntax value => value.Value,
                        GlobalStatementSyntax global => global.Statement,
                        _ => null
                    };
                    if (operationSyntax is null) continue;
                    var operation = model.GetOperation(operationSyntax, cancellation);
                    if (operation is null) continue;
                    while (operation.Parent is { } parent) operation = parent;
                    if (operationRoots.Add(operation))
                        new CallWalker(this, model).Visit(operation);
                }
            }
            ExtractInheritance();
            return result;
        }

        private void ExtractReference(SemanticModel model, SyntaxNode node)
        {
            // Namespace declarations and alias LHS names declare names rather than use them.
            if (node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Any(n => n.Name.Span.Contains(node.Span)) ||
                node.Parent is NameEqualsSyntax { Parent: UsingDirectiveSyntax } ||
                node.Parent is NameEqualsSyntax { Parent: AnonymousObjectMemberDeclaratorSyntax } ||
                node.Parent is NameColonSyntax { Parent: ArgumentSyntax { Parent: TupleExpressionSyntax } } ||
                node is IdentifierNameSyntax { Identifier.ValueText: "global" } && node.Parent is AliasQualifiedNameSyntax)
                return;
            var info = model.GetSymbolInfo(node, cancellation);
            var symbol = info.Symbol;
            if (symbol is null && info.CandidateReason == CandidateReason.MemberGroup)
            {
                foreach (var candidate in info.CandidateSymbols)
                    Reference(Owner(model, node), Target(candidate), node);
                return;
            }
            if (symbol is null && node is PredefinedTypeSyntax)
                symbol = model.GetTypeInfo(node, cancellation).Type;
            // Explicit invocation references are emitted from the operation using
            // its actual bound target. Reduced extension signatures can differ
            // from GetSymbolInfo(name), so merely dropping the operation reference
            // would leave call target IDs without their corresponding usage.
            if (symbol is IMethodSymbol && IsInvokedName(node)) return;
            if (symbol is null && node is IdentifierNameSyntax { Identifier.ValueText: "nameof" or "var" }) return;
            // Contextual constraint keywords are parsed as type names but bind to no symbol.
            if (symbol is null && node is IdentifierNameSyntax { Identifier.ValueText: "notnull" or "unmanaged", Parent: TypeConstraintSyntax }) return;
            if (symbol is null && node.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax &&
                model.GetOperation(node.Parent, cancellation) is IDynamicMemberReferenceOperation)
            {
                Reference(Owner(model, node), Unknown(node, info, "Dynamic member binding", true), node);
                return;
            }
            // Valid calls with dynamic arguments select their overload at runtime.
            var lateBound = symbol is null && info.CandidateReason == CandidateReason.LateBound;
            Reference(Owner(model, node), symbol is null ? Unknown(node, info, info.CandidateReason.ToString(), lateBound) : Target(symbol), node);
            // Attribute names bind to the constructor. Also record the usage of the attribute type itself.
            if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor && IsAttributeName(node))
                Reference(Owner(model, node), Target(constructor.ContainingType), node);
        }

        private static bool IsAttributeName(SyntaxNode node)
        {
            while (node.Parent is QualifiedNameSyntax qualified && qualified.Right == node ||
                node.Parent is AliasQualifiedNameSyntax alias && alias.Name == node)
                node = node.Parent;
            return node.Parent is AttributeSyntax attribute && attribute.Name == node;
        }

        private SymbolTarget Target(ISymbol symbol)
        {
            cancellation.ThrowIfCancellationRequested();
            if (symbol is IAliasSymbol alias) symbol = alias.Target;
            if (targetCache.TryGetValue(symbol, out var cached)) return cached;
            var definition = SymbolIdentity.Definition(symbol);
            var assembly = definition.ContainingAssembly;
            Project? owner = null;
            if (assembly is not null)
            {
                if (SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly)) owner = project;
                else if (!projectCache.TryGetValue(assembly, out owner))
                {
                    owner = project.Solution.GetProject(assembly, cancellation);
                    projectCache.Add(assembly, owner);
                }
            }
            else if (definition is INamespaceSymbol ns && ns.ConstituentNamespaces.Any(n =>
                SymbolEqualityComparer.Default.Equals(n.ContainingAssembly, compilation.Assembly)))
                owner = project;

            // Named tuple fields are source views over framework ValueTuple fields:
            // their assembly alone cannot establish their lexical source ownership.
            if (owner is null && symbol.Locations.Concat(definition.Locations).Any(l =>
                l.SourceTree is { } tree && compilation.ContainsSyntaxTree(tree)))
                owner = project;

            var context = owner is null ? null : IndexIdentity.ContextKey(owner, root);
            var key = SymbolIdentity.Key(definition, root);
            var signature = symbol.ToDisplayString(SymbolIdentity.SignatureFormat);
            var ambiguous = owner?.Id == project.Id && symbols.AmbiguousDefinitionKeys.Contains(key);
            symbols.Definitions.TryGetValue(definition, out var indexed);
            var id = ambiguous
                ? IndexIdentity.Create("target", entry.Id, key, signature, assembly?.Identity.ToString(), context, indexed?.Id)
                : IndexIdentity.Create("target", entry.Id, key, signature, assembly?.Identity.ToString(), context);
            var isError = ambiguous || symbol is ITypeSymbol { TypeKind: TypeKind.Error } || symbol.ContainingType?.TypeKind == TypeKind.Error;
            var resolution = isError ? TargetResolution.Unresolved : owner is not null ? TargetResolution.PendingProject :
                definition.Locations.Any(l => l.IsInSource) ? TargetResolution.Unresolved : TargetResolution.External;
            string? symbolId = null;
            if (!isError && owner?.Id == project.Id)
            {
                if (indexed is not null)
                {
                    symbolId = indexed.Id;
                    resolution = TargetResolution.Indexed;
                }
                else resolution = TargetResolution.SourceNotIndexed;
            }
            var target = new SymbolTarget
            {
                Id = id, DefinitionKey = key, Name = symbol.Name, Signature = signature, SymbolKind = symbol.Kind.ToString(),
                DocumentationId = definition.GetDocumentationCommentId(), AssemblyIdentity = assembly?.Identity.ToString(),
                ProjectContextKey = context, ProjectId = owner?.Id == project.Id ? entry.Id : null, SymbolId = symbolId,
                Resolution = resolution, HasBindingError = isError,
                Reason = resolution == TargetResolution.Unresolved ? "Error symbol or source assembly could not be mapped to a project" : null
            };
            targetCache.Add(symbol, target);
            result.Relationships.Targets.TryAdd(id, target);
            return target;
        }

        private SymbolTarget Unknown(SyntaxNode node, SymbolInfo info, string reason, bool runtime = false)
        {
            var site = Site(node);
            var candidates = info.CandidateSymbols.Select(s => Target(s).Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var name = node switch
            {
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => access.Name.ToString(),
                InvocationExpressionSyntax { Expression: SimpleNameSyntax simple } => simple.ToString(),
                SimpleNameSyntax simple => simple.ToString(),
                _ => node.GetType().Name
            };
            var id = IndexIdentity.Create("unbound-target", entry.Id, site, reason, runtime.ToString());
            if (result.Relationships.Targets.TryGetValue(id, out var existing)) return existing;
            var target = new SymbolTarget
            {
                Id = id, DefinitionKey = id, Name = name, Signature = name,
                SymbolKind = runtime ? "Runtime" : "Unknown", Resolution = runtime ? TargetResolution.RuntimeBound : TargetResolution.Unresolved,
                HasBindingError = !runtime, Reason = reason, CandidateTargetIds = candidates
            };
            result.Relationships.Targets.Add(id, target);
            return target;
        }

        private SymbolTarget? Owner(SemanticModel model, SyntaxNode node)
        {
            // A primary base initializer belongs to the primary constructor, not
            // to the containing type. Its declaration syntax is the type itself.
            var primaryType = node is TypeDeclarationSyntax { ParameterList: not null } type ? type :
                node.AncestorsAndSelf().OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault()?.Parent?.Parent as TypeDeclarationSyntax;
            if (primaryType is not null && model.GetDeclaredSymbol(primaryType, cancellation) is INamedTypeSymbol named)
            {
                var constructor = named.InstanceConstructors.SingleOrDefault(c => c.DeclaringSyntaxReferences.Any(r =>
                    r.SyntaxTree == primaryType.SyntaxTree && r.Span == primaryType.Span));
                if (constructor is not null) return Target(constructor);
            }
            var symbol = node is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax
                ? model.GetDeclaredSymbol(node, cancellation) : model.GetEnclosingSymbol(node.SpanStart, cancellation);
            return symbol is null ? null : Target(symbol);
        }

        private SymbolTarget? Caller(SemanticModel model, IOperation operation)
        {
            for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
                if (parent is IAnonymousFunctionOperation anonymous) return Target(anonymous.Symbol);
                else if (parent is ILocalFunctionOperation local) return Target(local.Symbol);
            // Query operators have clause syntax whose position lies inside the clause's lambda,
            // although the operator itself is called by the member containing the query.
            return Owner(model, operation.Syntax.AncestorsAndSelf().OfType<QueryExpressionSyntax>().LastOrDefault() ?? operation.Syntax);
        }

        private string Site(SyntaxNode node)
        {
            var file = symbols.FilesByTree[node.SyntaxTree];
            var span = node.Span;
            var id = IndexIdentity.Create("site", file.Id,
                span.Start.ToString(System.Globalization.CultureInfo.InvariantCulture), span.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!result.Sites.ContainsKey(id))
            {
                var lines = node.SyntaxTree.GetLineSpan(span, cancellation);
                result.Sites.Add(id, new ReferenceSite(id, file.Id, span.Start, span.Length,
                    lines.StartLinePosition.Line + 1, lines.StartLinePosition.Character + 1,
                    lines.EndLinePosition.Line + 1, lines.EndLinePosition.Character + 1));
            }
            return id;
        }

        private void Reference(SymbolTarget? source, SymbolTarget target, SyntaxNode node)
        {
            var site = Site(node);
            var id = IndexIdentity.Create("reference", entry.Id, source?.Id, target.Id, site);
            if (referenceIds.Add(id))
                result.Relationships.References.Add(new SymbolReferenceEntry(id, entry.Id, source?.Id, target.Id, site));
        }

        private static bool IsInvokedName(SyntaxNode node)
        {
            SyntaxNode expression = node.Parent switch
            {
                MemberAccessExpressionSyntax access when access.Name == node => access,
                MemberBindingExpressionSyntax binding when binding.Name == node => binding,
                _ => node
            };
            while (expression.Parent is ParenthesizedExpressionSyntax parentheses && parentheses.Expression == expression)
                expression = parentheses;
            return expression.Parent is InvocationExpressionSyntax invocation && invocation.Expression == expression;
        }

        private static SimpleNameSyntax? InvocationName(SyntaxNode node)
        {
            if (node is not InvocationExpressionSyntax invocation) return null;
            var expression = invocation.Expression;
            while (expression is ParenthesizedExpressionSyntax parentheses) expression = parentheses.Expression;
            return expression switch
            {
                SimpleNameSyntax simple => simple,
                MemberAccessExpressionSyntax access => access.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                _ => null
            };
        }

        private void Call(SemanticModel model, IOperation operation, IMethodSymbol? method, CallKind kind,
            CallDispatch dispatch = CallDispatch.Static, bool runtime = false)
        {
            var name = InvocationName(operation.Syntax);
            SymbolTarget target;
            if (method is not null) target = Target(method);
            else
            {
                var info = model.GetSymbolInfo(name is not null && !runtime ? name : operation.Syntax, cancellation);
                target = name is not null && !runtime ? Unknown(name, info, info.CandidateReason.ToString()) :
                    Unknown(operation.Syntax, info, runtime ? "Runtime-bound call" : "Unresolved call", runtime);
            }
            var caller = Caller(model, operation);
            var site = Site(operation.Syntax);
            var id = IndexIdentity.Create("call", entry.Id, caller?.Id, target.Id, site, kind.ToString(), operation.IsImplicit.ToString());
            if (callIds.Add(id))
                result.Relationships.Calls.Add(new CallEntry(id, entry.Id, caller?.Id, target.Id, site, kind, dispatch, operation.IsImplicit));
            // Use one name span and the same bound target as the call. Operators,
            // implicit calls, constructions and delegate invocations retain their
            // operation spans, since they have no explicit method-name reference.
            Reference(caller, target, name is not null && !operation.IsImplicit && !runtime &&
                method?.MethodKind != MethodKind.DelegateInvoke ? name : operation.Syntax);
        }

        private void ExtractInheritance()
        {
            foreach (var symbol in symbols.Definitions.Keys)
            {
                cancellation.ThrowIfCancellationRequested();
                if (symbol is INamedTypeSymbol type)
                {
                    if (type.BaseType is { } baseType) Inherit(type, baseType, InheritanceKind.BaseType);
                    foreach (var iface in type.Interfaces) Inherit(type, iface, InheritanceKind.Interface);
                    foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
                        if (property.OverriddenProperty is { } overridden) Inherit(property, overridden, InheritanceKind.Overrides);
                    foreach (var evt in type.GetMembers().OfType<IEventSymbol>())
                        if (evt.OverriddenEvent is { } overridden) Inherit(evt, overridden, InheritanceKind.Overrides);
                    foreach (var iface in type.AllInterfaces)
                        foreach (var member in iface.GetMembers())
                        {
                            var implementation = type.FindImplementationForInterfaceMember(member);
                            if (implementation is null) continue;
                            if (SymbolEqualityComparer.Default.Equals(implementation.ContainingType, type))
                                Inherit(implementation, member, InheritanceKind.Implements);
                            // A base member can satisfy an interface its own type does not declare.
                            // The relationship is then established by the derived type's declaration.
                            else if (implementation.ContainingType is { TypeKind: not TypeKind.Interface } declaring &&
                                !declaring.AllInterfaces.Contains(iface, SymbolEqualityComparer.Default))
                                Inherit(implementation, member, InheritanceKind.Implements, type);
                        }
                }
                else if (symbol is IMethodSymbol { OverriddenMethod: { } overridden } method)
                    Inherit(method, overridden, InheritanceKind.Overrides);
            }
        }

        private void Inherit(ISymbol source, ISymbol target, InheritanceKind kind, INamedTypeSymbol? establishedBy = null)
        {
            var reference = (establishedBy ?? source).DeclaringSyntaxReferences.FirstOrDefault(r => symbols.FilesByTree.ContainsKey(r.SyntaxTree));
            if (reference is null) return;
            var site = Site(reference.GetSyntax(cancellation));
            var from = Target(source);
            var to = Target(target);
            var id = IndexIdentity.Create("inheritance", entry.Id, from.Id, to.Id, kind.ToString());
            if (inheritanceIds.Add(id))
                result.Relationships.Inheritance.Add(new InheritanceEntry(id, entry.Id, from.Id, to.Id, site, kind));
        }

        private sealed class CallWalker(Builder builder, SemanticModel model) : OperationWalker
        {
            public override void Visit(IOperation? operation)
            {
                if (operation is null) return;
                builder.CheckCancellation();
                switch (operation)
                {
                    case INameOfOperation: return;
                    case IInvocationOperation invocation:
                        builder.Call(model, operation, invocation.TargetMethod,
                            invocation.TargetMethod.MethodKind == MethodKind.Constructor ? CallKind.ConstructorInitializer : CallKind.Invocation,
                            invocation.TargetMethod.MethodKind == MethodKind.DelegateInvoke ? CallDispatch.Delegate :
                                invocation.IsVirtual ? CallDispatch.Virtual : CallDispatch.Static);
                        break;
                    case IObjectCreationOperation creation:
                        builder.Call(model, operation, creation.Constructor, CallKind.Construction);
                        break;
                    case IDynamicInvocationOperation:
                        builder.Call(model, operation, null, CallKind.DynamicInvocation, CallDispatch.Runtime, true);
                        break;
                    case IDynamicObjectCreationOperation:
                        builder.Call(model, operation, null, CallKind.Construction, CallDispatch.Runtime, true);
                        break;
                    case ITypeParameterObjectCreationOperation:
                        builder.Call(model, operation, null, CallKind.Construction, CallDispatch.Runtime, true);
                        break;
                    case IFunctionPointerInvocationOperation:
                        builder.Call(model, operation, null, CallKind.FunctionPointer, CallDispatch.Runtime, true);
                        break;
                    case IBinaryOperation { OperatorMethod: { } method }:
                        builder.Call(model, operation, method, CallKind.Operator); break;
                    case IUnaryOperation { OperatorMethod: { } method }:
                        builder.Call(model, operation, method, CallKind.Operator); break;
                    case IIncrementOrDecrementOperation { OperatorMethod: { } method }:
                        builder.Call(model, operation, method, CallKind.Operator); break;
                    case ICompoundAssignmentOperation { OperatorMethod: { } method }:
                        builder.Call(model, operation, method, CallKind.Operator); break;
                    case IConversionOperation { OperatorMethod: { } method }:
                        builder.Call(model, operation, method, CallKind.Conversion); break;
                    case IInvalidOperation when operation.Syntax is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax:
                        builder.Call(model, operation, null, operation.Syntax is InvocationExpressionSyntax ? CallKind.Invocation : CallKind.Construction);
                        break;
                }
                base.Visit(operation);
            }
        }
    }
}
