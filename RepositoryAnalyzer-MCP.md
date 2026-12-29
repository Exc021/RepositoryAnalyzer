# RepositoryAnalyzer-MCP

## Zweck und wichtigste Merkmale

RepositoryAnalyzer erschließt C#-Solutions mit Roslyn und speichert Definitionen und semantische Beziehungen lokal in SQLite. Der MCP-Server stellt diesen Index Pi zur Verfügung. Pi kann damit gezielt passende Symbole, Verwendungen, Aufrufbeziehungen und Quellcodeausschnitte abrufen.

- **Lokaler Betrieb:** Kommunikation über MCP/stdio, ohne HTTP-Port oder Datenbankserver. Der Server selbst führt keine LLM-Aufrufe aus; Pis vorhandene Modellanbindung bleibt bestehen.
- **Semantische Analyse:** Klassen, Interfaces, weitere Typen, Namespaces und explizite Methoden werden einschließlich Überladungen, verschachtelter und partieller Deklarationen erfasst.
- **Projekt- und Target-Kontexte:** Unterschiedliche Target Frameworks behalten ihre jeweiligen Bindungen. Physische Dateien und Deklarationsorte können gemeinsam genutzt werden.
- **Schnelle Abfragen:** Definitionen und Beziehungen werden aus SQLite gelesen. Die Symbolsuche verwendet FTS5. Abfragewerkzeuge starten weder MSBuild noch eine erneute Compilation.
- **Begrenzte Antworten:** Pagination, kleine Quellcodeausschnitte und ein Antwortlimit unterstützen gezielte Kontextbeschaffung für das Modell.
- **Neuindexierung aus Pi:** Ein separater Analyzer-Prozess erstellt den neuen Stand. Der vorherige Snapshot bleibt bis zum erfolgreichen SQLite-Commit abfragbar.
- **Sichtbare Diagnosezustände:** Unvollständige Analysen sowie externe, nicht indexierte, unaufgelöste und laufzeitgebundene Ziele werden unterschieden.
- **Feste Konfiguration:** Der Server arbeitet mit einer konfigurierten Solution und Datenbank. Die Werkzeuge akzeptieren keine beliebigen Shellkommandos oder neu zu indexierenden Pfade.

Es stehen **neun MCP-Werkzeuge** bereit: sieben Abfragewerkzeuge sowie Neuindexierung und Statusabfrage.

## Voraussetzungen

- .NET 10 SDK und eine gebaute RepositoryAnalyzer-Anwendung.
- Pi mit MCP-Unterstützung; die Anbindung wurde mit Pi 1.5.2 geprüft.
- Eine vertrauenswürdige C#-Solution samt benötigter SDKs und wiederhergestellter Abhängigkeiten.
- Schreibzugriff auf das Datenbankverzeichnis für Neuindexierungen und Lesezugriff auf die Quellen.

Nur vertrauenswürdige Solutions indexieren: MSBuild-Projektauswertung kann Projektlogik ausführen und Build-Artefakte erzeugen. RepositoryAnalyzer bearbeitet die analysierten Quelldateien nicht.

Eine Datenbank enthält einen aktuellen Snapshot einer Solution. Ein vorhandener Index einer anderen Solution wird durch das MCP-Werkzeug nicht ersetzt.

## Registrierung in Pi

Die folgenden Pfade sind Beispiele und müssen angepasst werden. Die Datenbank muss noch nicht existieren.

```powershell
$analyzer = "C:\Tools\RepositoryAnalyzer"
$workdir = "D:\MeineCodebasis"
$solution = Join-Path $workdir "MeineSolution.sln"
$database = Join-Path $analyzer "artifacts\ziel-index.db"

dotnet build (Join-Path $analyzer "RepositoryAnalyzer.csproj")

# Falls die Ziel-Solution noch nicht wiederhergestellt wurde:
# dotnet restore $solution

# Dieses Verzeichnis bestimmt die projektlokale Pi-Konfiguration.
Set-Location $workdir

& (Join-Path $analyzer "scripts\Register-PiRepository.ps1") `
    -SolutionPath $solution `
    -DatabasePath $database

pi
```

