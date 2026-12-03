# HaMi11 – lokale MCP-Anbindung an ChatGPT

Stand: 03.12.2026. Betriebsanleitung für die native Windows-Anbindung des HaMi AI Engineering Agent.

## Ziel und Architektur

ChatGPT greift über den offiziellen OpenAI Secure MCP Tunnel auf HaMi11 zu. Vier getrennte lokale STDIO-Prozesse verwenden zwei Filesystem-Instanzen, den vorhandenen Git-MCP und einen kleinen eigenen Verification-Adapter auf Basis des vorhandenen MCP-SDKs. Keine zusätzliche VM, kein allgemeiner Shell-MCP, kein Codex-Wechsel. VM211 bleibt unverändert. Die Health-Ports sind lokale Verwaltungsports (Loopback), keine öffentlichen MCP-Listener.

| ChatGPT-Plugin / Tunnelname | Profil | Health-Port | Zugriff |
|---|---|---:|---|
| HaMi11 Filesystem / HaMi11-Filesystem | hami11-filesystem | 8080 | Worktrees und Sandbox, serverseitig read-only |
| HaMi11 Worktrees / HaMi11-Worktrees | hami11-worktrees | 8081 | Worktrees lesen und schreiben |
| HaMi11 Git / HaMi11-Git | hami11-git | 8082 | Git im derzeitigen Worktree issue86-development |
| HaMi11 Verification / HaMi11-Verification | hami11-verification | 8083 | Lokal freigegebene, SHA-256-geprüfte PowerShell-Prüfskripte |

## Installierte Versionen

| Komponente | Version |
|---|---|
| OpenAI Secure MCP Tunnel | 0.0.22 |
| Git for Windows | 2.56.0.windows.2 |
| Node.js | 24.23.0 LTS |
| npm (direkt aus Node.js) | 11.21.3 |
| Python | 3.13.3 |
| uv / uvx | 0.13.12 |
| @modelcontextprotocol/server-filesystem | 2.4.1 |
| mcp-server-git | 2026.11.27 |
| MCP Python SDK / pywin32 (in Git-MCP-Umgebung) | 2.3.0 / 312 |
| PowerShell | 7.6.10 |

Git und Python waren bereits installiert. Node.js wurde mit dem offiziellen MSI aktualisiert, weil WinGet die vorhandene Installation nicht der Paket-ID zuordnen konnte. npm aus der Node-Installation wird direkt aufgerufen, da der normale npm-Aufruf noch Version 10.4.0 liefert.

## 1. Einmalige Installation

### OpenAI Secure MCP Tunnel

