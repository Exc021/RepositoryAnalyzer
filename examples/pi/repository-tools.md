# Hinweise für Pi im angeschlossenen Arbeitsprojekt

- Prüfe zuerst `get_index_status`: verfügbare Projekte/Targets, Snapshot und Vollständigkeitsprobleme.
- Suche relevante Definitionen mit `search_symbols`, bevor du viele Dateien vollständig liest. Nutze anschließend `get_definition`, gezielte Referenz-/Aufrufabfragen und kleine `read_source`-Ausschnitte.
- Behalte die Projekt-/Target-Zuordnung bei. Überladungen und unterschiedliche Targetbindungen besitzen eigene Identitäten.
- Verwende die erhaltene Snapshot-ID bei Folge-/Seitenabfragen. Bei einem Snapshot-Wechsel beginne die betroffene Suche erneut.
- Nutze `targetId`, um nicht separat indexierte lokale Funktionen oder andere Zielbeschreibungen weiterzuverfolgen.
- Virtuelle, externe, unaufgelöste und laufzeitgebundene Ziele sind gekennzeichnet. Rate keine konkreten Laufzeitimplementierungen.
- Quellcode wird aus aktuellen Dateien gelesen. Der Index prüft keine Git-Stände oder Datei-Hashes auf Aktualität.
- Starte `reindex_repository` ausdrücklich bei gewünschter Aktualisierung, nicht wiederholt während eines laufenden Jobs. Frage dessen Job-ID über `get_index_status` ab.
- `completed_with_issues` bedeutet einen verfügbaren neuen Snapshot mit Diagnosen. `failed` bestätigt keinen neuen Snapshot. Beachte den gemeldeten Snapshot-Zeitpunkt und die Fehler.