Das Registrierungsskript legt den Eintrag `repository-analyzer` in `.pi/mcp.json` des aktuellen Arbeitsverzeichnisses an bzw. aktualisiert einen gleichnamigen Eintrag. Andere Einträge bleiben erhalten. Die globale Pi- und Modellkonfiguration wird nicht geändert.

Standardmäßig verwendet das Skript die Debug-DLL unter `bin/Debug/net10.0/RepositoryAnalyzer.dll`. Für eine andere gebaute DLL kann zusätzlich `-AnalyzerDll "<absoluter-DLL-Pfad>"` angegeben werden. Mit `-Name` lässt sich der Servername ändern.

In Pi:

1. Falls erforderlich, Pis Projektvertrauen für die vertrauenswürdige Codebasis bestätigen.
2. Mit `/mcp` die Verbindung und die verfügbaren Werkzeuge prüfen.
3. Bei einer bereits laufenden Sitzung nach Konfigurationsänderungen `/reload` ausführen.

Nach dem Project-Trust-Schritt ist die Verbindung auch mit `pi mcp list` im gleichen Arbeitsverzeichnis prüfbar. Pi startet und verwaltet den MCP-Prozess selbst; ein zusätzlicher manueller Serverstart ist nicht erforderlich.

Die Registrierung verwendet `exposure=direct`. Pi kann die Werkzeuge mit einem Serverpräfix anzeigen, beim Standardnamen beispielsweise `mcp__repository_analyzer__search_symbols`. Im Folgenden stehen die logischen Werkzeugnamen ohne dieses Präfix.

### Alternative: manuelle Konfiguration

Die Vorlage [examples/pi/mcp.example.json](examples/pi/mcp.example.json) kann für die lokale `.pi/mcp.json` verwendet werden. Alle Platzhalter sind durch absolute Pfade zu ersetzen:

```json
{
  "mcpServers": {
    "repository-analyzer": {
      "command": "dotnet",
      "args": [
        "<absoluter-Pfad-zu-RepositoryAnalyzer.dll>",
        "serve",
        "--solution", "<absoluter-Solution-Pfad>",
        "--database", "<absoluter-Datenbank-Pfad>"
      ],
      "exposure": "direct"
    }
  }
}
```

`dotnet` muss im PATH verfügbar sein. Keine Registrierung über einen Build-Aufruf verwenden: stdout ist für MCP-Nachrichten reserviert. Serverlogs und Analysediagnosen laufen über stderr.

Optional unterstützt der Server `--batch-size` zwischen 1 und 10.000, Standard 500. Diese Einstellung betrifft die Speicherung bei Neuindexierungen. Alle Batches gehören zu einer gemeinsamen Snapshot-Transaktion.

## Erste Neuindexierung und tägliche Verwendung

Ein möglicher erster Auftrag an Pi:

> Prüfe den Repository-Index mit get_index_status. Starte anschließend genau einmal reindex_repository. Merke dir die zurückgegebene Job-ID und prüfe den Fortschritt mit get_index_status, dieser Job-ID und projectLimit 1. Starte währenddessen keinen zweiten Job. Melde den Abschlussstatus, den Snapshot-Zeitpunkt und vorhandene Probleme.

Bei einer ersten Verwendung ohne Datenbank meldet die Statusabfrage `available: false`. Die Neuindexierung kann den Index anschließend anlegen. Ein vorheriger manueller Analyzer-Lauf ist nicht nötig.

Für eine konkrete Analyse empfiehlt sich dieser Ablauf:

1. `get_index_status`: verfügbare Projekte, Targets und Diagnosezustand prüfen.
2. `search_symbols`: einen passenden Einstiegspunkt suchen.
3. `get_definition`: Definition und Deklarationsorte prüfen.
4. `read_source`: den relevanten Ausschnitt lesen.
5. Je nach Aufgabe `find_references`, `get_callers`, `get_callees` oder `get_dependencies` verwenden.
6. Nach relevanten Änderungen ausdrücklich neu indexieren und die neuen Snapshot-IDs verwenden.

