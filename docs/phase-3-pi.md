# Phase 3 – Pi über lokalen MCP-Server

## Ausgangsstand und Entscheidungen

Vor Beginn wurden Dateien, Projektkonfiguration, Tests und `AGENTS.md` gelesen. Git meldet weiterhin „not a git repository“; ein Commit-Vergleich war nicht möglich. Baseline `dotnet build -m:1`: 0 Fehler/0 Warnungen. Alle bisherigen 28 Tests ohne MSBuild bestanden vor den Änderungen. Pi 1.5.2 ist lokal verfügbar und unterstützt `pi mcp`.

Der Git-/Datei-Hash-Schritt wird auf ausdrücklichen Benutzerwunsch übersprungen; der Roadmap-Punkt in `AGENTS.md` ist entsprechend markiert. Bestehende Inhaltsprüfsummen für Identitäten werden erhalten, aber nicht um eine Aktualitätsprüfung erweitert.

Der MCP-Host läuft als `serve`-Modus derselben .NET-Anwendung. Er verwendet SQLite-Abfragen und erstellt keine Compilation. Neuindexierungen laufen als eigener Analyzer-Prozess im Modus `reindex-worker`; dadurch bleibt der Abfragedienst vom MSBuild-Lebenszyklus getrennt. Es gibt keine HTTP-Schnittstelle und keine neue Modell-/Cloud-Anbindung.

Neu hinzugekommen sind das offizielle Paket `ModelContextProtocol` 2.5.0 und `Microsoft.Extensions.Hosting` 10.0.16. Alle bestehenden Paketversionen wurden beibehalten. Das SQLite-Schema bleibt Version 1; eine Migration ist nicht nötig.

## Dateien

- `Integration/McpOptions.cs`, `McpServerRunner.cs`, `RepositoryTools.cs`: feste Serverkonfiguration, stdio-Host und genau neun MCP-Werkzeuge mit Annotationen, Beschreibungen, JSON-Ergebnissen und Fehlergrenzen.
- `Integration/RepositoryQueries.cs`, `QueryModels.cs`: Snapshot-konsistente SQL-Abfragen, Pagination, Definitionen mit partiellen Deklarationen und Vererbung, Referenzen, statische Aufrufe, Projektkanten, Status und kataloggebundene Quelltextausschnitte.
- `Integration/ReindexService.cs`, `IndexWorker.cs`: asynchroner Job, Datenbanksperre, getrennte Prozesse, Steuerpipe, strukturierter Fortschritt/Abschluss, Verifikation des gespeicherten Snapshots und Aufräumen beim Serverende.
- `Analysis/AnalysisRunResult.cs`, `AnalysisRunner.cs`: ausdrückliches Ergebnis mit `SnapshotCommitted` und Snapshot-Erstellzeit; die bisherige CLI behält ihre numerischen Exitcodes. Fortschrittsmeldungen sind optional.
- `Program.cs`: Dispatch von `serve`/`reindex-worker`, Erhalt des bisherigen Analyseaufrufs und MSBuild-Registrierung ausschließlich vor Analyse/Worker.
- `Storage/SqliteIndexReader.cs`: interne Wiederverwendung des gleichen Schema-/Metadata-Readers innerhalb konsistenter SQL-Lesetransaktionen.
- `RepositoryAnalyzer.csproj`: die beiden neuen Pakete.
- `tests/RepositoryAnalyzer.Tests/IntegrationTests.cs`, `TestSuite.cs`, `tests/Fixtures/Broken/`: sieben neue Tests ohne MSBuild und vier weitere Prozess-/MCP-Integrationstests; bestehende Tests bleiben erhalten.
- `scripts/Register-PiRepository.ps1`, `examples/pi/`, `README.md`: projektlokale Registrierung, Vorlage und Agent-/Bedienhinweise. Keine produktive Solution wird fest codiert.

## Werkzeugvertrag und Jobs