[Offizielle Releases](https://github.com/openai/tunnel-client/releases). Windows-AMD64-ZIP und SHA256SUMS.txt des gewählten Releases herunterladen, SHA256 des Archivs vor dem Entpacken mit der veröffentlichten Prüfsumme vergleichen. Verwendetes Release: v0.0.22, git SHA a6b1820911559da47f763c0b5e3651eb63702288. Prüfsumme und Programmstart wurden erfolgreich geprüft.

Installationsverzeichnis: %LOCALAPPDATA%\HaMi\MCP\Tunnel (tunnel-client.exe). Keine systemweite Installation.

### Filesystem-MCP

[Node.js](https://nodejs.org/) 24 LTS installieren; zusätzliche native Build-Werkzeuge sind hierfür nicht erforderlich.

~~~powershell
$nodeDir = 'C:\Program Files\nodejs'
$npmCli = "$nodeDir\node_modules\npm\bin\npm-cli.js"
$mcpDir = "$env:LOCALAPPDATA\HaMi\MCP\Filesystem"

& "$nodeDir\node.exe" $npmCli --version
& "$nodeDir\node.exe" $npmCli install --prefix $mcpDir --save-exact @modelcontextprotocol/server-filesystem@2.4.1
& "$nodeDir\node.exe" $npmCli list --prefix $mcpDir --depth=0
~~~

### Git-MCP

~~~powershell
winget install --id astral-sh.uv --exact
uv tool install --python "C:\Python313\python.exe" "mcp-server-git==2026.11.27"
uv tool list
uv tool dir --bin
~~~

Absolute Programmpfade verwenden; eine PATH-Anpassung für uv-installierte Programme ist nicht nötig.

## 2. Tunnel und Runtime-Key

- [OpenAI Tunnel-Verwaltung](https://platform.openai.com/settings/organization/tunnels): je einen Tunnel mit den oben aufgeführten Namen anlegen. Bestehende Personal-Organization und ChatGPT-Workspace auswählen.
- [OpenAI API Keys](https://platform.openai.com/settings/organization/api-keys): separaten Runtime-Key HaMi11-MCP-Runtime im Projekt HaMi-AI-Engineering-Agent anlegen. Restricted, Tunnel-Berechtigungen Read/Use (im damaligen Dialog Tunnels: All selected); keine übrigen API-Berechtigungen erforderlich. Die Anlage erfolgte mit 30 Tagen Gültigkeit. Kein Admin-Key.

~~~powershell
$key = Read-Host 'Tunnel Runtime API Key' -MaskInput
[Environment]::SetEnvironmentVariable('CONTROL_PLANE_API_KEY', $key, 'User')
$env:CONTROL_PLANE_API_KEY = $key
Remove-Variable key
~~~

Den geheimen Key, nicht die Tunnel-ID, eingeben. Ein falscher Key führte bei der Einrichtung zu wiederholtem 401 Unauthorized. Der Key steht unverschlüsselt in der Windows-Benutzerumgebung; nicht in Git, Journal oder Logs übernehmen. Bei Ablauf rotieren, speichern und Tunnel neu starten. VM211-Schlüssel bleiben getrennt.

## 3. Lokale Profile erstellen

Die Profile liegen unter %APPDATA%\tunnel-client\ als YAML. Die folgenden Befehle sind nur bei Neuanlage oder Neuinstallation erforderlich, nicht beim täglichen Start. Tunnel-IDs der bereits angelegten Tunnel aus der Verwaltungsoberfläche übernehmen.

~~~powershell
$tunnel = "$env:LOCALAPPDATA\HaMi\MCP\Tunnel\tunnel-client.exe"
$entry = "$env:LOCALAPPDATA\HaMi\MCP\Filesystem\node_modules\@modelcontextprotocol\server-filesystem\dist\index.js"
$entry = $entry.Replace('\', '/')
$gitMcp = (Join-Path (uv tool dir --bin) 'mcp-server-git.exe').Replace('\', '/')

$profiles = @(
    @{
        Name = 'hami11-filesystem'
        Port = 8080
        Command = ('"C:/Program Files/nodejs/node.exe" "{0}" --read-only --confine-roots I:/git/HaMi/_agent-worktrees G:/HaMi/Sandbox' -f $entry)
    }
    @{
        Name = 'hami11-worktrees'
        Port = 8081
        Command = ('"C:/Program Files/nodejs/node.exe" "{0}" --confine-roots I:/git/HaMi/_agent-worktrees' -f $entry)
    }
    @{
        Name = 'hami11-git'
        Port = 8082
        Command = ('"{0}" --repository I:/git/HaMi/_agent-worktrees/issue86-development' -f $gitMcp)
    }
)
foreach ($p in $profiles) {
    $id = Read-Host "Tunnel-ID fuer $($p.Name)"
    & $tunnel init --sample sample_mcp_stdio_local --profile $p.Name --tunnel-id $id --mcp-command $p.Command --health-listen-addr "127.0.0.1:$($p.Port)"
    if ($LASTEXITCODE -ne 0) { throw "init failed: $($p.Name)" }
    & $tunnel doctor --profile $p.Name
    if ($LASTEXITCODE -ne 0) { throw "doctor failed: $($p.Name)" }
}
~~~

doctor prüft die Konfiguration, nicht die vollständige Authentifizierung oder die tatsächlichen MCP-Rechte. STDIO-Netzwerkprobe, OAuth-Metadaten und optionales Codex-Plugin dürfen SKIP melden; kein Codex-Plugin installieren.

## 3a. Verification-Adapter (vierter Tunnel)

Der Git-MCP und der Filesystem-MCP bieten keine begrenzte Skriptausführung. Dafür wird der kleine [Verification-Adapter](../scripts/hami-verification-server.py) verwendet. Die versionierte Quelle enthält die beim lokalen Funktionstest erforderliche Korrektur der Win32-Konstante FILE_FLAG_OPEN_REPARSE_POINT (0x00200000). Keine weitere Python-Installation erforderlich.

**Vertrauensgrenze:** Adapter, Allowlist und freigegebene Skriptkopien liegen unter %LOCALAPPDATA%\HaMi\MCP\Verification, außerhalb der über MCP beschreibbaren Worktrees. Die Repository-Quelle ist nur eine Vorlage. Nur der lokale Owner darf die installierte Quelle und die Freigabeliste nach Prüfung ändern. Diese Trennung ist keine Windows-Benutzerisolation.

Einmalige Installation aus dem Repository, lokal durch den Owner (nicht auf eine bereits eingerichtete Installation anwenden):

~~~powershell
$ErrorActionPreference = 'Stop'
$root = "$env:LOCALAPPDATA\HaMi\MCP\Verification"
if (Test-Path -LiteralPath $root) { throw 'Verification already installed' }
New-Item -ItemType Directory -Path "$root\approved" -Force | Out-Null
Copy-Item -LiteralPath .\scripts\hami-verification-server.py -Destination "$root\server.py"
New-Item -ItemType File -Path "$root\approved-sha256.txt" | Out-Null
~~~

Installierte server.py vor dem Start lokal prüfen. Ein neues Prüfskript wird erst nach inhaltlicher Prüfung einschließlich seiner transitiven Abhängigkeiten durch den Owner lokal freigegeben: exakte Skriptbytes als approved\<kleingeschriebener SHA-256>.ps1 ablegen und den Hash als eigene Zeile in approved-sha256.txt aufnehmen. Keine Freigabe allein aufgrund eines vom Agenten gelieferten Hashs. Ein geändertes Skript benötigt eine neue Freigabe. Alte Freigaben können lokal aus der Allowlist entfernt werden.

Nur ein Tool: run_approved_verification(sha256). Keine freien Skriptpfade, Befehle, Argumente oder Aufnahme neuer Hashs über MCP. Der Adapter vergleicht den Hash mit der Allowlist und dem Dateiinhalt; er hält während der Ausführung eine Windows-Dateisperre und verhindert parallele Aufrufe innerhalb seines Prozesses. Fester PowerShell-Pfad, kein Profil, nicht interaktiv, keine Shell-Interpolation. Rückgabe von Status, Exitcode sowie begrenztem stdout/stderr (je 16 KiB zurückgegebene Daten vor Dekodierung). Timeout: 120 s; keine automatischen Wiederholungen bei unklarem Ausgang.

**Wichtig:** Das ist keine Betriebssystem-Sandbox. Die Kindprozesse laufen unter dem Windows-Benutzerkonto. Ein freigegebenes Skript darf keinen veränderbaren Code aus Worktrees ungeprüft nachladen oder ausführen. Die Freigabe eines Skripthashs schützt nicht seine Abhängigkeiten, das Benutzerkonto oder dessen Credential-Speicher. Die eingeschränkte Prozessumgebung gibt den Tunnel-Key nicht direkt weiter, verhindert aber keinen Zugriff auf lokal gespeicherte Credentials durch ausgeführten Code. Bei Timeout ist die Beendigung sämtlicher Kindprozesse nicht garantiert. Die bestehende MicroVM-Isolation für Kandidaten bleibt zwingend.

Profil erstellen (der Tunnel HaMi11-Verification muss zuvor angelegt sein):

~~~powershell
$ErrorActionPreference = 'Stop'
$tunnel = "$env:LOCALAPPDATA\HaMi\MCP\Tunnel\tunnel-client.exe"
$root = "$env:LOCALAPPDATA\HaMi\MCP\Verification"
$python = (Join-Path (uv tool dir) 'mcp-server-git\Scripts\python.exe').Replace('\', '/')
$server = "$root\server.py".Replace('\', '/')
$command = ('"{0}" -I "{1}"' -f $python, $server)
$id = Read-Host 'Verification Tunnel-ID'
& $tunnel init --sample sample_mcp_stdio_local --profile hami11-verification --tunnel-id $id --mcp-command $command --health-listen-addr 127.0.0.1:8083
if ($LASTEXITCODE -ne 0) { throw 'init failed' }
& $tunnel doctor --profile hami11-verification
if ($LASTEXITCODE -ne 0) { throw 'doctor failed' }
& $tunnel run --profile hami11-verification
~~~

## 4. Täglicher Start

Der versionierte Starter [scripts/hami-mcp.ps1](../scripts/hami-mcp.ps1) startet fehlende Tunnel in separaten Prozessen und prüft Profil-Dateien, vorhandene Prozesse und Portkonflikte. Er führt keine Git- oder Sandbox-Operationen aus. Der Startstatus ist kein Nachweis der tatsächlichen MCP-Verbindung.

Einmalig aus einem Checkout dieses Repositorys in PowerShell installieren:

~~~powershell
$bin = "$env:LOCALAPPDATA\HaMi\MCP\bin"
New-Item -ItemType Directory -Force $bin | Out-Null
Copy-Item -LiteralPath .\scripts\hami-mcp.ps1 -Destination $bin
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if (($userPath -split ';') -notcontains $bin) {
    [Environment]::SetEnvironmentVariable('Path', (($userPath, $bin | Where-Object { $_ }) -join ';'), 'User')
}
if (($env:Path -split ';') -notcontains $bin) {
    $env:Path += ";$bin"
}
~~~

Danach in einer PowerShell unabhängig vom Arbeitsverzeichnis:

~~~powershell
hami-mcp.ps1
~~~

Nach einer Änderung des versionierten Starters den Installationsblock erneut ausführen. Keine Änderung der Execution Policy erforderlich, sofern lokale Skripte bereits ausgeführt werden dürfen.

Alternativ die vier Profile jeweils in einer eigenen PowerShell starten:

~~~powershell
& "$env:LOCALAPPDATA\HaMi\MCP\Tunnel\tunnel-client.exe" run --profile hami11-filesystem
& "$env:LOCALAPPDATA\HaMi\MCP\Tunnel\tunnel-client.exe" run --profile hami11-worktrees
& "$env:LOCALAPPDATA\HaMi\MCP\Tunnel\tunnel-client.exe" run --profile hami11-git
& "$env:LOCALAPPDATA\HaMi\MCP\Tunnel\tunnel-client.exe" run --profile hami11-verification
~~~

Status: [Filesystem](http://127.0.0.1:8080/ui), [Worktrees](http://127.0.0.1:8081/ui), [Git](http://127.0.0.1:8082/ui), [Verification](http://127.0.0.1:8083/ui). Health: live, Ready: ready, Main: enabled. Die Tunnel-Konsolen während der Nutzung geöffnet lassen; beenden mit Strg+C. Kein Windows-Dienst oder Autostart.

## 5. ChatGPT-Plugins

[Plugin-Katalog](https://chatgpt.com/plugins) öffnen, Plus / benutzerdefinierten MCP-Server hinzufügen, Name und Beschreibung eintragen, Verbindung Tunnel und den jeweiligen Tunnel wählen, Authentifizierung Keine, Sicherheitsbestätigung aktivieren, Plugin erstellen und verbinden. Tunnel muss dabei laufen. Die vier Plugins wurden bereits verbunden.

[Einstellungen / Plugins](https://chatgpt.com/#settings/Connectors):

- HaMi11 Filesystem: serverseitig keine Schreibwerkzeuge; Tools mit geringem Risiko zulassen.
- HaMi11 Worktrees und HaMi11 Git: **Tools mit reinem Lesezugriff zulassen** (Lesen ohne Nachfrage, vor Änderungen nachfragen).
- HaMi11 Verification: **Tools mit geringem Risiko zulassen**. Freigegebenes Probe-Skript konnte damit ohne zusätzliche Bestätigung gestartet werden. Keine pauschale Freigabe anderer Aktionen; die lokale SHA-256-Allowlist ist die Ausführungsgrenze. Bei Blockierung nicht eigenmächtig Rechte erweitern.
- Schreibfreigaben bleiben fachlich an das jeweilige Issue gebunden. Die Plugin-Einstellung ersetzt keine serverseitige Git-Schreibsperre. Keine produktiven Änderungen, Pushes oder Merges ohne die erforderliche Freigabe.

## 6. Abnahme und Grenzen

Am 03.12.2026 direkt aus ChatGPT nachgewiesen:

- Lesetunnel: zehn lesende Werkzeuge, Zugriff auf beide Roots, Verweigerung von I:\git\HaMi und G:\.
- Schreibplugin: Testdatei außerhalb der eigentlichen Git-Worktrees erstellt, bearbeitet und unabhängig über den Lesetunnel verifiziert. Lesezugriff auf Sandbox über Schreibplugin verweigert; negativer Schreibtest nicht separat durchgeführt.
- Git: Status, unstaged Diff und Log erfolgreich; Zugriff auf issue86-bootstrap-host verweigert. Verknüpfter Worktree funktioniert, obwohl Git-Metadaten außerhalb des Worktree-Roots liegen.
- Plugin-Freigabeeinstellungen für Git und Worktrees direkt abgefragt und bestätigt. Praktische Bestätigung bei Git-Schreiboperationen steht noch aus.
- Verification: lokaler Selbsttest PASS nach Win32-Konstantenkorrektur; freigegebener Probe-Hash ae8d9d2e082dbaae09a5e8596aa3c1f22bb1eeccf8e756014db964cf05055a46 über MCP erfolgreich (Exitcode 0, stdout HAMI_VERIFICATION_PROBE_PASS, stderr leer). Nicht freigegebener Nullhash über MCP mit not_approved abgelehnt. Manipulationstest mit verändertem freigegebenem Skript noch offen.
- Keine fachlichen Projektdateien für die MCP-Abnahme geändert, keine erneuten Builds.

Testdatei: I:\git\HaMi\_agent-worktrees\hami-mcp-write-probe-20261203.txt. Kann manuell gelöscht werden; der Filesystem-MCP bietet keine Löschfunktion.

Git ist auf den aktuell ausgewählten Worktree beschränkt. Bei Wechsel des Entwicklungsauftrags Profil gezielt anpassen und Tunnel neu starten. Kein beliebiges Shell-Tool und kein Git-Push-Tool vorhanden. Der Starter ist bereits lokal installiert; nach der Erweiterung auf vier Profile muss die installierte Kopie aktualisiert werden. Der Prozess-Erkennungstest der ersten drei Profile war erfolgreich. Der Kaltstart sowie die Erkennung aller vier Profile mit dem aktualisierten Starter stehen noch aus.

## 7. Entwicklungsfortsetzung

[Roadmap #48](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/48) und [Issue #86](https://github.com/Snahdul/HaMi-AI-Engineering-Agent/issues/86) bleiben maßgeblich. Bei Abschluss der MCP-Einrichtung war S03.1 abgenommen; nächster Schritt S03.2 (Host-/Budget-/Scope-Bindung). Keine Wiederholung vorhandener Abnahmen oder zusätzliche Infrastrukturentwicklung allein wegen dieses Setups.
