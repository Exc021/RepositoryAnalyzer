# RepositoryAnalyzer – Projektkontext und Arbeitsanweisungen

## Zielbild
Ein generisches, lokal ausführbares .NET-Tool erschließt gewachsene C#-Solutions semantisch und stellt das Wissen später dem Coding-Agenten Pi zur Verfügung. Zielsystem ist eine überwiegend moderne ASP.NET-Core-Codebasis mit ca. 1,5 Mio. Codezeilen, hauptsächlich .NET 10. Der Analyzer bleibt von der produktiven Solution getrennt. Die analysierten Quellen dürfen nicht verändert werden.

Die lokale KI-Infrastruktur (llama.cpp, Qwen, Pi) ist bereits grundsätzlich eingerichtet und ist Voraussetzung, nicht Phase 1 dieser Roadmap. Ziel ist gezielte Kontextbeschaffung statt vollständiger Übergabe der Codebasis an das LLM. Entwicklungsrechner: Windows, CPU-only, 64 GB RAM. Kein Cloud-Dienst als Voraussetzung.

## Verbindliche Roadmap
Die Aufwandsschätzungen sind ursprüngliche Planungswerte, keine Zusagen.

### Phase 1 – Technisches Fundament (1–2 Tage)
- Separates .NET-Tool für Codeanalyse erstellen.
- Microsoft.CodeAnalysis.CSharp.Workspaces, MSBuildWorkspace und MSBuildLocator integrieren.
- Visual-Studio-Solution laden und Compilerdiagnostik überprüfen.

### Phase 2 – Repository-Index (2–4 Tage)
- Klassen, Methoden, Interfaces und Namespaces extrahieren.
- Projektabhängigkeiten und Symbolreferenzen erfassen.
- Methodenaufrufe und Vererbungsbeziehungen indexieren.
- Ergebnisse in SQLite mit FTS5 speichern.
- Git-Commit und Datei-Hashes hinterlegen: auf ausdrücklichen Benutzerwunsch übersprungen. Bereits vorhandene Roslyn-Inhaltsprüfsummen für Datei-/Deklarationsidentitäten bleiben erhalten; keine zusätzliche Git-/Hash-Aktualitätserkennung einführen.

### Phase 3 – Anbindung an Pi (2–3 Tage)
- `search_symbols`: Symbole suchen.
- `get_definition`: Definition abrufen.
- `find_references`: Verwendungen finden.
- `get_callers` / `get_callees`: Aufrufbeziehungen ermitteln.
- `get_dependencies`: Abhängigkeiten abrufen.
- `read_source`: relevanten Quellcode laden.

### Phase 4 – Qualitätsmessung (1–2 Tage)
- 10–20 historische Bugs als Testfälle auswählen.
- Qwen mit und ohne Repository-Index vergleichen.
- Trefferquote, Tokenverbrauch und Laufzeit messen.

### Phase 5 – Semantisches Wissen (3–5 Tage)
- Lokales Embedding-Modell integrieren.
- Vektorindex für Methoden und Dokumentation erstellen.
- Volltextsuche, Vektorsuche und Graphabfragen kombinieren.

### Phase 6 – Nächtlicher Knowledge Builder (3–5 Tage)
- KI-generierte Modulbeschreibungen erstellen.
- Fachliche Zusammenhänge dokumentieren.
- Hierarchische Architekturübersichten generieren.
- Wissen mit Quelldateien und Symbolen verknüpfen.
- Inkrementelle Aktualisierung anhand von Git-Änderungen automatisieren.

## Übergabestand (29.12.2026)
Phase 1 wurde vom Entwickler am Demo-Projekt erfolgreich ausgeführt. Die echte Ziel-Solution wurde noch nicht evaluiert. Phase 2 wurde konzeptionell begonnen; die Anlage der vorgeschlagenen Dateien wurde nicht bestätigt. Prüfe daher zuerst den tatsächlichen Dateibestand und vorhandene Änderungen.

Analyzer: `C:\Users\MJedr\source\repos\RepositoryAnalyzer` (bisheriger lokaler Pfad). Demo-Solution: `C:\Users\MJedr\source\repos\rsql4net\RSql4Net.sln`. Diese Pfade sind nur Test-/Entwicklungsinformationen und dürfen nicht im Produktivcode fest verdrahtet werden.

Die bisherige Program.cs registriert MSBuild, akzeptiert den Solution-Pfad als erstes CLI-Argument, prüft dessen Existenz, lädt die Solution, protokolliert Workspace-Diagnosen, erstellt pro Projekt eine Compilation via GetCompilationAsync, zählt Fehler/Warnungen und gibt eine Laufzeit-/Projektzusammenfassung aus. Einzelne Projektfehler werden abgefangen. Detailausgabe: maximal zehn Fehler und fünf Warnungen pro Projekt. Der Entwickler hat die Ausführung bestätigt.

### NuGet-Konfiguration
Bestätigte Versionen:
- Microsoft.Build.Locator 1.11.2
- Microsoft.CodeAnalysis.CSharp.Workspaces 5.13.0
- Microsoft.CodeAnalysis.Workspaces.MSBuild 5.13.0
- Microsoft.Build.Framework 18.7.1
- Microsoft.NET.StringTools 18.7.1

Die letzten beiden Pakete müssen in der bisher funktionierenden Konfiguration direkt referenziert werden, jeweils mit `ExcludeAssets="runtime" PrivateAssets="all"`. Hintergrund: MSBL001 des Locators, zuerst für Framework, anschließend StringTools. Nach beiden Korrekturen waren Build und Registrierung erfolgreich. Nicht ohne Anlass Paketversionen ändern oder die Prüfung deaktivieren.

