# RepositoryAnalyzer

Eine eigenständige Anleitung zu Merkmalen, Einrichtung und allen neun MCP-Werkzeugen steht in [RepositoryAnalyzer-MCP.md](RepositoryAnalyzer-MCP.md).

Lokales .NET-10-Konsolentool zur semantischen Analyse vertrauenswürdiger C#-Solutions. Es lädt die Solution, gibt Compilerdiagnostik aus und erfasst Definitionen, Projektabhängigkeiten, Symbolreferenzen sowie Aufruf-, Vererbungs- und Implementierungsbeziehungen. Der Index wird optional als SQLite-Snapshot mit FTS5 gespeichert. Ein lokaler MCP-Server stellt Pi sieben Abfragewerkzeuge sowie Neuindexierung und Statusabfrage bereit. Embeddings sind noch nicht integriert.

## Ausführen

```powershell
dotnet build
dotnet run --no-build --no-launch-profile -- "<solution-path>"
dotnet run --no-build --no-launch-profile -- "<solution-path>" --database "<index-path.db>" --batch-size 500
```

`--no-launch-profile` verhindert die Verwendung des vorhandenen lokalen Demo-Profils. Der Produktivcode enthält keinen vorgegebenen Solution-Pfad. Für die analysierte Solution müssen SDKs, Referenzpakete und gegebenenfalls bereits wiederhergestellte Abhängigkeiten vorhanden sein. MSBuild-Auswertung kann Projektlogik ausführen und Build-Artefakte erzeugen; nur vertrauenswürdige Solutions verwenden. Der Analyzer schreibt keine analysierten Quelldateien und verwendet keine KI-/Cloud-Dienste.

Ohne `--database` bleibt es bei der bisherigen Analyseausgabe. Mit `--database` wird der Snapshot nach der Analyse und der projektübergreifenden Verknüpfung gespeichert; fehlende Ausgabeverzeichnisse werden angelegt. `--batch-size` ist optional (Standard 500, zulässig 1 bis 10.000) und erfordert `--database`. Jede Datenbank enthält einen aktuellen Snapshot; erneutes Speichern ersetzt dessen Daten atomar. Die Ausgabedatei darf keine analysierte Solution-, Projekt- oder Quelldatei sein.

Die Ausgabe enthält pro Projekt maximal zehn Compilerfehler, fünf Compilerwarnungen, Symbolzahlen und bis zu drei Beispiele je Symbolart. Abschließend folgen die Zahlen der Beziehungen und ihrer Auflösungszustände, bis zu fünf unaufgelöste Ziele je Projekt mit Quellposition, Workspace-Diagnosen, Laufzeit und der maximale Prozess-Arbeitssatz.

Exitcodes: `0` bei erfolgreicher Analyse und gegebenenfalls Speicherung ohne gemeldete Vollständigkeitsprobleme; `1` bei Lade-/Analyse-/Speicherfehlern, Compilerfehlern, Workspace-Failures, unaufgelösten Beziehungen, nicht unterstützten Projekten oder leerer Solution; `2` bei ungültigen Argumenten/fehlender Solution; `130` bei Abbruch mit Strg+C. Compilerwarnungen allein führen nicht zu Exitcode 1. Sicherheitsdiagnosen werden unverändert ausgegeben; Workspace-Failures führen auch bei null Compilerfehlern zu einem als unvollständig markierten Index. Ein strukturell gültiger unvollständiger Index wird auf Wunsch ebenfalls gespeichert, behält aber seine Diagnosezustände und Exitcode 1. Eine Speicherbestätigung erscheint erst nach erfolgreichem Commit.

## Modelle und Extraktionsregeln

