# Retrospektive – HaMi AI Engineering Agent, erste Entwicklungsgeneration

Stand: 03.12.2026. Grundlage: [Roadmap #48](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/48), die zugehörigen Issue-Journale und [technischer Endstand](project-conclusion.md). Diese Retrospektive trennt dokumentierte Beobachtungen, daraus abgeleitete Ursachen und Empfehlungen. Sie ist keine Architekturfreigabe für ein Nachfolgeprojekt. Es wurden keine neuen technischen Prüfungen ausgeführt.

## 1. Ziel und Ergebnis

Ziel war ein zunehmend eigenständig arbeitender Developer für reale Softwareentwicklungsaufgaben, mit menschlicher Zielsetzung und Freigabe. Der integrierte Prototyp 39db989 ist ein begrenzt abgenommener Entwicklungsstand. Die vollständige Developer-v1-Abnahme wurde nicht erreicht. Die Einstellung der ersten Entwicklungsgeneration ist eine bewusste Owner-Entscheidung ([#48 Abschluss](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/48#issuecomment-7377737871)).

Wir haben einzelne agentische Fähigkeiten praktisch validiert. Der entscheidende noch fehlende Nachweis ist, dass ein neuer tatsächlich benötigter Auftrag mit vorhandenen Fähigkeiten ohne auftragsspezifische Änderungen am Verarbeitungscode eigenständig bearbeitet werden kann (#86 A4). Der erste Prototyp bleibt als Forschungsreferenz erhalten.

## 2. Positive Ergebnisse und Übernahmeentscheidungen

| Bereich | Evidenz und Grenze | Empfehlung |
|---|---|---|
| Reale Codegenerierung | [#45](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/45), [#83/#82](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/82#issuecomment-7344946397), [#86](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/86): abgegrenzte Aufgaben lösbar; auftragsspezifischer Host/Bootstrap bleibt Grenze | Echte neue Entwicklungsaufgabe als primärer Nutzennachweis; spezialisierte Prompts/Assets und Adapter als Wiederverwendungskandidaten |
| Korrektur | [#76](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/76), [#80](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/80): autonomer Korrekturkreislauf und terminaler Replay; aktive Zwischenunterbrechung und vollständige Effizienz nicht vollständig nachgewiesen | Konkrete unabhängige Diagnostik, begrenzte Korrektur, kein blinder Retry bei unbekanntem Effekt |
| Isolation | [#45](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/45), [#77](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/77), [#86 S03.4](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/86#issuecomment-7376249300): isolierte Ausführung, unabhängige Harnesses und Cleanup; gezielte Prüfung ist nicht automatisch vollständiger CLI-Build | Vorhandene MicroVM-Ausführung als Wiederverwendungskandidat, keine Ausführung untrusted Code auf privilegiertem Host; Abnahmegrenzen explizit |
| Orchestrierung und Zustandsführung | [#67](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/67), [#70](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/70), [#82](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/82): kompetenzbasierte Auswahl, gebundene Übergabe, akzeptierte Zwischenresultate, terminaler Replay; keine generische Recovery-Garantie | Fachliches Zustandsmodell und Operationsgrenzen zuerst; Akka.NET und SQLite als Kandidaten, nicht als vorgegebene Architektur |
| Auftragswissen und Modelladapter | #67: explizite fachliche Requests/Results, versionierte Inputs und Nachweise statt obligatorischer Konversation; bestehender Adapter noch mit providerspezifischen Teilen | Projektwissen gehört dem Projekt; providerneutrale fachliche Verträge, Modellidentität und Zulassung nachvollziehbar; kein stiller Providerwechsel |
| Publikation | [#82](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/82#issuecomment-7344946397): kontrollierter gemeinsamer PR, aber Mehrdateipublikation operatorgestützt, generischer autonomer Publikations-Reentry offen | GitHub als vorhandene Projekt-/Publikationsschnittstelle; kontrollierte Ausgabe, menschlicher Merge, keine ungeprüfte Schreibberechtigung |
| MCP | [#86](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/86#issuecomment-7377093893): eingeschränkter lokaler Dateizugriff, Git und hashautorisierter Verification-Probelauf; kein generischer Modell-Dispatch oder vollständiger Host-Sandbox-Schutz | Bestehende Integration und Sicherheitsgrenzen nutzen; nur bei tatsächlichem Bedarf neue Integration, keine allgemeine Shell-Berechtigung |
| Sicherheit | [#1](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/1), [Engineering #22](https://github.com/Snahdul/HaMi-AI-Engineering/issues/22): Ruleset/Policy as Code teilweise nachgewiesen | Least privilege, unabhängige Freigaben, keine Secrets in öffentlichen Artefakten; Sicherheitsanforderungen nicht aus Bequemlichkeit aufheben |

Die Wiederverwendung von Quellcode, Bibliotheken und Infrastruktur muss anhand tatsächlicher Schnittstellen, Risiken, Aufwand und Nutzen geprüft werden. Keine pauschale Übernahme und kein pauschales Verwerfen.

## 3. Architektur: Fehlentwicklungen und Konsequenzen

### A – Referenzfall wurde zum Bestandteil der Runtime

Beobachtung: Der frühe enge Replay-/Pair-Durchstich funktionierte, spätere Aufträge erforderten jedoch weitere profilspezifische Host-, Parser- und Workflow-Anpassungen. #83 war erfolgreich, benötigte aber auftragsspezifische Vorbereitung. [#86 S03.5](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/86#issuecomment-7377353695) hatte weiterhin keine tatsächliche Bindung an das V2-spezifische Akka-/SQLite-Journal. Die vorbereitete Schrittauswahl wurde nicht fachlich abgenommen.

Ursachenhypothese: Ein Referenzauftrag war nicht nur Testdaten, sondern teilweise Implementierungsbestandteil. Die Generalisierung erfolgte zu spät und musste bestehende Zustands-, Genehmigungs- und Persistenzpfade nachträglich ändern.

Konsequenz: Von Anfang an fachliche Auftragsidentität, Ziel, Eingaben, Ausgaben, Schritte, Abhängigkeiten, Kompetenzen, unabhängige Kriterien und Grenzen als Daten denken. Ausführende und Verifier werden über zugelassene Fähigkeiten gebunden. Keine Berechtigungen aus Auftrags- oder Modelltext. Ein zweiter andersartiger realer Auftrag ohne Runtime-Sonderfall ist ein früher Generalisierungsnachweis; keine Universal-Runtime auf Vorrat.

### B – Zustandsführung, Budget und Recovery waren zu stark mit dem konkreten Ablauf verflochten

Beobachtung: #70/#76 mussten neue Zustands- und Operationsgrenzen, Abbruch, Reserve, Reentry und Korrektur ergänzen. #73–#75 zeigen den Unterschied zwischen unbekannter Wirkung, bekanntem Fehler, manuell erfolgreicher Prüfung und autoritativer Completion. #48 korrigierte die Sicht auf Budgetfortsetzung: Review-/Freigabewartezeiten sind nicht automatisch aktive Entwicklungszeit.

Konsequenz: Bereits im fachlichen Entwurf unterscheiden: genehmigter Auftrag, Operation, beobachtete Wirkung, unabhängige Akzeptanz, persistenter Zustand. Modell-/Gastreservierung, aktive Zeit, Wartezeit und tatsächliche Kosten sind verschiedene Größen. Keine Wiederholung unbekannter Effekte; keine stillschweigende Budgeterhöhung. Implementierung schrittweise, nur so weit die tatsächlich ausgeführte Aufgabe es benötigt. Nicht jedes theoretische Recovery-Szenario vor dem ersten Nutzennachweis implementieren.

### C – Zu viel Eigenentwicklung und zu geringe unabhängige Austauschbarkeit

Beobachtung: Ausführungsplattform, Budget/Journal, Qualitätsinfrastruktur und fachliche Entwicklung wurden fortlaufend gemeinsam erweitert. In #86 erforderte selbst der nächste Developer-Auftrag einen neuen Dispatch-Weg. Das zeigt fehlende nutzbare Trennung, nicht dass Akka.NET oder SQLite als Produkte ungeeignet sind.

Konsequenz: Fachliche Grenzen zwischen Planung/Genehmigung, Ausführung, Verifikation, Persistenz und Publikation definieren. Keine Pflicht zu separaten Services, Projekten oder Frameworks. Vorhandene Werkzeuge und verwaltete Lösungen anhand konkreter Anforderungen prüfen (auch externe Entwicklungsumgebungen, falls relevant), Portabilität und Lock-in berücksichtigen. Keine Infrastruktur auf Vorrat, kein Framework-Wechsel ohne nachgewiesenen Nutzen.

## 4. Tests, CI und Qualitätsstrategie

### Beobachtungen

- [Engineering #26](https://github.com/Snahdul/HaMi-AI-Engineering/issues/26) dokumentiert den frühen Fail-fast-Build-/Analyzer-Preflight und die bewusste Entscheidung gegen einen zusätzlichen eigenen Build-MCP.
- [#77 Pflichtabnahme](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/77#issuecomment-7348543446): 20 Testgruppen, Linux-Pflichtjob 621 s, Windows-Pflichtjob 856 s. Gegen eine andere PR-/Runner-Referenz wurden 234 s weniger Windows-Jobzeit beobachtet; keine kontrollierte kausale Effizienzmessung. Selektive Aktivierung/positiver kumulativer Shadow-Nachweis blieb offen.
- [Engineering #26 Owner-Entscheidung](https://github.com/Snahdul/HaMi-AI-Engineering/issues/26#issuecomment-7345922157): die ursprüngliche Aktivierungsreihenfolge erzeugte eine zirkuläre Nachweisabhängigkeit. Vertrauenswürdige Infrastruktur muss zuerst integriert werden, bevor reale Shadow-Beobachtung auf dieser Basis möglich ist. Regeln anhand ihrer praktischen Auswirkungen korrigieren.
- Abschlussbeispiel [PR #87](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/pull/87): ausschließlich README, 16 zusätzliche Zeilen, keine Codeänderung. [Run 47101101607](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/actions/runs/47101101607) durch Concurrency abgebrochen, nach Ready-for-review [Run 47101549715](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/actions/runs/47101549715) mit beiden Pflichtjobs PASS. Die Mitteilung über das Ende der Softwareentwicklung erforderte erneut die reguläre Software-CI. Dies ist ein konkretes Beispiel unverhältnismäßiger Kopplung von Änderungsart und Prüfumfang, nicht ein Fehler des Tests selbst.

### Empfehlungen für die Planung

| Ebene | Ziel und Abgrenzung |
|---|---|
| Entwicklungsfeedback | Schneller lokaler/isolierter Build, Analyzer, automatisierte Formatierung, betroffene Unit-Tests; untrusted Build bleibt isoliert |
| Integration | Unabhängige, gezielt ausführbare Tests für betroffene Komponenten und Schnittstellen, getrennt von Infrastruktur- und Plattformprüfungen |
| Fachliche Abnahme | Unabhängiger Verifier, unveränderte vertrauenswürdige Kriterien, echte relevante End-to-End-Fälle |
| CI und Merge | Verbindliches Prüfergebnis risikogerecht nach Änderungsart; Dokumentation erfordert passende Dokumentations-/Link-/Policy-Prüfung, nicht automatisch vollständige Laufzeitregression |
| Erweiterte Regression | Bei relevanten fachlichen, Plattform-, Dependency-, Sicherheits- oder Prüfpfadänderungen; konservativer Fallback bei unklarer Betroffenheit |

Prüfpflicht und Prüfumfang sind verschiedene Dinge. Das erforderliche Gate darf bei fehlendem/unklarem Nachweis nicht einfach grün melden. Änderungen an Prüflogik und Policies separat vertrauenswürdig bewerten; keine Selbstautorisierung des Kandidaten, keine pauschalen Skips. Vorhandene Tools vor Eigenentwicklung evaluieren. Bei Wiederverwendung: genaue relevante Revisionen, Eingaben, Testidentitäten, Umgebung und Abdeckung binden, nicht bloß ein früheres PASS übernehmen. Ein kleiner Satz schnell ausführbarer Tests genügt für frühe Iterationen, soweit er den tatsächlich geänderten Risiken entspricht. Pflichtprüfungen nicht reflexartig ausweiten und wiederholte Vollprüfungen nur bei begründetem Bedarf. Laufzeit, tatsächliche Fehlererkennung, Wiederholungen und menschliche Wartezeit messen. Konkrete Grenzwerte und CI-Konfiguration gehören in die Nachfolgeplanung, nicht hier.

## 5. Methodik und Zusammenarbeit

Die dokumentierten Prinzipien (kleinster End-to-End-Durchstich, keine Infrastruktur auf Vorrat, Roadmap/Issue als Autorität, unabhängige Abnahme) waren im Kern richtig. Die Anwendung war nicht konsequent. #48 und #86 enthalten explizite Owner-Korrekturen zur Priorisierung und gegen Nebenarbeiten. Die Konsequenz ist nicht primär eine weitere Sammlung von Regeln, sondern eine überprüfbare Arbeitsweise.

Selbstkritik der KI-Assistenz: wiederholte Scope-Erweiterungen, unnötige oder redundante Prüfangebote und CI-Zyklen, unzureichende Rückbindung an die Roadmap, erneute Diskussion bereits entschiedener Themen, zu starke Konzentration auf technische Zwischenziele und manuelle Orchestrierung. Nicht jedes dieser Probleme lässt sich quantitativ aus den Journals isolieren; die genannten Owner-Korrekturen und der README-Abschlussfall liefern konkrete Belege. Die Ursachenanalyse ist eine Retrospektivenbewertung, kein empirisch vollständiger Kausalnachweis.

Praktische Gegenmaßnahmen:

- Vor Wiederaufnahme Roadmap, zuständiges Issue, Journal und gültige Nachweise lesen. Chat nicht als einzige Zustandsautorität.
- Eine Aufgabe und ihr Nutzen/Abnahmekriterium bestimmen; jede Nebenarbeit benötigt einen nachgewiesenen Blocker oder eine bewusste neue Priorisierung. Keine vorsorglichen Infrastruktur-Exkurse.
- Entscheidungen als revidierbar behandeln, historische Evidenz nicht umdeuten. Ein beendeter Prototyp muss nicht sämtliche ursprünglichen Kriterien erfüllen.
- Mensch entscheidet Ziele, wesentliche Architektur-/Scope-/Rechteänderungen und Publikationsfreigabe; Routinekorrekturen sollen innerhalb eines genehmigten Rahmens autonom erfolgen. Keine menschliche Vorwegnahme der zu evaluierenden KI-Leistung.
- Fortschritt an tatsächlich erledigten Entwicklungsaufgaben, autonomer Leistung, Ergebnisqualität, Fehlern, Modell-/Betriebskosten, Laufzeit und erforderlicher menschlicher Nacharbeit messen, nicht an Umfang der Infrastruktur oder Zahl grüner Tests. Host-Sicherheitsgrenzen bleiben unabhängig vom Autonomiegrad bestehen.
- Regelmäßig Nutzen der Qualitätsmaßnahmen selbst prüfen. Bei strukturellem Stillstand bewusst vereinfachen, neu entscheiden oder einen Prototyp beenden.

## 6. Übergabe an ein eigenständiges Nachfolgeprojekt

Planungsinputs, keine Implementierungsaufträge: fachlicher Auftrag als Ausgangspunkt; explizite Verantwortungen; unabhängige Verifikation und Isolation; projektgebundenes Wissen; sichere Operations-/Budget-/Recovery-Grenzen; modellneutrale Fachverträge; risikogerechte Tests und CI; frühe echte Nutzennachweise. [#57](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/57) (read-only Security Review) und [#72](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/72) (Datenschutz-/Modellbetriebsprofile) bleiben Referenzen für spätere Bedarfsklärung, keine automatische Implementierungspriorität.

Vor konkreter Technologieentscheidung bestehende Lösungen und die tatsächlich wiederverwendbaren Teile anhand realer Anforderungen bewerten. Eine kleine durchgängige Entwicklungsaufgabe und eine zweite andersartige Aufgabe sollen die Entscheidungen früh falsifizierbar machen. Keine Vorfestlegung auf Akka.NET, SQLite, ein bestimmtes Modell, eine neue Plattform oder eine vollständige generische Architektur.

Owner-Entscheidung: bisherige Repository-Adresse bleibt unverändert, damit historische Issue-Referenzen gültig bleiben. Das Nachfolgeprojekt wird separat, mit eigener Git-Historie und eigenem Plan initialisiert, nicht als Fork oder Kopie; seine Anlage ist ausdrücklich kein Teil des Abschlussauftrags. Archivierung des alten Repositorys darf nicht vom Beginn des Nachfolgeprojekts abhängen. Nachfolgerepository verweist später auf diese Dokumentation.

## 7. Abschlussgrenze

Diese Retrospektive ist eine verdichtete Auswertung der zentralen Roadmap-/Issue-Journale und Entscheidungen, keine Vollprüfung sämtlicher historischer Codepfade, ADRs, Artefakte oder Einzelkommentare. Die Originalquellen bleiben maßgeblich; offene Nachweise werden nicht nachträglich als bestanden gewertet. Der README-PR #87 ist nach beiden Pflichtchecks regulär gemergt (b124b0279501cfd398bbc43f57b551d12902218e). Die endgültige Dokumentationsübernahme und Archivierung erfolgen separat. Die vollständige Sicherung der außerhalb von Git liegenden Laufzeitartefakte ist weiterhin nicht nachgewiesen. Keine neue Modell-, Gast- oder Testausführung für diese Retrospektive.