Beispielauftrag für Pi:

> Suche nach der Klasse OrderService. Wähle den passenden Projekt-/Target-Kontext, lies die Definition und die relevante Methode. Untersuche anschließend deren direkte Aufrufer. Lade nur die benötigten Quellcodeausschnitte.

## Gemeinsame Begriffe und Antwortregeln

### Identitäten

| Feld | Bedeutung und Herkunft |
| --- | --- |
| `symbolId` | ID einer indexierten Definition. Bei Suchtreffern steht sie im Feld `id`. |
| `targetId` | ID einer Zielbeschreibung aus einer Referenz- oder Aufrufantwort, z. B. `source.id` oder `target.id`. Ermöglicht auch das Weiterverfolgen lokaler Funktionen und anderer nicht separat indexierter Mitglieder. |
| `projectId` | Projekt-/Target-ID, z. B. aus Suchtreffern oder dem Projektkatalog der Statusabfrage. |
| `fileId` | ID einer indexierten Datei, z. B. aus `declarations.items[].fileId` oder einer Beziehungs-Quellstelle. |
| `snapshot` | Optionales Argument mit der zuvor erhaltenen `snapshot.id`, um Folgeabfragen an denselben Indexstand zu binden. |
| `jobId` | ID einer Neuindexierung. Sie stammt aus `reindex_repository` und ist innerhalb der aktuellen Serversitzung gültig. |

IDs werden aus Antworten übernommen und nicht aus Klassen- oder Dateinamen zusammengesetzt. Gleiche Symbolnamen können je Überladung, Projekt oder Target unterschiedliche IDs besitzen.

### Pagination und Snapshot

Die paginierten Abfragewerkzeuge verwenden grundsätzlich:

| Argument | Standard | Zulässiger Bereich / Verhalten |
| --- | --- | --- |
| `limit` | `20` | `1..100` Ergebnisse pro Seite |
| `offset` | `0` | `0..100000`; Startposition innerhalb der Ergebnisliste |
| `snapshot` | nicht gesetzt | Bei Angabe muss der gespeicherte Snapshot noch dieselbe ID besitzen. |

Eine typische Seitenantwort enthält `snapshot`, `items`, `offset`, `limit` und `hasMore`. Für die nächste Seite wird `offset` um `limit` erhöht. Die erhaltene Snapshot-ID sollte dabei mitgegeben werden. Nach einem Snapshot-Wechsel ist die betroffene Suche neu zu beginnen.

Der Snapshot enthält `id`, `createdAtUtc`, `hasCompletenessIssues` und `freshness`. Ein Wert `hasCompletenessIssues: true` bedeutet, dass Compiler-, Workspace-, Projekt- oder Graphprobleme gemeldet wurden. Er macht nicht jede vorhandene Information unbrauchbar, muss aber bei der Interpretation berücksichtigt werden.

Es gibt keine Git-/Hash-Aktualitätserkennung. `freshness` lautet deshalb `not_checked`. Ein vorhandener Snapshot ist nicht automatisch ein Nachweis, dass die aktuellen Dateien unverändert sind.

Die MCP-Werkzeuge liefern JSON als Text und bei erfolgreichen Aufrufen zusätzlich als strukturierten Inhalt. Werkzeugfehler werden mit `isError: true` gemeldet. Antworten über 64 KiB werden abgewiesen; dann kleinere Limits oder Ausschnitte anfordern.

## Die neun MCP-Aufrufe

Die JSON-Beispiele zeigen jeweils die Werkzeugargumente, keine vollständigen MCP-Protokollnachrichten. Werte in spitzen Klammern sind Platzhalter für zuvor zurückgegebene IDs.

### 1. `search_symbols` – Symbole suchen

Sucht Definitionen über SQLite FTS5. Durchsucht werden Name, qualifizierter Name, Signatur, Namespace und enthaltender Typ. Ergebnisse enthalten unter anderem Symbol-ID, Projekt-ID, Projektname, Target Framework, Signatur und Symbolart.