- `Program.cs`/`AnalyzerOptions.cs` validieren Argumente und registrieren MSBuild vor dem Aufruf der Analyse. `Analysis/` trennt Laden, Projektanalyse, Identitäten, Orchestrierung und Ausgabe. `Extraction/` enthält den Roslyn-Extractor, `Models/` enthält ausschließlich Daten ohne Roslyn-Objekte oder Quelltextkopien. `Storage/` enthält SQLite-Schema und Persistenz. `Integration/` enthält MCP-Host, begrenzte Abfragen und die Steuerung des separaten Indexierungsprozesses.
- `ProjectEntry` repräsentiert einen Projekt-/Target-Kontext und enthält die dazu gebundenen Symbole. Die Identität berücksichtigt relativen Projektpfad, Projektname, Sprache, Assembly, Framework-Attribut, C#-Sprachversion, Präprozessorsymbole, OutputKind und Plattform. Keine Roslyn-ProjectId wird persistiert. `TargetFramework` ist der Frameworkname aus `TargetFrameworkAttribute`, z. B. `.NETCoreApp,Version=v10.0`; bei fehlendem Attribut ist er `null` und die Ausgabe zeigt `<unknown>`.
- `SymbolEntry` enthält Dokumentations-ID, qualifizierten Namen, semantisch aufgelöste Signatur einschließlich Rückgabetyp, Art, Sichtbarkeit, Namespace, enthaltenden Typ und Verweise auf Deklarationen. Überladungen werden über ihre Dokumentationssignatur unterschieden. Identitäten sind zusätzlich nach Projekt-/Target-Kontext und bei dateilokalen Typen nach Datei abgegrenzt. Dokumentations-IDs sind dadurch keine globalen Primärschlüssel. Bei unzulässig mehrfach deklarierten Signaturen erhalten die einzelnen Deklarationen deterministisch unterscheidbare IDs; ihre gemeinsame Bindung bleibt mehrdeutig. Der unvollständige Index bleibt einschließlich gesunder Projekte speicherbar.
- `RepositoryIndex.Files` und `.Declarations` teilen Quelldateien und identische Deklarationsorte zwischen Targets. Roslyns vorhandene Inhaltsprüfsumme und Quelltextkodierung unterscheiden Varianten derselben Datei; sie dienen hier der Identität des analysierten Stands. Der zusätzliche Git-/Datei-Hash-Schritt wurde auf Benutzerwunsch übersprungen; es gibt keine automatische Aktualitätserkennung. Symbolidentitäten bleiben bei unveränderter logischer Signatur stabil; Deklarationsidentitäten gehören zum jeweiligen Dateiinhalt und seiner Kodierung.
- Die Pfadbasis ist das nächste übergeordnete Verzeichnis mit `.git` (Verzeichnis oder Worktree-Datei), ersatzweise das Solution-Verzeichnis. Verknüpfte Quellen außerhalb dieser Basis können `../` im relativen Pfad enthalten. Eine Verschiebung der Pfadbasis oder eine Umbenennung von Projekten kann Identitäten ändern.
- Partielle Typen und Methoden erhalten mehrere Deklarationsorte. Bereiche stammen aus `DeclaringSyntaxReferences.GetSyntax().Span`, umfassen die gesamte Deklaration und verwenden UTF-16-Offsets wie Roslyn. Zeilen und Spalten sind 1-basiert, Endpositionen exklusiv. `#line` ändert die gespeicherten physischen Positionen nicht. Namespace-Vorfahren werden mit erfasst, der globale Namespace wird ausgelassen.
- Enthalten sind Klassen, Interfaces, Structs, Records, Enums, Delegates, verschachtelte und dateilokale Typen sowie explizite gewöhnliche Methoden, Konstruktoren, Destruktoren, Operatoren und Konvertierungen. Zugriffsmethoden von Properties/Events, lokale Funktionen, Lambdas, synthetische Methoden und der implizite Programmeinstieg bei Top-Level-Code werden nicht als eigene Methoden indexiert.
- Generierter Code wird ausgeschlossen: Source-Generator-Bäume außerhalb der regulären Projekt-Dokumente, Dateien unter `obj`/`bin` innerhalb der Pfadbasis, Endungen `.g.cs`, `.g.i.cs`, `.generated.cs`, `.designer.cs` sowie Dateien mit `<auto-generated` in führenden Kommentaren. Das ist eine dokumentierte Heuristik; nicht markierter generierter Code kann enthalten bleiben und entsprechend benannter Benutzer-Code kann ausgeschlossen werden. Die Zahl ausgeschlossener Bäume erscheint pro Kontext. Bei partiellen Symbolen bleiben die nicht generierten Deklarationen erhalten.
- Externe Typen und Methoden aus Frameworks, NuGet-Paketen oder referenzierten Assemblies werden nicht als eigene Definitionen übernommen. Sie bleiben als beschriebene Ziele der Beziehungen erhalten. Kompilierungen mit Fehlern liefern bestmögliche Symbole und bleiben als unvollständig gekennzeichnet.
- Projekte werden nacheinander analysiert. Compilations werden nicht im Index gehalten; Roslyn kann intern Workspace-Caches verwenden. Der Gesamtindex wird weiterhin vollständig im Speicher aufgebaut. Der SQLite-Writer projiziert danach die Daten zeilenweise in begrenzte Batches; er erzeugt keine zweite vollständige serialisierte Indexkopie. Die Skalierung auf die produktive Solution wurde noch nicht gemessen.

