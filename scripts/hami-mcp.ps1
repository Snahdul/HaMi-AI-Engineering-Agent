# Starts the four already configured HaMi11 MCP tunnels on Windows.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$tunnel = Join-Path $env:LOCALAPPDATA 'HaMi\MCP\Tunnel\tunnel-client.exe'
$config = Join-Path $env:APPDATA 'tunnel-client'
$profiles = @(
    @{ Name = 'hami11-filesystem'; Port = 8080 }
    @{ Name = 'hami11-worktrees'; Port = 8081 }
    @{ Name = 'hami11-git';        Port = 8082 }
    @{ Name = 'hami11-verification'; Port = 8083 }
)

if (-not (Test-Path -LiteralPath $tunnel -PathType Leaf)) {
    throw "Tunnel client not found: $tunnel"
}

# Prefer the persisted user key, so rotation also works in an older shell.
$key = [Environment]::GetEnvironmentVariable('CONTROL_PLANE_API_KEY', 'User')
if ([string]::IsNullOrWhiteSpace($key)) {
    $key = $env:CONTROL_PLANE_API_KEY
}
if ([string]::IsNullOrWhiteSpace($key) -or $key.StartsWith('tunnel_')) {
    throw 'Set CONTROL_PLANE_API_KEY to the runtime API key (not the tunnel ID).'
}
$env:CONTROL_PLANE_API_KEY = $key
Remove-Variable key

# Validate configuration and check for existing processes before starting anything.
$running = @(Get-CimInstance Win32_Process -Filter "Name = 'tunnel-client.exe'")
$pending = @()
foreach ($profile in $profiles) {
    $name = $profile.Name
    $port = $profile.Port
    $file = Join-Path $config "$name.yaml"
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Tunnel profile not found: $file"
    }

    $pattern = '(?:^|\s)--profile\s+"?' + [regex]::Escape($name) + '"?(?:\s|$)'
    $existing = @($running | Where-Object {
        $_.ExecutablePath -eq $tunnel -and $_.CommandLine -match $pattern
    })
    if ($existing.Count -gt 0) {
        Write-Host "$name : already running (process found)"
        continue
    }

    if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
        throw "Port $port is occupied; check the existing process before starting $name."
    }
    $pending += $profile
}

foreach ($profile in $pending) {
    $name = $profile.Name
    $process = Start-Process -FilePath $tunnel -ArgumentList @('run', '--profile', $name) -PassThru
    Write-Host "$name : started (PID $($process.Id))"
}

foreach ($profile in $profiles) {
    Write-Host ("{0}: http://127.0.0.1:{1}/ui" -f $profile.Name, $profile.Port)
}
Write-Host 'Check Health: live and Ready: ready. Keep the tunnel consoles open.'