**Argumente:** `query` ist erforderlich. Optional sind `projectId`, `limit`, `offset` und `snapshot`.

```json
{
  "query": "name:OrderService*",
  "limit": 20
}
```

`query` ist ein FTS5-Ausdruck. Beispiele sind `OrderService`, `name:Execute*` und `namespace:Billing`. Präfixsuche benötigt `*`. Beliebige Teilstrings und eine automatische Zerlegung von CamelCase sind nicht implementiert.

Ohne `projectId` werden alle Projekt-/Target-Kontexte durchsucht. Zur Auswahl einer bestimmten Überladung oder eines Targets die Signatur und Projektangaben prüfen und anschließend die entsprechende `id` übernehmen.

### 2. `get_definition` – Definition abrufen

Liefert die Metadaten einer Definition, ihre Deklarationsorte und zugehörige direkte Vererbungs-, Override- und Implementierungsbeziehungen in beiden Richtungen. Partielle Typen und Methoden können mehrere Deklarationsorte besitzen.

**Argumente:** `symbolId` ist erforderlich. Optional sind `limit`, `offset`, `relationshipOffset` und `snapshot`.

```json
{
  "symbolId": "<Symbol-ID-aus-der-Suche>",
  "limit": 20
}
```

Die Antwort enthält `symbol`, `declarations` und `relationships`. Die beiden Listen sind separat paginiert: `offset` gilt für Deklarationsorte, `relationshipOffset` für Beziehungen; beide beginnen standardmäßig bei 0 und verwenden `limit`.

Quellorte enthalten Datei-ID, Pfad, Zeilen/Spalten und UTF-16-Span. Der eigentliche Quelltext wird gezielt mit `read_source` geladen.

### 3. `find_references` – Verwendungen finden

Liefert gespeicherte, exakt gebundene Verwendungen eines Symbols oder einer Zielbeschreibung mit Quellkontext und Quellstelle. Projektübergreifende Verwendungen sind enthalten.

**Argumente:** Genau eines von `symbolId` oder `targetId` angeben. Optional sind `projectId`, `limit`, `offset` und `snapshot`.

```json
{
  "symbolId": "<Symbol-ID>",
  "projectId": "<optionale-konsumierende-Projekt-ID>",
  "limit": 20
}
```

`projectId` beschränkt die konsumierenden Projekte, nicht das Projekt der gesuchten Definition. Ohne Filter werden alle gespeicherten Verwendungen zurückgegeben. Mehrdeutige Kandidaten gelten nicht als sichere Verwendung einer einzelnen Definition.

Das Beispiel funktioniert ohne Projektfilter, wenn das Feld `projectId` vollständig weggelassen wird.

### 4. `get_callers` – Aufrufer ermitteln

Liefert direkte eingehende Aufrufstellen des angegebenen Ziels. Die Antwort enthält tatsächlichen Caller, Ziel, Quellstelle, Aufrufart und Bindungsmarkierungen. Lokale Funktionen und Lambdas bleiben von ihrer äußeren Methode unterscheidbar.

**Argumente:** Genau eines von `symbolId` oder `targetId` angeben. Optional sind `limit`, `offset` und `snapshot`.

```json
{
  "symbolId": "<Symbol-ID-der-aufgerufenen-Methode>",
  "limit": 20
}
```

Die Auswertung beruht auf statischen Compilerbindungen. Sie ist keine Laufzeit-Aufzeichnung und erweitert virtuelle Aufrufe nicht automatisch auf sämtliche möglichen Implementierungen.

### 5. `get_callees` – Aufgerufene Methoden ermitteln

Liefert direkte ausgehende Aufrufstellen eines Quellsymbols oder Quelltargets. Auch externe, unaufgelöste und laufzeitgebundene Ziele bleiben sichtbar.

**Argumente:** Genau eines von `symbolId` oder `targetId` angeben. Optional sind `limit`, `offset` und `snapshot`.

```json
{
  "symbolId": "<Symbol-ID-der-aufrufenden-Methode>",
  "limit": 20
}
```