## Beziehungen und Auflösung

`ProjectEntry.Relationships` enthält Projektabhängigkeiten, ein Zielverzeichnis (`Targets`), Referenzstellen (`References`), Aufrufe (`Calls`) und Vererbungs-/Implementierungskanten (`Inheritance`). `RepositoryIndex.ReferenceSites` teilt physische Quellspannen zwischen Targets und Beziehungstypen. Jede Kante gehört zu einem Projekt-/Target-Kontext und besitzt eine reproduzierbare ID. Gleiche Quellstellen dürfen je Target unterschiedlich gebundene Ziele besitzen.

Projektabhängigkeiten stammen aus Roslyns ausgewerteten `ProjectReferences`, einschließlich tatsächlicher Targetauswahl, Aliase und `EmbedInteropTypes`. Sie bilden die Kompilierungsabhängigkeiten der geladenen Solution ab. Ein vollständiger NuGet-Abhängigkeitsbaum und reine MSBuild-Buildreihenfolge-Abhängigkeiten ohne Assemblyreferenz sind damit nicht erfasst. Metadatenreferenzen werden weiterhin gezählt; referenzierte externe Symbole enthalten die vollständige Assemblyidentität.

Der Extractor verwendet pro Datei ein SemanticModel für Namen/Typausdrücke und läuft einmal durch die Operation-Bäume der Bodies und Initialisierungen. Referenzen umfassen auch Properties, Felder, Events, Parameter, lokale Variablen und Methodengruppen. Benannte Tupelfelder und anonyme Properties bleiben als Quellmember außerhalb des Definitionenkatalogs erhalten. Deklarationsnamen, einschließlich Tupel-Labels und expliziter anonymer Propertynamen, werden nicht als Verwendung gewertet. Kommentare, XML-Dokumentationsverweise, deaktivierter Präprozessorcode und Reflexionsziele aus Strings werden nicht durchsucht. Eine Methodengruppe kann auf mehrere Definitionen verweisen, ohne eine Aufrufkante zu erzeugen.

Aufrufkanten erfassen normale und generische Methoden, reduzierte Extension-Methoden, explizite und zieltypisierte Konstruktion, Konstruktorinitialisierungen einschließlich Primary Constructors von Klassen und Records, benutzerdefinierte Operatoren/Konvertierungen und die im Operation-Baum enthaltenen impliziten Aufrufe. Benannte Aufrufe erzeugen eine Referenz am Methodennamen; die separate Aufrufkante behält den ganzen Aufrufbereich. Verschachtelte Aufrufe und reine Methodengruppen bleiben getrennt erhalten. `nameof` erzeugt keine Aufrufe. Lokale Funktionen und Lambdas bleiben als tatsächliche Caller unterscheidbar; sie werden nicht dem äußeren Methoden-Caller zugeschlagen. Feld-/Propertyinitialisierungen behalten ihren eigenen Quellkontext. Die dortigen Ziele sind Hilfsbeschreibungen, keine zusätzlichen Einträge im bisherigen Definitionenkatalog.

Der Graph beschreibt die **statische Bindung**: virtuelle und Interface-Aufrufe verweisen auf das von Roslyn gebundene Mitglied und tragen `Virtual`. Eine mögliche Laufzeitimplementierung wird nicht geraten. Delegataufrufe tragen `Delegate` und verweisen auf `Invoke`; die gespeicherte Delegateinstanz wird nicht nachverfolgt. Dynamische Aufrufe, Funktionszeiger und `new T()` sind `RuntimeBound`. Sie bleiben als Aufrufstellen sichtbar und gelten nicht als Bindungsfehler. Keine Laufzeit-/Datenflussanalyse ist implementiert. Property-/Eventzugriffe werden als Symbolreferenzen erfasst; nicht jeder vom Compiler später erzeugte Zugriffsmethoden-, Await-, Foreach- oder Dispose-Aufruf ist eine eigene Aufrufkante.

