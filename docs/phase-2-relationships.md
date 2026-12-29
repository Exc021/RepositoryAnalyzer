# Phase 2 – Projektabhängigkeiten und semantische Beziehungen

## Ausgangsstand und Umfang

Der vorhandene Stand aus Phase 2.1/2.2 wurde geprüft. `git status --short` meldet weiterhin „not a git repository“; ein Commit-Vergleich ist nicht möglich. Baseline `dotnet build -m:1`: erfolgreich mit 0 Fehlern und 0 Warnungen. Die bisherigen 9 Tests ohne MSBuild-Integration waren vor den Änderungen erfolgreich.

Ergänzt wurden Projektabhängigkeiten, semantisch gebundene Symbolverwendungen mit Quellstellen, Aufrufkanten und Vererbungs-/Implementierungsbeziehungen. Der Index bleibt im Arbeitsspeicher. SQLite, Pi und Embeddings wurden nicht integriert. Die Paketversionen und die vorhandene CLI-Argumentübergabe bleiben erhalten. Am Demo-Projekt wurden keine Quell- oder Paketänderungen vorgenommen; MSBuild-Auswertung kann dort weiterhin Build-Artefakte erzeugen.

## Dateien und Modellentscheidungen

- Neu: `Models/Relationships.cs` mit Projektkanten, Zielbeschreibungen, Referenzstellen, Aufrufen und Vererbung. Zustände unterscheiden indexierte Definitionen, nicht indexierte Quellmember, externe Ziele, echte Bindungsfehler und Laufzeitbindung.
- Ergänzt: `Models/ProjectEntry.cs`, `RepositoryIndex.cs`, `SymbolEntry.cs`. Quellstellen werden über Projekt-/Target-Kontexte geteilt, Kanten und konstruierte Zielsignaturen bleiben kontextspezifisch. Der bestehende Definitionenumfang wird nicht auf alle lokalen Variablen oder generierten Mitglieder ausgeweitet.
- Neu: `Extraction/SymbolIdentity.cs` als gemeinsame Normalisierung/Identität für Definitionen und Referenzziele. Bestehende Definitionen behalten das bisherige ID-Verfahren. Generische Aufrufe verweisen auf ihre Originaldefinition, Extensions auf `ReducedFrom`, partielle Implementierungen auf die Definition. Lexikalische Symbole erhalten zusätzlich Quellort und enthaltenden Kontext.
- Neu: `Extraction/ProjectDependencyExtractor.cs`, `RelationshipExtractor.cs`. Projektabhängigkeiten verwenden ausgewertete Roslyn-Projektreferenzen mit Alias-/Interop-Metadaten. Referenzen entstehen aus semantisch gebundenen Syntaxnamen, Aufrufe aus einmal durchlaufenen Operation-Bäumen. Ausgeschlossene generierte Dateien liefern keine ausgehenden Kanten, bleiben aber als referenzierte Zielbeschreibungen unterscheidbar.
- Neu: `Analysis/RelationshipLinker.cs`. Die Verknüpfung nach allen Projekten arbeitet ausschließlich mit dem Datenmodell. Sie ist unabhängig von der Reihenfolge und verwendet die tatsächliche Roslyn-Projektzuordnung referenzierter Assemblies statt nur Assemblynamen. Es werden keine Roslyn-ProjectIds im Index gespeichert.
- Ergänzt: `Analysis/IndexIdentity.cs`, `CompilationAnalyzer.cs`, `AnalysisRunner.cs`, `AnalysisSummary.cs` und `Extraction/SymbolExtractor.cs`. Projektfehler bleiben isoliert; Modelle werden erst nach erfolgreicher Extraktion übernommen. Die Ausgabe zählt Beziehungen und Auflösungszustände und zeigt Beispiele unaufgelöster Referenzen mit Quellposition.
- Neu: `tests/RepositoryAnalyzer.Tests/GraphTests.cs`, Graph-Fixture unter `tests/Fixtures/Graph/` mit Bibliothek und Consumer für je zwei Targets. `TestSuite.cs` registriert die zusätzlichen Tests. `README.md` dokumentiert Ausführung, Modell und Grenzen.

