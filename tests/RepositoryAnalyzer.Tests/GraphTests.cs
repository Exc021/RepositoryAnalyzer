using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using RepositoryAnalyzer.Analysis;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Tests;

internal static partial class TestSuite
{
    private const string LibrarySource = """
        namespace Lib;
        public interface IRunner { void Run(); }
        public class Base<T>
        {
            public Base() { }
            public virtual T Echo(T value) => value;
            public static void Ping(int value) { }
            public static void Ping(string value) { }
        }
        """;
    private const string ConsumerSource = """
        using Lib;
        public class Consumer : Base<int>, IRunner
        {
            public Consumer() : base() { }
            public override int Echo(int value) => base.Echo(value);
            public void Run()
            {
                Base<int>.Ping(1);
                Base<int>.Ping("text");
                var item = new Base<int>();
                Echo(item.Echo(2));
                System.Console.WriteLine(nameof(Base<int>.Ping));
            }
        }
        """;

    private static async Task CrossProjectGraphAsync()
    {
        using var workspace = new AdhocWorkspace();
        var library = GraphProject(workspace, "Library", LibrarySource);
        GraphProject(workspace, "Consumer", ConsumerSource, [library]);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var consumer = index.Projects.Single(p => p.Name == "Consumer");
        var target = index.Projects.Single(p => p.Name == "Library");
        var dependency = consumer.Relationships.Dependencies.Single();
        Check(dependency.Resolution == DependencyResolution.Resolved && dependency.TargetProjectId == target.Id, "Project dependency not linked");
        Check(dependency.TargetPath == "Library.csproj", "Dependency must retain relative target path");
        var calls = consumer.Relationships.Calls.Where(c => consumer.Relationships.Targets[c.TargetId].Name == "Ping").ToArray();
        Check(calls.Length == 2, "nameof must not create calls; two actual overload calls expected");
        var methodIds = calls.Select(c => consumer.Relationships.Targets[c.TargetId].SymbolId).ToArray();
        Check(methodIds.Distinct().Count() == 2 && methodIds.All(id => target.Symbols.Any(s => s.Id == id)), "Overload calls must link to the correct library definitions");
        Check(calls.All(c => consumer.Relationships.Targets[c.TargetId].ProjectId == target.Id), "Cross-project targets mapped to consumer");
        var echo = consumer.Relationships.Calls.Select(c => consumer.Relationships.Targets[c.TargetId])
            .First(t => t.Name == "Echo" && t.ProjectId == target.Id);
        Check(echo.Signature.StartsWith("int ", StringComparison.Ordinal), "Constructed generic base signature lost");
        Check(consumer.Relationships.Calls.Any(c => c.Kind == CallKind.ConstructorInitializer), "Explicit base constructor call missing");
        Check(consumer.Relationships.Targets.Values.Any(t => t.Name == "WriteLine" && t.Resolution == TargetResolution.External && t.AssemblyIdentity is not null), "External assembly target missing");
    }