Vererbungskanten enthalten den direkten Basistyp (auch implizite Framework-Basistypen), direkte Interfaces einschließlich Interfacevererbung, Methoden-/Property-/Event-Overrides sowie implizite und explizite Interface-Mitgliedimplementierungen. Transitive Basistyp- und Interfaceverbindungen können daraus abgeleitet werden. Implementierungen, die unverändert von einem Basistyp stammen, werden nicht nochmals für jeden abgeleiteten Typ gespeichert. Deklariert der Basistyp das Interface selbst nicht, entsteht die Kante vom Basismitglied zum Interfacemitglied mit der Deklaration des abgeleiteten Typs als Quellort. Der Quellort einer solchen Kante ist eine beibehaltene Deklaration des Quellsymbols, bei partiellen Typen gegebenenfalls die erste passende Deklaration.

Ein Ziel hat einen der folgenden Zustände:

| Zustand | Bedeutung |
| --- | --- |
| `Indexed` | Mit `ProjectId` und `SymbolId` einer indexierten Definition verknüpft |
| `SourceNotIndexed` | Quellmember mit bekannter Projektzuordnung, aber außerhalb des Definitionenumfangs, z. B. Feld, lokale Funktion, generiertes oder synthetisches Mitglied |
| `External` | Metadatensymbol außerhalb der analysierten Quellprojekte; Name, Signatur, Art, Dokumentations-ID und Assemblyidentität bleiben erhalten |
| `Unresolved` | Fehlerhafte/mehrdeutige Bindung oder nicht verknüpfbares Quellziel; Grund und gegebenenfalls Kandidaten bleiben erhalten |
| `RuntimeBound` | Sprachkonstrukt mit Laufzeitbindung ohne statisch bestimmbaren konkreten Member |
| `PendingProject` | Zwischenzustand vor dem abschließenden projektübergreifenden Verknüpfen; darf nicht als vollständiger Index ausgegeben werden |

Generische Konstruktionen behalten ihre gebundene Signatur, verweisen aber auf die ursprüngliche Definition. Partielle Methoden und reduzierte Extensions werden vor dem Verknüpfen normalisiert. Lexikalische Symbole erhalten zusätzlich den Deklarations-/Quellort und den enthaltenden Kontext: Dokumentations-IDs allein unterscheiden insbesondere Lambdas und lokale Funktionen nicht zuverlässig.

Die Zuordnung referenzierter Quellsymbole nutzt Roslyns Assembly-zu-Projekt-Abbildung, keinen Vergleich nur nach Assemblynamen. `Analysis/RelationshipLinker.cs` verbindet anschließend die Daten unabhängig von der Analyse-Reihenfolge mit den endgültigen Projekt-/Symbol-IDs. Bei direkter Nutzung von `CompilationAnalyzer` muss nach dem Sammeln aller `ProjectEntry`-Ergebnisse `RelationshipLinker.Resolve(index)` aufgerufen werden. Der CLI-Runner erledigt dies automatisch. Vom Extraktor erkannte Bindungsfehler tragen `HasBindingError` und bleiben auch beim erneuten Verknüpfen `Unresolved`; fehlende Projektdefinitionen können nach ihrer Aufnahme erneut aufgelöst werden. Fehlende/fehlerhafte Projekte, Bindungsfehler und verbleibende Zwischenzustände machen den Gesamtindex unvollständig. Roslyn-Objekte werden nur während der jeweiligen Projektextraktion gehalten.

## SQLite und FTS5

Die zusätzliche Abhängigkeit ist [Microsoft.Data.Sqlite 10.0.16](https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.16) einschließlich der nativen SQLite-Bibliothek. Bestehende Paketversionen wurden beibehalten. Im Betrieb wird kein SQLite-Server oder Cloud-Dienst benötigt.

`SqliteIndexStore.Save(index, databasePath, options, cancellationToken)` speichert sämtliche vorhandenen Modellfelder einschließlich geordneter Präprozessorsymbole, partieller Deklarationsorte, Alias-/Interop-Metadaten, Kandidatenlisten, Quellpositionen, Aufrufarten und Diagnosezuständen. Die Datenbank enthält folgende fachliche Tabellen:

| Tabellen | Inhalt |
| --- | --- |
| `repository_metadata`, `workspace_issues` | Solution/Wurzel, Erstellzeit, Analysedauer, Prozessspitze, Vollständigkeitszustand und Workspace-Meldungen |
| `projects`, `project_defines` | Projekt-/Target-Kontexte, Compilerfehler-/Warnungszahlen, Status, Fehlertext, Ausschlusszahlen und Defines |
| `files`, `declarations`, `reference_sites` | Dateipfade, Inhaltsprüfsummen, Quelltextkodierungen und physische UTF-16-Quellspannen; keine Volltextkopien |
| `symbols`, `symbol_declarations` | Definitionen und geordnete Deklarationszuordnungen |
| `project_dependencies`, `dependency_aliases` | Aufgelöste bzw. fehlgeschlagene Projektverbindungen und Aliase |
| `symbol_targets`, `target_candidates` | Kontextgebundene Ziele, externe Beschreibungen, Bindungszustände und Kandidaten |
| `symbol_references`, `calls`, `inheritance` | Referenzen und semantische Kanten mit Quellstellen |
| `symbol_fts` | FTS5-Suche über Name, qualifizierten Namen, Signatur, Namespace und enthaltenden Typ |

Fremdschlüssel prüfen auch die Zugehörigkeit eines referenzierten Targets zum konsumierenden Projekt und eines indexierten Symbols zu seinem Zielprojekt. Indizes unterstützen Referenz-, Caller-/Callee- und Vererbungsabfragen. Ein vollständiges erneutes Laden des Datenmodells ist noch nicht implementiert; Pi-Abfragen lesen gezielt aus den Tabellen.

Der Writer verwendet wiederverwendete parametrisierte INSERT-Befehle in Zeilenbatches und **eine gemeinsame Transaktion für den gesamten Snapshot**. Die Batchgröße ist keine Commit-Grenze. Das entspricht dem [Bulk-Insert-Verfahren für Microsoft.Data.Sqlite](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/bulk-insert). Schemaanlage, Ersatz der alten Zeilen, FTS5-Neuaufbau und Bereitschaftsmetadaten werden gemeinsam veröffentlicht. Fremdschlüssel und FTS5-Inhaltskonsistenz werden vor dem Commit geprüft. Ein Fehler oder Abbruch vor dem Commit erhält den vorherigen Snapshot einschließlich Suchindex. Nach einem fehlgeschlagenen allerersten Schreiben kann eine leere SQLite-Datei ohne freigegebenen Snapshot verbleiben; der Reader akzeptiert sie nicht als fertigen Index.

WAL erlaubt laufenden Lesetransaktionen, den bisherigen Stand weiterzulesen. Neue Leser sehen nach dem Commit den neuen Stand. Der Writer verwendet `synchronous=FULL` und aktiviert Fremdschlüssel. WAL-/SHM-Nebendateien können während geöffneter Verbindungen auftreten. `application_id` (`RAIX`) und `user_version` (aktuell 2) kennzeichnen das Format. Version 1 bleibt ohne Änderungen lesbar. Beim nächsten erfolgreichen Schreiben wird sie innerhalb der Snapshot-Transaktion um Quelltextkodierung und Bindungsfehlerkennzeichen erweitert; bei Fehler oder Abbruch wird auch die Schemaänderung zurückgerollt. Fremde Datenbanken sowie nicht unterstützte Versionen werden vor persistenten Änderungen abgewiesen. Eine unbenutzte leere SQLite-Datei darf initialisiert werden.

