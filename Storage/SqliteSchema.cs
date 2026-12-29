using Microsoft.Data.Sqlite;

namespace RepositoryAnalyzer.Storage;

internal static class SqliteSchema
{
    internal const int ApplicationId = 0x52414958; // RAIX
    internal const int Version = 2;

    internal static int ReadVersion(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    internal static void Upgrade(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (ReadVersion(connection, transaction) != 1) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            ALTER TABLE files ADD COLUMN encoding_name TEXT;
            ALTER TABLE symbol_targets ADD COLUMN has_binding_error INTEGER NOT NULL DEFAULT 0 CHECK(has_binding_error IN(0,1));
            """;
        command.ExecuteNonQuery();
    }

    internal static bool Validate(SqliteConnection connection, SqliteTransaction? transaction, bool allowEmpty)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA application_id;";
        var application = Convert.ToInt32(command.ExecuteScalar());
        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(command.ExecuteScalar());
        if (allowEmpty && application == 0 && version == 0)
        {
            command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*';";
            if (Convert.ToInt64(command.ExecuteScalar()) == 0) return false;
        }
        if (application != ApplicationId)
            throw new InvalidDataException("The database is not a RepositoryAnalyzer index; it will not be overwritten.");
        if (version is < 1 or > Version)
            throw new InvalidDataException($"Unsupported RepositoryAnalyzer schema version {version}; expected {Version}. No migration was performed.");
        return true;
    }

    internal const string Create = """
        CREATE TABLE IF NOT EXISTS repository_metadata (
            id INTEGER PRIMARY KEY CHECK(id=1), solution_path TEXT NOT NULL, source_root TEXT NOT NULL,
            created_at_utc TEXT NOT NULL, analysis_elapsed_ticks INTEGER NOT NULL,
            peak_working_set_bytes INTEGER NOT NULL, has_completeness_issues INTEGER NOT NULL CHECK(has_completeness_issues IN(0,1)),
            storage_completed INTEGER NOT NULL CHECK(storage_completed=1));
        CREATE TABLE IF NOT EXISTS projects (
            id TEXT PRIMARY KEY NOT NULL, context_key TEXT NOT NULL, name TEXT NOT NULL, path TEXT NOT NULL,
            language TEXT NOT NULL, assembly_name TEXT, target_framework TEXT, status TEXT NOT NULL, failure TEXT,
            document_count INTEGER NOT NULL, project_reference_count INTEGER NOT NULL, syntax_tree_count INTEGER NOT NULL,
            metadata_reference_count INTEGER NOT NULL, error_count INTEGER NOT NULL, warning_count INTEGER NOT NULL,
            excluded_generated_tree_count INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS project_defines (
            project_id TEXT NOT NULL REFERENCES projects(id), ordinal INTEGER NOT NULL, value TEXT NOT NULL,
            PRIMARY KEY(project_id,ordinal));
        CREATE TABLE IF NOT EXISTS files (
            id TEXT PRIMARY KEY NOT NULL, path TEXT NOT NULL, content_checksum TEXT NOT NULL, encoding_name TEXT);
        CREATE TABLE IF NOT EXISTS declarations (
            id TEXT PRIMARY KEY NOT NULL, file_id TEXT NOT NULL REFERENCES files(id),
            span_start INTEGER NOT NULL CHECK(span_start>=0), span_length INTEGER NOT NULL CHECK(span_length>=0),
            start_line INTEGER NOT NULL CHECK(start_line>=1), start_column INTEGER NOT NULL CHECK(start_column>=1),
            end_line INTEGER NOT NULL, end_column INTEGER NOT NULL,
            CHECK(end_line>start_line OR (end_line=start_line AND end_column>=start_column)));
        CREATE TABLE IF NOT EXISTS symbols (
            id TEXT PRIMARY KEY NOT NULL, definition_key TEXT NOT NULL, project_id TEXT NOT NULL REFERENCES projects(id),
            name TEXT NOT NULL, qualified_name TEXT NOT NULL, signature TEXT NOT NULL, kind TEXT NOT NULL,
            detail_kind TEXT NOT NULL, documentation_id TEXT, namespace TEXT NOT NULL, containing_type TEXT,
            accessibility TEXT NOT NULL, UNIQUE(id,project_id));
        CREATE TABLE IF NOT EXISTS symbol_declarations (
            symbol_id TEXT NOT NULL REFERENCES symbols(id), ordinal INTEGER NOT NULL,
            declaration_id TEXT NOT NULL REFERENCES declarations(id), PRIMARY KEY(symbol_id,ordinal), UNIQUE(symbol_id,declaration_id));
        CREATE TABLE IF NOT EXISTS reference_sites (
            id TEXT PRIMARY KEY NOT NULL, file_id TEXT NOT NULL REFERENCES files(id),
            span_start INTEGER NOT NULL CHECK(span_start>=0), span_length INTEGER NOT NULL CHECK(span_length>=0),
            start_line INTEGER NOT NULL CHECK(start_line>=1), start_column INTEGER NOT NULL CHECK(start_column>=1),
            end_line INTEGER NOT NULL, end_column INTEGER NOT NULL,
            CHECK(end_line>start_line OR (end_line=start_line AND end_column>=start_column)));
        CREATE TABLE IF NOT EXISTS project_dependencies (
            id TEXT PRIMARY KEY NOT NULL, source_project_id TEXT NOT NULL REFERENCES projects(id), target_context_key TEXT,
            target_project_id TEXT REFERENCES projects(id), target_name TEXT, target_path TEXT,
            embed_interop_types INTEGER NOT NULL CHECK(embed_interop_types IN(0,1)), resolution TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS dependency_aliases (
            dependency_id TEXT NOT NULL REFERENCES project_dependencies(id), ordinal INTEGER NOT NULL, value TEXT NOT NULL,
            PRIMARY KEY(dependency_id,ordinal));
        CREATE TABLE IF NOT EXISTS symbol_targets (
            id TEXT PRIMARY KEY NOT NULL, owner_project_id TEXT NOT NULL REFERENCES projects(id), definition_key TEXT NOT NULL,
            name TEXT NOT NULL, signature TEXT NOT NULL, symbol_kind TEXT NOT NULL, documentation_id TEXT, assembly_identity TEXT,
            project_context_key TEXT, project_id TEXT REFERENCES projects(id), symbol_id TEXT,
            resolution TEXT NOT NULL, reason TEXT, has_binding_error INTEGER NOT NULL DEFAULT 0 CHECK(has_binding_error IN(0,1)), UNIQUE(id,owner_project_id),
            FOREIGN KEY(symbol_id,project_id) REFERENCES symbols(id,project_id),
            CHECK(symbol_id IS NULL OR project_id IS NOT NULL),
            CHECK((resolution='Indexed')=(symbol_id IS NOT NULL)));
        CREATE TABLE IF NOT EXISTS target_candidates (
            owner_project_id TEXT NOT NULL, target_id TEXT NOT NULL, ordinal INTEGER NOT NULL, candidate_id TEXT NOT NULL,
            PRIMARY KEY(target_id,ordinal), UNIQUE(target_id,candidate_id),
            FOREIGN KEY(target_id,owner_project_id) REFERENCES symbol_targets(id,owner_project_id),
            FOREIGN KEY(candidate_id,owner_project_id) REFERENCES symbol_targets(id,owner_project_id));
        CREATE TABLE IF NOT EXISTS symbol_references (
            id TEXT PRIMARY KEY NOT NULL, project_id TEXT NOT NULL REFERENCES projects(id), source_target_id TEXT,
            target_id TEXT NOT NULL, site_id TEXT NOT NULL REFERENCES reference_sites(id),
            FOREIGN KEY(source_target_id,project_id) REFERENCES symbol_targets(id,owner_project_id),
            FOREIGN KEY(target_id,project_id) REFERENCES symbol_targets(id,owner_project_id));
        CREATE TABLE IF NOT EXISTS calls (
            id TEXT PRIMARY KEY NOT NULL, project_id TEXT NOT NULL REFERENCES projects(id), caller_target_id TEXT,
            target_id TEXT NOT NULL, site_id TEXT NOT NULL REFERENCES reference_sites(id), kind TEXT NOT NULL,
            dispatch TEXT NOT NULL, is_implicit INTEGER NOT NULL CHECK(is_implicit IN(0,1)),
            FOREIGN KEY(caller_target_id,project_id) REFERENCES symbol_targets(id,owner_project_id),
            FOREIGN KEY(target_id,project_id) REFERENCES symbol_targets(id,owner_project_id));
        CREATE TABLE IF NOT EXISTS inheritance (
            id TEXT PRIMARY KEY NOT NULL, project_id TEXT NOT NULL REFERENCES projects(id), source_target_id TEXT NOT NULL,
            target_id TEXT NOT NULL, site_id TEXT NOT NULL REFERENCES reference_sites(id), kind TEXT NOT NULL,
            FOREIGN KEY(source_target_id,project_id) REFERENCES symbol_targets(id,owner_project_id),
            FOREIGN KEY(target_id,project_id) REFERENCES symbol_targets(id,owner_project_id));
        CREATE TABLE IF NOT EXISTS workspace_issues (
            ordinal INTEGER PRIMARY KEY, kind TEXT NOT NULL, message TEXT NOT NULL);

        CREATE INDEX IF NOT EXISTS ix_symbols_lookup ON symbols(project_id,definition_key);
        CREATE INDEX IF NOT EXISTS ix_symbols_documentation ON symbols(documentation_id);
        CREATE INDEX IF NOT EXISTS ix_declarations_file ON declarations(file_id,span_start);
        CREATE INDEX IF NOT EXISTS ix_symbol_declarations_location ON symbol_declarations(declaration_id);
        CREATE INDEX IF NOT EXISTS ix_sites_file ON reference_sites(file_id,span_start);
        CREATE INDEX IF NOT EXISTS ix_dependencies_target ON project_dependencies(target_project_id);
        CREATE INDEX IF NOT EXISTS ix_targets_symbol ON symbol_targets(symbol_id);
        CREATE INDEX IF NOT EXISTS ix_targets_lookup ON symbol_targets(project_id,definition_key);
        CREATE INDEX IF NOT EXISTS ix_candidates_candidate ON target_candidates(candidate_id);
        CREATE INDEX IF NOT EXISTS ix_references_target ON symbol_references(target_id,project_id);
        CREATE INDEX IF NOT EXISTS ix_references_source ON symbol_references(source_target_id,project_id);
        CREATE INDEX IF NOT EXISTS ix_calls_target ON calls(target_id,project_id);
        CREATE INDEX IF NOT EXISTS ix_calls_caller ON calls(caller_target_id,project_id);
        CREATE INDEX IF NOT EXISTS ix_inheritance_target ON inheritance(target_id,kind);
        CREATE INDEX IF NOT EXISTS ix_inheritance_source ON inheritance(source_target_id,kind);

        CREATE VIRTUAL TABLE IF NOT EXISTS symbol_fts USING fts5(
            name, qualified_name, signature, namespace, containing_type,
            content='symbols', content_rowid='rowid', tokenize='unicode61', prefix='2 3 4');
        """;

    // External-content FTS is rebuilt after replacement, within the same transaction.
    // It is intentionally not maintained by per-row triggers during bulk import.
    internal const string Clear = """
        DELETE FROM calls;
        DELETE FROM symbol_references;
        DELETE FROM inheritance;
        DELETE FROM target_candidates;
        DELETE FROM symbol_targets;
        DELETE FROM dependency_aliases;
        DELETE FROM project_dependencies;
        DELETE FROM symbol_declarations;
        DELETE FROM symbols;
        DELETE FROM project_defines;
        DELETE FROM projects;
        DELETE FROM declarations;
        DELETE FROM reference_sites;
        DELETE FROM files;
        DELETE FROM workspace_issues;
        DELETE FROM repository_metadata;
        """;
}