Die sieben Abfragewerkzeuge sind `search_symbols`, `get_definition`, `find_references`, `get_callers`, `get_callees`, `get_dependencies` und `read_source`. Hinzu kommen `reindex_repository` und `get_index_status`. Der Status liefert einen paginierten Projekt-/Target-Katalog; so kann Pi passende IDs auswählen.

Abfragen liefern Snapshot-Erstellzeit und Vollständigkeitszustand. Optionales Festhalten an einer Snapshot-ID verhindert stilles Mischen paginierter Ergebnisse nach einer Neuindexierung. Der Wert basiert auf dem bestehenden UTC-Erstellzeitpunkt und benötigt keine Git-/Hash-Erfassung. `read_source` liest ausdrücklich aktuelle Dateien und prüft sie nicht gegen den indexierten Inhalt. Freie Pfade oder Shellkommandos werden nicht als Werkzeugargumente akzeptiert.

Pro Datenbank ist ein Job aktiv; wiederholte Starts derselben Serverinstanz liefern dessen ID. Eine gehaltene Dateisperre verhindert weitere Starts anderer Serverinstanzen. Der bisherige SQLite-Snapshot bleibt bis zum Commit verfügbar. Der Job benutzt für seinen Abschluss nicht nur den Exitcode: strukturierter Commit-Bericht, Exitcode und gespeicherter Erstellzeitpunkt werden geprüft.

`completed` steht für einen bestätigten neuen Snapshot ohne gemeldete Vollständigkeitsprobleme, `completed_with_issues` für einen bestätigten Snapshot mit Diagnosen. `failed` bedeutet, dass kein neuer Snapshot bestätigt wurde. Die Tests decken ausdrücklich beide Varianten von Exitcode 1 ab: erfolgreich gespeicherte Compilerfehler und tatsächlich gescheiterte Speicherung. Der letzte Job liegt im Server-RAM; der Snapshot bleibt dauerhaft in SQLite.

Alle regulären Logs/Diagnosen gehen auf stderr. MCP-stdout wird ausschließlich vom offiziellen SDK verwendet; Worker-stdout enthält nur strukturierte JSON-Nachrichten. Lesen und Indexieren benutzen keinen Shell-String. Beim Serverende wird ein laufender Worker abgebrochen, nach einer begrenzten Wartezeit gegebenenfalls dessen Prozessbaum beendet.

## Ausgeführte Validierung

Regulärer finaler `dotnet build`: **erfolgreich, 0 Fehler, 0 Warnungen**. Restore aller Pakete war erfolgreich. Die neue absichtlich fehlerhafte Fixture wurde mit `dotnet restore tests/Fixtures/Broken/Broken.slnx -m:1` wiederhergestellt und gehört nicht zur normalen Build-Solution.

Vollständiger Testlauf:

```powershell
dotnet run --project tests/RepositoryAnalyzer.Tests --no-build --no-launch-profile -- --integration
```

Ergebnis nach den letzten Code-/Testerweiterungen: **41 Tests bestanden, 0 fehlgeschlagen** (35 ohne MSBuild, 6 mit echten Prozessen/MCP/MSBuild). Das Protokoll liegt lokal unter `artifacts/validation/mcp-tests.log`. Wegen der bekannten Named-Pipe-/Prozessbeschränkungen liefen diese Integrationstests außerhalb der Sandbox.

Zusätzlich zu den 30 vorhandenen Tests werden geprüft:

1. Alle sieben Abfragewerkzeuge über den gespeicherten Graph, Überladungen und Projektkontexte, eingehende/ausgehende Abhängigkeiten sowie Vererbung.
2. Partielle Deklarationen mit Pagination und sichtbarer Fehler bei veraltetem Snapshot; neue Abfragen sehen einen ersetzten Snapshot ohne Serverneustart.
3. Weiterverfolgung nicht separat indexierter lokaler Funktionen über `targetId`, ohne Zusammenlegen mit äußeren Callern.
4. Ausschließlich Datei-IDs aus dem Katalog, Zeilen-/Zeichenbegrenzung, Unicode-Antwortbudget und ausdrücklich aktuelle Dateiinhalte nach Änderung.
5. Fehlerhafte FTS5-Syntax, fehlende IDs, unzulässige Selektoren/Limits/Richtungen, falsche Solution-Zuordnung und Antworten über 64 KiB.
6. Fehlender Index, Vollständigkeitsprobleme, Projektkatalog/Pagination und unbekannte Job-IDs.
7. Vollständige feste Serverkonfiguration und Ablehnung freier Kommandoargumente bzw. fehlender Solutions.
8. Echter MCP-Handshake über stdio mit dem offiziellen .NET-Client, genau neun entdeckte Werkzeuge, Aufrufe aller Werkzeuge, Werkzeugfehler und erfolgreicher Neuindexierung über MCP.
9. Tatsächlicher Worker-Prozess: sofortige Job-ID, doppelter Start derselben Instanz, Sperre einer zweiten Instanz, lesbarer alter Snapshot, bestätigter neuer Snapshot und Freigabe der Sperre.
10. Tatsächlich gespeicherte absichtliche Compilerfehler werden als `completed_with_issues`, Exitcode 1, gemeldet.
11. Fehlerhafte Solution-Datei und SQLite-Triggerfehler nach FTS5-Neuaufbau werden als `failed` gemeldet. Beide erhalten den vorherigen Snapshot; ein Schreibfehler mit Exitcode 1 wird nicht mit gespeicherten Diagnoseproblemen verwechselt.

## Tatsächliche Pi-Verbindung

Pi 1.5.2 wurde mit `PI_CODING_AGENT_DIR` auf ein isoliertes Verzeichnis unter `artifacts/validation/pi-agent` gesetzt. Dort wurde der lokale Demo-Server mit `exposure=direct` registriert. Die normale globale Pi-Konfiguration und die Modell-/Providerkonfiguration wurden nicht geändert. Ein anfänglicher `pi --help`-Versuch in der Sandbox konnte Pis globale Trust-Lockdatei nicht anlegen; die eigentliche Prüfung verwendete danach die isolierte Konfiguration.

`pi mcp list --json` meldete **state `connected`**, exakt die neun vorgesehenen Werkzeuge und **`errors: []`**. Das Ergebnis liegt unter `artifacts/validation/pi-mcp-list.json`. Diese Discovery-Prüfung benötigt keinen LLM-Aufruf und sendet keine Quelltexte an einen Modellanbieter. Der MCP-Protokolltest hat zusätzlich alle Werkzeuge tatsächlich aufgerufen.

Für den regulären Einsatz führt der Entwickler das Registrierungsskript im gewünschten Pi-Arbeitsverzeichnis mit seiner Solution und Datenbank aus. Es schreibt ausschließlich den benannten Eintrag in dessen `.pi/mcp.json` und respektiert Pis normalen Project-Trust-Mechanismus. Die beigefügte JSON-Vorlage enthält Platzhalter statt lokaler Entwicklerpfade.

## Grenzen und nächste Phase

Die tatsächliche produktive Solution wurde noch nicht evaluiert. Ein vollständiger Qwen-Bugfix-Vergleich ist Teil der folgenden Qualitätsmessung, nicht dieses Integrationstests. Es gibt keine Git-/Hash-Aktualitätserkennung oder automatische Neuindexierung. Quellpositionsdaten können nach Änderungen veraltet sein, bis neu indexiert wird. Die bisherigen Grenzen des statischen Graphen bleiben erhalten.

Die Analyse baut ihren Gesamtindex weiterhin im Worker-RAM auf und schreibt anschließend in SQLite-Batches. Jobhistorie über Serverneustarts, ein eigener Abbruch-MCP-Tool und inkrementelle Indexierung sind nicht implementiert. Die Veröffentlichung des Snapshots verwendet die bestehende gemeinsame SQLite-Transaktion. Embeddings und weitere Knowledge-Builder-Funktionen bleiben nachgelagert.