FTS5 nutzt eine [External-Content-Tabelle](https://www.sqlite.org/fts5.html#external_content_tables), damit die Symboltexte in `symbols` liegen und nicht nochmals als FTS-Inhalt kopiert werden. Der Suchindex wird pro Snapshot neu aufgebaut. Es gibt bewusst keine per-Zeile-FTS-Trigger; Änderungen am Snapshot erfolgen über `SqliteIndexStore`, nicht durch nachträgliche rohe SQL-Updates einzelner Symbole. Die Suche verwendet `unicode61`, BM25-Sortierung und unterstützt FTS5-Ausdrücke einschließlich Präfixen. CamelCase-Teilwörter und beliebige Teilstrings sind keine automatisch zusätzliche Suchart.

Der Reader öffnet Datenbanken mit `Mode=ReadOnly` und überprüft Schema und Bereitschaftsmetadaten. Eine einzelne Leseoperation verwendet eine eigene konsistente Lesetransaktion:

```csharp
var reader = new SqliteIndexReader();
var metadata = reader.ReadMetadata(databasePath);
var results = reader.SearchSymbols(databasePath, "name:Run*", limit: 20, projectId: null);
```

Vor der Verwendung von Ergebnissen sollte `metadata.HasCompletenessIssues` berücksichtigt werden. Abfragen sind parametriert; `query` ist ein FTS5-Ausdruck, kein SQL. Ungültige FTS5-Syntax liefert einen Fehler. Die Ergebnisgrenze liegt zwischen 1 und 1.000. Externe Zielbeschreibungen sind keine Definitionen und werden nicht zusätzlich im Definitionen-FTS erfasst.

`SqliteWriteOptions.Progress` wird synchron nach jeder Datenbatch vor dem Commit aufgerufen; Exceptions aus diesem Callback brechen die Transaktion ab. Abbruch wird zwischen Zeilen und vor dem Commit geprüft. Einzelne synchrone SQLite-Befehle, etwa der FTS5-Neuaufbau, laufen bis zur nächsten Abbruchprüfung. Die CLI berichtet normalisierte Datenzeilen, Batchanzahl, Schreibzeit bis zum Commit und den maximalen Prozess-Arbeitssatz nach dem Commit. Die zuvor ausgegebenen und gespeicherten Analyse-Messwerte beziehen sich auf den Stand vor der Speicherung.

## Pi über lokalen MCP-Server

Nach `dotnet build` kann der Server direkt gestartet werden:

```powershell
dotnet .\bin\Debug\net10.0\RepositoryAnalyzer.dll serve --solution "<absolute-solution-path>" --database "<absolute-index-path.db>"
```

Die Datenbank muss noch nicht existieren: `get_index_status` meldet dann einen fehlenden Index, `reindex_repository` kann ihn erzeugen. `--batch-size` ist optional. Der konfigurierte Solution-Pfad muss existieren. Nur vertrauenswürdige Solutions verwenden, da die angeforderte Neuindexierung MSBuild-Projektlogik ausführt.

Der Server verwendet das offizielle [MCP-.NET-SDK](https://github.com/modelcontextprotocol/csharp-sdk) 2.5.0 mit stdio, ohne HTTP-Port. Auf stdout stehen ausschließlich MCP-Nachrichten. Logs und Diagnosen laufen über stderr. Die Modell-/llama.cpp-Konfiguration von Pi wird nicht verändert. Bei reinen Abfragen wird keine Compilation erstellt und MSBuild nicht registriert.

Für die Registrierung im jeweiligen Pi-Arbeitsverzeichnis gibt es [Register-PiRepository.ps1](scripts/Register-PiRepository.ps1):

```powershell
# Im Arbeitsverzeichnis ausführen, in dem Pi verwendet wird.
& "<analyzer-directory>\scripts\Register-PiRepository.ps1" -SolutionPath "<absolute-solution-path>" -DatabasePath "<absolute-index-path.db>"
pi mcp list
```

Das Skript schreibt über `pi mcp add --local` einen benannten Eintrag in die dortige `.pi/mcp.json`. Andere Einträge bleiben erhalten; ein gleichnamiger Eintrag wird aktualisiert. Standard ist die gebaute Debug-DLL; mit `-AnalyzerDll` kann eine veröffentlichte DLL angegeben werden. `dotnet` muss im PATH verfügbar sein. Keine Registrierung über `dotnet run` mit Build-Ausgabe auf stdout verwenden.

Die Einstellung `exposure=direct` macht die neun Werkzeuge direkt für das Modell sichtbar. Pi lädt Projektkonfiguration erst nach seinem regulären Project-Trust-Schritt; nach Änderungen kann in einer bestehenden Sitzung `/reload` nötig sein. Diese Einstellungen entsprechen der [Pi-MCP-Dokumentation](https://github.com/earendil-works/pi/blob/main/packages/coding-agent/docs/mcp.md). Eine [JSON-Vorlage](examples/pi/mcp.example.json) und [Agent-Hinweise](examples/pi/repository-tools.md) liegen bei.

| Werkzeug | Wichtigste Argumente | Ergebnis |
| --- | --- | --- |
| `search_symbols` | `query`, optional `projectId`, `limit`, `offset`, `snapshot` | FTS5-Treffer mit Projekt-/Target-Kontext und stabiler Symbol-ID |
| `get_definition` | `symbolId`, optional `limit`, `offset`, `relationshipOffset`, `snapshot` | Metadaten, partielle Deklarationsorte und eingehende/ausgehende Vererbungs-/Override-/Implementierungskanten |
| `find_references` | genau eines von `symbolId`/`targetId`; optional konsumierendes `projectId` und Pagination | Exakte gespeicherte Referenzen mit Quellstellen; keine Gleichsetzung mehrdeutiger Kandidaten mit einer sicheren Verwendung |
| `get_callers` / `get_callees` | genau eines von `symbolId`/`targetId`, Pagination | Aufrufstellen samt tatsächlichem Quellkontext, Bindungszustand und Virtual-/Delegate-/Runtime-Markierung |
| `get_dependencies` | optional `projectId`, `direction` (`outgoing`/`incoming`), Pagination | Projektkanten mit Aliasen, Auflösungszustand und Targets; ohne Projektfilter alle Projektkanten |
| `read_source` | `fileId`, optional `startLine`, `lineCount`, `snapshot` | Begrenzter aktueller Dateiausschnitt ausschließlich aus dem Dateikatalog |
| `reindex_repository` | keine | Sofortige Job-ID; startet ausschließlich die konfigurierte Solution und Datenbank |
| `get_index_status` | optional `jobId`, `projectLimit`, `projectOffset` | Snapshot-Zeit/Diagnosezustand, Projektkatalog und letzter Job dieser Serversitzung |

Abfragen verwenden pro Werkzeugaufruf eine konsistente Nur-Lese-Transaktion. Antworten enthalten eine Snapshot-ID auf Basis des gespeicherten UTC-Erstellzeitpunkts sowie `hasCompletenessIssues`. Für Folge-/Seitenabfragen kann diese ID als `snapshot` übergeben werden; ein inzwischen ersetzter Snapshot führt zu einem sichtbaren Fehler statt still gemischter Ergebnisse. Kein Git-/Hash-Abgleich wird eingeführt; `freshness` lautet `not_checked`.

Die MCP-Pagination ist auf `limit=1..100` (Standard 20) und `offset=0..100000` begrenzt. Antworten liefern `hasMore`; partielle Deklarationen und Vererbung haben getrennte Offsets. Der Projektkatalog ist ebenfalls paginiert. Kandidaten werden pro Ziel auf zehn, Aliase auf 100 begrenzt und mit einem Fortsetzungsindikator versehen. Antworten über 64 KiB werden als Werkzeugfehler abgewiesen; dann kleinere Limits verwenden.

`targetId` ermöglicht das Weiterverfolgen lokaler Funktionen, Lambdas und anderer nicht separat indexierter Mitglieder. Ausgehende Aufrufe behalten externe, unaufgelöste und laufzeitgebundene Ziele. Virtuelle Implementierungen werden nicht geraten. Die bisherigen Extraktionsgrenzen gelten weiterhin.

`read_source` akzeptiert keine beliebigen Pfade. Nur eine Datei-ID aus dem Index kann aufgelöst werden; auch indexierte verknüpfte Quellen außerhalb der Wurzel sind damit erreichbar. Zeilen sind 1-basiert, maximal 200 Zeilen und 8.000 Zeichen pro Aufruf, maximal 16 MiB Dateigröße. Der gelesene Text ist die **aktuelle Datei**, nicht gespeicherter Snapshot-Quelltext; das Ergebnis markiert ihn als `current_file_not_verified_against_index`. Nach Änderungen können gespeicherte Positionen veraltet sein. Dann bewusst neu indexieren.

### Neuindexierung und Lebenszyklus

`reindex_repository` startet einen separaten `dotnet`-Prozess mit dem internen Modus `reindex-worker`. Pfade und Argumente stammen ausschließlich aus der Serverkonfiguration; es gibt keinen Shell-String und keine freien Kommandoargumente im Werkzeug. Fortschritt und Abschluss werden als JSON-Zeilen übertragen; menschenlesbare Diagnosen bleiben auf stderr.

Wiederholte Starts während eines Jobs liefern dieselbe Job-ID. Eine offene `.reindex.lock`-Datei neben der Datenbank verhindert parallele Jobs zweier Serverinstanzen. Der bestehende Snapshot bleibt während Laden, Analyse und Speicherung abfragbar und wird erst beim SQLite-Commit ersetzt. Eine Datenbank einer anderen Solution wird nicht über das Werkzeug ersetzt.

| Status | Bedeutung |
| --- | --- |
| `running` | `queued`, `loading`, `analyzing` oder `writing`; enthält Projektfortschritt und geschriebene Zeilen |
| `completed` | Neuer Snapshot wurde gespeichert und anschließend verifiziert; keine gemeldeten Vollständigkeitsprobleme |
| `completed_with_issues` | Neuer Snapshot gespeichert, aber Compiler-/Workspace-/Graphprobleme vorhanden; Analyzer-Exitcode 1 ist hier erwartbar |
| `failed` | Kein bestätigter neuer Snapshot; Fehlertext und gegebenenfalls Prozess-Exitcode verfügbar |

Die Entscheidung benutzt den strukturierten Abschlussbericht und verifiziert den gespeicherten Erstellzeitpunkt. Exitcode 1 allein reicht ausdrücklich nicht zur Klassifikation. Schreibfehler und Ladefehler erhalten den vorherigen Snapshot. Jobzustände sind auf die Serversitzung beschränkt; der SQLite-Snapshot bleibt dauerhaft gespeichert. Beim regulären Serverende erhält ein laufender Worker ein Abbruchsignal. Nach zehn Sekunden kann der Server den Prozessbaum beenden. Ein unvermitteltes Ende des Elternprozesses schließt außerdem die Worker-Steuerpipe.

Es gibt keinen automatischen Neuindexierungsstart und keine Git-/Hash-Aktualitätserkennung. Empfohlener Ablauf: Status prüfen, Symbole suchen, Definition und gezielten Quelltext lesen; nach relevanten Änderungen ausdrücklich neu indexieren, dann den Jobstatus prüfen und neue Snapshot-IDs verwenden.

## Tests

Die Tests sind ein ausführbares Konsolenprogramm mit Fehler-Exitcode, ohne zusätzliches Testframework. Sie werden ausdrücklich über `dotnet run` ausgeführt; `dotnet test` führt diesen Test-Harness nicht aus.

```powershell
dotnet build
dotnet run --project tests/RepositoryAnalyzer.Tests --no-build --no-launch-profile
dotnet restore tests/Fixtures/Fixture.slnx
dotnet restore tests/Fixtures/Graph/Graph.slnx
dotnet restore tests/Fixtures/Broken/Broken.slnx
dotnet restore tests/Fixtures/Encoding/Encoding.slnx
dotnet run --project tests/RepositoryAnalyzer.Tests --no-build --no-launch-profile -- --integration
```

Die 49 Tests ohne MSBuild-Integration verwenden `AdhocWorkspace`, direkte Roslyn-Compilations und echte lokale SQLite-Dateien. Zusätzlich zur Analyse-/Speicherprüfung decken sie die Abfragewerkzeuge, partielle Deklarationen, Snapshot-Wechsel, lexikalische Caller, begrenzte Katalog-Quellzugriffe, Fehler, Konfiguration und Status ab. Die Review-Regressionen prüfen doppelte ungültige Signaturen, Primary Constructors, exakte Referenzzahlen einschließlich generischer/Extension-Ziele, erhaltene Bindungsfehler, Quelltextkodierungen und atomare Schema-Migration. `--integration` ergänzt sieben Tests: zwei Multi-Target-Tests, einen tatsächlichen MCP-Client/Server-Handshake mit allen neun Werkzeugen, separate Worker-Prozesse für erfolgreiche, unvollständige und fehlgeschlagene Neuindexierungen sowie ein SDK-Projekt mit `CodePage=1252`. Die Fixture-Datei `Encoding/Encoded.cs.txt` ist absichtlich Windows-1252 ohne BOM und wird explizit als Compile-Element eingebunden. Schreibfehler nach FTS5-Neuaufbau werden von erfolgreich gespeicherten Compilerfehlern unterschieden. Die absichtlich fehlerhafte Fixture `Broken` wird wiederhergestellt, aber nicht mit der normalen Analyzer-Solution gebaut. Für die Tests werden .NET-8-/10-Referenzpakete benötigt. In eingeschränkten Sandboxes können Named Pipes und Kindprozesse blockiert sein; diese Integrationstests benötigen dann eine entsprechend freigegebene Ausführungsumgebung.

Testinhalte und ausgeführte Validierung stehen in den Arbeitsprotokollen für [Definitionen](docs/phase-2.1-2.2.md), [Beziehungen](docs/phase-2-relationships.md), [SQLite](docs/phase-2-sqlite.md), [Pi/MCP](docs/phase-3-pi.md) und [Review-Korrekturen](docs/review-fixes.md).
