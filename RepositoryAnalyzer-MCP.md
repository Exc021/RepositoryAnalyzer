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
         "exposure": "direct",
         "description": "Semantischer C#-Index: Definitionen, Verwendungen, Aufrufer, Abhängigkeiten. Vor grep verwenden."
       }
     }
   }
   ```

   - Die Datenbank muss noch nicht existieren. Pro Solution eine eigene Datei verwenden.
   - `exposure` nicht weglassen: Ohne `direct` bekommt das Modell die Werkzeuge nicht direkt angezeigt.
   - `description` erscheint im Systemprompt und hilft dem Modell bei der Auswahl.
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

## Anweisungen für Pi (`AGENTS.md`)

Pi kennt die Werkzeuge nach der Einrichtung, aber nicht, wann es sie statt `grep` verwenden soll. Dafür den folgenden Block in die `AGENTS.md` des Arbeitsprojekts übernehmen, also dort, wo auch `.pi/mcp.json` liegt:

```markdown
## Code-Navigation mit dem RepositoryAnalyzer

Für C#-Code stehen die Werkzeuge `mcp__repository_analyzer__*` bereit.

**Zuerst verwenden für:**
- Klasse, Interface oder Methode finden: `search_symbols`, dann `get_definition`
- Verwendungen finden: `find_references`
- Vor jeder Änderung an einer Signatur: `get_callers` und `find_references`
- Ablauf einer Methode verstehen: `get_callees`
- Projektabhängigkeiten: `get_dependencies`
- Code lesen: `read_source` mit kleinem Ausschnitt statt ganzer Dateien

**grep/Dateisuche verwenden für:**
- Properties, Felder, Strings, Kommentare, Konfiguration, Razor, SQL
- Code, der seit der letzten Indexierung geändert wurde
- wenn der Index nichts findet

**Regeln:**
- Zu Beginn einer Aufgabe einmal `get_index_status` prüfen.
- `completed_with_issues`: neuer Index vorhanden, aber mit Diagnosen. `failed`: kein neuer Index bestätigt.
- Nur nach einfachen Namen suchen, z. B. `GetUserById` oder `name:User*`. Keine Punkte, Klammern oder `<>`.
- IDs nur aus Antworten übernehmen, nie erfinden. Überladungen und Target Frameworks haben eigene IDs.
- Snapshot-ID bei Folgeabfragen mitgeben. Wechselt der Snapshot, die Suche neu beginnen.
- Aufrufe in Lambdas fehlen bei `get_callees`; dort den Code lesen.
- Bei virtuellen, externen oder unaufgelösten Zielen keine Implementierung raten.
- `reindex_repository` nur auf ausdrücklichen Wunsch starten.
```

- **Globale `AGENTS.md`:** nur mit dem Zusatz „falls die Werkzeuge verfügbar sind“ verwenden, sonst sucht Pi sie auch in Projekten ohne Index.
- **`APPEND_SYSTEM.md`:** wird dafür nicht benötigt. Eine projektbezogene Version ersetzt die globale, statt sie zu ergänzen.
- **Subagents mit fester Werkzeugliste:** die Namen dort eintragen, z. B. `mcp__repository_analyzer__search_symbols`. `reindex_repository` besser weglassen.
- **Anderer Servername in `.pi/mcp.json`:** Das Präfix `mcp__repository_analyzer__` ändert sich entsprechend.
- **Testen:** Pi neu starten und fragen „Wer ruft die Methode X auf?“. Erwartet werden `search_symbols` und danach `get_callers`.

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

## Regeln

- Analysierte Quelldateien nie verändern, keine Quelltexte an externe Dienste senden.
- Keine projektspezifischen Annahmen und keine festen Pfade im Code.
- `MSBuildLocator.RegisterDefaults()` muss vor dem Laden der MSBuild-Assemblies laufen.
- `Microsoft.Build.Framework` und `Microsoft.NET.StringTools` direkt referenzieren, mit `ExcludeAssets="runtime" PrivateAssets="all"`. Sonst meldet der Locator MSBL001.
- Keine Roslyn-`ProjectId` speichern. Dokumentations-IDs allein sind nicht eindeutig.
- Unterschiedliche Bindungen pro Target Framework erhalten.
- Fehler und unvollständige Ergebnisse sichtbar machen, Projektfehler isolieren.
- Projekte nacheinander analysieren, Speicherverbrauch und Laufzeit im Blick behalten.
- Schemaänderungen an der Datenbank versionieren und in derselben Transaktion migrieren.