Mit einer zuvor erhaltenen `targetId` lässt sich beispielsweise eine nicht separat als Definition indexierte lokale Funktion weiterverfolgen. Eine vollständige transitive Aufrufkette wird bei Bedarf durch mehrere gezielte Aufrufe aufgebaut.

### 6. `get_dependencies` – Projektabhängigkeiten abrufen

Liefert Projektkanten mit Source-/Target-Projekt, Target Frameworks, Auflösungszustand, Aliasen und `embedInteropTypes`.

**Argumente:** Alle optional: `projectId`, `direction`, `limit`, `offset` und `snapshot`. `direction` ist standardmäßig `outgoing`; alternativ ist `incoming` zulässig.

```json
{
  "projectId": "<Projekt-ID>",
  "direction": "outgoing",
  "limit": 20
}
```

- `outgoing`: Von welchen Projekten hängt das ausgewählte Projekt ab?
- `incoming`: Welche Projekte hängen vom ausgewählten Projekt ab?
- Ohne `projectId`: alle gespeicherten Projektkanten; zum ersten Überblick ist `{}` zulässig.

Es handelt sich um ausgewertete Roslyn-Projektreferenzen, nicht um einen vollständigen NuGet-Paketbaum oder reine MSBuild-Buildreihenfolge-Abhängigkeiten ohne Assemblyreferenz. Aliase sind pro Kante auf 100 begrenzt; `hasMoreAliases` kennzeichnet weitere Einträge.

### 7. `read_source` – Relevanten Quellcode laden

Liest einen begrenzten Ausschnitt einer im Index registrierten Datei. Freie Dateipfade werden nicht akzeptiert. Auch indexierte verknüpfte Quellen außerhalb der Repository-Wurzel sind über ihre Datei-ID erreichbar.

**Argumente:** `fileId` ist erforderlich. Optional sind `startLine` (Standard 1), `lineCount` (Standard 80) und `snapshot`.

```json
{
  "fileId": "<Datei-ID-aus-einem-Deklarationsort>",
  "startLine": 120,
  "lineCount": 60
}
```

Grenzen: `startLine` zwischen 1 und 2.000.000; `lineCount` zwischen 1 und 200; maximal 8.000 Zeichen pro Aufruf; maximal 16 MiB Dateigröße. Bei Zeichenbegrenzung enthält die Antwort `truncated: true`.

Die Antwort enthält Zeilennummern und Text. Gelesen wird die **aktuelle Datei**. Der Inhalt wird nicht gegen den indexierten Snapshot geprüft und trägt deshalb `sourceVersion: "current_file_not_verified_against_index"`. Das optionale `snapshot` sichert nur den verwendeten Indexstand ab, nicht den Dateitext. Nach Codeänderungen können die gespeicherten Positionen veraltet sein.

Die bei der Analyse verwendete Kodierung wird gespeichert, einschließlich projektseitiger Angaben wie `CodePage=1252`. Beim Lesen hat ein vorhandener BOM Vorrang. Die Antwort nennt `encoding` und `encodingSource`. Bei älteren Indizes ohne Kodierungsmetadaten wird UTF-8 mit BOM-Erkennung verwendet. Für andere Kodierungen muss der Index über `reindex_repository` neu erstellt werden; ungültige Zeichenfolgen liefern einen Fehler statt beschädigten Text. SQLite-Schema 1 bleibt lesbar und wird beim nächsten erfolgreichen Indexieren transaktional auf Schema 2 aktualisiert.

### 8. `reindex_repository` – Neuindexierung starten

Startet die Analyse der konfigurierten Solution in einem separaten lokalen Analyzer-Prozess und gibt sofort eine Job-ID zurück.

**Argumente:** Keine.

```json
{}
```

Die Antwort enthält unter anderem `id`, `status`, `phase` und `startedAtUtc`. Die zurückgegebene `id` wird als `jobId` an `get_index_status` übergeben.

Pro Datenbank ist ein Job aktiv. Ein erneuter Start derselben Serverinstanz währenddessen liefert dieselbe Job-ID zurück. Ein konkurrierender Start einer anderen Serverinstanz wird über eine Datenbanksperre abgewiesen.