MSBuildLocator.RegisterDefaults() muss vor Verwendung/Laden der MSBuild-Assemblies erfolgen. Verwende die aktuelle API `workspace.RegisterWorkspaceFailedHandler(...)` statt des veralteten WorkspaceFailed-Events; die Registrierung wird mit using verwaltet.

### Demo-Ergebnis
Sieben Roslyn-Projektinstanzen: Samples (11 Dokumente), RSql4Net für net5.0, net6.0, netcoreapp3.1 und net10.0 (je 54), Tests (68), Samples.Tests (8). Vier unterschiedliche NuGet-Sicherheitshinweise wurden wiederholt gemeldet. Keine Sonderlogik für diese Demo oder Änderung ihrer Abhängigkeiten. Workspace-Ladeerfolg bedeutet nicht automatisch vollständige semantische Auflösung. Die exakten Ergebnisse der abschließenden Compilerdiagnostik wurden nicht übermittelt.

## Architektur und Implementierungsregeln
- Generisch, keine projektspezifischen Annahmen, kein fest codierter Solution-Pfad.
- Eine .NET-10-Konsolenanwendung genügt zunächst. Trenne Orchestrierung, Analyse, Extraktion, Datenmodell und Speicherung.
- Vorgeschlagene Struktur: `Analysis/SolutionLoader.cs`, `Analysis/CompilationAnalyzer.cs`, `Extraction/SymbolExtractor.cs`, `Models/RepositoryIndex.cs`, `Models/ProjectEntry.cs`, `Models/SymbolEntry.cs`, `Storage/` (zunächst leer).
- RepositoryIndex enthält Solution-Metadaten und Projekte; ProjectEntry enthält Projektidentität, Name, Pfad, Assembly und Symbole; SymbolEntry enthält Name, qualifizierten Namen, Symbolart, Dokumentations-ID, Namespace, enthaltenden Typ, Sichtbarkeit und Quellposition. Dies ist ein Entwurf, kein unveränderliches Schema.
- Für stabile Identitäten keine flüchtigen Roslyn ProjectId-GUIDs allein persistieren. Berücksichtige repository-relative Pfade, Projekt-/Target-Kontext, Symbolsignaturen und Überladungen. Dokumentations-IDs allein sind nicht global eindeutig.
- Multi-Targeting: physische Dateien und identische Deklarationen nicht blind duplizieren, aber unterschiedliche semantische Bindungen pro Target erhalten. Partielle Typen können mehrere Deklarationsorte haben. Nutze für vollständige Deklarationsbereiche DeclaringSyntaxReferences statt ausschließlich Symbol.Locations (oft nur Namensspanne). Definiere Umgang mit generiertem Code und externen Symbolen ausdrücklich.
- Unaufgelöste Referenzen, Ladefehler und unvollständige Compilations sichtbar machen; keine scheinbar vollständigen Indizes erzeugen. Fehler pro Projekt isolieren, soweit möglich. Keine stillschweigende Unterdrückung von Sicherheitsdiagnosen.
- Skalierung: keine unbeschränkte Parallelisierung, keine unnötigen Volltextkopien oder dauerhafte Haltung aller Compilations. Speicherverbrauch und Laufzeit messen. In Phase 2 schrittweise zu Streaming/Batches und SQLite-Transaktionen übergehen.
- Analyse soll keine Quelldateien ändern. Beachte, dass MSBuild-Projektauswertung und Restore Build-Artefakte erzeugen und projektspezifische Build-Logik ausführen können; nur vertrauenswürdige Solutions laden.
- Keine Secrets oder proprietären Quelltexte an externe Dienste übertragen. Keine destruktiven Änderungen oder Commits ohne Auftrag. Vorhandene Nutzeränderungen respektieren.

## Erster Auftrag an Codex
1. Inspiziere Projektdatei, Program.cs, vorhandene Ordner und Git-Status. Vergleiche mit dem Übergabestand; überschreibe keine bereits vorhandene Arbeit.
2. Führe einen Baseline-Build aus (`dotnet build`) und dokumentiere das Ergebnis. Falls verfügbar, teste die bestehende CLI gegen die Demo-Solution (`dotnet run -- "<solution-path>"`).
3. Implementiere als nächsten kleinen Schritt Phase 2.1/2.2: modularisiere die bestehende Analyse, lege die generischen Datenmodelle und einen Roslyn-SymbolExtractor an. Erhalte die bisherige Compilerdiagnostik und CLI-Funktionalität.
4. Ergänze eine überprüfbare Zusammenfassung der extrahierten Namespaces, Typen und Methoden. Prüfe insbesondere Überladungen, verschachtelte Typen, partielle Typen und Multi-Targeting. Verwende kleine reproduzierbare Tests, wenn möglich.
5. Build und Tests ausführen. Berichte geänderte Dateien, Ergebnisse, offene Probleme und nächste Schritte. Noch keine SQLite-, Pi- oder Embedding-Integration in diesem ersten Arbeitsschritt; diese folgen gemäß Roadmap.

Die Roadmap wird schrittweise gemeinsam mit dem Entwickler abgearbeitet. Architekturentscheidungen mit größeren Auswirkungen und Abweichungen von der Roadmap transparent machen. Keine Validierung behaupten, die nicht tatsächlich ausgeführt wurde.