Die Analyse bleibt sequenziell. Während eines Projekts werden dessen Symbole und semantische Modelle für die Beziehungsextraktion verwendet; im endgültigen Index werden nur Daten gehalten. Pro Datei werden die Operation-Wurzeln dedupliziert, sodass lokale Funktionen und Lambdas keine doppelten Aufrufstellen erzeugen. Das ersetzt noch keine künftige Batch-/SQLite-Speicherung für große Repositories.

## Testumfang

Die Suite besteht aus 19 Tests ohne Integration und 2 MSBuild-Integrationstests. Die zehn neuen Testgruppen prüfen:

1. Projektabhängigkeiten und projektübergreifende Definitionen; Consumer werden absichtlich vor Bibliotheken indexiert. Überladungen bleiben unterscheidbar und `nameof` erzeugt keine Aufrufe.
2. Generische Spezialisierungen, reduzierte Extension-Methoden, explizite/zieltypisierte Konstruktion, Konstruktorinitialisierungen, benutzerdefinierte Operatoren und implizite Konvertierungen; `new T()` bleibt laufzeitgebunden.
3. Basisklassen, Interfacevererbung, explizite generische Interfaceimplementierung, Methoden-/Property-Overrides und virtuelle Aufrufmarkierung.
4. Referenzen auf Felder, Properties und Parameter, benannte Tupelfelder/anonyme Properties, Aliasverwendungen, Initialisierungskontexte und überprüfte physische Tokenpositionen.
5. Lokale Funktionen und zwei Lambdas mit jeweils eigenem tatsächlichen Caller; Delegateaufrufe und Vermeidung doppelter Bodies.
6. Fehlende Methoden und mehrdeutige Überladungen einschließlich Kandidatenliste und Quellort in der Diagnose; dynamische Aufrufe mit/ohne Conditional Access und Funktionszeiger behalten ihre Laufzeitbindung.
7. Aufrufe auf generierte Definitionen sind `SourceNotIndexed`, nicht externe Member. Ausgehende Aufrufe aus generierten Dateien werden ausgelassen.
8. Reproduzierbare Graph- und Quellstellen-IDs über neue Roslyn-Sitzungen und verschobene Quellwurzeln.
9. Projekt-Referenz-Aliase einschließlich korrekt verknüpfter Aufrufziele.
10. Fehlende bzw. fehlerhafte Abhängigkeitsprojekte bleiben sichtbar; eine erneut ausgeführte Verknüpfung kann weiterhin gültige Definitionen aus einer fehlerhaften Compilation zuordnen.

Die neue MSBuild-Fixture prüft darüber hinaus vier Projekt-/Target-Kontexte, korrekte Bibliotheks-Targetauswahl, unterschiedliche konstruierte Zielsignaturen sowie gemeinsame physische Referenzstellen zwischen Targets. Die ursprüngliche Symbol-Multi-Target-Fixture bleibt als eigener Integrationstest erhalten.

Ein neuer Test fand zunächst eine Kollision von Lambda-Identitäten: Roslyn liefert für unterschiedliche Lambdas identische Dokumentations-IDs (beispielsweise `M:Scope.`). Die Identität lexikalischer Symbole berücksichtigt deshalb jetzt ihren Ort und Kontext. Der Test prüft drei unterschiedliche Caller für eine lokale Funktion und zwei Lambdas.

Ein zusätzlicher Review-Test fand die Besonderheit benannter Tupelfelder: Sie können eine Framework-Assemblyidentität und zugleich einen lokalen Quellort tragen. Die Quellprojektzuordnung berücksichtigt deshalb auch den tatsächlichen Syntaxbaum. Tupel-Labels und explizite Propertynamen anonymer Objekte werden als Deklarationsnamen ausgelassen. Die vollständige Suite wurde nach der Korrektur erfolgreich ausgeführt.

## Ausgeführte Validierung und Messwerte

