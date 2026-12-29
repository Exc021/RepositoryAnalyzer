# RepositoryAnalyzer – Gesamtprüfung

## Ergebnis

Die ursprüngliche Prüfung bestätigte fünf reproduzierbare Funktions- bzw. Robustheitsfehler. Der damalige Build und die bestehenden 41 Tests waren erfolgreich. Die folgenden Befunde und Messwerte dokumentieren diesen Stand vor der Korrektur. Alle fünf Fehler sind inzwischen mit Regressionstests behoben; Umsetzung, Schema-Kompatibilität und aktuelle Validierung stehen im [Korrekturprotokoll](review-fixes.md).

Geprüft wurden CLI/Bootstrap, Solution-/Compilation-Analyse, Identitäten, Definitionen und Beziehungen, SQLite-Schema/Persistenz, MCP-Abfragen, Worker-Lebenszyklus, Registrierungsskript und vorhandene Tests. Ein Git-Vergleich ist nicht möglich, da der Ordner weiterhin kein Git-Repository ist. Paketversionen wurden nicht verändert.

| Priorität | Befund | Auswirkung |
| --- | --- | --- |
| Hoch | Doppelte Deklarationssignaturen erzeugen doppelte Symbol-IDs | Ein fehlerhaftes Projekt kann die Speicherung des gesamten neuen Snapshots verhindern. |
| Mittel | Primary-Constructor-Basisaufrufe fehlen | Aufrufabfragen liefern für gültigen modernen C#-Code unvollständige Ergebnisse. |
| Mittel | Explizite Methodenaufrufe erzeugen doppelte Referenzen | `find_references` zählt dieselbe Verwendung mehrfach und verbraucht zusätzliche Antwortplätze. |
| Mittel | `read_source` berücksichtigt die Projektkodierung nicht | Bei gültigen Windows-1252-Quellen erhält Pi beschädigten Text. |
| Mittel | Linker überschreibt bestehende Fehlerklassifikation | Ein unbekannter Basistyp wird als nicht indexierter Quellmember dargestellt. |

## 1. Doppelte Methodensignaturen verhindern den neuen Snapshot

Betroffen: `Extraction/SymbolIdentity.cs`, Methode `Id` (Zeile 52), und `Extraction/SymbolExtractor.cs`, Methode `Add` (Zeile 112).

Reproduktion:

```csharp
class C
{
    public void M(int x) { }
    public void M(int x) { }
}
```

Roslyn meldet korrekt einen Compilerfehler. Der Analyzer gibt das Projekt als `CompilerErrors` zurück, erzeugt aber für beide unterschiedlichen Deklarationen dieselbe Symbol-ID aus Projekt, Symbolart und Dokumentationssignatur. Beide Einträge bleiben in `Symbols` enthalten.

Die folgende Speicherung scheitert mit:

```text
SQLite Error 19: 'UNIQUE constraint failed: symbols.id, symbols.project_id'.
```

Damit scheitert die Veröffentlichung des gesamten neuen Snapshots, statt die übrigen Projekte weiterhin als bestmöglichen, ausdrücklich unvollständigen Stand verfügbar zu machen. Ein vorhandener Snapshot wird durch die SQLite-Transaktion erhalten; dies ist kein nachgewiesener Datenverlust.

Empfehlung: Mehrdeutige Deklarationen schon bei der Extraktion erkennen. Für fehlerhafte Deklarationen entweder zusätzliche, deterministische Deklarationsidentitäten verwenden oder den betroffenen Projektanteil kontrolliert isolieren. Referenzziele müssen bei Mehrdeutigkeit unaufgelöst bleiben. Die SQLite-Eindeutigkeitsprüfung sollte nicht abgeschaltet werden.

Ein Regressionstest sollte mindestens ein gesundes und ein solches fehlerhaftes Projekt enthalten und eine konsistente Speicherung mit sichtbarem Diagnosezustand prüfen.

## 2. Basisaufrufe von Primary Constructors fehlen

Betroffen: `Extraction/RelationshipExtractor.cs`, Auswahl der Operation-Wurzeln (Zeilen 49–55).

Reproduktion:

```csharp
class B
{
    public B(int n) { }
}

class D(int x) : B(x)
{
    public int Get() => x;
}
```

Ergebnis: 0 Compilerfehler, Status `Succeeded`, aber keine Aufrufkante von `D.D(int)` zu `B.B(int)`. Der Vergleich mit einem gewöhnlichen Konstruktor `public D(int x) : base(x) { }` liefert diese Kante korrekt. Bei `record B(int X); record D(int Y) : B(Y);` fehlen die entsprechenden Basisaufrufe ebenfalls.