Der bisherige Snapshot bleibt während des Jobs lesbar. Ein neuer Stand wird erst mit der gemeinsamen SQLite-Transaktion veröffentlicht. Ein erfolgreicher Commit ersetzt den bisherigen Snapshot. Lade- oder Schreibfehler vor der Veröffentlichung erhalten den bisherigen Stand.

Es gibt keinen automatischen Start aufgrund von Quelländerungen und kein separates Abbruch-Werkzeug. Beim regulären Serverende wird ein laufender Worker abgebrochen; gegebenenfalls wird sein Prozessbaum nach einer begrenzten Wartezeit beendet.

### 9. `get_index_status` – Index und Jobstatus prüfen

Liefert den verfügbaren Snapshot, seinen Diagnosezustand, einen paginierten Projekt-/Target-Katalog und den letzten Neuindexierungsjob dieser Serversitzung.

**Argumente:** Alle optional: `jobId`, `projectLimit` (Standard 20) und `projectOffset` (Standard 0). Für den Projektkatalog gelten 1..100 Einträge und Offset 0..100000.

```json
{
  "jobId": "<ID-aus-reindex_repository>",
  "projectLimit": 1
}
```

Zum ersten Überblick kann `{}` verwendet werden. Eine unbekannte `jobId` ergibt einen Werkzeugfehler. Eine fehlende oder nicht lesbare Datenbank wird in der Statusantwort als nicht verfügbar gemeldet; Jobinformationen können trotzdem vorliegen.

Wichtige Antwortfelder:

| Feldpfad | Bedeutung |
| --- | --- |
| `snapshot.available` | Ist ein passender Snapshot verfügbar? |
| `snapshot.snapshot.id` | ID des verfügbaren Indexstands, falls vorhanden |
| `snapshot.snapshot.hasCompletenessIssues` | Wurden Vollständigkeitsprobleme gemeldet? |
| `snapshot.projects.items` | Projekt-IDs, Namen, Targets, Status und Compilerfehler-/Warnungszahlen |
| `snapshot.workspaceFailures` | Zahl gespeicherter Workspace-Failures |
| `job` | Letzter Job oder `null`, wenn diese Serversitzung noch keinen Job besitzt |
| `job.status`, `job.phase` | Abschlusszustand bzw. laufende Arbeitsphase |
| `job.completedProjects`, `job.totalProjects`, `job.rowsWritten` | Fortschritt |
| `job.error`, `job.exitCode` | Fehlertext bzw. Prozess-Exitcode, falls verfügbar |
| `job.snapshotCreatedAtUtc` | Bestätigter Snapshot-Zeitpunkt nach erfolgreicher Veröffentlichung |

Der Zustand wird abgefragt; es gibt keine automatische Benachrichtigung über einen späteren Abschluss. Die Statusabfrage besitzt kein `snapshot`-Argument, da sie den aktuellen verfügbaren Stand meldet. Jobhistorie über Serverneustarts wird nicht gespeichert, der SQLite-Snapshot bleibt dagegen erhalten.

## Jobzustände und Bindungszustände richtig lesen

### Neuindexierung

| `job.status` | Bedeutung |
| --- | --- |
| `running` | Job läuft. Phasen sind `queued`, `loading`, `analyzing` und `writing`. |
| `completed` | Neuer Snapshot bestätigt, keine gemeldeten Vollständigkeitsprobleme. |
| `completed_with_issues` | Neuer Snapshot bestätigt, aber Compiler-/Workspace-/Projekt-/Graphprobleme vorhanden. |
| `failed` | Keine bestätigte erfolgreiche Neuindexierung. Fehler und verfügbaren Snapshot prüfen. |

Abgeschlossene Jobs besitzen die Phase `finished`. **Exitcode 1 allein bedeutet nicht, dass die Speicherung fehlgeschlagen ist:** Auch ein erfolgreich gespeicherter unvollständiger Index kann diesen Exitcode liefern. Maßgeblich sind Jobstatus und bestätigter Snapshot.

