using System.Globalization;
using RepositoryAnalyzer.Models;

namespace RepositoryAnalyzer.Storage;

// Lazy table projections: no serialized copy of the complete index, no source text.
internal sealed record SqliteTableRows(string Table, string Columns, IEnumerable<object?[]> Rows);

internal static class SqliteIndexRows
{
    internal static IEnumerable<SqliteTableRows> Tables(RepositoryIndex index)
    {
        yield return new("repository_metadata", "id,solution_path,source_root,created_at_utc,analysis_elapsed_ticks,peak_working_set_bytes,has_completeness_issues,storage_completed",
            [new object?[] { 1, index.SolutionPath, index.SourceRoot, index.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture), index.Elapsed.Ticks, index.PeakWorkingSetBytes, index.HasCompletenessIssues, 1 }]);
        yield return new("projects", "id,context_key,name,path,language,assembly_name,target_framework,status,failure,document_count,project_reference_count,syntax_tree_count,metadata_reference_count,error_count,warning_count,excluded_generated_tree_count",
            index.Projects.Select(p => new object?[] { p.Id, p.ContextKey, p.Name, p.Path, p.Language, p.AssemblyName, p.TargetFramework, p.Status.ToString(), p.Failure, p.DocumentCount, p.ProjectReferenceCount, p.SyntaxTreeCount, p.MetadataReferenceCount, p.ErrorCount, p.WarningCount, p.ExcludedGeneratedTreeCount }));
        yield return new("project_defines", "project_id,ordinal,value", index.Projects.SelectMany(p => p.PreprocessorSymbols.Select((s, i) => new object?[] { p.Id, i, s })));
        yield return new("files", "id,path,content_checksum,encoding_name", index.Files.Values.Select(f => new object?[] { f.Id, f.Path, f.ContentChecksum, f.EncodingName }));
        yield return new("declarations", "id,file_id,span_start,span_length,start_line,start_column,end_line,end_column", index.Declarations.Values.Select(d => new object?[] { d.Id, d.FileId, d.SpanStart, d.SpanLength, d.StartLine, d.StartColumn, d.EndLine, d.EndColumn }));
        yield return new("symbols", "id,definition_key,project_id,name,qualified_name,signature,kind,detail_kind,documentation_id,namespace,containing_type,accessibility", index.Projects.SelectMany(p => p.Symbols.Select(s => new object?[] { s.Id, s.DefinitionKey, s.ProjectId, s.Name, s.QualifiedName, s.Signature, s.Kind.ToString(), s.DetailKind, s.DocumentationId, s.Namespace, s.ContainingType, s.Accessibility })));
        yield return new("symbol_declarations", "symbol_id,ordinal,declaration_id", index.Projects.SelectMany(p => p.Symbols.SelectMany(s => s.DeclarationIds.Select((d, i) => new object?[] { s.Id, i, d }))));
        yield return new("reference_sites", "id,file_id,span_start,span_length,start_line,start_column,end_line,end_column", index.ReferenceSites.Values.Select(s => new object?[] { s.Id, s.FileId, s.SpanStart, s.SpanLength, s.StartLine, s.StartColumn, s.EndLine, s.EndColumn }));
        yield return new("project_dependencies", "id,source_project_id,target_context_key,target_project_id,target_name,target_path,embed_interop_types,resolution", index.Projects.SelectMany(p => p.Relationships.Dependencies.Select(d => new object?[] { d.Id, d.SourceProjectId, d.TargetContextKey, d.TargetProjectId, d.TargetName, d.TargetPath, d.EmbedInteropTypes, d.Resolution.ToString() })));
        yield return new("dependency_aliases", "dependency_id,ordinal,value", index.Projects.SelectMany(p => p.Relationships.Dependencies.SelectMany(d => d.Aliases.Select((a, i) => new object?[] { d.Id, i, a }))));
        yield return new("symbol_targets", "id,owner_project_id,definition_key,name,signature,symbol_kind,documentation_id,assembly_identity,project_context_key,project_id,symbol_id,resolution,reason,has_binding_error", index.Projects.SelectMany(p => p.Relationships.Targets.Values.Select(t => new object?[] { t.Id, p.Id, t.DefinitionKey, t.Name, t.Signature, t.SymbolKind, t.DocumentationId, t.AssemblyIdentity, t.ProjectContextKey, t.ProjectId, t.SymbolId, t.Resolution.ToString(), t.Reason, t.HasBindingError })));
        yield return new("target_candidates", "owner_project_id,target_id,ordinal,candidate_id", index.Projects.SelectMany(p => p.Relationships.Targets.Values.SelectMany(t => t.CandidateTargetIds.Select((c, i) => new object?[] { p.Id, t.Id, i, c }))));
        yield return new("symbol_references", "id,project_id,source_target_id,target_id,site_id", index.Projects.SelectMany(p => p.Relationships.References.Select(r => new object?[] { r.Id, r.ProjectId, r.SourceTargetId, r.TargetId, r.SiteId })));
        yield return new("calls", "id,project_id,caller_target_id,target_id,site_id,kind,dispatch,is_implicit", index.Projects.SelectMany(p => p.Relationships.Calls.Select(c => new object?[] { c.Id, c.ProjectId, c.CallerTargetId, c.TargetId, c.SiteId, c.Kind.ToString(), c.Dispatch.ToString(), c.IsImplicit })));
        yield return new("inheritance", "id,project_id,source_target_id,target_id,site_id,kind", index.Projects.SelectMany(p => p.Relationships.Inheritance.Select(r => new object?[] { r.Id, r.ProjectId, r.SourceTargetId, r.TargetId, r.SiteId, r.Kind.ToString() })));
        yield return new("workspace_issues", "ordinal,kind,message", index.WorkspaceIssues.Select((w, i) => new object?[] { i, w.Kind, w.Message }));
    }
}