Die Definitionen der Primary Constructors werden durchaus indexiert. Die Operation-Wurzeln werden jedoch nur über gewöhnliche Methodendeklarationen, Accessors, Arrow-/Equals-Klauseln und globale Statements gefunden. Der Primary-Constructor-Basisaufruf fällt dadurch aus der Traversierung.

Empfehlung: Operation-Wurzeln für Primary Constructors und ihre Basisinitialisierung ergänzen. Caller-Zuordnung und implizite Aufrufe dabei ausdrücklich testen. Dies ist eine fehlende explizite Compilerbindung, keine erwartbare Grenze einer Laufzeitanalyse.

## 3. `find_references` liefert einen Aufruf doppelt

Betroffen: `Extraction/RelationshipExtractor.cs`, `ExtractReference` und der zusätzliche `Reference`-Aufruf aus `Call` (Zeile 228).

Reproduktion:

```csharp
class C
{
    void A() { B(); }
    void B() { }
}
```

Für die einzige Verwendung von `B` entstehen zwei Referenzen: eine mit dem Namensspan `B`, eine mit dem gesamten Invocation-Span `B()`. Beide beginnen am selben Offset, besitzen aber unterschiedliche Längen und dadurch unterschiedliche Referenz-IDs. Auch die gespeicherte MCP-Abfrage `FindReferences` liefert tatsächlich zwei Einträge. Die Aufrufliste selbst enthält korrekt eine Aufrufkante.

Empfehlung: Eine gemeinsame Regel für die Quellstelle einer logischen Symbolverwendung festlegen. Bei normalen benannten Aufrufen die bereits erfasste Syntaxreferenz wiederverwenden, während Operatoren und andere Aufrufe ohne entsprechende Namensreferenz weiterhin eine eigene Referenz benötigen. Verschachtelte Aufrufe dürfen dabei nicht versehentlich zusammengelegt werden.

Die Reproduktion mit einem C#-Extension-Block zeigte denselben Doppelzählungseffekt; der Extension-Aufruf selbst wurde ansonsten erfolgreich gebunden.

## 4. Falsche Zeichenkodierung in `read_source`

Betroffen: `Integration/RepositoryQueries.cs`, `ReadSource`, Zeile 97 (`new StreamReader(file)`). Außerdem fehlt die Quellkodierung im persistierten Dateimodell.

Geprüft wurde eine echte lokale SDK-Solution mit:

```xml
<CodePage>1252</CodePage>
```

Die Quelldatei enthält in Windows-1252:

```csharp
public class C { public string Name() => "Größe"; }
```

Die über MSBuildWorkspace geladene `SourceText.Encoding.WebName` ist `windows-1252`; Roslyn liest den Text korrekt und meldet 0 Compilerfehler. Nach Speicherung gibt `ReadSource` für dieselbe unveränderte Datei dagegen `Gr��e` zurück.

Ursache ist die UTF-8-Standardkodierung des StreamReaders bei Dateien ohne BOM. Eine explizite Projektkodierung wird beim späteren Quellzugriff nicht berücksichtigt. Das ist unabhängig von der bewusst übersprungenen Aktualitätserkennung.

Empfehlung: Die bei der Analyse verwendete Kodierung als Dateimetadatum erhalten und beim Quellzugriff berücksichtigen, weiterhin mit BOM-Erkennung und sinnvoller Behandlung unbekannter Kodierungen. Eine nötige SQLite-Schemaänderung muss versioniert werden. UTF-8-, BOM- und CodePage-1252-Fälle sollten Regressionstests erhalten.

## 5. Fehlerhafte Typen werden nachträglich umklassifiziert

Betroffen: `Analysis/RelationshipLinker.cs`, Zeilen 29–47, insbesondere die Zuweisung `SourceNotIndexed` in Zeile 46.

Reproduktionsfall:

```csharp
class C : IMissing
{
    MissingType M() => null;
    void Run() { Missing(); }
}
```

Der Extraktor kennzeichnet das Fehler-Typsymbol `IMissing` zunächst korrekt als `Unresolved`. Weil es einem Projektkontext zugeordnet werden kann, bearbeitet der Linker es erneut. Er findet keine Definition und setzt die Auflösung auf `SourceNotIndexed`. Der erhaltene Fehlergrund lautet zugleich weiterhin „Error symbol or source assembly could not be mapped to a project“.

Damit kann insbesondere die Vererbungskante einen unbekannten Basistyp wie einen vorhandenen, bloß nicht separat indexierten Quellmember darstellen. Der Gesamtindex bleibt aufgrund der Compilerfehler korrekt als unvollständig markiert; betroffen ist die Klassifikation des einzelnen Ziels.

Empfehlung: Bereits festgestellte Bindungsfehler erhalten. Die nachträgliche Projektverknüpfung muss zwischen fehlender indexierter Definition bei einem gültigen Quellmember und einem Fehler-Symbol unterscheiden. Ein Test sollte den Zustand vor und nach `RelationshipLinker.Resolve` vergleichen.