### Beziehungsziele

| `resolution` | Bedeutung |
| --- | --- |
| `Indexed` | Mit einer indexierten Definition und deren Projekt-/Symbol-ID verknüpft. |
| `SourceNotIndexed` | Quellmember außerhalb des Definitionenumfangs, z. B. Property, Feld, lokale Funktion, Lambda oder generiertes Mitglied. |
| `External` | Externes Metadatensymbol; Beschreibung und gegebenenfalls Assemblyidentität sind erhalten. |
| `Unresolved` | Bindung fehlerhaft oder mehrdeutig; Grund und gegebenenfalls Kandidaten bleiben erhalten. |
| `RuntimeBound` | Konkreter Member ist statisch nicht bestimmbar, z. B. dynamischer Aufruf, Funktionszeiger oder `new T()`. |
| `PendingProject` | Noch nicht abschließend verknüpft; gilt als Vollständigkeitsproblem. |

Aufrufstellen können zusätzlich `dispatch` mit `Static`, `Virtual`, `Delegate` oder `Runtime` und `isImplicit` enthalten. Kandidatenlisten werden pro Ziel auf zehn Einträge begrenzt; `hasMoreCandidates` zeigt weitere Kandidaten an.

## Häufige Probleme und Grenzen

| Situation | Vorgehen |
| --- | --- |
| Server erscheint nicht in Pi | Gleiches Arbeitsverzeichnis wie bei der Registrierung verwenden; `.pi/mcp.json`, Project Trust und `/reload` prüfen. |
| Server kann nicht starten | `dotnet`, gebaute DLL und konfigurierte absolute Pfade prüfen. Logs stehen auf stderr. |
| Noch kein Index vorhanden | `reindex_repository` starten und die Job-ID bis zum Abschluss abfragen. |
| Unvollständiger Index | Status, Projektfehler und Workspace-Meldungen berücksichtigen; vorhandene Treffer als bestmöglichen Stand behandeln. |
| Snapshot hat gewechselt | Neue Suche starten, IDs erneut auswählen und die aktuelle Snapshot-ID verwenden. |
| Quellposition passt nach Änderungen nicht mehr | Neu indexieren; `read_source` liest bereits die aktuelle Datei. |
| Symbol nicht gefunden | Schreibweise/FTS5-Präfix prüfen, Projekt-/Target-Auswahl prüfen und gegebenenfalls neu indexieren. |
| Antwort zu groß | Kleinere Seiten oder Quellcodeausschnitte anfordern. |
| Neuindexierung als `failed` beendet | `job.error`, `job.exitCode` und den weiterhin verfügbaren Snapshot prüfen. |

Der Graph beschreibt statische Compilerbindungen. Es gibt keine Laufzeit- oder Datenflussanalyse, keine automatische Auflösung aller virtuellen Implementierungen und keinen vollständigen Graphen jedes beim Compiler-Lowering erzeugten Aufrufs. Dokumentationskommentare und Reflexionsstrings werden nicht als Referenzen durchsucht. Generierter Code wird nach den dokumentierten Regeln aus der Definitionen-/Quellverwendungsanalyse ausgeschlossen; referenzierte generierte Ziele bleiben als Beschreibungen erkennbar.

Der Index wird während der Analyse weiterhin im Worker-RAM aufgebaut und anschließend in SQLite-Batches geschrieben. Eine inkrementelle Aktualisierung, zusätzliche Git-/Datei-Hash-Aktualitätsprüfung, Embeddings und eine dauerhafte Jobhistorie sind nicht implementiert.

## Weiterführende Dateien

- [README.md](README.md): Architektur, Extraktionsregeln, SQLite und Testaufrufe.
- [scripts/Register-PiRepository.ps1](scripts/Register-PiRepository.ps1): projektlokale Registrierung.
- [examples/pi/repository-tools.md](examples/pi/repository-tools.md): übernehmbare Hinweise für Pi.
- [docs/phase-3-pi.md](docs/phase-3-pi.md): Implementierungs- und Validierungsprotokoll.
