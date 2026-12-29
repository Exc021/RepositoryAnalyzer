# RepositoryAnalyzer in Pi einrichten

Der RepositoryAnalyzer läuft als lokaler MCP-Server (stdio, kein HTTP-Port). Pi startet und beendet ihn selbst. Architektur, Extraktionsregeln und Datenbank beschreibt die [README](README.md).

## Voraussetzungen

- .NET 10 SDK, `dotnet` im PATH
- Pi mit MCP-Unterstützung (geprüft mit Pi 1.5.2)
- Eine C#-Solution, die sich lokal bauen lässt. Nur vertrauenswürdige Solutions verwenden: Beim Indexieren führt MSBuild deren Projektlogik aus.

## Einrichten

1. Analyzer bauen, im Ordner des RepositoryAnalyzers:

   ```powershell
   dotnet build
   ```

2. Abhängigkeiten der Ziel-Solution wiederherstellen:

   ```powershell
   dotnet restore "D:\MeineCodebasis\MeineSolution.sln"
   ```

3. Im Arbeitsverzeichnis, in dem du Pi startest, die Datei `.pi/mcp.json` anlegen oder ergänzen. Pfade absolut angeben und Backslashes verdoppeln:

   ```json
   {
     "mcpServers": {
       "repository-analyzer": {
         "command": "dotnet",
         "args": [
           "C:\\Tools\\RepositoryAnalyzer\\bin\\Debug\\net10.0\\RepositoryAnalyzer.dll",
           "serve",
           "--solution", "D:\\MeineCodebasis\\MeineSolution.sln",
           "--database", "D:\\RepositoryIndex\\MeineSolution.db"
         ],
         "exposure": "direct"
       }
     }
   }
   ```

   - Die Datenbank muss noch nicht existieren. Pro Solution eine eigene Datei verwenden.
   - Nicht `dotnet run` eintragen: Build-Ausgaben auf stdout stören das MCP-Protokoll.
   - Optional: `"--batch-size", "500"` (1 bis 10.000).

4. Pi in diesem Verzeichnis starten und dem Projekt vertrauen. In einer laufenden Sitzung stattdessen `/reload` ausführen.
5. Mit `/mcp` oder `pi mcp list` prüfen, dass der Server verbunden ist und neun Werkzeuge anbietet.
6. Den ersten Index erstellen, zum Beispiel mit diesem Auftrag an Pi:

   > Starte genau einmal reindex_repository und prüfe den Fortschritt mit get_index_status, bis der Job fertig ist. Melde Status und Probleme.

## Täglicher Ablauf

- `get_index_status`: Stand, Projekte und Diagnosen prüfen
- `search_symbols`: Einstieg suchen, z. B. `OrderService` oder `name:Order*`
- `get_definition`: Deklarationsorte und Vererbung ansehen
- `read_source`: nur den benötigten Ausschnitt lesen
- `find_references`, `get_callers`, `get_callees`, `get_dependencies`: Zusammenhänge verfolgen
- `reindex_repository`: nach größeren Codeänderungen ausdrücklich starten. Eine automatische Aktualisierung gibt es nicht.

Alle Argumente und Grenzen der Werkzeuge stehen in der [README](README.md).

## Hinweise für die Agent-Anweisungen von Pi

Diese Punkte kannst du in die Anweisungen des Arbeitsprojekts übernehmen:

- Suche Definitionen mit `search_symbols`, bevor du ganze Dateien liest.
- Achte auf Projekt und Target Framework: Überladungen und Targets haben eigene IDs.
- Übernimm IDs aus Antworten, setze sie nie selbst zusammen.
- Gib die Snapshot-ID bei Folgeabfragen mit. Wechselt der Snapshot, beginne die Suche neu.
- Verfolge lokale Funktionen und Lambdas über `targetId`. Aufrufe in Lambdas erscheinen nicht bei der äußeren Methode.
- Rate bei virtuellen, externen oder unaufgelösten Zielen keine Implementierung.
- `completed_with_issues` bedeutet: neuer Index vorhanden, aber mit Diagnosen. `failed` bedeutet: kein neuer Index bestätigt.

## Häufige Probleme

| Problem | Lösung |
| --- | --- |
| Server erscheint nicht in Pi | Pi im Verzeichnis mit `.pi/mcp.json` starten, Projektvertrauen prüfen, `/reload` |
| Server startet nicht | Absolute Pfade, gebaute DLL und `dotnet` im PATH prüfen; Logs stehen auf stderr |
| Build meldet gesperrte DLL | Pi beenden, da der Server die DLL verwendet |
| „Database belongs to another solution“ | Für jede Solution eine eigene Datenbankdatei verwenden |
| `fts5: syntax error` bei der Suche | Punkte, Klammern und `<>` vermeiden; nur den Namen suchen, z. B. `GetUserById` |
| Symbol nicht gefunden | Präfixsuche mit `*` verwenden; Properties und Felder sind nicht suchbar |
| Zeilennummern passen nicht | Neu indexieren, `read_source` liest immer die aktuelle Datei |
| Job endet mit `failed` | `job.error` in `get_index_status` lesen; der bisherige Index bleibt nutzbar |

## Projektstand und Regeln für die Weiterentwicklung

Zusammengefasst aus der bisherigen `AGENTS.md` und den Arbeitsprotokollen.

**Ziel:** C#-Codebasen mit rund 1,5 Mio. Zeilen lokal erschließen, damit Pi mit einem lokalen Modell gezielt Kontext abruft. Kein Cloud-Dienst nötig.

**Roadmap**

- Erledigt: Phase 1 (Solution laden, Diagnosen), Phase 2 (Index in SQLite/FTS5), Phase 3 (Anbindung an Pi)
- Phase 4: 10–20 historische Bugs mit und ohne Index vergleichen (Trefferquote, Tokens, Laufzeit)
- Phase 5: lokales Embedding-Modell, Vektorsuche mit Volltext und Graph kombinieren
- Phase 6: nächtlicher Knowledge Builder mit Modul- und Architekturbeschreibungen, inkrementelle Aktualisierung
- Bewusst übersprungen: Aktualitätsprüfung über Git-Commit oder Datei-Hashes
- Offen: Lauf und Messung an der echten Ziel-Solution

**Regeln**

- Analysierte Quelldateien nie verändern, keine Quelltexte an externe Dienste senden.
- Keine projektspezifischen Annahmen und keine festen Pfade im Code.
- `MSBuildLocator.RegisterDefaults()` muss vor dem Laden der MSBuild-Assemblies laufen.
- `Microsoft.Build.Framework` und `Microsoft.NET.StringTools` direkt referenzieren, mit `ExcludeAssets="runtime" PrivateAssets="all"`. Sonst meldet der Locator MSBL001.
- Keine Roslyn-`ProjectId` speichern. Dokumentations-IDs allein sind nicht eindeutig.
- Unterschiedliche Bindungen pro Target Framework erhalten.
- Fehler und unvollständige Ergebnisse sichtbar machen, Projektfehler isolieren.
- Projekte nacheinander analysieren, Speicherverbrauch und Laufzeit im Blick behalten.
- Schemaänderungen an der Datenbank versionieren und in derselben Transaktion migrieren.