Finaler regulärer `dotnet build`: **erfolgreich, 0 Fehler, 0 Warnungen**. Ausgeführt wurde der Test-Harness mit:

```powershell
dotnet run --project tests/RepositoryAnalyzer.Tests --no-build --no-launch-profile -- --integration
```

Ergebnis nach den letzten Codeänderungen: **21 Tests bestanden, 0 fehlgeschlagen**, Exitcode 0. Die neue Graph-Fixture wurde zuvor mit `dotnet restore tests/Fixtures/Graph/Graph.slnx -m:1` wiederhergestellt. Wegen der bereits bekannten Named-Pipe-Beschränkung der Sandbox liefen die MSBuild-Integrationstests und die vollständigen CLI-Läufe außerhalb der Sandbox.

Der vollständige CLI-Lauf mit `tests/Fixtures/Graph/Graph.slnx` war erfolgreich: 4 Projekt-/Target-Kontexte, 2 aufgelöste Projektabhängigkeiten, 34 Symbolreferenzen, 6 Aufrufe, 8 Vererbungs-/Implementierungskanten und 22 gemeinsam genutzte Referenzstellen. Keine Compiler-/Workspace-Probleme und keine unaufgelösten Ziele; Exitcode 0.

Die Demo-Solution wurde nach den letzten Änderungen erneut mit der vollständigen CLI analysiert:

| Messgröße | Ergebnis |
| --- | ---: |
| Projektinstanzen / analysiert / fehlgeschlagen | 7 / 7 / 0 |
| Compilerfehler / Compilerwarnungen | 0 / 1 |
| Workspace-Failures / Workspace-Warnungen | 16 / 0 |
| Aufgelöste Projektabhängigkeiten | 4 |
| Symbolreferenzen je Projekt-/Target-Kontext | 28.912 |
| Aufrufstellen je Projekt-/Target-Kontext | 5.355 |
| Vererbungs-/Implementierungskanten je Kontext | 532 |
| Gemeinsame physische Referenzstellen | 14.604 |
| Mit Definitionen verknüpfte Zielbeschreibungen | 2.035 |
| Nicht indexierte Quellzielbeschreibungen | 3.791 |
| Externe Zielbeschreibungen | 2.463 |
| Unaufgelöste / ausstehende Zielbeschreibungen | 0 / 0 |
| Analysedauer | 12,4174807 s |
| Maximaler Prozess-Arbeitssatz | 313,1 MiB |

Die Definitionenzahlen bleiben gegenüber Phase 2.1/2.2 unverändert (60 Namespace-, 264 Typ- und 1.194 Methodensymbole über alle Kontexte). Die einzelne Compilerwarnung ist weiterhin `SYSLIB0051`. Die bekannten vier unterschiedlichen NuGet-Sicherheitshinweise werden als 16 Workspace-Failures wiederholt. Dadurch lautet der Gesamtzustand weiterhin `INCOMPLETE`, Exitcode 1, obwohl die Projekt- und Graphverknüpfung erfolgreich ist. Sicherheitsdiagnosen wurden weder ausgeblendet noch deaktiviert.

## Grenzen und nächster Roadmap-Schritt

Die Beziehungen bilden statische Compilerbindungen ab. Virtuelle Implementierungen werden nicht geraten; Delegateinstanzen, dynamische Aufrufe und Funktionszeiger werden nicht durch Datenflussanalyse nachverfolgt. Nicht jeder später beim Lowering erzeugte Pattern-/Zugriffsmethodenaufruf ist ein eigener Graphaufruf. Dokumentationskommentare und Reflexionsstrings sind nicht Teil der Referenzsuche. Diese Grenzen und sämtliche Auflösungszustände sind in der README beschrieben.

Die produktive Ziel-Solution wurde weiterhin nicht analysiert. Die Demo-Messungen sind einzelne Läufe und keine Skalierungszusage. Als nächster Schritt aus Phase 2 folgt SQLite/FTS5 mit Transaktionen/Batches; Git-Stand, Dateiänderungen und inkrementelle Aktualisierung bleiben anschließend zu ergänzen.
