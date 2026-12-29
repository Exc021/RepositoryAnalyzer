# Korrekturen zur RepositoryAnalyzer-Gesamtprüfung

Die fünf bestätigten Fehler aus [RepositoryAnalyzer-Review.md](RepositoryAnalyzer-Review.md) wurden korrigiert. Vorhandene Implementierung und Paketversionen wurden beibehalten; der übersprungene Git-/Datei-Hash-Schritt bleibt unverändert offen. `git status --short` ist weiterhin nicht verfügbar, weil das Arbeitsverzeichnis kein Git-Repository ist. Der Baseline-Build war erfolgreich.

## Umsetzung und Regressionen

| Review-Befund | Korrektur | Überprüfung |
| --- | --- | --- |
| Doppelte Methodensignaturen verhindern Speicherung | `SymbolExtractor` unterscheidet nur kollidierende Symbol-IDs über ihre Deklarationen. Gültige Definitionen behalten ihre bisherigen logischen IDs. Mehrdeutige Bindungsschlüssel und Kandidaten bleiben erhalten; kein Ziel wird willkürlich ausgewählt. | Fehlerhaftes und gesundes Projekt gemeinsam in SQLite speichern, beide Deklarationen über MCP abrufen, Integrität und Kandidaten prüfen; neue Roslyn-Sitzung und verschobene Wurzel liefern gleiche IDs. |
| Primary-Constructor-Basisaufrufe fehlen | `RelationshipExtractor` berücksichtigt Operationen von Primary Constructors und Basisinitialisierern. Der Caller wird dem Konstruktor statt dem Typ zugeordnet. | Klassen und Records, Aufrufe innerhalb von Basisargumenten, normaler Konstruktor als Vergleich; exakte Kantenanzahl und eingehende MCP-Abfrage. |
| Doppelte Referenzen für explizite Aufrufe | Benannte Aufrufe erhalten eine Referenz am Namen aus derselben gebundenen Operation wie die Aufrufkante. Syntaxreferenzen desselben Aufrufs entfallen. Unaufgelöste benannte Aufrufe verwenden dieselbe Kandidatenreferenz. | Exakte MCP-Referenz-/Aufrufzahlen für einfache, qualifizierte, bedingte, generische, verschachtelte und Extension-Aufrufe einschließlich C#-Extension-Block; Methodengruppe, Operator und Konvertierung bleiben erhalten. Referenzen sind auch über die `targetId` der Aufrufkante erreichbar. |
| `read_source` beschädigt Windows-1252 | `SourceFileEntry` erhält Roslyns Kodierung; Dateivarianten berücksichtigen sie. SQLite speichert sie, der Quellzugriff verwendet sie mit BOM-Erkennung und unterstützt Codepages. Ungültige Dekodierung liefert einen erklärenden Fehler mit Neuindexierungshinweis. | UTF-8 ohne BOM, Windows-1252, UTF-16 in beiden Byte-Reihenfolgen, BOM nach Kodierungswechsel; tatsächliches SDK-Projekt mit `CodePage=1252` über MSBuildWorkspace, SQLite und MCP. |
| Linker verliert Bindungsfehler | `SymbolTarget.HasBindingError` trennt erkannte Compiler-/Mehrdeutigkeitsfehler von nachträglich verknüpfbaren Projektzielen. Linker erhält diese Fehler als `Unresolved`. Kennzeichen wird gespeichert und in MCP-Zielen ausgegeben. | Fehlerhafte Basistypen und Rückgabetypen vor/nach wiederholtem Verknüpfen, SQLite-Zustand und MCP-Vererbungskante. Der bestehende Test für zunächst fehlende und später hinzugefügte Projekte bleibt erfolgreich. |

Neue Regressionen stehen in `tests/RepositoryAnalyzer.Tests/ReviewRegressionTests.cs`; die bestehende Suite bindet sie über `TestSuite.cs` ein. Die neue Fixture `tests/Fixtures/Encoding` besitzt eine absichtlich Windows-1252-kodierte Datei `Encoded.cs.txt` ohne BOM und einen expliziten Compile-Eintrag. Der normale Analyzer-Build schließt diese Testquellen aus.

## SQLite-Kompatibilität

Schema-Version 2 ergänzt `files.encoding_name` und `symbol_targets.has_binding_error`. Reader und MCP akzeptieren Version 1 weiterhin ohne Schreibzugriff. Erst die nächste Speicherung migriert das Schema innerhalb derselben Transaktion wie den neuen Snapshot. Die Version wird mit dem erfolgreichen Snapshot veröffentlicht. Ein injizierter später Schreibfehler bestätigt den Rollback von Schema, Daten und FTS; nicht unterstützte Versionen und fremde Datenbanken werden weiterhin abgewiesen.

Alte Indizes enthalten keine Information über die ursprüngliche Kodierung. Für sie gilt UTF-8 mit BOM-Erkennung. Bei anderen Kodierungen ist eine Neuindexierung über `reindex_repository` erforderlich. Antworten kennzeichnen diese Herkunft über `encodingSource`; aktuelle Dateiinhalte werden weiterhin nicht gegen den Snapshot geprüft. Auch die neuen Analyseergebnisse werden erst nach ausdrücklicher Neuindexierung in bestehenden Indizes sichtbar.

## Ausgeführte Validierung

```powershell
dotnet restore tests/Fixtures/Encoding/Encoding.slnx
dotnet build
dotnet run --project tests/RepositoryAnalyzer.Tests --no-build --no-launch-profile -- --integration
```

Der reguläre Abschluss-Build war erfolgreich mit **0 Fehlern und 0 Warnungen**. Die vollständige Suite umfasst **48 Tests: 41 ohne MSBuild-Integration und 7 mit MSBuild/MCP/Worker-Prozessen**. Alle 48 Tests bestanden, keiner schlug fehl. Gegenüber dem Review kamen sieben Testgruppen hinzu. Die erwarteten Compiler-/Schreibfehler der Negativtests sind Testeingaben und keine fehlgeschlagenen Tests.

Protokolle: `artifacts/validation/review-fixes-build.log` und `artifacts/validation/review-fixes-tests.log`. Die vollständige Suite wurde wegen der lokalen MSBuild-Prozesskommunikation außerhalb der Sandbox ausgeführt. Die produktive Ziel-Solution wurde dabei nicht analysiert; ihre Größen-/Laufzeitbewertung bleibt offen.

Weitere angepasste Dateien sind `Models/RepositoryIndex.cs`, `Models/Relationships.cs`, `Analysis/RelationshipLinker.cs`, `Extraction/SymbolExtractor.cs`, `Extraction/RelationshipExtractor.cs`, `Storage/SqliteSchema.cs`, `Storage/SqliteIndexRows.cs`, `Storage/SqliteIndexStore.cs`, `Integration/QueryModels.cs`, `Integration/RepositoryQueries.cs`, `README.md` und `RepositoryAnalyzer-MCP.md`.