    private static async Task CallGraphAsync()
    {
        const string source = """
            public class Number
            {
                public Number() { }
                public static Number operator +(Number a, Number b) => a;
                public static implicit operator int(Number value) => 1;
            }
            public static class Extensions { public static T Touch<T>(this T value) => value; }
            public class Uses
            {
                static T Identity<T>(T value) => value;
                static T Make<T>() where T : new() => new T();
                public void Run()
                {
                    var a = new Number(); Number b = new();
                    var sum = a + b; int converted = a;
                    Identity(1); Identity("text"); 1.Touch();
                }
            }
            """;
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "Calls", source);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var project = index.Projects.Single();
        Check(project.Relationships.Calls.Count(c => c.Kind == CallKind.Construction && c.Dispatch == CallDispatch.Static) == 2, "Explicit and target-typed new must both be calls");
        Check(project.Relationships.Calls.Any(c => c.Kind == CallKind.Construction && c.Dispatch == CallDispatch.Runtime &&
            project.Relationships.Targets[c.TargetId].Resolution == TargetResolution.RuntimeBound), "new T() must not invent a statically known constructor");
        Check(project.Relationships.Calls.Any(c => c.Kind == CallKind.Operator && project.Relationships.Targets[c.TargetId].SymbolId is not null), "User operator call missing");
        Check(project.Relationships.Calls.Any(c => c.Kind == CallKind.Conversion && c.IsImplicit), "Implicit user conversion missing");
        var identities = project.Relationships.Calls.Select(c => project.Relationships.Targets[c.TargetId]).Where(t => t.Name == "Identity").ToArray();
        Check(identities.Length == 2 && identities.Select(t => t.SymbolId).Distinct().Count() == 1 && identities.Select(t => t.Id).Distinct().Count() == 2,
            "Generic specializations must share a definition and preserve constructed targets");
        var extension = project.Relationships.Calls.Select(c => project.Relationships.Targets[c.TargetId]).Single(t => t.Name == "Touch");
        Check(extension.SymbolId == project.Symbols.Single(s => s.Name == "Touch").Id, "Reduced extension method must link to original definition");
        Check(project.Relationships.Calls.Select(c => c.Id).Distinct().Count() == project.Relationships.Calls.Count, "Duplicate call sites");
    }

    private static async Task InheritanceGraphAsync()
    {
        const string source = """
            public interface IRoot<T> { T Get(T value); }
            public interface IChild<T> : IRoot<T> { }
            public class Base { public virtual int Value => 1; public virtual void Work() { } }
            public partial class Child : Base, IChild<int>
            {
                public override int Value => 2;
                public override void Work() { base.Work(); }
                int IRoot<int>.Get(int value) => value;
                public void Run() { Base other = this; other.Work(); ((IRoot<int>)this).Get(1); }
            }
            """;
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "Inheritance", source);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var project = index.Projects.Single();
        var graph = project.Relationships;
        Check(graph.Inheritance.Any(e => e.Kind == InheritanceKind.BaseType && graph.Targets[e.SourceTargetId].Name == "Child" && graph.Targets[e.TargetId].Name == "Base"), "Base class missing");
        Check(graph.Inheritance.Any(e => e.Kind == InheritanceKind.Interface && graph.Targets[e.SourceTargetId].Name == "IChild" && graph.Targets[e.TargetId].Signature.Contains("IRoot<T>")), "Interface inheritance missing");
        Check(graph.Inheritance.Count(e => e.Kind == InheritanceKind.Overrides) == 2, "Method and property overrides expected");
        Check(graph.Inheritance.Any(e => e.Kind == InheritanceKind.Implements && graph.Targets[e.TargetId].Signature.Contains("IRoot<int>.Get")), "Explicit generic interface implementation missing");
        Check(graph.Calls.Any(c => c.Dispatch == CallDispatch.Virtual && graph.Targets[c.TargetId].Signature.Contains("Base.Work")), "Virtual static binding missing");
        Check(graph.Inheritance.Select(e => e.Id).Distinct().Count() == graph.Inheritance.Count, "Inheritance edges duplicated");
    }

    private static async Task ReferenceGraphAsync()
    {
        const string source = """
            using Alias = System.Console;
            public class References
            {
                private int field = Seed();
                private static int Seed() => 1;
                public int Value { get => field; set => field = value; }
                public void Run(int input) { Value = input; field = Value; Alias.WriteLine(field); }
                public int Tuples() { var pair = (count: 1, text: "value"); var data = new { Count = pair.count }; return data.Count; }
            }
            """;
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "References", source);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var project = index.Projects.Single();
        var graph = project.Relationships;
        Check(graph.References.Any(r => graph.Targets[r.TargetId].DocumentationId == "F:References.field"), "Field references missing");
        Check(graph.References.Any(r => graph.Targets[r.TargetId].DocumentationId == "P:References.Value"), "Property references missing");
        Check(graph.References.Any(r => graph.Targets[r.TargetId].SymbolKind == "Parameter" && graph.Targets[r.TargetId].Name == "input"), "Parameter reference missing");
        var fieldCall = graph.Calls.Single(c => graph.Targets[c.TargetId].Name == "Seed");
        Check(graph.Targets[fieldCall.CallerTargetId!].SymbolKind == "Field", "Field initializer attributed to a method");
        var parameter = graph.References.First(r => graph.Targets[r.TargetId].Name == "input");
        var site = index.ReferenceSites[parameter.SiteId];
        Check(source.Substring(site.SpanStart, site.SpanLength) == "input" && site.StartLine > 1, "Reference position must point at the exact physical token");
        Check(graph.References.All(r => index.ReferenceSites.ContainsKey(r.SiteId)), "Dangling reference site");
        Check(graph.Targets.Values.Where(t => t.SymbolKind is "Field" or "Property" or "Parameter").All(t => t.Resolution == TargetResolution.SourceNotIndexed), "Source members must not be mislabeled external");
    }

    private static async Task NestedCallsAsync()
    {
        const string source = """
            using System;
            public class Scope
            {
                static void Sink() { }
                public void Run()
                {
                    void Local() { Sink(); }
                    Action first = () => Sink();
                    Action second = () => Sink();
                    Local(); first(); second();
                }
            }
            """;
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "Scope", source);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var graph = index.Projects.Single().Relationships;
        var sinks = graph.Calls.Where(c => graph.Targets[c.TargetId].Name == "Sink").ToArray();
        Check(sinks.Length == 3 && sinks.Select(c => c.CallerTargetId).Distinct().Count() == 3,
            "Local/lambda bodies duplicated or their caller scopes collapsed: " + sinks.Length + " / " +
            string.Join("; ", sinks.Select(c => graph.Targets[c.CallerTargetId!]).Select(t => t.Signature + " [" + t.DocumentationId + "] " + t.DefinitionKey)));
        Check(sinks.All(c => graph.Targets[c.CallerTargetId!].Resolution == TargetResolution.SourceNotIndexed), "Nested bodies must not be attributed directly to outer method");
        Check(graph.Calls.Count(c => c.Dispatch == CallDispatch.Delegate) == 2, "Delegate invocation dispatch not retained");
    }

    private static async Task UnresolvedGraphAsync()
    {
        const string invalid = """
            public class Broken
            {
                void Match(string value) { }
                void Match(System.Uri value) { }
                void Run() { Missing(); Match(null); }
            }
            """;
        using var workspace = new AdhocWorkspace();
        GraphProject(workspace, "Broken", invalid);
        var index = await AnalyzeGraphAsync(workspace.CurrentSolution);
        var broken = index.Projects.Single();
        Check(index.HasCompletenessIssues && broken.Status == ProjectAnalysisStatus.CompilerErrors, "Compiler problems hidden");
        Check(broken.Relationships.Calls.Count == 2 && broken.Relationships.Calls.All(c => broken.Relationships.Targets[c.TargetId].Resolution == TargetResolution.Unresolved), "Unresolved calls guessed as a candidate");
        Check(broken.Relationships.Targets.Values.Any(t => t.Resolution == TargetResolution.Unresolved && t.CandidateTargetIds.Count == 2), "Ambiguous candidates lost");
        var summary = new StringWriter();
        AnalysisSummary.Write(index, summary);
        Check(summary.ToString().Contains("[UNRESOLVED]") && summary.ToString().Contains("Broken.cs:"), "Unresolved relationships need actionable source positions");

        using var dynamicWorkspace = new AdhocWorkspace();
        GraphProject(dynamicWorkspace, "Dynamic", "public class DynamicUser { public void Run(dynamic value) { value.Go(); value?.Go(); } }");
        var dynamicIndex = await AnalyzeGraphAsync(dynamicWorkspace.CurrentSolution);
        Check(!dynamicIndex.HasCompletenessIssues, GraphProblems(dynamicIndex));
        var graph = dynamicIndex.Projects.Single().Relationships;
        Check(graph.Calls.Count == 2 && graph.Calls.All(c => c.Dispatch == CallDispatch.Runtime && graph.Targets[c.TargetId].Resolution == TargetResolution.RuntimeBound),
            "Dynamic call must be retained without inventing a static callee");

        using var pointerWorkspace = new AdhocWorkspace();
        var pointer = GraphProject(pointerWorkspace, "Pointer", "public unsafe class PointerUser { static void Sink() { } public void Run() { delegate*<void> ptr = &Sink; ptr(); } }");
        var pointerSolution = pointerWorkspace.CurrentSolution.WithProjectCompilationOptions(pointer,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        var pointerIndex = await AnalyzeGraphAsync(pointerSolution);
        Check(!pointerIndex.HasCompletenessIssues, GraphProblems(pointerIndex));
        var pointerGraph = pointerIndex.Projects.Single().Relationships;
        Check(pointerGraph.Calls.Single().Kind == CallKind.FunctionPointer &&
            pointerGraph.Targets[pointerGraph.Calls.Single().TargetId].Resolution == TargetResolution.RuntimeBound,
            "Function pointer call must be retained without guessing its runtime target");
    }

    private static async Task GeneratedGraphAsync()
    {
        using var workspace = new AdhocWorkspace();
        var id = GraphProject(workspace, "GeneratedGraph", "public class User { public void Run() { Generated.Target(); } }");
        var solution = workspace.CurrentSolution.AddDocument(DocumentId.CreateNewId(id), "Generated.g.cs",
            SourceText.From("public class Generated { public static void Target() { System.Console.WriteLine(1); } }", Encoding.UTF8),
            filePath: Path.Combine(Root, "Generated.g.cs"));
        var index = await AnalyzeGraphAsync(solution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var graph = index.Projects.Single().Relationships;
        Check(graph.Calls.Count == 1 && graph.Targets[graph.Calls.Single().TargetId].Resolution == TargetResolution.SourceNotIndexed, "Generated source target misclassified or generated outgoing calls indexed");
    }

    private static async Task StableGraphAsync()
    {
        async Task<RepositoryIndex> Create(string root)
        {
            using var workspace = new AdhocWorkspace();
            var library = GraphProject(workspace, "Library", LibrarySource, root: root);
            GraphProject(workspace, "Consumer", ConsumerSource + "\npublic class Scopes { void Run() { System.Action a = () => {}; System.Action b = () => {}; a(); b(); } }", [library], root);
            return await AnalyzeGraphAsync(workspace.CurrentSolution, root);
        }
        var a = await Create(Root);
        var b = await Create(Path.Combine(Root, "relocated"));
        Check(!a.HasCompletenessIssues && !b.HasCompletenessIssues, GraphProblems(a) + GraphProblems(b));
        static IEnumerable<string> Ids(RepositoryIndex index) => index.Projects.SelectMany(p =>
            p.Relationships.Calls.Select(c => c.Id).Concat(p.Relationships.References.Select(r => r.Id))
            .Concat(p.Relationships.Inheritance.Select(r => r.Id)).Concat(p.Relationships.Dependencies.Select(d => d.Id))
            .Concat(p.Relationships.Targets.Keys)).Concat(index.ReferenceSites.Keys).Order(StringComparer.Ordinal);
        Check(Ids(a).SequenceEqual(Ids(b)), "Graph identities depend on Roslyn GUIDs or absolute checkout paths");
    }

    private static async Task ProjectAliasesAsync()
    {
        using var workspace = new AdhocWorkspace();
        var library = GraphProject(workspace, "Library", LibrarySource);
        var consumer = GraphProject(workspace, "AliasConsumer", "extern alias lib; public class AliasUser { public void Run() { lib::Lib.Base<int>.Ping(1); } }");
        var solution = workspace.CurrentSolution.AddProjectReference(consumer, new ProjectReference(library, ["lib"]));
        var index = await AnalyzeGraphAsync(solution);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        var entry = index.Projects.Single(p => p.Name == "AliasConsumer");
        Check(entry.Relationships.Dependencies.Single().Aliases.SequenceEqual(["lib"]), "Project reference aliases discarded");
        Check(entry.Relationships.Calls.Single().TargetId is { } id && entry.Relationships.Targets[id].Resolution == TargetResolution.Indexed, "Aliased method call not linked");
    }

    private static async Task DependencyFailuresAsync()
    {
        using var workspace = new AdhocWorkspace();
        var library = GraphProject(workspace, "Library", LibrarySource + "\npublic class Broken : MissingType { }");
        var consumer = GraphProject(workspace, "Consumer", "public class Use { public void Run() { Lib.Base<int>.Ping(1); } }", [library]);
        var index = NewIndex();
        index.Projects.Add(await new CompilationAnalyzer(TextWriter.Null).AnalyzeAsync(workspace.CurrentSolution.GetProject(consumer)!, index));
        RelationshipLinker.Resolve(index);
        var graph = index.Projects.Single().Relationships;
        Check(graph.Dependencies.Single().Resolution == DependencyResolution.MissingProject && graph.HasUnresolvedRelationships, "Not-indexed dependency project hidden");
        index.Projects.Add(await new CompilationAnalyzer(TextWriter.Null).AnalyzeAsync(workspace.CurrentSolution.GetProject(library)!, index));
        RelationshipLinker.Resolve(index);
        Check(graph.Dependencies.Single().Resolution == DependencyResolution.ProjectFailed && index.HasCompletenessIssues, "Dependency compiler errors hidden after relinking");
        Check(graph.Targets[graph.Calls.Single().TargetId].Resolution == TargetResolution.Indexed, "Valid best-effort definition from erroneous compilation lost");
    }

    private static async Task GraphIntegrationAsync()
    {
        var path = Path.Combine(Root, "tests", "Fixtures", "Graph", "Graph.slnx");
        using var loader = new SolutionLoader(Console.Out);
        var solution = await loader.LoadAsync(path);
        var index = await AnalyzeGraphAsync(solution);
        index.WorkspaceIssues.AddRange(loader.Issues);
        Check(!index.HasCompletenessIssues, GraphProblems(index));
        Check(index.Projects.Count == 4, "Two projects with two targets each expected");
        var callers = index.Projects.Where(p => p.Name.StartsWith("Consumer", StringComparison.Ordinal)).ToArray();
        Check(callers.Length == 2, "Two caller target contexts expected");
        foreach (var consumer in callers)
        {
            var dependency = consumer.Relationships.Dependencies.Single();
            var library = index.Projects.Single(p => p.Id == dependency.TargetProjectId);
            Check(library.TargetFramework == consumer.TargetFramework, "Project dependency linked to the wrong target framework");
            var calls = consumer.Relationships.Calls.Select(c => consumer.Relationships.Targets[c.TargetId]).Where(t => t.Name == "Echo").ToArray();
            Check(calls.Length == 1 && calls[0].ProjectId == library.Id && library.Symbols.Any(s => s.Id == calls[0].SymbolId), "Call must link to actual referenced target, not assembly-name match");
        }
        Check(callers[0].Relationships.References.Select(r => r.SiteId).Order()
            .SequenceEqual(callers[1].Relationships.References.Select(r => r.SiteId).Order()), "Physical reference sites duplicated across target contexts");
        Check(callers.SelectMany(p => p.Relationships.Calls.Select(c => p.Relationships.Targets[c.TargetId])).Where(t => t.Name == "Echo")
            .Select(t => t.Signature).Distinct().Count() == 2, "Different target semantics collapsed");
    }

    private static ProjectId GraphProject(AdhocWorkspace workspace, string name, string source,
        ProjectId[]? dependencies = null, string? root = null)
    {
        var id = ProjectId.CreateNewId();
        var solution = workspace.CurrentSolution.AddProject(ProjectInfo.Create(id, VersionStamp.Create(), name, name,
            LanguageNames.CSharp, filePath: Path.Combine(root ?? Root, name + ".csproj"),
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview), metadataReferences: References,
            projectReferences: (dependencies ?? []).Select(d => new ProjectReference(d))));
        solution = solution.AddDocument(DocumentId.CreateNewId(id), name + ".cs", SourceText.From(source, Encoding.UTF8),
            filePath: Path.Combine(root ?? Root, name + ".cs"));
        Check(workspace.TryApplyChanges(solution), "Could not build in-memory test solution");
        return id;
    }

    private static async Task<RepositoryIndex> AnalyzeGraphAsync(Solution solution, string? root = null)
    {
        var index = NewIndex(root);
        // Consumers first deliberately exercise deferred linking to not-yet-extracted definitions.
        foreach (var project in solution.Projects.Reverse())
            index.Projects.Add(await new CompilationAnalyzer(TextWriter.Null).AnalyzeAsync(project, index));
        RelationshipLinker.Resolve(index);
        return index;
    }

    private static string GraphProblems(RepositoryIndex index) => string.Join("; ", index.Projects.Select(p =>
        $"{p.Name}:{p.Status}:{p.Failure} [{string.Join(", ", p.Relationships.Targets.Values.Where(t => t.Resolution is TargetResolution.Unresolved or TargetResolution.PendingProject).Select(t => t.Name + ":" + t.Reason))}]"));
}
