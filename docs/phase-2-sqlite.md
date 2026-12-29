# Phase 2 – SQLite-Snapshots mit FTS5

## Ausgangsstand und Umsetzung

Vor Beginn wurden die aktuellen Dateien und `AGENTS.md` gelesen. `Storage/` war leer. `git status --short` meldete weiterhin „not a git repository“; ein Commit-Vergleich war nicht möglich. Der Baseline-Build (`dotnet build -m:1`) war erfolgreich mit 0 Fehlern/0 Warnungen. Alle 19 bisherigen Tests ohne MSBuild-Integration bestanden vor den Änderungen.

Neu hinzugekommen ist `Microsoft.Data.Sqlite` 10.0.16 mit nativer SQLite-Bibliothek. Die fünf bestehenden Paketversionen und die MSBuild-Runtime-Ausschlüsse bleiben unverändert. NuGet-Restore und Builds waren ohne Warnungen erfolgreich. Der Produktivcode enthält keine fest verdrahteten Demo-Pfade.

Geänderte bzw. neue Dateien:

- `RepositoryAnalyzer.csproj`: neue SQLite-Paketreferenz.
- `AnalyzerOptions.cs` (neu), `Program.cs`: optionale CLI-Parameter `--database` und `--batch-size`, Validierung, Erhalt des bisherigen Aufrufs ohne Speicherung.
- `Analysis/AnalysisRunner.cs`: Persistenz nach dem Verknüpfen der Projektziele, Commit-Bestätigung und Speicherfehler-/Messausgabe.
- `Storage/SqliteSchema.cs` (neu): normalisierte Tabellen, Fremdschlüssel, Abfrageindizes, Schema-/Anwendungserkennung, FTS5-Schema.
- `Storage/SqliteIndexRows.cs` (neu): verzögerte Projektion sämtlicher Modellfelder auf Tabellenzeilen ohne vollständige zusätzliche Indexkopie.
- `Storage/SqliteIndexStore.cs` (neu): vorbereitete parametrisierte INSERTs, begrenzte Batches, eine Gesamttransaktion, FTS5-/Fremdschlüsselprüfung, atomarer Snapshot-Ersatz, Eingabepfadschutz.
- `Storage/SqliteIndexReader.cs`, `SqliteStorageModels.cs` (neu): lesende Metadaten-/FTS5-Abfragen, Einstellungen, Fortschritt und Messwerte.
- `tests/RepositoryAnalyzer.Tests/StorageTests.cs` (neu), `TestSuite.cs`: neun zusätzliche Speicher-Testgruppen.
- `README.md` und dieses Protokoll: Ausführung, Schema, Auflösungszustände und Grenzen.

Die gespeicherte Datenbank repräsentiert jeweils einen aktuellen vollständigen Modell-Snapshot; es gibt noch keine Historie oder inkrementelle Aktualisierung. Batches begrenzen die Projektion/Schreibarbeit im Speicher. Erst ein gemeinsamer Commit veröffentlicht Graph, Definitionen und Suchindex. Es gibt keine Teil-Commits pro Batch. Der Writer benutzt WAL, `synchronous=FULL`, aktivierte Fremdschlüssel und wiederverwendete Befehle. Schemaänderungen sind versioniert; unbekannte Datenbanken/Versionen werden abgewiesen. Die Bereitschaftsmetadaten werden erst nach dem FTS5-Neuaufbau und den Integritätsprüfungen eingefügt.

Der Suchindex ist eine FTS5-External-Content-Tabelle über Symbolmetadaten. Vollständige Quellen werden nicht in die Datenbank kopiert. Ein strukturell gültiger, semantisch unvollständiger Index darf gespeichert werden; Compiler-/Workspace-Probleme und Auflösungszustände bleiben dabei sichtbar. `storage_completed=1` bedeutet, dass die Speicherung abgeschlossen wurde; `has_completeness_issues=1` zeigt unabhängig davon Analyseprobleme an.

## Ausgeführte Tests

Regulärer Solution-Build (`dotnet build`): **erfolgreich, 0 Fehler, 0 Warnungen**. Der Test-Harness wurde mit folgendem Aufruf ausgeführt:

```powershell
dotnet run --project tests/RepositoryAnalyzer.Tests --no-build --no-launch-profile -- --integration
```

Ergebnis: **30 Tests bestanden, 0 fehlgeschlagen**, davon 28 ohne MSBuild-Integration und 2 mit MSBuildWorkspace. Die Speicher-Tests benutzen echte SQLite-Dateien und decken folgende Fälle ab:

1. Graph aus tatsächlichen Roslyn-Compilations über mehrere Projekte; Wiederöffnen, alle fachlichen Tabellenzählungen, geordnete Aliase/Defines, Nullwerte, Quellpositionen, Definitionen, Diagnosetexte und projektübergreifende Überladungslinks. Zusätzlich `integrity_check` und `foreign_key_check`.
2. Echte FTS5-Abfragen mit Unicode, Präfixen, Projektfilter und Ergebnislimit; parametrierte Abfragen und ungültige Suchsyntax. Ein neuer Snapshot entfernt alte Definitionen und Suchbegriffe.
3. 1.201 Symbolzeilen mit Batchgröße 128: zehn Symbolbatches, letzte Batch mit 49 Zeilen; korrekte Gesamtsummen und Zeichenketten mit Apostrophen. Ungültige Batchgrößen erzeugen keine Datenbank.
4. Tatsächlicher Fremdschlüsselfehler nach mehreren bereits geschriebenen Batches und Fehler durch falsche Zielprojektzuordnung. Zusätzlich ein gezielter SQLite-Triggerfehler bei der Veröffentlichung der Metadaten **nach** dem FTS5-Neuaufbau. Der alte Graph und die alten FTS-Terme bleiben jeweils erhalten.
5. Abbruch während der Symbolbatches, vorab abgebrochener Schreibversuch sowie eine Callback-Exception nach dem FTS5-Neuaufbau. Der letzte bestätigte Snapshot bleibt lesbar.
6. Fremde Datenbank mit Benutzerdaten (auch Tabellenname `sqliteUserData`), Erhalt von Anwendungskopf/Journalmodus und Ablehnung von Schema-Version 999 ohne Migration.
7. Geöffnete alte Lesetransaktion bei gleichzeitig erfolgreichem WAL-Snapshot-Ersatz: Definitionen und FTS5 bleiben für diesen Leser auf dem alten Stand; neue Leser sehen den neuen Stand.
8. Speicherung einer Compilation mit unbekannten/mehrdeutigen Aufrufen; Fehlerstatus, Fehlerzahlen, Workspace-Failure, Bindungsgründe und Kandidaten werden beibehalten.
9. CLI-Argumente einschließlich des bisherigen Aufrufs ohne DB, ungültige/mehrfache Optionen und Schutz einer vorhandenen analysierten Quelldatei vor Überschreiben.

MSBuild-Läufe wurden wegen der bekannten Named-Pipe-Beschränkung außerhalb der Sandbox ausgeführt. Die Testdatenbanken liegen in eigens erstellten Verzeichnissen unterhalb des Test-Buildverzeichnisses und werden nach den Tests entfernt; vor rekursivem Entfernen wird der Pfad auf sein erwartetes Elternverzeichnis und die erzeugte GUID geprüft.

## Vollständige CLI-Läufe und unabhängige Prüfung

Die neue Funktion wurde über die vollständige CLI ausgeführt:

```powershell
dotnet run --no-build --no-launch-profile -- tests/Fixtures/Graph/Graph.slnx --database artifacts/validation/graph-index.db --batch-size 3
```

Ergebnis: Exitcode 0, 4 Projekt-/Target-Kontexte, 231 normalisierte Datenzeilen in 83 Batches, gemeldete Schreibzeit bis Commit 0,2259448 s. Maximaler Prozess-Arbeitssatz nach Commit 152,9 MiB. Die Datei enthält 2 gemeinsame Quelldateien, 8 Deklarationen, 16 Definitionen, 22 gemeinsame Referenzstellen, 2 Projektabhängigkeiten, 34 Referenzen, 6 Aufrufe und 8 Vererbungs-/Implementierungskanten.