## Weitere Verbesserungen

### Diagnosegründe für Pi abrufbar machen

`GetSnapshotStatus` liefert Projektstatus und Fehler-/Warnungszahlen sowie die Anzahl der Workspace-Failures. Bereits gespeicherte `projects.failure`-Texte und `workspace_issues.message` sind dort nicht enthalten. Pi kann so einen Diagnosezustand erkennen, aber seine Ursache über die neun Werkzeuge nur eingeschränkt erklären. Eine begrenzte Liste dieser vorhandenen Meldungen wäre eine nützliche additive Erweiterung des Statuswerkzeugs. Strukturierte Compilerdiagnostik könnte anschließend ergänzt werden.

### Speicher und Laufzeit an der tatsächlichen Ziel-Solution messen

Der Writer arbeitet in Batches, die Analyse hält aber den gesamten Index und den abschließenden Lookup-Katalog im RAM. Die kleine Selbstanalyse ist kein Beleg für das Verhalten bei 1,5 Mio. Codezeilen. Vor größeren Optimierungen sollte ein Lauf der vertrauenswürdigen Ziel-Solution Projekt-/Dokument-/Referenzzahlen, Laufzeiten der Phasen und Prozessspitzen erfassen. Anschließend lässt sich projektweises Streaming priorisieren.

### Die bestätigten Fälle als reguläre Regressionstests übernehmen

Die bestehende Suite prüft viele erfolgreiche Fälle und Rollbacks, aber nicht die oben bestätigten Randfälle. Neue Tests sollten exakte Referenzzahlen und explizite Primary-Constructor-Kanten prüfen. Einige bisherige Assertions prüfen lediglich Mindestzahlen; sie erkennen dadurch Doppelzählungen nicht.

Die Suite ist ein dokumentierter Konsolen-Test-Harness. Für CI sollte sein Aufruf verbindlich eingebunden werden oder künftig ein übliches Testframework verwendet werden; `dotnet test` allein führt diesen Harness nicht aus.

## Ausgeführte Prüfungen und positive Ergebnisse

- Regulärer Baseline-Build und bereinigter Abschluss-Build: jeweils **0 Fehler, 0 Warnungen**.
- Bestehende vollständige Suite: **41 bestanden, 0 fehlgeschlagen**; einschließlich SQLite-/MCP-/Worker-Integration. Protokoll: `artifacts/validation/review-tests.log`.
- Zusätzlicher Review-Harness: gewöhnliche Aufrufe/Konstruktoren, Primary Constructor, Record-Vererbung, C#-Extension-Block, unbekannte Typen, doppelte Signaturen und eine Kombination aus Pattern Matching, Tupeln, anonymen Typen und LINQ. Protokoll: `artifacts/validation/review-cases.jsonl`.
- Tatsächliche CodePage-1252-Solution über MSBuildWorkspace, anschließend SQLite-Persistenz und `ReadSource`-Vergleich; ebenfalls im obigen Protokoll.
- MCP-Client-Eingabe während eines gerade gestarteten Jobs geschlossen: Handshake und Jobstart erfolgreich; Server beendet sich mit Exitcode 0 nach rund **0,422 s**. In dieser Reproduktion kein hängender Server. stderr-Protokoll: `artifacts/validation/review-shutdown-stderr.log`.
- Bereinigte Selbstanalyse der `RepositoryAnalyzer.slnx`: 2 Projekte, 0 Compilerfehler/-warnungen, 0 Workspace-Probleme und 0 unaufgelöste Graphziele. SQLite-Snapshot erfolgreich gespeichert; Protokoll: `artifacts/validation/review-self.log`.
- Selbstanalyse-Messung: etwa **7,08 s Analyse**, **0,69 s Speicherung**, **226,5 MiB Prozessspitze nach Commit**. Einzelmessung, kein Benchmark.

Die Review-Reproduktionen liegen ausschließlich in Prüf-/Build-Artefakten. Bei einem ersten Selbsttest wurden temporäre `.cs`-Beispiele vom Root-SDK-Glob erfasst; sie wurden anschließend als `.cs.txt` isoliert. Auch die generierten Zwischenprodukte des Kodierungs-Prüfprojekts wurden aus diesem Glob ins Test-Buildverzeichnis verschoben. Diese kurzzeitigen Prüfumgebungsfehler sind nicht als ursprüngliche Produktfehler gewertet; der abschließende reguläre Build ist sauber.

Keine SQLite-Fremdschlüssel-/Transaktionssicherung wurde deaktiviert. Der absichtlich übersprungene Git-/Datei-Hash-Schritt wird nicht als Fehler gewertet und wurde nicht implementiert. Die produktive Ziel-Solution wurde in diesem Review nicht analysiert.
