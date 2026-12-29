# Arbeitsprotokoll Phase 2.1/2.2 – 29.12.2026

## Ausgangsstand und Baseline

Im Projektordner lagen `AGENTS.md`, `Program.cs`, `RepositoryAnalyzer.csproj`, `RepositoryAnalyzer.slnx`, `Properties/launchSettings.json` sowie `.vs`, `bin` und `obj`. Die vorgeschlagenen Analyse-/Extraktions-/Modell-Dateien waren nicht vorhanden. Der Programmcode und die fünf Paketversionen entsprachen dem Übergabestand. Das vorhandene lokale Launch-Profil enthielt den Demo-Pfad und wurde unverändert belassen.

`git status --short` meldete „not a git repository“. Ein Vergleich mit einem Commit oder eine zuverlässige Zuordnung vorhandener Nutzeränderungen war deshalb nicht möglich. Kein Git-Repository wurde angelegt und kein Commit ausgeführt. Die Implementierung baut auf den tatsächlich gelesenen Dateien auf; `AGENTS.md`, das Launch-Profil und sämtliche Paketversionen bleiben unverändert.

Umgebung: Windows x64, SDK 10.0.404, Runtime 10.0.15; Referenzpakete für .NET 8 und .NET 10 vorhanden. `dotnet --info` zeigte diese Versionen, endete in der Sandbox aber wegen verweigertem Zugriff auf den Service Control Manager mit Exitcode 1. Dies verhinderte den Build nicht.

Baseline `dotnet build`: erfolgreich, **0 Fehler, 0 Warnungen**, gemeldete Dauer 23,23 Sekunden.

Baseline-Demo: `dotnet run --no-build --no-launch-profile -- "<demo-solution>"`. Der erste Versuch in der Sandbox scheiterte an der Named-Pipe-Verbindung zum MSBuild-BuildHost. Die Wiederholung außerhalb der Sandbox war erfolgreich:

- 7 geladene und analysierte Projektinstanzen; keine fehlgeschlagene Projektanalyse.
- 0 Compilerfehler, 1 Compilerwarnung (`SYSLIB0051` im net10.0-Target).
- 4 unterschiedliche bestehende NuGet-Sicherheitshinweise, als Workspace-Failures über die Targets wiederholt.
- Gemeldete Analysedauer: 7,1762660 Sekunden; bisheriger Exitcode 0.

## Umsetzung und geänderte Dateien

- Geändert: `Program.cs` (Bootstrap, Argumente, Abbruch, Exitcodes), `RepositoryAnalyzer.csproj` (Testquellen von der Hauptkompilierung ausschließen), `RepositoryAnalyzer.slnx` (Testprojekt aufnehmen).
- Neu: `Analysis/SolutionLoader.cs`, `CompilationAnalyzer.cs`, `IndexIdentity.cs`, `AnalysisSummary.cs`, `AnalysisRunner.cs` für Laden, Diagnose, stabile Identitäten, Ausgabe und sequenzielle Orchestrierung.
- Neu: `Extraction/SymbolExtractor.cs` mit Symbol- und Deklarationsextraktion sowie explizitem Umgang mit generiertem Code.
- Neu: `Models/RepositoryIndex.cs`, `ProjectEntry.cs`, `SymbolEntry.cs`. Deklarationen/Dateien werden zwischen Targets geteilt; semantische Symbole bleiben je Kontext getrennt. Es werden keine Quelltexte im Modell gespeichert.
- Neu: `tests/RepositoryAnalyzer.Tests/RepositoryAnalyzer.Tests.csproj`, `Program.cs`, `TestSuite.cs` sowie `tests/Fixtures/Fixture.slnx` und das Multi-Target-Projekt mit `Service.cs`, `Service.Partial.cs`, `Excluded.g.cs`.
- Neu: `README.md` und dieses Protokoll; `Storage/` bleibt leer.

Die fünf produktiven Paketversionen und die beiden direkten MSBuild-Referenzen mit `ExcludeAssets="runtime" PrivateAssets="all"` wurden erhalten. Das Testprojekt verwendet dieselben beiden MSBuild-Ausschlüsse. Es wurde kein Testframework als zusätzliche Abhängigkeit eingeführt.

## Validierung

Ausgeführt wurden die in der README beschriebenen Builds, der Restore der lokalen Fixture und der ausführbare Test-Harness einschließlich `--integration`. Alle folgenden zehn Tests waren erfolgreich:

1. Überladungen, Interfaces, generische und verschachtelte Typen; vollständige Typ-/Namespace-Deklarationsbereiche und überprüfte Zusammenfassungszahlen.
2. Partielle Typen und Methoden mit jeweils beiden Deklarationsorten; keine doppelten Symbol-IDs oder verwaisten Deklarationen.
3. Identische IDs bei neuen Roslyn-ProjectIds und bei verschobener Quellwurzel.
4. Gemeinsame Dateien und Deklarationen über Target-Kontexte, getrennte Symbol-IDs und unterschiedliche aufgelöste Rückgabetypen (`int`/`long`) für dieselbe Quelldeklaration.
5. Ausschluss von Generator-, SDK-, Dateinamens- und Kommentarmarkierungen; externe Frameworksymbole werden nicht als Definitionen übernommen.
6. Unterschiedliche Identitäten gleichnamiger dateilokaler Typen und ihrer Überladungen.
7. Unaufgelöste Typen erzeugen sichtbare Compilerfehler; Ausgabelimits bleiben zehn Fehler/fünf Warnungen; ein Extraktionsfehler blockiert ein nachfolgendes gesundes Projekt nicht.
8. Workspace-Failures und eine leere Projektliste kennzeichnen den Index als unvollständig.
9. Abbruch wird durchgereicht.
10. Echter MSBuild-Lauf mit `net8.0` und `net10.0`: jeweils 2 Namespaces, 3 Typen, 6 explizite Methoden, 4 ausgeschlossene generierte Bäume; insgesamt nur 2 gemeinsame Quelldateien. Framework-Attribute und unterschiedliche semantische Signaturen wurden geprüft.

Ein Test deckte zunächst zusätzliche globale Compilation-Unit-Verweise auf, die zwischen Präprozessor-Kontexten variierten. Der Extractor speichert diese nicht mehr als Deklarationen und verwendet bei übersetzten Syntaxreferenzen den vollständigen Syntaxknoten. Der Test wurde anschließend erfolgreich wiederholt.

Ein zwischenzeitlicher Build in der Sandbox meldete `NU1900` wegen nicht erreichbarer NuGet-Sicherheitsdaten. Der erneute Restore mit `dotnet restore --force-evaluate -m:1` außerhalb der Sandbox war erfolgreich und ohne Warnungen. Sicherheitsprüfungen wurden nicht deaktiviert.

Abschließender regulärer `dotnet build` der Solution einschließlich Testprojekt: **erfolgreich, 0 Fehler, 0 Warnungen**. Der Test-Harness mit `--integration` meldete **10 bestanden, 0 fehlgeschlagen**.

Zusätzlich wurde die vollständige CLI mit der lokalen Fixture ausgeführt: Exitcode 0, 2 Projektinstanzen, 0 Compiler-/Workspace-Probleme, 2 gemeinsame Quelldateien und 13 gemeinsame Deklarationen. Ein Aufruf ohne Argument sowie ein Aufruf mit nicht existierender Solution lieferten jeweils die erwartete Meldung und Exitcode 2 (über `$LASTEXITCODE` geprüft).

Erneuter Demo-Lauf mit der modularisierten CLI:

| Messgröße | Ergebnis |
| --- | ---: |
| Projektinstanzen / analysiert / fehlgeschlagen | 7 / 7 / 0 |
| Compilerfehler / Compilerwarnungen | 0 / 1 |
| Workspace-Failures / Workspace-Warnungen | 16 / 0 |
| Namespace-Symbole je Projekt-/Target-Kontext | 60 |
| Typ-Symbole je Projekt-/Target-Kontext | 264 |
| Methoden-Symbole je Projekt-/Target-Kontext | 1194 |
| Unterschiedliche Quellpfade / Inhaltsvarianten | 125 / 125 |
| Gemeinsame Quelldeklarationen | 883 |
| Ausgeschlossene generierte Syntaxbäume je Kontext | 40 |
| Analysedauer | 7,4599482 s |
| Maximaler Prozess-Arbeitssatz | 271,4 MiB |

Die Diagnose bleibt gegenüber der Baseline erhalten. Wegen der 16 Workspace-Failures ist der Index nun ausdrücklich `INCOMPLETE` und die CLI liefert Exitcode 1. Das ist eine absichtliche Änderung gegenüber dem früheren Exitcode 0: Erfolgreiche Compilations überdecken keine Workspace-Probleme. Die Demo-Abhängigkeiten wurden nicht geändert. Die Laufzeitwerte sind Einzelmessungen und kein Benchmark.

## Grenzen und nächste Schritte

Die produktive Ziel-Solution wurde nicht evaluiert. Ein fehlerfreies Compilerergebnis garantiert keine vollständige semantische Auflösung; die Anzeige lautet deshalb „No reported completeness issues“, sofern keine Probleme gemeldet wurden. Erkennungsregeln für generierten Code sowie ausgeschlossene Symbolarten stehen ausdrücklich in der README. VB-Extraktion ist nicht implementiert; ein nicht unterstütztes Projekt wird sichtbar markiert.

Der Index ist derzeit flüchtig und wird vollständig im Speicher gehalten. Die gemessene Prozessspitze stammt von der kleinen Demo und belegt noch keine Eignung für 1,5 Mio. Zeilen. Als nächste Schritte gemäß Phase 2 folgen Projektabhängigkeiten, Referenzen, Aufruf-/Vererbungsbeziehungen und danach SQLite mit Batches/Transaktionen sowie Git-Stand und inkrementelle Aktualisierung. Pi und Embeddings bleiben nachgelagert.