Die Datei wurde mit dem unabhängigen SQLite-Reader von Python 3.12.10 im Nur-Lese-Modus geöffnet. Ergebnis: `integrity_check=ok`, keine Fremdschlüsselverletzungen, Schema-Version 1, Vollständigkeitsflag 0. Die FTS5-Abfrage `name:Echo` liefert die vier erwarteten Interface-/Klassenmethoden: je zwei für .NET 8 mit `int` und .NET 10 mit `long`. Dateigröße nach geschlossenem Writer: 327.680 Bytes.

Anschließend wurde die bekannte Demo-Solution mit `--database artifacts/validation/demo-index.db --batch-size 500` analysiert und gespeichert. Es wurden keine Demo-Quellen oder Paketversionen bearbeitet; MSBuild-Auswertung kann weiterhin Build-Artefakte erzeugen.

| Messgröße | Ergebnis |
| --- | ---: |
| Projektinstanzen / fehlgeschlagene Projekte | 7 / 0 |
| Compilerfehler / Compilerwarnungen | 0 / 1 |
| Workspace-Failures | 16 |
| Gespeicherte Definitionen | 1.518 |
| Projektabhängigkeiten | 4 |
| Referenzen / Aufrufe / Vererbungs-/Implementierungskanten | 28.912 / 5.355 / 532 |
| Zielbeschreibungen / gemeinsame Referenzstellen | 8.289 / 14.604 |
| Unaufgelöste / ausstehende Graphziele | 0 / 0 |
| Gespeicherte fachliche Datenzeilen einschließlich Metadaten | 62.657 |
| Batches bei Batchgröße 500 | 135 |
| Analysedauer | 15,2318803 s |
| Schreibzeit bis Commit | 2,7300821 s |
| Maximaler Prozess-Arbeitssatz nach Commit | 337,5 MiB |
| Dateigröße nach geschlossenem Writer | 43.581.440 Bytes |

Auch diese Datenbank wurde unabhängig mit Python/SQLite geprüft: `integrity_check=ok`, keine Fremdschlüsselverletzungen, Tabellenzählungen wie erwartet und 1.518 Treffer für die FTS5-Abfrage `RSql4Net`. `storage_completed=1` und `has_completeness_issues=1`: Speicherung erfolgreich, Analyse wegen der bekannten Workspace-Sicherheitsmeldungen weiterhin unvollständig. Die CLI liefert entsprechend weiterhin Exitcode 1. Alle 16 Meldungen, 0 Compilerfehler und 1 Compilerwarnung sind im Datenmodell bzw. den gespeicherten Diagnosezahlen erhalten. Sicherheitsprüfungen wurden nicht deaktiviert.

Zusätzlich wurden ungültige Batchgröße und fehlende Solution über die tatsächliche CLI geprüft: jeweils erwartete Fehlermeldung und Exitcode 2. Die Messwerte stammen von einzelnen lokalen Läufen, nicht von einem Benchmark.

## Grenzen und nächster Schritt

Die Gesamtextraktion hält weiterhin den gesamten RepositoryIndex im RAM. Die Persistenz arbeitet danach in begrenzten Zeilenbatches und erzeugt keine zweite vollständige serialisierte Kopie. Echtes projektweises Streaming mit Freigabe bereits gespeicherter Modellteile sowie eine inkrementelle Aktualisierung sind noch nicht implementiert. Die produktive Ziel-Solution wurde nicht gemessen.

Die Speicherung enthält die bisherigen Roslyn-Inhaltsprüfsummen, ergänzt aber noch keinen Git-Commit oder eine Erkennung veralteter Snapshots. Das ist der nächste noch offene Teil von Phase 2. FTS5 durchsucht Definitionen und Signaturen; Dokumentationsvolltexte/Embeddings und Pi-Abfragetools folgen später. Schema-Version 1 wird bei Abweichungen abgewiesen; eine Migrationsstrategie ist vor künftigen Schemaänderungen erforderlich.

Die erzeugten Validierungsdatenbanken liegen unter `artifacts/validation/`; sie sind lokale Laufartefakte. Die README beschreibt den regulären Aufruf mit frei wählbarem Solution- und Datenbankpfad.
